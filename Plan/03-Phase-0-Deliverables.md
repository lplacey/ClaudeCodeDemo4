# Phase 0 Deliverables

Phase 0 is the foundation. It produces three deliverables: the updated catalog, a working starter application, and the Docker-edition installer package. Full writing features start in Phase 1.0. The detailed specification is in `02-Implementation-Plan.md`.

## 1. Updated `Product Feature Catalog.txt` (edited in place)
- **The user's 24 core features merged in.** Each one is linked to the existing catalog IDs that cover it.
- **36 new feature rows**, appended at the end of each section so no existing numbers change:
  - 13 from the user's feature list:
    - custom style sheets
    - screenplay formatting
    - speech-to-text
    - guided templates
    - theme tracking
    - Codex
    - AI opt-in controls
    - session word statistics
    - universal comments
    - iOS support
    - Scrivener, Fountain and Final Draft import
  - 6 sidebar/workspace features (15.27–15.32).
  - 3 sharing features (12.16–12.18).
  - 14 in a new section 20, Accounts, Security and Administration.
- **"See also" notes** on the 14 places where the catalog already repeats itself (for example, dark mode appears as both 2.31 and 15.14).
- **Section 18 roadmap rewritten** to match the plan: Phases 1.0, 1.2, 1.5 and 1.8, then Phases 2 and 3.

## 2. Starter application (C# / .NET 10)
- **One solution, seven projects** (a shared `TomeFoundry.UI` library was added during implementation; see the completion report):
  - Domain
  - Application
  - Infrastructure
  - UI (the shared front-end and startup code)
  - Web (Docker host)
  - Desktop (WinForms + WebView2)
  - Tests
- **The same front-end runs in both modes:**
  - **Desktop:** a Windows app that runs the web app privately on the laptop, using SQL Server LocalDB. A per-launch token blocks other programs on the laptop from reaching it.
  - **Cloud:** the same app in a Linux container, used from a browser (including iPhone/iPad Safari as an installable web app).
- **Data layer:**
  - EF Core on SQL Server, with the first database migration.
  - Records are designed so desktop↔cloud sync can be added later.
  - Images go to a file store: a local folder or UNC share on desktop, a mounted share in Docker.
  - Search uses a Lucene.NET index on local disk.
- **One working feature, end to end:** create, edit and list projects, and upload a cover image.
- **The workspace shell**, so the sidebar requirements can be checked early:
  - Left and right sidebars that can be pinned, slid out or collapsed.
  - Collapsible panel sections.
  - Panels that can be dragged from one sidebar to the other.
  - Panels that can be dragged out to their own window: a native window on desktop, a popup in the browser.
  - A detached panel keeps following what's selected in the main window and re-docks when its window closes.
  - The layout is saved and restored.
  - All 12 panels are registered. Only Project Explorer has real content; the rest are placeholders until their phases.
- **Groundwork for Phase 1.8 security:** project membership (with the owner set automatically) and a permission check on every action. For now it allows everything for a single placeholder user, and real logins slot in later without restructuring.
- **Automated tests:**
  - File store, including rejecting attempts to escape the media folder.
  - Project create/edit/delete against a LocalDB test database.
  - Search.
  - Saving and loading the panel layout.

## 3. Docker-edition installer package
- The **Dockerfile** for the app image, plus a build-and-publish workflow to push it to a registry (GHCR).
- **Two compose YAML files:** one for building from source on a developer machine, and a release version that downloads the published image, for any Linux host.
- A **TrueNAS SCALE "Install via YAML" template**, with a step-by-step README (datasets, permissions, upgrades).
- An **`install.sh` installer** for generic Linux and TrueNAS. It:
  - checks the machine first (x86-64, Docker installed, enough RAM, port free);
  - creates the data folders with the right permissions and generates the SQL Server password;
  - asks how HTTPS should be handled;
  - fills in and runs the YAML, or produces the filled YAML for pasting into TrueNAS.
- **`upgrade.sh`, `backup.sh` and `uninstall.sh`.**

## 4. Documentation
- A README explaining how to run each mode.
- An outline of the desktop installer: a WiX bundle that installs SQL Server LocalDB, the WebView2 runtime and the app, with one admin prompt.

## What gets verified in Phase 0
| Verified in this environment | Deferred to Phase 1.8 hardening (no Docker, Linux or TrueNAS available here) |
|---|---|
| Build and automated tests | Running the containers on Docker |
| Web app and desktop app both running against LocalDB | `install.sh` on a Linux VM |
| Cover upload, search, and phone-width layout | Install via YAML on TrueNAS |
| Every sidebar and detach behaviour in both modes | Building the real desktop installer |
| YAML files parse and match each other; installer passes syntax checks and a dry run | |
| Catalog is traceable to the 24 features and keeps its file format | |

At the end of Phase 0 there's a review with the user. Any revisions go to the Phase 1.8 list, unless something blocks the next phase.
