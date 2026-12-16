# Phase 1.2 Completion Report

**Date:** 2026-12-16  **Status:** complete, ready for the Phase 1.2 review.
Findings below go into the **Phase 1.8 revision backlog** unless they block Phase 1.5.

## 1. Deliverables

| Area | Delivered | Catalog |
|---|---|---|
| Import | Word (.docx), Markdown, plain text and Scrivener (zipped `.scriv` folder, Scrivener 2 and 3), as a new project (Projects page → **Import…**) or into the open project (writing view → **⇩**). Headings become parts/chapters/scenes, and scene breaks (`* * *`, `#`, rules) split scenes. Formatting, lists, quotes and alignment are kept. Scrivener synopses become summaries, document notes become linked notes, and the Research folder becomes the research library | 1.15, 16.8–16.11, 16.19 |
| Export / basic compile | DOCX, PDF, Markdown, plain text and RTF, using one default compile profile (title page, front/back matter, chapters on new pages, scene breaks or scene titles). You can export the whole manuscript or the current part/chapter (writing view → **⇪**, Ctrl+Shift+E) | 1.16, 13.1–13.3, 13.6–13.8, 16.14 |
| Writing modes | Distraction-free (Ctrl+Shift+F, Esc to leave): the top bar and tabs are hidden and both sidebars become slide-outs, while the saved pin settings are kept. Full screen (F11; the desktop window follows). Typewriter scrolling. Page view (US Letter pages). All except full screen are saved with the layout | 2.4–2.6, 2.34, 15.16 |
| Research & notes | Research library of notes, images, PDFs, links and files (`ResearchItem`, files via `IFileStore`). Items can be linked to any chapter or scene (`ResearchLink`). The **Research** panel (left) and **Notes** panel (right) are now real. Research opens beside the manuscript in the split pane: PDFs in the browser's viewer, images inline, and every item has rich-text notes | 7.1–7.4, 7.6, 7.7, 7.10, 7.11, 7.18, 3.16, 3.17, 2.20 |

New migration: `AddResearchLibrary` (tables `ResearchItems`, `ResearchLinks`).

## 2. Verification

**Automated tests:** `dotnet test` → **154/154** passed (112 at Phase 1.0).

| Area | What's tested |
|---|---|
| Import structure | Heading levels → parts/chapters/scenes; "Part …" detection; title extraction; opening pages; scene breaks; normalisation to the structure rules |
| Each importer | Markdown (front matter, marks, lists); plain text (chapter lines, wrapped lines, Windows-1252); RTF; Word (styles, based-on styles, outline levels, lists, quotes, tracked deletions); Scrivener 2 and 3 (binder, synopses, notes, research, backslash zips, missing `.scrivx`) |
| Each exporter | DOCX passes the OpenXML schema validator, uses Word heading styles and imports back with the same structure. PDF page count and embedded font. Markdown escaping and round trip. Plain text. RTF ASCII/Unicode escapes and read-back |
| Services (LocalDB) | Import as a new project or into one; rejecting bad files creates nothing; compile order and options; single-chapter export; every format. Research CRUD, links, deleted scenes, file typing, and permissions (stranger, viewer, cross-project) |
| Layout | Research reference in the second pane; writing modes saved, including older layouts |

**Browser checks:** `tests/e2e/phase12-e2e.js` → **35/35**, covering import (Markdown, exported Word round trip, text into a project, Scrivener), PDF/Word/Markdown downloads, all four writing modes, uploads, links, notes, the reference pane and persistence after a reload. The Phase 1.0 suite still passes 36/36.

**Exit criteria:**
- A Word document and a Scrivener project import with their structure intact. ✔
- A manuscript exports to DOCX and PDF. ✔
- The writing modes work. ✔
- Research items and chapter/scene notes can be created, viewed beside the editor, and attached via the file store. ✔ (web edition checked in the browser; the desktop edition uses the same code)

## 3. Changes from the plan

- **PDF library: PDFsharp/MigraDoc 6.2.4 (MIT) instead of QuestPDF.** QuestPDF's Community licence excludes organisations with USD 1M+ revenue and counts AI-written code as the organisation's own. Also, **PDFsharp 6.5+ is AGPL-3.0** with a runtime licence check, so the package is pinned to 6.2.4 with a warning comment in the csproj. MigraDoc can't do strikethrough or highlight, so PDF export drops those two marks.
- **PDF font:** Literata TTFs (OFL) are embedded in Infrastructure so Docker output matches desktop.
- **Scrivener import takes a zip** of the `.scriv` folder. Browsers can't upload a folder with its paths through Blazor's file input.
- **HTML parsing:** AngleSharp (MIT) converts RtfPipe's HTML output; it will be reused for HTML import in Phase 2.
- **Export downloads** stream through the Blazor connection (`js/files.js`), not through a new endpoint.

## 4. Findings for the Phase 1.8 backlog

1. **Confirm the RtfPipe licence.** Its NuGet package has no licence metadata; the GitHub repository states MIT.
2. Research is not yet in the search index. Phase 1.5 extends search to every content type, as planned.
3. Word import skips pictures, footnotes and comments, and says so in the import summary.
4. Plain-text export doesn't mark chapter titles, so a re-import only finds chapters named "Chapter …", "Prologue" and so on.
5. Downloads in the desktop edition use WebView2's default download prompt. Not yet tried by hand on the desktop host.
6. Headless browsers have no PDF viewer, so the check confirms the PDF is served inline but can't see it render.
