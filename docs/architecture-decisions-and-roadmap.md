# Architecture decisions and revised roadmap

Agreed on 2026-10-26 through an architecture review and user decisions.

This document updates the initial project brief. It records agreed requirements,
not implemented functionality. Where the initial brief conflicts with these
decisions, this document takes precedence.

## 1. Revised Phase 1 scope

Phase 1 is an internal, single-owner application, not a public service. It includes:

- A deterministic 1D cutting heuristic.
- Durable background jobs, persisted status/results, and an API for status polling.
- Billing-grade usage records and audited execution attempts.
- Portable, reusable user configuration.
- PDF cut sheets generated from saved results.
- A minimal internal Web UI.
- Domain-invariant tests, hand-worked examples, and integration tests.

The baseline stack remains C# / .NET 10, Clean Architecture and DDD, EF Core,
SQLite for local development, PostgreSQL for production, and a dedicated Blazor
Web project. All optimization executes on the server.

## 2. The 1D problem contract

| Concern | Decision |
| --- | --- |
| Stock supply | One standard stock length per job, with unlimited supply. |
| Future supply models | Support adding multiple stock lengths and limited quantities through SOLID boundaries, without implementing those models in Phase 1. |
| Material compatibility | One material/profile group per job. Incompatible materials or profiles cannot share stock. |
| Length representation | Scaled integers at 0.01 mm resolution: 100 internal units equal 1 mm. |
| Input precision | Inputs declare their units. Reject unsupported precision explicitly instead of silently rounding. |
| Kerf input | Configurable blade width per job, allowing zero. |
| Kerf accounting | User-selectable actual-cut accounting or conservative kerf-per-piece accounting. |
| End trimming | Independently configurable start/end trim allowances, defaulting to zero. Each allowance includes any trimming kerf. |
| Remnants | A configurable minimum reusable length distinguishes reusable remnants from scrap. |
| Remnant inventory | Report reusable remnants, but do not manage inventory or reuse across jobs in Phase 1. |

Actual-cut accounting does not charge an extra cut when a piece exactly matches
the remaining usable stock. Conservative accounting charges kerf for every
produced piece, including exact fits. The selected mode must affect validation,
optimization, material accounting, and reports consistently.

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

Results identify the algorithm and its version, the termination reason, and
whether optimality was proven. Do not equate a deeper search or successful
execution with proof of optimality. Exact and deeper production solvers are
deferred.

## 4. Portable user configuration

Use a separate, versioned JSON file for export/import of reusable settings:
units, stock defaults, kerf options, trimming, remnant thresholds, and solver
preferences.

Do not include job demand or optimization results in the exported configuration.
Keep those as separate job data. Persist the effective settings used by each job
so subsequent configuration changes do not alter historical results or reports.

Isolate serialization and file-format handling behind a narrow application
boundary, with JSON as the initial implementation. Domain logic and use cases
must not depend on JSON-specific APIs. Another format should not require a
rewrite of either.

Validate imported settings and format versions explicitly. Unsupported or
invalid configuration must not be silently replaced by defaults.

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

Use bounded retries for transient infrastructure failures and process crashes.
Retain the same logical job ID, audit individual attempts, and prevent concurrent
attempts from committing conflicting results. Do not automatically retry
validation errors or deterministic solver failures.

Support cancellation and distinguish it from failure and timeout. After timeout
or cancellation, retain a validated result if it satisfies the entire demand,
but preserve the interrupted terminal status and do not claim optimality.
Never relabel an incomplete allocation as a feasible plan.

## 6. Usage durability and future billing

Billing-grade records are in Phase 1, not deferred to Phase 3. Pricing, charging,
payment collection, and invoicing are not implied by this decision.

Every logical job that begins computation is billable, even if it later fails,
is cancelled, or times out. Jobs rejected or cancelled before computation do not
meet that eligibility rule.

Required durability boundaries:

- Persist computation-start evidence before invoking the optimizer. If that
  evidence cannot be persisted, do not begin unmetered computation.
- Preserve one billable logical-job record across bounded retries, with separate
  attempt records for auditing.
- Commit completed results, terminal job state, and the corresponding usage
  update in one database transaction before exposing completed success.
- Use job/idempotency keys to prevent duplicate jobs or usage on retried requests.
  Reusing a key for different input must not silently return an unrelated result.
- Surface persistence failures explicitly. Do not return success-shaped results
  when the required result/usage transaction failed.

Record algorithm/version, expanded item count, duration, outcome, ownership, and
attempt information. Reconcile interrupted attempts during recovery rather than
assuming a missing completion record means no computation occurred. Do not
invent exact execution durations after a crash.

Operational diagnostics are separate from authoritative usage records.
Secondary diagnostic failures must not mask the original solver error. The
initial brief's `finally`-only telemetry sketch is not sufficient for the chosen
durability requirements.

Phase 1 uses a trusted internal owner, not client-controlled billing attribution.
Metering units, pricing, retention, and precise crash-boundary accounting still
require detailed design before real customer charging.

## 7. Architecture and project boundaries

Retain the original six production projects and two test projects.

| Project | Responsibility |
| --- | --- |
| CuttingOptimizer.Domain | Domain entities, value objects, invariants, and dimension-specific problem/result models. No EF Core, Web, or infrastructure dependency. |
| CuttingOptimizer.Application | Use cases and required optimizer, persistence, configuration, and reporting interfaces. |
| CuttingOptimizer.Persistence | EF Core, database mappings, provider-specific migrations, and persistence implementations. |
| CuttingOptimizer.Infrastructure | External adapters, configuration serialization, PDF rendering, and operational diagnostics. |
| CuttingOptimizer.Web | Minimal internal UI, API entry points, worker hosting, and composition root. |
| CuttingOptimizer.Shared | External contracts only. Not a general-purpose domain or infrastructure utility project. |
| CuttingOptimizer.UnitTests | Domain invariants, heuristic behavior, and hand-worked examples. |
| CuttingOptimizer.IntegrationTests | API, job lifecycle, persistence, and cross-component behavior. |

Use a small common optimizer interface with dimension-specific input/result
models. Implement only 1D initially; do not construct a universal geometry model
or speculative 2D/3D implementations.

Application depends on Domain. Concrete adapters implement the interfaces needed
by Application. Web composes them. Shared external DTOs must not force domain
logic to depend on transport or serialization details.

Future stock-supply policies, solver strategies, serializers, and report
renderers should extend these boundaries without rewriting core use cases.
SOLID is an extension constraint, not a reason to implement unused frameworks.

## 8. Persistence

Use SQLite for local development and fast tests. Use PostgreSQL in production
and for PostgreSQL-backed integration tests in CI.

Select the database provider explicitly through server configuration, not a
development-environment boolean. Maintain provider-specific migrations and
exercise their application in integration coverage.

SQLite-only coverage does not establish PostgreSQL compatibility. Job claiming,
concurrency, recovery, and atomic result/usage persistence must also work with
the production provider.

## 9. PDF cut sheets

Include PDF cut sheets in Phase 1. Render persisted, versioned optimization
results and their effective settings, rather than rerunning the optimizer with
current defaults.

Reports must distinguish cutting patterns, stock usage, kerf, trims, scrap,
reusable remnants, and termination/optimality metadata.

Keep rendering behind a reporting interface. Select the C# PDF library during
implementation after reviewing license eligibility and deployment requirements;
no library has been selected yet.

## 10. Verification

Use domain-invariant tests, integration tests, and hand-worked examples. Do not
implement an exhaustive reference solver, including as test-only tooling.

Coverage must address:

- Exact demand fulfillment, material isolation, and usable stock capacity.
- Both kerf modes, zero kerf, exact fits, trimming, precision, and infeasible input.
- Material accounting and remnant threshold boundaries.
- Both objective priorities and deterministic heuristic behavior.
- Configuration validation, version handling, and export/import round trips.
- Durable acceptance, polling, cancellation, timeouts, crash recovery, and retries.
- Idempotency, single-job billability across attempts, and atomic result/usage
  persistence, including failure paths.
- SQLite and PostgreSQL behavior and migrations.
- PDF generation from saved results without rerunning optimization.

Heuristic tests must distinguish feasibility requirements from quality
expectations; they must not imply a universal optimality guarantee.

## 11. Revised roadmap and authentication plan

| Phase | Agreed scope |
| --- | --- |
| Phase 1: Internal foundation and workflow | 1D heuristic, single-owner attribution, durable background API jobs with polling, usage records, resource ceilings, portable settings, PDF cut sheets, minimal internal Web UI, and the agreed tests. |
| Phase 2: Public Web MVP | Public authentication and authorization, trusted user ownership attribution, user-scoped access to jobs/results/usage/reports, and expanded Web workflows including manual/CSV entry as needed. |
| Phase 3: Advanced optimization and commercial tiering | Exact/deeper solvers, pricing and commercial billing policy, quotas/tiering, and payment/invoice integration as separately designed. Usage durability already exists from Phase 1. |
| Phase 4: Enterprise and broader dimensions | Multi-tenancy, organization/team roles, enterprise invoicing, 2D/3D capabilities, CAD/BIM integrations, and value-engineering workflows. |

Public authentication is explicitly planned for Phase 2 and is a prerequisite
for public launch, not an optional post-launch enhancement. Phase 1 must remain
restricted to a trusted internal deployment. Its single-owner model is not
production authentication or authorization.

Before public launch, define the identity provider and account lifecycle,
enforce ownership checks on every job/result/usage/report endpoint, establish
trusted billing attribution, and verify isolation between users. Detailed
authentication technology and flows remain to be selected in Phase 2.

## 12. Details intentionally left for implementation design

The walkthrough settled architecture and scope, not every operational default.
The following remain explicit implementation-design tasks:

- Exact heuristic and tie-breaking rules for each objective.
- Supported input unit names, request/result schemas, and error contracts.
- Detailed kerf boundary examples, including near-exact fits, for both modes.
- Numeric size/time/concurrency limits, retry budgets, and polling defaults,
  informed by benchmarks and deployment capacity.
- Durable worker claiming, leases, crash reconciliation, and cancellation races.
- Precise metering units, crash-boundary accounting, and audit retention.
- Configuration schema/version migration policy and PDF library selection.
- The smallest UI workflow needed to exercise the Phase 1 capabilities.

These are not permission to silently change the agreed behaviors. Bring back
material behavioral or scope tradeoffs for a decision.
