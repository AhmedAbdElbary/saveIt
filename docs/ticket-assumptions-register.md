# Ticket assumptions register

This is the central, human-readable record of assumptions and unresolved choices
associated with repository tickets. Recording an assumption does **not** approve
it or permit an agent to implement it.

Use this register with the [ticket planning and grouping guide](ticket-planning-and-grouping.md)
and the approval rules in [AGENTS.md](../AGENTS.md).

The [question and user-decision log](#question-and-user-decision-log) preserves
the agent's questions, the user's actual answers, and changes of direction.
Use it as approval evidence alongside the `TA-NNN` records; do not treat an
unanswered proposal as approved or reopen a settled choice merely because
its implementation details are still pending.

## What must be recorded

Record every assumption a ticket relies on, including an inferred requirement,
default, contract, dependency, environment capability, or operational behavior
that has not been established by approved requirements or verified evidence.
Record newly discovered assumptions during implementation and review, not only
when the issue is created.

Investigate verifiable facts first. Keep approved requirements distinct from
pending choices; do not relabel an already approved rule as an open assumption.
Do not treat example values, another agent's proposal, a closed issue, or a
successful happy-path test as implicit user approval.

Every ticket must reference its assumption IDs, or explicitly state
`Assumptions: None identified` after checking. If an assumption is discovered
later, update the ticket and this register before relying on it.

## Ticket references and record format

Once an issue exists, include its actual GitHub issue number and clickable link.
Also retain the plan ID when available. Do not invent issue numbers or treat a
planning ID such as `P1-19` as GitHub issue `#19`.

Before issue creation, use `GitHub issue: Not created` and the real planning ID.
Replace that placeholder with the verified link when the issue is created.
The existing administrative issue #1 has no recorded requirements; do not attach
new assumptions to it merely because its title sounds related.

Give each distinct assumption a stable `TA-NNN` ID. Link one shared entry from
all affected tickets instead of duplicating incompatible copies. Do not
renumber or delete resolved records.

For each entry, capture:

| Field | Required information |
| --- | --- |
| ID and title | Stable assumption ID and a short descriptive title. |
| Tickets | Actual linked issue number(s), plan ID(s), and the owning ticket. |
| Statement | The exact proposed assumption or unresolved choice, in plain language. |
| Reason and evidence | Why it arose and what is verified versus inferred; source references. |
| Consequence | What behavior, acceptance criterion, dependency, or risk relies on it. |
| Status | One of the statuses below; never imply approval from documentation alone. |
| Resolution and approval | Decision, approving user evidence when required, or verification evidence. |
| Follow-through | Affected code/specifications/tests/issues updated, or pending work. |

Use a summary table for scanning and a detailed entry for any assumption whose
consequences or approval cannot be explained clearly in one row. Do not store
credentials, secrets, or unnecessary personal data as evidence.

## Status and approval rules

| Status | Meaning and required action |
| --- | --- |
| Pending approval | A behavioral, default, architecture, or contract choice is unapproved. Ask the user before implementing dependent behavior. |
| Pending verification | A factual claim needs investigation. Verify it; if the result creates a design choice, obtain approval for that choice. |
| Invalid assumption | Evidence or an approved rule contradicts it. Stop relying on it, correct affected artifacts, and record the correction. |
| Approved | Explicit user approval exists. Record the decision and its evidence; implementation may proceed within that scope. |
| Verified fact | Investigation established the fact. Record reproducible evidence; this is not approval for additional design changes. |
| Rejected | The user rejected the proposal. Record the rejected option and approved alternative, if any. |
| Superseded | A later explicit decision replaces it. Link the replacement; preserve the history. |

Approval of an assumption does not mean its implementation is complete. Record
implementation/verification follow-through separately. A reviewer must not
approve a change that depends on a still-pending or invalid assumption.

Keep pending choices within their affected ticket scopes. Independent work may
continue; do not turn one unresolved file format or library detail into an
unnecessary blocker for unrelated tickets.

## TA-005 contract and approval evidence

Owner: [P1-02 / #8](https://github.com/AhmedAbdElbary/saveIt/issues/8),
implemented through [PR #49](https://github.com/AhmedAbdElbary/saveIt/pull/49).

- Original grammar question: "Do you approve this input grammar?" followed by
  ASCII digits, an optional decimal point followed by digits; no signs,
  whitespace, separators, exponents, or embedded unit suffixes; maximum
  fractional digits mm: 2, cm: 3, m: 5, including trailing zeros; zero accepted
  only when the caller permits it. User answer: "proceed" (2026-11-03,
  10:39 UTC). This original precision limit was later superseded.
- Later precision decision: the user approved exact on-grid metric input/output
  with up to 6 fractional digits in mm, 7 in cm, and 9 in m; values that do not
  map exactly to an integer value are rejected. Asked whether to record this as
  superseding the original limits, the user answered: "Yes, record it as
  superseding" (2026-11-03). Imperial input syntax remains out of scope. This
  decision supersedes only the original precision limit.
- Scale/range update: user input "okay use 0.01mm=16 unit and update the
  documentation" and the later approval to update the specs established 1,600
  internal values/mm and a 10 km individual-length maximum. See the approval
  record in [the session history](sessions/20261103T120417Z-001-copilot-app-revit-units.md).
- Formatting question: "For formatting, do you approve invariant decimal text
  with no unit suffix, no unnecessary leading/trailing zeros, and no rounding?"
  Zero formats as `0`, the selected unit remains separate, and every formatted
  value parses back to the exact original length. The question was repeated
  when the user asked if the PR was ready. User answer: "yes" (2026-11-03,
  10:47 UTC).
- Impact: defines accepted Domain length text and lossless presentation, not
  portable JSON, API error envelopes, material/profile identifier grammar,
  engineering defaults, or resource ceilings for aggregate lengths.
- Follow-through: `Length` / `LengthUnit` implement this contract with focused
  `LengthTests`; `InternalValue` stores physical data while `DisplayUnit` is
  presentation metadata excluded from equality. See [the Domain contract](development.md#exact-metric-length-contract-p1-02)
  for interfaces, failure categories, and verification mapping.

## TA-006 contract and approval evidence

Owner: [P1-03 / #6](https://github.com/AhmedAbdElbary/saveIt/issues/6);
affected contract: [P1-08 / #11](https://github.com/AhmedAbdElbary/saveIt/issues/11).

These decisions were approved in the visible 2026-11-04 conversation, saved in
[the approval record](sessions/20261104T125805Z-002-copilot-app-p1-03-validation.md).

- Material/profile: user said "for names, allow spaces, Slash, Parentheses,
  Non-ASCII characters", then "names allow internal spaces but reject blank values
  trim leading/trailing whitespace". Preserve case, internal spacing, and Unicode
  composition; no additional character-category filter is introduced. Invalid
  UTF-16 cannot be counted as valid Unicode code points and is rejected, not
  silently replaced.
- Counting: agent asked "For the 128-character name limit, I recommend counting
  Unicode code points after trimming, so supplementary characters count once.
  Do you approve?" User answered "yes" at 12:50 UTC. Combining marks count
  separately; this is not a grapheme or UTF-16-unit limit.
- Line identity: user answered "ys" to restricting the broader character rules
  to material/profile, leaving line IDs restricted to ASCII letters, digits,
  hyphens, underscores, and periods. The previously presented contract retains
  the 64-character maximum, no trimming, and case-sensitive ordinal uniqueness;
  numeric/punctuation-only identifiers match this grammar.
- Validator structure: user requested "make a base validation class with variation
  for names and for id". The implementation uses the Template Method pattern
  with shared required/scalar-limit checks and name/identifier variations.
- Approved folders: `Domain/Settings` holds physical settings and the three
  policy/objective enums; `Domain/Cutting` holds immutable demand/problem and
  its controlled structural factory; `Domain/Validation` holds text validators,
  field/reason notifications, and the creation result. Requested/effective
  execution limits remain separate in Application.
- Impact/follow-through: the factory normalizes material/profile only and
  snapshots demand/errors. `TextValidationTests`, `SettingsTests`, and
  `CuttingProblemFactoryTests` exercise these contracts. This approval does not
  establish public API error codes, HTTP envelopes, extra name character filters,
  or fresh-bar feasibility. TA-015 remains invalid; P1-04 supplies accounting and
  P1-12 later composes pre-acceptance validation.

## Operational-limit configuration approval for P1-03 / #6

Owner: [P1-03 / #6](https://github.com/AhmedAbdElbary/saveIt/issues/6).
Status: **Approved requirement**, not a new unresolved assumption.

- User request (2026-11-04): "for all limits, i want them to be configurations
  based, with default values such as but not limited to MaximumCandidateEvaluations
  , MaximumExecutionTime MaximumDemandRows ,... also add comments showing the
  purpose and impact of each limit Intorduce an md file for developer explaining
  these limits as business logic and what is the physical impact of each of these
  settings".
- Agent clarification: "Does “yes” approve my recommendation: configure
  operational limits only, while keeping the 10 km length maximum and
  64/128-character text limits fixed?" User answer: "yes" (2026-11-04,
  13:14 UTC).
- Impact: all four currently implemented operational limits become trusted server
  configuration with their existing values as defaults: 1,000 rows, 10,000
  expanded pieces, 1,000,000 evaluations, 10 seconds. User-requested budgets may
  not exceed configured server ceilings. Fixed physical/text contracts remain
  unchanged. This is not approval to implement future solver/retry/request-body
  machinery or change physical accounting.
- Follow-through: immutable Domain `DemandLimits`, Application `ServerLimits`,
  strict Web binding/startup validation and singleton snapshots; restart applies
  new configuration. These class/section names are implementation choices, not
  quoted user decisions. [Developer guidance](limits-and-business-impact.md)
  explains defaults, tradeoffs, physical effects and unchanged contracts.
  Focused unit/host tests verify default/custom/invalid settings and DI mapping.
- Assumptions: None newly identified for this approved change. Existing TA-006
  text/identity approval and invalid TA-015 feasibility assumption remain intact.
  Guide synchronization was confirmed in the 2026-12-15 readiness review.

## TA-009 contract and approval evidence

Owner: [P1-07 / #5](https://github.com/AhmedAbdElbary/saveIt/issues/5);
affected tickets: [P1-06 / #10](https://github.com/AhmedAbdElbary/saveIt/issues/10),
[P1-31 / #34](https://github.com/AhmedAbdElbary/saveIt/issues/34).

- Approval evidence: On 2026-12-22, during review of
  [PR #71](https://github.com/AhmedAbdElbary/saveIt/pull/71), the user was shown
  D1-D6 and selected "Approve D1–D6 and record it in the register (Recommended)".
- D1, evaluation unit: one placement evaluation or one full-plan validation costs
  one evaluation, in both seed generation and local search. Demand expansion,
  candidate selection, pass/move starts, and the final re-stamp of an
  already-validated incumbent cost none.
- D2, move order: first improving move, then restart. Relocation to an existing
  bar is tried first; relocation to a new bar and splits follow, only for
  `WasteThenBars`.
- D3, checkpoints: check for a stop before each unit of work. At one checkpoint,
  `Cancelled` precedes `TimedOut`, which precedes `WorkBudgetExhausted`; the first
  stop latches. This is the solver's local ordering only. QD-027 still governs
  durable interruptions: the first durably recorded one wins.
- D4, clock: elapsed time comes from an injectable `TimeProvider`.
- D5, identity: `BoundedLocalSearch1D`, version `1.0.0`.
- D6, result invariants: result and plan metadata must match, evaluations stay
  within the work budget, and optimality is never claimed.

## TA-012 contract and approval evidence

Owner: [P1-09 / #12](https://github.com/AhmedAbdElbary/saveIt/issues/12);
affected tickets: [P1-13 / #17](https://github.com/AhmedAbdElbary/saveIt/issues/17),
[P1-14 / #20](https://github.com/AhmedAbdElbary/saveIt/issues/20),
[P1-16 / #15](https://github.com/AhmedAbdElbary/saveIt/issues/15),
[P1-18 / #24](https://github.com/AhmedAbdElbary/saveIt/issues/24),
[P1-08 / #11](https://github.com/AhmedAbdElbary/saveIt/issues/11),
[P1-36 / #39](https://github.com/AhmedAbdElbary/saveIt/issues/39).

- Approval evidence: User explicitly approved the TA-012 specification and its
  implementation plan on 2026-12-16 at 11:17 UTC for
  [P1-09 / #12](https://github.com/AhmedAbdElbary/saveIt/issues/12).
- Public states and sub-state representations: Retain the exact 6 public states
  (`Queued`, `Running`, `Succeeded`, `Failed`, `Cancelled`, `TimedOut`).
  Retry-pending jobs remain `Queued` with `ActiveAttemptId == null`,
  `AttemptCount` in `1..2`, `NextAttemptAtUtc != null` (`1s` then `5s`
  infrastructure backoff), and `IsUsageEligible` preserved from
  `InitialStartCommittedAtUtc != null`. Claimed-but-unstarted jobs remain
  `Queued` (transitioning to `Running` only when `CommitComputationStart`
  commits) with `ActiveAttemptId != null`, incremented `FenceToken`, active
  30s `LeaseExpiresAtUtc`, `AttemptStatus.Claimed`, and `StartedAtUtc == null`,
  leaving `IsUsageEligible` unchanged until start commits.
- No-live-lease finalizer ownership: A job has no live lease when
  `ActiveAttemptId == null` or `LeaseExpiresAtUtc <= utcNow`. Cancellation
  without a live lease converges atomically via immediate transaction
  finalization in `IJobCancellationPort` or worker poll recovery via
  `IJobRecoveryPort.TryFinalizeLeaseFreeInterruptionAsync`, incrementing
  `FenceToken`, closing any expired attempt honestly without inventing an
  attempt or execution duration, preserving `IsUsageEligible`, and never
  claiming another solver attempt.
- State/evidence and failure vocabulary: Separate `RawSolverTerminationReason?`
  from `CommittedTerminationReason`, track `SolverExecutionEvidence`
  (`NotStarted`, `Unknown`, `Executed`) with null `ExecutionDuration` when
  not `Executed`, preserve immutable problem/limit/owner/expanded-count/
  algorithm snapshots, and define `JobFailureReason` (`SolverFailed`,
  `WorkBudgetExhaustedWithoutPlan`, `InvalidCandidatePlan`,
  `InfrastructureRetriesExhausted`, `ValidationBudgetExhausted`).
- Segregated atomic ports: `IJobSubmissionPort`, `IJobExecutionLeasePort`,
  `IJobCancellationPort`, `IJobFinalizationPort`, `IJobRecoveryPort`, and
  `IJobQueryPort` in `CuttingOptimizer.Application.Jobs` express atomic
  capabilities without fake unimplemented methods in downstream adapters.
- Follow-through: Application lifecycle contracts, segregated ports, and
  focused `JobLifecycleTests` unit tests cover these rules; SQL predicates
  (TA-016), validation/finalization expiry policy (TA-017), and recovery
  classification mechanics (TA-018) remain with their owning tickets.

## TA-010 contract and approval evidence

Owner: [P1-08 / #11](https://github.com/AhmedAbdElbary/saveIt/issues/11);
affected tickets: [P1-17 / #19](https://github.com/AhmedAbdElbary/saveIt/issues/19),
[P1-18 / #24](https://github.com/AhmedAbdElbary/saveIt/issues/24),
[P1-35 / #38](https://github.com/AhmedAbdElbary/saveIt/issues/38),
[P1-36 / #39](https://github.com/AhmedAbdElbary/saveIt/issues/39).

- Approval evidence: User explicitly approved the TA-010 specification and
  the `#11` implementation scope on 2026-12-16 at 11:52 UTC, aligning
  `JobStatusResponse` strictly with `#12`'s `JobStatusSnapshot` fields.
- Envelopes and strict JSON: All v1 envelopes carry `schemaVersion: 1`,
  PascalCase domain/lifecycle enum names, exact lowercase unit symbols
  (`mm`/`cm`/`m`), exact decimal string request lengths, lossless `internalUnits`
  + formatted `displayValue` on individual result lengths, `Int64`
  `*InternalUnits` aggregate totals, and RFC 9457 `ApiProblemDetails`
  (`type: "urn:cutting-optimizer:error:<errorCode>"`, `schemaVersion`,
  `errorCode`, `errors[]`, `traceId?`) without stack/SQL leaks. Unknown JSON
  properties, duplicate JSON properties, comments, trailing commas, and
  explicit `null` on optional scalar/enum settings are rejected (`400`).
- Machine codes and field paths: Frozen `snake_case` envelope codes cover
  `400` (`validation_failed`, `invalid_json`, `missing_idempotency_key`,
  `invalid_idempotency_key`, `invalid_job_id`, `invalid_page_size`,
  `invalid_cursor`), `404` (`job_not_found`, `result_not_available`), `409`
  (`idempotency_key_conflict`, `job_not_terminal`, `job_state_conflict`), `413`
  (`payload_too_large`), and `503` (`persistence_unavailable`), with structured
  `ApiFieldError` codes and camelCase JSON field paths matching the submitted
  request hierarchy.
- Paging and `Idempotency-Key`: Deterministic sort order is
  `(createdAtUtc DESC, jobId DESC)`; `pageSize` defaults to `25` and rejects
  values outside `1..100` (`400 invalid_page_size`) without clamping; opaque
  unpadded base64url `v1|<utc-O>|<uuid-D>` cursors validate strictly (`400 invalid_cursor`).
  `Idempotency-Key` requires 1..128 printable non-whitespace ASCII (`0x21..0x7E`)
  characters with no trimming and ordinal comparison.
- Normalized request identity: Application computes a 64-char lowercase SHA-256
  fingerprint over length-prefixed UTF-8 canonical fields (`schemaVersion`,
  `unit`, trimmed `material`/`profile`, normalized internal-unit settings,
  optional explicit `requestedLimits`, and `StringComparer.Ordinal`-sorted
  demand rows). Omitted `requestedLimits` stay absent so changing server
  defaults never changes replay identity.
- Explicit non-approval boundary: Approval of TA-010 and `/api/v1` DTOs does
  **not** approve or decide the deferred portable configuration JSON file
  schema (TA-020 / `#21`). That contract was approved separately on
  `2026-12-22`; see [TA-020 contract and approval evidence](#ta-020-contract-and-approval-evidence).
- Follow-through: `CuttingOptimizer.Shared.Contracts.V1`,
  `CuttingOptimizer.Application.Jobs.RequestFingerprint`, and
  `CuttingOptimizer.Web.Contracts.V1` implement these DTOs, identity rules, and
  mappings, verified by `RequestFingerprintTests` and `ApiContractMappingTests`.

## TA-020 contract and approval evidence

Owner: [P1-19 / #21](https://github.com/AhmedAbdElbary/saveIt/issues/21);
affected tickets: [P1-20 / #22](https://github.com/AhmedAbdElbary/saveIt/issues/22),
[P1-34 / #36](https://github.com/AhmedAbdElbary/saveIt/issues/36).

- Approval evidence: User explicitly approved the `#21` portable settings JSON
  v1 decisions (`D1`–`D6`) on `2026-12-22` (`07:38–07:39 UTC`). See `QD-048`
  through `QD-050` in the [question and user-decision log](#question-and-user-decision-log).
  Live GitHub issue `#21` was verified with 0 comments and no additional
  constraints beyond the repository baseline.
- Historical boundary preserved: Approval of `/api/v1` DTOs
  ([P1-08 / #11](https://github.com/AhmedAbdElbary/saveIt/issues/11), `TA-010`)
  did **not** approve this file format; `TA-020` was resolved strictly by `#21`.
- Approved contract summary (full specification and golden cases in
  [docs/portable-settings-contract.md](portable-settings-contract.md)):
  - Length representation (`D1`, Option B): declared-unit exact decimal strings
    paired with required top-level `"unit"` (`"mm"`, `"cm"`, or `"m"`), reusing
    `TA-005` (`1,600` internal values/mm, `10 km` max, `LengthOperations.Parse`/`Format`).
  - Envelope and fields (`D2`, Option A): flat top-level `camelCase` object
    matching `/api/v1` field names (`schemaVersion`, `format`, `unit`,
    `stockLength`, `bladeWidth`, `kerfAccountingMode`,
    `actualCutBoundaryPolicy`, `startTrim`, `endTrim`, `minReusableRemnant`,
    `objective`, `requestedLimits`) with required discriminator
    `"format": "cutting-optimizer-settings"`. Optional fields omit to approved
    Domain defaults; explicit `null` is rejected. When `requestedLimits` is
    present, both `candidateEvaluations` (positive `Int64`) and `executionTime`
    (positive invariant `TimeSpan` `"c"` string) are required.
  - Strict parsing, versioning, migration, and export (`D3`–`D6`, Option A):
    strict UTF-8 without BOM, object root, case-sensitive keys, exact PascalCase
    enums and lowercase unit symbols, reject unknown/duplicate properties,
    comments, trailing commas, explicit `null`, `MaxDepth = 32`, and payloads
    over `1 MiB` (`1,048,576` bytes). Support JSON integer `schemaVersion: 1`
    only; reject missing/malformed/`<= 0`/`>= 2`. No automatic migration in
    Phase 1. Canonical export writes UTF-8 (no BOM), 2-space indented LF JSON,
    explicit physical/policy defaults, and omits `requestedLimits` unless
    explicitly configured.
  - Exclusions: no job demand, material/profile, results, preview samples,
    owner/auth data, DB settings, or server ceilings.
- Follow-through: Approval closes the `TA-020` specification gate only. It does
  **not** implement the serializer (`#22` / P1-20) or approve a file-upload HTTP
  endpoint (`TA-021` / `#36` / P1-34 is tracked separately below).

## TA-021 contract and approval evidence

Owner: [P1-34 / #36](https://github.com/AhmedAbdElbary/saveIt/issues/36);
affected tickets: [P1-20 / #22](https://github.com/AhmedAbdElbary/saveIt/issues/22),
[P1-23 / #26](https://github.com/AhmedAbdElbary/saveIt/issues/26).

- Approval evidence: User authorized proceeding with best judgment on
  `2026-12-22 08:26 UTC`; Developer 2 (Neon) approved Option A for `#36`
  (plan `v1`, base `515f8a69a18474c76cb34da856ec082fb87c9273`).
- Approved transport (in-circuit Blazor handoff, no new HTTP endpoint):
  - **Import:** Native `<InputFile>` inside `CuttingOptimizer.Ui`
    `SettingsFileActions.razor` with two-layer 1 MiB (`1,048,576` bytes) cap:
    pre-flight `file.Size > PortableSettingsConstants.MaxFileSizeBytes`
    rejection before `OpenReadStream` (zero bytes streamed over SignalR), plus
    `OpenReadStream(maxAllowedSize: PortableSettingsConstants.MaxFileSizeBytes + 1)`
    fed directly into `IPortableSettingsSerializer.ImportAsync(...)`. Default
    SignalR `MaximumReceiveMessageSize` is **not** globally increased.
  - **Export:** Canonical UTF-8 bytes from `IPortableSettingsSerializer.Export`
    downloaded via a colocated ES module
    (`./_content/CuttingOptimizer.Ui/Components/Settings/SettingsFileActions.razor.js`)
    using `Blob` + temporary `<a download="cutting-optimizer-settings.json">`
    and deferred `URL.revokeObjectURL`.
- Reusability: Keeps `CuttingOptimizer.Ui` free of `Infrastructure`/`Web`
  dependencies (`TA-040`) and preserves transient in-memory draft semantics
  (zero database profiles, zero `localStorage`/`sessionStorage`).

## TA-039 contract and approval evidence

Owner: [P1-08 / #11](https://github.com/AhmedAbdElbary/saveIt/issues/11) and
[P1-09 / #12](https://github.com/AhmedAbdElbary/saveIt/issues/12);
affected tickets: [P1-10 / #14](https://github.com/AhmedAbdElbary/saveIt/issues/14),
[P1-13 / #17](https://github.com/AhmedAbdElbary/saveIt/issues/17).

- Approval evidence: User explicitly approved both TA-039 decisions on
  2026-12-16: Decision 1 at 12:49 UTC (per-job `AttemptId` uniqueness across
  full retry history) and Decision 2 at 12:50 UTC (`TransitionFailureReason.DuplicateAttemptId`
  and validation precedence).
- Attempt identity uniqueness: `AttemptId` must be unique across the entire
  attempt history of a logical job, including retries after both pre-start and
  post-start crashes. `OptimizationJobState.TryClaimAttempt` enforces uniqueness
  via `TransitionResult` right after the `RetryBudgetExhausted` check
  (preserving precedence: empty-ID, terminal, pending interruption, state,
  backoff, retry budget, then `DuplicateAttemptId`) without silently generating
  replacement IDs. On rejection, state, history, attempt count, fence token,
  lease, retry schedule, and usage eligibility remain unchanged.
- Downstream persistence follow-through: [P1-10 / #14](https://github.com/AhmedAbdElbary/saveIt/issues/14)
  and [P1-13 / #17](https://github.com/AhmedAbdElbary/saveIt/issues/17) must
  enforce database-level uniqueness of `AttemptId` within a logical job alongside
  claim predicates.
- Follow-through: `JobLifecycleState.TryClaimAttempt` and `TransitionFailureReason.DuplicateAttemptId`
  implement the Application guard, verified by `JobLifecycleTests` and
  `ApiContractMappingTests`.

## TA-040 contract and approval evidence

### Phase B decisions for [#63](https://github.com/AhmedAbdElbary/saveIt/issues/63)

Approved 2026-12-23 in the Phase B planning session, before implementation:

- The user delegated serializer selection and approved the plan to compile only
  `PortableSettingsJsonSerializer.cs` as a linked browser adapter source. Guard
  this exception; no Infrastructure assembly reference or TA-003 graph change.
- The user approved a shared async search path with the synchronous interface
  unchanged. Yield within search, not just at entry, preserving TA-009 accounting.
- The user approved one transient `/` and `/optimize` workspace. Demand has
  explicit units independent of settings. Lock inputs during search, cancel on
  disposal, clear stale results on edits and clear local state on reload. Print
  only validated plans and preserve interrupted status. Label browser ceilings.
  The user also approved host-specific preview wording and an import-busy
  notification so runs cannot start while a settings file is being read.
- During [PR #83](https://github.com/AhmedAbdElbary/saveIt/pull/83) follow-up,
  the user approved 50 bars per screen page and compact text printing of all
  bars above that size. This bounds displayed bar diagrams without dropping
  validated placements, including those retained after interruption.
- The user approved scoped guide synchronization, the app-managed branch name
  exception and the planned size. No permission to deploy or change issue state.

Owner: [P1-38 / #63](https://github.com/AhmedAbdElbary/saveIt/issues/63);
other affected ticket: [P1-01 / #3](https://github.com/AhmedAbdElbary/saveIt/issues/3) (`TA-003`).

- Scope and placement approval (`2026-12-16`): User approved adding `P1-38` as
  an additive post-integration Phase 1 deliverable for standalone GitHub Pages
  compatibility via a static Blazor WebAssembly edition reusing
  `CuttingOptimizer.Domain` and `CuttingOptimizer.Application` directly
  in-browser (zero ASP.NET Core backend, PostgreSQL 18, or authoritative
  billing/usage dependency). Server-hosted Phase 1 (`CuttingOptimizer.Web`,
  PostgreSQL 18, durable jobs, `/api/v1`, usage records) remains intact, and
  `P1-38 / #63` does **not** block Batch 1, Batch 2, or server-side final
  acceptance [P1-33 / #37](https://github.com/AhmedAbdElbary/saveIt/issues/37).
- Implementation approvals (`2026-12-16 18:12 UTC`):
  1. **`TA-003` project-reference matrix expansion:** Add `CuttingOptimizer.Ui`
     (`Microsoft.NET.Sdk.Razor` -> `CuttingOptimizer.Application` +
     `CuttingOptimizer.Domain`) and `CuttingOptimizer.Web.Wasm`
     (`Microsoft.NET.Sdk.BlazorWebAssembly` -> `CuttingOptimizer.Ui` +
     `CuttingOptimizer.Application` + `CuttingOptimizer.Domain`), add
     `CuttingOptimizer.Ui` reference to `CuttingOptimizer.Web`, keep `Domain`
     and `Shared` dependency-free, and update `ProjectReferenceBoundaryTests`
     and `CompiledLayerDependencyTests` in `CuttingOptimizer.ArchitectureTests`
     to enforce all 11 projects (8 production, 3 test) and forbid
     `Persistence`, `Infrastructure`, `Web`, EF Core, `Npgsql`, and ASP.NET Core
     server-hosting dependencies in `CuttingOptimizer.Ui` and
     `CuttingOptimizer.Web.Wasm`.
  2. **Client-side execution budget & cooperative yielding:** Bounded browser
     limits within server ceilings (`250,000` default candidate evaluations,
     `10s` client search budget), cooperative `Task.Yield()` checkpoints so
     cancellation stays responsive on the browser UI thread, persistent
     "Local Browser Mode" disclosure, and truthful `OptimalityProven = false` +
     termination metadata.
  3. **Browser-local cut-sheet output:** Browser-native `@media print`
     HTML/SVG cut sheet (`window.print()` / Save as PDF) without server PDF
     endpoints or SkiaSharp WASM native binaries.
  4. **GitHub Pages publish workflow:** `.github/workflows/pages.yml` using
     pinned `.NET SDK 10.0.403`, `--locked-mode` restore, Release publish with
     `<base href="/saveIt/" />` transform, `404.html` SPA fallback, and
     `.nojekyll`, originally gated on `workflow_dispatch` while
     `AhmedAbdElbary/saveIt` had `private: true` and `has_pages: false`.
     Updated under [P1-40 / #101](https://github.com/AhmedAbdElbary/saveIt/issues/101)
     (2026-12-28): the repository is now public (`private: false`) with
     `has_pages: true`, GitHub Pages `build_type` is switched from `legacy` to
     `workflow`, the `github-pages` environment deployment branch policy permits
     both `develop` and `main`, and `deploy-pages` runs automatically on push
     to `develop`/`main` as well as `workflow_dispatch`.
- Phase A vs Phase B follow-through: Phase A scaffolds `CuttingOptimizer.Ui`,
  `CuttingOptimizer.Web.Wasm`, updated `CuttingOptimizer.ArchitectureTests`,
  static-bundle verification tests, and `.github/workflows/pages.yml` against
  the 8-ticket Shared Foundation (`Domain` + `Application`). Phase B integrates
  the Carbon UI shell (`#23`), live preview (`#25`, `#27`), portable settings
  JSON (`#22`, `#36`), bounded yielding 1D solver (`#5`), and browser print cut
  sheet once those prerequisites land on `develop`.

## TA-023 contract and approval evidence

Owner: [P1-21 / #27](https://github.com/AhmedAbdElbary/saveIt/issues/27);
affected ticket: [P1-24 / #25](https://github.com/AhmedAbdElbary/saveIt/issues/25).

- Approval evidence: User authorized proceeding with recommended Option A on
  2026-12-22 at 08:26 UTC for [P1-21 / #27](https://github.com/AhmedAbdElbary/saveIt/issues/27)
  (base `develop` SHA `1321625e7f2d23909f4aa33dcaaaa3d2b04cbf49`).
- Request contract (`PreviewRequest`): `{ schemaVersion: 1, inputRevision (required non-negative Int64), unit, settings (JobSettingsRequest verbatim), activeSetting? (10 valid camelCase setting keys), sampleDemand (required non-empty DemandRowRequest[]), sampleLabel? }`.
  No `Idempotency-Key` header is required; `ownerId` is rejected as
  `unknown_property`; `TrustedOwnerContext` is not injected.
- Sample bounds (`PreviewLimits`): Fixed `MaxSampleRows = 20` and
  `MaxExpandedSamplePieces = 32` (capped by `ServerLimits.Demand` when stricter),
  plus the shared 1 MiB HTTP request body limit (`#38`). Exceeding any cap
  returns `400 validation_failed` with field code `limit_exceeded`; no silent
  truncation or substitution. `OptimizationLimitsOptions` remains unchanged.
- Evaluation & HTTP status: Structurally invalid JSON/settings/sample/policy/caps
  return `400`/`413`/`415` using the frozen `#11` `ApiProblemDetails` schema
  unchanged. Structurally valid settings and sample demand evaluate sequentially
  in declared order on a single stock bar via `CuttingBar.EvaluatePlacement`.
  If a piece does not fit, the endpoint returns `200 OK` with
  `evaluationStatus: "Infeasible"`, marking that piece `Infeasible` with its
  `PlacementFailureReason`, marking remaining pieces `NotEvaluated`, and
  preserving exact accounting for already-placed pieces.
- Response contract (`PreviewResponse`): Echoes `inputRevision`; sets
  `isIllustrative: true` and `isOptimizationResult: false`; includes
  `effectiveSettings`, `effectiveLimits`, `sampleDemand`, `placements`, `bar`,
  `segments` (with `BladeOverhang` starting at `stockLength` and excluded from
  `accountedMaterialLength`), `textSummary`, `settingFeedback` (all 10 settings),
  `objectiveWorkedComparison` (`60/35` on `100 mm`, `isComputedOptimum: false`),
  and `boundaryPolicyExample` (`100/3/99`).
- Isolation (`TA-022`) & shared HTTP reuse (`TA-036`): `PreviewEvaluator`
  depends only on `Domain` and `ServerLimits` (no optimizer, `IJob*`, usage, or
  persistence ports). `POST /api/v1/preview` consumes `#38`'s
  `ApiV1EndpointBinding` and `#11`'s strict JSON/mapping helpers (shared via
  `internal` helper reuse in `JobRequestMapper` and `ApiJsonSerialization`).
- Follow-through: `CuttingOptimizer.Application.Preview`,
  `CuttingOptimizer.Shared.Contracts.V1.PreviewContracts`,
  `CuttingOptimizer.Web.Contracts.V1.PreviewContractMapper`,
  `CuttingOptimizer.Web.Http.PreviewEndpoints`, `PreviewEvaluatorTests`, and
  `PreviewEndpointTests` implement and verify this contract. UI rendering
  remains scoped to [P1-24 / #25](https://github.com/AhmedAbdElbary/saveIt/issues/25).

## TA-029 contract and approval evidence

Owner: [P1-27 / #32](https://github.com/AhmedAbdElbary/saveIt/issues/32);
closure and Linux CI verification: [P1-39 / #86](https://github.com/AhmedAbdElbary/saveIt/issues/86).

- Approval evidence:
  - Font & failure-mode contract (`2026-12-22 08:26 UTC`, `#32` / [PR #73](https://github.com/AhmedAbdElbary/saveIt/pull/73)):
    user approved embedded IBM Plex Sans (`@ibm/plex-sans@1.3.6`, Regular + Bold,
    SIL OFL-1.1) with `OFL-1.1.txt` / `THIRD-PARTY-NOTICES.md`, zero host-font
    fallback, and explicit `CutSheetRenderingException` naming uncovered Unicode
    code points.
  - Phase 1 script-boundary decision (`2026-12-28`, `#86`, `QD-051`): user
    selected **Option A** — accept and document the Phase 1 bundled-font script
    boundary (IBM Plex Sans Regular + Bold covering Extended Latin, Cyrillic,
    and Greek), keeping explicit `CutSheetRenderingException`
    (`500 report_rendering_failed` via `#33` / [PR #94](https://github.com/AhmedAbdElbary/saveIt/pull/94))
    on uncovered Unicode code points (e.g., CJK `U+92FC`), with zero new NuGet
    or font packages. Multi-script fallback fonts and HarfBuzz shaping remain
    deferred post-Phase 1.
- Linux CI verification (`ubuntu-24.04`):
  - [PR #73](https://github.com/AhmedAbdElbary/saveIt/pull/73) merge `develop` CI
    [run 51061297355](https://github.com/AhmedAbdElbary/saveIt/actions/runs/51061297355)
    (`build-and-test` `success`, `libSkiaSharp.so` native-asset load +
    font-free `SkiaCutSheetPdfRendererTests`).
  - [PR #94](https://github.com/AhmedAbdElbary/saveIt/pull/94) merge `develop` CI
    [run 52033843549](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52033843549)
    (`build-and-test` + `browser-and-a11y` `success`).
  - [PR #100](https://github.com/AhmedAbdElbary/saveIt/pull/100) merge `develop` CI
    [run 52266460083](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52266460083)
    (`build-and-test` + `browser-and-a11y` `success`, full browser-to-PDF
    `PdfPig` verification confirming `IBMPlexSans`).
- Follow-through: `TA-006` continues to permit arbitrary valid Unicode scalars
  (up to 128 code points) in `material`/`profile`; PDF rendering explicitly
  rejects code points outside the bundled IBM Plex Sans coverage until
  post-Phase 1 multi-script shaping is approved.

## TA-030 contract and approval evidence

Owner: [P1-28 / #33](https://github.com/AhmedAbdElbary/saveIt/issues/33);
affected ticket: [P1-31 / #34](https://github.com/AhmedAbdElbary/saveIt/issues/34).

- Approval evidence: User explicitly approved the `TA-030` PDF rendering
  caching, resource bounds, download headers, and redacted error-code policy
  prior to implementing [P1-28 / #33](https://github.com/AhmedAbdElbary/saveIt/issues/33).
- Approved policy:
  1. **No server-side PDF byte cache:** Render fresh from the committed
     historical snapshot on every request and emit `Cache-Control: no-store`.
  2. **Separate startup-validated bounds (`ReportRenderingOptions`):**
     Distinct from `OptimizationLimits`, with defaults
     `MaxConcurrentRenders = 2`, `AcquireWaitTimeout = 2s`,
     `RenderTimeout = 10s`, and `MaxPdfBytes = 26_214_400` (25 MiB).
  3. **Safe download headers and output validation:** Return
     `Content-Type: application/pdf`,
     `Content-Disposition: attachment; filename="cut-sheet-{jobId:D}.pdf"`
     (via `CutSheetPdfDocument.BuildSuggestedFileName(jobId)`),
     `X-Content-Type-Options: nosniff`, and `Cache-Control: no-store` only after
     verifying non-empty output within `MaxPdfBytes` starting with `%PDF-`.
  4. **Redacted Problem Details error codes (`ApiContractConstants.ErrorCodes`):**
     `500 report_rendering_failed` (on `CutSheetRenderingException`, uncovered
     glyphs, native/font failures, or invalid/oversized PDF output),
     `504 report_render_timeout` (cooperative render timeout caught before
     global exception mapping so `ApiProblemDetailsMapper.IsPersistenceUnavailable`
     never misclassifies it as `503 persistence_unavailable`), and
     `503 report_renderer_busy` (concurrency semaphore acquire wait timeout).
- Follow-through: `JobCutSheetReportService`, `ReportRenderingOptions`,
  `ReportEndpoints` (`GET /api/v1/jobs/{id}/report.pdf`),
  `ApiContractConstants.ErrorCodes`, `JobCutSheetReportServiceTests`, and
  `ReportEndpointsIntegrationTests`.

## Execution clarifications approved 2026-12-15

The user explicitly approved these decisions individually during the ticket
readiness review. They specify contracts, not evidence of implementation.

- TA-003, [#11](https://github.com/AhmedAbdElbary/saveIt/issues/11): Web maps
  Shared DTOs to/from Application contracts; Application owns normalized request
  identity. Exercise mapping in IntegrationTests. No new reference or route.
- TA-008, [#10](https://github.com/AhmedAbdElbary/saveIt/issues/10) and
  [#5](https://github.com/AhmedAbdElbary/saveIt/issues/5): the small optimizer
  interface and in-house implementation belong in Application, accessible to
  UnitTests under TA-003. Domain owns the cutting rules. TA-009 was
  approved separately on 2026-12-22.
- TA-007, [#4](https://github.com/AhmedAbdElbary/saveIt/issues/4): immutable
  ordered used bars and placements, identified by ordinal line ID and zero-based
  instance index. Replay through `CuttingBar`; reject missing/duplicate instances
  or mismatched totals. Equal two-component scores tie; the solver keeps the
  first candidate in deterministic order. No third ranking criterion.
- TA-007, [#12](https://github.com/AhmedAbdElbary/saveIt/issues/12) and
  [#20](https://github.com/AhmedAbdElbary/saveIt/issues/20): #4 owns raw
  `Completed`, `WorkBudgetExhausted`, `Cancelled`, `TimedOut`, `Failed`; absent
  if not reported. #12 owns durable outcome, effective execution limits and
  attempt evidence. #20 preserves raw evidence when committing a different
  winner. Heuristic completion never proves optimality. TA-010 and TA-012
  remain separate decisions.

## TA-004 and TA-014 contract and approval evidence

Owner: [P1-11 / #13](https://github.com/AhmedAbdElbary/saveIt/issues/13) (`TA-014`);
package compatibility shared with [P1-01 / #3](https://github.com/AhmedAbdElbary/saveIt/issues/3) (`TA-004`).

- Approval evidence: User explicitly approved the `TA-004` package/image pins
  and `TA-014` fixture/local-setup design on `2026-12-22 07:38 UTC` for
  [P1-11 / #13](https://github.com/AhmedAbdElbary/saveIt/issues/13).
- `TA-004` verified pins for `CuttingOptimizer.IntegrationTests`:
  `Testcontainers.PostgreSql` `4.17.0` (`net10.0`, MIT), `Npgsql` `10.0.4`
  (`net10.0`, PostgreSQL license, aligning with `Npgsql.EntityFrameworkCore.PostgreSQL`
  `10.0.4` for `#14`), and digest-pinned image
  `postgres:18.7-alpine@sha256:8b91ad9fee480dd9c050dd82285299bd6922db2a7cf19afb00fdb936ec561ce5`.
- `TA-014` fixture design: collection-scoped `PostgreSqlContainerFixture` +
  per-test isolated `PostgresTestDatabase` (`co_test_<guid>`), explicit
  `InvalidOperationException` on unavailable Docker (never silent skip/pass),
  `ControlledTimeProvider` and `PostgresFaultSeam` / `DeterministicCheckpointBarrier`
  kept in `CuttingOptimizer.IntegrationTests` (zero `src/` edits), and local
  developer PostgreSQL 18 setup documented in [development.md](development.md#postgresql-18-integration-fixtures-and-local-setup-p1-11--13)
  without premature `Web` connection-string configuration until `#14`.
- Follow-through: Verified on Windows with SDK `10.0.403` and Docker Desktop
  `4.99.0` (`PostgreSqlFixtureTests`: 10/10 passed; solution suite: 9 architecture,
  273 unit, 80 integration tests passed; 0 warnings/errors). The `#23` package
  pins under `TA-004` are recorded in the index below.

## TA-034 contract and approval evidence

Owner: [P1-32 / #30](https://github.com/AhmedAbdElbary/saveIt/issues/30).

- Approval evidence: User approved all six operational decisions on `2026-12-27`
  for [P1-32 / #30](https://github.com/AhmedAbdElbary/saveIt/issues/30) (base
  `develop` SHA `472db06`), refining `QD-032` without authorizing live host
  provisioning or public ingress:
  1. **Secret injection:** Docker Compose `secrets:` mounted read-only at
     `/run/secrets/` (`POSTGRES_PASSWORD_FILE` for PostgreSQL;
     `CO_CONNECTION_STRING_FILE` for `CuttingOptimizer.Web` with fail-fast
     startup validation if configured, blank, missing, or empty). `.env`
     (gitignored; `.env.example` committed) holds non-secret settings only.
  2. **Health and readiness:** `src/CuttingOptimizer.Web/Http/HealthEndpoints.cs`
     outside `/api/v1` exposes `GET /health/live` (`200` `{"status":"Healthy"}`)
     and `GET /health/ready` (`NpgsqlDataSource` + `SELECT 1` with 2s timeout;
     redacted `200` `{"status":"Healthy"}` or `503` `{"status":"Unhealthy"}`,
     zero SQL/connection/stack leaks).
  3. **Explicit migration:** One-shot `--migrate` CLI flag in `Program.cs`
     runs `Database.MigrateAsync()` without starting Kestrel or
     `DurableJobWorker`, invoked via `docker compose --profile ops run --rm migrate`.
     Web startup never auto-migrates.
  4. **Backup and restore:** `pg_dump -Fc -Z 6 --no-owner --no-privileges` and
     `pg_restore --single-transaction --no-owner --no-privileges` verified
     against a fresh isolated database with SHA-256 and `jobs`/`job_attempts`/
     `job_results`/`job_usage_records` row-count parity checks.
  5. **Private-access topology and runtime:** Multi-stage Linux `Dockerfile`
     (`mcr.microsoft.com/dotnet/sdk:10.0.403` -> glibc
     `mcr.microsoft.com/dotnet/aspnet:10.0`, non-root `app`, `--locked-mode`
     restore, zero Node/npm stage, zero host fonts); `compose.yaml` pins
     `postgres:18.7-alpine@sha256:8b91ad9fee480dd9c050dd82285299bd6922db2a7cf19afb00fdb936ec561ce5`
     on an internal-only network with zero published host ports and volume at
     `/var/lib/postgresql`; single-replica `app` bound strictly to
     `127.0.0.1:${APP_PORT:-8080}:8080` with `ALLOWED_HOSTS=localhost;127.0.0.1`,
     named volume for `/home/app/.aspnet/DataProtection-Keys`, and
     `UseHttpsRedirection()` enabled by default unless explicitly opted out via
     `CuttingOptimizer:DisableHttpsRedirection=true` in the HTTP-only Compose
     container.
  6. **Documentation and tests:** `.dockerignore`, `.env.example`, `.gitignore`
     updates, `HealthEndpointsTests`, [deployment-and-recovery.md](deployment-and-recovery.md),
     and `development.md` connection-string correction
     (`ConnectionStrings:CuttingOptimizer`). Full-UI acceptance remains with
     [P1-33 / #37](https://github.com/AhmedAbdElbary/saveIt/issues/37).
- Follow-through: Implemented and verified via locked restore, Release build,
  `ArchitectureTests`, `HealthEndpointsTests`, and isolated Docker Compose
  smoke (`-p saveit-smoke-p132`) covering build, port isolation, idempotent
  migrations, health probes, job submission, restart recovery, cancellation,
  and backup/restore parity.

## Current ticket reference state

All 37 core Phase 1 work issues, the additive post-integration GitHub Pages issue ([P1-38 / #63](https://github.com/AhmedAbdElbary/saveIt/issues/63)), and the additive Batch 2 follow-up closure issue ([P1-39 / #86](https://github.com/AhmedAbdElbary/saveIt/issues/86)) have been created and are indexed in the
[implementation plan](phase-1-implementation-plan.md) and its live GitHub tracker.
The links in each row below are actual issue numbers verified from GitHub;
planning IDs remain visible so they cannot be confused with issue numbers.
Approval/verification statuses remain unchanged by issue creation.

## Assumptions and scoped-choice index

| ID | Owner / affected plan tickets | Statement or unresolved choice | Status | Required resolution/evidence |
| --- | --- | --- | --- | --- |
| TA-001 | [P1-00 / #7](https://github.com/AhmedAbdElbary/saveIt/issues/7); all downstream tickets | Local revised documents can be read by independent GitHub agents before they are published. | Invalid assumption | Initial publication 41da746; 408785d updated the guide and roadmap for PostgreSQL. Verify subsequent decisions against the execution revision and live tracker, never an unpublished checkout. |
| TA-002 | [P1-00 / #7](https://github.com/AhmedAbdElbary/saveIt/issues/7); all downstream tickets | Synchronizing only PostgreSQL/files-only wording is sufficient to reconcile the old specifications. | Invalid assumption | Synchronize all approved decisions, including units, budgets, interruption precedence, heuristic, API, Carbon, PDF, and deployment. Older open-decision lists must not reopen settled choices. |
| TA-003 | [P1-01 / #3](https://github.com/AhmedAbdElbary/saveIt/issues/3); [P1-08 / #11](https://github.com/AhmedAbdElbary/saveIt/issues/11), [P1-10 / #14](https://github.com/AhmedAbdElbary/saveIt/issues/14), [architecture tests / #61](https://github.com/AhmedAbdElbary/saveIt/issues/61), [P1-38 / #63](https://github.com/AhmedAbdElbary/saveIt/issues/63) | The complete permitted project-reference matrix is already specified by the high-level dependency direction. | Approved | The user approved the exact P1-01 matrix in that implementation session: Domain→none; Application→Domain; Persistence→Application+Domain; Infrastructure→Application+Domain; Web→Application+Persistence+Infrastructure+Shared; Shared→none; UnitTests→Domain+Application; IntegrationTests→Web+Persistence+Infrastructure+Shared. Under #61 (2026-12-16), the user approved adding ArchitectureTests→Domain+Application+Persistence+Infrastructure+Web+Shared. Under #63 / TA-040 (2026-12-16 18:12 UTC), the user approved adding `CuttingOptimizer.Ui`→Application+Domain, `CuttingOptimizer.Web.Wasm`→Ui+Application+Domain, adding `Ui` to `Web`, and updating `ArchitectureTests` across all 11 projects. |
| TA-004 | [P1-01 / #3](https://github.com/AhmedAbdElbary/saveIt/issues/3); [P1-11 / #13](https://github.com/AhmedAbdElbary/saveIt/issues/13), [P1-22 / #23](https://github.com/AhmedAbdElbary/saveIt/issues/23), [P1-27 / #32](https://github.com/AhmedAbdElbary/saveIt/issues/32), [P1-39 / #86](https://github.com/AhmedAbdElbary/saveIt/issues/86), [P1-33 / #37](https://github.com/AhmedAbdElbary/saveIt/issues/37) | Exact selected SDK/package/native-asset versions are compatible with the approved toolchain. | Verified fact | All Phase 1 SDK/NuGet/npm/container pins (`10.0.403`, `SkiaSharp` `4.159.0` + `Linux.NoDependencies`, `PdfPig` `0.1.16`, `Testcontainers.PostgreSql` `4.17.0`, `Npgsql` `10.0.4`, `postgres:18.7-alpine@sha256:8b91ad9fee480dd9c050dd82285299bd6922db2a7cf19afb00fdb936ec561ce5`, `@carbon/styles` `1.122.0`, `@carbon/icons` `11.94.0`, `sass` `1.109.0`, `@ibm/plex-sans` `2.0.0`, `@ibm/plex-mono` `2.5.0`, `Microsoft.Playwright` `1.66.1`, `Deque.AxeCore.Playwright` `4.14.0`) verified on Windows (SDK `10.0.403`) and `ubuntu-24.04` CI at `c7bd80d` ([run 52291065241](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52291065241): 977/977 passed; [Pages run 52291065204](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52291065204): success). Advisory note: `Dockerfile` runtime stage uses `mcr.microsoft.com/dotnet/aspnet:10.0` (floating patch tag). |
| TA-005 | [P1-02 / #8](https://github.com/AhmedAbdElbary/saveIt/issues/8); [P1-08 / #11](https://github.com/AhmedAbdElbary/saveIt/issues/11), [P1-23 / #26](https://github.com/AhmedAbdElbary/saveIt/issues/26) | Accepted decimal syntax and formatting details beyond exact mm/cm/m conversion are settled. | Approved | User approved the strict grammar with "proceed" on 2026-11-03 at 10:39 UTC and the exact formatting contract with "yes" at 10:47 UTC in the #8 / PR #49 conversation. See [TA-005 contract and evidence](#ta-005-contract-and-approval-evidence); verification results belong in the PR handoff. |
| TA-006 | [P1-03 / #6](https://github.com/AhmedAbdElbary/saveIt/issues/6); [P1-08 / #11](https://github.com/AhmedAbdElbary/saveIt/issues/11) | Identifier/text grammar, casing/whitespace handling, Unicode counting, and validator structure require explicit decisions beyond maximum lengths. | Approved | The 2026-11-04 user conversation approves names/IDs, Unicode code-point limits, base-validator variations, and folder structure. See [TA-006 contract and evidence](#ta-006-contract-and-approval-evidence). This does not approve HTTP error vocabulary or additional control-character filtering. |
| TA-007 | [P1-05 / #4](https://github.com/AhmedAbdElbary/saveIt/issues/4); [P1-06 / #10](https://github.com/AhmedAbdElbary/saveIt/issues/10), [P1-07 / #5](https://github.com/AhmedAbdElbary/saveIt/issues/5), [P1-08 / #11](https://github.com/AhmedAbdElbary/saveIt/issues/11), [P1-09 / #12](https://github.com/AhmedAbdElbary/saveIt/issues/12), [P1-14 / #20](https://github.com/AhmedAbdElbary/saveIt/issues/20) | Allocation identity, tie behavior and raw versus committed evidence need one coordinated contract. | Approved | [User decisions](#execution-clarifications-approved-2026-12-15); preserve both reasons when cancellation overrides completion. |
| TA-008 | [P1-06 / #10](https://github.com/AhmedAbdElbary/saveIt/issues/10); [P1-07 / #5](https://github.com/AhmedAbdElbary/saveIt/issues/5), [P1-01 / #3](https://github.com/AhmedAbdElbary/saveIt/issues/3) | Optimizer placement must permit focused UnitTests without new project references. | Approved | [User decision](#execution-clarifications-approved-2026-12-15): Application interface and implementation. |
| TA-009 | [P1-07 / #5](https://github.com/AhmedAbdElbary/saveIt/issues/5); [P1-06 / #10](https://github.com/AhmedAbdElbary/saveIt/issues/10), [P1-31 / #34](https://github.com/AhmedAbdElbary/saveIt/issues/34) | Candidate-evaluation counting, seed accounting, move enumeration, and cancellation checkpoints are completely specified by the numeric budget. | Approved | User approved D1-D6 on 2026-12-22. See [TA-009 contract and approval evidence](#ta-009-contract-and-approval-evidence). |
| TA-010 | [P1-08 / #11](https://github.com/AhmedAbdElbary/saveIt/issues/11); [P1-17 / #19](https://github.com/AhmedAbdElbary/saveIt/issues/19), [P1-18 / #24](https://github.com/AhmedAbdElbary/saveIt/issues/24) | Paging cursors/defaults/caps, exact response envelopes, key limits, and machine-error vocabulary are fully frozen. | Approved | User approved the TA-010 API specification on 2026-12-16 at 11:52 UTC for [#11](https://github.com/AhmedAbdElbary/saveIt/issues/11). See [TA-010 contract and approval evidence](#ta-010-contract-and-approval-evidence). Does not approve portable JSON schema (TA-020). |
| TA-011 | [P1-09 / #12](https://github.com/AhmedAbdElbary/saveIt/issues/12); [P1-08 / #11](https://github.com/AhmedAbdElbary/saveIt/issues/11), [P1-17 / #19](https://github.com/AhmedAbdElbary/saveIt/issues/19) | Job/attempt/usage mappings can be implemented before their underlying state/evidence contracts exist. | Invalid assumption | Correct contract ownership/dependencies or defer those mappings to their owner; demonstrate compiling interfaces without invented sibling types. |
| TA-012 | [P1-09 / #12](https://github.com/AhmedAbdElbary/saveIt/issues/12); [P1-13 / #17](https://github.com/AhmedAbdElbary/saveIt/issues/17), [P1-14 / #20](https://github.com/AhmedAbdElbary/saveIt/issues/20), [P1-16 / #15](https://github.com/AhmedAbdElbary/saveIt/issues/15), [P1-18 / #24](https://github.com/AhmedAbdElbary/saveIt/issues/24) | Retry-pending and claimed-but-not-started jobs need no explicit representation/convergence rule. | Approved | User approved the TA-012 lifecycle specification on 2026-12-16 at 11:17 UTC for [#12](https://github.com/AhmedAbdElbary/saveIt/issues/12). See [TA-012 contract and approval evidence](#ta-012-contract-and-approval-evidence). |
| TA-013 | [P1-10 / #14](https://github.com/AhmedAbdElbary/saveIt/issues/14); [P1-12 / #18](https://github.com/AhmedAbdElbary/saveIt/issues/18), [P1-13 / #17](https://github.com/AhmedAbdElbary/saveIt/issues/17), [P1-14 / #20](https://github.com/AhmedAbdElbary/saveIt/issues/20) | Relational/JSONB layout, indexes, query adapters, and shared test seeding are implied by an EF migration. | Approved | Implemented and merged in [PR #76](https://github.com/AhmedAbdElbary/saveIt/pull/76) (`bc12abb`) as approved for `#14`: dedicated `jobs`, `job_attempts` (composite PK `(job_id, attempt_id)` enforcing `TA-039`), `job_usage_records`, and `job_results` tables, deferred circular `fk_jobs_active_attempt`, `ON DELETE RESTRICT` FKs, `xmin` optimistic concurrency, `ix_jobs_list_keyset (created_at_utc DESC, job_id DESC)`, and `SnapshotJsonSerializer`. Verified in `PostgreSqlSchemaMigrationTests` and `PostgreSqlSchemaConstraintsAndRoundTripTests` (`CI` [run 52291065241](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52291065241)). |
| TA-014 | [P1-11 / #13](https://github.com/AhmedAbdElbary/saveIt/issues/13) | Integration fixture lifetime/isolation and local PostgreSQL setup are already implemented. | Approved | User approved the P1-11 fixture design and doc-only local PG 18 setup on 2026-12-22 07:38 UTC. Implemented `PostgreSqlContainerFixture`, `PostgresTestDatabase`, `ControlledTimeProvider`, and `PostgresFaultSeam` in `CuttingOptimizer.IntegrationTests`, documented isolated local dev PG 18 setup in [development.md](development.md#postgresql-18-integration-fixtures-and-local-setup-p1-11--13), and verified all 10 `PostgreSqlFixtureTests` and full solution tests on Windows + Docker Desktop 4.99.0. |
| TA-015 | [P1-12 / #18](https://github.com/AhmedAbdElbary/saveIt/issues/18); [P1-03 / #6](https://github.com/AhmedAbdElbary/saveIt/issues/6), [P1-04 / #9](https://github.com/AhmedAbdElbary/saveIt/issues/9) | Structural validation alone proves a piece fits a fresh bar under the selected kerf policy. | Invalid assumption | Compose structural validation with shared fresh-bar accounting. Test 99 on 100 with 3 kerf/full policy and conservative 100 on 100 before acceptance, with no job/eligibility. |
| TA-016 | [P1-13 / #17](https://github.com/AhmedAbdElbary/saveIt/issues/17); [P1-12 / #18](https://github.com/AhmedAbdElbary/saveIt/issues/18), [P1-14 / #20](https://github.com/AhmedAbdElbary/saveIt/issues/20) | SQL/isolation predicates and port segregation can be left implicit while acceptance and claim adapters are built in parallel. | Approved | Approved D1–D5 SQL, locking, and CAS predicates implemented and merged in [PR #78](https://github.com/AhmedAbdElbary/saveIt/pull/78) (`59ace13`, `FOR UPDATE SKIP LOCKED`, 30s lease, fence token, metered start) and [PR #85](https://github.com/AhmedAbdElbary/saveIt/pull/85) (`0baa45b`, first-interruption CAS, atomic terminal commit, lease-free finalization). Verified with independent PostgreSQL 18 connections in `PostgreSqlJobExecutionLeaseTests` and `PostgreSqlJobInterruptionAndFinalizationTests` (`CI` [run 52291065241](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52291065241)). |
| TA-017 | [P1-15 / #16](https://github.com/AhmedAbdElbary/saveIt/issues/16); [P1-14 / #20](https://github.com/AhmedAbdElbary/saveIt/issues/20), [P1-16 / #15](https://github.com/AhmedAbdElbary/saveIt/issues/15) | The response to exhausting the 5-second validation/finalization budget is defined by the duration alone. | Approved | Implemented and merged in [PR #88](https://github.com/AhmedAbdElbary/saveIt/pull/88) (`64889c2`): separate 5s validation/finalization budget starts after `ICuttingOptimizer.Optimize` returns; invalid plan/metadata mismatch commits `Failed(InvalidCandidatePlan)`; pre-commit validation expiry attempts one bounded `Failed(ValidationBudgetExhausted)` commit; DB persistence failure emits no competing write and leaves the job recoverable. Verified in `JobAttemptExecutorTests` and `DurableJobWorkerIntegrationTests` (`CI` [run 52291065241](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52291065241)). |
| TA-018 | [P1-16 / #15](https://github.com/AhmedAbdElbary/saveIt/issues/15) | Infrastructure-failure classification and expired-attempt reconciliation need no further details. | Approved | Ticket-coordinated decisions implemented and merged in [PR #89](https://github.com/AhmedAbdElbary/saveIt/pull/89) (`7d86373`): infrastructure vs non-retryable classification, expired-lease CAS/lock order, dual `Cancellation`/`Timeout` lease-free convergence, `NotStarted`/`Unknown` null-duration evidence, 3-attempt / 1s+5s exhaustion, fence bump, and startup + 5s recovery cadence. Verified in `JobRecoveryCoordinatorTests` and `PostgreSqlJobRecoveryTests` (`CI` [run 52291065241](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52291065241)). |
| TA-019 | [P1-18 / #24](https://github.com/AhmedAbdElbary/saveIt/issues/24); [P1-09 / #12](https://github.com/AhmedAbdElbary/saveIt/issues/12), [P1-14 / #20](https://github.com/AhmedAbdElbary/saveIt/issues/20), [P1-16 / #15](https://github.com/AhmedAbdElbary/saveIt/issues/15), [P1-30 / #35](https://github.com/AhmedAbdElbary/saveIt/issues/35) | A job in Queued state necessarily has no usage eligibility. | Invalid assumption | Eligibility follows the committed initial start, not state/attempt count. A queued retry retains earlier eligibility; a claimed but unstarted job may have an attempt and still be ineligible. |
| TA-020 | [P1-19 / #21](https://github.com/AhmedAbdElbary/saveIt/issues/21); [P1-20 / #22](https://github.com/AhmedAbdElbary/saveIt/issues/22), [P1-34 / #36](https://github.com/AhmedAbdElbary/saveIt/issues/36) | Portable configuration field names, exact length representation, version, and migration policy require a separate approved contract distinct from the `/api/v1` schema. | Approved | Historically, assuming `#11` (`TA-010`) approved the portable file format was invalid. The separate portable settings JSON v1 contract was explicitly approved on `2026-12-22` (`07:38–07:39 UTC`) for `#21`: see [TA-020 contract and approval evidence](#ta-020-contract-and-approval-evidence), [portable settings contract](portable-settings-contract.md), and `QD-048`–`QD-050`. The serializer is implemented by `#22`; file transport is approved under `TA-021` and implemented by `#36`. |
| TA-021 | [P1-34 / #36](https://github.com/AhmedAbdElbary/saveIt/issues/36); [P1-20 / #22](https://github.com/AhmedAbdElbary/saveIt/issues/22), [P1-23 / #26](https://github.com/AhmedAbdElbary/saveIt/issues/26) | Settings file handoff requires or already has an approved new HTTP endpoint. | Approved | User authorized best judgment (`2026-12-22 08:26 UTC`); approved Option A in-circuit Blazor `<InputFile>` (two-layer 1 MiB cap: pre-flight `file.Size` guard + `OpenReadStream(MaxFileSizeBytes + 1)` -> `IPortableSettingsSerializer.ImportAsync`) + scoped JS Blob ES module (`cutting-optimizer-settings.json`). No new HTTP endpoint and no global SignalR limit escalation. See [TA-021 contract and approval evidence](#ta-021-contract-and-approval-evidence). |
| TA-022 | [P1-21 / #27](https://github.com/AhmedAbdElbary/saveIt/issues/27); [P1-06 / #10](https://github.com/AhmedAbdElbary/saveIt/issues/10), [P1-09 / #12](https://github.com/AhmedAbdElbary/saveIt/issues/12) | Optimizer/job/usage fake interfaces already exist when the independent preview ticket becomes ready. | Invalid assumption | Resolved for #27: no optimizer interface exists on `1321625`, and `PreviewEvaluator` takes only `ServerLimits` with zero `Jobs/*`, optimizer, usage, or persistence dependencies. Verified by reflection tests and standalone DI/endpoint execution in `PreviewEvaluatorTests` and `PreviewEndpointTests`. |
| TA-023 | [P1-21 / #27](https://github.com/AhmedAbdElbary/saveIt/issues/27); [P1-08 / #11](https://github.com/AhmedAbdElbary/saveIt/issues/11) | The illustrative preview geometry/revision DTO is completely specified. | Approved | User approved recommended Option A on 2026-12-22 at 08:26 UTC for [#27](https://github.com/AhmedAbdElbary/saveIt/issues/27). See [TA-023 contract and approval evidence](#ta-023-contract-and-approval-evidence). |
| TA-024 | [P1-22 / #23](https://github.com/AhmedAbdElbary/saveIt/issues/23); [P1-39 / #86](https://github.com/AhmedAbdElbary/saveIt/issues/86) | Exact Carbon theme, native control wrappers, and early browser/a11y CI integration are settled. | Approved | User approved on 2026-12-22 07:45–07:50 UTC: Carbon `white` theme (`$prefix: 'cds'`, tree-shaken modules, `$css--font-face: false`), local bundled IBM Plex Sans (400/600) + Mono (400) `.woff2` (SIL OFL-1.1) with relative URLs and committed deterministic `wwwroot/css/carbon.css`; minimal native wrappers (`AppShell`, `CarbonIcon`, `CarbonButton`, `CarbonTextInput`, `CarbonSelect`, `CarbonInlineNotification`) in `CuttingOptimizer.Ui`; test-only harness in `CuttingOptimizer.IntegrationTests/Browser/`; `CuttingOptimizer.Web/Program.cs`, `CuttingOptimizer.Web.Wasm/*`, and `pages.yml` untouched; two-job Linux CI (`build-and-test` excluding `Category=Browser` + `browser-and-a11y` job). Verified on Windows (2026-12-22) and `ubuntu-24.04` CI (`build-and-test` + `browser-and-a11y`: [PR #70](https://github.com/AhmedAbdElbary/saveIt/pull/70) [run 51135780150](https://github.com/AhmedAbdElbary/saveIt/actions/runs/51135780150), [PR #100](https://github.com/AhmedAbdElbary/saveIt/pull/100) [run 52266460083](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52266460083)). Initial-load skip-link focus closed under `#86`. |
| TA-025 | [P1-23 / #26](https://github.com/AhmedAbdElbary/saveIt/issues/26); [P1-20 / #22](https://github.com/AhmedAbdElbary/saveIt/issues/22), [P1-24 / #25](https://github.com/AhmedAbdElbary/saveIt/issues/25), [P1-25 / #31](https://github.com/AhmedAbdElbary/saveIt/issues/31), [P1-34 / #36](https://github.com/AhmedAbdElbary/saveIt/issues/36) | The in-memory form, preview and manual submission directly require the portable schema. | Invalid assumption | The form and preview can proceed without P1-19. Manual submission (P1-25) has no direct P1-19 dependency but must wait for both accepted, integrated batches, including P1-19, P1-20 and P1-34 (TA-038). |
| TA-026 | [P1-24 / #25](https://github.com/AhmedAbdElbary/saveIt/issues/25) | Exact preview sample layout/highlight behavior is fixed by the general requirement. | Approved | Approved under user authorization to proceed with best judgment (`2026-12-22 08:26 UTC`) for [#25](https://github.com/AhmedAbdElbary/saveIt/issues/25): four exact-internal-unit `PreviewSamplePresets` (`exact-fit-sequence` default `[48,49]`, `near-end-boundary` `[99]`, `remainder-threshold` `[50,35]`, `trimmed-bar` `[50,54]`) explicitly labeled illustrative and excluded from exports; Carbon 2x Grid `lg` 8/8 split and stacked `md`/`sm` layout in `Settings.razor`; pure inline Blazor SVG with `<pattern>` non-color hatches, exact-fit/zero-kerf/`BladeOverhang` cues, and `"Enlarged detail (not to scale)"` callout (`>0` and `<3%`, zero-kerf cut, or overhang); `SettingsPreviewCoordinator` in `Application.Preview` with `(requestSequence, inputRevision)` async gating, CTS cancellation, and explicit `STALE` labeling; three pure static reference helpers on `PreviewEvaluator`; `PreviewWorkedExamples` + component-scoped CSS (zero `carbon.css` rebuild, zero JS). |
| TA-027 | [P1-25 / #31](https://github.com/AhmedAbdElbary/saveIt/issues/31) | Browser polling/backoff and in-session idempotency-key retention details are settled. | Approved | Approved on 2026-12-27 for [#31](https://github.com/AhmedAbdElbary/saveIt/issues/31): PR 1 ([PR #93](https://github.com/AhmedAbdElbary/saveIt/pull/93)) added `ManualDemandDraft` (`CuttingOptimizer.Application.Jobs`) and `TimeProvider`-driven `JobSubmissionControlState` with per-attempt/dispatch/cancel token fencing. PR 2 completed the Web UI (`/jobs/new`, `JobControlService` using `IServiceScopeFactory` per call, `ManualDemandForm`, `JobStatusControlPanel`, `SubmitJob.razor`, `MainLayout` nav link), reusing `JobRequestMapper`/`JobResponseMapper`/`JobSubmissionPreflightValidator`/`ApiProblemDetailsMapper` with `localStorage`/`sessionStorage`/browser-solver/`ownerId`-input exclusions. Verified locally on Windows (2026-12-27): `dotnet build -c Release` (0 warnings, 0 errors), `CuttingOptimizer.ArchitectureTests` (10/10), `SubmitJobBrowserTests` (Playwright + real Kestrel + PostgreSQL 18 + axe-core WCAG 2.1 A/AA). |
| TA-028 | [P1-26 / #29](https://github.com/AhmedAbdElbary/saveIt/issues/29); [P1-28 / #33](https://github.com/AhmedAbdElbary/saveIt/issues/33), [P1-29 / #28](https://github.com/AhmedAbdElbary/saveIt/issues/28) | A PDF endpoint automatically supplies the result page's download action. | Invalid assumption | Give the UI action an explicit owner and dependency; verify it in the browser journey instead of leaving verification work to implement it. Approved delivery split for `#29`: PR A (read-only `/jobs` cursor-paged list and `/jobs/{JobIdRaw}` status/result/usage views via `IJobQueryPort` resolved per call via `IServiceScopeFactory`, manual `"Refresh status"` only, `JobResponseMapper.MapResult` + `CutSheetReportModel.FromCommittedResult`, `LengthTotalFormatter`, 50 bars/page client pagination, inline SVG hatch diagrams, explicit UTC timestamps, Warning banner for `Cancelled`/`TimedOut` retained plans, explicit `Unknown` crash evidence/duration, zero raw `MarkupString`) and PR B (completed: `JobPdfDownloadButton.razor` + colocated `.razor.js` ES module wired on `/jobs/{JobIdRaw}` to `#33`'s `/api/v1/jobs/{id}/report.pdf` via same-origin `fetch`, validating `Content-Type: application/pdf` and `%PDF-` signature, disabling during download, restoring focus, showing accessible `role="alert"` inline notifications on errors, verified by Playwright + `PdfPig` tests). |
| TA-029 | [P1-27 / #32](https://github.com/AhmedAbdElbary/saveIt/issues/32); [P1-39 / #86](https://github.com/AhmedAbdElbary/saveIt/issues/86) | The chosen bundled font covers all accepted text and required Linux native assets already load. | Approved | User approved IBM Plex Sans (`@ibm/plex-sans@1.3.6`, Regular + Bold, SIL OFL-1.1) embedded with `OFL-1.1.txt` / `THIRD-PARTY-NOTICES.md`, no host-font fallback, and explicit `CutSheetRenderingException` naming uncovered Unicode code points (`2026-12-22 08:26 UTC`). On `2026-12-28` (`#86`, `QD-051`), user selected **Option A**: accept and document the Phase 1 Extended Latin, Cyrillic, and Greek script boundary (`500 report_rendering_failed` on uncovered code points such as CJK `U+92FC`), zero new NuGet/font packages; multi-script fallback and HarfBuzz shaping remain deferred post-Phase 1. Verified on Windows (`SkiaCutSheetPdfRendererTests`: 10/10) and `ubuntu-24.04` CI ([PR #73](https://github.com/AhmedAbdElbary/saveIt/pull/73) [run 51061297355](https://github.com/AhmedAbdElbary/saveIt/actions/runs/51061297355), [PR #94](https://github.com/AhmedAbdElbary/saveIt/pull/94) [run 52033843549](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52033843549), [PR #100](https://github.com/AhmedAbdElbary/saveIt/pull/100) [run 52266460083](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52266460083)). See [TA-029 contract and approval evidence](#ta-029-contract-and-approval-evidence). |
| TA-030 | [P1-28 / #33](https://github.com/AhmedAbdElbary/saveIt/issues/33); [P1-31 / #34](https://github.com/AhmedAbdElbary/saveIt/issues/34) | PDF cache/resource limits are implied by the solver deadline. | Approved | User approved TA-030 policy for [#33](https://github.com/AhmedAbdElbary/saveIt/issues/33): no server-side PDF byte cache (`Cache-Control: no-store`), separate startup-validated `ReportRenderingOptions` (`MaxConcurrentRenders = 2`, `AcquireWaitTimeout = 2s`, `RenderTimeout = 10s`, `MaxPdfBytes = 25 MiB`), safe download headers with non-empty/`%PDF-` output verification, and redacted Problem Details codes (`500 report_rendering_failed`, `504 report_render_timeout`, `503 report_renderer_busy`). See [TA-030 contract and approval evidence](#ta-030-contract-and-approval-evidence). |
| TA-031 | [P1-29 / #28](https://github.com/AhmedAbdElbary/saveIt/issues/28); [P1-22 / #23](https://github.com/AhmedAbdElbary/saveIt/issues/23) | Automated accessibility thresholds, fixtures/selectors, and test readiness are completely specified. | Approved | User approved on 2026-12-22 07:45–07:50 UTC for `#23` baseline: zero axe-core violations across `wcag2a`, `wcag2aa`, `wcag21a`, `wcag21aa` (all impacts) via `Deque.AxeCore.Playwright` in `CuttingOptimizer.IntegrationTests`, plus keyboard, skip-link, focus-visible, `aria-invalid`/`aria-describedby`, non-color cue, and zero-CDN/external-request checks. Extended for `P1-29 / #28` (2026-12-27): shared `BrowserTestSupport`, `FullStackBrowserHostFixture` (real PostgreSQL 18 + isolated migrated DB + real Kestrel + hosted `DurableJobWorker`), `FullJourneyBrowserTests` (import-to-PDF round-trip with zero preview/file DB side effects, immutable historical PDF snapshot via `PdfPig` + `IBMPlexSans`, invalid/fresh-bar 0-job checks, 320px/375px reflow across all 5 routes, seeded `Cancelled`/`TimedOut`/`Failed`/`Unknown` duration/retry-pending non-false-success views, 503 persistence-failure UI), remaining 7 preview focus-highlight assertions in `SettingsPreviewBrowserTests` (with `SettingsPreviewCoordinatorTests` proving out-of-order async suppression), and fail-fast Docker readiness check in `.github/workflows/ci.yml`. 0 `src/`, 0 `.csproj`, and 0 package changes. |
| TA-032 | [P1-30 / #35](https://github.com/AhmedAbdElbary/saveIt/issues/35) | Fault hooks and process/transaction barriers can be inferred from happy-path tests. | Approved | Deterministic, test-only real child-process crash/restart and multi-connection PostgreSQL 18 / HTTP transactional race scenarios implemented and merged in [PR #92](https://github.com/AhmedAbdElbary/saveIt/pull/92) (`472db06`, `CrashAndRestartRegressionTests`, `TransactionalRaceRegressionTests`, `OwnedWebHostProcess`, `PostgresBarrierHelpers`). Zero `src/` edits; zero broad process killing. Verified in `CI` [run 52291065241](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52291065241). |
| TA-033 | [P1-31 / #34](https://github.com/AhmedAbdElbary/saveIt/issues/34) | Approved starting ceilings are already proven throughput or memory guarantees. | Invalid assumption | Approved `#34` policy: keep automated CI assertions deterministic/invariant-only (no brittle wall-clock or memory thresholds), tag heavy full-cap runs with `[Trait("Category", "Capacity")]`, and record actual observed metrics, host specs, SDK `10.0.403`, SHA, and disclaimers in [capacity-and-stopping-report.md](capacity-and-stopping-report.md). Verified locally on Windows (8 unit, 10 architecture, 10 integration capacity tests passed; 0 `src/` or `.csproj` changes); additional resource/pass thresholds still require explicit approval. |
| TA-034 | [P1-32 / #30](https://github.com/AhmedAbdElbary/saveIt/issues/30) | Host, secret injection, health, backup/restore, and private-access procedures are already selected and verified. | Approved | User approved all six operational decisions on `2026-12-27` (base `472db06`). See [TA-034 contract and approval evidence](#ta-034-contract-and-approval-evidence) and [deployment-and-recovery.md](deployment-and-recovery.md). No host provisioning or public ingress authorized; full-UI acceptance remains with [P1-33 / #37](https://github.com/AhmedAbdElbary/saveIt/issues/37). |
| TA-035 | [P1-33 / #37](https://github.com/AhmedAbdElbary/saveIt/issues/37) | Closed tickets or a written acceptance matrix prove all Phase 1 behavior works. | Approved | Historical closure=evidence assumption remains rejected; actual evidence matrix recorded in [phase-1-acceptance-matrix.md](phase-1-acceptance-matrix.md) and [phase-1-handoff.md](phase-1-handoff.md) against `c7bd80d`: hosted Linux CI ([run 52291065241](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52291065241): **977/977** passed; [Pages run 52291065204](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52291065204): success), local Windows PG 18 + Playwright (**977/977** passed), and isolated Docker Compose `-p saveit-accept-p133` full rebuild/migrate/HTTP/PDF/cancel/restart/`pg_dump`+`pg_restore` parity journey (`2026-12-28T12:18:36Z–12:20:12Z`) all passed. On `2026-12-28` (`QD-052`), user explicitly approved all 6 residual limitations (`TA-029` Option A, `#86` `<h1>` hydration, `TA-033` Linux capacity, `TA-034` internal-only, `QD-006` cooperative deadlines, floating `aspnet:10.0` tag advisory) and authorized applying the `AGENTS.md` synchronization diff in [PR #104](https://github.com/AhmedAbdElbary/saveIt/pull/104). |
| TA-036 | [P1-35 / #38](https://github.com/AhmedAbdElbary/saveIt/issues/38); [P1-17 / #19](https://github.com/AhmedAbdElbary/saveIt/issues/19), [P1-20 / #22](https://github.com/AhmedAbdElbary/saveIt/issues/22), [P1-21 / #27](https://github.com/AhmedAbdElbary/saveIt/issues/27) | Shared HTTP binding, error, size-limit and registration infrastructure already has an implementation owner. | Invalid assumption | P1-35 now explicitly owns this plumbing and dependent endpoint tickets consume it (`CuttingOptimizer.Web.Http` `/api/v1` boundary, 1 MiB cap, redacted Problem Details, `TrustedOwnership:OwnerId` defaulting to `"internal-owner"` approved 2026-12-16 at 15:27 UTC, and reusable non-HTTP `ApiBoundaryValidation`); verified by `HttpBoundaryTests`. `POST /api/v1/preview` (#27) consumes `ApiV1EndpointBinding.ReadJsonBodyAsync`, `MapApiV1Group()`, and `ApiProblemDetailsMapper`. |
| TA-037 | [P1-36 / #39](https://github.com/AhmedAbdElbary/saveIt/issues/39); [P1-09 / #12](https://github.com/AhmedAbdElbary/saveIt/issues/12), [P1-17 / #19](https://github.com/AhmedAbdElbary/saveIt/issues/19), [P1-28 / #33](https://github.com/AhmedAbdElbary/saveIt/issues/33) | Read/query services exist merely because schema and mutation adapters were implemented. | Invalid assumption | P1-09 defines the query ports and P1-36 implements them; HTTP mapping consumes accepted adapters rather than inventing missing services. |
| TA-038 | [Phase 1 tracker / #2](https://github.com/AhmedAbdElbary/saveIt/issues/2); all execution groups in the [published batch plan](https://github.com/AhmedAbdElbary/saveIt/issues/2#issuecomment-6445110153) | Assigning batch labels makes unfinished prerequisite work available or removes real integration dependencies. | Invalid assumption | The user approved 8 shared-foundation tickets, two parallel batches of 13 and 8, and 7 final-integration tickets, preserving existing criteria/blockers. Verify the live graph and real foundation artifacts before handoff; do not infer implementation completion from labels or issue closure. |
| TA-039 | [P1-08 / #11](https://github.com/AhmedAbdElbary/saveIt/issues/11), [P1-09 / #12](https://github.com/AhmedAbdElbary/saveIt/issues/12); [P1-10 / #14](https://github.com/AhmedAbdElbary/saveIt/issues/14), [P1-13 / #17](https://github.com/AhmedAbdElbary/saveIt/issues/17) | Attempt IDs across a logical job's full retry history must be uniquely enforced rather than assumed unique by callers. | Approved | User approved per-job `AttemptId` uniqueness on 2026-12-16 at 12:49 UTC and `TransitionFailureReason.DuplicateAttemptId` precedence at 12:50 UTC. See [TA-039 contract and approval evidence](#ta-039-contract-and-approval-evidence). Flagged for persistence enforcement in #14 and #17. |
| TA-040 | [P1-38 / #63](https://github.com/AhmedAbdElbary/saveIt/issues/63); [P1-01 / #3](https://github.com/AhmedAbdElbary/saveIt/issues/3), [P1-40 / #101](https://github.com/AhmedAbdElbary/saveIt/issues/101) | Adding a standalone GitHub Pages Blazor WebAssembly static edition requires expanding `TA-003` and settling client-side execution budget/yielding, browser-local cut-sheet export/print, and GitHub Pages visibility/workflow permissions. | Approved | User approved additive scope & post-integration Phase 1 placement and all four `TA-040` implementation choices on 2026-12-16 at 18:12 UTC (`#63` does not block Batch 1, Batch 2, or `#37`). Updated under [#101](https://github.com/AhmedAbdElbary/saveIt/issues/101) (2026-12-28): repo is public (`has_pages: true`), Pages `build_type` switched from `legacy` to `workflow`, `github-pages` environment branch policy allows both `develop` and `main`, and `pages.yml` deploys on push to `develop`/`main` plus `workflow_dispatch`. See [TA-040 contract and approval evidence](#ta-040-contract-and-approval-evidence). |

### Execution-group approval and evidence

The user rejected rescoping tickets to contract-isolated/test-double acceptance
and selected **"Use the 8-ticket foundation and larger parallel batches
(Recommended)"** after requesting two batches. The
[published execution map](https://github.com/AhmedAbdElbary/saveIt/issues/2#issuecomment-6445110153) records the resulting membership
and the real cross-component work reserved for final integration.

No engineering requirement, previous scoped approval, or native blocker is
changed by this grouping. TA-038 records the invalid label-equals-readiness
assumption; it does not assert that the eight foundation tickets are implemented.

### Review correction follow-through

The local plan now assigns the missing owners and corrects the unsafe
dependencies identified by the two reviews: lifecycle contracts precede DTO
mapping, the settings form no longer waits for file format approval, file actions
have P1-34, shared HTTP infrastructure has P1-35, and persisted reads have P1-36.
It also corrects eligibility-by-state, no-live-lease cancellation convergence,
committed result metadata, PDF UI ownership and stage-specific verification.
These are planning corrections, not proof the implementation exists. Pending
choices still require their owning ticket's approval/verification.

The initial source publication was subsequently completed by the user-authorized
[develop merge 41da746](https://github.com/AhmedAbdElbary/saveIt/commit/41da746a301b5664701696518b4e71cdcc7e0e98).
This established source availability only. On 2026-12-15 the user confirmed
adding the plan to the guide and reconciling stale open choices with approved
decisions. This does not authorize a repository push or merge.

## Approved rules that must not become assumptions again

The [implementation plan's approved baseline](phase-1-implementation-plan.md)
records the latest user decisions. In particular:

- PostgreSQL everywhere supersedes the older dual-provider text.
- Exact metric integer accounting, configurable actual-cut boundaries, and
  conservative full-kerf feasibility are approved rules, not implementation guesses.
- Eligibility follows the initial durable start; cancellation/interruption and
  all-terminal atomic finalization follow the approved durability rules.
- Reusable settings use files only; the portable schema itself is still deferred.
- The user approved the baseline stack, Carbon/native Blazor direction,
  SkiaSharp reporting direction, initial ceilings, and restricted deployment
  target. Remaining details belong to the owning tickets.
- The earlier publication prompt was skipped, not granted. The user later
  explicitly authorized merging the current branch into develop and pushing it.
  That instruction authorized this operation, not arbitrary future publication,
  guide changes, product decisions, or pull requests.

Where old documents still conflict, the baseline synchronization ticket must
reconcile them with the required confirmation. Do not silently choose the older
text, and do not falsely mark an entire new design approved just because its
high-level direction was approved.

## Detailed record template

```markdown
### TA-NNN - <Descriptive assumption title>

- Owner: <actual linked GitHub issue, or Not created + plan ID>
- Other affected tickets: <actual issue links and/or explicit pending plan IDs>
- Status: <status from this register>
- Assumption: <exact statement; identify what is inferred>
- Reason/evidence: <what is known and why the assumption arose>
- Consequence if wrong: <behavior, risk, acceptance criteria, or blocked work>
- Required resolution: <question for user or concrete factual verification>
- Resolution: <decision/evidence, or Pending>
- Approval evidence: <user confirmation reference, or Not approved / Not required for a verified fact>
- Follow-through: <code/spec/test/issue updates and their state>
```

## Agent and reviewer workflow

Before implementation, check every referenced entry. Add newly discovered
assumptions before relying on them; request approval or verify facts as appropriate.
If there is no assumption, say so explicitly in the ticket rather than leaving
an empty ambiguous field.

During implementation and review, keep issue references/status/evidence current.
Do not replace an invalid assumption with a different unrecorded one. When an
entry affects other tickets, update their references and readiness/dependencies.
Ask before changing approved behavior.

At handoff, include the assumption IDs and any unresolved approval in the ticket
or PR, not the prompts-only session record. Before declaring completion, confirm
no acceptance claim depends on a pending, invalid, rejected, or superseded assumption.

## Question and user-decision log

Recorded on 2026-10-29 from the conversation visible to this agent and the
linked session summaries. The exchanges below took place on 2026-10-27 unless
another date is stated. Individual question timestamps are not available and
are not reconstructed.

Questions are concise summaries, not a verbatim transcript. Quoted user answers
are the actual selected choices or short free-text responses. `QD-NNN` identifies
a question/answer record; `UD-NNN` identifies a direct user instruction without
a preceding decision question. Neither is a GitHub issue number or a replacement
for an assumption's `TA-NNN` identifier.

**Disposition rules:** Approved means the stated choice was authorized, not
implemented. Rejected means the proposed option was not chosen. Deferred remains
open. Skipped means no approval was given. Superseded preserves an earlier choice
while pointing to the later instruction that replaced it. Recording this log
does not change any pending technical detail's approval/verification status.

### Architecture, cutting rules, and settings preview

Context: [initial architecture/session summary](sessions/20261027T092323Z-001-copilot-app-session-saving.md).

| ID | Agent question, summarized | User answer / evidence | Disposition and effective decision | Affected tickets / assumptions |
| --- | --- | --- | --- | --- |
| QD-001 | Should the computation-start commit define eligibility even if the worker crashes before invoking the optimizer? | "Yes - the durable start record defines eligibility (Recommended)" (dash normalized). | Approved. The commit is the auditable boundary; actual execution and duration can remain unknown. No customer-charging policy was implied. | [#12](https://github.com/AhmedAbdElbary/saveIt/issues/12), [#17](https://github.com/AhmedAbdElbary/saveIt/issues/17), [#15](https://github.com/AhmedAbdElbary/saveIt/issues/15); TA-012, TA-019. |
| QD-002 | Should every non-exact cut always require the full kerf, ruling out blade overhang? | "make it into configuration and add comment to explain and add it into logic documentation" | Fixed-only proposal rejected. Make the boundary configurable and explain it in the logic documentation; QD-003 through QD-004 settle applicability/default. | [#9](https://github.com/AhmedAbdElbary/saveIt/issues/9), [#6](https://github.com/AhmedAbdElbary/saveIt/issues/6), [#26](https://github.com/AhmedAbdElbary/saveIt/issues/26). |
| QD-003 | Should the two boundary options apply only to actual-cut accounting, leaving conservative accounting unchanged? | Selected actual-cut-only configuration; conservative stays unchanged. | Approved. `RequireFullKerf` and `AllowPartialKerfAtStockEnd` apply to actual-cut accounting; partial policy permits overhang and counts only removed stock material. | [#9](https://github.com/AhmedAbdElbary/saveIt/issues/9), [#6](https://github.com/AhmedAbdElbary/saveIt/issues/6). |
| QD-004 | Should `RequireFullKerf` be the default boundary policy and both choices travel with settings/job history? | Selected default `RequireFullKerf`. | Approved. Partial kerf is explicit opt-in; preserve the effective policy in portable settings and job snapshots. The file's exact schema was not decided. | [#6](https://github.com/AhmedAbdElbary/saveIt/issues/6), [#21](https://github.com/AhmedAbdElbary/saveIt/issues/21), [#14](https://github.com/AhmedAbdElbary/saveIt/issues/14); TA-020. |
| QD-005 | Should durably accepted cancellation beat success until the terminal result transaction commits? | Selected cancellation wins until terminal commit. | Approved. Check cancellation/ownership atomically with finalization; later cancellation cannot rewrite a committed outcome. Cancellation-versus-timeout was settled separately in QD-027. | [#20](https://github.com/AhmedAbdElbary/saveIt/issues/20), [#24](https://github.com/AhmedAbdElbary/saveIt/issues/24). |
| QD-006 | Should Phase 1 use cooperative deadlines rather than a separate killable solver process? | "Yes - cooperative deadlines with explicit limits (Recommended)" (dash normalized). | Approved. Check deadlines/cancellation throughout search, with a separate bounded validation/finalization budget. No hard-stop guarantee against uncooperative code. | [#5](https://github.com/AhmedAbdElbary/saveIt/issues/5), [#16](https://github.com/AhmedAbdElbary/saveIt/issues/16); TA-009, TA-017. |
| QD-007 | Should determinism cover completed plans, not identical wall-clock-interrupted incumbents or timestamps? | Selected completed-plan reproducibility. | Approved for identical normalized input, effective settings, algorithm/version and deterministic work budget. Interrupted incumbent choice and measured durations are excluded. | [#10](https://github.com/AhmedAbdElbary/saveIt/issues/10), [#5](https://github.com/AhmedAbdElbary/saveIt/issues/5); TA-009. |
| QD-008 | Should the full Phase 1 scope remain, delivered through dependency-ordered acceptance gates? | "Yes - keep scope and add gated delivery order (Recommended)" (dash normalized). | Approved. Domain, solver, durability, API, portable configuration, then internal UI/reports; failure/provider evidence belongs to the affected gate. Later PostgreSQL-only decision QD-034 supersedes dual-provider work. | [Tracker #2](https://github.com/AhmedAbdElbary/saveIt/issues/2), [#37](https://github.com/AhmedAbdElbary/saveIt/issues/37); TA-002. |
| QD-009 | Should conservative accounting plus `AllowPartialKerfAtStockEnd` fail validation instead of being silently ignored? | Selected explicit rejection of the incompatible combination. | Approved across imports, requests and UI. Do not silently reset either option. | [#6](https://github.com/AhmedAbdElbary/saveIt/issues/6), [#22](https://github.com/AhmedAbdElbary/saveIt/issues/22), [#26](https://github.com/AhmedAbdElbary/saveIt/issues/26). |
| QD-010 | Did the architecture resolutions capture the shared understanding, allowing the proposed documentation updates? | "Yes - update the documentation (Recommended)" (dash normalized). | Approved to save the revised plan, add logic formulas/examples/commented illustration, and mark the historical brief superseded. No application implementation was authorized by that confirmation. | [#7](https://github.com/AhmedAbdElbary/saveIt/issues/7). |
| QD-011 | Should the settings screen use one shared live annotated stock preview with focus/change highlights and explanations for every setting? | "Yes - shared live preview with per-setting highlights and explanations (Recommended)" (dash normalized). | Approved. Label sample demand; distinguish geometric effects from objective/search explanations; use Carbon and retain Blazor; show invalid states, not fictitious optimization results. | [#27](https://github.com/AhmedAbdElbary/saveIt/issues/27), [#25](https://github.com/AhmedAbdElbary/saveIt/issues/25); TA-023, TA-026. |

### Review resolutions

These are explicit answers to the three resolution questions, not approval of
every suggestion made by either reviewing model.

| ID | Agent question, summarized | User answer / evidence | Disposition and effective decision | Affected tickets / assumptions |
| --- | --- | --- | --- | --- |
| QD-012 | Should claim/start transactions atomically order cancellation against initial start, including retries? | "Approve this rule and the documentation updates (Recommended)" | Approved. Cancel commit first prevents initial start/eligibility; start first preserves eligibility. Cancellation blocks retry claims; valid ownership is checked atomically. | [#17](https://github.com/AhmedAbdElbary/saveIt/issues/17), [#20](https://github.com/AhmedAbdElbary/saveIt/issues/20), [#15](https://github.com/AhmedAbdElbary/saveIt/issues/15); TA-012, TA-016, TA-019. |
| QD-013 | Should atomic state/attempt/usage/retained-plan finalization apply to success, failure, cancellation and timeout? | "Approve atomic finalization for all outcomes and update the docs (Recommended)" | Approved. Expose terminal data only after commit; failed persistence remains recoverable and explicit. Close only applicable real attempts; never fabricate evidence. | [#20](https://github.com/AhmedAbdElbary/saveIt/issues/20), [#16](https://github.com/AhmedAbdElbary/saveIt/issues/16), [#35](https://github.com/AhmedAbdElbary/saveIt/issues/35); TA-017. |
| QD-014 | Should conservative exact-fit wording explicitly require `P + K <= R`, with no positive-kerf exemption? | "Approve the wording correction across the docs (Recommended)" | Approved wording correction, not new behavior. With positive kerf, `P == R` is infeasible in conservative mode. Actual-cut alone has the no-extra-cut exemption. | [#9](https://github.com/AhmedAbdElbary/saveIt/issues/9), [#4](https://github.com/AhmedAbdElbary/saveIt/issues/4). |

### Session-saving policy

These answers record the original clarification about saving context. The
content choice in QD-016 was subsequently superseded by the
[2026-10-29 policy update](sessions/20261029T155005Z-001-copilot-app-conversation-policy-update.md):
current session files contain only user prompts and agent questions/user answers,
not agent actions, work history or other agent responses. Trigger/naming rules
remain; no shutdown recovery guarantee was selected.

| ID | Agent question, summarized | User answer / evidence | Disposition and effective decision | Reference |
| --- | --- | --- | --- | --- |
| QD-015 | Did the user mean a note inside `AGENTS.md` plus a `/save-session` command? | Selected "Yes - add the AGENTS.md note and /save-session command (Recommended)" (dash normalized). | Approved. Put instructions in the guide and supply the repository skill/prompt. | [AGENTS.md](../AGENTS.md), [save-session skill](../.github/skills/save-session/SKILL.md), [#7](https://github.com/AhmedAbdElbary/saveIt/issues/7). |
| QD-016 | Should saved context be a structured summary rather than a transcript? | "Structured context summary (Recommended)" | Historically approved, then superseded as to content by the 2026-10-29 policy update. Current files save user prompts and agent questions/user answers only; do not include agent work/actions/checks or other agent responses. Preserve this earlier answer as history, not the current content policy. | [Policy-update record](sessions/20261029T155005Z-001-copilot-app-conversation-policy-update.md), [save-session skill](../.github/skills/save-session/SKILL.md), [#7](https://github.com/AhmedAbdElbary/saveIt/issues/7). |
| QD-017 | Should agents save after completed tasks and before visible handoffs/resets, plus manual `/save-session`? | "Automatic task/handoff saves plus /save-session (Recommended)" | Approved. Not every clarification; no recursive save of the save task and no promise after abrupt closure/unannounced context loss. | [AGENTS.md](../AGENTS.md), [#7](https://github.com/AhmedAbdElbary/saveIt/issues/7). |
| QD-018 | Should filenames use UTC `YYYYMMDDTHHMMSSZ-NNN-harness-slug-subject-slug.md` with a checkout-local daily sequence? | "Approve this filename convention (Recommended)" | Approved. Start at `001` each UTC day, increment across subjects/harnesses, use safe lowercase kebab-case, and create new files without overwriting. | [save-session skill](../.github/skills/save-session/SKILL.md), [#7](https://github.com/AhmedAbdElbary/saveIt/issues/7). |

### Phase 1 planning and engineering choices

Context: [Phase 1 planning summary](sessions/20261027T110745Z-003-copilot-app-phase-1-ticket-plan.md)
and the [implementation plan](phase-1-implementation-plan.md). Pending `TA-NNN`
entries cover details not settled by these answers, not a license to reopen the
approved high-level choices.

| ID | Agent question, summarized | User answer / evidence | Disposition and effective decision | Affected tickets / assumptions |
| --- | --- | --- | --- | --- |
| QD-019 | Should unresolved designs become approval tickets, or be settled in this conversation before implementation tickets? | "Resolve all open design choices here before creating implementation tickets" | Superseded in part by UD-006 after the portable-format deferral: remaining decisions belong in ticket scope and must not stop unrelated planning. Preserve decisions actually answered below. | [Tracker #2](https://github.com/AhmedAbdElbary/saveIt/issues/2), [#21](https://github.com/AhmedAbdElbary/saveIt/issues/21). |
| QD-020 | Should Phase 1 support exact mm/cm/m only, checked Int64 stored lengths, and separately preserved display units? | "Approve exact metric units and canonical integer storage (Recommended)" | Approved. The user later selected `Length.InternalValue` for the stored physical value and `Length.DisplayUnit` as presentation metadata excluded from equality. `LengthUnit` derives from `MeasurementUnit` (name/symbol metadata); no area/volume types or catalogs are included. Reject unrepresentable precision; no Phase 1 imperial units or rounding. | [#8](https://github.com/AhmedAbdElbary/saveIt/issues/8), [#11](https://github.com/AhmedAbdElbary/saveIt/issues/11), [#26](https://github.com/AhmedAbdElbary/saveIt/issues/26); TA-005. |
| QD-021 | Should engineering settings without an approved default be required inputs? | "Require explicit values where no default is approved (Recommended)" | Approved. Require units, stock length, blade width, kerf mode and reusable threshold. Only zero trims, full-kerf boundary and stock-first objective default. Explicit zero kerf/threshold remains valid. | [#6](https://github.com/AhmedAbdElbary/saveIt/issues/6), [#26](https://github.com/AhmedAbdElbary/saveIt/issues/26). |
| QD-022 | Should the owner have one database-persisted settings profile with revision checks? | "Keep reusable settings in import/export files only" | Database-profile proposal rejected. Reusable settings use files; per-job immutable effective snapshots still persist. No database settings-profile management. | [#14](https://github.com/AhmedAbdElbary/saveIt/issues/14), [#22](https://github.com/AhmedAbdElbary/saveIt/issues/22), [#26](https://github.com/AhmedAbdElbary/saveIt/issues/26), [#36](https://github.com/AhmedAbdElbary/saveIt/issues/36); TA-002. |
| QD-023 | Should known request/configuration validation occur before durable acceptance and eligibility? | "Approve pre-acceptance validation for known input errors (Recommended)" | Approved. Reject precision, settings/policy, resource/expanded-demand and fresh-bar fit errors before creating runnable work. Post-start result/invariant failures remain eligible. | [#18](https://github.com/AhmedAbdElbary/saveIt/issues/18), [#9](https://github.com/AhmedAbdElbary/saveIt/issues/9); TA-015. |
| QD-024 | Approve initial ceilings of 1,000 rows, 10,000 expanded pieces, 1 MiB request/configuration, and 1,000,000 mm per individual length? | "Approve this initial input-capacity profile (Recommended)" | Originally approved starting safety ceilings, not measured throughput. The user later approved a 10 km individual length limit for P1-02; retain the other starting ceilings. Validate before expansion with checked arithmetic; further changes require approval. | [#6](https://github.com/AhmedAbdElbary/saveIt/issues/6), [#8](https://github.com/AhmedAbdElbary/saveIt/issues/8), [#18](https://github.com/AhmedAbdElbary/saveIt/issues/18), [#34](https://github.com/AhmedAbdElbary/saveIt/issues/34); TA-005, TA-033. |
| QD-025 | Use deterministic one-piece/bar and best-fit-decreasing seeds, then bounded improving relocation/split moves? | "Approve this deterministic portfolio heuristic (Recommended)" | Approved direction. Sort by descending length, ordinal line ID, instance index; bar ties by creation order. Fully valid strictly improving candidates, both ordered objectives, all evaluations budgeted; no exact solver/proof claim. | [#10](https://github.com/AhmedAbdElbary/saveIt/issues/10), [#5](https://github.com/AhmedAbdElbary/saveIt/issues/5); TA-008, TA-009. |
| QD-026 | Approve one active solver, 1,000,000 evaluations/10 seconds per attempt, separate 5-second validation/finalization, and at most three attempts with 1s/5s backoffs? | "Approve this initial execution profile (Recommended)" | Approved initial limits. Users may request smaller budgets only; retry infrastructure interruptions, not deterministic failures. Precise work/checkpoint and budget-exhaustion handling still need scoped decisions. | [#5](https://github.com/AhmedAbdElbary/saveIt/issues/5), [#16](https://github.com/AhmedAbdElbary/saveIt/issues/16), [#15](https://github.com/AhmedAbdElbary/saveIt/issues/15), [#34](https://github.com/AhmedAbdElbary/saveIt/issues/34); TA-009, TA-017, TA-018. |
| QD-027 | In a cancellation/timeout race, should the first durably recorded interruption win? | "Approve first durably recorded interruption wins (Recommended)" | Approved. Record atomically, preserve that reason, and do not replace it with a later interruption. Older "precedence unresolved" wording is superseded. | [#12](https://github.com/AhmedAbdElbary/saveIt/issues/12), [#20](https://github.com/AhmedAbdElbary/saveIt/issues/20), [#24](https://github.com/AhmedAbdElbary/saveIt/issues/24); TA-002, TA-012. |
| QD-028 | Use one Web/worker replica with durable CAS claims, increasing fences, 30s leases/5s renewals/1s polling and UTC application-managed concurrency? | "Approve this single-replica durable worker design (Recommended)" | Approved direction/intervals. Host shutdown/crash is infrastructure interruption, not user cancellation. SQL predicates/reconciliation details remain in their owning tickets; multi-replica scheduling is excluded. | [#17](https://github.com/AhmedAbdElbary/saveIt/issues/17), [#16](https://github.com/AhmedAbdElbary/saveIt/issues/16), [#15](https://github.com/AhmedAbdElbary/saveIt/issues/15); TA-012, TA-016, TA-018. |
| QD-029 | Use native accessible Blazor/HTML controls with official Carbon styles/tokens/icons and locally bundled Sass instead of React or third-party components? | "Approve native Blazor controls with official Carbon styles (Recommended)" | Approved integration direction. Build only required wrappers and verify accessibility. Exact theme, versions and controls still need their scoped approval/verification. | [#23](https://github.com/AhmedAbdElbary/saveIt/issues/23); TA-004, TA-024, TA-031. |
| QD-030 | Approve interactive-server Blazor manual rows, file settings, preview, submit/poll/cancel, results/PDF, excluding CSV and multiple profiles? | "Approve this bounded Phase 1 UI workflow (Recommended)" | Approved. Settings are an in-memory draft until exported or snapshotted with a job; refresh need not preserve an unexported draft. CSV remains Phase 2. | [#26](https://github.com/AhmedAbdElbary/saveIt/issues/26), [#31](https://github.com/AhmedAbdElbary/saveIt/issues/31), [#29](https://github.com/AhmedAbdElbary/saveIt/issues/29), [#36](https://github.com/AhmedAbdElbary/saveIt/issues/36); TA-025, TA-027. |
| QD-031 | Use MIT-licensed SkiaSharp for PDFs with bundled Linux native assets and an explicitly licensed bundled font? | "Approve SkiaSharp for Phase 1 PDF rendering (Recommended)" | Approved library direction. Saved-result-only vector reports and pagination; exact package/font licensing, glyph coverage and Linux loading require evidence. PDFsharp was not selected. | [#32](https://github.com/AhmedAbdElbary/saveIt/issues/32), [#33](https://github.com/AhmedAbdElbary/saveIt/issues/33); TA-004, TA-029, TA-030. |
| QD-032 | Approve one Linux Docker Compose Web/worker plus PostgreSQL 18 deployment, loopback/private access and no public DB port? | "Approve this restricted single-host deployment target (Recommended)" | Approved packaging/runbook target, not host provisioning. No public ingress or authentication claim; bundle assets/fonts locally. Secret, health and backup details remain scoped. | [#30](https://github.com/AhmedAbdElbary/saveIt/issues/30); TA-034. |
| QD-033 | Approve xUnit, ASP.NET hosting, PostgreSQL 18 Testcontainers, Playwright Chromium/a11y, pinned dependencies and Linux GitHub Actions? | "Approve this verification and dependency baseline (Recommended)" | Approved. Originally kept six production/two test projects, browser tests in IntegrationTests, explicit missing-prerequisite failures. The proposed SQLite fixture was superseded by QD-034; the two-test-project count only was superseded under #61 (2026-12-16) by adding `CuttingOptimizer.ArchitectureTests` as the third test project (nine total). | [#3](https://github.com/AhmedAbdElbary/saveIt/issues/3), [#13](https://github.com/AhmedAbdElbary/saveIt/issues/13), [#23](https://github.com/AhmedAbdElbary/saveIt/issues/23), [#28](https://github.com/AhmedAbdElbary/saveIt/issues/28), [#61](https://github.com/AhmedAbdElbary/saveIt/issues/61); TA-003, TA-004, TA-014, TA-031. |
| QD-034 | Should SQLite and PostgreSQL use separate DbContext/migration sets in Persistence? | "use PostgreSQL for both local and server" | Dual-provider proposal rejected; older local SQLite requirements superseded. PostgreSQL everywhere with one migration stream; the already selected PostgreSQL 18 target remains. | [#14](https://github.com/AhmedAbdElbary/saveIt/issues/14), [#13](https://github.com/AhmedAbdElbary/saveIt/issues/13), [#30](https://github.com/AhmedAbdElbary/saveIt/issues/30); TA-002, TA-013, TA-014. |
| QD-035 | Record one logical eligibility event, expanded piece count and per-attempt evidence, with no automatic purge? | "Approve these metering fields and no automatic purge (Recommended)" | Approved. Preserve known versus unknown timing; store algorithm/version, limits, outcomes and trusted attribution. No charges/invoices or estimated crash execution. Retention changes need approval. | [#12](https://github.com/AhmedAbdElbary/saveIt/issues/12), [#14](https://github.com/AhmedAbdElbary/saveIt/issues/14), [#39](https://github.com/AhmedAbdElbary/saveIt/issues/39), [#29](https://github.com/AhmedAbdElbary/saveIt/issues/29). |
| QD-036 | Approve a strict portable `schemaVersion: 1` file with stored integer lengths, display unit and no silent migration? | "decide later" | Deferred, not approved. Neither file field names, exact representation, portable version nor migration/unknown-property policy was selected by this proposal. API decisions below do not resolve it. | [#21](https://github.com/AhmedAbdElbary/saveIt/issues/21), [#22](https://github.com/AhmedAbdElbary/saveIt/issues/22); TA-020. |
| QD-037 | Put that deferred file-format decision behind an explicit approval gate while continuing unrelated planning? | "Yes - defer the format behind an explicit approval gate (Recommended)" (dash normalized). | Approved gate strategy, not the format. Only truly file-dependent implementation waits on that choice. | [#21](https://github.com/AhmedAbdElbary/saveIt/issues/21), [#22](https://github.com/AhmedAbdElbary/saveIt/issues/22), [#36](https://github.com/AhmedAbdElbary/saveIt/issues/36); TA-020, TA-025. |
| QD-038 | Defer portable files plus all API/result/error/idempotency contracts together? | "Defer portable settings only and settle API/result contracts now" | Unified deferral rejected. Keep portable format open; settle API contracts in the following questions. | [#11](https://github.com/AhmedAbdElbary/saveIt/issues/11), [#21](https://github.com/AhmedAbdElbary/saveIt/issues/21); TA-010, TA-020. |
| QD-039 | Approve the `/api/v1` job/list/status/result/report/cancel/usage/preview resources, lifecycle states and Problem Details behavior? | "Approve this versioned REST and lifecycle contract (Recommended)" | Approved: durable 202+Location for submission, idempotency/replay and changed-key 409; result/report 409 unfinished and 404 terminal without plan; idempotent cancel; bounded listing; preview has no job effects. States are Queued/Running/Succeeded/Failed/Cancelled/TimedOut; errors include 400/413/409/503 without stack leaks. | [#11](https://github.com/AhmedAbdElbary/saveIt/issues/11), [#19](https://github.com/AhmedAbdElbary/saveIt/issues/19), [#24](https://github.com/AhmedAbdElbary/saveIt/issues/24), [#27](https://github.com/AhmedAbdElbary/saveIt/issues/27), [#33](https://github.com/AhmedAbdElbary/saveIt/issues/33), [#38](https://github.com/AhmedAbdElbary/saveIt/issues/38); TA-010. |
| QD-040 | Approve exact-decimal-string request lengths, one unit, explicit group/settings/demand and normalized idempotency with immutable historical results? | "Approve this request/result and idempotency payload contract (Recommended)" | Approved. Normalize numeric spelling/row order, include display unit and explicitly requested limits, replay the accepted snapshot rather than new defaults. Results use stored lengths, full allocation/accounting and truthful algorithm/termination metadata. | [#11](https://github.com/AhmedAbdElbary/saveIt/issues/11), [#18](https://github.com/AhmedAbdElbary/saveIt/issues/18), [#39](https://github.com/AhmedAbdElbary/saveIt/issues/39); TA-010. |
| QD-041 | Is work-budget exhaustion successful only with a complete validated feasible plan, with no optimality claim? | "Approve this termination and retry classification (Recommended)" | Approved. Complete plan: Succeeded/WorkBudgetExhausted; no plan: Failed with that reason and no automatic retry. Wall timeout/cancel retain interrupted statuses even with a plan. | [#5](https://github.com/AhmedAbdElbary/saveIt/issues/5), [#16](https://github.com/AhmedAbdElbary/saveIt/issues/16), [#15](https://github.com/AhmedAbdElbary/saveIt/issues/15); TA-007, TA-009. |
| QD-042 | May the agent update the guide/specs, write the plan, and commit/push the planning baseline now? | User skipped the question. | Skipped: no consent at that point. Later UD-012 explicitly authorized the particular develop merge/push, not arbitrary future publication or unrelated guide edits. | [#7](https://github.com/AhmedAbdElbary/saveIt/issues/7); TA-001, TA-002. |
| QD-043 | Approve exact API field/enum names, UUID IDs, maximum identifier lengths and result content? | "Approve this API contract baseline (Recommended)" | Approved request: `schemaVersion=1`, `unit`, `material`, `profile`, `settings`, `demand`; settings fields and enums below. Unique ordinal line IDs max 64; material/profile max 128; stable error codes/field errors. Remaining envelopes/paging stay scoped. Portable format still open. | [#11](https://github.com/AhmedAbdElbary/saveIt/issues/11); TA-006, TA-007, TA-010, TA-020. |

For QD-043, the approved settings names are `stockLength`, `bladeWidth`,
`kerfAccountingMode` (`ActualCut` / `ConservativePerPiece`),
`actualCutBoundaryPolicy`, `startTrim`, `endTrim`, `minReusableRemnant`,
`objective` (`BarsThenWaste` / `WasteThenBars`), and optional `requestedLimits`.
Demand rows have `lineId`, `length`, `quantity`. Result content includes
`schemaVersion`, `jobId`, algorithm/version, termination reason,
`optimalityProven`, immutable effective settings/limits, canonical demand,
per-bar allocations/cuts/kerf/classified remainders and totals.

The review subsequently identified the need to distinguish committed terminal
outcome from raw solver termination. The plan assigns that refinement to the
contract/finalization owners (TA-007); the original QD-043 answer must not be
misquoted as approval of every later field-level refinement.

### Independent developer batches

Context: [published two-developer batch plan](https://github.com/AhmedAbdElbary/saveIt/issues/2#issuecomment-6445110153).
The intermediate four-batch option was not the final approved split.

| ID | Agent question, summarized | User answer / evidence | Disposition and effective decision | Affected tickets / assumptions |
| --- | --- | --- | --- | --- |
| QD-044 | Given the connected live backlog, use shared foundation, then four parallel batches, then integration rather than removing real blockers? | "Shared foundation first, then four parallel batches and final integration (Recommended)" | Staged strategy approved. The number of batches was later superseded by UD-015 and QD-047; preserve the shared-foundation/real-integration principle. | [Tracker #2](https://github.com/AhmedAbdElbary/saveIt/issues/2); TA-038. |
| QD-045 | Re-scope tickets to frozen-interface/test-double acceptance and add two gate tickets, or preserve existing end-to-end criteria with a larger foundation? | "Keep existing end-to-end ticket criteria and complete a larger foundation first" | Re-scoping proposal rejected. Do not weaken existing ticket criteria, introduce production mocks, or add gate tickets under that rejected proposal. | [Tracker #2](https://github.com/AhmedAbdElbary/saveIt/issues/2), [published batch plan](https://github.com/AhmedAbdElbary/saveIt/issues/2#issuecomment-6445110153); TA-038. |
| QD-046 | Apply the proposed four-batch split with 22 foundation, 3/2/2/4 batch tickets and 3 final-integration tickets? | "make it only two batches and reassess the shared foundation tickets" | Four-batch membership not approved. The user redirected the plan to two batches; QD-047 settles the replacement. | [Tracker #2](https://github.com/AhmedAbdElbary/saveIt/issues/2); TA-038. |
| QD-047 | Choose 8 foundation + parallel batches of 13 and 8 + 7 integration, or 21 foundation + batches of 7 and 5 + 3 verification? | "Use the 8-ticket foundation and larger parallel batches (Recommended)" | Approved current execution grouping. Real shared artifacts must be accepted/integrated first; final integration includes feature work, not only verification. No existing blocker/criterion is removed. | [Tracker #2](https://github.com/AhmedAbdElbary/saveIt/issues/2), [published batch plan](https://github.com/AhmedAbdElbary/saveIt/issues/2#issuecomment-6445110153); TA-038. |

### Portable settings JSON contract (`#21` / P1-19, 2026-12-22)

Decisions recorded from user approvals on `2026-12-22` (`07:38–07:39 UTC`),
closing the `TA-020` deferral from `QD-036`–`QD-038`. Full specification and
golden valid/invalid examples live in
[docs/portable-settings-contract.md](portable-settings-contract.md).

| ID | Agent question, summarized | User answer / evidence | Disposition and effective decision | Affected tickets / assumptions |
| --- | --- | --- | --- | --- |
| QD-048 | For `TA-005` length representation in portable settings JSON (`D1`), choose stored `Int64` internal units (Option A), declared-unit exact decimal strings + `"unit"` (Option B, recommended), or dual object (Option C)? | Option B approved (`2026-12-22 07:38–07:39 UTC`). | Approved. Use declared-unit exact decimal strings with required `"unit"` (`"mm"`, `"cm"`, or `"m"`), reusing `LengthOperations.Parse`/`Format` (`1,600` internal values/mm, `10 km` max). Supersedes the deferred stored-integer proposal in `QD-036`. | [#21](https://github.com/AhmedAbdElbary/saveIt/issues/21), [#22](https://github.com/AhmedAbdElbary/saveIt/issues/22); TA-005, TA-020. |
| QD-049 | For portable envelope, field names, discriminator, and `requestedLimits` (`D2`), approve flat top-level `camelCase` matching `/api/v1` with required `"format": "cutting-optimizer-settings"`, Domain defaults on omission (no explicit `null`), and both sibling fields required when `requestedLimits` is present (Option A)? | Option A approved (`2026-12-22 07:38–07:39 UTC`). | Approved. Flat top-level keys (`schemaVersion`, `format`, `unit`, `stockLength`, `bladeWidth`, `kerfAccountingMode`, `actualCutBoundaryPolicy`, `startTrim`, `endTrim`, `minReusableRemnant`, `objective`, `requestedLimits`). Excludes job demand, material/profile, results, preview samples, owner/DB config, and server ceilings. | [#21](https://github.com/AhmedAbdElbary/saveIt/issues/21), [#22](https://github.com/AhmedAbdElbary/saveIt/issues/22), [#36](https://github.com/AhmedAbdElbary/saveIt/issues/36); TA-020. |
| QD-050 | For strict parsing, versioning/migration, export canonicalization, and doc scope (`D3`–`D6`), approve strict UTF-8 (no BOM)/1 MiB/no-comments/no-unknowns/no-duplicates/no-nulls/`MaxDepth=32`, integer `schemaVersion: 1` only with no automatic migration, 2-space LF canonical export omitting unset `requestedLimits`, and docs-only updates without touching `AGENTS.md` (Option A)? | Option A approved (`2026-12-22 07:38–07:39 UTC`). | Approved. Creates `docs/portable-settings-contract.md`, updates `TA-020` and this log, and adds brief pointers in `docs/1d-cutting-logic.md` and `docs/phase-1-implementation-plan.md`. Does not approve a file HTTP endpoint (`TA-021`) or modify `AGENTS.md`. | [#21](https://github.com/AhmedAbdElbary/saveIt/issues/21), [#22](https://github.com/AhmedAbdElbary/saveIt/issues/22), [#36](https://github.com/AhmedAbdElbary/saveIt/issues/36); TA-020, TA-021. |

### Phase 1 PDF script-boundary decision (`#86` / P1-39, 2026-12-28)

| ID | Agent question, summarized | User answer / evidence | Disposition and effective decision | Affected tickets / assumptions |
| --- | --- | --- | --- | --- |
| QD-051 | For `TA-029` vs `TA-006`, accept and document the Phase 1 IBM Plex Sans (Extended Latin, Cyrillic, Greek) PDF script boundary with explicit `CutSheetRenderingException` on uncovered code points (Option A), or expand bundled fonts / HarfBuzz shaping (Option B)? | Option A selected and authorized (`2026-12-28`). | Approved. Phase 1 accepts Extended Latin, Cyrillic, and Greek via bundled IBM Plex Sans Regular + Bold (SIL OFL-1.1) and explicitly fails with `CutSheetRenderingException` (`500 report_rendering_failed`) on uncovered Unicode code points (e.g., CJK `U+92FC`). Zero new NuGet/font packages; multi-script fallback and HarfBuzz shaping remain deferred post-Phase 1. | [#32](https://github.com/AhmedAbdElbary/saveIt/issues/32), [#33](https://github.com/AhmedAbdElbary/saveIt/issues/33), [#86](https://github.com/AhmedAbdElbary/saveIt/issues/86), [#37](https://github.com/AhmedAbdElbary/saveIt/issues/37); TA-006, TA-029. |

### Phase 1 final acceptance and `AGENTS.md` synchronization (`#37` / P1-33, 2026-12-28)

| ID | Agent question, summarized | User answer / evidence | Disposition and effective decision | Affected tickets / assumptions |
| --- | --- | --- | --- | --- |
| QD-052 | Accept all 6 Phase 1 residual limitations (`TA-029` Option A, `#86` `<h1>` SignalR hydration, `TA-033` manual Linux `Category=Capacity`, `TA-034` internal-only deployment, `QD-006` cooperative deadlines, floating `aspnet:10.0` runtime tag advisory) and authorize applying the proposed `AGENTS.md` synchronization diff in `docs/phase-1-handoff.md` §4? | Explicit approval granted (`2026-12-28`). | Approved. Records Phase 1 acceptance against verified `c7bd80d` evidence (`CI` `52291065241`, `Pages` `52291065204`, local Windows `977/977`, isolated Compose `-p saveit-accept-p133`) and applies the approved `AGENTS.md` synchronization diff in [PR #104](https://github.com/AhmedAbdElbary/saveIt/pull/104). | [#37](https://github.com/AhmedAbdElbary/saveIt/issues/37), [PR #104](https://github.com/AhmedAbdElbary/saveIt/pull/104); TA-035. |

### Direct user instructions and authorization boundaries

These instructions were not answers to an agent question, but are included so
the register does not omit decisions communicated directly by the user.

| ID | User instruction / short evidence | Recorded decision and boundary | Relevant tickets / records |
| --- | --- | --- | --- |
| UD-001 | "use https://www.carbondesignsystem.com/ for ui design as a design system" and request an indicative element showing each setting's effect on cutting. | Approved Carbon reference and indicative settings feedback; QD-011 and QD-029 refine preview/integration choices. | [#23](https://github.com/AhmedAbdElbary/saveIt/issues/23), [#25](https://github.com/AhmedAbdElbary/saveIt/issues/25); TA-024, TA-026. |
| UD-002 | Add all required information to AGENTS.md, keep it synchronized "after confirmation with user", and require user approval for assumptions. | Approved repository-local guide maintenance/approval policy. Do not interpret it as standing permission to silently rewrite the guide or approve open designs. | [#7](https://github.com/AhmedAbdElbary/saveIt/issues/7), [AGENTS.md](../AGENTS.md). |
| UD-003 | Cross-check all docs with "two independant models from different companies with max effort". | Authorized two independent maximum-effort documentation reviews, not automatic acceptance of every review suggestion. QD-012 through QD-014 record separately approved resolutions. | [#7](https://github.com/AhmedAbdElbary/saveIt/issues/7), [initial session summary](sessions/20261027T092323Z-001-copilot-app-session-saving.md). |
| UD-004 | Create a Phase 1 implementation plan and GitHub tickets with bounded execution, testable deliverables, independent-agent context, acceptance/review guidance and dependencies. | Approved planning/issue-creation scope; not application implementation or implicit permission to merge repository files. | [Tracker #2](https://github.com/AhmedAbdElbary/saveIt/issues/2), [implementation plan](phase-1-implementation-plan.md). |
| UD-005 | "cross check implmenetation plan with two indepenent models opos 5.5 and argon" | Authorized independent Claude Opus 5.5 and Gemini 4 Argon draft-plan reviews. Review-generated product choices still require scoped approval. | [Tracker #2](https://github.com/AhmedAbdElbary/saveIt/issues/2), TA-007 through TA-037 where relevant. |
| UD-006 | "let other design decisions be given with each ticket scope, skkip not for tickets planning" | Supersedes QD-019's blanket up-front resolution workflow. Keep unresolved choices inside affected tickets; continue unrelated planning but obtain approval before depending on an assumption. | All work tickets; [grouping guide](ticket-planning-and-grouping.md). |
| UD-007 | Group issues by change scope, "such as but not limited to UI, db, domain, logic". | Approved scope grouping in addition to the dependency view; grouping is not execution order or proof of independence. | [Tracker #2](https://github.com/AhmedAbdElbary/saveIt/issues/2), [grouping guide](ticket-planning-and-grouping.md). |
| UD-008 | Put grouping definitions in a separate file and refer to it in AGENTS.md for later planning. | Authorized the reusable guide and its agent-entry-point reference, not unrelated technical guide rewrites. | [grouping guide](ticket-planning-and-grouping.md), [AGENTS.md](../AGENTS.md). |
| UD-009 | Create a descriptively named assumptions file with every ticket assumption, ticket number, readable format, and AGENTS.md instructions. | Authorized this register and references. Use actual issue links, explicit statuses/evidence, no invented numbers and no assumption-as-approval shortcut. | [This register](ticket-assumptions-register.md), [AGENTS.md](../AGENTS.md), TA-001 through TA-038. |
| UD-010 | "I want all tickets to be ai-agent-ready" | Required self-contained relevant context, bounded chunks, scope exclusions, testable acceptance, reviewer checks, assumptions and actual dependencies. Agent-ready does not mean prerequisites are already complete. | All work tickets, [Tracker #2](https://github.com/AhmedAbdElbary/saveIt/issues/2). |
| UD-011 | Save context under docs/sessions with timestamp/sequence/harness/subject names and a manual command. | Authorized the saving feature; QD-015 through QD-018 settle placement, summary content, triggers and naming. | [save-session skill](../.github/skills/save-session/SKILL.md), [session records](sessions/). |
| UD-012 | "merge current branch into develop branch then push" | Later explicit authorization for that operation, replacing the absence of consent at QD-042. Not standing permission for future commits/pushes/merges/PRs. The actual operation is recorded separately in the linked handoff. | [publication handoff](sessions/20261027T124251Z-004-copilot-app-develop-merge-and-milestones.md), TA-001, TA-002. |
| UD-013 | Add repository milestones with Phase 1 first, a proper description, and all Phase 1 tickets linked. | Authorized milestone creation/assignment, not feature completion or new delivery dates. The earlier handoff records four milestones and 38 assignments as execution evidence, not a new approval claim. | [Phase 1 milestone](https://github.com/AhmedAbdElbary/saveIt/milestone/1), [publication handoff](sessions/20261027T124251Z-004-copilot-app-develop-merge-and-milestones.md). |
| UD-014 | Split current open tickets into four batches so separate developers have no external dependencies. | Initial goal, later superseded as to batch count. The agent reported the connected dependency graph rather than claiming relabeling could remove blockers; QD-044 onward records the choices. | [Tracker #2](https://github.com/AhmedAbdElbary/saveIt/issues/2), TA-038. |
| UD-015 | "make it only two batches and reassess the shared foundation tickets" | Supersedes the four-batch count; QD-047 approves the final 8/(13+8)/7 arrangement. No developer assignment or implementation completion is implied. | [published batch plan](https://github.com/AhmedAbdElbary/saveIt/issues/2#issuecomment-6445110153), TA-038. |
| UD-016 | On 2026-10-29: "save your questions and user decisions into assumption regeser.md" | Authorized adding this question/decision evidence to the existing descriptive register, not creating a second misspelled file, approving deferred choices, or committing/publishing changes. | This question/decision log and its task-completion session summary. |
| UD-017 | On 2026-10-29: "create pr to merge these assumpotions register changes into develop" | Authorizes committing/pushing the assumptions-register change and opening a PR targeting develop, not merging that PR or including unrelated local planning edits. | This register and the resulting assumptions-register PR. |

### Current decision summary and unresolved follow-through

- **Approved, do not reopen without cause:** durable-start eligibility, configurable
  actual-cut boundaries, conservative feasibility, all-terminal atomic
  finalization, exact metric units, required inputs, files-only reusable settings,
  PostgreSQL everywhere, approved initial ceilings, solver direction, first-recorded
  interruption, native Carbon/Blazor, SkiaSharp direction, restricted deployment,
  API baseline, session-saving triggers/naming, and the two-batch execution model.
  For current saved-file content, follow the 2026-10-29 user-prompts/questions/
  answers-only policy rather than the historical QD-016 summary-content choice.
- **Still deferred:** none from the portable settings schema gate (`TA-020`
  was approved on `2026-12-22` for issue `#21`; see
  [docs/portable-settings-contract.md](portable-settings-contract.md) and
  `QD-048`–`QD-050`). The serializer (`#22` / P1-20) is implemented; file
  transport (`TA-021` / `#36` / P1-34) is approved and implemented by `#36`.
- **Still scoped:** exact dependency/reference matrix, decimal lexical rules,
  identifier grammar, search work/checkpoint details, remaining lifecycle/evidence
  representation, SQL predicates, validation/finalization exhaustion behavior,
  paging/error envelopes, upload handoff, visual details, fonts/native assets,
  report resource policy, operational procedures and measurable test thresholds.
  Their existing `TA-NNN` statuses are not changed by this retrospective log.
- **Authorization history:** QD-042 was skipped; UD-012 later authorized the
  recorded develop merge/push only. UD-017 now authorizes an assumptions-register
  PR into develop, not its merge. Unrelated batch-planning edits remain local.
- **Follow-through:** this task records evidence only. It does not rewrite older
  specifications/AGENTS.md, change GitHub issue states/assignees/dependencies,
  implement the application, or claim the foundation is complete.

For future decision entries, record the summarized question or direct instruction,
the actual answer/evidence, affected tickets/assumptions, current disposition,
and any superseding record. Link the answer from the affected assumption rather
than treating a generic approval of a different decision as consent.
