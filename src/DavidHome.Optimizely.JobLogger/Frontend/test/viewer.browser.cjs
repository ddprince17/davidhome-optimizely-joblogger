const assert = require('node:assert/strict');

// These assertions exercise the built editor in both the fixture and the real CMS pages.
function logLine(page, text) {
  return page.locator('#jl-editor .monaco-editor .view-line').filter({ hasText: text }).first();
}

async function checkLogControls(page, { information, warning, error }) {
  const level = page.getByRole('combobox', { name: 'Level' });
  const count = await page.locator('#jl-count').innerText();
  const lines = page.locator('#jl-editor .monaco-editor .view-lines');
  await logLine(page, information).waitFor();
  await logLine(page, warning).waitFor();

  await level.selectOption({ label: 'Warning and above' });
  await logLine(page, information).waitFor({ state: 'detached' });
  await logLine(page, warning).waitFor();
  await logLine(page, error).waitFor();
  await level.selectOption({ label: 'Error and above' });
  await logLine(page, warning).waitFor({ state: 'detached' });
  await logLine(page, error).waitFor();
  assert.equal(await page.locator('#jl-count').innerText(), count, 'Filtering must preserve the execution entry count');

  await level.selectOption({ label: 'All levels' });
  await logLine(page, information).waitFor();
  const original = await lines.innerText();
  await lines.click({ position: { x: 35, y: 8 } });
  await page.keyboard.type('edit-attempt');
  // Wait until Monaco has had a chance to paint any change made by the keystrokes.
  await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
  assert.equal(await lines.innerText(), original, 'The log must remain read-only after typing in Monaco');
}

async function checkSummaryAndNarrowLayout(page, summaryText) {
  const summary = page.locator('#jl-summary');
  await summary.filter({ hasText: summaryText }).waitFor();
  const disclosure = page.locator('#jl-summary-panel summary');
  await disclosure.click();
  await summary.waitFor({ state: 'hidden' });
  await disclosure.click();
  await summary.waitFor();

  const desktop = page.viewportSize();
  await page.setViewportSize({ width: 600, height: 900 });
  try {
    await page.waitForFunction(() => {
      const workspace = document.querySelector('.jl-workspace');
      const sidebar = document.querySelector('.jl-sidebar').getBoundingClientRect();
      const viewer = document.querySelector('.jl-viewer').getBoundingClientRect();
      return sidebar.bottom <= viewer.top + 1 && viewer.width > 0 &&
        workspace.scrollWidth <= document.documentElement.clientWidth;
    });
    await page.getByRole('link', { name: 'Download logs' }).scrollIntoViewIfNeeded();
    assert.ok(await page.getByRole('link', { name: 'Download logs' }).isVisible());
  } finally {
    await page.setViewportSize(desktop);
  }
}

module.exports = { logLine, checkLogControls, checkSummaryAndNarrowLayout };
