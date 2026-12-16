// Phase 1.5 end-to-end checks: templates, outline and corkboard, Story Bible, Stash, comments, history, goals and
// tasks, quick search and the backups section, in a real browser (Edge).
// Usage: node phase15-e2e.js <baseUrl> <screenshotDir>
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

const png = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==', 'base64');
const stamp = Date.now().toString(36);
const title = `Quest ${stamp}`;
const marker = `zanzibar${stamp}`; // a word only this run writes, for search

// Drags with the mouse at on-screen positions (see phase1-e2e.js: Playwright's dragTo scrolls mid-drag inside sidebars).
async function mouseDrag(page, source, target, dx = 40) {
  await page.waitForTimeout(400); // SortableJS ignores a press on an item still animating
  await source.scrollIntoViewIfNeeded();
  const s = await source.boundingBox();
  const t = await target.boundingBox();
  await page.mouse.move(s.x + dx, s.y + s.height / 2);
  await page.mouse.down();
  await page.mouse.move(s.x + dx + 4, s.y + s.height / 2 + 4, { steps: 2 });
  await page.mouse.move(t.x + 20, t.y + t.height / 2, { steps: 12 });
  await page.waitForTimeout(300); // let SortableJS register the hover over the target, as a person's drag would
  await page.mouse.up();
}

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  const context = await browser.newContext({ viewport: { width: 1600, height: 1000 } });
  const page = await context.newPage();
  const consoleErrors = [];
  page.on('console', m => { if (m.type() === 'error') consoleErrors.push(m.text()); });
  page.on('pageerror', e => consoleErrors.push(e.message));
  page.on('dialog', d => d.accept());

  const tree = () => page.$$eval('[data-testid=manuscript-tree] .tf-tree-row .tf-tree-title', els => els.map(e => e.textContent.trim()));
  const treeRow = t => page.locator(`[data-testid=manuscript-tree] .tf-tree-row:has(.tf-tree-title:text-is("${t}"))`);
  const waitSaved = () => page.waitForFunction(
    () => document.querySelector('[data-testid=save-state]')?.textContent.includes('All changes saved'), null, { timeout: 15000 });
  const panel = id => page.locator(`[data-panel-id=${id}]`);
  const ensurePanelOpen = async id => {
    if (await panel(id).evaluate(e => e.classList.contains('is-collapsed'))) {
      await panel(id).locator('.tf-panel-toggle').click();
    }
    await panel(id).locator('.tf-panel-body').waitFor();
  };
  const pinSidebars = async () => {
    for (const label of ['Pin Navigator', 'Pin Details']) {
      const pin = page.locator(`[aria-label="${label}"]`);
      if (await pin.count()) await pin.click();
    }
  };
  const editor = () => page.locator('.tf-pane').first().locator('.tf-prose').first();
  const openFromTree = async t => {
    await treeRow(t).first().click();
    await page.waitForFunction(x => document.querySelector('.tf-doc-title')?.textContent.endsWith(x), t, { timeout: 10000 });
    await editor().waitFor();
  };

  try {
    // ---- a project from a story-structure template (catalog 1.3, 4.7–4.11) ----
    await page.goto(baseUrl + '/projects/new');
    await page.locator('[data-testid=template-chooser]').waitFor();
    const templateCount = await page.locator('.tf-template').count();
    check('the new-project form offers the blank, structure and guided templates', templateCount >= 9, `${templateCount} templates`);
    await page.fill('.tf-form label:has-text("Title") input', title);
    await page.locator('[data-testid=template-three-act] input').check();
    await page.click('.tf-form-actions button[type=submit]');
    await page.waitForURL(/\/write\?doc=/);
    const projectId = page.url().match(/projects\/([0-9a-f-]+)\/write/)[1];
    await pinSidebars();
    await ensurePanelOpen('chapters');
    await page.locator('[data-testid=manuscript-tree]').waitFor();
    // The panels show the previous project until the workspace switches to the new one.
    await page.waitForFunction(t => document.querySelector('.tf-context')?.textContent.includes(t), title);
    await page.waitForTimeout(500);
    const t1 = await tree();
    check('the Three-Act template creates acts, beats and scenes',
      t1.includes('Act I: Setup') && t1.includes('Inciting Incident') && t1.includes('Act III: Resolution') && t1.filter(x => x === 'Scene 1').length === 9,
      t1.slice(0, 8).join(' | '));
    await treeRow('Climax').click();
    await ensurePanelOpen('scene-details');
    await page.waitForFunction(() => document.querySelector('[data-testid=scene-details-title]')?.value === 'Climax', null, { timeout: 5000 }).catch(() => {});
    const climaxSummary = await page.inputValue('[data-testid=scene-details-summary]');
    check('each beat carries its guidance as the summary', climaxSummary.includes('decisive confrontation'), climaxSummary.slice(0, 60));

    // ---- Story Bible: Characters panel, profile beside the manuscript (5.1, 5.2, 5.5) ----
    await ensurePanelOpen('characters');
    await page.locator('[data-testid=characters-list] .tf-research-title').first().waitFor();
    const chars =await page.$$eval('[data-testid=characters-list] .tf-research-title', els => els.map(e => e.textContent.trim()));
    check('template characters are in the Characters panel', chars.join(',') === 'Protagonist,Antagonist', chars.join(','));
    await page.click('[data-testid=characters-add]');
    await page.locator('[data-testid=story-element]').waitFor();
    const nameBox = page.locator('[data-testid=element-name]');
    await nameBox.fill('Mara Quell');
    await nameBox.press('Tab');
    await page.fill('[data-testid=element-tagline]', 'Smuggler captain');
    await page.locator('[data-testid=element-tagline]').press('Tab');
    await page.fill('[data-field=Age]', '34');
    await page.locator('[data-field=Age]').press('Tab');
    await page.locator('[data-testid=element-upload]').setInputFiles({ name: 'mara.png', mimeType: 'image/png', buffer: png });
    await page.locator('[data-testid=element-image]').waitFor();
    await page.locator('[data-testid=story-element] .tf-prose').click();
    await page.keyboard.type(`Grew up on the docks of ${marker}.`);
    await waitSaved();
    await page.waitForFunction(() => [...document.querySelectorAll('[data-testid=characters-list] .tf-research-title')].some(e => e.textContent.includes('Mara Quell')));
    check('a new character gets a profile with fields, a picture and notes beside the manuscript', true);
    await page.screenshot({ path: path.join(shotDir, '15-01-character-beside-manuscript.png') });

    await page.click('[data-testid=story-bible-open]');
    await page.locator('[data-testid=story-bible]').waitFor();
    const bibleChars = await page.$$eval('[data-testid=bible-list] .tf-research-title', els => els.map(e => e.textContent.trim()));
    await page.click('[data-testid=bible-tab-Location]');
    await page.waitForFunction(() => [...document.querySelectorAll('[data-testid=bible-list] .tf-research-title')]
      .some(e => e.textContent.includes('ordinary world')), null, { timeout: 5000 }).catch(() => {});
    const bibleLocations = await page.$$eval('[data-testid=bible-list] .tf-research-title', els => els.map(e => e.textContent.trim()));
    check('the Story Bible page lists characters and locations', bibleChars.includes('Mara Quell') && bibleLocations.includes('The ordinary world'),
      `${bibleChars.join(',')} / ${bibleLocations.join(',')}`);
    await page.click('[data-testid=bible-tab-Object]');
    await page.click('[data-testid=bible-add]');
    await page.locator('[data-testid=element-name]').waitFor();
    check('objects, plots and themes can be added in the Story Bible', (await page.inputValue('[data-testid=element-name]')) === 'New object');
    await page.screenshot({ path: path.join(shotDir, '15-02-story-bible.png') });
    await page.goBack();
    await page.goBack();
    await page.locator('[data-testid=manuscript-tree]').waitFor();

    // ---- writing, then outline and corkboard views (3.21, 4.1, 4.3) ----
    await openFromTree('Opening');
    // "Opening" is a chapter; write in its scene.
    await treeRow('Opening').locator('xpath=..').locator('.tf-tree-row:has(.tf-tree-title:text-is("Scene 1"))').first().click();
    await editor().waitFor();
    await editor().click();
    await page.keyboard.type(`The harbour lay quiet under ${marker} skies. Nobody saw the boat come in.`);
    await waitSaved();

    await page.click('[data-testid=view-outline]');
    await page.locator('[data-testid=outline-view]').waitFor();
    const outlineRows = await page.locator('.tf-outline-row').count();
    check('the outline lists every part, chapter and scene', outlineRows >= 23, `${outlineRows} rows`);
    const firstScene = page.locator('.tf-outline-scene .tf-outline-summary textarea').first();
    await firstScene.fill('Mara arrives unseen.');
    await firstScene.press('Tab');
    await page.waitForTimeout(500);
    await page.click('[data-testid=view-corkboard]');
    await page.locator('[data-testid=corkboard-view]').waitFor();
    const acts = await page.$$eval('.tf-card .tf-card-title', els => els.map(e => e.textContent.trim()));
    check('the corkboard shows the manuscript top level as cards', acts.join('|') === 'Act I: Setup|Act II: Confrontation|Act III: Resolution', acts.join('|'));
    await page.locator('.tf-card:has-text("Act I: Setup") .tf-link-btn').click();
    await page.locator('.tf-card:has-text("Inciting Incident")').waitFor();
    const before = await page.$$eval('.tf-card .tf-card-title', els => els.map(e => e.textContent.trim()));
    await mouseDrag(page, page.locator('.tf-card:has-text("First Plot Point") footer'), page.locator('.tf-card:has-text("Opening") header'), 10);
    await page.waitForFunction(() => document.querySelector('.tf-card .tf-card-title')?.textContent.trim() === 'First Plot Point', null, { timeout: 5000 }).catch(() => {});
    const after = await page.$$eval('.tf-card .tf-card-title', els => els.map(e => e.textContent.trim()));
    check('dragging a card reorders the chapters', after[0] === 'First Plot Point' && before[0] === 'Opening', after.join('|'));
    const t2 = await tree();
    check('the Chapters tree follows the corkboard', t2.indexOf('First Plot Point') < t2.indexOf('Opening'));
    await page.screenshot({ path: path.join(shotDir, '15-03-corkboard.png') });

    // The view is saved with the layout.
    await page.reload();
    await page.locator('[data-testid=corkboard-view]').waitFor({ timeout: 15000 });
    check('the corkboard view and its place survive a reload', (await page.$$eval('.tf-card .tf-card-title', els => els.map(e => e.textContent.trim()))).includes('Inciting Incident'));
    await page.locator('.tf-card:has-text("Opening") .tf-link-btn').click();
    await page.locator('.tf-card:has-text("Scene 1") .tf-card-title').click();
    await page.waitForFunction(() => document.querySelector('.tf-pane .tf-prose')?.textContent.includes('Nobody saw the boat'), null, { timeout: 10000 }).catch(() => {});
    check('opening a card returns to the document view', await page.locator('[data-testid=view-document].is-on').count() === 1
      && (await editor().textContent()).includes('Nobody saw the boat'));

    // ---- comments on a passage (2.18, 10.5, 15.25) ----
    await page.waitForTimeout(800); // a just-opened editor puts the caret at the end once it has loaded
    await editor().click();
    await page.keyboard.press('Control+Home');
    for (let i = 0; i < 'The harbour lay quiet'.length; i++) {
      await page.keyboard.press('Shift+ArrowRight');
    }
    await page.waitForTimeout(300);
    const selected = await page.evaluate(() => getSelection().toString());
    await page.click('[data-testid=comment-add]');
    await page.locator('[data-testid=comment-dialog]').waitFor({ timeout: 5000 }).catch(async () => {
      await page.screenshot({ path: path.join(shotDir, '15-comment-debug.png') });
      throw new Error(`no comment dialog; selected "${selected}"; toast: ${await page.locator('.tf-toast').textContent().catch(() => 'none')}`);
    });
    check('the comment dialog quotes the selected passage', (await page.textContent('[data-testid=comment-dialog] .tf-comment-quote')).trim() === 'The harbour lay quiet');
    await page.fill('[data-testid=comment-text]', 'Too quiet? Add a sound.');
    await page.click('[data-testid=comment-save]');
    await page.locator('.tf-pane .tf-prose .tf-comment').first().waitFor({ timeout: 5000 });
    check('the commented passage is highlighted in the text', (await page.locator('.tf-pane .tf-prose .tf-comment').first().textContent()).includes('harbour'));
    await ensurePanelOpen('comments');
    await page.locator('[data-testid=comments-panel] [data-testid=comment-card]').first().waitFor();
    check('the Comments panel lists the comment', (await page.textContent('[data-testid=comments-panel]')).includes('Too quiet? Add a sound.'));
    await waitSaved();
    await page.screenshot({ path: path.join(shotDir, '15-04-comment.png') });
    await page.locator('[data-testid=comments-panel] [data-testid=comment-resolve]').first().click();
    await page.locator('.tf-pane .tf-prose .tf-comment').waitFor({ state: 'detached', timeout: 5000 }).catch(() => {});
    check('resolving a comment removes the highlight', await page.locator('.tf-pane .tf-prose .tf-comment').count() === 0);

    // ---- history: snapshot and restore (10.8–10.10, 16.2–16.4) ----
    await page.click('[data-testid=history-open]');
    await page.locator('[data-testid=history-dialog]').waitFor();
    await page.fill('[data-testid=history-label]', 'First draft');
    await page.click('[data-testid=history-take]');
    await page.locator('[data-testid=history-list] .tf-history-item:has-text("First draft")').waitFor();
    await page.click('[data-testid=history-dialog] [aria-label=Close]');
    await editor().click();
    await page.keyboard.press('Control+End');
    await page.keyboard.type(' A second draft sentence that will be undone.');
    await waitSaved();
    await page.click('[data-testid=history-open]');
    await page.locator('[data-testid=history-list] .tf-history-item:has-text("First draft")').click();
    await page.locator('[data-testid=history-text]').waitFor();
    check('a snapshot shows the text as it was', !(await page.textContent('[data-testid=history-text]')).includes('second draft'));
    await page.click('[data-testid=history-restore]');
    await page.locator('[data-testid=history-dialog] .tf-alert-ok').waitFor();
    await page.locator('[data-testid=history-list] .tf-history-label:has-text("Before restoring")').waitFor({ timeout: 5000 }).catch(() => {});
    const historyLabels = await page.$$eval('[data-testid=history-list] .tf-history-label', els => els.map(e => e.textContent.trim()));
    check('restoring keeps the replaced text as a snapshot', historyLabels.some(l => l.includes('Before restoring')), historyLabels.join(' | '));
    await page.click('[data-testid=history-dialog] [aria-label=Close]');
    await page.waitForFunction(() => !document.querySelector('.tf-pane .tf-prose')?.textContent.includes('second draft'), null, { timeout: 8000 }).catch(() => {});
    check('the editor shows the restored text', !(await editor().textContent()).includes('second draft'));

    // ---- goals, statistics and tasks (section 11) ----
    await ensurePanelOpen('writing-goals');
    const sessionText = await page.textContent('[data-testid=goal-session]');
    const sessionWords = parseInt(sessionText.replace(/[^0-9]/g, ''), 10);
    check('the session counts the words written', sessionWords > 10, sessionText.trim());
    await page.click('[data-testid=goal-edit]');
    await page.fill('[data-testid=goal-input-daily]', '500');
    await page.fill('[data-testid=goal-input-manuscript]', '80000');
    await page.click('[data-testid=goal-save]');
    await page.locator('[data-testid=goal-today] [role=progressbar]').waitFor();
    check('goals show progress bars', await page.locator('[data-testid=goals-panel] [role=progressbar]').count() === 2);
    check('the recent-days chart has a bar for today', await page.locator('.tf-goal-bar-slot.is-today .tf-goal-bar').evaluate(e => e.getBoundingClientRect().height > 0));
    await page.fill('[data-testid=task-new]', 'Research tide tables');
    await page.keyboard.press('Enter');
    await page.locator('[data-testid=task-list] .tf-task:has-text("Research tide tables")').waitFor();
    await page.locator('[data-testid=task-list] .tf-task:has-text("Research tide tables") input[type=checkbox]').check();
    await page.locator('[data-testid=task-list] .tf-task.is-done').waitFor();
    check('tasks can be added and ticked off', true);
    await page.screenshot({ path: path.join(shotDir, '15-05-goals.png') });

    // ---- Stash and recovery (3.11, 7.19, 7.20, 16.17) ----
    await treeRow('Climax').locator('.tf-tree-more').click();
    await page.click('[data-testid=tree-stash]');
    await page.waitForFunction(() => ![...document.querySelectorAll('[data-testid=manuscript-tree] .tf-tree-title')].some(e => e.textContent.trim() === 'Climax'));
    await ensurePanelOpen('stash');
    await page.locator('[data-testid=stash-nodes]:has-text("Climax")').waitFor();
    check('"Move to the Stash" takes a chapter out of the manuscript into the Stash', true);
    await page.locator('[data-testid=stash-nodes] li:has-text("Climax") [data-testid=stash-unstash]').click();
    await page.waitForFunction(() => [...document.querySelectorAll('[data-testid=manuscript-tree] .tf-tree-title')].some(e => e.textContent.trim() === 'Climax'));
    check('"Put back" returns it to the manuscript', true);

    // Drag a chapter from the tree onto the Stash panel, with what's in between folded away so both are on screen.
    for (const id of ['scenes', 'characters', 'locations', 'plotlines', 'research']) {
      if (!(await panel(id).evaluate(e => e.classList.contains('is-collapsed')))) await panel(id).locator('.tf-panel-toggle').click();
    }
    for (const act of ['Act I: Setup', 'Act II: Confrontation']) {
      await treeRow(act).locator('.tf-tree-caret').click();
    }
    await treeRow('Front Matter').locator('.tf-tree-caret').click();
    // Near the window's edge SortableJS scrolls the sidebar mid-drag; a taller window keeps the drop zone clear of it.
    await page.setViewportSize({ width: 1600, height: 1300 });
    await page.locator('[data-testid=stash-drop]').evaluate(e => e.scrollIntoView({ block: 'center' }));
    const boxes = `${JSON.stringify(await treeRow('Resolution').first().boundingBox())} → ${JSON.stringify(await page.locator('[data-testid=stash-drop]').boundingBox())}`;
    await mouseDrag(page, treeRow('Resolution').first(), page.locator('[data-testid=stash-drop]'));
    await page.locator('[data-testid=stash-nodes]:has-text("Resolution")').waitFor({ timeout: 5000 }).catch(() => {});
    check('dragging a chapter onto the Stash panel stashes it', await page.locator('[data-testid=stash-nodes]:has-text("Resolution")').count() === 1, boxes);
    await page.setViewportSize({ width: 1600, height: 1000 });
    await treeRow('Front Matter').locator('.tf-tree-caret').click();
    // The layout is saved for the (single, placeholder) user, so put the panels back for the other suites.
    for (const id of ['scenes', 'characters', 'locations', 'plotlines', 'research']) {
      await ensurePanelOpen(id);
    }
    for (const act of ['Act I: Setup', 'Act II: Confrontation']) {
      await treeRow(act).locator('.tf-tree-caret').click();
    }

    await page.click('[data-testid=stash-add-idea]');
    await page.locator('[data-testid=stash-ideas] .tf-note-editor .tf-prose').waitFor();
    await page.locator('[data-testid=stash-ideas] .tf-note-editor .tf-prose').click();
    await page.keyboard.type('What if the lighthouse keeper is her father?');
    await page.waitForTimeout(1800);
    await page.screenshot({ path: path.join(shotDir, '15-06a-idea.png') });
    check('ideas and snippets can be written in the Stash', (await page.textContent('[data-testid=stash-ideas]')).includes('New idea'));

    await treeRow('Midpoint').locator('.tf-tree-more').click();
    await page.click('.tf-menu-danger:has-text("Delete")');
    await page.waitForFunction(() => ![...document.querySelectorAll('[data-testid=manuscript-tree] .tf-tree-title')].some(e => e.textContent.trim() === 'Midpoint'));
    await page.locator('.tf-stash-deleted summary').click();
    await page.locator('[data-testid=stash-deleted] li:has-text("Midpoint") [data-testid=stash-restore-deleted]').click();
    await page.waitForFunction(() => [...document.querySelectorAll('[data-testid=manuscript-tree] .tf-tree-title')].some(e => e.textContent.trim() === 'Midpoint'));
    check('a deleted chapter can be restored from "Recently deleted"', true);
    await page.screenshot({ path: path.join(shotDir, '15-06-stash.png') });

    // ---- quick search across content (1.14, 15.10) ----
    await page.keyboard.press('Control+k');
    await page.locator('[data-testid=quick-search]').waitFor();
    await page.fill('[data-testid=quick-search-input]', marker);
    await page.locator('[data-testid=quick-search-results] li').first().waitFor({ timeout: 5000 });
    const hits = await page.$$eval('[data-testid=quick-search-results] .tf-quick-title', els => els.map(e => e.textContent.trim()));
    const where = await page.$$eval('[data-testid=quick-search-results] .tf-quick-where', els => els.map(e => e.textContent.trim()));
    check('quick search finds manuscript text and Story Bible notes', hits.includes('Scene 1') && hits.includes('Mara Quell'), `${hits.join(',')} / ${where.join(',')}`);
    await page.screenshot({ path: path.join(shotDir, '15-07-quick-search.png') });
    await page.locator('[data-testid=quick-search-results] li:has-text("Mara Quell")').click();
    await page.locator('.tf-pane [data-testid=story-element]').waitFor();
    check('choosing a Story Bible result shows it beside the manuscript', (await page.inputValue('.tf-pane [data-testid=element-name]')) === 'Mara Quell');

    await page.goto(baseUrl + '/');
    await page.fill('.tf-search', marker);
    await page.waitForFunction(t => [...document.querySelectorAll('.tf-project-card h2')].some(h => h.textContent.includes(t)), title, { timeout: 5000 }).catch(() => {});
    check('project search on the dashboard finds projects by their content',
      (await page.$$eval('.tf-project-card h2', els => els.map(e => e.textContent))).some(x => x.includes(title)));

    // ---- custom templates (1.4) ----
    await page.goto(`${baseUrl}/projects/${projectId}`);
    await page.locator('[data-testid=save-template]').waitFor();
    await page.fill('[data-testid=save-template-name]', `Series ${stamp}`);
    await page.locator('[data-testid=save-template] button[type=submit]').click();
    await page.locator('.tf-alert-ok').waitFor();
    await page.goto(baseUrl + '/projects/new');
    await page.locator('[data-testid=template-chooser]').waitFor();
    check('a saved template is offered for new projects', (await page.textContent('[data-testid=template-chooser]')).includes(`Series ${stamp}`));

    // ---- backups section (16.5): the web edition explains host backups ----
    await page.goto(baseUrl + '/settings');
    await page.locator('[data-testid=backup-settings]').waitFor();
    check('Settings has a Backups section', (await page.textContent('[data-testid=backup-settings]')).includes('backup.sh'));

    const relevant = consoleErrors.filter(e => !e.includes('favicon'));
    // Detailed server errors (Development) carry a stack; keep the app's own frames.
    const brief = relevant.slice(0, 3).join(' | ').split('\n').filter(l => !l.includes(' at Microsoft.') && !l.includes(' at System.')).join('\n');
    check('no browser console errors', relevant.length === 0, brief.slice(0, 4000));
  } catch (err) {
    check('script finished without an exception', false, err.message.split('\n').slice(0, 4).join(' '));
    await page.screenshot({ path: path.join(shotDir, '15-error.png') }).catch(() => {});
  } finally {
    await browser.close();
  }

  const failed = results.filter(r => !r.ok).length;
  console.log(`\n${results.length - failed}/${results.length} checks passed`);
  process.exit(failed ? 1 : 0);
})();
