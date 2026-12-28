# Phase 1 handoff summary (P1-33 / #37)

> **Status:** Complete verification **and explicit user acceptance** recorded against `origin/develop` (`c7bd80d79dca53d2ea93c08f01421e961f03a0db`). All automated checks (**977/977** on both hosted Linux CI and local Windows) and the isolated `docker compose -p saveit-accept-p133` full journey passed. On `2026-12-28`, the user explicitly approved all 6 Phase 1 residual limitations (§3, `TA-035` / `QD-052`) and authorized applying the `AGENTS.md` synchronization diff (§4).

## 1. Completion summary

All **37 core Phase 1 work packages** (`P1-00` through `P1-36`), the architecture suite (`#61`), the additive standalone browser/GitHub Pages edition (`P1-38 / #63`, `P1-40 / #101`), and the additive Batch 2 closure package (`P1-39 / #86`) are implemented, merged to `develop`, and verified by hosted Linux `ubuntu-24.04` CI ([run 52291065241](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52291065241): **977/977** tests passing — `10` architecture, `544` unit, `340` PostgreSQL 18 integration, `83` browser/axe-core) and GitHub Pages deployment ([run 52291065204](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52291065204): `success`).

See [Phase 1 acceptance matrix](phase-1-acceptance-matrix.md) for the complete requirement-to-PR/commit/test traceability table.

### Key verified capabilities

- **Domain & exact arithmetic (`P1-02`–`P1-05`):** Immutable `Length` (`1,600` internal values/mm, `0–10 km` `Int64`, exact `mm`/`cm`/`m` parsing/formatting without silent rounding), `CuttingProblemFactory` with configurable `OptimizationLimits` defaults (`1,000` rows, `10,000` expanded pieces, `1,000,000` evaluations, `10s`), shared `CuttingBar` trim/kerf/remnant accounting (`ActualCut` full/partial, `ConservativePerPiece` rejecting partial), and full-plan validator + two-objective scoring.
- **Deterministic heuristic (`P1-06`–`P1-07`):** `BoundedLocalSearch1D` v`1.0.0` behind `ICuttingOptimizer`, deterministic seeds + improving moves, `TA-009` evaluation counting and checkpoint precedence (`Cancelled > TimedOut > WorkBudgetExhausted`), cooperative deadlines, and truthful `OptimalityProven = false`.
- **Durable jobs, PostgreSQL 18 & usage (`P1-09`–`P1-16`, `P1-30`, `P1-36`):** Single-database PostgreSQL 18 schema & explicit migration stream, idempotent submission with fresh-bar preflight (`TA-015`), `FOR UPDATE SKIP LOCKED` claims with 30s leases / 5s renewal / monotonic fence tokens, metered initial-start eligibility boundary (`TA-019`), atomic all-terminal finalization (`TA-012`, `TA-016`), single hosted `DurableJobWorker` (`TA-017`), bounded crash reconciliation and 3-attempt / 1s+5s retries (`TA-018`), keyset-paged read queries, and real child-process crash / multi-connection race regressions (`TA-032`).
- **Versioned HTTP API (`P1-08`, `P1-17`, `P1-18`, `P1-21`, `P1-28`, `P1-35`):** Strict `/api/v1` boundary (`1 MiB` body cap, redacted RFC 9457 Problem Details, `TrustedOwnership:OwnerId`), `POST/GET /api/v1/jobs`, `/result`, `/usage`, `/cancel`, `/report.pdf`, and side-effect-free `POST /api/v1/preview`.
- **Portable settings & Carbon UI (`P1-19`–`P1-26`, `P1-34`, `P1-39`):** Strict `schemaVersion: 1` JSON file contract (`docs/portable-settings-contract.md`), stateless `<InputFile>`/`Blob` import/export (no DB profiles, no browser storage), locally bundled Carbon `white` theme + IBM Plex `.woff2` (zero CDN), live annotated inline-SVG settings preview with all 10 focus highlights and `STALE` gating, `/jobs/new` submission/poll/cancel workflow, `/jobs` and `/jobs/{id}` saved-result/usage/PDF download views, WCAG 2.1 A/AA zero-violation axe-core coverage, and `#86` initial-load skip-link focus fix.
- **Cut-sheet PDF reports (`P1-27`–`P1-28`):** MIT `SkiaSharp` `4.159.0` + `SkiaSharp.NativeAssets.Linux.NoDependencies` vector renderer with embedded SIL OFL-1.1 IBM Plex Sans Regular/Bold, rendered exclusively from committed historical snapshots (`Cache-Control: no-store`, `%PDF-`, separate `ReportRenderingOptions` bounds).
- **Standalone browser edition (`P1-38 / #63`, `P1-40 / #101`):** `CuttingOptimizer.Web.Wasm` reusing `Domain`/`Application` directly with cooperative yielding and browser print (zero backend/DB/usage dependency); deployed via GitHub Actions workflow on push to `develop`/`main`.

## 2. Operational readiness summary

- **Topology (`TA-034` / `P1-32`):** Single-host Linux Docker Compose (`compose.yaml`, `Dockerfile`, `.env.example`, `docs/deployment-and-recovery.md`):
  - `postgres` (`postgres:18.7-alpine@sha256:8b91ad9fee480dd9c050dd82285299bd6922db2a7cf19afb00fdb936ec561ce5`) on `internal: true` network with **0 published host ports** and volume at `/var/lib/postgresql`.
  - `migrate` (`ops` profile, one-shot `--migrate`) — web startup never auto-migrates.
  - `app` (1 replica, non-root `app`, UID `1654`) bound strictly to `127.0.0.1:${APP_PORT:-8080}:8080`, `ALLOWED_HOSTS=localhost;127.0.0.1`, read-only `/run/secrets/` injection, fail-fast secret validation, `/health/live` and redacted `/health/ready`, and named volume for Data Protection keys.
- **Backup & recovery:** Quiesced `pg_dump -Fc -Z 6 --no-owner --no-privileges`, SHA-256 verification, and isolated `pg_restore --single-transaction --no-owner --no-privileges` with row-count parity checks across `jobs`, `job_attempts`, `job_results`, and `job_usage_records`.
- **Integrated Compose journey (`-p saveit-accept-p133`):** **PASS** (`2026-12-28T12:18:36Z–12:20:12Z`) — `--no-cache` build (`sha256:aadc108e2705f8082980a58bc57229867021b2af6e6849b0644b2374e6c5f2fc`), loopback `127.0.0.1:18080`, `0` PostgreSQL host ports, `1` replica, idempotent double `--migrate`, `/health/live` + `/health/ready` `200`, bad `Host` `400`, side-effect-free `/api/v1/preview`, job submit/replay/`409` conflict/`Succeeded`/result/usage, `193,299`-byte `IBMPlexSans` PDF (`PdfPig`-verified), idempotent pre-start cancellation (`isEligible=false`, `attempts=[]`), restart recovery, `pg_dump`/`pg_restore` parity (`job_attempts=1 | job_results=1 | job_usage_records=1 | jobs=2`), and clean `down -v` teardown. See [acceptance matrix §3](phase-1-acceptance-matrix.md#3-isolated-docker-compose-full-journey-verification--p-saveit-accept-p133).
- **Security / scope gate:** Phase 1 **remains strictly internal single-owner**. Do **not** expose port `8080` or `5432` publicly. Public authentication, RBAC, TLS termination, and user-scoped isolation are mandatory Phase 2 prerequisites.

## 3. Residual limitations (approved by user on `2026-12-28`, `QD-052`)

The user explicitly accepted all six Phase 1 residual limitations below on `2026-12-28` (`TA-035`):

1. **PDF Unicode script boundary (`TA-029` Option A, `QD-051`, `#86`):** Bundled IBM Plex Sans Regular + Bold (SIL OFL-1.1) supports Extended Latin, Cyrillic, and Greek only; uncovered code points (e.g., CJK `U+92FC`) fail explicitly with `CutSheetRenderingException` (`500 report_rendering_failed`). Multi-script fallback fonts and HarfBuzz shaping remain post-Phase 1.
2. **Initial-load `<h1>` replacement on SignalR hydration (`#86`):** `Routes.razor` renders `<FocusOnNavigate Selector="h1" />` only when `Accept` contains `blazor-enhanced-nav=on` so full-page loads keep `.cds--skip-to-content` as the first `Tab` stop. `@rendermode InteractiveServer` pages replace prerendered `<h1>` elements when the SignalR circuit attaches; focus-to-`<h1>` applies to enhanced client-side navigations only.
3. **Linux `Category=Capacity` timings (`TA-033`, `#34`):** Default CI excludes `Category=Capacity`. Full-cap measurements are recorded on Windows (`10.0.403`) in [capacity-and-stopping-report.md](capacity-and-stopping-report.md); Linux `ubuntu-24.04` capacity timings remain manual/unexecuted.
4. **Internal-only deployment (`TA-034`, `#30`):** Single-replica, loopback-only, SSH-tunnel access with trusted single-owner attribution (`TrustedOwnership:OwnerId`). No auth/RBAC/TLS/multi-replica coordination or live host provisioning.
5. **Cooperative deadlines (`QD-006`, `TA-017`):** Deadlines are checked cooperatively at `TA-009` checkpoints (plus separate `5s` validation/finalization budget); no process-isolation hard kill.
6. **Floating runtime patch tag (`TA-004`, advisory):** `Dockerfile` pins the build SDK (`mcr.microsoft.com/dotnet/sdk:10.0.403`) while the runtime stage uses `mcr.microsoft.com/dotnet/aspnet:10.0` (digest/patch pinning deferred as an optional hardening improvement).

## 4. Applied `AGENTS.md` synchronization diff (approved by user on `2026-12-28`, `QD-052`)

Per `AGENTS.md` ("Keep this file synchronized, with user confirmation"), the user explicitly approved applying the synchronization diff below on `2026-12-28`. `AGENTS.md` has been updated in this PR (`#104`) with the acceptance status noted (`2026-12-28`, `#37` / `TA-035`, `QD-052`):

```diff
--- a/AGENTS.md
+++ b/AGENTS.md
@@ -125,9 +125,12 @@
 
 ## Documentation authority and current project state
 
-The repository contains the .NET 10 solution and its eight production projects and
-three test projects. The bounded optimizer and standalone browser workflow are
-distinct from hosted job processing. Recheck the checkout before making claims
+The repository contains the .NET 10 solution with eight production projects and
+three test projects. Phase 1 core implementation (domain, deterministic 1D
+heuristic, PostgreSQL 18 durable jobs/usage/worker/recovery, `/api/v1` API,
+portable settings JSON v1, Carbon Blazor UI with live preview, SkiaSharp PDF cut
+sheets, single-host Docker Compose packaging, and standalone WASM/GitHub Pages
+edition) is merged on `develop`; final acceptance (`#37`) awaits sign-off.
+The bounded optimizer and standalone browser workflow remain distinct from
+hosted job processing. Recheck the checkout before making claims
 about capabilities; update this statement as later work is accepted.
 
 | Document | Responsibility |
@@ -140,6 +143,12 @@ about capabilities; update this statement as later work is accepted.
 | [UI design and settings preview](docs/ui-design-and-settings-preview.md) | Carbon references, configuration-screen behavior, accessibility, and UI acceptance criteria. |
 | [Ticket planning and scope grouping](docs/ticket-planning-and-grouping.md) | Reusable scope definitions, labels, ticket structure, dependency and parallel-work conventions for future planning. |
 | [Ticket assumptions register](docs/ticket-assumptions-register.md) | Central human-readable ticket assumptions, actual issue references, status, impact, and approval/verification evidence. |
+| [Portable settings JSON contract](docs/portable-settings-contract.md) | Approved `schemaVersion: 1` strict JSON file format and golden validation cases (`TA-020`). |
+| [Limits and business impact](docs/limits-and-business-impact.md) | Configurable `OptimizationLimits` operational ceilings vs. fixed physical/text contracts. |
+| [Capacity and stopping report](docs/capacity-and-stopping-report.md) | Reproducible full-cap workload measurements and invariant-only CI policy (`TA-033`). |
+| [Deployment and recovery runbook](docs/deployment-and-recovery.md) | Restricted single-host Compose topology, secret injection, migrations, health probes, and backup/restore (`TA-034`). |
+| [Phase 1 acceptance matrix](docs/phase-1-acceptance-matrix.md) | Requirement-to-artifact/test evidence matrix, CI/local runs, and residual limitations (`TA-035`). |
+| [Phase 1 handoff](docs/phase-1-handoff.md) | Phase 1 completion summary, operational readiness, and approved `AGENTS.md` sync record. |
 | [Session records](docs/sessions/) | Structured conversation/handoff context; not authority to override approved specifications. Ignore while studying, planning, implementing, or reviewing code and PRs unless explicitly instructed by the user. |
 | [Save-session skill](.github/skills/save-session/SKILL.md) | Shared procedure for automatic task/handoff saves and the `/save-session` command. |
 | [Initial consolidated brief](docs/20261024-Initial%20project%20brief%20consolidation%20with%20gemini.md) | Historical background only; conflicting examples and phase assignments are superseded. |
@@ -343,7 +352,7 @@
 - Keep server configuration separate. Imported settings cannot change trusted
   ownership, database provider, or server resource ceilings.
 - Keep explanatory comments in documentation/code, not exported JSON.
-  The documented configuration fragment is illustrative, not a final schema.
+  Follow the approved [portable settings JSON v1 contract](docs/portable-settings-contract.md).
 
 ## Durable jobs, cancellation, and recovery
 
@@ -374,8 +383,8 @@
   and passes validation. Preserve interrupted status and make no optimality claim.
 - The first durably recorded interruption wins between cancellation and timeout.
   Use increasing fences and durable compare-and-swap claims; exact SQL remains
-  scoped to the persistence tickets.
+  implemented in `CuttingOptimizer.Persistence` (`TA-016`).
 
 ## Authoritative usage and billing boundary
 
@@ -506,14 +515,17 @@
 
 ## Open decisions and future scope
 
-The following are intentionally unresolved, not permission to assume defaults:
-
-- Candidate counting, move enumeration, checkpoints and algorithm version.
-- Remaining HTTP envelopes, machine codes, paging and key constraints.
-- Lifecycle evidence, SQL predicates, crash reconciliation and budget expiry.
-- Portable schema and migrations, file transfer, preview details, Carbon theme,
-  browser polling, PDF assets/layout and report resource policy.
+All Phase 1 scoped design decisions are settled and recorded in the
+[Ticket assumptions register](docs/ticket-assumptions-register.md) (`TA-003`
+through `TA-040`). Phase 1 acceptance, residual limitations, and this guide
+synchronization were approved by the user on `2026-12-28` (`#37` / `TA-035`,
+`QD-052`). Post-Phase 1 items intentionally deferred:
+
+- Multi-script PDF fallback fonts and HarfBuzz shaping beyond IBM Plex Sans
+  Extended Latin, Cyrillic, and Greek (`TA-029` Option A / `QD-051`).
+- Linux `ubuntu-24.04` execution of `Category=Capacity` benchmarks (`TA-033`).
+- Optional digest/patch pinning of `mcr.microsoft.com/dotnet/aspnet:10.0` in
+  `Dockerfile`.
 
 Use the [approved baseline](docs/phase-1-implementation-plan.md#approved-product-and-technical-baseline)
 for the settled heuristic, limits, retry schedule, retention and API fields.
```

> **Also noted (separate minor drift, untouched here):** `docs/architecture-decisions-and-roadmap.md` §12 ("Details intentionally left for implementation design") and `docs/phase-1-implementation-plan.md` ("Visual roadmap by execution track", last updated at `0baa45b`) retain historical pre-integration snapshots. They can be refreshed alongside `AGENTS.md` once the user confirms the synchronization scope.

## 5. Final sign-off status (`#37`)

All Phase 1 acceptance actions are complete:

1. Automated CI + local Windows PG 18 / Playwright verification (**977/977** passed) and isolated `docker compose -p saveit-accept-p133` full journey: **Verified** (`2026-12-28`).
2. All 6 residual limitations listed in §3 (`TA-035` / `QD-052`): **Approved by user** (`2026-12-28`).
3. `AGENTS.md` synchronization diff in §4: **Approved and applied** (`2026-12-28`).
