// Phase 1.2 end-to-end checks: import, export, writing modes, research and notes, in a real browser (Edge).
// Usage: node phase12-e2e.js <baseUrl> <screenshotDir>
// Uses PowerShell's Compress-Archive to build a small zipped Scrivener project, so it runs on Windows.
const { chromium } = require('playwright-core');
const { execFileSync } = require('child_process');
const path = require('path');
const fs = require('fs');
const os = require('os');

const [baseUrl, shotDir] = process.argv.slice(2);
fs.mkdirSync(shotDir, { recursive: true });
const work = fs.mkdtempSync(path.join(os.tmpdir(), 'tf-phase12-'));
const results = [];
const check = (name, ok, detail = '') => {
  results.push({ name, ok });
  console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? '  — ' + detail : ''}`);
};

const novel = `---
title: The Salt Road
author: Rae Marlow
---

# Chapter One

The **road** ran white with salt.

* * *

By noon the carts had stopped.

# Chapter Two

Night on the flats.
`;

function rtf(text) {
  return `{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0 Times;}}\\pard ${text}\\par}`;
}

/** A Scrivener 3 project with a chapter folder, one scene, a synopsis, document notes and a research note. */
function scrivenerZip() {
  const root = path.join(work, 'scriv', 'Isle.scriv');
  const write = (rel, content) => {
    fs.mkdirSync(path.dirname(path.join(root, rel)), { recursive: true });
    fs.writeFileSync(path.join(root, rel), content);
  };
  write('Isle.scrivx', `<?xml version="1.0" encoding="UTF-8"?>
<ScrivenerProject Version="2.0"><Binder>
  <BinderItem UUID="D" Type="DraftFolder"><Title>Draft</Title><Children>
    <BinderItem UUID="C1" Type="Folder"><Title>Landfall</Title><Children>
      <BinderItem UUID="S1" Type="Text"><Title>The Beach</Title></BinderItem>
    </Children></BinderItem>
  </Children></BinderItem>
  <BinderItem UUID="R" Type="ResearchFolder"><Title>Research</Title><Children>
    <BinderItem UUID="R1" Type="Text"><Title>Seabirds</Title></BinderItem>
  </Children></BinderItem>
</Binder></ScrivenerProject>`);
  write('Files/Data/S1/content.rtf', rtf('Sand in {\\b everything}.'));
  write('Files/Data/S1/synopsis.txt', 'They land on the island.');
  write('Files/Data/S1/notes.rtf', rtf('Remember the gulls.'));
  write('Files/Data/R1/content.rtf', rtf('Terns nest on the north shore.'));
  const zip = path.join(work, 'Isle.zip');
  execFileSync('powershell', ['-NoProfile', '-Command', `Compress-Archive -Path '${root}' -DestinationPath '${zip}' -Force`]);
  return zip;
}

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  const context = await browser.newContext({ viewport: { width: 1500, height: 950 }, acceptDownloads: true });
  const page = await context.newPage();
  const consoleErrors = [];
  page.on('console', m => { if (m.type() === 'error') consoleErrors.push(m.text()); });
  page.on('pageerror', e => consoleErrors.push(e.message));
  page.on('dialog', d => d.accept());

  const tree = () => page.$$eval('[data-testid=manuscript-tree] .tf-tree-row .tf-tree-title', els => els.map(e => e.textContent.trim()));
  const treeRow = title => page.locator(`[data-testid=manuscript-tree] .tf-tree-row:has(.tf-tree-title:text-is("${title}"))`);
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
  const importFile = async (name, mimeType, buffer, into = false) => {
    await page.click(into ? '[data-testid=import-open-dialog]' : '[data-testid=import-project]');
    await page.locator('[data-testid=import-dialog] input[type=file]').setInputFiles({ name, mimeType, buffer });
    await page.locator('[data-testid=import-file-name]').waitFor();
    await page.click('[data-testid=import-run]');
    await page.locator('[data-testid=import-result]').waitFor({ timeout: 30000 });
    const summary = (await page.textContent('[data-testid=import-result]')).trim();
    await page.click('[data-testid=import-open]');
    return summary;
  };
  const exportAs = async (formatLabel, fileName) => {
    await page.click('[data-testid=export-open-dialog]');
    await page.locator(`.tf-export-format:has-text("${formatLabel}") input`).check();
    const [download] = await Promise.all([page.waitForEvent('download'), page.click('[data-testid=export-run]')]);
    const target = path.join(work, fileName ?? download.suggestedFilename());
    await download.saveAs(target);
    await page.click('[data-testid=export-dialog] [aria-label=Close]');
    return { name: download.suggestedFilename(), bytes: fs.readFileSync(target), path: target };
  };

  try {
    // ---- import Markdown as a new project ----
    await page.goto(baseUrl + '/');
    const mdSummary = await importFile('salt-road.md', 'text/markdown', Buffer.from(novel));
    await page.waitForURL(/\/write\?doc=/);
    await pinSidebars();
    await ensurePanelOpen('chapters');
    await page.locator('.tf-pane .tf-prose').first().waitFor();
    check('Markdown import summary', /Imported 4 documents \(16 words\)/.test(mdSummary), mdSummary);
    const mdTree = await tree();
    check('Markdown import keeps chapters and splits scenes at * * *',
      JSON.stringify(mdTree) === JSON.stringify(['Front Matter', 'Manuscript', 'Chapter One', 'Scene 1', 'Scene 2', 'Chapter Two', 'Back Matter']), mdTree.join(' | '));
    check('imported text keeps bold', (await page.locator('.tf-pane .tf-prose').first().innerHTML()).includes('<strong>road</strong>'));
    check('project title and author come from the front matter', (await page.textContent('.tf-context')).includes('The Salt Road'));

    // ---- export: PDF and Word downloads ----
    const pdf = await exportAs('PDF');
    check('PDF export downloads a PDF named after the project', pdf.name === 'The Salt Road.pdf' && pdf.bytes.subarray(0, 5).toString() === '%PDF-', pdf.name);
    const docx = await exportAs('Word (.docx)');
    check('Word export downloads a .docx (zip)', docx.name === 'The Salt Road.docx' && docx.bytes[0] === 0x50 && docx.bytes[1] === 0x4b, docx.name);
    const md = await exportAs('Markdown (.md)');
    check('Markdown export has front matter and scene breaks',
      md.bytes.toString().startsWith('---\ntitle: "The Salt Road"') && md.bytes.toString().includes('\n* * *\n'));

    // ---- writing modes ----
    await page.locator('.tf-pane .tf-prose').first().click();
    await page.click('[data-testid=mode-distraction-free]');
    await page.locator('.tf-shell.is-distraction-free').waitFor();
    check('distraction-free hides the top bar and tabs',
      !(await page.locator('.tf-topbar').isVisible()) && !(await page.locator('.tf-write-tabs').isVisible()));
    check('distraction-free turns both sidebars into slide-outs',
      await page.locator('.tf-sidebar.tf-left.mode-slideout').count() === 1 && await page.locator('.tf-sidebar.tf-right.mode-slideout').count() === 1);
    await page.waitForTimeout(500); // let the sidebars finish sliding away
    await page.screenshot({ path: path.join(shotDir, '12-01-distraction-free.png') });
    await page.locator('.tf-pane .tf-prose').first().click();
    await page.keyboard.press('Escape');
    await page.locator('.tf-shell.is-distraction-free').waitFor({ state: 'detached' });
    check('Esc leaves distraction-free writing; pinned sidebars come back',
      await page.locator('.tf-topbar').isVisible() && await page.locator('.tf-sidebar.tf-left.mode-pinned').count() === 1);
    await page.keyboard.press('Control+Shift+F');
    await page.locator('.tf-shell.is-distraction-free').waitFor();
    await page.keyboard.press('Control+Shift+F');
    await page.locator('.tf-shell.is-distraction-free').waitFor({ state: 'detached' });
    check('Ctrl+Shift+F toggles distraction-free writing', true);

    await page.click('[data-testid=view-menu]');
    await page.click('[data-testid=mode-page-view]');
    await page.locator('.tf-write.is-page-view').waitFor();
    const sheetWidth = await page.locator('.tf-pane .tf-page-sheet').first().evaluate(e => e.getBoundingClientRect().width);
    check('page view shows a Letter-width page', Math.abs(sheetWidth - 816) < 2, `${sheetWidth}px`);
    await page.screenshot({ path: path.join(shotDir, '12-02-page-view.png') });
    await page.click('[data-testid=view-menu]');
    await page.click('[data-testid=mode-page-view]');

    await page.click('[data-testid=view-menu]');
    await page.click('[data-testid=mode-typewriter]');
    await page.locator('.tf-write.is-typewriter').waitFor();
    await page.locator('.tf-pane .tf-prose').first().click();
    await page.keyboard.press('Control+End');
    for (let i = 0; i < 30; i++) {
      await page.keyboard.type(`Line ${i} of the long march.`);
      await page.keyboard.press('Enter');
    }
    // A caret in an empty paragraph has no measurable box, so finish on a word.
    await page.keyboard.type('Last.');
    await page.waitForTimeout(300);
    const offset = await page.evaluate(() => {
      const range = getSelection().getRangeAt(0).getBoundingClientRect();
      const pane = document.querySelector('.tf-pane').getBoundingClientRect();
      return Math.round((range.top + range.bottom) / 2 - (pane.top + pane.height / 2));
    });
    check('typewriter scrolling keeps the line being written mid-pane', Math.abs(offset) < 40, `${offset}px from the middle`);
    await waitSaved();
    await page.click('[data-testid=view-menu]');
    await page.click('[data-testid=mode-typewriter]');

    await page.click('[data-testid=view-menu]');
    await page.click('[data-testid=mode-fullscreen]');
    await page.waitForFunction(() => !!document.fullscreenElement, null, { timeout: 5000 }).catch(() => {});
    const fullscreenOn = await page.evaluate(() => !!document.fullscreenElement);
    check('full screen turns on from the view menu', fullscreenOn);
    await page.keyboard.press('F11');
    await page.waitForFunction(() => !document.fullscreenElement, null, { timeout: 5000 }).catch(() => {});
    check('F11 leaves full screen', !(await page.evaluate(() => !!document.fullscreenElement)));

    // ---- research library: upload, link, note, reference pane ----
    await ensurePanelOpen('research');
    await panel('research').locator('input[type=file]').setInputFiles([pdf.path, path.resolve('src/TomeFoundry.UI/wwwroot/icons/icon-512.png')]);
    await page.waitForFunction(() => document.querySelectorAll('[data-testid=research-list] .tf-research-item').length >= 2, null, { timeout: 20000 });
    const researchTitles = () => panel('research').locator('.tf-research-title').allTextContents();
    check('uploaded PDF and image appear in the library', JSON.stringify(await researchTitles()) === JSON.stringify(['icon-512', 'The Salt Road']),
      (await researchTitles()).join(', '));
    check('images show a thumbnail', await panel('research').locator('img.tf-research-thumb').count() === 1);

    await panel('research').locator('.tf-research-row:has-text("The Salt Road")').click();
    await page.locator('[data-testid=reference-pane] iframe.tf-reference-pdf').waitFor();
    const pdfSrc = await page.getAttribute('iframe.tf-reference-pdf', 'src');
    const pdfResponse = await page.request.get(baseUrl + pdfSrc);
    check('a PDF opens beside the manuscript in the browser viewer',
      pdfResponse.headers()['content-type'] === 'application/pdf' && pdfResponse.headers()['content-disposition']?.startsWith('inline'));
    check('split screen turned on for the reference', await page.locator('.tf-panes.is-split').count() === 1);
    await page.screenshot({ path: path.join(shotDir, '12-03-pdf-beside.png') });

    await panel('research').locator('.tf-research-row:has-text("icon-512")').click();
    await page.locator('img.tf-reference-image').waitFor();
    check('an image opens beside the manuscript', await page.locator('img.tf-reference-image').evaluate(i => i.complete && i.naturalWidth > 0));

    await panel('research').locator('button:has-text("+ Link")').click();
    await page.fill('[data-testid=research-link-url]', 'example.com/salt-flats');
    await page.keyboard.press('Enter');
    await panel('research').locator('.tf-research-title:text-is("example.com")').waitFor();
    check('a link is bookmarked and named after its site', true);

    await panel('research').locator('button:has-text("+ Note")').click();
    await page.locator('[data-testid=reference-pane] .tf-prose').waitFor();
    await page.locator('[data-testid=reference-pane] .tf-prose').click();
    await page.keyboard.type('Salt pans were worked by hand until 1900.');
    await waitSaved();
    await page.fill('[data-testid=reference-title]', 'Salt history');
    await page.keyboard.press('Tab');
    await panel('research').locator('.tf-research-title:text-is("Salt history")').waitFor();
    check('a research note is written and renamed in the reference pane', true);

    // ---- notes for the current scene ----
    await treeRow('Scene 2').click();
    await page.waitForURL(/doc=/);
    await ensurePanelOpen('notes');
    await panel('notes').locator('text=Notes for').waitFor();
    await panel('notes').locator('[data-testid=notes-add]').click();
    await panel('notes').locator('.tf-note-editor .tf-prose').waitFor();
    await panel('notes').locator('.tf-note-editor .tf-prose').click();
    await page.keyboard.type('Carts stop because the axles crack.');
    await page.waitForTimeout(2500);
    await panel('notes').locator('select[aria-label="Link research"]').selectOption({ label: '📄 The Salt Road' });
    await page.waitForFunction(() => document.querySelectorAll('[data-testid=notes-list] .tf-note').length === 2, null, { timeout: 10000 });
    check('a scene note and a linked PDF show in the Notes panel', true);
    await page.screenshot({ path: path.join(shotDir, '12-04-notes.png') });

    // ---- everything survives a reload ----
    await page.reload();
    await ensurePanelOpen('notes');
    await page.waitForFunction(() => document.querySelectorAll('[data-testid=notes-list] .tf-note').length === 2, null, { timeout: 15000 });
    // A single note opens by itself; its editor loads the text a moment later.
    await page.waitForFunction(() => document.querySelector('[data-testid=notes-list] .tf-note')?.textContent.includes('axles'), null, { timeout: 10000 }).catch(() => {});
    const noteText = await panel('notes').locator('.tf-note').first().textContent();
    check('scene notes persist after a reload', noteText.includes('Carts stop because the axles crack.'), noteText.trim().slice(0, 80));
    check('the reference pane is restored after a reload', await page.locator('[data-testid=reference-pane]').count() === 1);
    check('research items persist', (await researchTitles()).length === 5, (await researchTitles()).join(', '));
    await page.locator('[data-testid=reference-pane] [aria-label="Close the reference"]').click();
    await page.locator('[data-testid=reference-pane]').waitFor({ state: 'detached' });

    // ---- Word round trip: the exported .docx imports back with the same structure ----
    await page.goto(baseUrl + '/');
    await importFile('round-trip.docx', 'application/vnd.openxmlformats-officedocument.wordprocessingml.document', docx.bytes);
    await page.waitForURL(/\/write\?doc=/);
    await ensurePanelOpen('chapters');
    await page.waitForFunction(() => document.querySelectorAll('[data-testid=manuscript-tree] .tf-tree-row').length > 3);
    const docxTree = await tree();
    check('exported Word file imports back with its chapters and scenes',
      ['Chapter One', 'Scene 1', 'Scene 2', 'Chapter Two'].every(t => docxTree.includes(t)), docxTree.join(' | '));
    check('Word import takes the title from the document', (await page.textContent('.tf-context')).includes('The Salt Road'));

    // ---- import into an existing project ----
    const before = (await tree()).length;
    await importFile('extra.txt', 'text/plain', Buffer.from('Chapter 3\n\nThe tide came back.'), true);
    await page.waitForFunction(n => document.querySelectorAll('[data-testid=manuscript-tree] .tf-tree-row').length > n, before);
    check('a text file imports into the open project', (await tree()).includes('Chapter 3'), (await tree()).join(' | '));

    // ---- Scrivener ----
    await page.goto(baseUrl + '/');
    const scrivSummary = await importFile('Isle.zip', 'application/zip', fs.readFileSync(scrivenerZip()));
    await page.waitForURL(/\/write\?doc=/);
    await ensurePanelOpen('chapters');
    await page.waitForFunction(() => document.querySelectorAll('[data-testid=manuscript-tree] .tf-tree-row').length > 3);
    const scrivTree = await tree();
    check('Scrivener import keeps the binder structure',
      JSON.stringify(scrivTree) === JSON.stringify(['Front Matter', 'Manuscript', 'Landfall', 'The Beach', 'Back Matter']), scrivTree.join(' | '));
    check('Scrivener research and document notes are imported', /and 2 research items/.test(scrivSummary), scrivSummary);
    check('Scrivener text keeps its formatting', (await page.locator('.tf-pane .tf-prose').first().innerHTML()).includes('<strong>everything</strong>'));
    await ensurePanelOpen('scene-details');
    check('Scrivener synopsis becomes the summary',
      (await page.inputValue('[data-testid=scene-details-summary]')).includes('They land on the island.'));
    await ensurePanelOpen('notes');
    await panel('notes').locator('.tf-note:has-text("Notes: The Beach")').waitFor();
    check('Scrivener document notes are linked to their scene', true);
    await page.screenshot({ path: path.join(shotDir, '12-05-scrivener.png') });

    const ignorable = e => /favicon|ResizeObserver/.test(e);
    const errors = consoleErrors.filter(e => !ignorable(e));
    check('no browser console errors', errors.length === 0, errors.slice(0, 3).join(' / '));
  } catch (error) {
    check('run completed', false, error.message.split('\n')[0]);
    await page.screenshot({ path: path.join(shotDir, '12-error.png') }).catch(() => {});
  } finally {
    await browser.close();
    fs.rmSync(work, { recursive: true, force: true });
  }

  const failed = results.filter(r => !r.ok).length;
  console.log(`\n${results.length - failed}/${results.length} checks passed`);
  process.exit(failed ? 1 : 0);
})();
