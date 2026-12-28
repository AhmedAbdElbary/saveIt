<h1 align="center">SaveIt</h1>

<p align="center"><strong>Plan one-dimensional cuts and account for every millimeter of stock.</strong></p>

<p align="center">
  <a href="https://github.com/AhmedAbdElbary/saveIt/actions/workflows/ci.yml"><img alt="CI on develop" src="https://img.shields.io/github/actions/workflow/status/AhmedAbdElbary/saveIt/ci.yml?branch=develop&amp;label=CI&amp;logo=github&amp;style=flat"></a>
  <a href="https://github.com/AhmedAbdElbary/saveIt/actions/workflows/pages.yml"><img alt="GitHub Pages on develop" src="https://img.shields.io/github/actions/workflow/status/AhmedAbdElbary/saveIt/pages.yml?branch=develop&amp;label=GitHub%20Pages&amp;logo=github&amp;style=flat"></a>
  <a href="global.json"><img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&amp;logoColor=white&amp;style=flat"></a>
  <a href="https://gitdiagram.com/ahmedabdelbary/saveit?utm_source=readme&amp;utm_medium=badge"><img alt="Architecture diagram on GitDiagram" src="https://img.shields.io/badge/Architecture-GitDiagram-7950C8?logo=mermaid&amp;logoColor=white&amp;style=flat"></a>
</p>

<p align="center">
  <strong><a href="https://ahmedabdelbary.github.io/saveIt/">Open SaveIt in your browser</a></strong>
  · <a href="#quick-start">Quick start</a>
  · <a href="#worked-example">Worked example</a>
  · <a href="#architecture">Architecture</a>
  · <a href="#technical-specifications">Specifications</a>
  · <a href="#development">Development</a>
</p>

Enter the lengths and quantities you need. SaveIt validates the cut order for
each bar and shows how much stock becomes finished pieces, reusable offcuts,
blade loss and scrap.

| Feature | Standalone browser | Hosted application |
|---|---|---|
| **Run** | Blazor WebAssembly on GitHub Pages | ASP.NET Core and Blazor Server via Docker Compose |
| **Plan** | Live preview and cancellable local search | Live preview and cancellable background jobs |
| **Keep** | In memory until reload; export settings to keep them | PostgreSQL 18 saves each job's effective settings, results and usage across restarts |
| **Print** | Browser print or save as PDF | SkiaSharp PDF from a saved result |
| **Access** | No installation, server or database required | Trusted internal use only, not a public multi-user service |

## Quick start

1. [Open the browser app](https://ahmedabdelbary.github.io/saveIt/) and set the stock length, trims and blade width. The preview uses sample demand, not the optimizer.
2. Enter your own rows under **Demand** and select **Optimize locally**.
3. Select **Print cut sheet / Save as PDF** to include every bar, not just the current page.

<details>
<summary><strong>Run the browser edition locally</strong></summary>

To run the standalone edition locally, use the [`develop` branch](https://github.com/AhmedAbdElbary/saveIt/tree/develop)
and the exact [.NET SDK pinned in `global.json`](global.json). From the repository
root, run in PowerShell:

```powershell
dotnet restore .\src\CuttingOptimizer.Web.Wasm --locked-mode
dotnet run --project .\src\CuttingOptimizer.Web.Wasm --no-restore -- --urls http://127.0.0.1:5187
```

Open **[the local workspace](http://127.0.0.1:5187/)** and follow the steps above.

</details>

To run the hosted application with PostgreSQL 18, durable background jobs, and
saved-result PDF reports, follow the [single-host Docker Compose runbook](docs/deployment-and-recovery.md).

## Worked example

Can two **2,998.4 mm** rails fit on a **6,000 mm** bar with a **3.2 mm** blade?
The answer depends on whether you charge for a cut that never happens.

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

<details>
<summary><strong>Try this example with settings.json</strong></summary>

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

</details>

## Architecture

Both editions run the same C# optimizer and cutting rules. The browser runs
them locally; the hosted worker runs them against a durable job.

```mermaid
%% Adapted from https://gitdiagram.com/AhmedAbdElbary/saveIt
flowchart TD

subgraph group_web_and_jobs["Web and jobs"]
  node_http_api["HTTP API"]
  node_job_request_mapping["Job request mapping"]
  node_job_control["Job control"]
  node_durable_job_worker["Durable job worker"]
  node_executor["Job attempt executor"]
  node_postgresql_job_persistence[("PostgreSQL job persistence")]
end

subgraph group_plan_and_validate["Plan and validate"]
  node_bounded_search["Bounded search"]
  node_seed_optimizer["Seed optimizer"]
  node_cutting_rules["Cutting rules<br/>[Cutting]"]
  node_validation_rules["Validation rules<br/>[Validation]"]
  node_plan_validator["Plan validator"]
end

subgraph group_preview_and_settings["Preview and settings"]
  node_preview_evaluator["Preview evaluator"]
  node_preview_coordinator["Preview coordinator"]
  node_settings_drafts["Settings drafts"]
  node_settings_json["Settings JSON"]
end

subgraph group_results["Results"]
  node_cut_sheet_model["Cut sheet model"]
  node_pdf_renderer["PDF renderer"]
end

node_web_or_browser_user(("Web or browser user"))
node_browser["Browser workspace"]

node_web_or_browser_user -->|"API request"| node_http_api
node_web_or_browser_user -->|"hosted UI"| node_job_control
node_web_or_browser_user -->|"standalone"| node_browser
node_http_api -->|"maps submission"| node_job_request_mapping
node_job_control -->|"maps submission"| node_job_request_mapping
node_job_request_mapping -->|"valid jobs only"| node_postgresql_job_persistence
node_durable_job_worker -->|"runs attempts"| node_executor
node_executor <-->|"claim and commit"| node_postgresql_job_persistence
node_executor -->|"optimizes"| node_bounded_search
node_browser -->|"optimizes locally"| node_bounded_search
node_bounded_search -->|"seeds search"| node_seed_optimizer
node_bounded_search -->|"checks plans"| node_plan_validator
node_seed_optimizer -->|"places pieces"| node_cutting_rules
node_plan_validator -->|"checks cuts"| node_cutting_rules
node_http_api -->|"preview request"| node_preview_evaluator
node_settings_json -.->|"import"| node_settings_drafts
node_settings_drafts -->|"valid settings"| node_preview_coordinator
node_preview_coordinator -->|"sample demand"| node_preview_evaluator
node_preview_evaluator -->|"checks inputs"| node_validation_rules
node_preview_evaluator -->|"places samples"| node_cutting_rules
node_postgresql_job_persistence -->|"committed result"| node_cut_sheet_model
node_cut_sheet_model -->|"report data"| node_pdf_renderer

click node_browser "https://github.com/AhmedAbdElbary/saveIt/blob/develop/src/CuttingOptimizer.Web.Wasm/Pages/Home.razor"
click node_http_api "https://github.com/AhmedAbdElbary/saveIt/tree/develop/src/CuttingOptimizer.Web/Http"
click node_job_request_mapping "https://github.com/AhmedAbdElbary/saveIt/blob/develop/src/CuttingOptimizer.Web/Contracts/V1/JobRequestMapper.cs"
click node_job_control "https://github.com/AhmedAbdElbary/saveIt/blob/develop/src/CuttingOptimizer.Web/Jobs/JobControlService.cs"
click node_durable_job_worker "https://github.com/AhmedAbdElbary/saveIt/blob/develop/src/CuttingOptimizer.Web/Workers/DurableJobWorker.cs"
click node_executor "https://github.com/AhmedAbdElbary/saveIt/blob/develop/src/CuttingOptimizer.Application/Jobs/JobAttemptExecutor.cs"
click node_postgresql_job_persistence "https://github.com/AhmedAbdElbary/saveIt/tree/develop/src/CuttingOptimizer.Persistence/Jobs"
click node_bounded_search "https://github.com/AhmedAbdElbary/saveIt/blob/develop/src/CuttingOptimizer.Application/Optimization/BoundedLocalSearchOptimizer.cs"
click node_seed_optimizer "https://github.com/AhmedAbdElbary/saveIt/blob/develop/src/CuttingOptimizer.Application/Optimization/DeterministicSeedOptimizer.cs"
click node_cutting_rules "https://github.com/AhmedAbdElbary/saveIt/tree/develop/src/CuttingOptimizer.Domain/Cutting"
click node_validation_rules "https://github.com/AhmedAbdElbary/saveIt/tree/develop/src/CuttingOptimizer.Domain/Validation"
click node_plan_validator "https://github.com/AhmedAbdElbary/saveIt/blob/develop/src/CuttingOptimizer.Domain/Cutting/CuttingPlanValidator.cs"
click node_preview_evaluator "https://github.com/AhmedAbdElbary/saveIt/blob/develop/src/CuttingOptimizer.Application/Preview/PreviewEvaluator.cs"
click node_preview_coordinator "https://github.com/AhmedAbdElbary/saveIt/blob/develop/src/CuttingOptimizer.Application/Preview/SettingsPreviewCoordinator.cs"
click node_settings_drafts "https://github.com/AhmedAbdElbary/saveIt/blob/develop/src/CuttingOptimizer.Application/Settings/SettingsDraftController.cs"
click node_settings_json "https://github.com/AhmedAbdElbary/saveIt/blob/develop/src/CuttingOptimizer.Infrastructure/Configuration/PortableSettingsJsonSerializer.cs"
click node_cut_sheet_model "https://github.com/AhmedAbdElbary/saveIt/blob/develop/src/CuttingOptimizer.Application/Reporting/CutSheetReportModel.cs"
click node_pdf_renderer "https://github.com/AhmedAbdElbary/saveIt/blob/develop/src/CuttingOptimizer.Infrastructure/Reporting/SkiaCutSheetPdfRenderer.cs"

classDef toneNeutral fill:#f8fafc,stroke:#334155,stroke-width:1.5px,color:#0f172a
classDef toneBlue fill:#dbeafe,stroke:#2563eb,stroke-width:1.5px,color:#172554
classDef toneAmber fill:#fef3c7,stroke:#d97706,stroke-width:1.5px,color:#78350f
classDef toneMint fill:#dcfce7,stroke:#16a34a,stroke-width:1.5px,color:#14532d
classDef toneRose fill:#ffe4e6,stroke:#e11d48,stroke-width:1.5px,color:#881337
class node_http_api,node_job_request_mapping,node_job_control,node_durable_job_worker,node_executor,node_postgresql_job_persistence,node_web_or_browser_user toneBlue
class node_browser toneNeutral
class node_bounded_search,node_seed_optimizer,node_cutting_rules,node_validation_rules,node_plan_validator toneAmber
class node_preview_evaluator,node_preview_coordinator,node_settings_drafts,node_settings_json toneMint
class node_cut_sheet_model,node_pdf_renderer toneRose
```

<details>
<summary><strong>Direct project references and host boundaries</strong></summary>

Arrows point from a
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
  `/api/v1/preview` and `/api/v1/jobs` endpoints, including job-specific
  `/{id}/cancel`, `/{id}/usage` and `/{id}/report.pdf` routes, alongside
  the interactive Carbon Blazor UI (`/settings`, `/jobs/new`, `/jobs`,
  `/jobs/{id}`). `DurableJobWorker` coordinates PostgreSQL 18 leases, metered
  start, atomic terminal finalization, crash recovery, and bounded retries,
  packaged for restricted single-host deployment via Docker Compose. See the
  [deployment and recovery runbook](docs/deployment-and-recovery.md),
  [Phase 1 acceptance matrix](docs/phase-1-acceptance-matrix.md), and
  [Phase 1 handoff](docs/phase-1-handoff.md).

</details>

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

### Reference library

| Design | Operations | Project |
|---|---|---|
| [Architecture and roadmap](docs/architecture-decisions-and-roadmap.md) | [Deployment and recovery](docs/deployment-and-recovery.md) | [Decision register](docs/ticket-assumptions-register.md) |
| [UI and accessibility](docs/ui-design-and-settings-preview.md) | [Phase 1 acceptance matrix](docs/phase-1-acceptance-matrix.md) | [Agent guide](AGENTS.md) |
| [Cutting rules](docs/1d-cutting-logic.md) | [Phase 1 handoff](docs/phase-1-handoff.md) | [Branch policy](docs/repository-branch-and-review-policy.md) |
