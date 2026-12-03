// Phase 1.0 end-to-end checks: projects, manuscript structure, editor and workspace, in a real browser (Edge).
// Usage: node phase1-e2e.js <baseUrl> <screenshotDir>
const { chromium } = require('playwright-core');
const path = require('path');
const fs = require('fs');

const [baseUrl, shotDir] = process.argv.slice(2);
fs.mkdirSync(shotDir, { recursive: true });
const results = [];
const check = (name, ok, detail = '') => {
  results.push({ name, ok });
  console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? '  — ' + detail : ''}`);
};
const sleep = ms => new Promise(r => setTimeout(r, ms));

// Drags with the mouse at on-screen positions after bringing the source into view (Playwright's dragAndDrop scrolls
// between press and move inside scrollable sidebars, which browsers treat as a cancelled drag).
async function mouseDrag(page, sourceSel, targetSel, targetY) {
  await page.waitForTimeout(400); // SortableJS ignores a press on an item still animating after the previous drop
  await page.locator(sourceSel).scrollIntoViewIfNeeded();
  const s = await page.locator(sourceSel).boundingBox();
  const t = await page.locator(targetSel).boundingBox();
  await page.mouse.move(s.x + 40, s.y + s.height / 2);
  await page.mouse.down();
  await page.mouse.move(s.x + 44, s.y + s.height / 2 + 4, { steps: 2 });
  await page.mouse.move(t.x + 40, t.y + (targetY ?? t.height / 2), { steps: 10 });
  await page.mouse.up();
}

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  const context = await browser.newContext({ viewport: { width: 1500, height: 950 } });
  const page = await context.newPage();
  const consoleErrors = [];
  page.on('console', m => { if (m.type() === 'error') consoleErrors.push(m.text()); });
  page.on('pageerror', e => consoleErrors.push(e.message));
  page.on('dialog', d => d.accept());

  const prose = (scope = page) => scope.locator('.tf-pane').first().locator('.tf-prose');
  const tree = () => page.$$eval('[data-testid=manuscript-tree] .tf-tree-row .tf-tree-title', els => els.map(e => e.textContent.trim()));
  const treeRow = title => page.locator(`[data-testid=manuscript-tree] .tf-tree-row:has(.tf-tree-title:text-is("${title}"))`);
  const waitSaved = async () => {
    await page.waitForFunction(() => document.querySelector('[data-testid=save-state]')?.textContent.includes('All changes saved'), null, { timeout: 15000 });
  };
  // Toolbar commands refocus the editor after a round trip to the server; wait for it like a writer would.
  const editorFocused = () => page.waitForFunction(() => document.activeElement?.classList.contains('ProseMirror'));
  const tabs = () => page.$$eval('.tf-tab-title', els => els.map(e => e.textContent.trim().replace(/^\S+\s/, '')));

  try {
    // ---- project → writing view with the default manuscript ----
    await page.goto(baseUrl + '/projects/new');
    await page.fill('.tf-form label:has-text("Title") input', 'The Glass Harbour');
    await page.click('button:has-text("Create project")');
    await page.waitForURL(/\/write\?doc=/);
    await prose().waitFor();
    check('new project opens in the writing view', true);
    check('default manuscript structure', JSON.stringify(await tree()) === JSON.stringify(
      ['Front Matter', 'Title Page', 'Manuscript', 'Chapter 1', 'Scene 1', 'Back Matter', 'About the Author']), (await tree()).join(' | '));
    check('Scene 1 is open as a tab', JSON.stringify(await tabs()) === '["Scene 1"]', (await tabs()).join(','));

    // ---- typing, formatting and autosave ----
    await prose().click();
    await page.keyboard.type('The harbour was made of glass. ');
    await page.keyboard.press('Control+b');
    await page.keyboard.type('Nobody');
    await page.keyboard.press('Control+b');
    await page.keyboard.type(' remembered who built it.');
    await page.keyboard.press('Enter');
    await page.keyboard.type('A storm came.');
    await page.selectOption('[aria-label="Heading level"]', '2');
    await editorFocused();
    await page.keyboard.press('Enter');
    await page.keyboard.type('Waves broke against the walls.');
    await page.click('[aria-label="Center"]');
    await editorFocused();
    await page.selectOption('[aria-label="Font size"]', '14pt');
    await editorFocused();
    await page.keyboard.type(' Bigger.');
    await waitSaved();
    let html = await prose().innerHTML();
    check('bold, heading, alignment and font size apply', html.includes('<strong>Nobody</strong>') && html.includes('<h2') && html.includes('text-align: center') && html.includes('font-size: 14pt'),
      html.slice(0, 160));
    const status = await page.textContent('.tf-statusbar');
    check('status bar shows document, chapter and manuscript word counts', /20 words/.test(status) && /Chapter 1: 20/.test(status) && /Manuscript: 20 words/.test(status), status.replace(/\s+/g, ' '));
    await page.reload();
    await prose().waitFor();
    await page.waitForFunction(() => document.querySelector('.tf-pane .tf-prose')?.textContent.includes('Bigger'));
    html = await prose().innerHTML();
    check('text and formatting survive a reload (autosave)', html.includes('<strong>Nobody</strong>') && html.includes('<h2') && html.includes('font-size: 14pt'));
    check('tree shows word counts', (await treeRow('Scene 1').textContent()).includes('20'));

    // ---- structure: add chapter and scenes ----
    await page.click('.tf-tree-toolbar button:has-text("+ Chapter")');
    await page.waitForFunction(() => [...document.querySelectorAll('.tf-tab-title')].some(t => t.textContent.includes('Chapter 2')));
    await page.click('.tf-tree-toolbar button:has-text("+ Scene")');
    await page.waitForFunction(() => [...document.querySelectorAll('[data-testid=manuscript-tree] .tf-tree-title')].filter(t => t.textContent.trim() === 'Scene 1').length === 2);
    check('adds Chapter 2 and a scene inside it, opening each', JSON.stringify(await tree()) === JSON.stringify(
      ['Front Matter', 'Title Page', 'Manuscript', 'Chapter 1', 'Scene 1', 'Chapter 2', 'Scene 1', 'Back Matter', 'About the Author']), (await tree()).join(' | '));

    // ---- rename via the item menu ----
    const ch2Scene = page.locator('[data-testid=manuscript-tree] .tf-tree-item:has(> .tf-tree-row .tf-tree-title:text-is("Chapter 2")) .tf-tree-children .tf-tree-row').first();
    await ch2Scene.hover();
    await ch2Scene.locator('.tf-tree-more').click();
    await page.click('.tf-menu button:has-text("Rename")');
    await page.fill('.tf-tree-rename', 'The Storm');
    await page.keyboard.press('Enter');
    await page.waitForFunction(() => [...document.querySelectorAll('.tf-tab-title')].some(t => t.textContent.includes('The Storm')));
    check('rename from the tree updates tree and tab', (await tree()).includes('The Storm'));

    // ---- drag: move Scene 1 from Chapter 1 into Chapter 2 (before "The Storm") ----
    await page.dragAndDrop('[data-testid=manuscript-tree] .tf-tree-row:has(.tf-tree-title:text-is("Scene 1"))', '[data-testid=manuscript-tree] .tf-tree-row:has(.tf-tree-title:text-is("The Storm"))', { targetPosition: { x: 60, y: 4 } });
    await page.waitForFunction(() => {
      const t = [...document.querySelectorAll('[data-testid=manuscript-tree] .tf-tree-row .tf-tree-title')].map(e => e.textContent.trim());
      return t.indexOf('Scene 1') > t.indexOf('Chapter 2');
    }, null, { timeout: 8000 }).catch(() => {});
    const afterDrag = await tree();
    check('drag a scene into another chapter', afterDrag.indexOf('Scene 1') > afterDrag.indexOf('Chapter 2') && afterDrag.indexOf('Scene 1') < afterDrag.indexOf('The Storm'), afterDrag.join(' | '));
    await page.reload();
    await prose().waitFor();
    check('the move is saved', JSON.stringify(await tree()) === JSON.stringify(afterDrag));

    // ---- illegal move is refused with a message ----
    // After the reload, wait until the tree's lists are draggable (bound just after the panel renders).
    await page.waitForFunction(() => {
      const lists = [...document.querySelectorAll('[data-testid=manuscript-tree] .tf-tree-children')];
      return lists.length > 0 && lists.every(l => l.__tfSortable);
    });
    await page.dragAndDrop('[data-testid=manuscript-tree] .tf-tree-row:has(.tf-tree-title:text-is("Title Page"))', '[data-testid=manuscript-tree] .tf-tree-row:has(.tf-tree-title:text-is("The Storm"))', { targetPosition: { x: 60, y: 4 } });
    const refused = await page.waitForSelector('.tf-tree-panel .tf-alert-error', { timeout: 8000 }).then(e => e.textContent()).catch(() => '');
    check('moving a page into the manuscript is refused', /Pages belong in front or back matter/.test(refused), refused);
    check('tree unchanged after refused move', JSON.stringify(await tree()) === JSON.stringify(afterDrag));

    // ---- scene details: status and summary; scenes panel ----
    await treeRow('The Storm').click();
    await page.waitForFunction(() => document.querySelector('[data-testid=scene-details-title]')?.value === 'The Storm');
    await page.selectOption('[data-testid=scene-details-status]', 'Drafted');
    await page.fill('[data-testid=scene-details-summary]', 'The harbour cracks.');
    await page.locator('[data-testid=scene-details-summary]').blur();
    await page.waitForSelector('[data-testid=manuscript-tree] .tf-tree-row:has(.tf-tree-title:text-is("The Storm")) .tf-status-drafted');
    check('status from Scene Details shows in the tree', true);
    const scenes = await page.$$eval('[data-testid=scene-list] .tf-scene-title', els => els.map(e => e.textContent.trim()));
    check('Scenes panel lists the chapter\'s scenes', JSON.stringify(scenes) === '["Scene 1","The Storm"]', scenes.join(','));
    await mouseDrag(page, '[data-testid=scene-list] [data-item-id]:has(.tf-scene-title:text-is("The Storm"))', '[data-testid=scene-list] [data-item-id]:has(.tf-scene-title:text-is("Scene 1"))', 4);
    await page.waitForFunction(() => document.querySelector('[data-testid=scene-list] .tf-scene-title')?.textContent.trim() === 'The Storm', null, { timeout: 8000 }).catch(() => {});
    const reordered = await page.$$eval('[data-testid=scene-list] .tf-scene-title', els => els.map(e => e.textContent.trim()));
    check('reorder scenes in the Scenes panel', JSON.stringify(reordered) === '["The Storm","Scene 1"]', reordered.join(','));

    // ---- find and replace ----
    await treeRow('Scene 1').click();
    await page.waitForFunction(() => document.querySelector('.tf-pane .tf-prose')?.textContent.includes('glass'));
    await prose().click();
    await page.keyboard.press('Control+f');
    await page.waitForSelector('.tf-findbar');
    await page.fill('.tf-findbar input[type=search]', 'glass');
    await page.waitForFunction(() => document.querySelector('.tf-find-count')?.textContent.includes('1 of 1'));
    check('find highlights matches', await page.locator('.tf-prose .tf-find-current').count() === 1);
    await page.click('.tf-findbar button:has-text("Replace…")');
    await page.fill('.tf-findbar input[placeholder="Replace with"]', 'crystal');
    await page.click('.tf-findbar button:has-text("Replace all")');
    await page.waitForFunction(() => document.querySelector('.tf-pane .tf-prose')?.textContent.includes('made of crystal'));
    check('replace all', true);
    await page.click('.tf-findbar [aria-label="Close find"]');
    await page.waitForSelector('.tf-findbar', { state: 'detached' }); // closing it shifts the text up

    // ---- split at the cursor, then merge back ----
    await waitSaved();
    // Put the caret at the start of the heading. The text can still shift as the find bar closes, so confirm where the
    // caret landed (a click on the next paragraph would split there instead).
    const caretAtHeadingStart = () => page.evaluate(() => {
      const sel = window.getSelection();
      return document.activeElement?.classList.contains('ProseMirror') && sel.anchorOffset === 0 &&
        !!sel.anchorNode?.parentElement?.closest('.tf-pane .tf-prose h2');
    });
    for (let attempt = 0; attempt < 5; attempt++) {
      await prose().locator('h2').click({ position: { x: 2, y: 8 } });
      await page.keyboard.press('Home');
      await page.waitForTimeout(300); // the editor picks up the new caret position from the browser's selection
      if (await caretAtHeadingStart()) break;
    }
    check('caret placed at the start of the heading before splitting', await caretAtHeadingStart());
    await page.click('[aria-label="Split at the cursor"]');
    await page.waitForFunction(() => [...document.querySelectorAll('[data-testid=manuscript-tree] .tf-tree-title')].some(t => t.textContent.includes('Scene 1 (continued)')));
    await page.waitForFunction(() => !document.querySelector('.tf-pane .tf-prose')?.textContent.includes('A storm came'), null, { timeout: 8000 }).catch(() => {});
    const kept = await prose().textContent();
    check('split at the cursor creates "Scene 1 (continued)" and keeps the first part', !kept.includes('A storm came') && kept.includes('remembered'), kept.slice(-40));
    await page.click('[aria-label="Merge with next"]');
    await page.waitForFunction(() => ![...document.querySelectorAll('[data-testid=manuscript-tree] .tf-tree-title')].some(t => t.textContent.includes('(continued)')));
    await page.waitForFunction(() => document.querySelector('.tf-pane .tf-prose')?.textContent.includes('A storm came'));
    check('merge with next joins them again', true);

    // ---- history, split screen and continuous view ----
    await treeRow('The Storm').click();
    await page.waitForFunction(() => document.querySelector('[data-testid=scene-details-title]')?.value === 'The Storm');
    await page.keyboard.press('Alt+ArrowLeft');
    await page.waitForFunction(() => document.querySelector('[data-testid=scene-details-title]')?.value === 'Scene 1');
    check('Alt+← goes back to the previous document', true);
    await page.keyboard.press('Alt+ArrowRight');
    await page.waitForFunction(() => document.querySelector('[data-testid=scene-details-title]')?.value === 'The Storm');
    check('Alt+→ goes forward again', true);
    await page.click('[aria-label="Split screen"]');
    await page.waitForFunction(() => document.querySelectorAll('.tf-pane .tf-prose').length === 2);
    check('split screen shows two documents side by side', true);
    await page.screenshot({ path: path.join(shotDir, 'p1-split.png') });
    await page.click('[aria-label="Split screen"]');
    await page.click('[aria-label="Continuous view"]');
    await page.waitForSelector('.tf-continuous');
    const continuousTitles = await page.$$eval('.tf-continuous-title', els => els.map(e => e.textContent.trim()));
    check('continuous view shows the chapter with its scenes', JSON.stringify(continuousTitles) === '["Chapter 2","The Storm","Scene 1"]', continuousTitles.join(','));
    await page.screenshot({ path: path.join(shotDir, 'p1-continuous.png') });
    await page.click('[aria-label="Continuous view"]');

    // ---- favorites, front matter pages, delete ----
    await page.click('.tf-scene-details button:has-text("Add to favorites")');
    await page.waitForSelector('.tf-tree-favorites .tf-tree-fav:has-text("The Storm")');
    check('favorites appear at the top of the tree', true);
    await page.click('.tf-tree-toolbar [aria-label="More add options"]');
    await page.click('.tf-menu-toolbar button:has-text("Dedication")');
    await page.waitForFunction(() => [...document.querySelectorAll('.tf-tab-title')].some(t => t.textContent.includes('Dedication')));
    const withPage = await tree();
    check('adds a Dedication page to front matter', withPage.indexOf('Dedication') > withPage.indexOf('Front Matter') && withPage.indexOf('Dedication') < withPage.indexOf('Manuscript'), withPage.join(' | '));
    const dedication = treeRow('Dedication');
    await dedication.hover();
    await dedication.locator('.tf-tree-more').click();
    await page.click('.tf-menu button:has-text("Delete…")');
    await page.waitForFunction(() => ![...document.querySelectorAll('[data-testid=manuscript-tree] .tf-tree-title')].some(t => t.textContent.trim() === 'Dedication'));
    await page.waitForFunction(() => ![...document.querySelectorAll('.tf-tab-title')].some(t => t.textContent.includes('Dedication')), null, { timeout: 8000 }).catch(() => {});
    check('delete removes the item and its tab', !(await tabs()).includes('Dedication'), (await tabs()).join(','));

    // ---- style sheet: a new paragraph style applies to text ----
    await treeRow('Scene 1').click();
    await page.waitForFunction(() => document.querySelector('.tf-pane .tf-prose')?.textContent.includes('crystal'));
    await page.click('[aria-label="Style sheet"]');
    await page.click('.tf-style-list button:has-text("+ New paragraph style")');
    await page.fill('.tf-style-form label:has-text("Name") input', 'Chapter Opening');
    await page.selectOption('.tf-style-form label:has-text("Alignment") select', 'Right');
    await page.click('.tf-style-form label:has-text("Small caps") input');
    await page.click('.tf-style-form button:has-text("Save style")');
    await page.waitForSelector('.tf-style-list button:has-text("Chapter Opening")');
    await page.click('.tf-dialog [aria-label="Close"]');
    await prose().locator('p').first().click();
    const styleOption = await page.$eval('[aria-label="Paragraph style"]', sel => [...sel.options].find(o => o.text === 'Chapter Opening')?.value);
    await page.selectOption('[aria-label="Paragraph style"]', styleOption);
    await page.waitForFunction(() => document.querySelector('.tf-pane .tf-prose p[data-style]'));
    const styled = await page.$eval('.tf-pane .tf-prose p[data-style]', p => ({ align: getComputedStyle(p).textAlign, caps: getComputedStyle(p).fontVariantCaps }));
    check('a custom paragraph style formats the text', styled.align === 'right' && styled.caps === 'small-caps', JSON.stringify(styled));

    // ---- settings: themes and fonts apply everywhere and persist ----
    await page.click('[data-testid=theme-toggle]');
    await page.waitForFunction(() => document.documentElement.dataset.theme === 'light');
    await page.click('[data-testid=theme-toggle]');
    await page.waitForFunction(() => document.documentElement.dataset.theme === 'dark');
    check('theme toggle cycles light and dark', true);
    await page.goto(baseUrl + '/settings');
    await page.selectOption('[data-testid=setting-editor-theme]', 'Sepia');
    await page.selectOption('[data-testid=setting-editor-font]', 'opendyslexic');
    await page.waitForFunction(() => document.documentElement.dataset.editorTheme === 'sepia');
    const previewFont = await page.$eval('.tf-settings-preview', el => getComputedStyle(el).fontFamily);
    check('settings change the writing surface and font', previewFont.includes('OpenDyslexic'), previewFont);
    await page.screenshot({ path: path.join(shotDir, 'p1-settings.png') });
    await page.goBack();
    await prose().waitFor();
    await page.reload();
    await prose().waitFor();
    const persisted = await page.evaluate(() => ({
      theme: document.documentElement.dataset.theme, editor: document.documentElement.dataset.editorTheme,
      font: getComputedStyle(document.querySelector('.tf-pane .tf-prose')).fontFamily,
    }));
    check('preferences persist after reload', persisted.theme === 'dark' && persisted.editor === 'sepia' && persisted.font.includes('OpenDyslexic'), JSON.stringify(persisted));
    await page.screenshot({ path: path.join(shotDir, 'p1-dark-sepia.png') });
    await page.goto(baseUrl + '/settings');
    await page.selectOption('[data-testid=setting-theme]', 'System');
    await page.selectOption('[data-testid=setting-editor-theme]', 'Paper');
    await page.selectOption('[data-testid=setting-editor-font]', 'literata');
    await page.goBack();
    await prose().waitFor();

    // ---- keyboard shortcuts dialog ----
    await prose().click();
    await page.keyboard.press('Control+/');
    await page.waitForSelector('.tf-dialog[aria-label="Keyboard shortcuts"]');
    check('Ctrl+/ shows the keyboard shortcuts', true);
    await page.click('.tf-dialog [aria-label="Close"]');

    // ---- detached Chapters panel opens documents in the main window ----
    const [chaptersWin] = await Promise.all([page.waitForEvent('popup'), page.click('.tf-left [data-panel-id=chapters] [data-tf-popout]')]);
    await chaptersWin.waitForSelector('[data-testid=manuscript-tree] .tf-tree-title');
    await chaptersWin.click('[data-testid=manuscript-tree] .tf-tree-row:has(.tf-tree-title:text-is("The Storm"))');
    await page.waitForFunction(() => document.querySelector('[data-testid=scene-details-title]')?.value === 'The Storm', null, { timeout: 10000 });
    check('clicking in a detached Chapters panel opens the document in the main window', /doc=/.test(page.url()));
    await chaptersWin.close();
    await page.waitForSelector('.tf-left [data-panel-id=chapters]', { state: 'attached', timeout: 10000 });

    // ---- last-chance save: leave within half a second of typing ----
    await prose().click();
    await page.keyboard.press('Control+End');
    await page.keyboard.type(' Quick words before leaving.');
    await page.goto(baseUrl + '/');
    await page.waitForSelector('.tf-project-card');
    await sleep(1500);
    await page.goBack();
    await prose().waitFor();
    await page.waitForFunction(() => document.querySelector('.tf-pane .tf-prose')?.textContent.length > 0);
    check('text typed just before leaving is not lost', (await prose().textContent()).includes('Quick words before leaving.'));

    check('no browser console errors', consoleErrors.length === 0, consoleErrors.slice(0, 3).join(' / '));
  } catch (err) {
    check('unexpected error', false, err.message.split('\n').slice(0, 8).join(' | '));
    await page.screenshot({ path: path.join(shotDir, 'p1-error.png') }).catch(() => {});
  } finally {
    await browser.close();
    const failed = results.filter(r => !r.ok).length;
    console.log(`\n${results.length - failed}/${results.length} checks passed`);
    process.exit(failed ? 1 : 0);
  }
})();
