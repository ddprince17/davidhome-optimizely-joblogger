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

function menuItem(page) {
  const menu = page.locator('.epi-side-bar-navigation');
  const item = { name: 'Job logs', exact: true };
  return menu.getByRole('link', item).or(menu.getByRole('button', item)).first();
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
  await expect(page.locator('.epi-side-bar-navigation')).toBeVisible({ timeout: runTimeout });
  // Check the versioned resources loaded by the native shell, independently of the requested major.
  await page.waitForFunction(path => performance.getEntriesByType('resource').some(
    entry => new URL(entry.name).pathname.toLowerCase().startsWith(path)
  ), (site.prefix + '/Shell/' + site.major + '.').toLowerCase());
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

async function checkDownload(viewer, id) {
  // A filtered view must still download the complete, ordered, persisted execution.
  await viewer.getByRole('combobox', { name: 'Level' }).selectOption('Error');
  await logLine(viewer, messages.error).waitFor();
  await logLine(viewer, messages.information).waitFor({ state: 'detached' });
  const [download] = await Promise.all([
    viewer.waitForEvent('download'),
    viewer.getByRole('link', { name: 'Download logs' }).click()
  ]);
  assert.equal(download.suggestedFilename(), 'job-' + id + '.log');
  const text = await readFile(await download.path(), 'utf8');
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

async function verifyInventory(viewer, scheduler, site, endpoints) {
  const previous = new Set((await refreshExecutions(viewer, endpoints.list)).map(item => item.id));
  await assert.rejects(access(site.gate), { code: 'ENOENT' }, 'The host must provide an unused release-file path');
  await startJob(scheduler, site, inventory);
  let released = false;
  let consumed = false;
  try {
    const id = await selectNewExecution(viewer, endpoints.list, previous, inventory, 'Running');
    await logLine(viewer, messages.information).waitFor();
    await logLine(viewer, messages.warning).waitFor();
    await logLine(viewer, messages.error).waitFor();
    await expect(viewer.locator('#jl-status')).toHaveText('Running');
    await expect(viewer.locator('#jl-summary-panel')).toBeHidden();

    await writeFile(site.gate, '', { flag: 'wx' });
    released = true;
    // The viewer stays on the same stream while the native job finishes.
    await expect(viewer.locator('#jl-status')).toHaveText('Succeeded', { timeout: runTimeout });
    consumed = true;
    await logLine(viewer, finished).waitFor();
    await expect(viewer.locator('#jl-runs .selected')).toContainText('Succeeded');
    await expect(viewer.locator('#jl-summary')).toContainText('Execution: ' + id);
    await expect(viewer.locator('#jl-summary')).toContainText('AzureBlob');
    await expect(viewer.locator('#jl-summary')).toContainText('Archive');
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
    if (consumed) {
      await unlink(site.gate);
    } else {
      // Even a failed assertion must let the host's background job return. The host runner owns cleanup.
      if (!released) await writeFile(site.gate, '', { flag: 'wx' });
      console.error('Released the inventory job after a test failure. Its gate remains for host teardown: ' + site.gate);
    }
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
    const response = await context.request.get(target, { maxRedirects: 0 });
    if (response.status() === (signedIn ? 403 : 401)) continue;
    assert.ok([302, 303].includes(response.status()), 'Expected CMS access protection at ' + target + ', got ' + response.status());
    const location = new URL(response.headers().location, target);
    assert.equal(location.origin, new URL(target).origin);
    assert.match(location.pathname, signedIn ? /accessdenied|access-denied/i : /login/i);
  }
}

async function exercise(browser, site) {
  const context = await browser.newContext({ baseURL: site.origin, viewport: { width: 1440, height: 1050 } });
  const viewer = await context.newPage();
  await signIn(viewer, site, process.env.JOBLOGGER_ADMIN_USER || 'alloy.admin@example.test');
  const errors = [];
  viewer.on('pageerror', error => errors.push(error.message));
  viewer.on('response', response => {
    if (response.status() >= 400 && /JobLogger/i.test(new URL(response.url()).pathname)) {
      errors.push(response.status() + ' ' + response.url());
    }
  });
  await menuItem(viewer).click();
  await expect(viewer.getByRole('heading', { name: 'Job logs', exact: true })).toBeVisible();
  await expect(viewer.locator('#jl-editor .monaco-editor')).toBeVisible();
  const viewerUrl = viewer.url();
  const config = JSON.parse(await viewer.locator('#jl-bootstrap').textContent());
  const endpoints = {};
  for (const key of ['list', 'stream', 'download']) {
    assert.ok(config.endpoints[key], 'Missing Razor endpoint for ' + key);
    endpoints[key] = new URL(config.endpoints[key], viewerUrl);
    assert.equal(endpoints[key].origin, site.origin);
  }
  await viewer.getByRole('combobox', { name: 'Storage provider' }).selectOption('AzureBlob');
  console.log('Native CMS sign-in, Job logs menu and Monaco viewer passed.');
  const scheduler = await context.newPage();
  const id = await verifyInventory(viewer, scheduler, site, endpoints);
  console.log('Native scheduled execution ' + id + ' passed running, completion, filtering, archive and download checks.');

  const bookmark = executionUrl(viewerUrl, id);
  await viewer.goto(bookmark);
  await expect(viewer.locator('#jl-status')).toHaveText('Succeeded', { timeout: runTimeout });
  await expect(viewer.locator('#jl-details')).toContainText(id);
  await logLine(viewer, finished).waitFor();
  const previous = new Set((await refreshExecutions(viewer, endpoints.list)).map(run => run.id));
  await startJob(scheduler, site, failed);
  const failureId = await selectNewExecution(viewer, endpoints.list, previous, failed, 'Failed');
  await logLine(viewer, 'Alloy audit failure').waitFor();
  await expect(viewer.locator('#jl-summary')).toContainText('Failed');
  assert.deepEqual(errors, [], 'Viewer JavaScript and module resources must load cleanly');
  console.log('Completed bookmark and failed CMS execution ' + failureId + ' passed.');

  const outsider = await browser.newContext({ baseURL: site.origin, viewport: { width: 1440, height: 1050 } });
  const editor = await outsider.newPage();
  const targets = [bookmark, executionUrl(endpoints.list), executionUrl(endpoints.stream, id), executionUrl(endpoints.download, id)];
  await checkProtection(outsider, targets, false);
  await editor.goto(bookmark);
  await expect(editor.locator('input[type=password]')).toBeVisible();
  await signIn(editor, site, process.env.JOBLOGGER_EDITOR_USER || 'alloy.editor@example.test');
  await expect(menuItem(editor)).toHaveCount(0);
  await checkProtection(outsider, targets, true);
  await editor.goto(bookmark);
  await expect(editor.locator('#jl-bootstrap')).toHaveCount(0);
  console.log('Anonymous challenge and authenticated CMS editor denial passed on viewer, list, stream and download.');
}

async function main() {
  const site = options();
  if (!site) return;
  for (const name of site.browsers) {
    const browser = await ({ chromium, firefox })[name].launch();
    try {
      console.log('Testing CMS ' + site.major + ' at ' + site.origin + ' with ' + name + ' ' + browser.version());
      await exercise(browser, site);
      console.log('PASS CMS ' + site.major + ' / ' + name);
    } finally {
      await browser.close();
    }
  }
}

main().catch(error => { console.error(error); process.exitCode = 1; });
