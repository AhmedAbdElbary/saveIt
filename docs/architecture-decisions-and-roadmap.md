# Architecture decisions and revised roadmap

Initially agreed on 2026-10-26. Read with the [Phase 1 baseline](phase-1-implementation-plan.md#approved-product-and-technical-baseline)
and [decision evidence](ticket-assumptions-register.md).

This document updates the initial project brief. It records agreed requirements,
not implemented functionality. Where the initial brief conflicts with these
decisions, this document takes precedence.

Detailed companion specifications:

- [1D cutting logic](1d-cutting-logic.md): feasibility, kerf policies, configuration
  examples, accounting, and hand-worked examples.
- [UI design and settings preview](ui-design-and-settings-preview.md): Carbon
  Design System references and the configuration screen's indicative cutting view.

## 1. Revised Phase 1 scope

Phase 1 is an internal, single-owner application, not a public service. It includes:

- A deterministic 1D cutting heuristic.
- Durable background jobs, persisted status/results, and an API for status polling.
- Billing-grade usage records and audited execution attempts, using the explicit
  eligibility boundary in section 6.
- Portable, reusable user configuration.
- PDF cut sheets generated from saved results.
- A minimal internal Web UI using Carbon Design System, including an indicative
  live 1D preview on the configuration settings screen.
- Domain-invariant tests, hand-worked examples, and integration tests.

The baseline stack is C# / .NET 10, Clean Architecture and DDD, EF Core,
PostgreSQL 18 for local development, tests, production, and CI, and a dedicated
Blazor Web project. PostgreSQL 18 is the only supported database; older
SQLite/dual-provider requirements are superseded. Hosted optimization executes on
the server. The separate TA-040 static edition runs the same heuristic locally
with cooperative yields, no backend, persistence, jobs or usage records.

## 2. The 1D problem contract

| Concern | Decision |
| --- | --- |
| Stock supply | One standard stock length per job, with unlimited supply. |
| Future supply models | Support adding multiple stock lengths and limited quantities through SOLID boundaries, without implementing those models in Phase 1. |
| Material compatibility | One material/profile group per job. Incompatible materials or profiles cannot share stock. |
| Length representation | Checked `Int64` stored values: 1,600 internal values equal 1 mm (0.000625 mm per value), with an inclusive individual-value range through 10 km. |
| Length display units | `LengthUnit` provides millimeter, centimeter, and meter presentations and derives from shared `MeasurementUnit` metadata. Display units do not affect physical equality; area/volume quantity models and unit catalogs are not part of this scope. |
| Input precision | Inputs declare mm/cm/m units. Accept exact on-grid decimal values up to the unit-specific digit limits; reject unsupported precision explicitly instead of silently rounding. |
| Kerf input | Configurable blade width per job, allowing zero. |
| Kerf accounting | User-selectable actual-cut accounting or conservative kerf-per-piece accounting. |
| Actual-cut boundary policy | Configurable `RequireFullKerf` or `AllowPartialKerfAtStockEnd`, defaulting to `RequireFullKerf`. Applies only to actual-cut accounting. |
| End trimming | Independently configurable start/end trim allowances, defaulting to zero. Each allowance includes any trimming kerf. |
| Remnants | A configurable minimum reusable length distinguishes reusable remnants from scrap. |
| Remnant inventory | Report reusable remnants, but do not manage inventory or reuse across jobs in Phase 1. |

Actual-cut accounting does not charge an extra cut when a piece exactly matches
the remaining usable stock. Otherwise, `RequireFullKerf` requires enough stock for
the piece and the full blade width. `AllowPartialKerfAtStockEnd` permits the blade
to extend beyond the stock end and counts only the stock material actually
removed there.

Conservative accounting reserves the full kerf for every produced piece: piece
length plus full kerf must fit within the remaining usable length. With positive
kerf, a piece equal to the entire remainder is infeasible; only actual-cut
accounting has the no-additional-cut exact-fit exemption. Pairing conservative
accounting with `AllowPartialKerfAtStockEnd` is invalid and must be rejected
explicitly, not silently ignored.

The selected accounting mode and boundary policy must affect validation,
optimization, material accounting, configuration previews, saved results, and
reports consistently. See the [logic specification](1d-cutting-logic.md) for
formulas and boundary examples.

Deduct trim allowances before allocating demand, without charging trimming kerf
again. A feasible result must satisfy the entire requested demand and all stock,
material, trim, and kerf constraints. Do not silently omit infeasible pieces or
present an incomplete allocation as feasible.

## 3. Objectives and solver guarantees

Users can select either ordered objective:

1. Fewest stock bars, then least discarded material. This is the default.
2. Least discarded material, then fewest stock bars.

Discarded material includes kerf, trimming, and non-reusable offcuts. Report
reusable remnants separately. Waste-first optimization can use more bars to
produce less discarded material; it is an intentional user-selectable tradeoff.

Phase 1 delivers a deterministic heuristic behind a replaceable optimizer
interface. The objectives describe what the heuristic seeks to improve, not a
guarantee of globally optimal results.

For runs that finish without external interruption, the same normalized input,
effective settings, algorithm version, and deterministic search budget must
produce the same cutting plan and objective values. Wall-clock timeout or
cancellation can interrupt runs at different search points, so retained feasible
incumbents are not covered by that reproducibility guarantee. Timestamps, IDs,
and measured durations are not part of plan determinism.

Results identify the algorithm and its version, the termination reason, and
whether optimality was proven. Do not equate a deeper search or successful
execution with proof of optimality. Exact and deeper production solvers are
deferred.

## 4. Portable user configuration

Use a separate, versioned JSON file for export/import of reusable settings:
units, stock defaults, kerf options including the actual-cut boundary policy,
trimming, remnant thresholds, and solver preferences.

Do not include job demand or optimization results in the exported configuration.
Keep those as separate job data. Persist the effective settings used by each job,
including the accounting mode and boundary policy, so subsequent configuration
changes do not alter historical results or reports.

Isolate serialization and file-format handling behind a narrow application
boundary, with JSON as the initial implementation. Domain logic and use cases
must not depend on JSON-specific APIs. Another format should not require a
rewrite of either.

Validate imported settings and format versions explicitly. Unsupported or
invalid configuration must not be silently replaced by defaults. Reject unknown
boundary policies and the incompatible conservative/partial-kerf combination.
The [logic specification](1d-cutting-logic.md) includes an explanatory code
comment and an illustrative configuration fragment.

Server configuration is separate from portable user configuration. Imported
settings cannot change trusted ownership, database selection, or server resource
ceilings.

## 5. Durable jobs, cancellation, and recovery

Use durable background execution from Phase 1, rather than keeping requests open
while optimization runs. Submission acknowledges a durably accepted job; it does
not imply completed computation. Clients poll persisted job status and retrieve
saved results.

Enforce server-configured ceilings on expanded piece count, execution time, and
concurrency. Expanded piece count includes quantities, not merely input rows.
Users may request stricter limits but cannot exceed server ceilings, including
through configuration imports.

Phase 1 uses cooperative solver deadlines, not a hard process-termination
guarantee. The in-house heuristic must check deadlines and cancellation
throughout its search, including long loops, and stop starting new search work
when its budget expires. Validation and durable finalization use a separate
bounded budget. An uncooperative or hung solver is not guaranteed to stop through
a cancellation token; hard process isolation is not included in this decision.

Use bounded retries for transient infrastructure failures and process crashes.
Retain the same logical job ID, audit individual attempts, and prevent concurrent
attempts from committing conflicting results. Do not automatically retry
validation errors or deterministic solver failures.

Worker claims must survive process failure through durable ownership/lease
records. A stale attempt must not be able to commit after ownership passes to
another attempt; validate the current claim/fencing token when committing.
Use one Web/worker replica, one active solver, durable compare-and-swap claims,
increasing fences, 30-second leases renewed every 5 seconds and 1-second worker
polling. Allow at most three attempts with 1s then 5s retry delays. Host shutdown
is infrastructure interruption, not user cancellation. SQL predicates remain open.

Every attempt claim, including a retry, must atomically honor accepted
cancellation and valid ownership. The computation-start transaction must also
check cancellation and current ownership atomically with the start record.
Order cancellation and initial computation start by their durable commits: if
cancellation commits first, do not start computation or create initial usage
eligibility. If start commits first, later cancellation does not remove that
eligibility. An accepted cancellation must also prevent a subsequent retry claim.

Support cancellation and distinguish it from failure and timeout. A durably
accepted cancellation takes precedence over success until the terminal result
transaction commits. Check cancellation and current attempt ownership atomically
with that terminal write. Once the terminal transaction commits, a later
cancellation cannot rewrite the outcome. Between cancellation and timeout, the
first durably recorded interruption wins, not the first local signal.

After timeout or cancellation, retain a validated result if it satisfies the
entire demand, but preserve the interrupted terminal status and do not claim
optimality. Never relabel an incomplete allocation as a feasible plan.

## 6. Usage durability and future billing

Billing-grade records are in Phase 1, not deferred to Phase 3. Pricing, charging,
payment collection, and invoicing are not implied by this decision.

The committed computation-start record defines the official start for usage
eligibility. Every logical optimization job whose start record commits is
eligible, even if it later fails, is cancelled, or times out. Jobs rejected or
cancelled before that boundary are not eligible.

This explicitly includes the crash window after the start record commits but
before the optimizer is invoked: the job is eligible, although solver execution
is not proven. The database commit and optimizer invocation are not atomic.
Preserve that uncertainty in the attempt audit; do not assert that solver
instructions executed or invent an execution duration.

Required durability boundaries:

- Persist computation-start evidence before invoking the optimizer. If that
  evidence cannot be persisted, do not begin unmetered computation.
- Preserve one eligible logical-job record across bounded retries, with separate
  attempt records for auditing.
- For every terminal outcome (success, failure, cancellation, or timeout),
  commit terminal job state, any applicable attempt closure, the corresponding
  usage update, and any retained validated plan in one database transaction.
  Cancellation before start does not create eligibility; do not invent an
  attempt closure when no attempt exists.
- Expose a terminal outcome or retained plan only after that finalization
  transaction commits. On failure, leave the job recoverable and surface the
  persistence failure rather than exposing partial finalization.
- Use job/idempotency keys to prevent duplicate jobs or usage on retried requests.
  Reusing a key for different input must not silently return an unrelated result.
- Surface persistence failures explicitly. Do not return success-shaped results
  or claim a durably finalized failure/cancellation/timeout when the required
  finalization transaction failed.

Record algorithm/version, expanded item count, duration, outcome, ownership, and
attempt information. Reconcile interrupted attempts during recovery rather than
assuming a missing completion record means no computation occurred. Distinguish
the official start boundary from confirmed invocation/completion evidence when
that evidence is available.

Operational diagnostics are separate from authoritative usage records.
Secondary diagnostic failures must not mask the original solver error. The
initial brief's `finally`-only telemetry sketch is not sufficient for the chosen
durability requirements.

Phase 1 uses a trusted internal owner, not client-controlled billing attribution.
Keep jobs, results, usage and attempts without automatic deletion in Phase 1.
Customer charging and its metering and retention policies are outside Phase 1.

The illustrative settings preview does not invoke the optimizer or submit an
optimization job and does not create job-usage eligibility.

## 7. Architecture and project boundaries

Retain the eight production projects and three test projects.

| Project | Responsibility |
| --- | --- |
| CuttingOptimizer.Domain | Domain entities, value objects, invariants, and dimension-specific problem/result models. No EF Core, Web, or infrastructure dependency. |
| CuttingOptimizer.Application | Use cases and required optimizer, persistence, configuration, and reporting interfaces. |
| CuttingOptimizer.Persistence | EF Core, database mappings, provider-specific migrations, and persistence implementations. |
| CuttingOptimizer.Infrastructure | External adapters, configuration serialization, PDF rendering, and operational diagnostics. |
| CuttingOptimizer.Web | Minimal internal UI, API entry points, worker hosting, and composition root. |
| CuttingOptimizer.Ui | Shared Carbon shell, controls, assets, settings and preview. |
| CuttingOptimizer.Web.Wasm | Browser-only composition and print. Compile the strict portable settings adapter from its single Infrastructure source without referencing that assembly. |
| CuttingOptimizer.Shared | External contracts only. Not a general-purpose domain or infrastructure utility project. |
| CuttingOptimizer.UnitTests | Domain invariants, heuristic behavior, and hand-worked examples. |
| CuttingOptimizer.IntegrationTests | API, job lifecycle, persistence, and cross-component behavior. |
| CuttingOptimizer.ArchitectureTests | Project-graph, compiled layer-dependency, and system-design boundary enforcement. |

Use a small common optimizer interface with dimension-specific input/result
models. Implement only 1D initially; do not construct a universal geometry model
or speculative 2D/3D implementations.

Application depends on Domain. Concrete adapters implement the interfaces needed
by Application. Web composes them. Shared external DTOs must not force domain
logic to depend on transport or serialization details.

The [TA-003 matrix](../AGENTS.md#product-scope-and-stack) specifies **direct
project references**, not an exact list of references emitted by the compiler.
Unused references may be absent from a binary. Web can use Domain types through
Application without adding a direct project reference. JSON handling belongs
outside Domain and Application; Shared may use JSON attributes on external DTOs.

Keep approved boundaries, their [executable checks](development.md#architecture-tests)
and the relevant specifications synchronized in the same change. A gap in
automated coverage does not suspend a rule.

Future stock-supply policies, solver strategies, serializers, and report
renderers should extend these boundaries without rewriting core use cases.
SOLID is an extension constraint, not a reason to implement unused frameworks.

### UI design reference

Use [Carbon Design System](https://www.carbondesignsystem.com/) for the Web UI.
All contributors and AI agents implementing UI must consult the
[UI design and settings preview specification](ui-design-and-settings-preview.md)
and its official Carbon references. Retain Blazor; choosing Carbon as the design
system does not authorize replacing the frontend with React.

The configuration screen must include a shared live annotated 1D stock-bar
preview, with contextual highlighting and an explanation of each setting's
effect. It is an illustration of cutting rules, not an optimization result.

## 8. Persistence

Use PostgreSQL 18 for local development, tests, production, and CI. Keep its
migrations in `CuttingOptimizer.Persistence` and exercise their application in
integration coverage. Do not add a second database provider or provider-
selection branch.

EF Core supports [atomic database transactions](https://learn.microsoft.com/en-us/ef/core/saving/transactions),
but a transaction does not make optimizer invocation atomic with the start
record.

## 9. PDF cut sheets

Include PDF cut sheets in Phase 1. Render persisted, versioned optimization
results and their effective settings, rather than rerunning the optimizer with
current defaults.

Reports must distinguish cutting patterns, stock usage, kerf, trims, scrap,
reusable remnants, and termination/optimality metadata. Identify the kerf
accounting mode and actual-cut boundary policy, including partial kerf consumption
when the selected policy permits blade overhang.

The API, UI, and reports may expose terminal outcomes and retained interrupted
plans only after their atomic finalization commits. Preserve interrupted status;
do not render a cancelled/timed-out plan as a successfully completed job.

Render vector PDFs behind a reporting interface with SkiaSharp. Verify the
exact package licenses, bundled Linux assets and licensed font coverage.

## 10. Verification

Use domain-invariant tests, integration tests, and hand-worked examples. Do not
implement an exhaustive reference solver, including as test-only tooling.

Coverage must address:

- Exact demand fulfillment, material isolation, and usable stock capacity.
- Both kerf modes, both actual-cut boundary policies, zero kerf, exact and
  near-exact fits, trimming, precision, and infeasible input.
- Rejection of partial-kerf policy under conservative accounting.
- Material accounting and remnant threshold boundaries.
- Both objective priorities and completed-plan reproducibility.
- Configuration validation, version handling, and export/import round trips.
- Durable acceptance, polling, cancellation, timeouts, crash recovery, retries,
  and rejection of stale-worker commits.
- Cancellation before and after the computation-start commit, including initial
  eligibility ordering, and cancellation preventing retry claims.
- Cancellation-versus-success races at the terminal transaction boundary.
- Idempotency, single-job eligibility across attempts, the crash immediately
  after durable start but before invocation, and atomic state/attempt/usage/plan
  finalization for every terminal outcome, including persistence/crash failures.
- PostgreSQL 18 behavior and migrations.
- PDF generation from saved results without rerunning optimization.
- Carbon-aligned settings UI, per-setting preview feedback, keyboard access,
  text alternatives, invalid states, and preview/job separation.

Heuristic tests must distinguish feasibility requirements from quality
expectations; they must not imply a universal optimality guarantee.
Test both durable interruption orders and preserve the committed winner even
when a raw solver result differs.

## 11. Revised roadmap and authentication plan

| Phase | Agreed scope |
| --- | --- |
| Phase 1: Internal foundation and workflow | 1D heuristic, single-owner attribution, durable background API jobs with polling, usage records, resource ceilings, portable settings, PDF cut sheets, minimal Carbon-based internal Web UI with a live settings preview, and the agreed tests. |
| Phase 2: Public Web MVP | Public authentication and authorization, trusted user ownership attribution, user-scoped access to jobs/results/usage/reports, and expanded Web workflows including manual/CSV entry as needed. |
| Phase 3: Advanced optimization and commercial tiering | Exact/deeper solvers, pricing and commercial billing policy, quotas/tiering, and payment/invoice integration as separately designed. Usage durability already exists from Phase 1. |
| Phase 4: Enterprise and broader dimensions | Multi-tenancy, organization/team roles, enterprise invoicing, 2D/3D capabilities, CAD/BIM integrations, and value-engineering workflows. |

### Phase 1 dependency-ordered acceptance gates

These gates describe acceptance evidence, not a global serial ticket queue.
Use the [approved execution groups](phase-1-implementation-plan.md#parallel-execution-and-collision-control)
and direct blockers to schedule work.
Settle each gate's outstanding design contracts before implementing that gate.

| Gate | Deliverable | Acceptance evidence |
| --- | --- | --- |
| 1. Domain contracts and examples | Dimension-specific models, exact unit conversion, kerf policies, trims, remnants, objectives, and effective-settings contract. | Hand-worked cases in the logic specification agree with invariant tests; invalid precision, overflow, and incompatible settings are rejected. |
| 2. Deterministic heuristic | Replaceable 1D optimizer, fixed ordering/tie-breaks, bounded search, and truthful result metadata. | Entire demand is fulfilled for feasible results; objective examples behave as specified; completed plans reproduce for identical inputs/settings/version/budget. |
| 3. Durable jobs and usage | Persisted jobs/results/settings, attempts, claims/leases, fenced commits, eligibility, recovery, and cancellation/deadline finalization. | PostgreSQL 18 migrations apply; integration cases cover cancellation/start ordering, cancellation blocking retries, crashes, duplicate starts, stale workers, and atomic state/attempt/usage/plan finalization for every terminal outcome. |
| 4. Background-job API | Durable submission, idempotency, polling, result retrieval, and cancellation contracts. | API coverage proves durable acceptance, conflicting-key rejection, cancellation before/after start, cancellation-versus-success ordering, and visibility of terminal outcomes/retained plans only after finalization commits. |
| 5. Portable configuration | Versioned JSON import/export behind the application boundary and validated effective settings. | Round trips preserve settings; invalid versions, incompatible policies, and server-ceiling violations fail explicitly; historical snapshots do not change. |
| 6. Internal UI and saved-result reports | Carbon-based Blazor workflow, live settings preview, and PDF cut sheets. | Each setting has indicative feedback; preview evaluation creates no optimization job; PDFs use saved settings/results without invoking the optimizer; accessibility and interrupted-result labeling are covered. |

Failure paths and production-provider coverage belong to the relevant gate, not
to a deferred cleanup phase.

Public authentication is explicitly planned for Phase 2 and is a prerequisite
for public launch, not an optional post-launch enhancement. Phase 1 must remain
restricted to a trusted internal deployment. Its single-owner model is not
production authentication or authorization.

Before public launch, define the identity provider and account lifecycle,
enforce ownership checks on every job/result/usage/report endpoint, establish
trusted billing attribution, and verify isolation between users. Detailed
authentication technology and flows remain to be selected in Phase 2.

## 12. Details intentionally left for implementation design

> **Status (`2026-12-28`):** All Phase 1 scoped design decisions listed below
> are now settled, implemented, and accepted (`#37` / `TA-035`, `QD-052`). See
> the [Ticket assumptions register](ticket-assumptions-register.md) for each
> approved contract, the [Phase 1 acceptance matrix](phase-1-acceptance-matrix.md)
> for verification evidence, and the [Phase 1 handoff](phase-1-handoff.md) for
> approved post-Phase 1 residual limitations.

The original walkthrough settled architecture and scope, not every operational
default. The items below are retained as historical traceability of the
implementation-design tasks resolved before Phase 1 acceptance:

- TA-010/012/013/016: remaining API envelopes, paging, keys, errors, lifecycle
  evidence, storage layout and transaction predicates.
- TA-017/018: coverage and expiry of the separate 5-second validation/finalization
  budget and infrastructure recovery mechanics, not the retry schedule.
- P1-19 and TA-021: separate portable file schema, migration and UI transfer.
- TA-023/024/026/027/029/030: preview geometry, Carbon presentation, browser
  polling, font/layout verification and report bounds.

TA-009 (counting, move order, checkpoints and version within the approved
two-seed relocation/split heuristic) was resolved on 2026-12-22. See its
[contract and approval evidence](ticket-assumptions-register.md#ta-009-contract-and-approval-evidence)
and the [configured limits](limits-and-business-impact.md).

These are not permission to silently change the agreed behaviors. Bring back
material behavioral or scope tradeoffs for a decision.
