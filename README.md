# SaveIt

[![CI](https://github.com/AhmedAbdElbary/saveIt/actions/workflows/ci.yml/badge.svg?branch=develop)](https://github.com/AhmedAbdElbary/saveIt/actions/workflows/ci.yml)
[![Pages verification](https://github.com/AhmedAbdElbary/saveIt/actions/workflows/pages.yml/badge.svg?branch=develop)](https://github.com/AhmedAbdElbary/saveIt/actions/workflows/pages.yml)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)](global.json)

**Plan one-dimensional cuts and account for every millimeter of stock.** Enter the
lengths and quantities you need, then compare how blade width, end trims and
reusable offcuts affect the job. SaveIt produces a validated cut order for each
bar and separates recoverable material from waste.

[Quick start](#quick-start) · [Worked example](#worked-example) · [Architecture](#architecture) · [Technical specifications](#technical-specifications) · [Development](#development)

| | Standalone browser | Hosted application |
|---|---|---|
| Runtime | Blazor WebAssembly, static files | ASP.NET Core, interactive server-side Blazor |
| Available today | Settings, live preview, demand entry, local optimization, cancellation and printable cut sheets ([live on GitHub Pages](https://ahmedabdelbary.github.io/saveIt/)) | Settings & live preview (`/settings`), `/api/v1/preview`, durable background jobs (`/jobs/new`, `/jobs`, `/jobs/{id}`, `/api/v1/jobs`), saved-result SkiaSharp PDF cut sheets (`/api/v1/jobs/{id}/report.pdf`), usage tracking (`/api/v1/jobs/{id}/usage`), cancellation (`/api/v1/jobs/{id}/cancel`), and single-host Docker Compose deployment |
| Data lifetime | In memory until reload. Export settings or print results to keep them. | PostgreSQL 18 durable job persistence, attempt leases, crash recovery, and immutable historical result/settings snapshots |
| Intended use | Run a complete calculation without an application server or database | Trusted internal deployment, not a public multi-user service |

## Quick start

Use the **[live standalone browser app on GitHub Pages](https://ahmedabdelbary.github.io/saveIt/)**
with no installation required.

To run the standalone edition locally, use the [`develop` branch](https://github.com/AhmedAbdElbary/saveIt/tree/develop)
and the exact [.NET SDK pinned in `global.json`](global.json). From the repository
root, run in PowerShell:

```powershell
dotnet restore .\src\CuttingOptimizer.Web.Wasm --locked-mode
dotnet run --project .\src\CuttingOptimizer.Web.Wasm --no-restore -- --urls http://127.0.0.1:5187
```

Open **[the local workspace](http://127.0.0.1:5187/)**. The settings preview uses
illustrative demand; it does not run the optimizer. Enter your own rows under
**Demand**, select **Optimize locally**, then **Print cut sheet / Save as PDF**.
Printing includes every bar, not just the current page.

To run the hosted application with PostgreSQL 18, durable background jobs, and
saved-result PDF reports, follow the [single-host Docker Compose runbook](docs/deployment-and-recovery.md).

## Worked example

Can two **2,998.4 mm** rails fit on a **6,000 mm** bar with a **3.2 mm** blade?
The answer depends on whether you charge for a cut that never happens.

Save this example as `settings.json` and import it, or enter the values in the form.
The omitted trims default to zero and the objective defaults to fewest bars first.

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "6000",
  "bladeWidth": "3.2",
  "kerfAccountingMode": "ActualCut",
  "minReusableRemnant": "150"
}
```

For demand, enter material `Steel`, profile `Tube`, unit `mm`, and one row:
identifier `Rail-A`, length `2998.4`, quantity `2`.

```text
                    6,000 mm stock
|<------------------------------------------------------->|
|  Rail-A  ·  2,998.4 mm  | 3.2 |  Rail-A  ·  2,998.4 mm  |
                           kerf
                    (not to scale)
```

| Accounting rule | Required length | Result |
|---|---:|---|
| Actual cut | 2,998.4 + 3.2 + 2,998.4 = **6,000 mm** | One bar. The second piece exactly fills the remainder, so no second cut is needed. |
| Conservative per piece | 2 × (2,998.4 + 3.2) = **6,003.2 mm** | Two bars. Each piece must fit with a full blade width. |

The first plan has **zero scrap** but still discards **3.2 mm** as kerf (material
removed by the blade). [More cutting examples](docs/1d-cutting-logic.md)

## Architecture

Both hosts use the same C# cutting rules and optimizer implementation. The
diagram shows **direct production project references**; arrows point from a
project to the project it depends on. The `CuttingOptimizer.` prefix is omitted.

```mermaid
flowchart TB
    subgraph Hosts["Entry points"]
        WASM["Web.Wasm<br/>In-memory workspace · browser print"]
        WEB["Web<br/>Blazor Server · HTTP v1"]
    end
    subgraph Adapters["Presentation, contracts and adapters"]
        UI["Ui<br/>Carbon forms · annotated preview"]
        DTO["Shared<br/>Transport DTOs"]
        DB["Persistence<br/>EF Core · PostgreSQL 18"]
        INF["Infrastructure<br/>Settings JSON · SkiaSharp PDF"]
    end
    subgraph Core["Cutting engine"]
        APP["Application<br/>Preview · bounded search · ports"]
        DOM["Domain<br/>Exact lengths · feasibility · plan validation"]
    end
    WASM --> UI & APP & DOM
    WEB --> UI & DTO & DB & INF & APP
    UI --> APP & DOM
    DB --> APP & DOM
    INF --> APP & DOM
    APP --> DOM
    classDef host fill:#edf5ff,stroke:#0f62fe,color:#161616
    classDef engine fill:#defbe6,stroke:#198038,color:#161616
    class WASM,WEB host
    class APP,DOM engine
```

- **Browser boundary:** WASM compiles the same [settings serializer source](src/CuttingOptimizer.Infrastructure/Configuration/PortableSettingsJsonSerializer.cs)
  without referencing the Infrastructure assembly. It uses the browser print
  dialog, not the server PDF renderer. Local runs create no durable jobs or usage records.
- **Hosted boundary:** Phase 1 is complete and accepted (`2026-12-28`, `#37` /
  `TA-035`). The [Web host](src/CuttingOptimizer.Web/Program.cs) exposes the full
  `/api/v1` job, preview, cancellation, usage, and saved-result PDF API alongside
  the interactive Carbon Blazor UI (`/settings`, `/jobs/new`, `/jobs`,
  `/jobs/{id}`). `DurableJobWorker` coordinates PostgreSQL 18 leases, metered
  start, atomic terminal finalization, crash recovery, and bounded retries,
  packaged for restricted single-host deployment via Docker Compose. See the
  [deployment and recovery runbook](docs/deployment-and-recovery.md),
  [Phase 1 acceptance matrix](docs/phase-1-acceptance-matrix.md), and
  [Phase 1 handoff](docs/phase-1-handoff.md).

### Hosted job execution flow

The end-to-end hosted request, optimization, durable PostgreSQL persistence, and PDF cut-sheet flow ([interactive diagram on GitDiagram](https://gitdiagram.com/ahmedabdelbary/saveit)):

```mermaid
flowchart TD

subgraph group_job_submission["Job submission"]
  node_http_endpoints["HTTP endpoints<br/>[Http]"]
  node_job_request_mapper["Job request mapper"]
  node_job_control_service["Job control service"]
end

subgraph group_optimization["Optimization"]
  node_job_application["Job application"]
  node_job_attempt_executor["Job attempt executor"]
  node_bounded_local_search["Bounded local search"]
  node_deterministic_seed_optimizer["Deterministic seed optimizer"]
  node_cutting_rules["Cutting rules<br/>[Cutting]"]
  node_validation_rules["Validation rules<br/>[Validation]"]
end

subgraph group_durable_jobs["Durable jobs"]
  node_durable_job_worker["Durable job worker"]
  node_postgresql_job_storage[("PostgreSQL job storage<br/>[Jobs]")]
  node_snapshot_serializer["Snapshot serializer"]
end

subgraph group_cut_sheets["Cut sheets"]
  node_cut_sheet_report_model["Cut sheet report model"]
  node_skia_pdf_renderer["Skia PDF renderer"]
end

node_planner(("Planner"))

node_planner -->|"submits cutting job"| node_http_endpoints
node_http_endpoints -->|"maps request"| node_job_request_mapper
node_http_endpoints -->|"renders PDF"| node_skia_pdf_renderer
node_job_control_service -->|"fingerprints request"| node_job_request_mapper
node_job_control_service -->|"coordinates job"| node_job_application
node_durable_job_worker -->|"executes attempt"| node_job_attempt_executor
node_durable_job_worker -->|"loads job"| node_job_application
node_job_attempt_executor -->|"commits job start"| node_job_application
node_job_attempt_executor -->|"calculates cuts"| node_cutting_rules
node_bounded_local_search -->|"seeds search"| node_deterministic_seed_optimizer
node_bounded_local_search -->|"optimizes cuts"| node_cutting_rules
node_deterministic_seed_optimizer -->|"builds cutting plan"| node_cutting_rules
node_job_application -->|"validates"| node_validation_rules
node_postgresql_job_storage -->|"serializes snapshots"| node_snapshot_serializer
node_skia_pdf_renderer -->|"lays out report"| node_cut_sheet_report_model

click node_http_endpoints "https://github.com/ahmedabdelbary/saveit/tree/develop/src/CuttingOptimizer.Web/Http"
click node_job_request_mapper "https://github.com/ahmedabdelbary/saveit/blob/develop/src/CuttingOptimizer.Web/Contracts/V1/JobRequestMapper.cs"
click node_job_control_service "https://github.com/ahmedabdelbary/saveit/blob/develop/src/CuttingOptimizer.Web/Jobs/JobControlService.cs"
click node_job_application "https://github.com/ahmedabdelbary/saveit/blob/develop/src/CuttingOptimizer.Application/Jobs/JobSubmissionControlState.cs"
click node_job_attempt_executor "https://github.com/ahmedabdelbary/saveit/blob/develop/src/CuttingOptimizer.Application/Jobs/JobAttemptExecutor.cs"
click node_bounded_local_search "https://github.com/ahmedabdelbary/saveit/blob/develop/src/CuttingOptimizer.Application/Optimization/BoundedLocalSearchOptimizer.cs"
click node_deterministic_seed_optimizer "https://github.com/ahmedabdelbary/saveit/blob/develop/src/CuttingOptimizer.Application/Optimization/DeterministicSeedOptimizer.cs"
click node_cutting_rules "https://github.com/ahmedabdelbary/saveit/tree/develop/src/CuttingOptimizer.Domain/Cutting"
click node_validation_rules "https://github.com/ahmedabdelbary/saveit/tree/develop/src/CuttingOptimizer.Domain/Validation"
click node_durable_job_worker "https://github.com/ahmedabdelbary/saveit/blob/develop/src/CuttingOptimizer.Web/Workers/DurableJobWorker.cs"
click node_postgresql_job_storage "https://github.com/ahmedabdelbary/saveit/tree/develop/src/CuttingOptimizer.Persistence/Jobs"
click node_snapshot_serializer "https://github.com/ahmedabdelbary/saveit/blob/develop/src/CuttingOptimizer.Persistence/Serialization/SnapshotJsonSerializer.cs"
click node_cut_sheet_report_model "https://github.com/ahmedabdelbary/saveit/blob/develop/src/CuttingOptimizer.Application/Reporting/CutSheetReportModel.cs"
click node_skia_pdf_renderer "https://github.com/ahmedabdelbary/saveit/blob/develop/src/CuttingOptimizer.Infrastructure/Reporting/SkiaCutSheetPdfRenderer.cs"

classDef toneNeutral fill:#f8fafc,stroke:#334155,stroke-width:1.5px,color:#0f172a
classDef toneBlue fill:#dbeafe,stroke:#2563eb,stroke-width:1.5px,color:#172554
classDef toneAmber fill:#fef3c7,stroke:#d97706,stroke-width:1.5px,color:#78350f
classDef toneMint fill:#dcfce7,stroke:#16a34a,stroke-width:1.5px,color:#14532d
classDef toneRose fill:#ffe4e6,stroke:#e11d48,stroke-width:1.5px,color:#881337
classDef toneIndigo fill:#e0e7ff,stroke:#4f46e5,stroke-width:1.5px,color:#312e81
classDef toneTeal fill:#ccfbf1,stroke:#0f766e,stroke-width:1.5px,color:#134e4a
class node_http_endpoints,node_job_request_mapper,node_job_control_service toneBlue
class node_job_application,node_job_attempt_executor,node_bounded_local_search,node_deterministic_seed_optimizer,node_cutting_rules,node_validation_rules toneAmber
class node_durable_job_worker,node_postgresql_job_storage,node_snapshot_serializer toneMint
class node_cut_sheet_report_model,node_skia_pdf_renderer toneRose
class node_planner toneIndigo
```

## Technical specifications

| Area | Contract |
|---|---|
| Stock and demand | One material/profile and one standard bar length per run, with unlimited supply. No cross-job remnant inventory. |
| Lengths | `mm`, `cm` or `m`. Each stored unit is **1/1,600 mm** (0.000625 mm). Maximum individual length: 10 km. Reject off-grid values rather than rounding. |
| Trims and kerf | Independent start/end trims include their trimming kerf. Actual cuts require full kerf by default; optional blade overhang charges only the material removed. Conservative accounting never permits overhang. |
| Remnants | A positive remainder at or above the threshold is reusable; a shorter one is scrap. Zero is neither. Discarded material = trims + accounted kerf + scrap. |
| Objectives | Minimize bars, then discarded material (default), or reverse the priority. Waste-first can deliberately use more bars. |
| Portable settings | [Strict JSON v1](docs/portable-settings-contract.md), up to 1 MiB. Exact lengths are decimal strings. No demand, results, preview samples or host configuration. |

### How the solver works

1. **Build feasible candidates.** Expand quantities, sort pieces deterministically
   and generate one-piece-per-bar and best-fit-decreasing plans.
2. **Improve the selected plan.** [Bounded local search](src/CuttingOptimizer.Application/Optimization/BoundedLocalSearchOptimizer.cs)
   tries relocations and splits, accepting the first improvement under the chosen objective.
3. **Validate before reporting.** A plan must fulfill the entire demand and balance
   every bar: `stock = start trim + end trim + pieces + accounted kerf + remainder`.
   A timeout or cancellation can retain a validated plan without changing the stop reason.

This is a **heuristic**, not a proof of global optimality. Completed searches
are reproducible for the same normalized input, effective settings, algorithm
version and work budget. Wall-clock interruptions can stop at different plans.

| [Resource limits](docs/limits-and-business-impact.md) | Browser ceiling | Hosted default |
|---|---:|---:|
| Demand rows | 1,000 | 1,000 |
| Expanded pieces (sum of quantities) | 10,000 | 10,000 |
| Candidate evaluations | 250,000 | 1,000,000 |
| Cooperative search deadline | 10 s | 10 s |

Requested limits may lower the ceilings, never raise them. The deadline stops
new search work; it is not a hard limit on validation, rendering or printing.

## Development

The solution contains eight production projects and three test projects.
For a first check without Docker or a browser, run:

```powershell
dotnet restore CuttingOptimizer.sln --locked-mode
dotnet build CuttingOptimizer.sln --configuration Release --no-restore
dotnet test .\tests\CuttingOptimizer.UnitTests -c Release --no-build --no-restore
dotnet test .\tests\CuttingOptimizer.ArchitectureTests -c Release --no-build --no-restore
```

| Verification | Coverage |
|---|---|
| [Unit tests](tests/CuttingOptimizer.UnitTests) | Physical invariants, worked examples, deterministic search and interruption behavior |
| [Architecture tests](tests/CuttingOptimizer.ArchitectureTests) | Project references, compiled layer boundaries and the serializer source exception |
| [Integration tests](tests/CuttingOptimizer.IntegrationTests) | ASP.NET Core, PostgreSQL 18 via Docker/Testcontainers, PDF output, Playwright Chromium and axe accessibility checks |
| [Pages workflow](.github/workflows/pages.yml) | Static publishing at `/` and `/saveIt/`, deep-link reloads and browser workflows. Live deployment runs automatically on pushes to `develop` and `main`, plus manual `workflow_dispatch`. |

See [developer setup](docs/development.md) for the full test environment and
[branch and review policy](docs/repository-branch-and-review-policy.md) before contributing.

**Design references:** [Architecture and roadmap](docs/architecture-decisions-and-roadmap.md) · [UI and accessibility](docs/ui-design-and-settings-preview.md) · [Deployment and recovery](docs/deployment-and-recovery.md) · [Phase 1 acceptance matrix](docs/phase-1-acceptance-matrix.md) · [Phase 1 handoff](docs/phase-1-handoff.md) · [Decision register](docs/ticket-assumptions-register.md) · [Agent guide](AGENTS.md)
