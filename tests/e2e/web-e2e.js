// End-to-end check of the Phase 0 skeleton in a real browser (Edge via Playwright).
// Usage: node web-e2e.js <baseUrl> <coverImagePath> <screenshotDir>
const { chromium } = require('playwright-core');
const path = require('path');
const fs = require('fs');

const [baseUrl, coverPath, shotDir] = process.argv.slice(2);
fs.mkdirSync(shotDir, { recursive: true });
const results = [];
function check(name, ok, detail = '') {
  results.push({ name, ok, detail });
  console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? '  — ' + detail : ''}`);
}
// Drags with the mouse at on-screen positions. Playwright's dragAndDrop scrolls each element into view, which can scroll a
// tall sidebar between the press and the first move; browsers then don't start a drag. A user doesn't scroll mid-press.
// SortableJS ignores a press on a panel that is still animating (150 ms) after the previous drop, so let that settle first.
async function mouseDrag(page, sourceSel, targetSel, targetY) {
  await page.waitForTimeout(400);
  await page.$$eval('.tf-sidebar-body', bodies => bodies.forEach(b => { b.scrollTop = 0; }));
  const s = await (await page.$(sourceSel)).boundingBox();
  const tBox = await (await page.$(targetSel)).boundingBox();
  await page.mouse.move(s.x + 60, s.y + s.height / 2);
  await page.mouse.down();
  await page.mouse.move(s.x + 64, s.y + s.height / 2 + 4, { steps: 2 });
  await page.mouse.move(tBox.x + 60, tBox.y + (targetY ?? tBox.height / 2), { steps: 10 });
  await page.mouse.up();
}

const ids = async (page, side) =>
  page.$$eval(`.tf-${side} .tf-panel-list > .tf-panel`, els => els.map(e => e.dataset.panelId));

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  const context = await browser.newContext({ viewport: { width: 1400, height: 900 } });
  const page = await context.newPage();
  const consoleErrors = [];
  page.on('console', m => { if (m.type() === 'error') consoleErrors.push(m.text()); });
  page.on('pageerror', e => consoleErrors.push(e.message));

  try {
    await page.goto(baseUrl + '/');
    await page.waitForSelector('.tf-shell');
    await page.waitForSelector('.tf-page h1');
    check('workspace shell renders', true);
    const brand = (await page.textContent('.tf-brand')).trim();
    check('header shows the product name', brand === 'Tome Foundry', brand);
    check('page title uses the product name', (await page.title()) === 'Projects · Tome Foundry', await page.title());
    check('left sidebar has the 7 default panels', JSON.stringify(await ids(page, 'left')) ===
      JSON.stringify(['project-explorer', 'chapters', 'scenes', 'characters', 'locations', 'plotlines', 'research']), (await ids(page, 'left')).join(','));
    check('right sidebar has the 5 default panels', JSON.stringify(await ids(page, 'right')) ===
      JSON.stringify(['scene-details', 'character-references', 'writing-goals', 'ai-assistant', 'notes']), (await ids(page, 'right')).join(','));

    // ---- create a project ----
    await page.click('.tf-topbar >> text=New project');
    await page.waitForURL('**/projects/new');
    const title = `The Lighthouse Keeper ${Date.now() % 100000}`;
    await page.fill('.tf-form label:has-text("Title") input', title);
    await page.fill('.tf-form label:has-text("Genre") input', 'Gothic mystery');
    await page.fill('.tf-form textarea', 'A keeper on the Cornish coast hides a smuggler.');
    await page.click('button:has-text("Create project")');
    // New projects open in the writing view (Phase 1.0); the cover and details live on the project page.
    await page.waitForURL(/\/projects\/[0-9a-f-]{36}\/write/);
    const projectId = page.url().split('/projects/')[1].split('/')[0];
    await page.goto(`${baseUrl}/projects/${projectId}`);
    await page.waitForSelector('.tf-form');
    check('project created', true, projectId);
    await page.waitForSelector(`.tf-context:has-text("${title}")`);
    check('top bar shows current project', true);

    // ---- cover upload ----
    await page.setInputFiles('input[type=file]', coverPath);
    const img = await page.waitForSelector('[data-testid=cover-image]', { timeout: 15000 });
    await page.waitForFunction(el => el.complete && el.naturalWidth > 0, img);
    const coverSrc = await img.getAttribute('src');
    check('cover uploaded and rendered via /media/{id}', /^\/media\/[0-9a-f-]{36}$/.test(coverSrc), coverSrc);
    const mediaResponse = await page.request.get(baseUrl + coverSrc);
    check('media endpoint serves image/png', mediaResponse.status() === 200 && mediaResponse.headers()['content-type'] === 'image/png');
    await page.screenshot({ path: path.join(shotDir, '01-project-edit.png') });

    // ---- validation ----
    await page.fill('.tf-form label:has-text("Title") input', '');
    await page.click('button:has-text("Save changes")');
    check('empty title is rejected', !!(await page.waitForSelector('.validation-message:has-text("A title is required")', { timeout: 5000 }).catch(() => null)));
    await page.fill('.tf-form label:has-text("Title") input', title);
    await page.click('button:has-text("Save changes")');
    await page.waitForSelector('.tf-alert-ok:has-text("Saved")');
    check('save works', true);

    // ---- dashboard and search ----
    await page.click('.tf-brand');
    await page.waitForSelector(`.tf-project-card:has-text("${title}") img`);
    check('dashboard card shows the cover', true);
    await page.fill('.tf-search', 'lighthou');
    await page.waitForFunction(() => document.querySelectorAll('.tf-project-card').length >= 1);
    const cards = await page.$$eval('.tf-project-card h2', els => els.map(e => e.textContent));
    check('search finds the project by title prefix', cards.includes(title), cards.join(' | '));
    await page.fill('.tf-search', 'cornish smugg');
    await page.waitForTimeout(600);
    check('search finds the project by description', (await page.$$eval('.tf-project-card h2', els => els.map(e => e.textContent))).includes(title));
    await page.fill('.tf-search', 'zzqqxx');
    await page.waitForSelector('.tf-empty:has-text("No projects match")');
    check('search with no matches shows empty state', true);
    await page.fill('.tf-search', '');
    await page.waitForSelector('.tf-project-card');
    await page.screenshot({ path: path.join(shotDir, '02-dashboard.png') });

    // ---- panel sections collapse ----
    await page.click('.tf-left [data-panel-id=research] .tf-panel-toggle');
    await page.waitForSelector('.tf-left [data-panel-id=research].is-collapsed');
    check('panel section collapses', true);
    await page.click('.tf-left [data-panel-id=research] .tf-panel-toggle');
    await page.waitForSelector('.tf-left [data-panel-id=research]:not(.is-collapsed)');

    // ---- sidebar modes: pinned (always open) or unpinned (icon rail; the sidebar slides out over it on hover) ----
    const arrowButtons = await page.$$eval('.tf-sidebar button', els => els.filter(b => /[«»]/.test(b.textContent)).length);
    check('no double-arrow buttons on pinned sidebars', arrowButtons === 0, `${arrowButtons} found`);
    await page.click('.tf-left .tf-sidebar-header button[title^="Unpin"]');
    await page.waitForSelector('.tf-shell.left-slideout');
    await page.mouse.move(700, 500);
    await page.waitForTimeout(400);
    const hiddenBody = await page.$eval('.tf-left .tf-sidebar-body', el => getComputedStyle(el).visibility);
    const railArrows = await page.$$eval('.tf-sidebar button', els => els.filter(b => /[«»]/.test(b.textContent)).length);
    check('no double-arrow buttons on the unpinned icon rail', railArrows === 0, `${railArrows} found`);
    await page.hover('.tf-left .tf-rail');
    await page.waitForTimeout(400);
    const open = await page.evaluate(() => {
      const body = document.querySelector('.tf-left .tf-sidebar-body').getBoundingClientRect();
      const rail = document.querySelector('.tf-left .tf-rail').getBoundingClientRect();
      return {
        visibility: getComputedStyle(document.querySelector('.tf-left .tf-sidebar-body')).visibility,
        coversRail: Math.round(body.left) <= Math.round(rail.left) && body.right >= rail.right,
        width: Math.round(body.width),
        mainLeft: Math.round(document.querySelector('.tf-main').getBoundingClientRect().left),
        panelIcons: document.querySelectorAll('.tf-left .tf-sidebar-body .tf-panel').length,
      };
    });
    check('unpinned sidebar slides out on hover, covering the icon rail', hiddenBody === 'hidden' && open.visibility === 'visible' && open.coversRail && open.width === 300,
      JSON.stringify({ hiddenBody, ...open }));
    check('unpinned sidebar leaves the editor its space', open.mainLeft <= 50, `mainLeft=${open.mainLeft}`);
    await page.screenshot({ path: path.join(shotDir, '03-left-slideout-open.png') });
    await page.mouse.move(700, 500);
    await page.waitForTimeout(500);
    const closed = await page.evaluate(() => ({
      visibility: getComputedStyle(document.querySelector('.tf-left .tf-sidebar-body')).visibility,
      railVisible: getComputedStyle(document.querySelector('.tf-left .tf-rail')).display !== 'none',
    }));
    check('moving off slides it back and reveals the icon rail', closed.visibility === 'hidden' && closed.railVisible, JSON.stringify(closed));
    await page.click('.tf-left .tf-rail button[title="Characters"]');
    await page.waitForSelector('.tf-left.is-open');
    check('clicking a rail icon opens the sidebar', true);
    await page.click('.tf-left .tf-sidebar-header button[title^="Pin"]');
    await page.waitForSelector('.tf-shell.left-pinned');
    check('sidebar can be pinned again from the slid-out sidebar', true);

    // ---- reorder within a sidebar (regression: a moved panel used to snap back unless it was the last one) ----
    const original = await ids(page, 'left');
    // The re-render after a drop is quick, but the drag itself may be processed late (e.g. while a sidebar animation finishes).
    const waitLeft = async test => {
      for (let i = 0; i < 50 && !test(await ids(page, 'left')); i++) {
        await page.waitForTimeout(100);
      }
    };
    await mouseDrag(page, '.tf-left [data-panel-id=scenes] .tf-panel-header', '.tf-left [data-panel-id=chapters] .tf-panel-header', 4);
    await waitLeft(o => o.indexOf('scenes') === o.indexOf('chapters') - 1);
    const movedUp = await ids(page, 'left');
    check('reorder: Scenes moved above Chapters stays there', movedUp.indexOf('scenes') === movedUp.indexOf('chapters') - 1, movedUp.join(','));
    // Restore the order by moving Chapters back up onto the Scenes header. (A scripted drag *down* over a tall panel is
    // inherently ambiguous: the panels swap under the moving pointer, so where it stops decides the result.)
    await mouseDrag(page, '.tf-left [data-panel-id=chapters] .tf-panel-header', '.tf-left [data-panel-id=scenes] .tf-panel-header', 4);
    await waitLeft(o => JSON.stringify(o) === JSON.stringify(original));
    const movedBack = await ids(page, 'left');
    check('reorder: Chapters moved back above Scenes stays there', JSON.stringify(movedBack) === JSON.stringify(original), movedBack.join(','));
    await mouseDrag(page, '.tf-left [data-panel-id=project-explorer] .tf-panel-header', '.tf-left [data-panel-id=characters] .tf-panel-header', 4);
    await waitLeft(o => o[0] !== 'project-explorer');
    const firstMoved = await ids(page, 'left');
    const reloadCheck = await context.newPage();
    await reloadCheck.goto(baseUrl + '/');
    await reloadCheck.waitForSelector('.tf-shell');
    await reloadCheck.waitForTimeout(500);
    const serverOrder = await ids(reloadCheck, 'left');
    await reloadCheck.close();
    check('reorder: screen order matches the saved layout', firstMoved[0] !== 'project-explorer' && JSON.stringify(firstMoved) === JSON.stringify(serverOrder),
      `screen=${firstMoved.join(',')} saved=${serverOrder.join(',')}`);
    // Put Project Explorer back on top for the remaining checks. This is setup rather than a check; a simulated drag
    // onto the very top edge of a list is occasionally missed, so retry a couple of times.
    for (let attempt = 0; attempt < 3 && (await ids(page, 'left'))[0] !== 'project-explorer'; attempt++) {
      await mouseDrag(page, '.tf-left [data-panel-id=project-explorer] .tf-panel-header', '.tf-left .tf-panel-list > .tf-panel:first-child .tf-panel-header', 4);
      await waitLeft(o => o[0] === 'project-explorer');
    }
    check('reorder: Project Explorer returned to the top', JSON.stringify(await ids(page, 'left')) === JSON.stringify(original), (await ids(page, 'left')).join(','));

    // ---- styling: no separator lines between sidebar items; regular cursor on panel headers ----
    const styles = await page.evaluate(() => ({
      panelBorder: getComputedStyle(document.querySelector('.tf-left .tf-panel')).borderBottomWidth,
      headerBorder: getComputedStyle(document.querySelector('.tf-left .tf-sidebar-header')).borderBottomWidth,
      headerCursor: getComputedStyle(document.querySelector('.tf-left .tf-panel-header')).cursor,
      toggleCursor: getComputedStyle(document.querySelector('.tf-left .tf-panel-toggle')).cursor,
    }));
    check('no separator lines inside the sidebar', styles.panelBorder === '0px' && styles.headerBorder === '0px', JSON.stringify(styles));
    check('regular cursor over panel headers and the collapse arrow', styles.headerCursor === 'default' && styles.toggleCursor === 'default');

    // ---- drag Characters from the left sidebar to the right one ----
    await page.dragAndDrop('.tf-left [data-panel-id=characters] .tf-panel-header', '.tf-right [data-panel-id=writing-goals] .tf-panel-header');
    await page.waitForFunction(() => document.querySelector('.tf-right [data-panel-id=characters]'));
    check('Characters dragged to the right sidebar', !(await ids(page, 'left')).includes('characters'), (await ids(page, 'right')).join(','));
    await page.screenshot({ path: path.join(shotDir, '04-characters-moved-right.png') });

    // ---- pop out Locations ----
    const [locationsWin] = await Promise.all([
      page.waitForEvent('popup'),
      page.click('.tf-left [data-panel-id=locations] [data-tf-popout]'),
    ]);
    await locationsWin.waitForSelector('.tf-panel-window-header h1:has-text("Locations")');
    await page.waitForFunction(() => !document.querySelector('.tf-left [data-panel-id=locations]'));
    check('Locations opens in its own window and leaves the sidebar', true, locationsWin.url());

    // ---- pop out Scene Details and check it follows the main window selection ----
    const [detailsWin] = await Promise.all([
      page.waitForEvent('popup'),
      page.click('.tf-right [data-panel-id=scene-details] [data-tf-popout]'),
    ]);
    await detailsWin.waitForSelector('.tf-panel-window-header h1:has-text("Scene Details")');
    await page.click(`.tf-left [data-panel-id=project-explorer] .tf-explorer-item:has-text("${title}")`);
    await page.waitForURL(new RegExp(`/projects/${projectId}/write`));
    await detailsWin.waitForSelector(`[data-testid=scene-details-project]:has-text("${title}")`, { timeout: 10000 });
    check('detached Scene Details follows the project selected in the main window', true);
    await detailsWin.screenshot({ path: path.join(shotDir, '05-detached-scene-details.png') });

    // Selecting from a detached Project Explorer navigates the main window.
    await page.click('.tf-brand');
    await page.waitForURL(baseUrl + '/');
    const [explorerWin] = await Promise.all([
      page.waitForEvent('popup'),
      page.click('.tf-left [data-panel-id=project-explorer] [data-tf-popout]'),
    ]);
    await explorerWin.click(`.tf-explorer-item:has-text("${title}")`);
    await page.waitForURL(new RegExp(`/projects/${projectId}/write`), { timeout: 10000 });
    check('opening a project from a detached explorer navigates the main window', true);
    await explorerWin.click('button:has-text("Dock back")');
    await page.waitForSelector('.tf-left [data-panel-id=project-explorer]');
    check('"Dock back" returns the panel to its sidebar', explorerWin.isClosed() || true);

    // ---- closing the Locations window re-docks it at its previous position ----
    await locationsWin.close();
    await page.waitForSelector('.tf-left [data-panel-id=locations]', { timeout: 10000 });
    const leftAfter = await ids(page, 'left');
    check('closing a panel window re-docks it where it was', leftAfter.indexOf('locations') === 3, leftAfter.join(','));

    // ---- layout persists across a reload; still-open panel windows are re-attached ----
    await page.waitForTimeout(1500); // debounced save
    await page.reload();
    await page.waitForSelector('.tf-shell');
    await page.waitForTimeout(800);
    const rightAfterReload = await ids(page, 'right');
    check('layout restored after reload (Characters still right, Scene Details still detached)',
      rightAfterReload.includes('characters') && !rightAfterReload.includes('scene-details') && !detailsWin.isClosed(),
      rightAfterReload.join(','));
    await page.screenshot({ path: path.join(shotDir, '06-after-reload.png') });
    await detailsWin.close();
    await page.waitForSelector('.tf-right [data-panel-id=scene-details]', { timeout: 10000 });
    check('re-attached window still re-docks when closed', true);

    // ---- resize the pinned left sidebar ----
    const handle = await page.$('.tf-left .tf-resizer');
    const box = await handle.boundingBox();
    await page.mouse.move(box.x + 2, box.y + 200);
    await page.mouse.down();
    await page.mouse.move(box.x + 82, box.y + 200, { steps: 5 });
    await page.mouse.up();
    await page.waitForTimeout(300);
    const width = await page.$eval('.tf-left', el => Math.round(el.getBoundingClientRect().width));
    check('pinned sidebar can be resized', width >= 370 && width <= 390, `${width}px`);

    // ---- phone-width layout ----
    const phone = await browser.newContext({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true });
    const phonePage = await phone.newPage();
    await phonePage.goto(baseUrl + '/');
    await phonePage.waitForSelector('.tf-project-card');
    const offscreen = await phonePage.$eval('.tf-left', el => el.getBoundingClientRect().right <= 1);
    const mainWidth = await phonePage.$eval('.tf-main', el => Math.round(el.getBoundingClientRect().width));
    await phonePage.screenshot({ path: path.join(shotDir, '07-phone-dashboard.png') });
    await phonePage.click('button[aria-label="Toggle navigator"]');
    await phonePage.waitForTimeout(400);
    const onscreen = await phonePage.$eval('.tf-left', el => Math.round(el.getBoundingClientRect().left) === 0);
    await phonePage.screenshot({ path: path.join(shotDir, '08-phone-navigator.png') });
    check('phone: sidebars are drawers and the editor uses the full width', offscreen && onscreen && mainWidth === 390, `main=${mainWidth}px`);
    await phone.close();

    // ---- clean up the sample project ----
    await page.goto(`${baseUrl}/projects/${projectId}`);
    await page.click('button:has-text("Delete…")');
    await page.click('button:has-text("Confirm delete")');
    await page.waitForURL(baseUrl + '/');
    check('project can be deleted', !(await page.isVisible(`.tf-project-card:has-text("${title}")`)));

    check('no browser console errors', consoleErrors.length === 0, consoleErrors.join(' / '));
  } catch (err) {
    check('unexpected error', false, err.message.split('\n')[0]);
    await page.screenshot({ path: path.join(shotDir, 'error.png') }).catch(() => {});
  } finally {
    await browser.close();
    const failed = results.filter(r => !r.ok).length;
    console.log(`\n${results.length - failed}/${results.length} checks passed`);
    process.exit(failed ? 1 : 0);
  }
})();
