# Phase 0 Completion Report

**Date:** 2026-12-03  **Status:** complete, ready for the Phase 0 review.
Findings below go into the **Phase 1.8 revision backlog** unless they block Phase 1.0.

## 1. Deliverables

| # | Deliverable | Status |
|---|---|---|
| 1 | Catalog updated in place (`Product Feature Catalog.txt`) | Done. 370 → 406 feature rows (+36: 13 from the core list, 15.27–15.32, 12.16–12.18, 20.1–20.14). Cross-references for the 14 duplicate groups, user-term aliases, and section 18 rewritten as Phases 0, 1.0, 1.2, 1.5, 1.8, 2, 3. UTF-8 and CRLF kept. Original saved as `Plan/Product Feature Catalog.original.txt` |
| 2 | Solution (.NET 10): Domain, Application, Infrastructure, UI, Web, Desktop, Tests | Done |
| 3 | SQL Server data layer: EF Core 10, initial migration, sync-ready entity base, soft delete, rowversion concurrency | Done |
| 4 | File store for images (local folder / UNC / volume) and `/media/{id}` with permission checks | Done |
| 5 | Lucene.NET search index (LocalDB has no full-text search) | Done |
| 6 | Projects feature: dashboard, create/edit/delete, favorites, archive, search, cover upload | Done |
| 7 | Workspace shell:<br>- 12 panels<br>- pinned / slide-out / collapsed sidebars<br>- collapsible sections and resizing<br>- drag between sidebars<br>- detach to window (desktop: native window)<br>- cross-window context<br>- layout persistence and restore | Done |
| 8 | Groundwork for Phase 1.8 security: `ProjectMember` with automatic Owner, `Project.Visibility`, role matrix (Owner / Full edit / Annotate / View), checked on every service call | Done |
| 9 | Desktop host: loopback-only server with a per-launch token, single instance, external links open in the default browser | Done |
| 10 | PWA support (manifest, service worker, icons) and phone layout (drawers) | Done |
| 11 | Docker image: multi-stage Dockerfile, non-root user, self health check | Written, not built (no Docker here) |
| 12 | Docker-edition installer package:<br>- `compose.yaml` (+ optional Caddy HTTPS profile), `compose.dev.yaml`, `.env.example`<br>- TrueNAS YAML + README<br>- `install.sh`, `backup.sh`, `upgrade.sh`, `uninstall.sh`<br>- CI workflow | Written; verified as far as possible here (see 2.4) |
| 13 | Desktop installer outline (`installer/README.md`) | Done (outline only, as planned) |
| 14 | Documentation: root `README.md`, `tests/e2e/README.md` | Done |

## 2. Verification results

### 2.1 Automated tests: `dotnet test` → 64/64 passed

| Area | What's tested |
|---|---|
| File store | Round trip; 7 path-escape attempts rejected; invalid extensions rejected |
| Search index | Prefix search on title and body; upsert and delete; project filtering; survives reopening |
| Workspace layout | Defaults match the requirements; moves; detach and re-dock to the previous position; serialization; corrupt-JSON fallback; normalization |
| Shared workspace session | One session per user shared by all windows; change events; debounced save; restore after restart; no persistence after suspend |
| Role matrix | Owner, Editor, Annotator and Viewer, each with Private and Shared visibility |
| Image validation | Detected by file signature: PNG, JPEG, GIF and WebP accepted; SVG, PDF and EXE rejected |
| Desktop token middleware | Rejects requests with no or wrong token; accepts a valid token; HttpOnly + SameSite=Strict cookie; refuses open redirects |
| Projects (LocalDB, real migrations) | Owner membership and audit fields; list access and ordering; search; concurrency conflicts; validation; soft delete; non-members see nothing; roles enforced in services; Private suspends other members; cover upload served only to members; replacing a cover deletes the old file; non-image and oversized uploads rejected |

All test databases are created per test class and dropped afterwards.

### 2.2 Web host (Cloud mode) in Microsoft Edge: 30/30 checks passed

The checks were run from a clean state. They covered:
- every project flow;
- cover upload served as `image/png`;
- all three sidebar modes, section collapse and resize;
- dragging Characters to the right sidebar;
- pop-out windows, including Scene Details following the main window, a detached explorer navigating the main window, "Dock back", and re-docking at the original position on close;
- layout restore after a reload, including re-attaching to a still-open panel window;
- phone width (390 px): sidebars become drawers;
- no browser console errors and no server errors.

### 2.3 Desktop host (real WinForms + WebView2 app): 17/17 checks passed

- **Security:** the loopback server answered HTTP 401 without the launch token, and it is bound to `127.0.0.1` only.
- **Features:** project and cover creation, drag between sidebars, Scene Details as a **native window** that follows the main window, "Dock back", Locations detached.
- **Restart:** after closing the main window, the app exited cleanly. On relaunch, Characters was still on the right, the left sidebar was still unpinned, **Locations reopened as a native window**, and closing that window re-docked it (in 44 ms).
- **Published build:** the self-contained `win-x64` build is a GUI executable with no console window, renders all 12 panels, and has no failed requests.

### 2.4 Docker-edition package (checked without Docker)

- All 5 scripts pass `bash -n`.
- `install.sh --dry-run` succeeds for generic Linux and for TrueNAS, with and without Caddy HTTPS.
- Every YAML file parses.
- The release compose file and the rendered TrueNAS YAML declare identical services, environment keys, mounts and healthchecks.
- No placeholders remain after rendering, SQL Server's port isn't published, and the Express edition is used everywhere.

These checks found and fixed two installer bugs: a `sed` pipeline that ignored its input, and the `hostname -I` fallback.

## 3. Changes from the plan, and why

1. **A new project, `TomeFoundry.UI`** (Razor class library), holds the shared front-end and `AppHost`. If the desktop host referenced the Web project directly, the static files would be served under different URLs, so both hosts now reference this library.
2. **Both host projects set `RequiresAspNetWebAssets=true`.** The SDK only serves `blazor.web.js` from a project that contains `.razor` files itself.
3. **The desktop project uses `OutputType=Exe` with a GUI app host.** The ASP.NET Core framework-asset package skips `WinExe` projects. A small project target keeps the executable a Windows GUI program; this was verified on the build and publish output.
4. **Data Protection key persistence was brought forward** from 1.8. The `/data/keys` volume was already in the YAML, and without persistence a container restart invalidates open sessions. On desktop the keys are protected with DPAPI.
5. **The solution file is `TomeFoundry.slnx`** (the .NET 10 default) rather than `.sln`.
6. **The workspace session is keyed per user**, not per (user, project). One default layout per user is enough until Phase 1.0 introduces project workspaces.
7. **Prerendering is off.** The workspace is fully interactive and keeps per-window state.
8. **The web dev database is `TomeFoundry_Web`**, separate from the desktop's `Tome Foundry`, so the two hosts don't share data on a developer machine.
9. **End-to-end scripts were added** in `tests/e2e/` so later phase reviews can rerun them.
10. **Panel icons are emoji placeholders**, to be replaced by an icon set with the Phase 1.0 appearance themes.

## 4. Not verifiable here: Phase 1.8 hardening

These need Docker, a Linux VM or TrueNAS:
- building the image and running `compose.dev.yaml`;
- `install.sh` on a Linux VM;
- Install via YAML on TrueNAS SCALE, the experimental `--truenas-api` path, and sharing `media` over SMB;
- a backup → upgrade → uninstall round trip;
- confirming that `/opt/mssql-tools18/bin/sqlcmd` exists in `mssql/server:2025-latest`, which the healthcheck and `backup.sh` use;
- building the WiX desktop installer.

## 5. Findings for the Phase 1.8 revision backlog

| # | Finding | Proposed action |
|---|---|---|
| R1 | Image name `ghcr.io/OWNER/tomefoundry` is a placeholder; the installer warns about it | Decide on the registry/organisation; CI then fills it in |
| R2 | The app connects to SQL Server as `sa` | Create a least-privilege login on first start (already planned for 1.8) |
| R3 | **Drag to the desktop** (native drag beyond the window edge) can't be automated; the pop-out button path is fully verified | Try it by hand in Edge and in the desktop app during the Phase 0 review; also confirm WebView2 reports dragend coordinates outside the window |
| R4 | Reloading a detached panel window sends a re-dock beacon and then re-detaches; in theory the order could race | Check during the review; if seen, have the server ignore re-docks within ~1 s of a detach for the same panel |
| R5 | A soft-deleted project keeps its cover file and media row | Add a retention/cleanup policy with content recovery (Phase 1.5 versioning) |
| R6 | The favorite flag is stored on the project, so it would be shared by every member once sharing exists | Move favorites to a per-user table with sharing (1.8) |
| R7 | Data Protection keys in Docker are protected only by folder permissions (mode 700) | Encrypt them with a certificate when sign-in arrives (1.8) |
| R8 | The workspace session is in-memory, per server instance | Fine for desktop and a single container; a backplane is needed only for a scaled-out cloud (Phase 3) |
| R9 | First start on a new machine waits for LocalDB to create its instance (a few seconds) | Show a splash/progress window in the desktop host (1.0 polish) |
| R10 | The default Blazor reconnect banner appears if the connection drops | Restyle it with the Phase 1.0 appearance themes |

## 6. How to review

1. Read the catalog changes; compare them with `Plan/Product Feature Catalog.original.txt`.
2. `dotnet test TomeFoundry.slnx`
3. `dotnet run --project src/TomeFoundry.Web`, open http://localhost:5087, then:
   - create a project and upload a cover;
   - unpin and collapse the sidebars;
   - drag panels between sidebars;
   - pop a panel out with ⧉ or by dragging it outside the window;
   - reload the page.
4. `dotnet run --project src/TomeFoundry.Desktop` and repeat. Detached panels become separate windows, and they reopen when the app restarts.
5. Optional, with Docker Desktop: `docker compose -f deploy/compose/compose.dev.yaml up --build`.

## 7. Change after Phase 0: product renamed to Tome Foundry

- **Display name:** the name users see now comes from the build property `AppDisplayName` in `Directory.Build.props` (default "Tome Foundry"). The build generates the constants `TomeFoundry.Application.AppInfo.Name` and `AppInfo.Id`. `Id` is the letters and digits of the name and is used for data folders and key-ring isolation. Override the name with `dotnet build -p:AppDisplayName="..."`, or `--build-arg APP_DISPLAY_NAME=...` for Docker.
- **Uses of the name:** window and page titles, the header, the PWA manifest, desktop messages, the `%LocalAppData%\<Id>` folder, the Data Protection application name, and the single-instance mutex.
- **Full internal rename:** projects, namespaces and the exe (`TomeFoundry.Desktop.exe`), the solution (`TomeFoundry.slnx`), the databases (`TomeFoundry`, `TomeFoundry_Web`), the Docker image, compose project and data folder (`tomefoundry`, `/opt/tomefoundry`), the TrueNAS YAML (`deploy/truenas/tomefoundry.yaml`), and the internal CSS and script prefixes (`sf-` became `tf-`).
- **Re-verified after the rename:**
  - 64/64 tests;
  - 32/32 browser checks, including two new checks that the header and page title use the product name;
  - a desktop smoke test (window title, data folder and database names);
  - installer syntax checks, dry runs and YAML checks;
  - an override build with `-p:AppDisplayName="Writer's Ink & Quill"`, which produced the ID `WritersInkQuill`.
