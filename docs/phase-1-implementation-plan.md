# Phase 1 implementation plan and agent work packages

> **Status (`2026-12-28`):** **Phase 1 complete and accepted.** All Phase 1
> work packages (`P1-00`–`P1-36`, `#61`, `#63`, `#86`, `#101`, and acceptance
> `#37` / `TA-035`) are implemented, merged on `develop` (`a5783df`), and
> accepted by the user. See the [Phase 1 acceptance matrix](phase-1-acceptance-matrix.md)
> and [Phase 1 handoff](phase-1-handoff.md) for verified evidence and approved
> residual limitations. The planning baseline and package descriptions below are
> preserved as historical record.

Planning baseline: 2026-10-27, updated through the 2026-12-15 readiness review.
Start with [execution gates](#parallel-execution-and-collision-control).

The tracking issue has primary scope Documentation (`scope:docs`); it is an
index/coordination issue, not an additional implementation work package.

Use [Ticket planning and scope grouping](ticket-planning-and-grouping.md) for
classification and the [Ticket assumptions register](ticket-assumptions-register.md)
for every ticket's assumptions, status, evidence, and eventual GitHub issue link.
This revision incorporates the independent Opus 5.5 and Argon plan reviews.

## Authority, publication, and readiness

The latest user-directed database decision is **PostgreSQL for local development,
tests, and deployment**. It supersedes earlier SQLite/dual-provider requirements.
Reusable settings are **files only**, not a database settings-profile feature.
The portable JSON schema remains deliberately deferred.

The user subsequently authorized merging the current planning branch into
`develop` and pushing it. The initial source publication is available in
[merge 41da746](https://github.com/AhmedAbdElbary/saveIt/commit/41da746a301b5664701696518b4e71cdcc7e0e98).
Earlier skipped publication permission was not approval; this later explicit
instruction supplied the authorization for this merge/push.

P1-00 is closed baseline history. On `develop` at `e289f7b`, P1-01 through
P1-04 are integrated: solution/CI (`408785d`), lengths (`8583399`), settings,
demand and limits (`5b1e4f2`), and cutting accounting (`2a7c2df`).
P1-05 is next. P1-11, P1-19 and P1-22 have no open direct blockers but only
investigation may precede the shared handoff. P1-19 is a decision, not code.
Recheck [develop](https://github.com/AhmedAbdElbary/saveIt/tree/develop) before
dispatch. Use the current register and tracker, not historical snapshots.

Each ticket is independently understandable **after its prerequisites are
integrated**, not necessarily executable from the current `main`. Closing a
dependency issue is not enough: verify its accepted artifacts and relevant
commits are available in the execution branch. Do not copy a sibling's unfinished
work or silently invent its interface.

Remaining design choices belong to the relevant ticket, as the user requested.
Investigate facts first, present consequential choices with a recommendation,
and obtain approval before depending on an unresolved assumption. Do not make
the whole backlog wait for unrelated decisions. Portable schema approval is
the explicit P1-19 gate.

## Common execution contract for every ticket

Read this baseline, the ticket's prerequisites and context pack, and the current
`AGENTS.md` if available. Limit exploration to the named scope and direct
interfaces. One ticket delivers one reviewable capability, not an entire layer.

Every implementation ticket has three bounded chunks:

1. Establish entry conditions, inspect the named interfaces, and resolve that
   ticket's material open choices with the user. Record the approved contract.
2. Implement the named deliverable with its focused tests; wire only the
   explicitly named boundary. Preserve other agents' changes.
3. Run the smallest relevant checks, review acceptance criteria, update directly
   related documentation with required confirmation, and save a handoff summary.

Stop and report a dependency/contract mismatch, missing approval, or scope
expansion rather than refactoring unrelated projects. Do not implement successor
tickets, create placeholder success paths, swallow persistence failures, or
claim a test ran when it did not. A reviewer needs exact commands/results,
changed public contracts, limitations, and a criterion-by-criterion evidence map.

Keep technical evidence in the ticket/PR handoff. Save only sanitized prompts
and agent questions with answers under `docs/sessions/` at completion/visible handoff or `/save-session`,
using `YYYYMMDDTHHMMSSZ-NNN-harness-slug-subject-slug.md`, UTC save time, and the
next checkout-local daily sequence. Preserve pending approvals; never store
credentials or unnecessary personal data. A save is not itself another task.

## Approved product and technical baseline

- Internal, trusted, single-owner 1D application. No public ingress or client-
  controlled ownership. Public authentication/authorization remains Phase 2.
- C#/.NET 10, Clean Architecture/DDD, EF Core, PostgreSQL 18 everywhere,
  server-side optimization, and Blazor interactive-server UI.
- Six production projects: `CuttingOptimizer.Domain`, `.Application`,
  `.Persistence`, `.Infrastructure`, `.Web`, `.Shared`; three test projects:
  `.UnitTests`, `.IntegrationTests`, `.ArchitectureTests`. Shared contains external contracts only.
  Application depends on Domain; Web composes adapters. No universal geometry
  model, extra production migration project, or 2D/3D implementation.
- xUnit with built-in assertions, ASP.NET Core integration hosting, PostgreSQL
  18 Testcontainers, Playwright Chromium and automated accessibility checks.
  CI uses Linux/GitHub Actions. Pin compatible stable dependencies and lockfiles;
  verify exact versions during the owning ticket, not from stale examples.
- One compatible material/profile group, one unlimited stock length per job.
  Lengths use checked signed 64-bit `InternalValue`s: 1,600 values per mm, up to
  10 km per individual value. Support exact on-grid mm/cm/m input/conversion;
  no imperial units or silent rounding. Display units are presentation metadata.
- Users must explicitly supply units, stock length, blade width, kerf mode, and
  minimum reusable remnant length. Approved defaults only: zero start/end trims,
  `RequireFullKerf`, and stock-first objective. Zero kerf/threshold are valid.
- Pre-acceptance validation rejects known input errors, incompatible settings,
  capacity/precision violations, and pieces that cannot fit a fresh usable bar.
  Never expand quantities before validating the expanded-count ceiling.
- Configurable operational ceilings default to 1,000 demand rows, 10,000 expanded
  pieces, 1,000,000 candidate evaluations and 10 seconds per attempt. Trusted
  server configuration can raise or lower these four controls; user budgets
  cannot exceed the configured ceilings. See [limits and business impact](limits-and-business-impact.md)
  and [the #6 approval](ticket-assumptions-register.md#operational-limit-configuration-approval-for-p1-03--6).
  The individual length maximum remains fixed at 10,000,000 mm.
- Other planned controls remain unchanged: 1 MiB request/imported configuration,
  one active solver, and a separate 5-second validation/finalization budget.
  These are starting safety limits, not proven throughput; benchmark them.
  This P1-03 update implements configuration for only the four controls above,
  not these future worker/request/import controls.
- At most three attempts total; retry delays 1 second then 5 seconds. Retry
  infrastructure failures/crashes only, not validation or deterministic solver
  failures. Host shutdown is infrastructure interruption, not user cancellation.
- One Web/worker replica. Durable compare-and-swap claims, increasing fencing
  tokens, 30-second leases renewed every 5 seconds, 1-second worker poll, UTC
  DateTime timestamps, and application-managed concurrency fields.
- Keep one logical eligibility event plus expanded-piece count, known per-
  attempt durations, algorithm/version, effective limits, outcomes, and trusted
  owner attribution. Unknown crash intervals stay unknown. No automatic deletion
  of jobs/results/usage/attempts; no pricing, charges, quotas, payments or invoices.

### Domain acceptance fixtures

For original stock `S`, start/end trims `Ts/Te`, usable stock is
`U = S - Ts - Te`; require combined trims not to exceed stock and positive usable
length for positive demand. Trim allowances already include trimming kerf.

For remainder `R`, next piece `P`, and blade width `K`:

| Mode/policy | Rule |
| --- | --- |
| Actual-cut, exact `P == R` | No extra separating cut/kerf; remainder zero. |
| Actual-cut, non-exact, RequireFullKerf | Require `P + K <= R`; consume `K`. |
| Actual-cut, non-exact, AllowPartialKerfAtStockEnd | Require `P <= R`; consume `min(K, R - P)`; permit blade overhang. |
| ConservativePerPiece | Always require `P + K <= R`; consume full `K`. Partial-boundary policy is invalid. |

Reject `P > R`. With positive conservative kerf, `P == R` is infeasible.
Positive remainder `>=` the reusable threshold is reusable; a shorter positive
remainder is scrap; zero is neither. Preserve:
`stock = trims + pieces + accounted kerf + remainder`.
Discarded material is trims + kerf + scrap, not reusable remnants.

Required fixtures, expressed in mm:

- `R=100,K=3`: actual/full accepts 100 with zero kerf and 97 with 3 kerf,
  rejects 99; actual/partial accepts 99 with 1 kerf; conservative accepts 97
  but rejects 99 and 100. Conservative/partial rejects configuration.
- Actual/full `100; [48,49]; K=3` consumes 97 pieces + 3 kerf.
- `S=120,Ts=5,Te=5; [50,54]; K=3` consumes 104 pieces + 6 kerf + 10 trims.
- `S=100,K=0,trims=0,threshold=10; [60,35]`: one bar discards 5;
  two bars discard zero with 40/65 reusable remnants. Stock-first ranks the first
  candidate higher; waste-first ranks the second higher.
- Exact representation: `1 mm = 1,600`, `1 cm = 16,000`, `1 m = 1,600,000`
  internal values; reject off-grid `0.001 mm`. Test overflow and combined trims
  above stock.

### Heuristic contract

Use a one-piece-per-bar feasible seed, a stable best-fit-decreasing seed, and
bounded improving relocation/split moves. Pieces sort by descending length,
ordinal line ID, then instance index; bar ties use creation order. Candidate
plans must be fully validated and improve the selected lexicographic score
strictly. Stock-first compares `(bars,discarded)`; waste-first reverses it.
Count all candidate evaluations against the deterministic budget.

P1-05 owns raw solver stops: `Completed`, `WorkBudgetExhausted`, `Cancelled`,
`TimedOut`, `Failed`. Leave raw evidence absent when not reported. P1-09 owns
durable outcomes, effective execution limits and attempt evidence; P1-14 keeps
both the committed winner and the raw stop. P1-08 maps them to external DTOs.
P1-07 owns the precise deterministic move enumeration/checkpoint schedule and
obtains approval within its scope before implementation. This is not permission
to add an exact solver. No exhaustive reference solver, even in tests.
Completed plans reproduce for identical normalized inputs/settings/version/work
budget. Interrupted incumbents, IDs/timestamps, and durations are not covered.

Work-budget exhaustion with a complete validated plan is `Succeeded` with
`WorkBudgetExhausted` and no optimality claim; without a plan it is `Failed`
with that reason and no automatic retry. Wall-clock timeout/cancellation keep
their interrupted statuses even when a plan is retained.

### Durable lifecycle and usage contract

The initial computation-start commit is the eligibility boundary, including a
crash before optimizer invocation. If start evidence cannot persist, do not
invoke the optimizer. Cancellation/start follow durable-commit ordering, with
atomic cancellation/ownership checks at initial claim, retry, and start.
Cancellation first prevents initial eligibility and start; start first preserves
eligibility. A later accepted cancellation blocks further retries.

For cancellation versus timeout, the first durably recorded interruption wins.
Cancellation beats success until terminal commit. A later request cannot rewrite
a terminal result. Fencing prevents stale attempts committing over new owners.

Eligibility depends on whether the initial start committed, not on `Queued`,
`Running`, or attempt count. A queued retry can already be eligible; a claimed
but unstarted attempt can still be ineligible. Cancellation/recovery must finalize
the winning interruption when no live attempt lease remains, without requiring
a new solver attempt that cancellation itself prohibits.

Every terminal outcome atomically commits state, applicable attempt closure,
usage update, and any retained validated plan. Expose terminal outcomes/plans only
after commit. Failed finalization remains recoverable and surfaces the failure.
Do not fabricate attempts or durations. Partial allocations are never feasible.
Close existing claimed-but-unstarted attempts honestly; do not assume pre-start
means no attempt record exists. Stamp the committed status/winning reason on the
retained snapshot while preserving any different raw solver stop evidence.

### Frozen API boundary

Use `/api/v1`:

- `POST /jobs`: required `Idempotency-Key`; 202 + Location after durable acceptance.
  Identical replay returns the existing job; a different request under the same
  key is 409. Replay uses original accepted settings, not new server defaults.
- `GET /jobs`: bounded paging. P1-08 specifies and obtains approval for cursor,
  page defaults/caps, and exact envelopes in its own scope.
- `GET /jobs/{id}`: persisted status.
- `GET /jobs/{id}/result` and `/report.pdf`: 409 while unfinished, 404 for a
  terminal job without a retained plan.
- `POST /jobs/{id}/cancel`: idempotent, no terminal rewrite.
- `GET /jobs/{id}/usage`: internal authoritative audit.
- `POST /preview`: bounded illustrative domain evaluation, no optimizer/jobs/usage.

States: `Queued`, `Running`, `Succeeded`, `Failed`, `Cancelled`, `TimedOut`.
Use Problem Details with stable machine codes and field errors: 400 validation,
413 payload size, 409 conflicts, 503 persistence unavailability. Never leak
stack traces or claim acceptance/finalization when the transaction failed.

Requests have `schemaVersion=1`, `unit`, `material`, `profile`, `settings`,
and `demand`. Entered lengths are exact decimal strings. Settings fields:
`stockLength`, `bladeWidth`, `kerfAccountingMode` (`ActualCut`/
`ConservativePerPiece`), `actualCutBoundaryPolicy`, `startTrim`, `endTrim`,
`minReusableRemnant`, `objective` (`BarsThenWaste`/`WasteThenBars`), and optional
`requestedLimits`. Demand rows have unique ordinal `lineId`, `length`, `quantity`.
Line IDs are at most 64 characters, material/profile identifiers at most 128.
Job IDs are UUIDs. Reject duplicate/unknown fields and invalid identifiers.

Normalize equivalent numeric spellings and demand row order for idempotency;
include display-unit choice and explicitly requested limits. Do not recompute
a replay's identity against newly applied server defaults.

Results contain `schemaVersion`, `jobId`, committed terminal `status`,
algorithm/version, the winning durable `terminationReason`, separate raw
`solverTerminationReason` when available,
`optimalityProven=false`, immutable `effectiveSettings`/`effectiveLimits`,
canonical demand, bars with per-piece allocation/cuts/kerf, classified remainders,
and material totals. P1-08 freezes remaining field/envelope details with approval.
API schema approval does not decide the portable configuration file schema.

### Settings, UI, reports, and deployment

Reusable settings live in import/export files only. The UI holds an in-memory
draft; refresh need not preserve an unexported draft. Job snapshots still persist
in the database. No named profiles, settings-profile table, or browser persistence.
P1-19 resolves portable JSON version/field/migration policy with user approval.

Use native accessible Blazor/HTML controls with official `@carbon/styles`,
tokens/icons, and locally bundled Sass output, not React or an unapproved
component library. Reference https://www.carbondesignsystem.com/.
The minimal UI supports manual rows, import/export, illustrative settings preview,
submission/polling/cancel, saved results, and PDF download. CSV remains Phase 2.

The shared preview reacts to field focus/change, shows pieces/cuts/kerf/trims/
remnants and invalid states, and explains non-geometric objective/search settings.
Use server-side shared domain evaluation, not browser cutting rules or optimizer
calls. Sample demand is labeled and excluded from exports/jobs. Handle stale
responses, keyboard/focus, text alternatives, non-color cues, and explicit errors.

Use MIT-licensed SkiaSharp for vector PDF cut sheets behind a report interface,
with verified native Linux assets and an explicitly licensed bundled font.
Read persisted versioned results/settings; do not rerun optimization. Preserve
interrupted labels, blade width versus accounted kerf, patterns and material totals.

Deploy one Linux host via Docker Compose: Web/worker + PostgreSQL 18, host-loopback
app binding, no public DB port/ingress, access via SSH tunnel or an already-private
path. Bundle assets/fonts locally. Deliver artifacts/runbook, not host provisioning.

## Ticket catalog

Scopes name planned modules; they are not claims that files already exist.
All work packages inherit the common execution contract. Direct prerequisites
are recorded below and in the machine-readable graph; do not add dependencies
just because rows are adjacent.

### Scope-grouped index

Primary scope determines ownership, not execution order. Secondary scope labels
identify actual cross-boundary changes; direct dependencies, group gates and
scoped approvals together determine readiness.

| Primary scope | Label | Work packages |
| --- | --- | --- |
| Documentation | `scope:docs` | P1-00 |
| Build/CI | `scope:build` | P1-01 |
| Domain | `scope:domain` | P1-02, P1-03, P1-04, P1-05 |
| Logic | `scope:logic` | P1-06, P1-07, P1-21 |
| API/contracts | `scope:api` | P1-08, P1-17, P1-18, P1-35 |
| Jobs | `scope:jobs` | P1-09, P1-12, P1-15, P1-16 |
| Database | `scope:db` | P1-10, P1-13, P1-14, P1-36 |
| Configuration | `scope:configuration` | P1-19, P1-20 |
| UI | `scope:ui` | P1-22, P1-23, P1-24, P1-25, P1-26, P1-34, P1-38, P1-39 |
| Reporting | `scope:reporting` | P1-27, P1-28 |
| Tests/verification | `scope:tests` | P1-11, P1-29, P1-30, P1-31, P1-33 |
| Operations | `scope:ops` | P1-32 |
| Usage/audit (secondary) | `scope:usage` | P1-09, P1-10, P1-13, P1-14, P1-16, P1-17, P1-26, P1-30, P1-36 |
| Build/CI (secondary) | `scope:build` | P1-38 |
| Operations (secondary) | `scope:ops` | P1-38 |
| Reporting/Tests/Docs (secondary) | `scope:reporting`, `scope:tests`, `scope:docs` | P1-39 |

Use the grouping guide and assumption register for all 39 work packages,
including the three bounded integration tickets added after review (P1-34/35/36),
the additive post-integration GitHub Pages deliverable (P1-38), and the additive
Batch 2 follow-up closure package (P1-39).
Each live issue carries its primary/secondary scope, assumptions and direct
prerequisites. Package numbers are stable identifiers, not an execution sequence.

### P1-00 - Publish and synchronize the approved planning baseline

- Depends on: none. Closed publication baseline; verify later revisions separately.
- Deliverable/scope: confirmed, accessible revision of this plan, AGENTS.md,
  current architecture/logic/UI specs, and save-session workflow.
- Chunks: inventory local drafts and approval needs; obtain confirmation and
  synchronize every approved decision in this baseline; publish by the user-approved
  workflow and record exact source revision.
- Acceptance: downstream agents can read every referenced document; no live
  SQLite/two-provider or database-profile requirement survives; historical
  records are labeled historical; all settled units/limits/solver/lifecycle/API/
  Carbon/PDF/deployment choices replace stale "open" bullets; this plan, grouping
  guide and assumption register are in the authority index; no application code.
- Review: preserve history; approval of initial publication is not standing
  permission for later guide edits, pushes or merges.

### P1-01 - Scaffold the solution, dependency boundaries, and base CI

- Depends on: P1-00.
- Deliverable/scope: historical P1-01 scaffold count of six production/two test
  projects (the two-test-project count was later superseded by #61, which added
  `CuttingOptimizer.ArchitectureTests`), pinned .NET 10 toolchain, stable
  package management/lockfiles, architecture smoke tests, restore/build/
  unit-test Linux CI. Own solution/build/package baseline only.
- Chunks: scaffold/reference graph; add minimal executable tests and CI; verify
  documented commands on a clean checkout.
- Acceptance: restore/build/test succeeds; forbidden Domain/Shared dependencies
  fail a boundary test; no demo solver, auth, database profile, or fake services.
- Review: retain exactly the agreed project boundaries; no unneeded CQRS framework,
  floating versions, test skips, or duplicated package configuration.
- TA-003 fixes the reference matrix. Use the integrated scaffold and check
  compatibility of additional dependencies under TA-004 in the owning ticket.

### P1-02 - Implement exact metric length values and conversion

- Depends on: P1-01.
- Deliverable/scope: Domain length/unit value objects and exact parser/converter;
  UnitTests only. No JSON, EF, UI, solver, or default engineering values.
- Chunks: document parser grammar; implement checked conversion; boundary tests.
- Acceptance: mm/cm/m equivalence, 1,600 values/mm (0.000625 mm) grid, maximum
  length, signs/invalid syntax, overflow, and excessive precision are explicit.
  No binary-float math.
- Review: very long decimal inputs must not silently round into a valid value.
- TA-005 fixes the grammar and formatting. Reuse `LengthOperations`.

### P1-03 - Implement settings and structural demand validation

- Depends on: P1-02.
- Deliverable/scope: typed Domain/Application settings, demand rows, effective
  limits, structural validation errors; positive quantities, IDs, compatible
  group and caps. Fresh-bar cutting feasibility is supplied by P1-04.
- Chunks: define immutable typed contracts and shared text validators; validate
  structure before any expansion; boundary fixtures.
- Acceptance: required inputs/defaults, unique IDs, configured row/piece caps
  (defaults 1,000 rows/10,000 pieces),
  combined trims, and invalid conservative/partial policy are checked before
  expansion. Missing requested execution limits select configured ceilings
  (defaults 1,000,000 evaluations/10 seconds); explicit limits must be positive
  and no larger. Strict trusted configuration fails at startup if invalid;
  immutable snapshots change only after restart.
  Validation is pure and creates no accepted job or eligibility. Factory success
  is not a feasibility guarantee: P1-04 owns fresh-bar accounting and P1-12
  composes it with structural validation before durable acceptance (TA-015).
- Review: overflow-safe quantity summing, immutable snapshots, no invented stock/
  kerf/threshold defaults, no database settings profile.
- Approved text contract (TA-006): trim material/profile edges, preserve case
  and internal spacing, and allow valid Unicode names up to 128 scalar values
  after trimming. Line IDs use 1–64 ASCII `[A-Za-z0-9._-]` characters without
  trimming and ordinal case-sensitive uniqueness. Reject malformed UTF-16.
  Share required/scalar-limit checks in `TextValidator`, with `NameValidator`
  and `IdentifierValidator` variations. Public API error vocabulary remains
  outside this structural notification contract.

### P1-04 - Implement shared trim, kerf, and remnant accounting

- Depends on: P1-03.
- Deliverable/scope: pure Domain placement/accounting rules and UnitTests.
  This is the sole cutting-rule authority used by solver and preview.
- Chunks: implement placement rules; classify leftovers/material balance; fixtures.
- Acceptance: all domain acceptance fixtures above, zero kerf, exact/near fits,
  threshold equality/zero, trim sums, and a shared fresh-bar feasibility helper
  for submission preflight are covered.
- Review: actual blade width differs from material removed under partial policy;
  no extra trim kerf, negative remainder, or alternative UI/report implementation.
- Scoped decisions: none that change the approved formulas.

### P1-05 - Implement result models, full-plan validation, and objective scoring

- Depends on: P1-04.
- Deliverable/scope: Domain plans/allocations, immutable metadata/settings
  snapshots, solver termination vocabulary, full-demand validator and
  lexicographic scoring; UnitTests. Durable job-outcome envelopes belong to P1-09.
- Chunks: define model; validate balance/demand; rank supplied candidate fixtures.
- Acceptance: reject missing/duplicate pieces, wrong material, exceeded capacity,
  incorrect totals and incomplete feasible claims; rank the 60/35 candidates in
  opposite order for the two objectives.
- Review: tests distinguish ranking from solver-quality promises; no exhaustive
  solver, transport dependency, or assumed proof of optimality.
- Approved TA-007: immutable ordered used bars and placements keyed by ordinal
  line ID and zero-based instance index. Replay with `CuttingBar.EvaluatePlacement`;
  reject infeasible results as well as validation errors. Equal scores tie; the
  solver keeps the first in deterministic order. No Application dependency.

### P1-06 - Implement deterministic feasible solver seeds

- Depends on: P1-05.
- Deliverable/scope: small optimizer interface and in-house 1D seeds in
  Application; UnitTests (approved TA-008).
- Chunks: stable normalization; one-piece/bar and best-fit seeds; reproducibility.
- Acceptance: identical inputs produce identical completed seed plans; objective
  selection chooses the documented 60/35 tradeoff; every returned plan validates;
  expanded-piece identity survives allocations.
- Review: no optimizer execution in Domain entities or browser, arbitrary
  iteration order, or exact solver. Provide iteration/checkpoint seams for the
  P1-07 budget controller, which owns the complete work-budget policy.
- Seed accounting follows the counting rule approved in TA-009 (2026-12-22).

### P1-07 - Add bounded improving search and truthful termination metadata

- Depends on: P1-06.
- Deliverable/scope: deterministic relocation/split search, work counter,
  cooperative interruption, incumbent retention and metadata; focused UnitTests.
- Chunks: approve exact move/checkpoint order; implement bounded improvement;
  deterministic-budget and controlled-clock interruption tests.
- Acceptance: every accepted improvement is feasible and strictly improves the score;
  all evaluations count; no new work after interruption checkpoint; budget
  exhaustion/status rules match the baseline; no false optimality claim.
- Review: sorting/validation loops also observe interruption; no hidden randomness,
  exact solver, indefinite retry, or discarded complete incumbent.
- Approved TA-009 (2026-12-22): evaluation counting, move order, checkpoints and
  version ID. See the [contract and evidence](ticket-assumptions-register.md#ta-009-contract-and-approval-evidence).
  A stricter requested budget can expire before a complete seed; test no-plan
  failure without an exact solver.

### P1-08 - Freeze and implement API DTOs, mappings, and request fingerprints

- Depends on: P1-03, P1-05, P1-09.
- Deliverable/scope: Shared external contracts, Web mapping to/from Application
  contracts with IntegrationTests, normalized identity in Application (TA-003).
  No Application reference to Shared, HTTP routes, EF, or portable-file schema.
- Chunks: approve remaining envelope/error/paging details; implement DTOs/mapping;
  serialization and idempotency golden cases.
- Acceptance: approved field names/types/statuses, exact input, strict unknown/
  duplicate-property handling, ordinal identity, equivalent-number/row-order
  fingerprints, immutable result versions and effective limits are covered.
- Review: current server defaults cannot change a prior replay; transport DTOs
  must not make Domain depend on JSON/Shared. Map existing P1-09 lifecycle/read/
  evidence contracts; do not invent those models before their owner.
- Scoped decisions: exact envelopes, machine codes, paging defaults/caps, key
  constraints, and semantic normalization details; portable format remains open.

### P1-09 - Implement job/attempt/usage state contracts and persistence ports

- Depends on: P1-03, P1-05.
- Deliverable/scope: Application lifecycle entities/contracts and ports for
  acceptance, claims/start, cancellation, finalization, audit, and status/list/
  result/usage reads; state tests. Define these before P1-08 external mappings.
- Chunks: enumerate legal transitions; define transaction-shaped ports; test
  start/interruption/terminal semantics without EF.
- Acceptance: first-durable interruption wins; eligibility is distinct from
  actual invocation; all terminal outcomes require atomic state/attempt/usage/
  plan updates; no phantom attempt/duration. Explicitly model retry-pending and
  claimed-but-unstarted cases, initial-start evidence, and recoverable finalization
  failures. Lease-free pending interruptions converge without another solver claim.
- Review: ports express atomic operations, not a series of independently committed
  repository calls; terminal outcomes cannot be overwritten. Segregate acceptance,
  claim/start, finalization and query capabilities so parallel adapters compile
  without fake implementations of successors' methods.
- Scoped decisions: remaining state/evidence fields and failure reason vocabulary.

### P1-10 - Implement PostgreSQL schema, context, and migration stream

- Depends on: P1-09, P1-11.
- Deliverable/scope: Persistence PostgreSQL mappings/context, initial migrations,
  transaction/concurrency constraints, versioned saved-result/settings storage.
- Chunks: map frozen lifecycle contract; create/apply migration; constraint and
  round-trip tests using the real database fixture. Provide test-only persisted
  job/attempt builders so claim tests need not call the later submission adapter.
- Acceptance: fresh/repeated migration application, unique idempotency and
  logical eligibility constraints, UTC/null-duration round trips, immutable
  snapshots, fencing fields and atomic transaction support work on PostgreSQL 18.
- Review: no SQLite dependencies/provider branch, in-memory database substitute,
  mutable serialized historical results, or automatic destructive migration.
- Scoped decisions: relational/JSONB storage layout and indexes within approved
  contracts; record consequential choices for approval.

### P1-11 - Establish isolated PostgreSQL integration fixtures

- Depends on: P1-01.
- Deliverable/scope: IntegrationTests PostgreSQL 18 Testcontainers fixture,
  connection isolation/reset helpers, deterministic clock/fault-test seams,
  and documented local-development PostgreSQL startup/connection configuration.
- Chunks: start/stop real database; isolate tests/transactions; prove teardown
  and explicit failure when Docker is unavailable.
- Acceptance: parallel-safe isolated data, rollback behavior and clean teardown
  are executable on local Windows/Linux and Linux CI.
- Review: no production credentials, shared developer database mutation, broad
  process killing, SQLite stand-in, or silently skipped tests.
- Scoped decisions: fixture lifetimes and selected stable container package pin.

### P1-12 - Implement durable submission and idempotent acceptance

- Depends on: P1-04, P1-08, P1-10.
- Deliverable/scope: Application submission and Persistence acceptance transaction,
  not HTTP routes or solver invocation.
- Chunks: validate/normalize; atomically persist job/key/snapshot; concurrency tests.
- Acceptance: identical concurrent requests yield one job; changed input/key is
  conflict; known invalid input yields no job/usage; failure before commit exposes
  no acceptance; replay preserves original snapshot. Compose structural validation
  with P1-04 fresh-bar feasibility: actual/full 99 on 100 with 3 kerf and
  conservative 100 on 100 with 3 kerf reject before acceptance, with no job/eligibility.
- Review: unique constraint is authoritative, not read-then-insert alone; never
  enqueue/solve before commit or attribute ownership from request data.
- Scoped decisions: transaction conflict mapping, not new API semantics.

### P1-13 - Implement claims, leases, fencing, and metered start

- Depends on: P1-10.
- Deliverable/scope: Persistence atomic claim/renew/start operations plus
  PostgreSQL integration cases. No worker loop or generic distributed scheduler.
- Chunks: CAS ownership/fence; cancellation-aware start/evidence; contested races.
- Acceptance: one claim, 30-second lease/5-second renewal contract, stale fences
  rejected, cancellation-first blocks start/retry, start-first creates one
  eligibility event; start persistence failure produces no start authorization.
  Actual optimizer-invocation ordering is verified in P1-15.
- Review: use real independent connections and transaction barriers; no local
  lock as database correctness proof or fabricated duration after start crash.
- Scoped decisions: exact SQL/isolation predicates, constrained to one replica.

### P1-14 - Implement interruption recording and atomic terminal finalization

- Depends on: P1-10, P1-13.
- Deliverable/scope: Application/Persistence cancellation/interruption/finalization
  transaction operations and real PostgreSQL race/failure tests.
- Chunks: first interruption CAS; terminal transaction; fault/race cases.
- Acceptance: cancellation/start and cancellation/success ordering, timeout versus
  cancellation first-record winner, every terminal outcome all-or-nothing,
  pre-start cancellation without invented attempt, retained-plan validation,
  stale-owner rejection, and recoverability on failed commit.
- Also cover cancellation with no live lease during retry backoff or expired
  pre-start claims: finalize the winning recorded interruption, close any actual
  prior/claimed attempt, preserve initial-start eligibility, and never strand a
  job waiting for a retry that cancellation forbids. Stamp retained snapshots
  with the committed outcome/reason while preserving raw solver termination.
- Review: cannot expose a terminal plan/state before corresponding usage/attempt
  writes commit; operational logging cannot mask original failure.
- Scoped decisions: transaction implementation, not priority-policy changes.

### P1-15 - Host one durable worker and execute bounded attempts

- Depends on: P1-07, P1-12, P1-13, P1-14.
- Deliverable/scope: Web hosted worker and Application execution orchestration.
  Wire the real optimizer/ports; no retries/recovery expansion from P1-16.
- Chunks: 1-second polling/single concurrency; persist start before invoke and
  renew lease; finalize results/interruption through the atomic port.
- Acceptance: accepted jobs run independently of request lifetime; fake optimizer
  proves invocation ordering; real optimizer results validate; cancellation/
  timeout/deadline budgets and host-stop distinction are enforced.
- Review: no request-scoped DbContext retained by hosted singleton, in-memory
  queue source of truth, terminal success before commit, or swallowed worker error.
- Scoped decisions: service lifetimes, timer implementation and checkpoint wiring.
  Also settle how the separate 5-second budget applies before acceptance and
  during result validation versus database finalization, and how exhaustion
  surfaces/retries without violating atomic recoverability.

### P1-16 - Implement crash reconciliation and bounded infrastructure retries

- Depends on: P1-15.
- Deliverable/scope: recovery/retry orchestration and process-interruption
  integration cases; no new scheduling/distribution framework.
- Chunks: reconcile expired attempts; schedule 1s/5s retries; restart/shutdown and
  exhaustion evidence tests.
- Acceptance: at most three attempts, one logical eligibility record, no retry
  after cancellation or deterministic failure, unknown crash durations remain
  unknown, retry exhaustion finalizes atomically, stale workers cannot commit.
- Retry-pending and expired claimed-but-unstarted cancellation converges to the
  winning terminal interruption without erasing eligibility or inventing timing.
- Review: distinguish solver timeout/user cancel/host stop; no duration guesses,
  busy retry loop or stranded accepted jobs after restart.
- Scoped decisions: infrastructure failure classifier/reconciliation mechanics.

### P1-17 - Expose submission, paging, status, result, and usage APIs

- Depends on: P1-12, P1-15, P1-35, P1-36.
- Deliverable/scope: the approved non-cancellation/non-PDF job HTTP routes and
  API integration coverage; no UI/configuration import.
- Chunks: map boundary/errors; wire Application services; status/paging/replay tests.
- Acceptance: durable 202+Location, persisted polling, original replay, 409 changed
  key, bounded listing, unfinished/absent-result behavior, internal usage evidence,
  400/413/503 paths and trusted server ownership.
- Review: no optimizer in HTTP handler, terminal data before commit, stack leakage,
  client ownership override, or unbounded list/result expansion.
  Use the shared HTTP boundary and completed read/query adapters; this ticket
  must not quietly invent missing query services or duplicate JSON/error plumbing.
- Scoped decisions: only remaining documented transport details approved in P1-08.

### P1-18 - Expose cancellation API and verify HTTP race semantics

- Depends on: P1-14, P1-16, P1-17.
- Deliverable/scope: cancellation endpoint with integrated API/lifecycle tests.
- Chunks: idempotent request; pending/terminal representation; real race scenarios.
- Acceptance: cancellation before the initial start commit has no eligibility;
  cancellation after that commit preserves it even while queued for a retry.
  A claimed-but-unstarted attempt may exist without eligibility. Cancellation
  blocks retries and cannot rewrite committed terminal
  outcomes; timeout/cancel winner and persistence failures are represented honestly.
- Review: HTTP acknowledgment must correspond to durable recording; do not
  reinterpret a pending interruption as completed terminal finalization.
- Scoped decisions: approved response-envelope details only.

### P1-19 - Approve the portable settings JSON contract

- Depends on: P1-00.
- Deliverable/scope: user-approved portable JSON schema/version policy, examples,
  error cases, and written approval evidence. This is not a coding ticket.
- Chunks: compare exact stored-value versus declared-unit representations;
  present complete version/field/unknown-property policy; obtain approval and record
  export/import golden cases.
- Acceptance: field names, exact length representation/display unit, optional
  stricter limits, supported version, future-version behavior, validation and
  migration policy are explicit; demand/results/owner/provider/ceilings excluded.
- Review: API schema approval did not approve this format; no silent defaults,
  database profile, changed resolution, or automatic version migration.
- Scoped decisions: this entire deliberately deferred file contract.
  Approved on `2026-12-22` (`TA-020`, `QD-048`–`QD-050`): see
  [Portable settings JSON contract (v1)](portable-settings-contract.md).
  Implementation remains in P1-20 (`#22`) and transport in P1-34 (`#36`).

### P1-20 - Implement stateless settings file import/export

- Depends on: P1-03, P1-08, P1-19.
- Deliverable/scope: Application serialization boundary, Infrastructure JSON
  adapter, stateless file handoff and IntegrationTests. No saved profile or
  implicitly approved new HTTP endpoint.
- Chunks: implement approved format; validate/import/export; round trips/errors.
- Acceptance: exact round trips, 1 MiB cap, version/precision/policy/resource errors,
  excluded job/server data, no silent fallback and no database settings writes.
- Review: JSON does not leak into Domain/use cases; example values are not new
  defaults; imported limits cannot exceed server ceilings.
- Scoped decisions: adapter details only after P1-19 closes with approval.
  File UI/transport wiring belongs to P1-34, not the general settings form.

### P1-21 - Implement bounded server-side illustrative preview evaluation

- Depends on: P1-05, P1-08, P1-35.
- Deliverable/scope: Application preview operation and `/api/v1/preview` adapter,
  using shared rules and named sample demand, not search or persistence.
- Chunks: map samples/settings; evaluate sequential geometry/material accounting;
  parity and no-side-effect tests.
- Acceptance: all kerf/trim/remnant fixtures match Domain, invalid samples are
  explicit, caps apply, response identifies input revision, and optimizer/job/
  usage services are absent from its constructor/DI dependency graph. Prove the
  endpoint works without registering an optimizer or write ports; do not require
  unavailable sibling interfaces merely to fake them.
- Review: a sample failure is not proof actual job demand is infeasible; no
  browser duplicate rule engine or silently replaced settings.
- Scoped decisions: exact illustrative geometry DTO within P1-08 conventions.

### P1-22 - Establish Carbon assets and accessible Blazor shell

- Depends on: P1-01.
- Deliverable/scope: locally bundled Carbon styles/tokens/icons, minimal native
  Blazor controls/layout, browser-test harness and its initial Linux CI job;
  no job business logic.
- Chunks: pinned Sass/npm build; shell/control wrappers; keyboard/error/focus tests.
- Acceptance: no React/CDN dependency, stable Carbon styling, accessible native
  labels/helper/error relationships, deterministic asset build and Linux serving.
  Focused component/browser checks run in CI now, not only after P1-29.
- Review: no unapproved UI framework, huge component system, inaccessible
  imitation controls or shadow-DOM workaround.
- Scoped decisions: Carbon-compatible theme/assets and exact package pins.

### P1-23 - Implement the required in-memory settings form

- Depends on: P1-03, P1-08, P1-22.
- Deliverable/scope: configuration form, explicit required values and transient
  typed draft state. No file format, import/export action, preview renderer,
  database profile, or dependency on deferred portable schema approval.
- Chunks: fields/defaults; typed validation/draft events; UI state/error tests.
- Acceptance: only approved defaults are prefilled; incompatible policy cannot
  yield a valid draft; refresh does not falsely promise persistence; changing
  display unit preserves physical lengths exactly. Expose draft validity/events
  for later preview/submission/file tickets rather than implementing them here.
- Review: no hidden reset when switching kerf mode, localStorage/profile scope
  expansion, or culture-based rounding.
- Scoped decisions: labels/interactions consistent with Carbon and shared errors.

### P1-24 - Implement the live annotated settings preview UI

- Depends on: P1-21, P1-23.
- Deliverable/scope: shared diagram, per-setting focus/change highlights,
  explanations, text summary and stale/invalid handling.
- Chunks: render server geometry; connect field revisions/context; browser/a11y.
- Acceptance: stock/pieces/cuts/kerf/trims/scrap/remnants visible; 100/3/99 policy
  example works; non-geometric settings explain rather than claim optimization;
  older responses cannot overwrite current input; keyboard/non-color equivalents.
- Review: no optimizer/job/usage side effects, stale valid-looking diagram,
  unlabeled scale distortion or hover-only explanation.
- Scoped decisions: illustrative layout, not new cutting rules or sample defaults.

### P1-25 - Implement manual demand submission and job-control UI

- Depends on: P1-17, P1-18, P1-23.
- Deliverable/scope: manual rows/group entry, submission key lifecycle,
  polling/cancellation and durable-acceptance feedback.
- Chunks: edit/validate demand; submit/retry safely; poll/cancel UI tests.
- Acceptance: refresh/network retry cannot silently submit duplicates; input
  errors have no accepted job; polling is bounded; accepted does not mean complete;
  terminal/error/interruption states match persisted API outcomes.
- Review: no CSV/multiple materials/profiles scope, browser solver or user-owner
  attribution; no automatic new key on uncertain submission.
- Scoped decisions: page polling interval/backoff and in-session key retention.

### P1-26 - Implement saved-result and internal usage views

- Depends on: P1-17, P1-18, P1-22, P1-28.
- Deliverable/scope: read-only saved-job/result/audit views using frozen DTOs.
  Own the saved-result PDF download action, using P1-28's completed endpoint.
  Can run alongside P1-25 on distinct pages/components.
- Chunks: status/result routes; pattern/material/audit display; fixture UI tests.
- Acceptance: effective settings/limits, algorithm/reason/no-proof, full demand,
  kerf width/loss, trims, scrap/remnants, eligibility versus actual execution,
  unknown durations and interrupted retained-plan labels are truthful.
  The PDF download action is reachable by keyboard and handles unfinished,
  absent-plan, and rendering errors without claiming a successful download.
- Review: no rerun with current defaults, invented invoice, partial feasible
  claim, hidden errors or dependency on another page's transient state.
- Scoped decisions: readable grouping/pagination without changing result meaning.

### P1-27 - Implement SkiaSharp cut-sheet rendering from result snapshots

- Depends on: P1-05, P1-08.
- Deliverable/scope: report interface/model and Infrastructure vector PDF renderer,
  native assets, font/license notices and rendering tests; no HTTP/DB retrieval.
- Chunks: verify exact licenses/assets; implement layout/pagination; render and
  inspect fixture PDFs on Linux.
- Acceptance: all required result/settings/termination/accounting fields appear;
  patterns paginate without clipping; font is bundled/licensed; Linux rendering
  works without host fonts; no optimizer dependency.
- Review: do not assume current PDFsharp is MIT; avoid unsupported-glyph loss,
  wrong partial kerf, opaque native-asset failure or pixel-only signature tests.
- Scoped decisions: font coverage, page layout and PDF inspection tooling.

### P1-28 - Serve PDFs exclusively from committed historical results

- Depends on: P1-14, P1-17, P1-18, P1-27.
- Deliverable/scope: saved-result reporting use case, `/report.pdf` and download
  HTTP response, using the renderer from P1-27. UI action ownership is P1-26.
- Chunks: load versioned snapshot; render HTTP response; historical/failure tests.
- Acceptance: no optimizer invocation, changed defaults do not alter source
  settings, 409/404 behavior correct, interrupted labels preserved, invalid/native/
  persistence errors explicit and no unfinalized plan exposed.
- Review: renderer output metadata can vary; assert semantic historical content,
  safe download headers and correct content type, not arbitrary byte equality.
- Scoped decisions: report resource bounds/caching only with approval.

### P1-29 - Add full browser journey and accessibility regression coverage

- Depends on: P1-18, P1-20, P1-24, P1-25, P1-26, P1-28, P1-34.
- Deliverable/scope: IntegrationTests Playwright Chromium journeys and Linux CI
  expansion of the P1-22 browser job. This is cross-component verification,
  not the first browser CI wiring or missing feature implementation.
- Chunks: deterministic data/seams; happy/invalid/interrupted journeys; CI/a11y.
- Acceptance: manual input -> accepted job -> poll -> saved plan -> PDF works;
  file round trip, per-setting preview, keyboard/errors/non-color alternatives,
  cancellation and persistence-failure UI cases have evidence.
- Review: real app/PostgreSQL and locally bundled assets; no test-only success
  fallback, skipped browser suite or flaky sleep-based race proof.
- Scoped decisions: actionable accessibility thresholds and selectors/fixtures.

### P1-30 - Add process-crash and transactional race regression scenarios

- Depends on: P1-12, P1-13, P1-14, P1-16, P1-18.
- Deliverable/scope: bounded real-database/process failure scenarios and evidence
  matrix. Do not redesign the worker or add generic chaos infrastructure.
- Chunks: defined fault points; coordinate process/transaction barriers; assert
  recovery/audit/visibility after restart.
- Acceptance: crash after start/before invocation, during execution/finalization,
  stale fence, duplicate requests, cancel/start/success/timeout ordering and retry
  exhaustion preserve one eligibility event and all-or-nothing finalization.
- Review: independent database connections, actual rollback/restart and explicit
  unknown durations; no broad process termination or timing-only assertions.
- Scoped decisions: deterministic fault hooks, not changed billing policy.

### P1-31 - Measure approved capacity and stopping-budget behavior

- Depends on: P1-07, P1-16, P1-17, P1-18, P1-20, P1-21, P1-27, P1-28.
- Deliverable/scope: reproducible bounded capacity fixtures, measurement report
  and regression checks for the approved ceilings.
- Chunks: pin workload/host facts; measure full-cap/boundary/error workloads;
  record outcomes and any approval needed to change budgets.
- Acceptance: default 10,000-piece/1,000-row and custom caps, 1 MiB payload
  and 10 km individual-length boundaries, evaluation counters,
  single concurrency, cancellation checkpoints, finalization bounds and PDF/
  preview resource behavior are measured. No universal optimum/throughput claim.
- Review: distinguish cooperative deadline from a hard wall-clock guarantee;
  a truthful timeout is not an incomplete successful allocation; no silent
  ceiling increase to make a benchmark pass.
- Scoped decisions: any additional resource/pass thresholds need explicit approval.

### P1-32 - Package restricted single-host deployment and recovery runbook

- Depends on: P1-10, P1-16, P1-17, P1-22, P1-27.
- Deliverable/scope: Linux Docker/Compose artifacts, PostgreSQL 18 service,
  explicit migration, health/readiness, backup/restore and private-access runbook.
  This packages and tests core deployment/recovery plumbing; it is not acceptance
  of a complete Phase 1 UI. P1-33 rebuilds the final integrated application and
  exercises the full journey against these deployment artifacts.
- Chunks: build local assets/native dependencies; isolated deployment smoke;
  backup/restore and operation/failure instructions.
- Acceptance: app bound to host loopback, DB has no public published port,
  single replica, no real secrets committed, migrations intentional, restart
  recovers jobs, restored data preserves audit/results, no host provisioning.
- Review: no public ingress/authentication claims, startup destructive migration,
  CDN/font dependency, production-data destructive test or leaked credentials.
- Scoped decisions: secret injection, exact health/backup commands and private
  host access instructions; obtain approval for unchosen operational policies.

### P1-33 - Verify the Phase 1 acceptance matrix and handoff

- Depends on: P1-29, P1-30, P1-31, P1-32, P1-39.
- Deliverable/scope: evidence-backed requirement-to-ticket/test matrix, accurate
  internal operation/handoff docs and user-confirmed guide synchronization.
- Chunks: trace every Phase 1 requirement; run documented integrated checks;
  review unresolved deviations and obtain acceptance/documentation confirmation.
  Rebuild/package the fully integrated application and run the complete browser/
  API/PDF journey against P1-32's isolated deployment, not just a test server.
- Acceptance: all required features/negative paths have actual evidence; no
  remaining deferred portable contract, unfinished prerequisite or silent skip;
  deployment remains internal and guide matches verified implementation.
- Review: issue closure is not evidence a feature works; do not close this gate
  on documentation alone, expand into Phase 2 or erase known limitations.
- Scoped decisions: acceptance of any explicitly surfaced residual limitation.

### P1-34 - Integrate approved settings file actions into the form

- Depends on: P1-20, P1-23.
- Deliverable/scope: import/export actions on the existing settings draft form.
  Portable-format approval blocks this action, not the rest of the form/preview.
- Chunks: confirm transport and upload/download contract; connect the approved
  adapter and transient draft; browser boundary/error/round-trip tests.
- Acceptance: the approved 1 MiB cap is enforced at file/Application boundaries;
  valid input is not rejected by a smaller framework default; errors are visible,
  drafts change only after validation, and exports exclude job/sample/server data.
- Review: account for Blazor upload/SignalR behavior without blindly raising
  global limits; no database profile or silently assumed new public route.
- Scoped decisions: in-circuit handoff versus an explicitly approved file route.
  If a route is approved, consume P1-35 plumbing and record the interface change.

### P1-35 - Establish the shared versioned HTTP boundary

- Depends on: P1-08.
- Deliverable/scope: Web `/api/v1` registration, strict JSON binding, shared
  Problem Details/machine-code mapping, request-size enforcement and startup
  configuration validation. No job, preview or file-feature implementation.
- Chunks: map frozen DTO/error contract; implement common boundary modules;
  validation/oversize/unavailable/error-redaction integration tests.
- Acceptance: JSON duplicates/unknowns/precision errors and 1 MiB violations are
  explicit; no stack leak or client-controlled owner; feature endpoints can
  reuse one registration/error policy without copying it.
- Review: exercise reusable checks with a direct test caller, without requiring
  future UI. P1-20/21/34 verify their actual non-HTTP paths where applicable;
  HTTP middleware alone cannot protect in-circuit calls. Coordinate composition.
- Scoped decisions: exact shared transport setup, not new endpoint semantics.

### P1-36 - Implement persisted job/result/usage read queries

- Depends on: P1-08, P1-09, P1-10.
- Deliverable/scope: Application query handlers and Persistence adapters for
  bounded job listing, status, committed results and authoritative usage/attempts.
  No HTTP routes or new lifecycle mutations.
- Chunks: use frozen query ports/envelopes; implement indexed bounded reads;
  PostgreSQL paging/missing/pending/terminal/evidence integration cases.
- Acceptance: consistent cursor ordering, approved page bounds, no uncommitted
  terminal plan exposure, distinguish unfinished from terminal without plan,
  preserve unknown audit durations, and use immutable historical snapshots.
- Review: no unbounded materialization, N+1 full-plan listing, mutable default
  reread or success-shaped fallback on database failure.
- Scoped decisions: SQL/query implementation within P1-08's approved page contract.

### P1-38 - Enable standalone Blazor WebAssembly deployment for GitHub Pages

- Depends on: P1-07, P1-20, P1-21, P1-22, P1-24, P1-34. Additive post-integration
  deliverable (`stage:integration`); does NOT block Batch 1, Batch 2, or
  server-side final acceptance `P1-33 / #37`.
- Deliverable/scope: Primary `scope:ui`, secondary `scope:build`, `scope:ops`.
  Additive standalone static Blazor WebAssembly edition hosted on GitHub Pages
  that reuses `CuttingOptimizer.Domain` and `CuttingOptimizer.Application`
  directly in-browser (zero backend server, PostgreSQL, or authoritative usage
  dependency), while keeping the server-hosted Phase 1 application
  (`CuttingOptimizer.Web` + PostgreSQL 18 + durable jobs + authoritative usage)
  completely intact. Excludes modifying or replacing server-hosted Phase 1
  runtime/persistence, duplicating cutting/accounting logic in JS/UI, or
  blocking `#37`.
- Chunks:
  1. Obtain user approval for `TA-040` (`TA-003` project-reference matrix expansion
     for the Blazor WASM host project + shared Razor UI library if needed,
     client-side execution budget/cooperative UI yielding strategy, browser-local
     cut-sheet export/print mechanism, and GitHub Pages visibility/workflow
     prerequisites).
  2. Scaffold the Blazor WebAssembly static host with subpath `<base href>`
     support (`/saveIt/` and `/`), SPA `404.html` fallback, `.nojekyll`, and
     explicit "Local Browser Mode (no server persistence or billing)" UI disclosure.
  3. Wire client-side settings, indicative preview, portable settings JSON
     import/export, bounded in-browser 1D optimization with cooperative
     cancellation, and browser-local cut-sheet export/print.
  4. Add GitHub Actions static publish/deploy workflow (pinned `.NET SDK 10.0.403`,
     `--locked-mode`, Release publish verification, subpath asset check) and
     automated static-host verification tests.
- Acceptance: explicit `TA-040` approval recorded before implementation;
  published static bundle runs independently on GitHub Pages (`/saveIt/` and
  `/`) with SPA `404.html` + `.nojekyll` and zero runtime backend/DB calls;
  in-browser validation, indicative preview, accounting, plan validation, and
  deterministic optimization reuse `Domain` and `Application` directly; portable
  settings JSON import/export works locally; bounded optimization supports
  cooperative cancellation without freezing UI and displays `OptimalityProven = false`
  + termination metadata; browser-only disclosure is explicit and server-hosted
  `CuttingOptimizer.Web`, PostgreSQL, and `ProjectReferenceBoundaryTests` remain
  intact; pinned SDK `10.0.403` `--locked-mode` workflow and automated static-host
  verification pass with zero missing assets or console errors.
- Review: zero duplicated cutting/accounting rules, zero regressions in
  server-hosted projects/tests, strict adherence to approved `TA-003` update, no
  fabricated server/usage claims in browser mode, and working `/saveIt/` routing.
- Scoped decisions: [TA-040 approved](ticket-assumptions-register.md#ta-040-contract-and-approval-evidence).
  Phase A delivered the static host (#65). Phase B integrates the six accepted
  inputs at `802f7fd` and uses the approved local workspace and async solver path.

### P1-39 - Close Batch 2 known limitations, focus/font gaps, and verification doc drift

- Depends on: P1-19, P1-20, P1-21, P1-22, P1-23, P1-24, P1-27, P1-34. Additive
  Batch 2 follow-up closure (`stage:integration`); does NOT block Batch 1 or
  `P1-25`/`P1-28`/`P1-32`.
- Deliverable/scope: Primary `scope:ui`, secondary `scope:reporting`,
  `scope:tests`, `scope:docs`. Fix initial-load skip-link focus in `Routes.razor`
  and tighten `CarbonShellBrowserTests` (`requireFirstTabStop: true`), harden
  `ProjectReferenceBoundaryTests.cs` stream-based `.csproj` loading for paths
  containing `#`, record the `TA-029` Phase 1 PDF Unicode script-coverage
  decision, close stale Linux CI wording in `docs/ticket-assumptions-register.md`
  (`TA-004`, `TA-024`, `TA-029`), and align `docs/development.md` to 9
  `ArchitectureTests` / 11 projects plus Batch 2 verification indexes.
- Scoped decisions: explicit user confirmation on the `TA-029` vs `TA-006`
  Phase 1 PDF Unicode script boundary (Extended Latin/Cyrillic/Greek IBM Plex
  Sans vs multi-script fallback/HarfBuzz).

## Direct dependency graph

The following JSON is the canonical direct-edge list for issue linking and
acyclic/readiness validation. The tracker itself is not a work package.

```json
{
  "P1-00": [],
  "P1-01": ["P1-00"],
  "P1-02": ["P1-01"],
  "P1-03": ["P1-02"],
  "P1-04": ["P1-03"],
  "P1-05": ["P1-04"],
  "P1-06": ["P1-05"],
  "P1-07": ["P1-06"],
  "P1-08": ["P1-03", "P1-05", "P1-09"],
  "P1-09": ["P1-03", "P1-05"],
  "P1-10": ["P1-09", "P1-11"],
  "P1-11": ["P1-01"],
  "P1-12": ["P1-04", "P1-08", "P1-10"],
  "P1-13": ["P1-10"],
  "P1-14": ["P1-10", "P1-13"],
  "P1-15": ["P1-07", "P1-12", "P1-13", "P1-14"],
  "P1-16": ["P1-15"],
  "P1-17": ["P1-12", "P1-15", "P1-35", "P1-36"],
  "P1-18": ["P1-14", "P1-16", "P1-17"],
  "P1-19": ["P1-00"],
  "P1-20": ["P1-03", "P1-08", "P1-19"],
  "P1-21": ["P1-05", "P1-08", "P1-35"],
  "P1-22": ["P1-01"],
  "P1-23": ["P1-03", "P1-08", "P1-22"],
  "P1-24": ["P1-21", "P1-23"],
  "P1-25": ["P1-17", "P1-18", "P1-23"],
  "P1-26": ["P1-17", "P1-18", "P1-22", "P1-28"],
  "P1-27": ["P1-05", "P1-08"],
  "P1-28": ["P1-14", "P1-17", "P1-18", "P1-27"],
  "P1-29": ["P1-18", "P1-20", "P1-24", "P1-25", "P1-26", "P1-28", "P1-34"],
  "P1-30": ["P1-12", "P1-13", "P1-14", "P1-16", "P1-18"],
  "P1-31": ["P1-07", "P1-16", "P1-17", "P1-18", "P1-20", "P1-21", "P1-27", "P1-28"],
  "P1-32": ["P1-10", "P1-16", "P1-17", "P1-22", "P1-27"],
  "P1-33": ["P1-29", "P1-30", "P1-31", "P1-32", "P1-39"],
  "P1-34": ["P1-20", "P1-23"],
  "P1-35": ["P1-08"],
  "P1-36": ["P1-08", "P1-09", "P1-10"],
  "P1-38": ["P1-07", "P1-20", "P1-21", "P1-22", "P1-24", "P1-34"],
  "P1-39": ["P1-19", "P1-20", "P1-21", "P1-22", "P1-23", "P1-24", "P1-27", "P1-34"]
}
```

## Parallel execution and collision control

Apply [TA-038 and the approved assignment](https://github.com/AhmedAbdElbary/saveIt/issues/2#issuecomment-6445110153)
in addition to the direct graph. Numbers below are P1 suffixes, not GitHub
numbers. Semicolons separate suggested waves, not extra blocking edges.

| Group | Work packages | Entry |
| --- | --- | --- |
| Foundation (8) | 01; 02; 03; 04; 05; 09; 08; 35 | Published 00, then direct artifacts only. |
| Backend (13) | 06, 11; 07, 10; 12, 13, 36; 14; 15; 16, 17; 18; 30 | All eight foundation outputs accepted together. |
| Settings, preview and rendering (8) | 19, 22, 21, 27; 20, 23; 24, 34 | Same accepted foundation revision as backend. |
| Integration (7) | 25, 28, 32; 26, 31; 29; 33 | Both complete batches integrated and accepted. |
| Additive post-integration (1) | 38 | Direct prerequisites (07, 20, 21, 22, 24, 34) accepted on `develop`; `TA-040` approved. Does not block Batch 1, Batch 2, or 33. |
| Additive Batch 2 closure (1) | 39 | All Batch 2 packages (19, 20, 21, 22, 23, 24, 27, 34) merged on `develop`. Does not block Batch 1 or 25/28/32. |

Record the common commit, approved interfaces, actual build/test evidence and
known limitations before each handoff. Branch from `develop`, verify the
accepted revision is included, then check the direct inputs and relevant TA
records. Investigate missing choices before coding; stop affected work on
missing approval, contract drift or unavailable artifacts. No production stubs.
Resolve shared decisions before their first consumer, not by waiting for a
successor implementation: seed counting (TA-009, approved), SQL predicates (TA-016),
budget expiry (TA-017), and preview DTO conventions (TA-023).

- Base CI/solution/package files belong to P1-01; Carbon package/asset setup to
  P1-22; schema/migrations to P1-10. Coordinate changes to these shared surfaces
  rather than independently regenerating them.
- Central Web composition and shared contract changes are integration collision
  points. Use focused registration/endpoint modules and serialize the small
  composition edit if two tickets become ready together.
- "No dependency edge" does not promise zero merge conflicts. Name the files
  owned by each active ticket, keep fixtures isolated, and communicate an
  interface change before changing a prerequisite contract.

## Visual roadmap by execution track

Updated against `develop` (`a5783df`, `2026-12-28`, superseding the historical
`0baa45b` pre-integration snapshot):

- **Completed & merged:** All 37 core Phase 1 work packages (`P1-00`–`P1-36`),
  `#61` (`ArchitectureTests`), additive `#63` (Phase A + Phase B WASM), `#101`
  (GitHub Pages workflow deploy fix), `#86` (Batch 2 closure), and acceptance
  `#37` (`TA-035`, `PR #104`).
- **Remaining open:** None. All tracks below are complete and accepted. See
  [Phase 1 acceptance matrix](phase-1-acceptance-matrix.md) and
  [Phase 1 handoff](phase-1-handoff.md).

**Legend:**
- **Blue/gray nodes (`done`):** Merged & closed on `develop`.
- **Edges:** `solid` = blocking edge; `dotted` = additive non-blocking path.

### Track 1 — Batch 1: Solver, PostgreSQL, Jobs & APIs (13/13 Merged)

```mermaid
flowchart LR
    classDef done fill:#e8eaed,stroke:#5f6368,color:#3c4043

    I10["#10 / P1-06: Solver seeds (Merged)"]:::done --> I5["#5 / P1-07: Bounded heuristic (Merged)"]:::done
    I13["#13 / P1-11: PG fixtures (Merged)"]:::done --> I14["#14 / P1-10: PG schema & migrations (Merged)"]:::done
    I14 --> I18["#18 / P1-12: Durable submit (Merged)"]:::done
    I14 --> I17["#17 / P1-13: Claims & leases (Merged)"]:::done
    I14 --> I39["#39 / P1-36: Read queries (Merged)"]:::done
    I14 --> I20["#20 / P1-14: Interruption & finalization (Merged)"]:::done
    I17 --> I20
    I5 --> I16["#16 / P1-15: Hosted worker (PR #88)"]:::done
    I18 --> I16
    I17 --> I16
    I20 --> I16
    I16 --> I15["#15 / P1-16: Crash & retries (PR #89)"]:::done
    I18 --> I19["#19 / P1-17: Job APIs (PR #90)"]:::done
    I16 --> I19
    I39 --> I19
    I19 --> I24["#24 / P1-18: Cancel API & races (PR #91)"]:::done
    I20 --> I24
    I15 --> I24
    I15 --> I35["#35 / P1-30: Crash/race tests (PR #92)"]:::done
    I24 --> I35
```

### Track 2 — Batch 2: Settings, Carbon UI, Preview & PDF (8/8 Merged)

```mermaid
flowchart LR
    classDef done fill:#e8eaed,stroke:#5f6368,color:#3c4043

    I21["#21 / P1-19: Portable JSON decision (PR #69)"]:::done --> I22["#22 / P1-20: Settings file adapter (PR #75)"]:::done
    I23["#23 / P1-22: Carbon shell & CI (PR #70)"]:::done --> I26["#26 / P1-23: Settings form (PR #77)"]:::done
    I22 --> I36["#36 / P1-34: Settings file UI actions (PR #81)"]:::done
    I26 --> I36
    I27["#27 / P1-21: Preview evaluation (PR #72)"]:::done --> I25["#25 / P1-24: Live preview UI (PR #82)"]:::done
    I26 --> I25
    I32["#32 / P1-27: SkiaSharp PDF renderer (PR #73)"]:::done
```

### Track 3 — Final Integration (7/7 Core + Additive `#86`, `#63`, `#101` Merged)

```mermaid
flowchart LR
    classDef done fill:#e8eaed,stroke:#5f6368,color:#3c4043

    B1["Batch 1 accepted (13/13 merged)"]:::done
    B2["Batch 2 accepted (8/8 merged)"]:::done

    B1 --> I33["#33 / P1-28: Saved-result PDF API (PR #94)"]:::done
    B2 --> I33
    B1 --> I31["#31 / P1-25: Job-control UI (PR #93 & #99)"]:::done
    B2 --> I31
    B1 --> I30["#30 / P1-32: Docker/Compose ops (PR #95)"]:::done
    B2 --> I30

    I33 --> I29["#29 / P1-26: Result/usage & PDF UI (PR #97 & #98)"]:::done
    I33 --> I34["#34 / P1-31: Capacity & budgets (PR #96)"]:::done
    I31 --> I28["#28 / P1-29: Playwright E2E & a11y (PR #100)"]:::done
    I29 --> I28
    I33 --> I28

    I28 --> I37["#37 / P1-33: Phase 1 acceptance gate (PR #104)"]:::done
    I34 --> I37
    I30 --> I37

    B2 --> I86["#86 / P1-39: Close Batch 2 limitations & doc drift (PR #103)"]:::done
    I86 --> I37
    B2 -.-> I63["#63 / P1-38: GitHub Pages WASM (PR #65 & #83)"]:::done
    I63 -.-> I101["#101 / P1-40: Pages workflow deploy fix (PR #102)"]:::done
```

## GitHub index

Live tracker: [Phase 1 implementation tracker](https://github.com/AhmedAbdElbary/saveIt/issues/2).
Milestone: [Phase 1: Internal foundation and workflow](https://github.com/AhmedAbdElbary/saveIt/milestone/1).
All 39 work tickets (37 core server-hosted packages plus additive `P1-38` and `P1-39`) and the tracker belong to this milestone; no due date is set.
The repository also has the approved roadmap's Phase 2, Phase 3 and Phase 4 milestones.
All 37 core Phase 1 work packages and the additive `P1-38` and `P1-39` packages are created. Scope labels organize ownership; actual blocking edges follow the direct graph. `P1-38` and `P1-39` do not block Batch 1, Batch 2, or `#31`/`#33`/`#30`.

| Plan ID | GitHub ticket | Primary scope | Direct prerequisite tickets |
| --- | --- | --- | --- |
| P1-00 | [#7](https://github.com/AhmedAbdElbary/saveIt/issues/7) | docs | None (published baseline) |
| P1-01 | [#3](https://github.com/AhmedAbdElbary/saveIt/issues/3) | build | #7 |
| P1-02 | [#8](https://github.com/AhmedAbdElbary/saveIt/issues/8) | domain | #3 |
| P1-03 | [#6](https://github.com/AhmedAbdElbary/saveIt/issues/6) | domain | #8 |
| P1-04 | [#9](https://github.com/AhmedAbdElbary/saveIt/issues/9) | domain | #6 |
| P1-05 | [#4](https://github.com/AhmedAbdElbary/saveIt/issues/4) | domain | #9 |
| P1-06 | [#10](https://github.com/AhmedAbdElbary/saveIt/issues/10) | logic | #4 |
| P1-07 | [#5](https://github.com/AhmedAbdElbary/saveIt/issues/5) | logic | #10 |
| P1-08 | [#11](https://github.com/AhmedAbdElbary/saveIt/issues/11) | api | #6, #4, #12 |
| P1-09 | [#12](https://github.com/AhmedAbdElbary/saveIt/issues/12) | jobs | #6, #4 |
| P1-10 | [#14](https://github.com/AhmedAbdElbary/saveIt/issues/14) | db | #12, #13 |
| P1-11 | [#13](https://github.com/AhmedAbdElbary/saveIt/issues/13) | tests | #3 |
| P1-12 | [#18](https://github.com/AhmedAbdElbary/saveIt/issues/18) | jobs | #9, #11, #14 |
| P1-13 | [#17](https://github.com/AhmedAbdElbary/saveIt/issues/17) | db | #14 |
| P1-14 | [#20](https://github.com/AhmedAbdElbary/saveIt/issues/20) | db | #14, #17 |
| P1-15 | [#16](https://github.com/AhmedAbdElbary/saveIt/issues/16) | jobs | #5, #18, #17, #20 |
| P1-16 | [#15](https://github.com/AhmedAbdElbary/saveIt/issues/15) | jobs | #16 |
| P1-17 | [#19](https://github.com/AhmedAbdElbary/saveIt/issues/19) | api | #18, #16, #38, #39 |
| P1-18 | [#24](https://github.com/AhmedAbdElbary/saveIt/issues/24) | api | #20, #15, #19 |
| P1-19 | [#21](https://github.com/AhmedAbdElbary/saveIt/issues/21) | configuration | #7 |
| P1-20 | [#22](https://github.com/AhmedAbdElbary/saveIt/issues/22) | configuration | #6, #11, #21 |
| P1-21 | [#27](https://github.com/AhmedAbdElbary/saveIt/issues/27) | logic | #4, #11, #38 |
| P1-22 | [#23](https://github.com/AhmedAbdElbary/saveIt/issues/23) | ui | #3 |
| P1-23 | [#26](https://github.com/AhmedAbdElbary/saveIt/issues/26) | ui | #6, #11, #23 |
| P1-24 | [#25](https://github.com/AhmedAbdElbary/saveIt/issues/25) | ui | #27, #26 |
| P1-25 | [#31](https://github.com/AhmedAbdElbary/saveIt/issues/31) | ui | #19, #24, #26 |
| P1-26 | [#29](https://github.com/AhmedAbdElbary/saveIt/issues/29) | ui | #19, #24, #23, #33 |
| P1-27 | [#32](https://github.com/AhmedAbdElbary/saveIt/issues/32) | reporting | #4, #11 |
| P1-28 | [#33](https://github.com/AhmedAbdElbary/saveIt/issues/33) | reporting | #20, #19, #24, #32 |
| P1-29 | [#28](https://github.com/AhmedAbdElbary/saveIt/issues/28) | tests | #24, #22, #25, #31, #29, #33, #36 |
| P1-30 | [#35](https://github.com/AhmedAbdElbary/saveIt/issues/35) | tests | #18, #17, #20, #15, #24 |
| P1-31 | [#34](https://github.com/AhmedAbdElbary/saveIt/issues/34) | tests | #5, #15, #19, #24, #22, #27, #32, #33 |
| P1-32 | [#30](https://github.com/AhmedAbdElbary/saveIt/issues/30) | ops | #14, #15, #19, #23, #32 |
| P1-33 | [#37](https://github.com/AhmedAbdElbary/saveIt/issues/37) | tests | #28, #35, #34, #30, #86 |
| P1-34 | [#36](https://github.com/AhmedAbdElbary/saveIt/issues/36) | ui | #22, #26 |
| P1-35 | [#38](https://github.com/AhmedAbdElbary/saveIt/issues/38) | api | #11 |
| P1-36 | [#39](https://github.com/AhmedAbdElbary/saveIt/issues/39) | db | #11, #12, #14 |
| P1-38 | [#63](https://github.com/AhmedAbdElbary/saveIt/issues/63) | ui | #5, #22, #27, #23, #25, #36 |
| P1-39 | [#86](https://github.com/AhmedAbdElbary/saveIt/issues/86) | ui | #21, #22, #23, #25, #26, #27, #32, #36 |

P1-19 approval is required for the portable adapter (P1-20) and its file
actions (P1-34), not for the in-memory form or preview. Manual job control
(P1-25) has no direct dependency on P1-19, but its integration handoff requires
both batches to be accepted and integrated. That includes P1-19, P1-20 and
P1-34 in batch 2 (TA-025, TA-038).

No new assumptions were identified beyond the registered decisions and
verification items.
