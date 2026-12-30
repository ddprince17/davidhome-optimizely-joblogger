// Serve the real viewer assets with deterministic fixture data, including a broken SSE connection.
const { createServer } = require('node:http');
const { readFile, mkdir } = require('node:fs/promises');
const path = require('node:path');
const assert = require('node:assert/strict');
const { parseArgs } = require('node:util');
const playwright = require(process.env.JOBLOGGER_PLAYWRIGHT_MODULE || 'playwright');
const { logLine, checkLogControls, checkSummaryAndNarrowLayout } = require('../../src/DavidHome.Optimizely.JobLogger/Frontend/test/viewer.browser.cjs');

const root = path.resolve(__dirname, '../..');
const project = path.join(root, 'src/DavidHome.Optimizely.JobLogger');
const completedId = '01950a00-0000-7000-8000-000000000001';
const liveId = '01950a00-0000-7000-8000-000000000002';
const nextPage = 'next page+/=';
const modulePath = '/private/DavidHome.Optimizely.JobLogger/';
const run = (id, outcome) => ({ id, displayName: id === liveId ? 'Live import' : 'Product import', startedAt: '2026-10-06T15:00:00Z', outcome, summary: outcome === 'Succeeded' ? 'Imported 3 products. Log storage: AzureBlob: saved 3 entries' : null });
const entry = (sequence, level, message) => ({ sequence, timestamp: '2026-10-06T15:00:01Z', level, category: 'ProductImportJob', message, scopes: ['Batch 1'], exception: level === 'Error' ? 'Exception: sample failure' : null });
let reconnectCursor = null;

async function main() {
  const { values } = parseArgs({ options: { browser: { type: 'string', default: 'chromium' } } });
  assert.ok(['chromium', 'firefox'].includes(values.browser), 'Use --browser chromium or --browser firefox');
  const razor = await readFile(path.join(project, 'Areas/DavidHome.Optimizely.JobLogger/Views/JobLogs/Index.cshtml'), 'utf8');
  const markup = razor.slice(razor.indexOf('<main'), razor.indexOf('</main>') + 7);
  const config = { storages: ['AzureBlob', 'Backup'], storage: 'AzureBlob', runId: completedId, endpoints: { list: '/logs/list', stream: '/logs/stream', download: '/logs/download' } };
  const html = `<!doctype html><html><head><meta charset="utf-8"><link rel="stylesheet" href="/assets/joblogger.css"></head><body>${markup}<script id="jl-bootstrap" type="application/json">${JSON.stringify(config)}</script><script src="/assets/joblogger.js" defer></script></body></html>`;
  let releaseHistory;
  const waitForHistory = new Promise(resolve => { releaseHistory = resolve; });
  const server = createServer(async (request, response) => {
    const url = new URL(request.url, 'http://localhost');
    try {
      if (url.pathname === '/') { response.setHeader('Content-Type', 'text/html'); response.end(html); return; }
      if (url.pathname === '/admin') {
        response.setHeader('Content-Type', 'text/html');
        response.end('<span id="status"></span><span> - View live job logs: https://example.invalid/</span>' +
          '<script src="' + modulePath + '1.0.0/joblogger-status.js"></script>');
        return;
      }
      if (url.pathname === '/favicon.ico') { response.writeHead(204); response.end(); return; }
      if (url.pathname.startsWith('/assets/') || url.pathname === modulePath + '1.0.0/joblogger-status.js') {
        const filename = path.basename(url.pathname);
        const types = { '.js': 'application/javascript', '.css': 'text/css', '.ttf': 'font/ttf' };
        response.setHeader('Content-Type', types[path.extname(filename)] ?? 'application/octet-stream');
        response.end(await readFile(path.join(project, 'ClientResources', filename)));
        return;
      }
      if (url.pathname === '/logs/list') {
        await waitForHistory;
        response.setHeader('Content-Type', 'application/json');
        const storage = url.searchParams.get('storage');
        const token = url.searchParams.get('continuationToken');
        if (storage === 'Backup') {
          response.end(JSON.stringify({ items: [], continuationToken: null }));
        } else if (token === null) {
          response.end(JSON.stringify({ items: [run(completedId, 'Running')], continuationToken: nextPage }));
        } else if (token === nextPage) {
          response.end(JSON.stringify({ items: [run(completedId, 'Succeeded'), run(liveId, 'Running')], continuationToken: null }));
        } else {
          response.writeHead(400); response.end('Invalid continuation token');
        }
        return;
      }
      if (url.pathname === '/logs/stream') {
        response.writeHead(200, { 'Content-Type': 'text/event-stream', 'Cache-Control': 'no-cache' });
        response.write('retry: 50\n\n');
        const send = (event, data, cursor = null) => response.write(`${cursor ? `id: ${cursor}\n` : ''}event: ${event}\ndata: ${JSON.stringify(data)}\n\n`);
        if (url.searchParams.get('id') === liveId) {
          if (!request.headers['last-event-id']) {
            send('running', run(liveId, 'Running'));
            send('entry', entry(1, 'Information', 'first live message'), 100);
            setTimeout(() => response.end(), 50);
          } else {
            reconnectCursor = request.headers['last-event-id'];
            send('entry', entry(1, 'Information', 'first live message'), 100);
            send('entry', entry(2, 'Warning', 'second live message after reconnect'), 200);
            send('complete', run(liveId, 'Succeeded'));
            response.end();
          }
        } else {
          send('entry', entry(1, 'Information', 'Imported product 1'), 100);
          send('entry', entry(2, 'Error', '<script>window.logXss = 1</script>'), 200);
          send('entry', entry(3, 'Critical', 'Critical diagnostic'), 300);
          send('entry', entry(4, 'Warning', 'Inventory warning'), 400);
          send('complete', run(completedId, 'Succeeded'));
          response.end();
        }
        return;
      }
      if (url.pathname === '/logs/download') {
        response.writeHead(200, { 'Content-Type': 'text/plain', 'Content-Disposition': 'attachment; filename="job.log"' });
        response.end('complete log download'); return;
      }
      response.writeHead(404); response.end();
    } catch (error) {
      console.error(error);
      response.writeHead(500, { 'Content-Type': 'text/plain; charset=utf-8' });
      response.end('Viewer fixture request failed.');
    }
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  const errors = [];
  let browser;
  try {
    browser = await playwright[values.browser].launch({
      executablePath: values.browser === 'chromium' ? process.env.JOBLOGGER_CHROME_PATH : undefined
    });
    const page = await browser.newPage({ viewport: { width: 1440, height: 1050 } });
    page.on('pageerror', error => errors.push(error.message));
    page.on('console', message => { if (message.type() === 'error') errors.push(message.text()); });
    page.on('response', response => { if (response.status() >= 400 && !response.url().endsWith('/favicon.ico')) errors.push(`${response.status()} ${response.url()}`); });
    await page.goto(`http://127.0.0.1:${server.address().port}/`);
    await page.waitForFunction(() => document.getElementById('jl-count').textContent === '4 entries');
    assert.equal(await page.locator('#jl-status').textContent(), 'Succeeded');
    releaseHistory();
    await page.locator('#jl-runs .selected').filter({ hasText: 'Succeeded' }).waitFor();
    await logLine(page, '<script>window.logXss = 1</script>').waitFor();
    assert.equal(await page.evaluate(() => window.logXss), undefined);
    await checkLogControls(page, { information: 'Imported product 1', warning: 'Inventory warning', error: 'Critical diagnostic' });
    await checkSummaryAndNarrowLayout(page, 'Imported 3 products');
    const screenshot = process.env.JOBLOGGER_SMOKE_SCREENSHOT || path.join(root, 'artifacts/joblogger-viewer.png');
    await mkdir(path.dirname(screenshot), { recursive: true });
    await page.screenshot({ path: screenshot, fullPage: true });
    const more = page.getByRole('button', { name: 'Load more' });
    await more.click();
    await more.waitFor({ state: 'hidden' });
    assert.equal(await page.locator('#jl-runs button').count(), 2, 'Overlapping pages must not duplicate executions');
    await page.getByRole('button', { name: /Live import/ }).click();
    await page.waitForFunction(() => document.getElementById('jl-count').textContent === '2 entries' && document.getElementById('jl-status').textContent === 'Succeeded');
    assert.equal(reconnectCursor, '100');
    await logLine(page, 'second live message after reconnect').waitFor();
    await page.selectOption('#jl-storage', 'Backup');
    await page.getByText('No executions recorded yet.').waitFor();
    assert.equal(await page.locator('#jl-runs button').count(), 0);
    await page.selectOption('#jl-storage', 'AzureBlob');
    await more.waitFor();
    assert.equal(await page.locator('#jl-runs button').count(), 1);

    await page.goto(new URL('/admin', page.url()).href);
    const relative = modulePath + 'JobLogs/Index?id=' + liveId + '&storage=Primary%20%28Azure%29%20%26%20Archive';
    await page.locator('#status').evaluate((element, path) => {
      element.textContent = ' - View live job logs: ' + path;
    }, relative);
    assert.equal(await page.locator('a').count(), 0);
    await page.evaluate(() => { location.hash = '#/ScheduledJobs/detailScheduledJob/123'; });
    const liveLink = page.getByRole('link', { name: 'View live job logs' });
    await liveLink.waitFor();
    assert.equal(await liveLink.getAttribute('href'), new URL(relative, page.url()).href);
    assert.equal(new URL(await liveLink.getAttribute('href')).searchParams.get('storage'), 'Primary (Azure) & Archive');
    assert.equal(await liveLink.getAttribute('rel'), 'noopener');
    assert.equal(await page.locator('a').count(), 1);
    assert.deepEqual(errors, []);
    console.log(`Fixture smoke passed (${values.browser}): Monaco, filters, read-only, summary, narrow layout, pagination, reconnect cursor, and storage selection.`);
  } catch (error) {
    if (errors.length) console.error('Browser errors:', errors);
    throw error;
  } finally {
    releaseHistory();
    await browser?.close();
    await new Promise(resolve => server.close(resolve));
  }
}
main().catch(error => { console.error(error); process.exitCode = 1; });
