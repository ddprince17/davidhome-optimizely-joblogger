// Optional browser check: set JOBLOGGER_PLAYWRIGHT_MODULE and JOBLOGGER_CHROME_PATH,
// or install playwright locally and let its Chromium installation be discovered.
const { createServer } = require('node:http');
const { readFile, mkdir } = require('node:fs/promises');
const path = require('node:path');
const assert = require('node:assert/strict');
const { chromium } = require(process.env.JOBLOGGER_PLAYWRIGHT_MODULE || 'playwright');

const root = path.resolve(__dirname, '../..');
const project = path.join(root, 'src/DavidHome.Optimizely.JobLogger');
const completedId = '01950a00-0000-7000-8000-000000000001';
const liveId = '01950a00-0000-7000-8000-000000000002';
const run = (id, outcome) => ({ id, displayName: id === liveId ? 'Live import' : 'Product import', startedAt: '2026-10-06T15:00:00Z', outcome, summary: outcome === 'Succeeded' ? 'Imported 3 products. Log storage: AzureBlob: saved 3 entries' : null });
const entry = (sequence, level, message) => ({ sequence, timestamp: '2026-10-06T15:00:01Z', level, category: 'ProductImportJob', message, scopes: ['Batch 1'], exception: level === 'Error' ? 'Exception: sample failure' : null });
let reconnectCursor = null;

async function main() {
  const razor = await readFile(path.join(project, 'Areas/DavidHome.Optimizely.JobLogger/Views/JobLogs/Index.cshtml'), 'utf8');
  const markup = razor.slice(razor.indexOf('<main'), razor.indexOf('</main>') + 7);
  const config = { storages: ['AzureBlob', 'Backup'], storage: 'AzureBlob', runId: completedId, endpoints: { list: '/logs/list', stream: '/logs/stream', download: '/logs/download' } };
  const html = `<!doctype html><html><head><meta charset="utf-8"><link rel="stylesheet" href="/assets/joblogger.css"></head><body>${markup}<script id="jl-bootstrap" type="application/json">${JSON.stringify(config)}</script><script src="/assets/joblogger.js" defer></script></body></html>`;
  const server = createServer(async (request, response) => {
    const url = new URL(request.url, 'http://localhost');
    try {
      if (url.pathname === '/') { response.setHeader('Content-Type', 'text/html'); response.end(html); return; }
      if (url.pathname === '/favicon.ico') { response.writeHead(204); response.end(); return; }
      if (url.pathname.startsWith('/assets/')) {
        const filename = path.basename(url.pathname);
        const types = { '.js': 'application/javascript', '.css': 'text/css', '.ttf': 'font/ttf' };
        response.setHeader('Content-Type', types[path.extname(filename)] ?? 'application/octet-stream');
        response.end(await readFile(path.join(project, 'ClientResources', filename)));
        return;
      }
      if (url.pathname === '/logs/list') {
        response.setHeader('Content-Type', 'application/json');
        response.end(JSON.stringify({ items: [run(liveId, 'Running'), run(completedId, 'Succeeded')], continuationToken: null }));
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
            send('entry', entry(2, 'Warning', 'second live message after reconnect'), 200);
            send('complete', run(liveId, 'Succeeded'));
            response.end();
          }
        } else {
          send('entry', entry(1, 'Information', 'Imported product 1'), 100);
          send('entry', entry(2, 'Error', '<script>window.logXss = 1</script>'), 200);
          send('entry', entry(3, 'Critical', 'Critical diagnostic'), 300);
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
    } catch (error) { response.writeHead(500); response.end(String(error)); }
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  const errors = [];
  let browser;
  try {
    browser = await chromium.launch({ headless: true, executablePath: process.env.JOBLOGGER_CHROME_PATH || undefined });
    const page = await browser.newPage({ viewport: { width: 1440, height: 1050 } });
    page.on('pageerror', error => errors.push(error.message));
    page.on('console', message => { if (message.type() === 'error') errors.push(message.text()); });
    page.on('response', response => { if (response.status() >= 400 && !response.url().endsWith('/favicon.ico')) errors.push(`${response.status()} ${response.url()}`); });
    await page.goto(`http://127.0.0.1:${server.address().port}/`);
    const visibleLogs = async () => (await page.locator('.view-lines').innerText()).replace(/\u00a0/g, ' ');
    await page.waitForFunction(() => document.getElementById('jl-count').textContent === '3 entries');
    assert.equal(await page.locator('#jl-status').textContent(), 'Succeeded');
    assert.match(await visibleLogs(), /Imported product 1/);
    assert.equal(await page.evaluate(() => window.logXss), undefined);
    await page.selectOption('#jl-level', 'Warning');
    await page.waitForFunction(() => !document.querySelector('.view-lines').textContent.replace(/\u00a0/g, ' ').includes('Imported product 1'));
    assert.doesNotMatch(await visibleLogs(), /Imported product 1/);
    assert.match(await visibleLogs(), /Critical diagnostic/);
    await page.selectOption('#jl-level', 'all');
    await page.waitForFunction(() => document.querySelector('.view-lines').textContent.replace(/\u00a0/g, ' ').includes('Imported product 1'));
    await page.locator('.monaco-editor .view-lines').click({ position: { x: 50, y: 10 } });
    await page.keyboard.type('SHOULD NOT EDIT');
    assert.doesNotMatch(await visibleLogs(), /SHOULD NOT EDIT/);
    await mkdir(path.join(root, 'artifacts'), { recursive: true });
    await page.screenshot({ path: path.join(root, 'artifacts/joblogger-viewer.png'), fullPage: true });
    await page.getByRole('button', { name: /Live import/ }).click();
    await page.waitForFunction(() => document.getElementById('jl-count').textContent === '2 entries' && document.getElementById('jl-status').textContent === 'Succeeded');
    assert.equal(reconnectCursor, '100');
    assert.match(await visibleLogs(), /second live message after reconnect/);
    await page.selectOption('#jl-storage', 'Backup');
    await page.waitForFunction(() => document.getElementById('jl-status').textContent === 'Succeeded');
    await page.setViewportSize({ width: 600, height: 900 });
    await page.waitForTimeout(250);
    assert.equal(await page.evaluate(() => document.querySelector('.jl-workspace').scrollWidth <= document.documentElement.clientWidth), true);
    await page.waitForTimeout(300);
    assert.deepEqual(errors, []);
    console.log('Browser checks passed: Monaco, read-only mode, filtering, plain text, reconnect cursor, storage selection, and narrow layout.');
  } catch (error) {
    if (errors.length) console.error('Browser errors:', errors);
    throw error;
  } finally {
    await browser?.close();
    await new Promise(resolve => server.close(resolve));
  }
}
main().catch(error => { console.error(error); process.exitCode = 1; });
