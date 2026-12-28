# Agent guide

These instructions apply to all agents working in this repository. Read this
file before starting work and consult the detailed specifications relevant to
the task.

## User approval: no silent assumptions

- Investigate facts in the repository and authoritative documentation first.
  Do not ask the user to discover facts the agent can verify.
- Distinguish verified facts, previously approved decisions, proposals, and open
  questions. A plausible inference is not an approved requirement.
- When a requirement is missing, ambiguous, or conflicting, identify the
  assumption explicitly, explain its consequences, recommend an option, and
  obtain user approval before implementing the affected behavior.
- Record every ticket assumption in the
  [Ticket assumptions register](docs/ticket-assumptions-register.md), with the
  actual GitHub issue number/link, a clear statement, impact, status, and
  approval/verification evidence. Before an issue exists, use its plan ID and
  explicitly say the GitHub issue is not created; never invent a number.
- Reference the register's assumption IDs from the ticket and handoff. Keep
  records current during planning, implementation, and review. A recorded
  assumption is not permission to implement it; unresolved choices still need
  approval. Explicitly state when no assumptions were identified.
- Ask about one decision at a time. Wait for the answer; do not treat silence,
  lack of objection, or approval of a different decision as consent.
- Do not hide assumptions in code, configuration defaults, tests, documentation,
  dependencies, or architecture. Do not silently fill loose ends with convenient
  defaults, swallow errors, or substitute success-shaped fallback behavior.
- Already documented approved decisions and defaults may be followed without
  asking again. An illustrative example is not an approved production default.
- An explicitly deferred decision remains open. Before work depends on it,
  bring it back to the user rather than choosing an answer implicitly.
- If approval is unavailable, state the blocker and leave the affected work
  pending. Continue only independent work that needs no unresolved assumption.
- If actual code conflicts with an approved requirement, report the discrepancy
  and ask whether to correct the implementation or revise the requirement.
  Do not silently redefine intended behavior to match the code.

## Keep this file synchronized, with user confirmation

`AGENTS.md` is the project's maintained agent entry point, not a one-time plan.

After changes to the implementation, project layout, dependencies, configuration,
commands, workflows, or approved decisions, review whether this file and its
linked specifications still describe the actual project accurately.

Before changing this file, explain the proposed updates and obtain explicit
user confirmation. A user request to make a specified update authorizes that
update; it does not authorize unrelated decisions or automatic future rewrites.
Do not silently edit this file as incidental cleanup.

After confirmation, synchronize this guide and the affected detailed
specifications in the same change. Preserve the distinction between:

- Approved requirements that are not yet implemented.
- Implemented behavior verified in the current repository.
- Open decisions requiring user approval.

Verify implementation claims against actual files and behavior. Add build/test
commands only when the corresponding tooling exists and the commands have been
verified. Do not mark planned features complete merely because their design is
documented. If a synchronization update is awaiting approval, report that gap.

## Save conversation and handoff context

Save structured session summaries under `docs/sessions/`:

- At the end of each completed task, before the final response.
- Before a handoff or context reset when the harness exposes that opportunity.
- Whenever the user invokes `/save-session` or asks to save the current context.

Do not create a new record for every clarification message. Saving a summary is
not itself another task requiring a second automatic save. Reviewing agents —
explicitly including GitHub Copilot code review and any automated or AI
PR-review agent — **MUST NOT** invoke or follow the `save-session` skill and
**MUST NOT** create, request, or flag missing `docs/sessions/` files during code
or pull-request reviews unless explicitly instructed by the user to save a
session. These are agent-driven saves, not shutdown hooks; do not promise
recovery of context lost through an abrupt close or an unannounced reset.

Use the repository skill
[save-session](.github/skills/save-session/SKILL.md) as the shared procedure.
The manual command is:

```text
/save-session
```

An optional subject can follow it, for example `/save-session architecture-review`.
This is an agent skill/prompt, not a shell command. In a harness that does not
discover the skill automatically, read and follow the linked procedure when
the user enters the command; do not claim native command registration.

Name every record using:

```text
YYYYMMDDTHHMMSSZ-NNN-harness-slug-subject-slug.md
```

Use the actual save time in UTC, not the conversation's start time. `NNN` is the
next sequence for that UTC day among session records in the current checkout,
starting at `001`, padded to at least three digits. Harness and subject are
filesystem-safe lowercase kebab-case; use a slug such as `copilot-app` for the
known harness, not the model name. Each save creates a new file without
overwriting an earlier record.

Save the conversation as the user's prompts and the agent's questions, together
with the user's answers to those questions. Do not include the agent's steps or
work performed, or other agent responses; include only agent questions and user
answers as the conversation content. Summarize only context the agent can
actually access. Do not invent missing history or approvals, or include
credentials, secrets, or unnecessary personal data.

Session records are handoff context, not a replacement for approved requirements
or permission to apply unapproved proposals. Ignore files under `docs/sessions/`
while studying, planning, implementing, or reviewing code and pull requests
unless explicitly instructed by the user; reviewing agents also **MUST NOT**
create, request, or flag missing `docs/sessions/` files during reviews unless
the user explicitly instructs them to save a session. Saving under this approved policy
does not need approval for each record; changing `AGENTS.md`, resolving an open
decision, or changing the saving policy still requires user confirmation.
Verify that the record exists and is complete before claiming it was saved.
If saving fails, report the failure explicitly.

## Documentation authority and current project state

The repository contains the .NET 10 solution with eight production projects and
three test projects. Phase 1 core implementation (domain, deterministic 1D
heuristic, PostgreSQL 18 durable jobs/usage/worker/recovery, `/api/v1` API,
portable settings JSON v1, Carbon Blazor UI with live preview, SkiaSharp PDF cut
sheets, single-host Docker Compose packaging, and standalone WASM/GitHub Pages
edition) is merged on `develop` and accepted on `2026-12-28` (`#37` / `TA-035`).
The bounded optimizer and standalone browser workflow remain distinct from
hosted job processing. Recheck the checkout before making claims
about capabilities; update this statement as later work is accepted.

| Document | Responsibility |
| --- | --- |
| [Developer setup and verification](docs/development.md) | Pinned SDK, verified restore/build/test commands, and project registration ownership. |
| [Architecture decisions and roadmap](docs/architecture-decisions-and-roadmap.md) | Authoritative approved scope, architecture, lifecycle, usage policy, and delivery gates. |
| [Phase 1 implementation plan](docs/phase-1-implementation-plan.md) | Work packages, direct prerequisites, execution gates, and handoff evidence. |
| [Repository branch and review policy](docs/repository-branch-and-review-policy.md) | Long-lived branches, per-issue branch naming and merge flow, and pull-request review expectations. |
| [1D cutting logic](docs/1d-cutting-logic.md) | Exact feasibility/accounting rules, configuration illustration, and worked examples. |
| [UI design and settings preview](docs/ui-design-and-settings-preview.md) | Carbon references, configuration-screen behavior, accessibility, and UI acceptance criteria. |
| [Ticket planning and scope grouping](docs/ticket-planning-and-grouping.md) | Reusable scope definitions, labels, ticket structure, dependency and parallel-work conventions for future planning. |
| [Ticket assumptions register](docs/ticket-assumptions-register.md) | Central human-readable ticket assumptions, actual issue references, status, impact, and approval/verification evidence. |
| [Portable settings JSON contract](docs/portable-settings-contract.md) | Approved `schemaVersion: 1` strict JSON file format and golden validation cases (`TA-020`). |
| [Limits and business impact](docs/limits-and-business-impact.md) | Configurable `OptimizationLimits` operational ceilings vs. fixed physical/text contracts. |
| [Capacity and stopping report](docs/capacity-and-stopping-report.md) | Reproducible full-cap workload measurements and invariant-only CI policy (`TA-033`). |
| [Deployment and recovery runbook](docs/deployment-and-recovery.md) | Restricted single-host Compose topology, secret injection, migrations, health probes, and backup/restore (`TA-034`). |
| [Phase 1 acceptance matrix](docs/phase-1-acceptance-matrix.md) | Requirement-to-artifact/test evidence matrix, CI/local runs, and residual limitations (`TA-035`). |
| [Phase 1 handoff](docs/phase-1-handoff.md) | Phase 1 completion summary, operational readiness, and approved `AGENTS.md` sync record. |
| [Session records](docs/sessions/) | Structured conversation/handoff context; not authority to override approved specifications. Ignore while studying, planning, implementing, or reviewing code and PRs unless explicitly instructed by the user. |
| [Save-session skill](.github/skills/save-session/SKILL.md) | Shared procedure for automatic task/handoff saves and the `/save-session` command. |
| [Initial consolidated brief](docs/20261024-Initial%20project%20brief%20consolidation%20with%20gemini.md) | Historical background only; conflicting examples and phase assignments are superseded. |
| [Initial ideas](saveit-initial%20ideas%20draft.txt) | Early product exploration, not authority to expand the agreed scope. |

This guide summarizes the approved requirements; the detailed specifications
provide their full contracts and examples. If these sources drift or conflict,
surface the discrepancy and obtain a decision instead of guessing.
Documentation snippets do not establish that the illustrated code or schema
exists. In particular, do not revive the initial brief's `finally`-only usage
tracking or environment-boolean database selection.

## Ticket planning and scope grouping

Follow [Ticket planning and scope grouping](docs/ticket-planning-and-grouping.md)
when planning, creating, grouping, or reviewing GitHub issues.

Each ticket needs one explicit primary scope, secondary labels for genuinely
affected areas, a bounded testable deliverable, execution chunks, acceptance
criteria, and AI-review considerations. Use the guide's stable `scope:*` taxonomy
instead of inventing overlapping labels.

Every ticket must link its entries in the
[Ticket assumptions register](docs/ticket-assumptions-register.md), or explicitly
state that none were identified. Add assumptions as they are discovered, and
replace pending plan references with real issue links after creation. Reviewers
must check that no deliverable relies on an unresolved or invalid assumption.

Keep scope grouping separate from dependency order. Declare concrete blockers,
verify prerequisite artifacts are available, and identify shared-file collision
owners before scheduling parallel agents. Keep unresolved design choices within
the affected ticket and obtain approval before implementation; do not use them
to stall unrelated backlog planning.

Update ticket statuses on the [GitHub Project board](https://github.com/users/AhmedAbdElbary/projects/4/views/1) upon explicit user request. Inspect the board's current `Status` field options before updating, and do not modify live board statuses without user direction.

## Ticket branches and code style

Start new feature and bug-fix ticket branches from `develop`, including agent
sessions and worktrees. Select that base explicitly rather than inheriting
`main` as the repository or tool default. Hotfix branches still start from
`main`. Follow the
[repository branch and review policy](docs/repository-branch-and-review-policy.md)
for branch naming, merge flow, and review requirements.

Use explicit curly-braced block bodies (`{ ... }`) for methods and functions,
even when the body contains a single statement. In C#, use block-bodied methods
instead of expression-bodied `=>` methods. Apply this style to production code,
tests, and documentation examples.

## Product scope and stack

Phase 1 is a trusted internal, single-owner 1D cutting-stock application.
It includes a deterministic heuristic, durable background jobs and polling,
audited usage, portable settings, saved-result PDF cut sheets, a minimal Web UI
with a live settings preview, and domain/integration coverage.

Use C# / .NET 10, Clean Architecture and DDD, EF Core, PostgreSQL 18 for local
development, tests, production, and CI, and a dedicated Blazor Web project. All
hosted optimization runs on the server. PostgreSQL 18 is the only supported database;
do not add SQLite or another provider.

TA-040 (#63) permits a separate static browser edition. Run the same
Application optimizer cooperatively in memory without backend, durable jobs,
usage or database dependencies. Use browser print only for validated local
plans; never present these as saved server results. Only the portable settings
JSON adapter source may be linked into WASM, not the Infrastructure assembly.

Retain these eight production projects and three test projects:

| Project | Boundary |
| --- | --- |
| `CuttingOptimizer.Domain` | Entities, value objects, invariants, dimension-specific problem/result models; no EF Core, Web, or infrastructure dependencies. |
| `CuttingOptimizer.Application` | Use cases and optimizer, persistence, configuration, and reporting interfaces; depends on Domain. |
| `CuttingOptimizer.Persistence` | EF Core, mappings, provider-specific migrations, and persistence implementations. |
| `CuttingOptimizer.Infrastructure` | External adapters, settings serialization, PDF rendering, and operational diagnostics. |
| `CuttingOptimizer.Web` | Blazor UI, API entry points, worker hosting, and composition root. |
| `CuttingOptimizer.Ui` | Shared browser-safe Carbon components and assets. |
| `CuttingOptimizer.Web.Wasm` | Standalone browser composition, local workspace and print. |
| `CuttingOptimizer.Shared` | External contracts/DTOs only; not a general-purpose utilities project or a dependency that couples Domain to transport. |
| `CuttingOptimizer.UnitTests` | Domain invariants, heuristic behavior, and hand-worked examples. |
| `CuttingOptimizer.IntegrationTests` | API, persistence, jobs, and cross-component behavior. |
| `CuttingOptimizer.ArchitectureTests` | Project-graph, compiled layer-dependency, and system-design boundary enforcement. |

The approved project-reference matrix is exact:

| Project | Direct project references |
| --- | --- |
| `CuttingOptimizer.Domain` | None |
| `CuttingOptimizer.Application` | `CuttingOptimizer.Domain` |
| `CuttingOptimizer.Persistence` | `CuttingOptimizer.Application`, `CuttingOptimizer.Domain` |
| `CuttingOptimizer.Infrastructure` | `CuttingOptimizer.Application`, `CuttingOptimizer.Domain` |
| `CuttingOptimizer.Web` | `CuttingOptimizer.Application`, `CuttingOptimizer.Persistence`, `CuttingOptimizer.Infrastructure`, `CuttingOptimizer.Shared`, `CuttingOptimizer.Ui` |
| `CuttingOptimizer.Ui` | `CuttingOptimizer.Application`, `CuttingOptimizer.Domain` |
| `CuttingOptimizer.Web.Wasm` | `CuttingOptimizer.Ui`, `CuttingOptimizer.Application`, `CuttingOptimizer.Domain` |
| `CuttingOptimizer.Shared` | None |
| `CuttingOptimizer.UnitTests` | `CuttingOptimizer.Domain`, `CuttingOptimizer.Application` |
| `CuttingOptimizer.IntegrationTests` | `CuttingOptimizer.Web`, `CuttingOptimizer.Persistence`, `CuttingOptimizer.Infrastructure`, `CuttingOptimizer.Shared` |
| `CuttingOptimizer.ArchitectureTests` | All eight production projects |

Adapters implement Application interfaces; Web composes them. Keep optimizer
interfaces small with dimension-specific input/results. Preserve extension
boundaries for future supply policies, solvers, serializers, and renderers.
Do not build speculative universal geometry models, 2D/3D solvers, or unused
frameworks in the name of SOLID.

## Architecture test maintenance

Every agent must check whether a change affects project membership, dependencies,
layer ownership or a cross-layer contract. Follow the [architecture rules](docs/architecture-decisions-and-roadmap.md#7-architecture-and-project-boundaries)
and [verification guide](docs/development.md#architecture-tests).

- Preserve TA-003. If implementation and policy disagree, report the conflict
  and obtain approval before changing the boundary. Never weaken a test, skip
  a target or add a reference just to make a change pass.
- For an approved boundary change, update the affected architecture assertions,
  this guide (with confirmation), specifications and verification instructions
  in the same change. For a new enforceable rule, include a failing example
  and demonstrate that the corrected implementation passes.
- Implementers run the affected checks and report rule, test, result and gaps.
  Reviewers verify that evidence against the diff. Flag missing coverage rather
  than treating a planned check as implemented.

## 1D domain rules

- One compatible material/profile group and one standard stock length per job,
  with unlimited stock supply. Multiple lengths, limited supply, and cross-job
  remnant inventory are not Phase 1 features.
- Use exact scaled integer lengths: 1,600 internal values equal 1 mm, and the
  individual `Length` range is 0–10 km. Inputs declare units. Reject unsupported
  precision, numeric overflow, out-of-range values, and invalid quantities
  instead of rounding.
- `Length.InternalValue` is the stored physical value; `Length.DisplayUnit` is
  presentation metadata and does not affect equality. `LengthUnit` derives from
  `MeasurementUnit`, whose shared metadata is a name and symbol. Do not add
  area/volume value models or unit types as part of this length contract.
- Deduct independent start/end trim allowances before allocating pieces.
  Each defaults to zero and already includes its trimming kerf.
- Blade width is configurable and may be zero. Apply the chosen accounting and
  boundary policy consistently in validation, optimization, preview evaluation,
  saved results, and reports.
- Actual-cut accounting charges no additional cut/kerf when a piece exactly
  matches the remaining usable length.
- For a non-exact actual cut, default `RequireFullKerf` requires enough stock for
  the piece plus the full blade width.
- Optional `AllowPartialKerfAtStockEnd` permits blade overhang and charges only
  stock material actually removed at that boundary. The blade width itself does
  not change. This policy applies only to actual-cut accounting.
- Conservative accounting always requires piece length plus full kerf to fit
  within the remaining usable length. With positive kerf, a piece equal to the
  entire remainder is infeasible; only actual-cut accounting has the
  no-additional-cut exact-fit exemption. Reject conservative accounting combined
  with `AllowPartialKerfAtStockEnd`; never ignore or silently reset that combination.
- A positive remainder at least as long as the configured minimum reusable
  length is reusable; a shorter positive remainder is scrap. Equality is
  reusable. Zero remainder is neither scrap nor a remnant inventory item.
- Every feasible plan fulfills the entire demand and all capacity, material,
  trimming, and kerf constraints. Never omit pieces or label an incomplete
  allocation as feasible.

For remaining usable length `R`, piece length `P`, and blade width `K`:

| Case | Required behavior |
| --- | --- |
| Actual-cut, `P == R` | Consume `P`, no additional kerf, remainder zero. |
| Actual-cut, non-exact, full-kerf policy | Require `P + K <= R`; consume `K` kerf. |
| Actual-cut, non-exact, partial-kerf policy | Require `P <= R`; consume `min(K, R - P)` kerf. |
| Conservative | Require `P + K <= R`; consume `K` kerf for every piece. |

For each used bar, preserve material balance:
`stock = start trim + end trim + pieces + accounted kerf + final remainder`.
Discarded material is kerf plus trims plus scrap; report reusable remnants
separately. Read the logic specification before changing these rules.

## Objectives and solver guarantees

Support both ordered objectives: fewest bars then least discarded material
(the default), or least discarded material then fewest bars. Waste-first may
intentionally use more bars. These are heuristic goals, not global optimality
guarantees.

Completed plans must reproduce for the same normalized input, effective
settings, algorithm version, and deterministic search budget. Wall-clock
timeouts/cancellation can retain different feasible incumbents; timestamps,
IDs, and durations are not part of plan determinism.

Record algorithm/version, termination reason, and whether optimality was proven.
Successful execution or a deeper search is not proof of optimality.

## Configuration and historical data

- Export/import reusable settings through a separate versioned strict JSON file:
  units, stock defaults, kerf options/boundary policy, trims, remnant threshold,
  and solver preferences. Exclude job demand, results, and preview sample data.
- Put serialization/file-format handling behind an Application boundary; Domain
  and use cases must not depend on JSON-specific APIs.
- Validate versions, values, policy compatibility, and resource limits explicitly.
  Do not replace invalid settings with silent defaults.
- Persist each job's effective settings and versioned results. Later edits must
  not change historical interpretation or PDF output.
- Keep server configuration separate. Imported settings cannot change trusted
  ownership, database provider, or server resource ceilings.
- Keep explanatory comments in documentation/code, not exported JSON.
  Follow the approved [portable settings JSON v1 contract](docs/portable-settings-contract.md).

## Durable jobs, cancellation, and recovery

- Acknowledge submission only after durable acceptance; clients poll persisted
  status and retrieve saved results. An in-memory queue is not the source of truth.
- Pass trusted `OptimizationLimits` startup snapshots to hosted validators.
  Defaults are 1,000 rows, 10,000 expanded pieces, 1,000,000 evaluations and
  10 seconds per attempt. User budgets cannot exceed configured ceilings.
  Keep one active solver and a separate 5-second validation/finalization budget.
- Use cooperative deadlines with checks throughout search, including long loops.
  Stop starting new search work when the budget expires. Validation and durable
  finalization have a separate bounded budget. Do not claim hard termination of
  an uncooperative solver; process isolation is not currently included.
- Use durable claims/leases and verify ownership/fencing on commit. A stale
  worker must not commit after another attempt takes ownership.
- Atomically check accepted cancellation and valid ownership when claiming an
  attempt, including retries, and when committing computation start. Order
  cancellation and initial start by their durable commits: cancellation first
  prevents computation start and initial usage eligibility; start first preserves
  eligibility if cancellation follows. Do not start a retry after cancellation.
- Retry transient infrastructure failures/process crashes within bounded budgets.
  Keep the logical job ID and audit separate attempts. Do not automatically retry
  validation errors or deterministic solver failures.
- Distinguish cancellation, timeout, and failure. Durably accepted cancellation
  beats success until the terminal result transaction commits; check cancellation
  and ownership atomically with that write. Later cancellation cannot rewrite a
  committed terminal outcome.
- Retain a plan after cancellation/timeout only if it fulfills all demand and
  passes validation. Preserve interrupted status and make no optimality claim.
- The first durably recorded interruption wins between cancellation and timeout.
  Use increasing fences and durable compare-and-swap claims; exact SQL remains
  implemented in `CuttingOptimizer.Persistence` (`TA-016`).

## Authoritative usage and billing boundary

Usage durability is required in Phase 1; pricing, payments, and invoicing are not.

- The committed computation-start record is the official usage-eligibility
  boundary. Persist it before invoking the optimizer; if persistence fails, do
  not begin unmetered computation.
- A job is eligible after that commit even if it fails, is cancelled, times out,
  or crashes before solver invocation. Jobs rejected/cancelled before the
  boundary are not eligible. Eligibility is not a claim that execution occurred.
- Preserve one eligible logical-job record across retries and separate attempt
  audits. Reconcile interrupted attempts and preserve unknown execution evidence
  or duration honestly; never invent exact measurements after a crash.
- For every terminal outcome (success, failure, cancellation, or timeout), commit
  terminal job state, any applicable attempt closure, the corresponding usage
  update, and any retained validated plan in one database transaction. A job
  cancelled before start remains ineligible; do not fabricate an attempt closure
  when no attempt exists.
- Expose a terminal outcome/retained plan only after that transaction commits.
  If it fails, leave the job recoverable and surface the persistence failure;
  do not present partial writes as durable finalization.
- Use idempotency keys to prevent duplicate jobs/usage; reject reuse of a key
  with different input rather than returning an unrelated result.
- Record algorithm/version, expanded item count, duration, outcome, trusted
  ownership, and attempts. Client input cannot supply trusted billing attribution.
- Operational diagnostics are not authoritative usage records. Diagnostic errors
  must not mask the original solver error.

## Persistence and PDF reports

Use PostgreSQL 18 for local development, tests, and deployment. Keep its
migrations in `CuttingOptimizer.Persistence` and exercise them in integration
coverage. Do not add a second database provider or provider-selection branch.
Tests must use PostgreSQL 18 rather than an in-memory or SQLite substitute.

Render PDFs through a reporting interface from persisted versioned results and
their effective settings, without rerunning optimization. Show cutting patterns,
stock usage, kerf mode/boundary policy, actual accounted loss, trims, scrap,
reusable remnants, and termination/optimality metadata. Use SkiaSharp; verify
the selected versions, Linux assets, bundled font license and glyph coverage.
Expose retained interrupted plans in the API, UI, and reports only after their
atomic finalization commits, preserving cancellation/timeout status.

## Carbon UI and indicative settings preview

Use [Carbon Design System](https://www.carbondesignsystem.com/) for all Web UI.
Follow its stable components, tokens, typography, spacing, grid, forms, states,
icons, and accessibility guidance, not an unrelated visual system.

Official references:

- [Components](https://www.carbondesignsystem.com/building-blocks/core/components/overview/components).
- [Form guidelines](https://www.carbondesignsystem.com/building-blocks/core/components/form/guidelines).
- [2x Grid](https://www.carbondesignsystem.com/building-blocks/foundations/2x-grid/overview).
- [Accessibility](https://www.carbondesignsystem.com/building-blocks/foundations/accessibility/overview).

Use native interactive-server Blazor/HTML controls with official Carbon styles,
tokens/icons and locally bundled Sass. Verify compatibility, licenses and
accessibility; do not replace Blazor with React.

The configuration screen requires one shared live annotated 1D stock-bar preview:

- On field focus or change, highlight affected regions and explain that setting's
  effect. Every setting needs feedback, including non-geometric settings.
- Show stock/usable length, pieces, separating cuts, configured blade width,
  accounted kerf, start/end trims, scrap/remnants, exact fits, blade overhang,
  and infeasible states.
- Unit changes preserve physical lengths. Threshold changes show classification.
  Objective/search settings use explanations or labeled worked comparisons,
  not invented geometric effects or claims of a newly computed optimum.
- Clearly label sample demand and example values. Do not confuse samples with
  job inputs, production defaults, or actual optimization results.
- Use the same Application preview evaluator on the server for hosted mode
  and locally for standalone WASM. Never implement a second rule engine.
- Preview evaluation must not invoke the optimizer, create optimization jobs,
  or create usage eligibility. Keep sample evaluation bounded.
- Update without a settings save/job submission. Match asynchronous responses
  to the current input revision so stale responses cannot overwrite new input.
- Display invalid settings and evaluation failures explicitly. Never show silent
  defaults as a valid current preview. Any previous valid diagram shown during
  an error must be labeled stale.
- Provide persistent labels/helper text, keyboard-equivalent feedback, a text
  summary, and non-color cues. Preserve focus and identify any enlarged detail
  as not to scale.

Read the full UI specification for the setting-by-setting behavior and acceptance
criteria before implementing this screen.

## Verification and delivery order

Use domain-invariant tests, hand-worked examples, and integration tests.
Do not introduce an exhaustive reference solver, even as test-only tooling.
Distinguish feasibility requirements from heuristic quality expectations.

Coverage must include exact demand/material/capacity, both kerf modes and boundary
policies, zero kerf, exact/near fits, trims, precision/overflow, incompatible
settings, remnant boundaries, objective priorities, and completed-plan
reproducibility. Also cover:

- Configuration round trips/version errors, durable acceptance, and polling.
- Cancellation before/after computation-start commit, cancellation-versus-success
  ordering at terminal commit, cancellation blocking retry claims, and timeouts.
- Idempotency, single-job eligibility across attempts, and a crash immediately
  after durable start but before optimizer invocation.
- Claims, retries, crash recovery, and rejection of stale-worker commits.
- Atomic state/attempt/usage/retained-plan finalization for every terminal outcome,
  including persistence failure and crash paths.
- PostgreSQL 18 behavior and migrations, saved-result PDFs, and accessible
  preview/job separation.

Exercise both durable orderings of cancellation versus timeout. Preserve the
winning reason separately from any raw solver stop.

Deliver Phase 1 through the roadmap's dependency-ordered acceptance gates:

1. Domain contracts, effective settings, and worked examples.
2. Deterministic heuristic with truthful metadata and bounded search.
3. Durable jobs/results, attempts, usage, claims, recovery, and provider coverage.
4. Submission/idempotency, polling, results, and cancellation API.
5. Versioned portable configuration with explicit validation.
6. Carbon-based internal UI/settings preview and saved-result PDF reports.

Resolve each gate's design questions before implementing dependent behavior.
Exercise failure paths and production-provider behavior within the relevant
gate, not as deferred cleanup. Use actual repository tooling when it exists;
do not invent build/test commands or claim checks were run when they were not.

## Open decisions and future scope

All Phase 1 scoped design decisions are settled and recorded in the
[Ticket assumptions register](docs/ticket-assumptions-register.md) (`TA-003`
through `TA-040`). Phase 1 acceptance, residual limitations, and this guide
synchronization were approved by the user on `2026-12-28` (`#37` / `TA-035`,
`QD-052`). Post-Phase 1 items intentionally deferred:

- Multi-script PDF fallback fonts and HarfBuzz shaping beyond IBM Plex Sans
  Extended Latin, Cyrillic, and Greek (`TA-029` Option A / `QD-051`).
- Linux `ubuntu-24.04` execution of `Category=Capacity` benchmarks (`TA-033`).
- Optional digest/patch pinning of `mcr.microsoft.com/dotnet/aspnet:10.0` in
  `Dockerfile`.

Use the [approved baseline](docs/phase-1-implementation-plan.md#approved-product-and-technical-baseline)
for the settled heuristic, limits, retry schedule, retention and API fields.
Apply the [batch gates](docs/phase-1-implementation-plan.md#parallel-execution-and-collision-control)
as well as direct ticket prerequisites.

Bring each required choice to the user with evidence and a recommendation before
implementing it. Do not reopen already approved requirements without a reason.

Phase 1 must remain restricted to trusted internal deployment. Single-owner
attribution is not authentication/authorization. Public authentication, trusted
user ownership, endpoint ownership checks, account lifecycle, and isolation tests
are Phase 2 prerequisites for public launch, not optional post-launch work.

Exact/deeper solvers and commercial pricing/tiering/payments belong to Phase 3.
Multi-tenancy, organizations/team roles, enterprise invoicing, 2D/3D, CAD/BIM
integrations, and value-engineering workflows belong to Phase 4. Do not silently
move these into Phase 1 or defer agreed Phase 1 features.
