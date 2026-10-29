# Ticket assumptions register

This is the central, human-readable record of assumptions and unresolved choices
associated with repository tickets. Recording an assumption does **not** approve
it or permit an agent to implement it.

Use this register with the [ticket planning and grouping guide](ticket-planning-and-grouping.md)
and the approval rules in [AGENTS.md](../AGENTS.md).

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

## Current ticket reference state

All 37 Phase 1 work issues have been created and are indexed in the
[implementation plan](phase-1-implementation-plan.md) and its live GitHub tracker.
The links in each row below are actual issue numbers verified from GitHub;
planning IDs remain visible so they cannot be confused with issue numbers.
Approval/verification statuses remain unchanged by issue creation.

## Assumptions and scoped-choice index

| ID | Owner / affected plan tickets | Statement or unresolved choice | Status | Required resolution/evidence |
| --- | --- | --- | --- | --- |
| TA-001 | [P1-00 / #7](https://github.com/AhmedAbdElbary/saveIt/issues/7); all downstream tickets | Local revised documents can be read by independent GitHub agents before they are published. | Invalid assumption | The later explicit merge/push instruction published the initial source on develop in merge 41da746. Source availability is now verified; P1-00 still needs confirmation for remaining guide/spec reconciliation. The original pre-publication assumption remains invalid. |
| TA-002 | [P1-00 / #7](https://github.com/AhmedAbdElbary/saveIt/issues/7); all downstream tickets | Synchronizing only PostgreSQL/files-only wording is sufficient to reconcile the old specifications. | Invalid assumption | Synchronize all approved decisions, including units, budgets, interruption precedence, heuristic, API, Carbon, PDF, and deployment. Older open-decision lists must not reopen settled choices. |
| TA-003 | [P1-01 / #3](https://github.com/AhmedAbdElbary/saveIt/issues/3); [P1-08 / #11](https://github.com/AhmedAbdElbary/saveIt/issues/11), [P1-10 / #14](https://github.com/AhmedAbdElbary/saveIt/issues/14) | The complete permitted project-reference matrix is already specified by the high-level dependency direction. | Pending approval | Approve the exact reference matrix and boundary assertions before relying on additional edges such as Application-to-Shared. |
| TA-004 | [P1-01 / #3](https://github.com/AhmedAbdElbary/saveIt/issues/3); [P1-11 / #13](https://github.com/AhmedAbdElbary/saveIt/issues/13), [P1-22 / #23](https://github.com/AhmedAbdElbary/saveIt/issues/23), [P1-27 / #32](https://github.com/AhmedAbdElbary/saveIt/issues/32) | Exact selected SDK/package/native-asset versions are compatible with the approved toolchain. | Pending verification | Inspect primary compatibility/license data, pin stable versions, and verify restore/build on target platforms. Do not silently substitute a different library or framework. |
| TA-005 | [P1-02 / #8](https://github.com/AhmedAbdElbary/saveIt/issues/8); [P1-08 / #11](https://github.com/AhmedAbdElbary/saveIt/issues/11), [P1-23 / #26](https://github.com/AhmedAbdElbary/saveIt/issues/26) | Accepted decimal syntax and formatting details beyond exact mm/cm/m conversion are settled. | Pending approval | Confirm lexical grammar and presentation without rounding or changing physical lengths; test long decimal inputs and invalid syntax. |
| TA-006 | [P1-03 / #6](https://github.com/AhmedAbdElbary/saveIt/issues/6); [P1-08 / #11](https://github.com/AhmedAbdElbary/saveIt/issues/11) | Identifier/text grammar, casing/whitespace handling, and permitted label characters are fully defined by their maximum lengths. | Pending approval | Approve remaining validation/normalization rules and preserve ordinal line identity in tests. |
| TA-007 | [P1-05 / #4](https://github.com/AhmedAbdElbary/saveIt/issues/4); [P1-07 / #5](https://github.com/AhmedAbdElbary/saveIt/issues/5), [P1-08 / #11](https://github.com/AhmedAbdElbary/saveIt/issues/11), [P1-09 / #12](https://github.com/AhmedAbdElbary/saveIt/issues/12), [P1-14 / #20](https://github.com/AhmedAbdElbary/saveIt/issues/20) | Solver termination vocabulary, committed job outcome, and result metadata can be defined independently. | Pending approval | Assign a single vocabulary/contract owner; distinguish solver stop evidence from the winning durable outcome and test cancellation overriding solver completion. |
| TA-008 | [P1-06 / #10](https://github.com/AhmedAbdElbary/saveIt/issues/10); [P1-01 / #3](https://github.com/AhmedAbdElbary/saveIt/issues/3) | The optimizer adapter's project placement is already fixed. | Pending approval | Record the placement while preserving the approved six-project structure and dependency direction; no Domain-to-Application dependency. |
| TA-009 | [P1-07 / #5](https://github.com/AhmedAbdElbary/saveIt/issues/5); [P1-06 / #10](https://github.com/AhmedAbdElbary/saveIt/issues/10), [P1-31 / #34](https://github.com/AhmedAbdElbary/saveIt/issues/34) | Candidate-evaluation counting, seed accounting, move enumeration, and cancellation checkpoints are completely specified by the numeric budget. | Pending approval | Approve the deterministic work unit/order/checkpoint schedule; define testable exhaustion before and after a complete incumbent. |
| TA-010 | [P1-08 / #11](https://github.com/AhmedAbdElbary/saveIt/issues/11); [P1-17 / #19](https://github.com/AhmedAbdElbary/saveIt/issues/19), [P1-18 / #24](https://github.com/AhmedAbdElbary/saveIt/issues/24) | Paging cursors/defaults/caps, exact response envelopes, key limits, and machine-error vocabulary are fully frozen. | Pending approval | Settle only the remaining details within the already approved API baseline; do not reopen approved resource/status semantics. |
| TA-011 | [P1-09 / #12](https://github.com/AhmedAbdElbary/saveIt/issues/12); [P1-08 / #11](https://github.com/AhmedAbdElbary/saveIt/issues/11), [P1-17 / #19](https://github.com/AhmedAbdElbary/saveIt/issues/19) | Job/attempt/usage mappings can be implemented before their underlying state/evidence contracts exist. | Invalid assumption | Correct contract ownership/dependencies or defer those mappings to their owner; demonstrate compiling interfaces without invented sibling types. |
| TA-012 | [P1-09 / #12](https://github.com/AhmedAbdElbary/saveIt/issues/12); [P1-13 / #17](https://github.com/AhmedAbdElbary/saveIt/issues/17), [P1-14 / #20](https://github.com/AhmedAbdElbary/saveIt/issues/20), [P1-16 / #15](https://github.com/AhmedAbdElbary/saveIt/issues/15), [P1-18 / #24](https://github.com/AhmedAbdElbary/saveIt/issues/24) | Retry-pending and claimed-but-not-started jobs need no explicit representation/convergence rule. | Pending approval | Specify their representation and finalizer owner while preserving already approved eligibility and cancellation rules. Include no-live-lease cancellation and pre-start claim-crash cases. |
| TA-013 | [P1-10 / #14](https://github.com/AhmedAbdElbary/saveIt/issues/14); [P1-12 / #18](https://github.com/AhmedAbdElbary/saveIt/issues/18), [P1-13 / #17](https://github.com/AhmedAbdElbary/saveIt/issues/17), [P1-14 / #20](https://github.com/AhmedAbdElbary/saveIt/issues/20) | Relational/JSONB layout, indexes, query adapters, and shared test seeding are implied by an EF migration. | Pending approval | Define storage/query ownership and needed indexes/seed helpers; map approved immutable result/usage contracts without fake implementations. |
| TA-014 | [P1-11 / #13](https://github.com/AhmedAbdElbary/saveIt/issues/13) | Integration fixture lifetime/isolation and local PostgreSQL setup are already implemented. | Pending verification | Verify the actual checkout; implement isolated PostgreSQL 18 fixtures and assign local-development startup configuration an explicit owner. |
| TA-015 | [P1-12 / #18](https://github.com/AhmedAbdElbary/saveIt/issues/18); [P1-03 / #6](https://github.com/AhmedAbdElbary/saveIt/issues/6), [P1-04 / #9](https://github.com/AhmedAbdElbary/saveIt/issues/9) | Structural validation alone proves a piece fits a fresh bar under the selected kerf policy. | Invalid assumption | Compose structural validation with shared fresh-bar accounting. Test 99 on 100 with 3 kerf/full policy and conservative 100 on 100 before acceptance, with no job/eligibility. |
| TA-016 | [P1-13 / #17](https://github.com/AhmedAbdElbary/saveIt/issues/17); [P1-12 / #18](https://github.com/AhmedAbdElbary/saveIt/issues/18), [P1-14 / #20](https://github.com/AhmedAbdElbary/saveIt/issues/20) | SQL/isolation predicates and port segregation can be left implicit while acceptance and claim adapters are built in parallel. | Pending approval | Establish transaction predicates and separately implementable capabilities; use real database race evidence, not process-local locks. |
| TA-017 | [P1-15 / #16](https://github.com/AhmedAbdElbary/saveIt/issues/16); [P1-14 / #20](https://github.com/AhmedAbdElbary/saveIt/issues/20), [P1-16 / #15](https://github.com/AhmedAbdElbary/saveIt/issues/15) | The response to exhausting the 5-second validation/finalization budget is defined by the duration alone. | Pending approval | Decide budget coverage and handling of validation expiry versus persistence failure within this scope; preserve recoverability and never expose partial finalization. |
| TA-018 | [P1-16 / #15](https://github.com/AhmedAbdElbary/saveIt/issues/15) | Infrastructure-failure classification and expired-attempt reconciliation need no further details. | Pending approval | Define classifier/reconciliation behavior, lease-free cancellation convergence, and retry exhaustion without changing the approved three-attempt/1s/5s policy. |
| TA-019 | [P1-18 / #24](https://github.com/AhmedAbdElbary/saveIt/issues/24); [P1-09 / #12](https://github.com/AhmedAbdElbary/saveIt/issues/12), [P1-14 / #20](https://github.com/AhmedAbdElbary/saveIt/issues/20), [P1-16 / #15](https://github.com/AhmedAbdElbary/saveIt/issues/15), [P1-30 / #35](https://github.com/AhmedAbdElbary/saveIt/issues/35) | A job in Queued state necessarily has no usage eligibility. | Invalid assumption | Eligibility follows the committed initial start, not state/attempt count. A queued retry retains earlier eligibility; a claimed but unstarted job may have an attempt and still be ineligible. |
| TA-020 | [P1-19 / #21](https://github.com/AhmedAbdElbary/saveIt/issues/21); [P1-20 / #22](https://github.com/AhmedAbdElbary/saveIt/issues/22) | The approved API schema also approves portable configuration field names, exact length representation, version, or migration policy. | Invalid assumption | The user explicitly deferred the portable JSON contract. Obtain separate approval with export/import golden cases before implementing it. |
| TA-021 | [P1-34 / #36](https://github.com/AhmedAbdElbary/saveIt/issues/36); [P1-20 / #22](https://github.com/AhmedAbdElbary/saveIt/issues/22), [P1-23 / #26](https://github.com/AhmedAbdElbary/saveIt/issues/26) | Settings file handoff requires or already has an approved new HTTP endpoint. | Pending approval | Choose in-circuit/server Application handoff or obtain approval for the route. Enforce the approved 1 MiB cap consistently; do not assume framework upload/message defaults match it. |
| TA-022 | [P1-21 / #27](https://github.com/AhmedAbdElbary/saveIt/issues/27); [P1-06 / #10](https://github.com/AhmedAbdElbary/saveIt/issues/10), [P1-09 / #12](https://github.com/AhmedAbdElbary/saveIt/issues/12) | Optimizer/job/usage fake interfaces already exist when the independent preview ticket becomes ready. | Invalid assumption | Fix dependencies or prove isolation through the preview dependency graph without those unavailable ports; never invent their interfaces in the preview ticket. |
| TA-023 | [P1-21 / #27](https://github.com/AhmedAbdElbary/saveIt/issues/27); [P1-08 / #11](https://github.com/AhmedAbdElbary/saveIt/issues/11) | The illustrative preview geometry/revision DTO is completely specified. | Pending approval | Freeze the remaining DTO details without changing domain rules or implying that a sample plan is an optimization result. |
| TA-024 | [P1-22 / #23](https://github.com/AhmedAbdElbary/saveIt/issues/23) | Exact Carbon theme, native control wrappers, and early browser/a11y CI integration are settled. | Pending approval | Approve the scoped presentation choices and verify native accessible behavior, locally built assets, and CI ownership. |
| TA-025 | [P1-23 / #26](https://github.com/AhmedAbdElbary/saveIt/issues/26); [P1-20 / #22](https://github.com/AhmedAbdElbary/saveIt/issues/22), [P1-24 / #25](https://github.com/AhmedAbdElbary/saveIt/issues/25), [P1-25 / #31](https://github.com/AhmedAbdElbary/saveIt/issues/31), [P1-34 / #36](https://github.com/AhmedAbdElbary/saveIt/issues/36) | The entire settings form, live preview, and manual submission must wait for portable-file schema approval. | Invalid assumption | Separate file actions from the in-memory settings form; block only the file-dependent action on P1-19/P1-20. |
| TA-026 | [P1-24 / #25](https://github.com/AhmedAbdElbary/saveIt/issues/25) | Exact preview sample layout/highlight behavior is fixed by the general requirement. | Pending approval | Resolve layout within the approved Carbon/accessibility rules, label samples and non-scale detail, and preserve physical lengths across display-unit changes. |
| TA-027 | [P1-25 / #31](https://github.com/AhmedAbdElbary/saveIt/issues/31) | Browser polling/backoff and in-session idempotency-key retention details are settled. | Pending approval | Confirm bounded polling and safe retry behavior; an uncertain submission must not silently receive a new key. |
| TA-028 | [P1-26 / #29](https://github.com/AhmedAbdElbary/saveIt/issues/29); [P1-28 / #33](https://github.com/AhmedAbdElbary/saveIt/issues/33), [P1-29 / #28](https://github.com/AhmedAbdElbary/saveIt/issues/28) | A PDF endpoint automatically supplies the result page's download action. | Invalid assumption | Give the UI action an explicit owner and dependency; verify it in the browser journey instead of leaving verification work to implement it. |
| TA-029 | [P1-27 / #32](https://github.com/AhmedAbdElbary/saveIt/issues/32) | The chosen bundled font covers all accepted text and required Linux native assets already load. | Pending verification | Verify licenses, glyph coverage, shaping/layout needs, native loading, and semantic PDF content on Linux; resolve uncovered requirements before shipping. |
| TA-030 | [P1-28 / #33](https://github.com/AhmedAbdElbary/saveIt/issues/33); [P1-31 / #34](https://github.com/AhmedAbdElbary/saveIt/issues/34) | PDF cache/resource limits are implied by the solver deadline. | Pending approval | Decide any additional report bounds/caching explicitly in scope; do not claim a solver budget constrains rendering. |
| TA-031 | [P1-29 / #28](https://github.com/AhmedAbdElbary/saveIt/issues/28); [P1-22 / #23](https://github.com/AhmedAbdElbary/saveIt/issues/23) | Automated accessibility thresholds, fixtures/selectors, and test readiness are completely specified. | Pending approval | Agree actionable criteria and stable fixtures; include keyboard/error/non-color checks and keep feature tests running before the final journey ticket. |
| TA-032 | [P1-30 / #35](https://github.com/AhmedAbdElbary/saveIt/issues/35) | Fault hooks and process/transaction barriers can be inferred from happy-path tests. | Pending approval | Define deterministic safe fault points and real rollback/restart scenarios; no broad process termination or production-data tests. |
| TA-033 | [P1-31 / #34](https://github.com/AhmedAbdElbary/saveIt/issues/34) | Approved starting ceilings are already proven throughput or memory guarantees. | Invalid assumption | Measure and report actual workloads/outcomes; additional resource/pass thresholds need approval, not silent escalation. |
| TA-034 | [P1-32 / #30](https://github.com/AhmedAbdElbary/saveIt/issues/30) | Host, secret injection, health, backup/restore, and private-access procedures are already selected and verified. | Pending approval | Resolve operational details in scope, verify isolated commands and private topology, and do not infer permission to provision a host. |
| TA-035 | [P1-33 / #37](https://github.com/AhmedAbdElbary/saveIt/issues/37) | Closed tickets or a written acceptance matrix prove all Phase 1 behavior works. | Invalid assumption | Require actual requirement-to-artifact/test evidence and explicit acceptance of residual limitations; approval is not implementation completion. |
| TA-036 | [P1-35 / #38](https://github.com/AhmedAbdElbary/saveIt/issues/38); [P1-17 / #19](https://github.com/AhmedAbdElbary/saveIt/issues/19), [P1-20 / #22](https://github.com/AhmedAbdElbary/saveIt/issues/22), [P1-21 / #27](https://github.com/AhmedAbdElbary/saveIt/issues/27) | Shared HTTP binding, error, size-limit and registration infrastructure already has an implementation owner. | Invalid assumption | P1-35 now explicitly owns this plumbing and dependent endpoint tickets consume it; verify implementation before relying on it. |
| TA-037 | [P1-36 / #39](https://github.com/AhmedAbdElbary/saveIt/issues/39); [P1-09 / #12](https://github.com/AhmedAbdElbary/saveIt/issues/12), [P1-17 / #19](https://github.com/AhmedAbdElbary/saveIt/issues/19), [P1-28 / #33](https://github.com/AhmedAbdElbary/saveIt/issues/33) | Read/query services exist merely because schema and mutation adapters were implemented. | Invalid assumption | P1-09 defines the query ports and P1-36 implements them; HTTP mapping consumes accepted adapters rather than inventing missing services. |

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
This resolves source availability, not all of P1-00's documentation reconciliation
or any application's implementation. Earlier session records retain their
accurate pre-publication state.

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

At handoff, include the assumption IDs and any unresolved approval in the session
summary. Before a ticket is declared complete, confirm that no acceptance claim
depends on a pending, invalid, rejected, or superseded assumption.
