# Tome Foundry Planning Documents
The product name is set at build time (`AppDisplayName` in `Directory.Build.props`, default "Tome Foundry").

| File | Contents |
|---|---|
| `01-Feasibility-Assessment.md` | Whether the app can run as a Windows desktop app (SQL Server LocalDB) or a Docker app (SQL Server container) with the same C#/Blazor front-end and images on a file share |
| `02-Implementation-Plan.md` | **The authoritative plan.** Decisions, plan verification findings, Phase 0 (catalog update, starter skeleton, Docker/TrueNAS installer), Phases 1.0 / 1.2 / 1.5 / 1.8 (including identity, security and sharing), Phase 2 and Phase 3, with verification steps |
| `03-Phase-0-Deliverables.md` | Summary of everything Phase 0 delivers and what gets verified |
| `04-Phase-0-Completion-Report.md` | **Phase 0 results:** deliverables, verification results, changes from the plan, and findings for the Phase 1.8 backlog |
| `05-Phase-1.2-Completion-Report.md` | **Phase 1.2 results:** import/export, writing modes, research and notes; verification; changes from the plan (MigraDoc instead of QuestPDF); backlog findings |
| `06-Phase-1.5-Completion-Report.md` | **Phase 1.5 results:** templates, outline and corkboard, Story Bible, Stash, comments, snapshots, goals, search and backups; verification; changes from the plan; backlog findings |
| `Product Feature Catalog.original.txt` | The catalog as it was before Phase 0 edited it in place |

Source requirements: `../Product Feature Catalog.txt`.

Process: the user reviews the work at the end of Phase 0 and of each Phase 1 sub-phase. Revisions are collected into Phase 1.8.

Status: **Phases 0, 1.0, 1.2 and 1.5 are complete; Phases 1.2 and 1.5 are awaiting review.** Next: Phase 1.8 (identity, security, sharing and the revision backlog).
