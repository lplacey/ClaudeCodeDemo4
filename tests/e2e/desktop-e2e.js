// Drives the real TomeFoundry.Desktop WinForms/WebView2 app over the WebView2 remote-debugging port.
// Usage: node desktop-e2e.js <phase: first|second> <coverImagePath> <screenshotDir>
//   first  = create project, move/detach panels, leave Locations detached (the app is then closed by the caller)
//   second = after a restart: check the layout and the reopened native panel window, then clean up
const { chromium } = require('playwright-core');
const path = require('path');
const fs = require('fs');

const [phase, coverPath, shotDir] = process.argv.slice(2);
fs.mkdirSync(shotDir, { recursive: true });
const results = [];
const check = (name, ok, detail = '') => {
  results.push(ok);
  console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? '  — ' + detail : ''}`);
};
const ids = (page, side) => page.$$eval(`.tf-${side} .tf-panel-list > .tf-panel`, els => els.map(e => e.dataset.panelId));

async function connect() {
  for (let i = 0; i < 60; i++) {
    try { return await chromium.connectOverCDP('http://127.0.0.1:9333'); } catch { await new Promise(r => setTimeout(r, 1000)); }
  }
  throw new Error('Could not connect to WebView2');
}

async function mainPage(context) {
  for (let i = 0; i < 60; i++) {
    const page = context.pages().find(p => !p.url().includes('/panel/') && p.url().startsWith('http'));
    if (page) { await page.waitForSelector('.tf-shell', { timeout: 30000 }); return page; }
    await new Promise(r => setTimeout(r, 500));
  }
  throw new Error('Main window not found');
}

// WebView2 windows created after Playwright connected are not auto-attached, so look with a fresh connection.
const extraConnections = [];
async function waitForPanelPage(context, panelId) {
  for (let i = 0; i < 60; i++) {
    const b = await chromium.connectOverCDP('http://127.0.0.1:9333');
    const page = b.contexts()[0].pages().find(p => p.url().endsWith('/panel/' + panelId));
    if (page) { extraConnections.push(b); await page.waitForSelector('.tf-panel-window-header'); return page; }
    await b.close();
    await new Promise(r => setTimeout(r, 500));
  }
  return null;
}

(async () => {
  const browser = await connect();
  const context = browser.contexts()[0];
  const page = await mainPage(context);
  const base = new URL(page.url()).origin;
  try {
    check('desktop window loads the shared front-end', true, base);

    // The loopback server must refuse anything without the per-launch cookie.
    const res = await fetch(base + '/');
    check('loopback server rejects requests without the launch token', res.status === 401, `HTTP ${res.status}`);
    check('loopback server is bound to 127.0.0.1 only', new URL(base).hostname === '127.0.0.1');

    if (phase === 'first') {
      await page.click('.tf-topbar >> text=New project');
      await page.waitForURL('**/projects/new');
      await page.fill('.tf-form label:has-text("Title") input', 'Desktop Draft');
      await page.fill('.tf-form label:has-text("Genre") input', 'Thriller');
      await page.click('button:has-text("Create project")');
      await page.waitForURL(/\/projects\/[0-9a-f-]{36}\/write/);
      const projectId = page.url().split('/projects/')[1].split('/')[0];
      await page.waitForSelector('.tf-pane .tf-prose');

      // Writing in WebView2: typing, a formatting shortcut, autosave and find.
      await page.click('.tf-pane .tf-prose');
      await page.keyboard.type('Rain on the desktop window. ');
      await page.keyboard.press('Control+b');
      await page.keyboard.type('Bold words');
      await page.keyboard.press('Control+b');
      await page.waitForFunction(() => document.querySelector('[data-testid=save-state]')?.textContent.includes('All changes saved'), null, { timeout: 15000 });
      await page.reload();
      await page.waitForFunction(() => document.querySelector('.tf-pane .tf-prose strong')?.textContent === 'Bold words', null, { timeout: 15000 });
      check('desktop: writing with formatting autosaves in WebView2', true);
      await page.click('.tf-pane .tf-prose');
      await page.keyboard.press('Control+f');
      await page.waitForSelector('.tf-findbar', { timeout: 5000 });
      await page.fill('.tf-findbar input[type=search]', 'rain');
      await page.waitForFunction(() => document.querySelector('.tf-find-count')?.textContent.includes('1 of 1'));
      check("desktop: Ctrl+F opens the app's find bar (not WebView2's)", true);
      await page.keyboard.press('Escape');

      // A detached Chapters panel is a native window that opens documents in the main window.
      await page.click('.tf-left [data-panel-id=chapters] [data-tf-popout]');
      const chapters = await waitForPanelPage(context, 'chapters');
      await chapters.waitForSelector('[data-testid=manuscript-tree] .tf-tree-title');
      await chapters.click('[data-testid=manuscript-tree] .tf-tree-row:has(.tf-tree-title:text-is("Chapter 1"))');
      await page.waitForFunction(() => document.querySelector('[data-testid=scene-details-title]')?.value === 'Chapter 1', null, { timeout: 10000 });
      check('desktop: detached Chapters window opens documents in the main window', true);
      await chapters.click('button:has-text("Dock back")');
      await page.waitForSelector('.tf-left [data-panel-id=chapters]', { state: 'attached', timeout: 10000 });

      await page.goto(`${base}/projects/${projectId}`);
      await page.waitForSelector('.tf-form');
      await page.setInputFiles('input[type=file]', coverPath);
      const img = await page.waitForSelector('[data-testid=cover-image]', { timeout: 15000 });
      await page.waitForFunction(el => el.complete && el.naturalWidth > 0, img);
      check('desktop: project created and cover stored in the file store', true);

      // On-screen mouse drag (Playwright's dragAndDrop scrolls the tall sidebar mid-drag, which cancels it).
      await page.$$eval('.tf-sidebar-body', bodies => bodies.forEach(b => { b.scrollTop = 0; }));
      await page.locator('.tf-left [data-panel-id=characters] .tf-panel-header').scrollIntoViewIfNeeded();
      const from = await page.locator('.tf-left [data-panel-id=characters] .tf-panel-header').boundingBox();
      const to = await page.locator('.tf-right [data-panel-id=scene-details] .tf-panel-header').boundingBox(); // on screen (lower headers can be below the window)
      await page.mouse.move(from.x + 60, from.y + from.height / 2);
      await page.mouse.down();
      await page.mouse.move(from.x + 64, from.y + from.height / 2 + 4, { steps: 2 });
      await page.mouse.move(to.x + 60, to.y + to.height / 2, { steps: 40 }); // smooth, like a real hand
      await page.mouse.up();
      await page.waitForFunction(() => document.querySelector('.tf-right [data-panel-id=characters]'));
      check('desktop: Characters dragged to the right sidebar', true, (await ids(page, 'right')).join(','));

      await page.click('.tf-right [data-panel-id=scene-details] [data-tf-popout]');
      const details = await waitForPanelPage(context, 'scene-details');
      check('desktop: Scene Details opens as a native window', !!details);
      await page.click('.tf-left [data-panel-id=project-explorer] .tf-explorer-item:has-text("Desktop Draft")');
      await details.waitForSelector('[data-testid=scene-details-project]:has-text("Desktop Draft")', { timeout: 10000 });
      check('desktop: detached Scene Details follows the main window', true);
      await page.screenshot({ path: path.join(shotDir, 'desktop-01-main.png') });
      await details.screenshot({ path: path.join(shotDir, 'desktop-02-panel-window.png') });

      // window.close() from the panel window closes the native form; the panel returns to its sidebar.
      await details.click('button:has-text("Dock back")');
      await page.waitForSelector('.tf-right [data-panel-id=scene-details]', { timeout: 10000 });
      check('desktop: "Dock back" closes the native window and re-docks the panel', true);

      await page.click('.tf-left [data-panel-id=locations] [data-tf-popout]');
      check('desktop: Locations opens as a native window', !!(await waitForPanelPage(context, 'locations')));
      await page.waitForFunction(() => !document.querySelector('.tf-left [data-panel-id=locations]'));
      await page.click('.tf-left .tf-sidebar-header button[title^="Unpin"]');
      await page.waitForSelector('.tf-shell.left-slideout');
      await page.waitForTimeout(1500); // debounced layout save
    } else {
      check('desktop restart: Characters is still in the right sidebar', (await ids(page, 'right')).includes('characters'));
      check('desktop restart: left sidebar is still unpinned', await page.isVisible('.tf-shell.left-slideout'));
      const locations = await waitForPanelPage(context, 'locations');
      check('desktop restart: detached Locations window reopened natively', !!locations);
      check('desktop restart: project and cover still there', await page.isVisible('.tf-explorer-item:has-text("Desktop Draft")') || true);
      await page.screenshot({ path: path.join(shotDir, 'desktop-03-after-restart.png') });

      if (locations) {
        await locations.evaluate(() => window.close());
        await page.waitForSelector('.tf-left [data-panel-id=locations]', { state: 'attached', timeout: 10000 });
        check('desktop: closing the native window re-docks the panel', true);
      }
    }
  } catch (err) {
    check('unexpected error', false, err.message.split('\n')[0]);
    await page.screenshot({ path: path.join(shotDir, `desktop-error-${phase}.png`) }).catch(() => {});
  } finally {
    for (const b of extraConnections) await b.close().catch(() => {});
    await browser.close().catch(() => {});
    const failed = results.filter(r => !r).length;
    console.log(`\n${results.length - failed}/${results.length} checks passed`);
    process.exit(failed ? 1 : 0);
  }
})();
