# Tome Foundry

A writing application built from one C# codebase with one front-end. It installs in two ways:

| Edition | How it runs | Database | Images |
|---|---|---|---|
| **Desktop** (Windows) | WinForms window hosting WebView2; the app runs privately on `127.0.0.1` | SQL Server Express **LocalDB** | `%LocalAppData%\TomeFoundry\Media`, or a UNC file share |
| **Docker** (TrueNAS SCALE / x86-64 Linux) | Linux container; use it from any browser, including iPhone/iPad | SQL Server **2025 Express** container, or external/Azure SQL | Mounted volume (NAS dataset / SMB / NFS) |

Planning documents are in [`Plan/`](Plan/README.md). The feature catalog is `Product Feature Catalog.txt`.

## Product name

The name users see is fixed at build time by the `AppDisplayName` property in `Directory.Build.props` (default **Tome Foundry**). The build turns it into the constants `TomeFoundry.Application.AppInfo.Name` and `AppInfo.Id`. `AppInfo.Id` is the letters and digits only ("TomeFoundry"); it names local data folders and isolates the encryption key ring.

```sh
dotnet build -p:AppDisplayName="My Writing App"                    # desktop / local builds
docker build --build-arg APP_DISPLAY_NAME="My Writing App" -f src/TomeFoundry.Web/Dockerfile .
```

Window titles, page titles, the header, the PWA name and desktop messages all use `AppInfo.Name`. Code, project, database and image names stay `TomeFoundry`. Changing the name, or `-p:AppId=...`, for an existing desktop install changes the `%LocalAppData%\<AppId>` folder it uses.

**Status: Phase 0 (foundation) complete.** See [Plan/04-Phase-0-Completion-Report.md](Plan/04-Phase-0-Completion-Report.md).

## Solution layout

```
TomeFoundry.slnx
src/TomeFoundry.Domain/          Entities (sync-ready base: GUID keys, rowversion, audit stamps, soft delete, owner)
src/TomeFoundry.Application/     Services, authorization (project roles), abstractions (file store, search, speech-to-text)
src/TomeFoundry.Infrastructure/  EF Core (SQL Server) + migrations, local file store, Lucene.NET search index
src/TomeFoundry.UI/              The shared front-end (Blazor), workspace shell, endpoints, and AppHost (composition root)
src/TomeFoundry.Web/             Docker/cloud host (thin) + Dockerfile
src/TomeFoundry.Desktop/         Windows desktop host (thin): WinForms + WebView2, native windows for detached panels
tests/TomeFoundry.Tests/         xUnit unit + LocalDB integration tests
tests/e2e/                      Browser / desktop / YAML end-to-end checks (Playwright + Edge)
deploy/                         Docker edition: compose files, TrueNAS YAML, Linux installer scripts, CI workflow
installer/                      Desktop installer outline (WiX)
```

## Prerequisites (development)

- .NET SDK 10.0
- SQL Server Express LocalDB (included with Visual Studio). Check with `sqllocaldb info`.
- Microsoft Edge WebView2 runtime (included in Windows 11), for the desktop host
- Docker Desktop, only to run the Docker edition locally

## Run it

```sh
dotnet build TomeFoundry.slnx
dotnet test TomeFoundry.slnx

# Web host (Cloud mode) against LocalDB database TomeFoundry_Web; data in src/TomeFoundry.Web/App_Data
dotnet run --project src/TomeFoundry.Web          # http://localhost:5087

# Desktop host against LocalDB database Tome Foundry; data in %LocalAppData%\Tome Foundry
dotnet run --project src/TomeFoundry.Desktop

# Docker edition built from source (needs Docker Desktop)
docker compose -f deploy/compose/compose.dev.yaml up --build    # http://localhost:8080
```

The database is created and migrated automatically on first start. To add a migration:

```sh
dotnet tool restore
dotnet ef migrations add <Name> -p src/TomeFoundry.Infrastructure -s src/TomeFoundry.Web -o Persistence/Migrations
```

## Install the Docker edition

On TrueNAS SCALE or any x86-64 Linux host with Docker, run as root:

```sh
./deploy/linux/install.sh            # interactive; --help lists options; --dry-run changes nothing
```

The installer:
- checks the machine;
- creates the data folders with the right ownership;
- generates the SQL Server password;
- on generic Linux, starts the stack with Docker Compose;
- on TrueNAS, writes a completed YAML file for **Apps > Install via YAML**.

See [deploy/truenas/README.md](deploy/truenas/README.md). Maintenance: `backup.sh`, `upgrade.sh` and `uninstall.sh` are copied into `<data root>/scripts`.

The release YAML references `ghcr.io/OWNER/tomefoundry`. The CI workflow (`deploy/ci/build-image.yml`) publishes the image and packages an installer archive with the real owner and version filled in.

## Configuration

| Key | Meaning | Desktop default | Docker |
|---|---|---|---|
| `Hosting:Mode` | `Desktop` or `Cloud` | `Desktop` | `Cloud` |
| `ConnectionStrings:Default` | SQL Server connection | LocalDB `Tome Foundry` | `Server=mssql;…` |
| `Storage:MediaRoot` | Images and files (may be a file share) | `%LocalAppData%\TomeFoundry\Media` | `/data/media` |
| `Storage:IndexRoot` | Search index (**local disk only**) | `%LocalAppData%\TomeFoundry\Index` | `/data/index` |
| `DataProtection:KeysRoot` | Key ring (DPAPI-protected on desktop) | `%LocalAppData%\TomeFoundry\Keys` | `/data/keys` |
| `Storage:MaxUploadBytes` | Upload limit | 10 MB | 10 MB |

In Docker, use environment variables with `__` in place of `:`, for example `Storage__MediaRoot`.

## Security notes (Phase 0)

- **One placeholder user until Phase 1.8.** Registration, login, MFA and project sharing arrive in Phase 1.8, so the Docker edition is only suitable for development and trusted-network use until then. Authorization is already membership-based in every service call.
- **The desktop server is locked down.** It binds to `127.0.0.1` only and needs a per-launch token, so other local programs get HTTP 401.
- **Uploads are checked by content.** Images are verified by file signature (PNG, JPEG, GIF, WebP). Storage paths are confined to the media root.
