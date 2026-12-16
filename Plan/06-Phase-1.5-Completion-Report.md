# Phase 1.5 Completion Report

**Date:** 2026-12-16  **Status:** complete, ready for the Phase 1.5 review.
Findings below go into the **Phase 1.8 revision backlog**.

## 1. Deliverables

| Area | Delivered | Catalog |
|---|---|---|
| Templates | The new-project form offers a blank project, the default structure, and eight built-in templates (Three-Act, Hero's Journey, Save the Cat, Freytag's Pyramid, short story, non-fiction, screenplay, stage play). These are JSON files embedded in Application. A template brings its parts, chapters and beats, with guidance text as each beat's summary, plus starter Story Bible entries. Writers can save any project as their own template (with or without its text and Story Bible) and delete it later | 1.3, 1.4, 1.20, 4.7–4.11 |
| Planning views | Outline (every part, chapter and scene with status, summary and word count) and corkboard (cards for one level, drag to reorder, open a card in the document view). They are alternate views over `ManuscriptNode` and are saved with the layout | 4.1, 4.3, 3.21 |
| Story Bible (basic) | `StoryElement` (Character, Location, Object, Plot, Theme) with type-specific profile fields, a picture via `IFileStore`, and rich-text notes. The **Characters** and **Locations** panels are now real, and entries open beside the manuscript. A Story Bible page lists every type | 5.1, 5.2, 5.5, 6.1, 6.3–6.5 |
| Stash & recovery | **Stash** panel: "Move to the Stash" or drag a chapter/scene onto the panel; "Put back" returns it. Stashed items leave counts and exports. Ideas and snippets can be written straight into the Stash. **Recently deleted** restores a deleted item together with everything deleted with it | 3.11, 4.26, 7.19, 7.20, 16.17 |
| Comments (basic) | A polymorphic `Comment` (`ContentTarget` + anchor JSON) on manuscript, research and Story Bible items. Selected text gets a TipTap comment mark. The **Comments** panel lists comments, which can be replied to, resolved and deleted, and resolving one removes its highlight. Permissions are ready for Phase 1.8's Annotate role | 15.25, 2.18, 10.5 |
| Versioning | `Snapshot` rows store content in SQL Server `COMPRESS()` format. Manual snapshots of a document or a whole chapter/part. Autosave keeps the text from before each editing session, and only the newest automatic snapshots are kept. The **History** dialog shows any version, and restoring first snapshots the text it replaces | 10.8–10.10, 16.2–16.4 |
| Goals & tasks | `WritingSession` rows record word deltas per writer per session, and restores don't count. The **Writing Goals** panel shows the session, today, project and deadline goals (with the words per day needed), progress bars, a 14-day chart (also shown as a table), and manuscript statistics. `WritingTask` provides tasks with due dates | 11.1, 11.4, 11.6, 11.7, 11.9, 11.10, 11.12, 11.13, 11.16 |
| Search | The Lucene index now covers manuscript text, research and Story Bible entries. **Quick search** (Ctrl+K) opens results in the right place. Dashboard project search matches content. Results are limited to projects the user can see, and an index from before Phase 1.5 is rebuilt at start-up (`SearchIndexRebuilder`) | 1.14, 15.10 |
| Backup | Desktop: Settings → **Backups**, with automatic backups on a schedule (`BackupScheduler`) plus "Back up now", saved as one zip with a `BACKUP DATABASE` file and the media files in a folder the writer chooses. Old backups are pruned. **Restore** first backs up the current data ("…-before-restore"), then restores the database and adds back missing media. The search index is rebuilt rather than backed up. Docker: the section points to `deploy/linux/backup.sh` on the host | 16.5, 16.7 |

New migration: `AddStoryFoundations` (tables `Comments`, `ProjectTemplates`, `Snapshots`, `StoryElements`, `WritingSessions`, `WritingTasks`; `IsStashed` on manuscript nodes and research items; goal and deadline columns on projects). `ConcurrencyRetry` reapplies a save that collides with another edit of the same row (for example, a profile's fields and its notes autosaving at once), so neither edit is lost.

## 2. Verification

**Automated tests:** `dotnet test` → **185/185** passed (154 at Phase 1.2).

| Area | What's tested |
|---|---|
| Templates | Every built-in template loads and creates a project that follows the structure rules; beats, guidance and Story Bible entries; saving your own template |
| Story Bible & comments | Profiles, pictures and notes; validation and permissions; comments on manuscript, research and Story Bible; annotators comment, only authors edit, editors moderate |
| Stash & recovery | Stashed scenes leave counts and exports and come back; stashing a chapter takes its scenes; sections can't be stashed; viewers can't stash; deleted items are restored with their children |
| Snapshots | Manual and automatic snapshots; restore keeps the replaced text; pruning; `COMPRESS()` format; whole-chapter snapshots; viewers can read history but not change it |
| Goals | Saves add up into sessions and days; per-writer statistics; restores don't count; deadlines and words per day; body-only manuscript statistics; tasks |
| Search | Manuscript, research and Story Bible content; only projects the user can see; rebuilding an older index at start-up |
| Backup (LocalDB) | A backup restored over later changes brings back the data and media; pruning; settings validation |

**Browser checks:** `tests/e2e/phase15-e2e.js` → **35/35**, covering a Three-Act project, Story Bible entries beside the manuscript, outline, corkboard drag and reload, comments, snapshot restore, session goals and chart, tasks, Stash (menu and drag), ideas, recently deleted, quick search, dashboard search, custom templates and the Backups section, with no console errors. Regression: Phase 1.0 suite **36/36** and Phase 1.2 suite **35/35**.

**Exit criteria:**
- A project can start from a template. ✔
- Characters and locations are managed in the Story Bible. ✔
- Snapshots can be taken and restored. ✔
- Goals and session statistics are tracked. ✔
- Search covers all content. ✔
- Desktop backups run and can be restored. ✔ (backup and restore are tested against LocalDB through `BackupService`; the desktop window itself wasn't driven by hand, see finding 1)

## 3. Changes from the plan

- **Built-in templates are embedded JSON files** (`Application/Templates/BuiltIn`, ordered by their `NN-` prefix). Custom templates are stored in the database (`ProjectTemplates`), one set per writer.
- **The search index isn't included in backups.** It's rebuilt from the database after a restore, so backups are smaller and can't hold a stale index.
- **Content recovery (16.17)** is "Recently deleted" plus the automatic snapshots taken before each editing session.
- The plan put Story Bible entries for Objects, Plots and Themes in Phase 2's panels. In this phase they can be added on the Story Bible page; their own panels arrive in Phase 2.

## 4. Findings for the Phase 1.8 backlog

1. Run a backup and a restore by hand in the desktop edition (folder picker, a restore while a project is open, the scheduler after sleep).
2. The New Project page keeps the last project's sidebars, so a page-wide selector such as the first `input.tf-input` hits the Research filter. This caught a fragile e2e selector, fixed now. Decide whether project sidebars should show on pages outside a project.
3. Every e2e run saves a test template, so the chooser fills up on a dev database (40+ entries). Add cleanup to the e2e suite or a filter to the chooser.
4. `phase12-e2e.js` resolves fixture paths from the current directory and has to be run from the repository root.
5. `desktop-e2e.js` dates from before the sidebars became slide-outs. In the desktop window the Navigator is collapsed to its icon rail, so the test times out reaching a panel's pop-out button. Pinning the sidebars first (clicking the pin, or hovering the rail and then clicking it) didn't help. The test needs to open the slide-out the way the app does.
6. Done after the review: detached panel windows are now owned by the main window (`PanelWindowForm.Owner`). They stay in front of it but not in front of other apps, and they minimize and restore with it. The user checked this by hand.
