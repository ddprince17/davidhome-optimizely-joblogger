const assert = require('node:assert/strict');
const { access, readFile, unlink, writeFile } = require('node:fs/promises');
const { isAbsolute } = require('node:path');
const { parseArgs } = require('node:util');
const { chromium, firefox } = require('playwright');
const { expect } = require('playwright/test');
const { logLine, checkLogControls, checkSummaryAndNarrowLayout } = require('../../src/DavidHome.Optimizely.JobLogger/Frontend/test/viewer.browser.cjs');

const cmsRoutes = {
  12: { prefix: '/EPiServer', settings: 'EPiServer.Cms.UI.Admin' },
  13: { prefix: '/Optimizely', settings: 'Settings' }
};
const inventory = { id: '81156089-d3ad-4354-a7d2-ce4e53560901', name: 'Alloy inventory audit' };
const failed = { id: '0a381c4e-41dd-437e-844a-8a52861681fa', name: 'Alloy failed audit' };
const messages = {
  information: 'Inventory scan started for',
  warning: 'Review stock threshold',
  error: 'Rejected inventory row'
};
const finished = 'Inventory scan finished';
const summary = 'Alloy inventory verified';
const runTimeout = 45_000;

function options() {
  const { values } = parseArgs({ options: {
    url: { type: 'string' }, cms: { type: 'string' }, browser: { type: 'string' }, help: { type: 'boolean' }
  } });
  if (values.help) {
    console.log('npm --prefix tests/browser run live -- --url http://127.0.0.1:PORT --cms 12|13 [--browser chromium|firefox]');
    console.log('The host supplies JOBLOGGER_BASE_URL, JOBLOGGER_CMS_MAJOR, JOBLOGGER_ADMIN_USER, JOBLOGGER_EDITOR_USER, JOBLOGGER_PASSWORD and JOBLOGGER_RELEASE_FILE.');
    return;
  }
  const major = values.cms || process.env.JOBLOGGER_CMS_MAJOR;
  assert.ok(Object.hasOwn(cmsRoutes, major), '--cms (or JOBLOGGER_CMS_MAJOR) must be 12 or 13');
  const site = new URL(values.url || process.env.JOBLOGGER_BASE_URL);
  assert.ok(['http:', 'https:'].includes(site.protocol) && ['127.0.0.1', 'localhost', '[::1]'].includes(site.hostname)
    && site.href === site.origin + '/', '--url must be a loopback site origin');
  const browsers = values.browser ? [values.browser] : ['chromium', 'firefox'];
  assert.ok(browsers.every(name => ['chromium', 'firefox'].includes(name)), '--browser must be chromium or firefox');
  const password = process.env.JOBLOGGER_PASSWORD;
  const gate = process.env.JOBLOGGER_RELEASE_FILE;
  assert.ok(password, 'Set JOBLOGGER_PASSWORD to the test accounts’ password');
  assert.ok(gate && isAbsolute(gate), 'Set JOBLOGGER_RELEASE_FILE to the host’s absolute release-file path');
  return { origin: site.origin, major, ...cmsRoutes[major], browsers, password, gate };
}

async function openAddOns(page, required) {
  const menu = page.locator('.epi-side-bar-navigation');
  // CMS 12 renders the collapsed Add-ons toggle as its sidebar's empty-href icon link.
  const group = menu.getByTitle('Add-ons', { exact: true })
    .or(menu.getByText('Add-ons', { exact: true })).or(menu.locator('a[href=""]')).first();
  if (required || await group.isVisible()) await group.click();
  return menu.getByRole('link', { name: 'Job logs', exact: true });
}

async function signIn(page, site, user) {
  await page.goto(site.prefix + '/CMS/');
  const form = page.locator('form').filter({ has: page.locator('input[type=password]') });
  await expect(form).toBeVisible();
  assert.equal(new URL(page.url()).origin, site.origin);
  assert.equal(new URL(await form.evaluate(element => element.action)).origin, site.origin);
  await form.getByRole('textbox', { name: 'Name' }).fill(user);
  await form.getByLabel('Password', { exact: true }).fill(site.password);
  await form.getByRole('button', { name: 'Log in' }).click();
  await page.waitForURL(url => url.origin === site.origin && url.pathname.toLowerCase().startsWith(site.prefix.toLowerCase() + '/cms'));
  await expect(page.locator('.epi-side-bar-navigation a[href]').first()).toBeVisible({ timeout: runTimeout });
  await expect(page.getByTitle(user, { exact: true }).first()).toBeVisible();
  // Check the versioned resources loaded by the native shell, independently of the requested major.
  await page.waitForFunction(path => performance.getEntriesByType('resource').some(
    entry => new URL(entry.name).pathname.toLowerCase().startsWith(path)
  ), (site.prefix + '/Shell/' + site.major + '.').toLowerCase());
}

async function visitAlloyProduct(page, origin) {
  const home = await page.goto('/');
  assert.equal(home.status(), 200);
  await expect(page.getByRole('heading', { name: /^wherever you meet!$/i })).toBeVisible();
  const product = page.getByRole('navigation').getByRole('link', { name: /^alloy plan$/i });
  const href = new URL(await product.getAttribute('href'), page.url());
  assert.equal(href.origin, origin);
  await product.click();
  await expect(page).toHaveURL(href.href);
  await expect(page.getByRole('heading', { name: /^streamlined planning$/i })).toBeVisible();
}

async function startJob(scheduler, site, job) {
  const detail = site.prefix + '/' + site.settings + '/default#/ScheduledJobs/detailScheduledJob/' + job.id;
  await scheduler.goto(detail);
  await scheduler.getByText(job.name, { exact: true }).last().waitFor();
  await scheduler.getByRole('button', { name: 'Start', exact: true }).click();
}

async function refreshExecutions(viewer, listUrl) {
  const [response] = await Promise.all([
    viewer.waitForResponse(r => new URL(r.url()).pathname === listUrl.pathname && r.request().method() === 'GET'),
    viewer.getByRole('button', { name: 'Refresh', exact: true }).click()
  ]);
  assert.equal(response.status(), 200, 'The viewer must load the execution list');
  return (await response.json()).items;
}

async function selectNewExecution(viewer, listUrl, knownIds, job, outcome) {
  let run;
  await expect.poll(async () => {
    const items = await refreshExecutions(viewer, listUrl);
    run = items.find(item => !knownIds.has(item.id) && item.displayName === job.name && item.outcome === outcome);
    return run?.outcome;
  }, { timeout: runTimeout, message: 'Waiting for a new ' + job.name + ' execution to be ' + outcome }).toBe(outcome);
  assert.equal(run.scheduledJobId, job.id, 'Storage must identify the registered CMS job that was started');
  // The list is newest first. Confirm the UUID in the viewer before asserting anything about this run.
  await viewer.getByRole('button').filter({ has: viewer.getByText(job.name, { exact: true }) })
    .filter({ has: viewer.getByText(outcome, { exact: true }) }).first().click();
  await expect(viewer.locator('#jl-details')).toContainText(run.id);
  await expect(viewer.locator('#jl-status')).toHaveText(outcome);
  return run.id;
}

async function readDownload(viewer, id) {
  const [download] = await Promise.all([
    viewer.waitForEvent('download'),
    viewer.getByRole('link', { name: 'Download logs' }).click()
  ]);
  assert.equal(download.suggestedFilename(), 'job-' + id + '.log');
  return readFile(await download.path(), 'utf8');
}

async function checkDownload(viewer, id) {
  // A filtered view must still download the complete, ordered, persisted execution.
  await viewer.getByRole('combobox', { name: 'Level' }).selectOption('Error');
  await logLine(viewer, messages.error).waitFor();
  await logLine(viewer, messages.information).waitFor({ state: 'detached' });
  const text = await readDownload(viewer, id);
  assert.doesNotMatch(text, /Alloy audit failure|FailedAudit/);
  let previous = -1;
  for (const marker of [messages.information, messages.warning, messages.error, finished, summary, 'Execution: ' + id]) {
    const position = text.indexOf(marker);
    assert.ok(position > previous, 'Missing or out-of-order text in the download: ' + marker);
    previous = position;
  }
  assert.match(text, /\[Warning\][^\n]*Review stock threshold/);
  assert.match(text, /\[Error\][^\n]*Rejected inventory row/);
  await viewer.getByRole('combobox', { name: 'Level' }).selectOption('all');
  return text;
}

async function openLiveReport(scheduler, site) {
  const link = scheduler.getByRole('link', { name: 'View live job logs', exact: true });
  await expect(link).toBeVisible({ timeout: runTimeout });
  await expect(link).toHaveCount(1);
  const url = new URL(await link.getAttribute('href'), site.origin);
  assert.equal(url.origin, site.origin);
  const id = url.searchParams.get('id');
  assert.match(id, /^[\da-f-]{36}$/i);
  assert.equal(url.pathname, site.prefix + '/DavidHome.Optimizely.JobLogger/JobLogs/Index');
  assert.equal(url.searchParams.get('storage'), 'AzureBlob');
  const [page] = await Promise.all([scheduler.context().waitForEvent('page'), link.click()]);
  await expect(page.locator('#jl-status')).toHaveText('Running', { timeout: runTimeout });
  await expect(page.locator('#jl-details')).toContainText(id);
  await expect(page.locator('#jl-title')).toHaveText(inventory.name);
  await expect(page.locator('.epi-side-bar-navigation a[href]').first()).toBeVisible({ timeout: runTimeout });
  return { page, id };
}

async function verifyConcurrentFailure(viewer, site, listUrl, previous) {
  const scheduler = await viewer.context().newPage();
  try {
    await startJob(scheduler, site, failed);
    const id = await selectNewExecution(viewer, listUrl, previous, failed, 'Failed');
    await logLine(viewer, 'Alloy audit failure').waitFor();
    await expect(viewer.locator('#jl-summary')).toContainText('Failed');
    const text = await readDownload(viewer, id);
    assert.match(text, /Alloy audit failure/);
    assert.doesNotMatch(text, /Inventory scan|InventoryAudit|Rejected inventory row/);
    const row = await historyRow(scheduler, id, 'Failed');
    await expect(row).toContainText('Failed: Alloy audit failure <em>row 7</em>');
    await expect(row.locator('em')).toHaveCount(0);
    for (const name of ['AzureBlob', 'Archive']) {
      await expect(row).toContainText(name + ': saved');
      await expect(row.getByRole('link', { name: 'View logs (' + name + ')' })).toHaveAttribute('href', new RegExp('id=' + id + '&storage=' + name + '$'));
    }
    await expect(viewer.locator('#jl-error')).toBeHidden();
    return id;
  } finally {
    await scheduler.close();
  }
}

async function verifyInventory(scheduler, site, endpoints, listViewer) {
  const list = async () => {
    const response = await scheduler.request.get(executionUrl(endpoints.list));
    assert.equal(response.status(), 200);
    return (await response.json()).items;
  };
  const previous = new Set((await list()).map(item => item.id));
  await assert.rejects(access(site.gate), { code: 'ENOENT' }, 'The host must provide an unused release-file path');
  await startJob(scheduler, site, inventory);
  let released = false;
  let consumed = false;
  let viewer;
  try {
    const live = await openLiveReport(scheduler, site);
    viewer = live.page;
    const id = live.id;
    assert.ok(!previous.has(id), 'The status link must open this execution');
    assert.equal((await list()).find(run => run.id === id)?.scheduledJobId, inventory.id);
    await logLine(viewer, messages.information).waitFor();
    await logLine(viewer, messages.warning).waitFor();
    await logLine(viewer, messages.error).waitFor();
    await expect(viewer.locator('#jl-status')).toHaveText('Running');
    await expect(logLine(viewer, messages.warning)).toHaveText(/^\d{4}-\d\d-\d\dT[\d:.]+[+-]\d\d:\d\d\s+\[Warning\]/);
    await expect(viewer.locator('#jl-summary-panel')).toBeHidden();
    const follow = viewer.getByRole('checkbox', { name: 'Follow output' });
    await expect(follow).toBeChecked();
    await follow.uncheck();

    // Fail a different job while this viewer is following the still-running inventory audit.
    const failureId = await verifyConcurrentFailure(listViewer, site, endpoints.list, previous);
    assert.notEqual(failureId, id);
    await expect(viewer.locator('#jl-details')).toContainText(id);
    await expect(viewer.locator('#jl-status')).toHaveText('Running');
    await expect(logLine(viewer, 'Alloy audit failure')).toHaveCount(0);

    // This message only exists after the viewer has rendered earlier entries. Turning
    // off auto-scroll must not pause delivery or require a reload to see new output.
    const checkpoint = site.gate + '.checkpoint';
    await writeFile(checkpoint, '', { flag: 'wx' });
    try {
      await logLine(viewer, 'Inventory checkpoint reached').waitFor();
      await expect(viewer.locator('#jl-status')).toHaveText('Running');
    } finally {
      await unlink(checkpoint);
    }

    await writeFile(site.gate, '', { flag: 'wx' });
    released = true;
    // The viewer stays on the same stream while the native job finishes.
    await expect(viewer.locator('#jl-status')).toHaveText('Succeeded', { timeout: runTimeout });
    consumed = true;
    await logLine(viewer, finished).waitFor();
    await expect(follow).not.toBeChecked();
    await follow.check();
    await expect(viewer.locator('#jl-runs .selected')).toContainText('Succeeded');
    await expect(viewer.locator('#jl-summary')).toContainText('Execution: ' + id);
    if (process.env.JOBLOGGER_SCREENSHOT_DIR) {
      const browser = viewer.context().browser().browserType().name();
      await viewer.screenshot({ path: process.env.JOBLOGGER_SCREENSHOT_DIR + '/cms' + site.major + '-' + browser + '.png', fullPage: true });
    }
    const count = await viewer.locator('#jl-count').innerText();
    assert.match(count, /^[1-9]\d* entries$/);
    for (const name of ['AzureBlob', 'Archive']) {
      await expect(viewer.locator('#jl-summary')).toContainText(name + ': saved ' + count);
    }
    await checkLogControls(viewer, messages);
    await checkSummaryAndNarrowLayout(viewer, summary);
    const primary = await checkDownload(viewer, id);

    await viewer.getByRole('combobox', { name: 'Storage provider' }).selectOption('Archive');
    const download = viewer.getByRole('link', { name: 'Download logs' });
    await expect(download).toHaveAttribute('href', /storage=Archive/);
    await expect(viewer.locator('#jl-status')).toHaveText('Succeeded', { timeout: runTimeout });
    await expect(viewer.locator('#jl-details')).toContainText(id);
    await logLine(viewer, finished).waitFor();
    assert.equal(await checkDownload(viewer, id), primary, 'Both configured stores must contain the same complete log');
    return id;
  } finally {
    await viewer?.close();
    if (!released) await writeFile(site.gate, '', { flag: 'wx' });
    if (!consumed) {
      // A UI assertion can fail while the job is still waiting. Verify it has exited before removing its gate.
      try {
        await expect.poll(async () => {
          return (await list()).some(run => !previous.has(run.id) && run.scheduledJobId === inventory.id && run.completedAt);
        }, { timeout: runTimeout }).toBe(true);
        consumed = true;
      } catch {
        console.error('Could not confirm the job exited. Leaving its release file for host teardown: ' + site.gate);
      }
    }
    if (consumed) await unlink(site.gate);
  }
}

async function verifyStop(context, site, previousId) {
  const scheduler = await context.newPage();
  await startJob(scheduler, site, inventory);
  const { page, id } = await openLiveReport(scheduler, site);
  try {
    assert.notEqual(id, previousId, 'A new job scope must have a fresh run ID');
    await logLine(page, messages.information).waitFor();
    await scheduler.getByRole('button', { name: 'Stop', exact: true }).click();
    await expect(page.locator('#jl-status')).toHaveText('Cancelled', { timeout: runTimeout });
    // Monaco may wrap a long entry across more than one visual line.
    await expect(page.locator('#jl-editor .view-lines')).toContainText('Execution stopped after cancellation was requested.', { useInnerText: true });
    await expect(page.locator('#jl-summary')).toContainText('Cancelled: Execution cancelled.');
    await expect(page.locator('#jl-summary')).toContainText('Archive: saved');
    await expect(logLine(page, finished)).toHaveCount(0);
  } finally {
    await page.close();
    await scheduler.close();
  }
}

async function historyRow(scheduler, id, outcome) {
  await scheduler.getByText('History', { exact: true }).first().click();
  const row = scheduler.getByRole('row').filter({ hasText: id });
  await expect(row.getByRole('cell', { name: outcome, exact: true })).toBeVisible({ timeout: runTimeout });
  return row;
}

async function reopenFromHistory(scheduler, id) {
  const row = await historyRow(scheduler, id, 'Succeeded');
  const [report] = await Promise.all([
    scheduler.context().waitForEvent('page'),
    row.getByRole('link', { name: 'View logs (Archive)' }).click()
  ]);
  try {
    await expect(report.locator('#jl-status')).toHaveText('Succeeded', { timeout: runTimeout });
    await expect(report.getByRole('combobox', { name: 'Storage provider' })).toHaveValue('Archive');
    await expect(report.locator('#jl-details')).toContainText(id);
    await logLine(report, finished).waitFor();
    await expect(report.locator('.epi-side-bar-navigation a[href]').first()).toBeVisible({ timeout: runTimeout });
    const bookmark = new URL(report.url());
    // Previous versions stored the execution ID in the path. Those history links must still open the same viewer.
    await report.goto(bookmark.pathname + '/' + id + '?storage=Archive');
    await expect(report).toHaveURL(bookmark.href);
    await expect(report.locator('#jl-details')).toContainText(id);
    await logLine(report, finished).waitFor();
    return bookmark.href;
  } finally {
    await report.close();
  }
}

function executionUrl(endpoint, id) {
  const url = new URL(endpoint);
  url.searchParams.set('storage', 'AzureBlob');
  if (id) url.searchParams.set('id', id);
  return url.href;
}

async function checkProtection(context, targets, signedIn) {
  for (const target of targets) {
    // The native cookie handler redirects document requests to the login form. XHR exposes its forbid status.
    const response = await context.request.get(target, {
      maxRedirects: 0, headers: signedIn ? { 'X-Requested-With': 'XMLHttpRequest' } : {}
    });
    if (signedIn) {
      assert.equal(response.status(), 403, 'The authenticated editor must be forbidden at ' + target);
      continue;
    }
    if (response.status() === 401) continue;
    assert.ok([302, 303].includes(response.status()), 'Expected anonymous login challenge at ' + target + ', got ' + response.status());
    const location = new URL(response.headers().location, target);
    assert.equal(location.origin, new URL(target).origin);
    assert.match(location.pathname, /\/login\/?$/i);
    assert.equal(location.searchParams.get('ReturnUrl'), new URL(target).pathname + new URL(target).search);
  }
}

async function exercise(browser, site, passed) {
  const context = await browser.newContext({ baseURL: site.origin, viewport: { width: 1440, height: 1050 } });
  const viewer = await context.newPage();
  await visitAlloyProduct(viewer, site.origin);
  passed('Public Alloy home and published Alloy Plan product');
  await signIn(viewer, site, process.env.JOBLOGGER_ADMIN_USER || 'alloy.admin@example.test');
  const menuLink = await openAddOns(viewer, true);
  const viewerUrl = new URL(await menuLink.getAttribute('href'), site.origin).href;
  assert.equal(new URL(viewerUrl).origin, site.origin);
  const modulePath = new URL('../', viewerUrl).pathname.toLowerCase();
  const notificationPath = (site.prefix + '/CMS/stores/notification').toLowerCase();
  const isNotification = response => {
    const url = new URL(response.url());
    return url.origin === site.origin && url.pathname.toLowerCase() === notificationPath && response.request().method() === 'GET';
  };
  const errors = [];
  viewer.on('pageerror', error => {
    const stack = error.stack?.toLowerCase() || '';
    if (stack.includes(modulePath) || (viewer.url().startsWith(viewerUrl) && stack.includes('navigation.bundle.js'))) {
      errors.push(error.message);
    }
  });
  viewer.on('response', response => {
    if (response.status() >= 400 && (new URL(response.url()).pathname.toLowerCase().startsWith(modulePath) || isNotification(response))) {
      errors.push(response.status() + ' ' + response.url());
    }
  });
  const [initialNotifications] = await Promise.all([viewer.waitForResponse(isNotification), menuLink.click()]);
  await expect(viewer.getByRole('heading', { name: 'Job logs', exact: true })).toBeVisible();
  await expect(viewer.locator('#jl-editor .monaco-editor')).toBeVisible();
  const config = JSON.parse(await viewer.locator('#jl-bootstrap').textContent());
  const endpoints = {};
  for (const key of ['list', 'stream', 'download']) {
    assert.ok(config.endpoints[key], 'Missing Razor endpoint for ' + key);
    endpoints[key] = new URL(config.endpoints[key], viewerUrl);
    assert.equal(endpoints[key].origin, site.origin);
  }
  await viewer.getByRole('combobox', { name: 'Storage provider' }).selectOption('AzureBlob');
  passed('Native CMS sign-in, Add-ons menu and packaged Monaco editor');
  assert.equal(initialNotifications.status(), 200, 'The native notification store must load from the packaged viewer');
  const bell = viewer.getByTitle('Notifications', { exact: true }).first();
  const [openedNotifications] = await Promise.all([viewer.waitForResponse(isNotification), bell.click()]);
  assert.equal(openedNotifications.status(), 200, 'Opening the native notification bell must refresh its store');
  assert.match(openedNotifications.headers()['content-type'], /application\/json/i);
  await expect(viewer.getByText("You don't have any notifications", { exact: true })).toBeVisible();
  await bell.click();
  assert.deepEqual(errors, [], 'Viewer and native shell navigation must initialize without script or resource errors');
  passed('Native notification bell loads and refreshes its authenticated store');
  const scheduler = await context.newPage();
  const id = await verifyInventory(scheduler, site, endpoints, viewer);
  passed('Concurrent failed audit has independent Monaco output, saved logs and CMS history');
  passed('Native status link opens ' + id + ', live logs, completion, filtering and both full downloads');

  const bookmark = await reopenFromHistory(scheduler, id);
  passed('Native scheduled history reopens the exact completed Archive report');
  await verifyStop(context, site, id);
  passed('Native Stop cancels a fresh run and streams its final report');
  assert.deepEqual(errors, [], 'Viewer and native shell navigation must remain free of script or resource errors');

  const outsider = await browser.newContext({ baseURL: site.origin, viewport: { width: 1440, height: 1050 } });
  const editor = await outsider.newPage();
  const targets = [bookmark, executionUrl(endpoints.list), executionUrl(endpoints.stream, id), executionUrl(endpoints.download, id)];
  await checkProtection(outsider, targets, false);
  await editor.goto(bookmark);
  await expect(editor.locator('input[type=password]')).toBeVisible();
  await signIn(editor, site, process.env.JOBLOGGER_EDITOR_USER || 'alloy.editor@example.test');
  await expect(await openAddOns(editor, false)).toHaveCount(0);
  await checkProtection(outsider, targets, true);
  await editor.goto(bookmark);
  await expect(editor.locator('#jl-bootstrap')).toHaveCount(0);
  passed('Anonymous challenge and authenticated editor denial on viewer, list, stream and download');
}

async function main() {
  const site = options();
  if (!site) return;
  for (const name of site.browsers) {
    const browser = await ({ chromium, firefox })[name].launch();
    try {
      console.log('Testing CMS ' + site.major + ' at ' + site.origin + ' with ' + name + ' ' + browser.version());
      let groups = 0;
      await exercise(browser, site, description => {
        groups++;
        console.log('  PASS ' + description);
      });
      console.log('PASS CMS ' + site.major + ' / ' + name + ' (' + groups + ' scenario groups)');
    } finally {
      await browser.close();
    }
  }
}

main().catch(error => { console.error(error); process.exitCode = 1; });
