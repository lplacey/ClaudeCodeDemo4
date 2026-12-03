# Plan: Tome Foundry — catalog reconciliation + dual-mode C# writing application

## Context
`Product Feature Catalog.txt` (in `C:\Solutions\ClaudeSample4\`) consolidates the features of six writing apps and proposes a 3-phase roadmap (section 18).

The user wants:
- the catalog reconciled with their 24-item core feature list, plus new sidebar/workspace requirements;
- **one C#/.NET codebase with one front-end**, installable either as a solo **Windows desktop app** (SQL Server LocalDB bundled) or as a **cloud app under Docker** (a SQL Server container in the compose stack, or external/Azure SQL), **installable from YAML on TrueNAS SCALE or any x86-64 Linux Docker host**, with the YAML shipped as part of the Docker-edition installer;
- images stored in a file share.

Confirmed decisions:
- Windows-only desktop.
- Sync undecided: the data model is designed to allow it, but sync isn't built.
- iOS is served by the responsive cloud web app / PWA.
- The catalog is edited in place.
- First code deliverable is a starter skeleton.
- **Per-user security** (Phase 1.8, both editions):
  - Registration and login with email or login name + password.
  - Validated password reset.
  - Optional SMTP, asked for during setup but skippable; if skipped, users get recovery codes.
  - Selectable MFA by email and/or authenticator app, with a QR code.
  - Projects are private or shared at the writer's discretion, through email invitations with View only / Annotate only / Full edit roles.
  - Assumption: the desktop edition uses the same local accounts and login, since the user didn't specify otherwise.

Environment:
- .NET SDK 10.0.301 (plus 9.0.315); MAUI workloads present but not needed.
- LocalDB `MSSQLLocalDB` = **SQL Server 2025 (17.0.4025.3) Express**.
- Docker is **not** installed.
- The catalog is UTF-8 with CRLF line endings, and its rows are `ID<TAB>Name<TABs>Description`.

## Verification of the previous plan: findings and corrections
I checked every claim and catalog ID in the earlier draft. All 60+ referenced catalog IDs exist, and the proposed new IDs continue each section's numbering correctly. Corrections:

1. **Guid v7 keys are not sequential in SQL Server.** SQL Server sorts `uniqueidentifier` by its last 6 bytes, so `Guid.CreateVersion7()` would fragment clustered indexes. **Fix:** use EF Core's SQL Server default for Guid keys (`SequentialGuidValueGenerator`). Keys stay globally unique, so they're still sync-ready.
2. **LocalDB has no Full-Text Search.** I verified this: `FULLTEXTSERVICEPROPERTY('IsFullTextInstalled') = 0`. The stock Linux SQL image doesn't include FTS either. **Fix:** project/manuscript search (1.14, 15.10, 5.19, 6.19, 7.14) uses an in-app **Lucene.NET** index stored on the file store, which works identically in both modes.
3. **Match the SQL version across modes.** Desktop LocalDB is 2025, so Docker uses `mcr.microsoft.com/mssql/server:2025-latest` (`MSSQL_PID=Express`) rather than 2022. That keeps T-SQL features and migrations identical.
4. **The localhost desktop server needs protecting.** Kestrel on `127.0.0.1:<port>` can be reached by any local process or user. **Fix:**
   - The desktop generates a per-launch secret and navigates first to `/desktop-auth?token=…`, which sets an HttpOnly cookie.
   - Middleware rejects requests without that cookie in Desktop mode.
   - Detached windows share the cookie because they use the same `CoreWebView2Environment`.
5. **Installing LocalDB requires admin.** `SqlLocalDB.msi` is a per-machine MSI, so the installer needs one elevation (with the WebView2 runtime chained alongside). The app itself then runs unelevated, and LocalDB auto-creates the per-user instance on first connect.
6. **WebView2 new-window hosting needs a deferral.** In `NewWindowRequested`, take a deferral, create the new WebView2 with the same environment, set `e.NewWindow = newView.CoreWebView2`, then complete the deferral. Otherwise the popup opens as a separate browser.
7. **Express/LocalDB size cap.** The cap is 10 GB per database on older versions; 2025 Express reportedly raises it to 50 GB (to be confirmed). Either way it's ample, because images and the search index live on the file store.
8. **Polymorphic tables have no foreign keys.** Comments and snapshots keyed by `(TargetType, TargetId)` can't use FKs. Integrity is handled in the service layer, with cleanup on soft delete. This is an accepted trade-off.

---

# PHASE 0: Foundation (this deliverable)

## 0A. Catalog update (edit `Product Feature Catalog.txt` in place)

### 0A.1 User features → catalog
| User feature | Result | Catalog IDs (new IDs in **bold**) |
|---|---|---|
| Editor (rich text with styles) | Merge + add | 2.1, 2.12, 2.13; **2.35 Custom Style Sheets** |
| Visual Planning Boards | Merge | 4.2, 4.3, 4.4, 8.1–8.20 |
| Chapter and Scene Organization | Merge | 3.1–3.4, 3.7 |
| Story Elements (characters, places, objects, plots, themes) | Merge + add | 6.1, 5.1, 6.3, 6.6, 4.13, 4.14; **4.29 Theme Tracking** |
| Codex | Merge + add | 6.13, 9.24, 9.37; **6.21 Codex** (harvests candidate characters/places from the manuscript or imports; the user approves them into Story Elements) |
| Writing Templates | Merge + add | 1.3, 1.4, 4.7–4.11; **1.20 Guided Writing Templates** (fiction, nonfiction, screenplay, stage play) |
| AI Writing Assistant (optional) | Merge + add | 9.1, 9.3, 9.26; **9.38 AI Opt-In Controls** (off by default; enable per user or per project) |
| Research Board | Merge | 7.12, 7.1, 7.2, 7.6, 7.7, 7.10 |
| Chapter Notes | Duplicate | 3.17 (also 3.16, 7.3) |
| Writing Goals | Merge + add | 11.1, 11.4, 11.6, 11.9, 11.10; **11.16 Session Word Statistics** |
| Screenplay Formatting | New | **2.36 Screenplay Formatting** (auto scene heading, action, character, dialogue, parenthetical, transition; Tab/Enter cycling) |
| Stash | Merge (umbrella) | 3.11, 4.26, 7.19, 7.20 |
| Task Management | Merge | 11.12, 11.13 |
| Snapshots | Merge | 10.10, 16.4 (with 10.8, 10.9, 16.2, 16.3) |
| Distraction-Free Mode | Merge | 2.4, 15.16 (also 2.5, 2.6) |
| Compile | Merge | 13.1, 13.2–13.9, 13.29, 13.30 |
| Comments (any content type) | Merge + add | 2.18, 10.5, 12.5, 12.6, 8.18; **15.25 Universal Comments** |
| Import/Export | Merge + add | 1.15, 1.16, 16.8–16.14, 13.9; **16.19 Scrivener Import, 16.20 Fountain Import/Export, 16.21 Final Draft Import** |
| Publishing (PDF, ebook) | Merge (output presets of Compile) | 13.3, 13.4, 13.11, 13.28 |
| iOS Support | Merge + add | 15.18, 15.21; **15.26 iOS Support** (responsive web + installable PWA) |
| Speech to Text | New | **2.37 Speech-to-Text Dictation** |
| Appearance Themes | Merge | 2.31, 2.32, 15.13–15.15 |
| Collaboration | Merge | 12.2, 12.3, 12.4 (cloud edition only) |
| Customizable Workspace | Merge | 15.2, 15.3, 15.6, 15.23; writing modes 2.4, 2.6, 2.21, 2.34 |

### 0A.2 Sidebar/workspace features (new section 15 rows; see also 15.2, 15.6, 15.7, 15.8, 15.9)
| ID | Name | Description |
|---|---|---|
| 15.27 | Left Navigation Sidebar | Project Explorer, Chapters, Scenes, Character List, Location List, Plotlines, Research. |
| 15.28 | Right Context Sidebar | Scene Details, Character References, Writing Goals, AI Assistant, Notes. |
| 15.29 | Pinnable Slide-Out Sidebars | Pinned (docked), slide-out overlay (auto-hide), or collapsed to an icon rail. |
| 15.30 | Collapsible Panel Sections | Every panel is an expandable/collapsible section. |
| 15.31 | Movable Panels Between Sidebars | Drag panels between sidebars or reorder them within one. |
| 15.32 | Detachable Panel Windows | Drag outside the app (or use "Pop out") to open in its own window; it re-docks on close; layout persists. |

### 0A.2b Accounts, security & sharing features (delivered in Phase 1.8)
- **Section 12, new rows:**
  - **12.16 Project Privacy Control:** private by default; shared at the writer's discretion.
  - **12.17 Annotate-Only Access:** can comment, but not edit.
  - **12.18 Email Project Invitations:** with a copyable-link fallback when there's no SMTP.
  - Cross-references on 12.1, 12.8, 12.12, 12.13 and 16.18.
- **New section "20. Accounts, Security and Administration"** (inserted after section 16, before the analysis sections 17–19, and numbered 20 so existing numbers don't change):

| ID | Name |
|---|---|
| 20.1 | User Registration (email + login name + password) |
| 20.2 | Login by Email or Login Name |
| 20.3 | Email Verification |
| 20.4 | Password Policy & Breached-Password Check |
| 20.5 | Validated Password Reset (bot challenge, rate limits, MFA step-up before email) |
| 20.6 | Account Recovery Codes (when there's no SMTP) |
| 20.7 | MFA by Email Code |
| 20.8 | MFA by Authenticator App (QR enrolment) |
| 20.9 | New-Device Verification |
| 20.10 | Account Lockout & Rate Limiting |
| 20.11 | First-Run Setup Wizard |
| 20.12 | SMTP Settings (optional, with test send) |
| 20.13 | Administrator User Management |
| 20.14 | Security Audit Log |

### 0A.3 Cross-references for existing internal duplicates
Add a "(see also)" note on each of these. Nothing is deleted.

| Pair | Topic |
|---|---|
| 2.4 / 15.16 | Distraction-free |
| 2.31 / 15.14 | Dark mode |
| 10.8 / 16.2 | Revision history |
| 10.9 / 16.3 | Version restoration |
| 10.10 / 16.4 | Snapshots |
| 1.15 / 16.8 | Project import |
| 1.8 / 5.20 / 6.18 / 12.15 | Shared series information |
| 2.18 / 10.5 / 12.5 | Comments |
| 10.6 / 12.7 | Suggested edits |
| 2.16 / 10.4 | Highlighting |
| 4.4 / 8.1 | Infinite canvas |
| 4.21 / 8.2 | Story cards |
| 4.22 / 8.14 | Card connections |
| 4.23 / 8.15 | Nested boards |

Also add user-term aliases on merged rows: 6.1 "Story Elements", 3.11 "Stash", 13.1 "Compile".

### 0A.4 Section 18
Rewrite the Phase 1–3 lists to match Phases 1–3 below. Phase 1 is shown as sub-phases 1.0, 1.2, 1.5 and 1.8, with a note on the review gates. The "Mobile applications" entry in Phase 3 becomes "Native mobile applications (future; iOS served by responsive web)".

## 0B. Starter solution skeleton

### Architecture
```
Shared Blazor UI (Interactive Server) ── Application services ── EF Core (SQL Server) + IFileStore + Lucene index
     │                                                                     │
Desktop: WinForms + WebView2 → Kestrel 127.0.0.1:<rand>       Cloud: Linux container → browser / iOS Safari PWA
         LocalDB 2025, %LocalAppData%\TomeFoundry\{Media,Index}        mssql:2025 container, /data volume (SMB/NFS/Azure Files)
```
Configuration keys: `Hosting:Mode` (Desktop|Cloud), `ConnectionStrings:Default`, `Storage:MediaRoot`, `Storage:IndexRoot`.

### Solution layout
```
TomeFoundry.sln
src/TomeFoundry.Domain/          EntityBase (Guid Id [EF sequential], RowVersion, CreatedUtc, UpdatedUtc, IsDeleted, OwnerId),
                                Project, MediaAsset, WorkspaceLayout
src/TomeFoundry.Application/     IFileStore, ICurrentUser, ISearchIndex, ISpeechToText (stub), ProjectService, MediaService
src/TomeFoundry.Infrastructure/  TomeFoundryDbContext (soft-delete filter, audit stamps in SaveChanges), Migrations,
                                LocalFileStore, LuceneSearchIndex, AddInfrastructure(config)
src/TomeFoundry.Web/             AppHost.Build(args, configure) [public; used by Program.cs AND Desktop]
                                Pages: Projects dashboard (list/create/edit, cover upload); /media/{id}; /panel/{id}
                                Workspace/: WorkspaceShell, Sidebar, PanelSection, PanelRegistry, WorkspaceSessionService
                                wwwroot/js/workspace.js + SortableJS; PWA manifest + service worker; responsive CSS
                                DesktopAuthMiddleware; appsettings.{Desktop,Cloud}.json; Dockerfile
src/TomeFoundry.Desktop/         WinForms net10.0-windows + Microsoft.Web.WebView2: start AppHost on 127.0.0.1:0,
                                per-launch token, MainForm, PanelWindowForm via NewWindowRequested (deferral)
tests/TomeFoundry.Tests/         xUnit
deploy/compose/compose.dev.yaml     Developer compose (builds the image from source) for local Docker Desktop use
deploy/compose/compose.yaml         Release compose: pulls the published image, no build context, ${VAR} with defaults
deploy/compose/.env.example         Every variable documented
deploy/truenas/tomefoundry.yaml      TrueNAS SCALE "Install via YAML" template (host-path datasets, inline env, no .env)
deploy/truenas/README.md            Step-by-step TrueNAS install: dataset creation, permissions, paste YAML, upgrade
deploy/linux/install.sh             Docker-edition installer (generic Linux + TrueNAS); see 0C
deploy/linux/upgrade.sh, backup.sh, uninstall.sh
deploy/ci/build-image.yml           CI workflow (GitHub Actions) to build and push the linux/amd64 image to GHCR
installer/README.md                 Desktop: WiX Burn outline: SqlLocalDB 2025 MSI + WebView2 Evergreen bootstrapper + app MSI (elevated once)
README.md
```

### Implementation steps
1. **Solution and projects** (net10.0; Desktop is net10.0-windows). Packages:
   - `Microsoft.EntityFrameworkCore.SqlServer` + `.Design`
   - `Lucene.Net`
   - `Microsoft.Web.WebView2`
   - `xunit`
   - SortableJS vendored into `wwwroot/lib`
2. **Domain + DbContext:**
   - Entity base.
   - Global `IsDeleted` filter.
   - `RowVersion` as `[Timestamp]`.
   - `SaveChanges` override stamps Created/Updated/OwnerId from `ICurrentUser`.
   - **Groundwork for Phase 1.8 sharing:**
     - Add `ProjectMember` (with an Owner row created automatically when a project is created) and `Project.Visibility` now.
     - Route every service call through an `IProjectAuthorizer`. In Phase 0 it always allows the placeholder user; in 1.8 it's replaced by real resource-based authorization without changing any service signatures.
   - Initial migration.
3. **Storage:**
   - `LocalFileStore`: `{root}/{yyyy}/{guid}{ext}`, root-containment check, image content-type allow-list, size limit.
   - `/media/{id}` streams files with the correct content type and caching headers.
4. **AppHost:**
   - Registers services.
   - `Database.Migrate()` with `EnableRetryOnFailure`.
   - Desktop: creates the media and index folders, and adds `DesktopAuthMiddleware`.
5. **Projects feature:** dashboard list, create/edit form, cover upload via `InputFile.OpenReadStream(maxAllowedSize)`, then indexed in Lucene.
6. **Workspace shell** (detail in the Phase 1 workspace spec below; skeleton scope):
   - All 12 panels are registered. Project Explorer is real; the others are placeholders.
   - Pin, slide-out and collapse work.
   - Collapsible sections work.
   - Drag between sidebars works.
   - Detach to a window works.
   - Cross-window context sync works.
   - Layout persists.
7. **Desktop host:**
   - Start the host and read the bound address from `IServerAddressesFeature`.
   - Navigate to `/desktop-auth?token=…`, then to `/`.
   - Detached panels open in `PanelWindowForm`.
   - Stop the host when the main window closes.
8. **Docker image:**
   - Multi-stage Dockerfile (`sdk:10.0` → `aspnet:10.0`), running as the image's non-root `app` user (UID 1654).
   - Exposes 8080.
   - Includes a `/healthz` endpoint, and a `--health-check` command-line mode the container healthcheck can use, because the aspnet image has no curl or wget.
9. **Docker installer package** (YAML + scripts): see 0C.
10. **Docs:** README run instructions; desktop installer outline.

## 0C. Docker-edition installer: YAML for TrueNAS SCALE and other Linux platforms
**Goal:** the Docker edition installs from YAML on TrueNAS SCALE (24.10 and later uses Docker Compose for apps, with "Discover Apps → ⋮ → Install via YAML") and on any Linux host with Docker Engine + the Compose plugin. Portainer, Unraid's Compose Manager, Synology Container Manager and OpenMediaVault all accept the same compose file. The YAML is the core of the Docker installer.

### Platform constraints the YAML and installer must handle
- **x86-64 only.** SQL Server for Linux has no ARM build. The installer refuses to install on ARM (Raspberry Pi, ARM NAS boxes) and explains why.
- **At least 2 GB RAM available for SQL Server** (4 GB+ recommended). The installer checks this and warns if it's short.
- **No build on the target.** NAS platforms pull images; they don't build them. So the release YAML references a published image `ghcr.io/<owner>/tomefoundry:<version>`, and CI (`deploy/ci/build-image.yml`) builds and pushes it.
- **TrueNAS "Install via YAML" has no `.env` file.** The TrueNAS template uses inline `environment:` values with clearly marked `CHANGE_ME` placeholders. The installer can fill these in automatically.
- **Non-root containers need matching ownership of the host folders:**
  - SQL Server runs as UID **10001** and needs its data folder.
  - The app runs as UID **1654** and needs the media/index/backups folders.
  - The installer creates and `chown`s these folders. The TrueNAS README gives the equivalent dataset ACL steps.
- **Images on a file share:** on TrueNAS, the media dataset can also be shared over SMB/NFS, so writers can browse images on the network. That satisfies the file-share requirement natively.
- **The Lucene index must be on local disk, not a network share** (file locking). It gets a separate `index` host path. The same rule applies to the desktop edition when MediaRoot is a UNC path: the index stays under `%LocalAppData%`.

### YAML design (`compose.yaml` and `truenas/tomefoundry.yaml` share the same structure)
```yaml
services:
  mssql:
    image: mcr.microsoft.com/mssql/server:2025-latest
    environment: { ACCEPT_EULA: "Y", MSSQL_PID: "Express", MSSQL_SA_PASSWORD: "<generated>" }
    volumes: [ "<data-root>/mssql:/var/opt/mssql" ]
    healthcheck: sqlcmd -C -S localhost -U sa -P "$$MSSQL_SA_PASSWORD" -Q "SELECT 1" (interval 10s, retries 12)
    restart: unless-stopped
  web:
    image: ghcr.io/<owner>/tomefoundry:<version>
    depends_on: { mssql: { condition: service_healthy } }
    environment:
      Hosting__Mode: Cloud
      ConnectionStrings__Default: Server=mssql;Database=TomeFoundry;User Id=sa;Password=<generated>;TrustServerCertificate=True
      Storage__MediaRoot: /data/media
      Storage__IndexRoot: /data/index
      Backup__Root: /data/backups
    volumes: [ "<data-root>/media:/data/media", "<data-root>/index:/data/index", "<data-root>/backups:/data/backups",
               "<data-root>/keys:/data/keys" ]   # Data Protection keys: must persist, or logins/encrypted settings break on restart
    ports: [ "<port, default 8080>:8080" ]
    healthcheck: [ "CMD", "dotnet", "TomeFoundry.Web.dll", "--health-check" ]
    restart: unless-stopped
```
- The two services talk over the default compose network; SQL Server's port 1433 isn't published to the host by default.
- There's an optional commented-out override to use an external SQL Server or Azure SQL instead: remove the `mssql` service and change the connection string.
- In 1.8 hardening, the app's first start creates a dedicated least-privilege SQL login, and the YAML switches to it, so the app no longer runs as SA.

### `deploy/linux/install.sh` (the Docker-edition installer)
1. **Preflight checks:**
   - x86-64 architecture.
   - Docker Engine and `docker compose` are present.
   - Free RAM and disk space.
   - The chosen port is free.
2. **Detect the platform:**
   - TrueNAS SCALE (`midclt` present, or `/etc/version` contains TrueNAS).
   - Otherwise, generic Linux.
3. **Prompt for settings,** with defaults, or take them as flags for an unattended install (`--data-root`, `--port`, `--version`, `--yes`):
   - Data root: `/opt/tomefoundry` on Linux, or `/mnt/<pool>/apps/tomefoundry` on TrueNAS.
   - Port.
   - Image version.
   - SA password: generated as a strong random value if not given.
4. **Create the folders** `mssql/`, `media/`, `index/`, `backups/` and `keys/`, and set ownership (10001 for `mssql`; 1654 for the rest; `keys/` mode 700).
   - Ask how HTTPS should be handled: built-in Caddy / existing reverse proxy / HTTP only. If Caddy is chosen, ask for the domain name; Caddy's ports 80/443 and certificate storage are added to the YAML.
   - SMTP isn't asked for here. The app's first-run setup wizard (Phase 1.8) asks for it in the browser, and it can be skipped.
5. **Render the YAML:**
   - **Generic Linux:** write `compose.yaml` + `.env` (mode 600) into the data root, then `docker compose up -d`.
   - **TrueNAS:** write a filled-in copy of `tomefoundry.yaml`. Then either print the instructions to paste it into *Install via YAML*, or, if the user chooses, create the app through the TrueNAS middleware API (`midclt call app.create` with the custom compose config). The middleware option needs checking against the TrueNAS version; pasting the YAML is the supported fallback.
6. **Wait for both containers to report healthy,** then print the URL plus where the credentials and data live.
7. **Companion scripts:**
   - `upgrade.sh`: back up first, pull the new image tag, `up -d`. Migrations run automatically at startup.
   - `backup.sh`: SQL `BACKUP DATABASE` to `/data/backups` + a tar of media.
   - `uninstall.sh`: keeps the data unless `--purge` is given.

Distribution: one release archive, `tomefoundry-docker-<version>.tar.gz`, containing `deploy/compose`, `deploy/truenas` and `deploy/linux`, with the image tag pinned in the YAML to that version.

### Workspace shell spec (built in the skeleton, then filled with real panels in Phases 1–2)
- **PanelRegistry:** `PanelDescriptor { Id, Title, Icon, ComponentType, DefaultDock (Left|Right), Order }`.
  - Default left: ProjectExplorer, Chapters, Scenes, Characters, Locations, Plotlines, Research.
  - Default right: SceneDetails, CharacterReferences, WritingGoals, AiAssistant, Notes.
- **Sidebar states:** `Pinned` (grid column reserves width; resizable), `SlideOut` (overlay that auto-hides on focus loss), `Collapsed` (icon rail; clicking an icon opens it as a slide-out). There's a pin toggle in the header.
- **Moving panels:** SortableJS with a shared `group` on both sidebar lists. On drop, JS calls `[JSInvokable] OnPanelMoved(panelId, dock, index)`. Blazor owns the state and re-renders.
- **Detaching panels:**
  - Trigger: `dragend` with the drop point outside the window bounds, or the header's "Pop out" button.
  - JS calls `window.open('/panel/{id}?project={pid}', name, 'popup,…bounds')`.
  - Desktop gets a native Form; the browser gets a popup, with the button as fallback if the popup is blocked.
  - On close, the panel re-docks to its previous dock and index.
- **Cross-window state:** a singleton `WorkspaceSessionService`, keyed by (OwnerId, ProjectId), holds the layout and the editor context (selected chapter/scene) and raises events that every circuit subscribes to. Single-instance cloud works as-is; multi-instance scale-out would need a Redis backplane (noted for Phase 3).
- **Persistence:** `WorkspaceLayout` JSON (docks, order, collapsed sections, pin states, detached windows with bounds), saved with a 1-second debounce and restored on load.

### Phase 0 verification
1. `dotnet build TomeFoundry.sln` and `dotnet test`. Tests:
   - `LocalFileStore`: save/read/delete and path-traversal rejection.
   - `ProjectService` CRUD + soft delete against a LocalDB test DB.
   - Lucene index/search.
   - Panel-move/layout serialization.
2. `dotnet run --project src/TomeFoundry.Web` (Cloud mode against LocalDB):
   - Create a project and upload a cover.
   - Confirm the file is under MediaRoot, the SQL row exists, and `/media/{id}` renders.
   - Search finds the project.
   - The layout works at a narrow (phone) width.
3. `dotnet run --project src/TomeFoundry.Desktop`:
   - Same flow in WebView2.
   - A request to the port from a browser without the token gets 401.
4. Workspace, in both the browser and the desktop:
   - Pin, slide-out and collapse each sidebar; collapse sections.
   - Drag Characters left→right.
   - Pop out Locations by dragging and by the button.
   - Change the scene context and confirm the detached panel follows.
   - Closing the window re-docks the panel.
   - Restart and confirm the layout is restored.
5. Catalog:
   - All 24 user features are traceable (0A.1).
   - 36 new rows (13 from the feature list + 15.27–15.32 + 12.16–12.18 + 20.1–20.14), with numbering continuous per section.
   - Still UTF-8 with CRLF and tab-delimited.
6. Docker installer package, checked to the extent possible here:
   - All YAML files parse (checked with a YAML parser).
   - `compose.yaml` and `truenas/tomefoundry.yaml` declare the same services, volumes and environment keys.
   - `install.sh` passes `bash -n` and shellcheck (if available), and a `--dry-run` mode prints the rendered YAML without touching Docker.
7. Not verifiable in this environment, because Docker isn't installed and there's no Linux or TrueNAS host. These are deferred to the **Phase 1.8 hardening** item (or run earlier by the user):
   - `docker compose -f deploy/compose/compose.dev.yaml up --build` on Docker Desktop.
   - `install.sh` on a generic Linux VM (e.g. Ubuntu with Docker).
   - Install via YAML on TrueNAS SCALE.
   - Confirming the media dataset is reachable over SMB.
   - An upgrade/backup round-trip.

---

# PHASE 1: Core Writing Platform (Essential), delivered in four sub-phases
**Goal:** a complete, polished drafting experience that competes with Scrivener, in both editions.

**Review gates:** at the end of Phase 0 and of each sub-phase (1.0, 1.2, 1.5) there's a review with the user.
- Revisions found in a review go into the **Phase 1.8 revision backlog**. They don't interrupt the next sub-phase, unless the issue blocks it (e.g. data loss or a broken build). In that case it's fixed in place and also logged in the backlog.
- The scope of each later sub-phase may be adjusted at its review.
- **Until Phase 1.8, the cloud edition runs as a single placeholder user.** It's suitable for development and test, not for multi-user deployment.

## Phase 1.0: Critical Core (Projects, Manuscript Structure, Editor, Workspace)
| Area | Features (catalog IDs) | Implementation notes |
|---|---|---|
| Projects | Dashboard, create, metadata, cover, favorites, archive, multiple projects, workspace switching (1.1, 1.2, 1.5, 1.10, 1.11, 1.13, 1.17, 15.23) | Extends the Phase 0 Projects feature; Project Explorer panel |
| Manuscript structure | Tree of parts/chapters/scenes/folders, drag-and-drop reordering, split/merge, chapter/scene status, summaries, front/back matter (3.1–3.10, 3.12–3.15, 3.23, 3.24) | `ManuscriptNode` hierarchy (ParentId, SortOrder, NodeType, Status, Summary); Chapters and Scenes panels (left); Scene Details panel (right) shows status, summary and metadata |
| Editor | Rich text, fonts/sizes/spacing/alignment, styling, headings, lists, block quotes, highlighting, find/replace, undo/redo, word and character counts, **2.35 style sheets**, single scene/chapter editing, continuous view, split screen (2.1, 2.7–2.16, 2.19, 2.21–2.23, 2.27–2.30) | **TipTap (ProseMirror)** via JS interop. Content is stored as ProseMirror JSON + a plain-text copy (for counts and search). It's chosen now because the same model later supports comments, screenplay nodes and Yjs collaboration. **Autosave (2.26, 16.1) is included here as essential**: a debounced save to SQL, so no work is lost before versioning arrives in 1.5 |
| Workspace | Modern workspace, customizable/resizable panels, pin panels, navigation sidebar, collapsible sidebar, context panel, multiple open documents, favorites, navigation history, light/dark mode, themes, typography, accessibility fonts, keyboard shortcuts, **15.27–15.32** (15.1–15.9, 15.11–15.15, 15.17, 2.31–2.33) | Turns the Phase 0 shell into the production shell. Real panels: Project Explorer, Chapters, Scenes, Scene Details. Panels whose features come later (Characters, Locations, Plotlines, Research, Character References, Writing Goals, AI Assistant, Notes) show an "available in a later phase" state, but can still be moved and detached |

**Phase 1.0 exit criteria:**
- In both editions, a user can create a project, build a part/chapter/scene tree, reorder it by drag and drop, and write formatted text that autosaves.
- The sidebar requirements all work: pin, slide-out and collapse; sections; moving between sidebars; detaching to a window.
- The layout persists.

**Review gate:** findings go to the 1.8 backlog.

## Phase 1.2: Import/Export, Writing Modes, Research & Notes
| Area | Features (catalog IDs) | Implementation notes |
|---|---|---|
| Import | Project import, Word, Markdown, plain text, **Scrivener import** (1.15, 16.8–16.11, **16.19**) | Word: `DocumentFormat.OpenXml` → editor JSON. Scrivener: parse the `.scrivx` XML binder into a `ManuscriptNode` tree, with RTF content converted via **RtfPipe** |
| Export / basic compile | Project export, manuscript compilation, DOCX, PDF, Markdown, plain text, RTF (1.16, 13.1–13.3, 13.6–13.8, 16.14) | DOCX: OpenXml. PDF: **QuestPDF** (free Community licence below its revenue threshold; check the terms). A single default compile profile; the full Compile/profiles work stays in Phase 3 |
| Writing modes | Distraction-free, full-screen, typewriter, page view (2.4–2.6, 2.34, 15.16) | CSS modes in the shell; distraction-free auto-collapses both sidebars, and they can still be summoned as slide-outs |
| Research & notes | Research library, notes, images, PDFs, URL bookmarks, file attachments, chapter/scene research and notes, side-by-side reference, research side panel (7.1–7.4, 7.6, 7.7, 7.10, 7.11, 7.18, 3.16, 3.17, 2.20) | `ResearchItem` (Note, Image, Pdf, Link, File) stored via IFileStore; PDFs shown in the browser's built-in viewer via `/media/{id}`. Research panel (left) and Notes panel (right) become real |

**Phase 1.2 exit criteria:**
- A Word document and a Scrivener project import with their structure intact.
- A manuscript exports to DOCX and PDF.
- The writing modes work.
- Research items and chapter/scene notes can be created, viewed beside the editor, and attached via the file store in both editions.

**Review gate:** findings go to the 1.8 backlog.

## Phase 1.5: Story Foundations, Versioning and Productivity
| Area | Features (catalog IDs) | Implementation notes |
|---|---|---|
| Templates | Project templates, custom templates, guided writing templates, story structures (1.3, 1.4, **1.20**, 4.7–4.11) | Templates are JSON seeds: tree structure, beats, prompts |
| Planning | Traditional outline, corkboard, multiple manuscript views (4.1, 4.3, 3.21) | Outline and corkboard are alternate views over `ManuscriptNode` |
| Story Bible (basic) | Characters, locations, Story Bible (5.1, 5.2, 5.5, 6.1, 6.3–6.5) | `StoryElement` (Type: Character, Location, Object, Plot, Theme; JSON custom fields); images through IFileStore. Characters and Locations panels become real |
| Stash | 3.11, 4.26, 7.19, 7.20 | `IsStashed` flag + Stash panel; dragging into the Stash panel stashes the item |
| Comments (basic) | **15.25**, 2.18, 10.5 | Polymorphic `Comment` (TargetType, TargetId, AnchorJson); TipTap comment marks for text anchors |
| Versioning | Snapshots, revision history, restore, content recovery (10.8–10.10, 16.2–16.4, 16.17) | `Snapshot` (TargetType, TargetId, Content compressed with `COMPRESS()`); manual and automatic snapshots |
| Goals & tasks | Daily/session/project goals and stats, progress, tasks, deadlines (11.1, 11.4, 11.6, 11.7, 11.9, 11.10, 11.12, 11.13, **11.16**) | `WritingSession` rows record word deltas per session; the Writing Goals panel becomes real |
| Search | Project search, quick search over manuscript, research and Story Bible content (1.14, 15.10) | Extends the Phase 0 Lucene index to every content type |
| Backup | Automatic backups, local storage (16.5, 16.7) | Desktop: scheduled `BACKUP DATABASE` plus a zip of media and index into a user-chosen folder. Cloud: volume/managed backups |

**Phase 1.5 exit criteria:**
- A project can start from a template.
- Characters and locations are managed in the Story Bible.
- Snapshots can be taken and restored.
- Goals and session statistics are tracked.
- Search covers all content.
- Desktop backups run and can be restored.

**Review gate:** findings go to the 1.8 backlog.

## Phase 1.8: Identity, Security & Project Sharing + Phase 0–1.5 Revisions
This applies to **both editions** (same front-end and code path). In the desktop edition the accounts are local to that machine. Email-based features need SMTP and, for links to work from another device, a reachable site URL, so they're mainly useful in the Docker/cloud edition.

### 1.8.1 Foundation
- **ASP.NET Core Identity** (.NET 10) with `ApplicationUser : IdentityUser<Guid>`, stored in the same SQL Server database through EF Core.
- The account pages (register, login, MFA, reset, manage) are built from the `dotnet new blazor --auth Individual` scaffolding as **static SSR pages**, because cookie sign-in needs plain HTTP requests rather than the interactive circuit. They're restyled to match the app.
- A real `ICurrentUser` replaces the Phase 0 placeholder. `WorkspaceSessionService` is keyed by the authenticated user.
- **Data Protection keys persist** (they protect cookies, tokens and the encrypted SMTP password):
  - Docker: a `/data/keys` volume.
  - Desktop: `%LocalAppData%\TomeFoundry\keys`, protected with DPAPI (`ProtectKeysWithDpapi`).

### 1.8.2 First-run setup wizard (`/setup`, shown only while no administrator exists)
1. **Create the administrator account** (email, login name, password). The first user becomes Administrator.
2. **Site URL** (used in email links). The default is detected from the request; on desktop it's `http://localhost`.
3. **Registration mode:** Open / Invitation-only / Disabled.
4. **SMTP settings (optional; Skip allowed):** host, port, security (None/STARTTLS/SSL), username, password, from address and name, plus a **Send test email** button.
   - The password is encrypted with Data Protection before it's stored.
   - The same settings are available later under **Settings → Email (SMTP)** (administrator only).
   - Mail is sent through **MailKit**.
5. **If SMTP is skipped:** generate **10 single-use account recovery codes** for the administrator. They're shown once, with Download (.txt), Copy and Print buttons, and the user must tick "I have saved these codes" to continue. Only hashes are stored.
   - Every user who registers while SMTP isn't configured gets the same recovery-code step.
   - Users can regenerate their codes in their profile, which invalidates the old ones.

### 1.8.3 Registration & login
- **Register:** email + login name + password + confirm, plus bot protection (see 1.8.5).
  - Login names are unique, 3–32 characters (`[A-Za-z0-9._-]`), case-insensitive. Emails are unique.
  - **Password policy** (NIST SP 800-63B style): at least 12 characters, no forced composition rules, checked against a common-password list. An optional *Have I Been Pwned* k-anonymity check runs when internet access is available.
  - **Email confirmation:** required when SMTP is configured, using a confirmation link. Without SMTP, the account is active but flagged "email unverified", and an administrator can mark it verified.
- **Login:** **email or login name** + password, with "Remember me".
- **Additional validation at login:**
  - If MFA is enabled, a second-step challenge (1.8.4).
  - **New-device verification:** if MFA isn't enabled and the browser or device isn't recognized, a 6-digit code is emailed (when SMTP is configured) and must be entered.
    - A device is remembered for 30 days through Identity's remember-client cookie plus a `UserDevice` record (name, first/last seen, IP). Users can revoke devices in their profile.
    - Without SMTP, users are prompted to enable an authenticator app.
  - **Post-login security check:** if the email is unverified, there's no MFA, or recovery codes haven't been saved, a "Secure your account" page prompts the user to finish setup. Administrators can make MFA **required** for all users.
- **Lockout:** 5 failed attempts locks the account for 15 minutes (Identity lockout). Per-IP and per-account rate limiting uses `Microsoft.AspNetCore.RateLimiting`.
- **Sessions:** changing the password, resetting it, changing MFA or revoking a device updates the security stamp, which signs out other sessions.

### 1.8.4 Multi-factor authentication (selectable per user in Profile → Security)
- **Authenticator app (TOTP):**
  - Identity's authenticator key builds the `otpauth://totp/Tome Foundry:{login}?secret=…&issuer=Tome Foundry` URI.
  - A **QR code** is generated server-side as an inline SVG with **QRCoder** (MIT). The key is also shown in grouped text for manual entry.
  - The user must enter a valid code to finish enrolment.
  - Works with Microsoft/Google Authenticator, Authy, 1Password and similar apps.
- **Email code:**
  - A 6-digit code with a 10-minute lifetime, sent via SMTP (Identity's email token provider).
  - **Only offered when SMTP is configured.** If SMTP is later removed, these users are warned and prompted to switch to TOTP.
- **Either or both can be enabled.** At login the user picks a method, and their preferred method is the default.
- **Two-factor recovery codes** (Identity's `GenerateNewTwoFactorRecoveryCodesAsync`) are issued when MFA is turned on. They're shown once with download/print, and work at the MFA prompt.
- (Possible extra: .NET 10 Identity supports **passkeys**/WebAuthn and could be offered later. Logged as a candidate, not in scope.)

### 1.8.5 Password reset with validation *before* any email is sent
1. **Forgot password** page: email or login name + **bot protection**.
   - Default is **ALTCHA**: a self-hosted proof-of-work challenge that needs no third-party service, so it works on NAS and offline installs.
   - **Cloudflare Turnstile** is an optional configurable alternative.
2. **Rate limits** per IP and per account (e.g. 3 requests per hour per account). The response is always the same generic message, so it doesn't reveal whether an account exists.
3. **Step-up check:** if the account has an authenticator app enabled, a valid TOTP code (or a 2FA recovery code) is required **before** the reset email is sent.
4. **Reset email:** an Identity reset token in a link that expires after 30 minutes and works once. The account's email must be confirmed, otherwise an administrator has to help.
5. After the reset: the security stamp updates (all sessions end), a "your password was changed" notice is emailed, and the event is audit-logged.
6. **No-SMTP path:** login name + an **account recovery code** (1.8.2), plus TOTP if it's enabled, lets the user set a new password directly. The used code is consumed.
7. **Administrator reset:** an administrator can issue a one-time reset link or code for a user, and the action is audit-logged.

### 1.8.6 Project privacy, sharing & permissions
- **`Project.Visibility`: Private (default) | Shared.** It's the writer's choice and can be toggled at any time.
  - Switching to Private **suspends** every other member's access; their memberships are kept in case it's shared again.
  - Switching back to Shared restores them, with a confirmation dialog.
- **Roles** (`ProjectMember`: ProjectId, UserId, Role, AddedUtc, AddedBy):

| Role | Read | Comment / annotate | Edit content & structure | Manage sharing / delete project |
|---|---|---|---|---|
| **Owner** | ✓ | ✓ | ✓ | ✓ |
| **Full edit** | ✓ | ✓ | ✓ | — |
| **Annotate only** | ✓ | ✓ | — | — |
| **View only** | ✓ | — | — | — |

- **Email invitations** (`ProjectInvitation`: ProjectId, Email, Role, TokenHash, ExpiresUtc (7 days), Status, InvitedBy):
  - The Share dialog takes email addresses and a role, and sends an email with an accept link.
  - The invitee signs in, or registers if they're new; if the registration mode is Invitation-only, an invite permits registration.
  - Accepting binds the membership to the account.
  - The owner can resend, revoke, change roles or remove members.
  - **Without SMTP:** the Share dialog shows a **copyable invite link**, and a pending invite appears on the invitee's dashboard when they sign in with that email. This is the only fallback; email remains the main method.
- **Enforcement is in the service layer, not just the UI:**
  - ASP.NET Core resource-based authorization (`ProjectAuthorizationHandler` with `View`, `Annotate`, `Edit` and `Manage` requirements) is called by every Application service method.
  - The EF global filter changes from `OwnerId` to "projects where the current user has an active membership".
  - `/media/{id}` checks the project the media belongs to.
  - Detached panel windows check the same permissions.
- **What each role sees in the UI:**
  - View only: the TipTap editor is read-only, drag and drop is disabled, and the panels are read-only.
  - Annotate only: the editor is read-only, but comment marks are allowed (this needs Comments from Phase 1.5). Notes are read-only.
  - The workspace shows a role badge.
- **Concurrent editing before Phase 3 collaboration:**
  - Each scene gets a soft edit lock with a heartbeat ("Alex is editing this scene"), so other Full-edit members get read-only access to that scene until the lock is released.
  - `RowVersion` optimistic concurrency shows a conflict dialog if a save collides.
  - Real-time co-editing remains Phase 3.
- **Audit log** (`SecurityAuditEvent`): logins, failures, lockouts, MFA changes, resets, recovery-code use, invitations, role changes, visibility changes. Users see their own events; administrators see all of them.

### 1.8.7 Administration (Settings → Users / Security / Email)
- User list: unlock, disable, force a password reset, mark email verified, reset MFA (audited).
- Registration mode.
- Require MFA.
- SMTP settings and test.
- Bot-protection provider.

### 1.8.8 Transport security for self-hosted installs
- Cookies are `Secure`/`HttpOnly`/`SameSite=Lax`.
- Forwarded-headers support for running behind a reverse proxy.
- The compose YAML includes an optional, commented-out **Caddy** service for automatic HTTPS. The installer asks: "HTTPS via built-in Caddy / I have a reverse proxy / HTTP only (LAN, not recommended)".
- Desktop runs over loopback HTTP, protected by the Phase 0 per-launch token.

| Area | Scope | Implementation notes |
|---|---|---|
| Identity, security & sharing | 1.8.1–1.8.8 above | Packages: Identity EF Core, MailKit, QRCoder, ALTCHA (.NET server library or a small built-in verifier) |
| Revision backlog | Everything logged at the Phase 0, 1.0, 1.2 and 1.5 reviews | Prioritized with the user at the start of 1.8 |
| Hardening | Run the Docker compose stack end to end; run `install.sh` on a generic Linux VM; install via YAML on TrueNAS SCALE; check upgrade/backup/uninstall; create a dedicated least-privilege SQL login in place of SA; build the desktop WiX installer for real | Closes the items that can't be verified in this environment |

**Phase 1.8 verification** (automated integration tests plus manual checks, in both editions):
- Setup wizard: once with SMTP (a local test SMTP server such as **smtp4dev** catches the mail) and once with Skip, confirming the recovery codes are shown, downloadable and work.
- Register and confirm email; log in with the email and then with the login name.
- Lockout after 5 failures.
- New-device email code.
- TOTP enrolment by scanning the QR code with a phone authenticator, then logging in with TOTP; email-code MFA; a 2FA recovery code.
- Password reset:
  - The bot challenge is required.
  - Requests for unknown accounts get the identical generic response.
  - TOTP is required before the email for MFA users.
  - The link expires and works only once.
  - Other sessions are signed out.
  - The no-SMTP recovery-code path works.
- Sharing:
  - A private project is invisible to others.
  - Invite by email as View, Annotate and Edit, then confirm each role's limits **at the API/service level** (direct calls are rejected), not just in the UI.
  - Toggling to Private suspends access; toggling back restores it.
  - Revoking an invite works.
  - Media URLs from a project the user can't access return 403.
- Scene edit lock and save-conflict dialog with two Full-edit users.
- Audit events are recorded for each of the above.

**Phase 1.8 exit criteria:**
- Per-user registration, login, MFA, password reset and project sharing with View, Annotate and Edit roles work in both editions.
- Data isolation holds.
- All accepted review revisions are complete.
- Both editions pass the full verification checklist.
- This marks Phase 1 complete.

---

# PHASE 2: Advanced Story Development (High)
**Goal:** Novelcrafter-level story intelligence combined with Milanote-level visual planning.

| Area | Features (catalog IDs) | Implementation notes |
|---|---|---|
| Story Elements (full) | Objects, organizations, plots, **themes**, lore, custom categories/fields, aliases, progressions (5.3–5.14, 5.18, 6.2, 6.6–6.10, 6.15–6.17, **4.29**) | Extends `StoryElement` + `ElementProgression` (element, timeline point, field changes) |
| Knowledge graph | Relationships, bidirectional links, relationship visualization, cross-links to research (5.10, 5.11, 6.11, 6.12, 7.16, 7.17, 7.23) | `ElementLink` (FromId, ToId, LinkType) is queried in both directions; the graph is drawn with a JS graph library (e.g. Cytoscape.js) |
| Codex | **6.21**, 6.13, 6.14, 5.15, 5.21 | Mention scanner over plain text using names and aliases; candidate list → approve into Story Elements; Character References panel |
| Visual planning boards | Infinite canvas, cards, connections, nested boards, moodboards, mind maps, color coding (4.2, 4.4, 4.21–4.24, 8.1–8.16, 8.19, 8.20, 6.20) | **Konva.js** (MIT) canvas via JS interop; `Board` / `BoardItem` (references an element, scene or media) / `BoardConnection` |
| Research board | 7.12, 7.8, 7.9, 7.11, 7.13, 7.15 | Uses the same board engine, with research item cards |
| Plotting | Story beats, plot points, subplots, arcs, POV tracking, timeline, story matrix, grid (4.5, 4.6, 4.12–4.20, 4.25, 4.28) | Plotlines panel; timeline and matrix views over scenes + elements |
| Screenplay | **2.36** | TipTap custom nodes (SceneHeading, Action, Character, Dialogue, Parenthetical, Transition) + keymap; Courier page-view CSS |
| Script I/O | **16.20 Fountain**, **16.21 Final Draft import**, 13.9 FDX export | Fountain: plain-text parser/writer. FDX: XML mapping to the screenplay nodes |
| AI assistant | 9.1–9.21, 9.24–9.37, **9.38** | `Microsoft.Extensions.AI` (`IChatClient`): cloud providers or local Ollama (9.29). Off by default. AI Assistant panel, prompt templates, context selection/exclusion, a review-before-insert flow. Option: SQL Server 2025 `VECTOR` type for manuscript retrieval (confirm it's supported in LocalDB/Express), with Lucene as fallback |
| Speech-to-text | **2.37** | JS `MediaRecorder` → upload → `ISpeechToText`: Azure AI Speech, or local **Whisper.net** on desktop. On iOS the keyboard's built-in dictation also works |
| Editing tools | Spelling, grammar, style, repetition, dialogue/scene-length analysis, review dashboard (10.1–10.4, 10.12–10.19) | Spelling: the browser's built-in spellcheck (WebView2/Chromium). Grammar: LanguageTool (self-hostable container, or the desktop calls its public/self-hosted API) |
| Analytics | Heatmaps, characters per scene, manuscript stats (5.16, 5.22, 5.23, 11.8, 11.11, 11.14, 11.15) | Built from mention-scan data |
| Import | HTML, EPUB import (16.12, 16.13) | EPUB is a zip of XHTML → editor JSON |
| iOS | **15.26**, 15.18 | Responsive refinements for phone/tablet; the PWA is installable; touch drag in SortableJS |

**Phase 2 exit criteria:**
- The connected Story Bible and Codex work.
- Boards and the timeline are linked to the manuscript.
- Screenplay projects can be written and exchanged as Fountain/FDX.
- Optional AI works with both a cloud provider and a local model.
- Dictation works on the desktop and in the cloud.

---

# PHASE 3: Publishing and Professional Features (Advanced)
**Goal:** an integrated authoring, editing and publishing platform.

| Area | Features (catalog IDs) | Implementation notes |
|---|---|---|
| Collaboration (cloud only) | Real-time co-editing, live cursors, threaded comments, suggested edits, accept/reject, private links, shared boards, team workspaces (12.2–12.7, 12.9–12.11, 12.14, 12.15, 10.6, 10.7). Sharing, invitations and permissions are already delivered in Phase 1.8 | **Yjs** with the TipTap collaboration extension over SignalR (or y-websocket), replacing the 1.8 scene edit locks. Suggestion marks. Uses the 1.8 roles. Redis backplane so the app can scale beyond one instance |
| Version comparison | 10.11 | Diff of the plain-text projections, with an HTML side-by-side view |
| Series & pen names | 1.7, 1.8, 1.9, 5.20, 6.18, 16.15, 16.16, 7.21 | `Series` entity; Story Elements scoped to a Series and shared across its books |
| Compile / publishing | EPUB, print-ready PDF, trim sizes, typesetting templates, headings, drop caps, headers/footers, page numbers, justification, hyphenation, export profiles, preview (13.4, 13.10–13.19, 13.28–13.30) | Export profiles as JSON. EPUB 3 generator (XHTML + OPF). QuestPDF layout engine for print. Note: MOBI (13.5) is obsolete (Amazon KDP accepts EPUB), so it's recommended to drop it |
| Cover designer | 13.20–13.27, 9.22, 9.23 | Konva-based designer reusing the board engine; CMYK/bleed via the PDF pipeline |
| Reader portal & monetization | 14.1–14.21 | Cloud only: a separate public site module, a payment provider (e.g. Stripe), analytics |
| Sync (if chosen) | 15.22, 16.6 | Possible because of the GUID/RowVersion/soft-delete design: desktop ↔ cloud change-feed sync with conflict prompts |
| Native mobile | 15.21 (future) | Only if needed: a .NET MAUI Blazor Hybrid app reusing the Razor components |

**Phase 3 exit criteria:**
- Co-authors can edit together in the cloud.
- A book can be compiled to store-ready EPUB and print PDF with a designed cover.
- Optionally, chapters can be published to readers.

---

## Cross-phase verification approach
- Every phase is run in **both** hosts (Desktop/LocalDB and Web/LocalDB locally; Docker when available). A feature isn't done until it works in both, except where it's marked cloud-only.
- Integration tests run against a LocalDB test database. Each phase adds tests for its services: import/export round-trips (Scrivener, Fountain, FDX, DOCX), compile output validation (EPUBCheck for EPUB), and mention-scanner accuracy.
- Catalog traceability: every catalog row in a phase's list maps to a delivered feature or is explicitly deferred.
