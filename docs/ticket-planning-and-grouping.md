# Ticket planning and scope grouping

This is the reusable convention for planning, creating, grouping, and reviewing
GitHub issues in this repository. It applies to future phases as well as Phase 1.
It defines planning structure, not permission to change product requirements,
publish local drafts, or implement an unapproved design.

## Implementation conventions

Start new feature and bug-fix ticket branches from `develop`, selecting the
base explicitly even when a repository or tool defaults to `main`. This also
applies to agent sessions and worktrees. Hotfix branches still start from `main`.
Follow the [repository branch and review policy](repository-branch-and-review-policy.md)
for naming, merge flow, and review requirements.

Use explicit curly-braced block bodies for methods and functions, not
expression-bodied shorthand. Apply the [agent guide's code style](../AGENTS.md#ticket-branches-and-code-style)
to production code, tests, and documentation examples.

Ignore files under `docs/sessions/` while studying, planning, implementing, or
reviewing code and pull requests unless explicitly instructed by the user
(while keeping the session-saving write policy in
[AGENTS.md](../AGENTS.md#save-conversation-and-handoff-context) intact).

## Scope taxonomy

Group tickets by the capability or surface being changed, not by their position
in a roadmap. Use the exact stable label names below.

| Scope | GitHub label | Primary responsibility | Boundary |
| --- | --- | --- | --- |
| UI | `scope:ui` | Blazor pages/components, forms, interaction, visual feedback, and accessibility behavior. | HTTP endpoints are API work; shared cutting rules belong to Domain. |
| Database | `scope:db` | EF mappings, migrations, constraints, transaction implementation, database concurrency, and persistence queries. | Worker scheduling/state orchestration is Jobs; metering policy is Usage. |
| Domain | `scope:domain` | Value objects, invariants, problem/result models, physical feasibility, material accounting, and objective comparison. | Candidate search and improvement strategies are Logic; transport formats are not domain models. |
| Logic | `scope:logic` | Optimizer strategies, deterministic search/budgets, and server-side cutting/preview evaluation workflows. | Reuse Domain rules; do not duplicate them in solver, browser, or report code. |
| API/contracts | `scope:api` | External DTOs, mappings, HTTP routes, binding, error envelopes, paging, and request/replay contracts. | Portable settings-file format is Configuration; persistence is not an HTTP concern. |
| Jobs | `scope:jobs` | Background execution, attempts, lifecycle transitions, cancellation, timeout, retries, recovery, and lease orchestration. | SQL/transaction mechanics are Database; authoritative usage semantics are Usage. |
| Usage/audit | `scope:usage` | Eligibility, metering evidence, attempt auditing, trusted attribution, and honest known/unknown measurements. | Operational logs are not authoritative usage. Pricing/payment work is not implied by this scope. |
| Configuration | `scope:configuration` | Reusable settings formats, import/export, version handling, configuration validation, and settings boundaries. | A settings screen is UI; the existence of this scope does not authorize database profiles or new defaults. |
| Reporting | `scope:reporting` | PDF/report models, rendering, pagination, fonts/native assets, and historical-result reporting. | Reports consume saved results, not a new optimizer run. A download endpoint also touches API. |
| Tests/verification | `scope:tests` | Test infrastructure, cross-component regression suites, fault/race scenarios, capacity evidence, and acceptance verification. | Focused tests are mandatory within feature tickets and do not automatically make every ticket a Tests ticket. |
| Build/CI | `scope:build` | Solution/toolchain setup, dependency management, asset-build tooling, build automation, and CI infrastructure. | A new regression suite is Tests work even when it also wires a CI job. |
| Operations | `scope:ops` | Packaging, deployment topology, private access, health/readiness, backup/restore, and operational runbooks. | A deployment artifact does not authorize host provisioning or public launch. |
| Documentation | `scope:docs` | Approved specifications, decision records, agent/planning guidance, publication baselines, and documentation-only deliverables. | Feature documentation updates belong to their feature ticket unless they are an independent deliverable. |

These are label definitions. Their presence in this file does not mean labels
or issues have already been created on GitHub.

## Primary scope and secondary areas

Every ticket must declare exactly one **primary scope** in its body and in the
tracker's primary-scope column. Choose the scope owning the principal verifiable
deliverable. Apply that scope's GitHub label.

Add secondary `scope:*` labels only for areas the ticket actually changes or
must integrate/review as part of its deliverable. Since GitHub labels do not
inherently distinguish primary from secondary, the body/tracker declaration is
the authority for that distinction. Do not infer the primary scope from label
order. Count tickets by primary scope when totals must not double-count.

Examples:

- A kerf feasibility value object: primary Domain; its unit tests do not require
  a Tests label.
- A new cancellation endpoint: primary API; secondary Jobs when it integrates
  lifecycle behavior. Depending on an existing database adapter does not by
  itself make Database part of its change scope.
- An eligibility transaction: primary Database; secondary Usage and Jobs when
  those contracts are part of the change.
- A settings form: primary UI; secondary Configuration. Import/export adapter
  implementation remains a separate Configuration deliverable when substantial.
- A Carbon shell with asset wiring: primary UI; secondary Build/CI.
- A crash/recovery regression suite: primary Tests; secondary Jobs and Database.

If a ticket has multiple unrelated primary deliverables, split it instead of
using many labels to hide an oversized scope. Necessary integration across
layers is allowed when it produces one bounded, testable outcome.

Reuse labels rather than creating variants such as `db`, `database`,
`scope:database`, and `scope:db` for the same area. Propose a genuinely new scope
and obtain user confirmation before expanding this taxonomy and its references.

## Grouping is not dependency ordering

Publish a tracker with both:

- A scope-grouped index, including primary scope, secondary areas, and issue link.
- A dependency view showing direct blockers, entry conditions, and parallel lanes.

Use native GitHub blocked-by relationships when supported, and spell out the
same direct prerequisites in issue bodies so the data remains usable outside
that UI. Verify the graph has no cycles or unknown references.

Add a dependency only when the ticket consumes a concrete contract, artifact,
fixture, approval, or implemented behavior from another ticket. Sequence numbers,
shared labels, common roadmap phases, and adjacency are not dependencies.
Keep related/parent tracking links separate from blocking edges.

An agent may start implementation only when necessary prerequisites are accepted
and integrated into its execution branch and required decisions are approved.
A closed issue or a local unpublished draft is not proof of availability.
Where a ticket can investigate a pending choice, distinguish readiness for that
investigation from readiness to implement the choice.

## Parallel-work and collision rules

Different scope labels do not guarantee safe parallel edits. Each ticket must
name its owned modules/files or proposed bounded surfaces and likely shared
integration points.

Assign one coordinating owner for shared surfaces such as:

- Shared DTOs and versioned public contracts.
- Database model/migration files.
- Web composition and endpoint registration.
- Solution/package manifests and lockfiles.
- CI workflows and reusable integration/browser fixtures.

Parallel work is appropriate after interfaces are fixed and prerequisite
artifacts are available. Serialize conflicting shared-file edits or extract a
small dedicated integration step; do not let separate agents regenerate the
same migration, package manifest, or contract independently. Record interface
changes before downstream work relies on them.

## Required ticket information

An independent agent must be able to understand the ticket without another
chat's hidden context. Every work ticket must contain:

- One observable deliverable and why it matters.
- Primary scope, secondary areas, owned surfaces, and explicit exclusions.
- Relevant approved rules, examples, and interfaces; distinguish existing code
  from proposed paths and illustrative snippets.
- A short context pack with accessible source references and exact prerequisite
  artifacts. Inline essential requirements if references are unpublished.
- Direct dependency issue links, entry conditions, and any safe parallel work.
- Remaining decisions owned by this ticket, when approval is required, and a
  stop condition for unavailable approval or contract mismatch.
- Assumption IDs linked to the
  [Ticket assumptions register](ticket-assumptions-register.md), including actual
  issue numbers when created, status, impact, and approval/verification evidence.
  State `Assumptions: None identified` only after checking.
- Bounded execution chunks and focused verification, not an instruction to
  build an entire subsystem in one context.
- For changes to dependencies, layer ownership or cross-layer contracts, name
  the affected architecture rule, its test and any coverage gap. Include the
  [synchronization requirements](../AGENTS.md#architecture-test-maintenance)
  in scope and acceptance criteria.
- Objective acceptance criteria, including relevant negative/failure cases.
- Reviewer considerations covering actual risks, invariants, compatibility,
  failure behavior, and evidence expected from the implementing agent.
- Handoff information: changed contracts, commands/results actually obtained,
  limitations, pending approvals, and session-summary reference.

Decision tickets deliver an approved contract and examples, not application
code. Verification tickets deliver reproducible evidence, not a vague instruction
to "test everything." Feature tickets own their directly related tests rather
than deferring all correctness checks to a final verification ticket.

Keep unresolved choices within their affected scopes. Ask for approval before
implementing an assumption, but do not stop planning unrelated tickets merely
because one design choice remains open.

## Reusable ticket skeleton

```markdown
## Outcome
<One concrete, independently reviewable deliverable.>

## Scope and grouping
Primary scope: <name> (`scope:<label>`)
Secondary areas: <actual touched scopes, or None>
Owned surfaces: <bounded files/modules; identify proposed paths>
Out of scope: <explicit exclusions>

## Context and approved contracts
<Relevant rules, examples, interfaces, and accessible source references.>

## Dependencies and entry conditions
Blocked by: <direct issue links, or None>
Required artifacts: <what must be accepted and integrated>
Parallel work / shared-file collisions: <specific guidance>

## Scoped decisions
<Open choices, required approval, and stop conditions; or None.>

## Assumptions
<Linked TA-NNN entries in docs/ticket-assumptions-register.md, or None identified.>
<Keep actual issue links, impact, status, and approval/verification evidence current.>

## Execution chunks
1. Establish entry conditions and confirm the scoped contract.
2. Implement the deliverable with focused tests and required wiring.
3. Verify acceptance, review the change, and save handoff context.

## Acceptance criteria
- [ ] <Observable positive case and evidence.>
- [ ] <Relevant boundary/error/failure case and evidence.>
- [ ] <No prohibited side effects or scope expansion.>

## Verification
<Existing/approved tooling and required checks; do not invent results or commands.>
<For boundary changes, map each rule to its architecture check and documentation update.>

## Reviewer considerations
<Specific correctness risks, invariants, compatibility and failure-path checks.>

## Handoff
<Changed contracts, actual results, limitations, pending approvals and session record.>
```

## Planning and review checklist

Before creating or declaring a backlog executable:

- Check existing issues and repository templates; avoid duplicated deliverables.
- Confirm each acceptance criterion can be tested at that ticket's stage.
- For boundary changes, compare the approved rule with [current coverage](development.md#architecture-tests).
  Require evidence for affected checks and reject unexplained test exclusions.
- Check hidden dependencies, not just the declared graph: models, ports,
  transport plumbing, fixtures, and shared UI state must have owners.
- Ensure deferred decisions block only the work that truly needs them.
- Ensure every required behavior has an owner, including final integration
  actions such as report download, error presentation, and local setup.
- Compare scope lists, dependency graph, grouped tracker, and native GitHub data.
- Check the assumption register and actual ticket links. No acceptance criterion
  may rely on a pending/invalid assumption; recording it does not approve it.
- Keep publication/commit/merge permissions explicit; writing a plan is not
  approval to publish local drafts or merge implementation.

When project conventions change, obtain confirmation and update this document
and its `AGENTS.md` reference together. Do not silently diverge in later plans.
