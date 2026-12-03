# Desktop installer (outline)

The desktop edition ships as a single setup program. It's built with **WiX Toolset v5 (Burn bundle)** and installs:
- the Microsoft Edge WebView2 runtime;
- SQL Server Express LocalDB;
- Tome Foundry itself.

Building the installer is scheduled for Phase 1.8 hardening. This document is the outline to follow.

## 1. Publish the application

```powershell
dotnet publish src/TomeFoundry.Desktop -c Release -r win-x64 --self-contained true -o artifacts/desktop
```

The publish is self-contained, so users don't need to install .NET. The output includes `wwwroot/` (the shared front-end) and `appsettings.json`.

## 2. Bundle chain (Burn)

| Order | Package | Detection (skip if present) | Notes |
|---|---|---|---|
| 1 | WebView2 Evergreen bootstrapper (`MicrosoftEdgeWebview2Setup.exe`) | Registry `HKLM\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}` value `pv` | Already present on most Windows 11 machines |
| 2 | `SqlLocalDB.msi` (SQL Server **2025** Express LocalDB, x64) | MSI upgrade code / product search | Per-machine MSI that needs elevation. Pass `IACCEPTSQLLOCALDBLICENSETERMS=YES` |
| 3 | `TomeFoundry.msi` (built from `artifacts/desktop` with a WiX `Files` element) | Major upgrade | Installs to `Program Files\Tome Foundry` and adds a Start menu shortcut |

- The bundle is **per-machine and elevates once**. The application itself always runs unelevated.
- When Tome Foundry first connects, LocalDB creates the per-user `MSSQLLocalDB` instance automatically, and the app creates the `Tome Foundry` database.
- Get `SqlLocalDB.msi` from the SQL Server 2025 Express installer (*Download Media > LocalDB*). Before shipping, review the SQL Server Express redistribution terms.
- The installer must use the same LocalDB major version (17.x / 2025) as development and the Docker image (`mssql/server:2025-latest`).

## 3. Uninstall and upgrade behaviour

- **Uninstall** removes the program files only. It doesn't touch the writer's data:
  - `%LocalAppData%\TomeFoundry\Media` (images)
  - `%LocalAppData%\TomeFoundry\Index` (search index)
  - `%LocalAppData%\TomeFoundry\Keys` (Data Protection keys, DPAPI-protected)
  - `%LocalAppData%\TomeFoundry\WebView2` (browser profile)
  - the LocalDB database `TomeFoundry`
- **Upgrade** replaces the program files. Database migrations run automatically on the next launch.

## 4. Signing

Sign `TomeFoundry.Desktop.exe`, `TomeFoundry.msi` and the bundle with an Authenticode certificate. Unsigned installers trigger SmartScreen warnings.

## 5. Optional settings

`appsettings.json` next to the executable can set:
- `Storage:MediaRoot`, for example a UNC file share `\\server\share\TomeFoundry` to keep images on a file server;
- `ConnectionStrings:Default`, to point at a full SQL Server instead of LocalDB.

`Storage:IndexRoot` must stay on a local disk.
