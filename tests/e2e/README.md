# End-to-end checks

These scripts drive the real application: the web host in Microsoft Edge, and the desktop host's WebView2 windows. They were used to verify Phase 0 and can be rerun at each phase review.

Setup, once:

```sh
cd tests/e2e
npm install          # playwright-core + yaml; uses the installed Microsoft Edge, no browser download
```


## Web host (Cloud mode) — `web-e2e.js`, 30 checks

The checks cover:
- create, validate, save, search and delete a project;
- cover upload and the `/media` endpoint;
- collapsing panels;
- the three sidebar modes, and resizing a pinned sidebar;
- dragging a panel between sidebars;
- popping panels out to windows, cross-window selection, "Dock back", and re-docking on close;
- layout restore after a reload;
- phone-width layout;
- no browser console errors.

The script expects the **default layout**, so start from a clean workspace. Delete the `WorkspaceLayouts` rows in `TomeFoundry_Web` (use `sqlcmd -I`), then restart the host so the in-memory session is reset too.

```sh
dotnet run --project src/TomeFoundry.Web --no-launch-profile --urls http://127.0.0.1:5087
node tests/e2e/web-e2e.js http://127.0.0.1:5087 src/TomeFoundry.UI/wwwroot/icons/icon-512.png <screenshot-folder>
```

## Desktop host — `desktop-e2e.js`, two phases

WebView2 exposes a debugging port when it's started with an extra argument. Phase `first` creates data and detaches Locations; phase `second` checks the restart. Close the app *via its main window* between phases. `taskkill` without `/F` may close a panel window first, which re-docks that panel by design.

```sh
WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=9333 src/TomeFoundry.Desktop/bin/Debug/net10.0-windows/TomeFoundry.Desktop.exe &
node tests/e2e/desktop-e2e.js first src/TomeFoundry.UI/wwwroot/icons/icon-512.png <screenshot-folder>
powershell -File tests/e2e/close-desktop-main-window.ps1 -ProcessId <pid of TomeFoundry.Desktop>
WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=9333 src/TomeFoundry.Desktop/bin/Debug/net10.0-windows/TomeFoundry.Desktop.exe &
node tests/e2e/desktop-e2e.js second "" <screenshot-folder>
```

The desktop checks write to the real desktop data: the LocalDB database `TomeFoundry` and `%LocalAppData%\TomeFoundry`. Run them only on a development machine.

## Docker-edition YAML — `yaml-check.js`

This script checks four things:
- every compose and TrueNAS file parses;
- the release compose file and a rendered TrueNAS file declare the same services, environment keys, mounts and healthchecks;
- no placeholders are left after rendering;
- SQL Server's port isn't published.

```sh
node tests/e2e/yaml-check.js deploy <rendered-truenas-yaml>
```

## Phase 1.2 — `phase12-e2e.js`, 35 checks

Import (Markdown, an exported Word file, text into a project, a zipped Scrivener project), PDF/Word/Markdown export downloads, distraction-free / page view / typewriter / full screen, research uploads, links and notes, the reference pane, Notes panel, and persistence after a reload. Builds its Scrivener zip with PowerShell, so it runs on Windows. Creates new projects, so any existing layout works; run it from the repository root.

```sh
node tests/e2e/phase12-e2e.js http://127.0.0.1:5087 <screenshot-folder>
```
