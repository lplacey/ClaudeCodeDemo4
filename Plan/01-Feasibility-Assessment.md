# Feasibility Assessment: Dual-Mode (Desktop / Docker) C# Writing Application

**Question:** can the application described in `Product Feature Catalog.txt` be built so that it installs either as a solo desktop application on a laptop or as a cloud application under Docker, with the same front-end, SQL Server as the database, images on a file share, and development in C#?

**Answer: yes, it's viable.** C#/.NET handles it well. Some details below have been refined since this assessment; `02-Implementation-Plan.md` is the authoritative version.

## Recommended architecture
```
┌────────────────────────────────────────────────────────────┐
│  Shared UI: Blazor components                              │
│  + JS interop for rich-text editor and visual canvas       │
├────────────────────────────────────────────────────────────┤
│  Application/Domain layer (C#): projects, manuscripts,     │
│  story bible, characters, timeline, AI services            │
├───────────────────────┬────────────────────────────────────┤
│  EF Core → SQL Server │ IFileStore (images)                │
│                       │ → local folder / UNC / volume      │
└───────────────────────┴────────────────────────────────────┘
        ▲                                  ▲
  Desktop host                       Cloud host
  ASP.NET Core running locally       Same ASP.NET Core app in a
  inside a WebView2 window           Linux container, browser UI
```

**Same front-end:** the UI is built in **Blazor**. The desktop app is the *same ASP.NET Core application*, running on Kestrel on localhost inside a WebView2 window. There's one codebase and one code path; only configuration and startup differ.

**JavaScript is still needed in places.** The rich-text editor (TipTap/ProseMirror), the visual canvas boards, and real-time co-editing (Yjs) use mature JS libraries wrapped in Blazor components.

## SQL Server on the desktop: yes
| Option | Fit for solo laptop |
|---|---|
| **SQL Server Express LocalDB** (chosen) | Lightweight MSI. No Windows service; it starts when the app connects and runs as the user. Same database engine and T-SQL as full SQL Server. The installer can install it silently (one admin prompt). |
| SQL Server Express | Full Windows service. Heavier install, needs admin rights, uses resources even when the app is closed. |

Caveats:
- **Size cap:** 10 GB per database on older versions; SQL Server 2025 Express reportedly 50 GB (to be confirmed). That's ample, because images live on the file share.
- **Windows only:** LocalDB/Express don't run on macOS. Confirmed decision: the desktop edition is Windows only.
- **Licensing:** Express/LocalDB are free and redistributable under Microsoft's terms. Review the redistribution clause before shipping.
- **No full-text search in LocalDB** (verified), so search uses an in-app Lucene.NET index instead.

## SQL Server in Docker: yes
- Microsoft publishes official Linux images. The plan uses `mcr.microsoft.com/mssql/server:2025-latest`, to match the 2025 LocalDB on the desktop.
- SQL Server runs as a **separate container in a compose stack**, with its data on a persistent volume.
- **Edition:** Developer edition can't be used in production. Use `MSSQL_PID=Express` (free) or a licensed edition, or point the app at an external/Azure SQL server; only the connection string changes.
- **x86-64 only:** SQL Server for Linux has no ARM build.
- The stack installs from YAML on TrueNAS SCALE or any Linux Docker host (see the plan, section 0C).

## Images on a file share
Image access goes through an `IFileStore` interface. SQL Server stores only metadata and a relative path:
- **Desktop:** a local folder or a UNC share.
- **Docker:** a mounted volume backed by SMB/NFS, a TrueNAS dataset, or Azure Files.
- **Backups** must cover both the database and the image store.

## Early decisions (status)
| Topic | Decision |
|---|---|
| Desktop OS | Windows only |
| Desktop ↔ cloud sync | Undecided. Data model designed to allow it (GUID keys, RowVersion, soft delete); not built now |
| iOS | Responsive cloud web app / installable PWA in Safari |
| Users & authentication | Per-user registration/login, MFA, validated password reset, optional SMTP (Phase 1.8) |
| Real-time collaboration | Cloud only, Phase 3 |
| AI | Optional (off by default); cloud providers or a local model via Microsoft.Extensions.AI (Phase 2) |
