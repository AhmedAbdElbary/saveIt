# Ticket grouping guide and Phase 1 planning state

## Metadata

- Saved at (UTC): 2026-10-27T10:28:49Z
- Daily sequence: 002
- IDE/harness: GitHub Copilot app (`copilot-app`)
- Trigger: task completion
- Context coverage: the visible Phase 1 planning decisions, in-progress plan
  reviews, and the explicit request for a reusable ticket-grouping guide.
  This is a structured summary, not a transcript.

## Goal

Create a separate definition of issue scope groups and reference it from
`AGENTS.md` so future planning follows the same convention. The larger pending
task is to turn the Phase 1 implementation plan into independently actionable
GitHub issues with acceptance criteria, reviewer guidance, and dependencies.

## User-approved decisions

- Group issues by change scope, including UI, database, domain, and logic.
  The user explicitly requested a separate reusable guide and an AGENTS.md
  reference.
- Phase 1 uses PostgreSQL for both local development and server deployment,
  superseding earlier SQLite/dual-provider decisions. PostgreSQL 18 is the
  planned local/test/deployment target.
- The new planning baseline records exact metric units, required engineering
  inputs rather than invented defaults, files-only reusable settings, early
  validation, numeric capacity/execution limits, deterministic portfolio search,
  single-replica durable jobs, first-recorded interruption precedence, and
  all-terminal atomic finalization.
- The user approved native Blazor/HTML with official Carbon styles, manual
  demand entry, SkiaSharp PDF rendering, a restricted single-host Docker
  Compose target, and PostgreSQL/xUnit/Playwright/Linux CI coverage.
- API request/result conventions were approved separately from portable files.
  The portable JSON schema remains deliberately deferred to its own approval
  gate. Other remaining design decisions belong within their ticket scopes;
  they must not halt unrelated backlog planning.
- Publication permission was skipped, not granted. Do not treat the planning
  conversation as approval to commit, push, merge, or open a pull request.
- The user requested independent reviews of the implementation plan with
  Claude Opus 5.5 and Gemini 4 Argon before issue publication.

## Work performed and current state

Added `docs/ticket-planning-and-grouping.md` with 13 scope definitions and stable
`scope:*` labels, primary/secondary classification rules, examples, a reusable
AI-ready ticket skeleton, dependency rules, parallel-work collision ownership,
and planning/reviewer checks. The guide applies to future phases, not only
Phase 1.

Updated `AGENTS.md` with a documentation-table reference and an explicit
instruction to follow the grouping guide in later issue planning/review.
This request authorized those guide edits; unrelated stale technical sections
were not silently rewritten.

The local `docs/phase-1-implementation-plan.md` draft has 34 work packages
P1-00 through P1-33, including baseline-publication and portable-format gates.
Issue creation is paused for review. No new GitHub issues or scope labels have
been created, and no documentation has been committed or pushed.

## Files and artifacts

- `docs/ticket-planning-and-grouping.md`: new reusable convention.
- `AGENTS.md`: linked guide and planning requirements.
- `docs/phase-1-implementation-plan.md`: local draft awaiting review corrections.
- This session summary and the prior session summary under `docs/sessions/`.
- Existing architecture/logic/UI drafts and the save-session skill remain
  local/uncommitted; inspect actual status before continuing.

## Checks actually performed

- Read the existing guide references and inspected the docs directory/status.
- Read back the new grouping guide and its AGENTS.md references.
- `git diff --check` completed successfully for tracked changes.
- Claude Opus 5.5 returned an independent read-only review: it reported a valid
  34-node acyclic graph with matching prose/JSON edges and correct fixtures,
  but identified concrete scope/contract/coverage gaps. No application tests
  were run or implied.

## Open questions and blockers

- Gemini 4 Argon's independent review result is still awaited/has not been
  collected in this context.
- Opus findings have not yet been applied to the implementation plan. Important
  examples: portable-file approval unnecessarily blocks the settings/preview/
  submission UI; termination/evidence vocabulary ownership is ordered poorly;
  the baseline synchronization gate is too narrow; queued-retry cancellation
  must preserve earlier eligibility; PDF UI download and common HTTP plumbing
  need explicit owners.
- Additional review follow-ups include finalization-budget exhaustion policy,
  portable-file HTTP versus in-circuit handoff, project-reference matrix,
  preflight assembly ownership, stage-testable criteria, early browser CI,
  unit-change preservation, and local PostgreSQL setup ownership.
- Older architecture/AGENTS technical sections still reflect superseded
  decisions. P1-00 must reconcile all approved planning decisions, not only the
  database wording, with required confirmation before publication.
- The original GitHub issue #1 is an empty administrative workflow issue; do not
  invent requirements or dependencies from its title.

## Next steps

- Collect Argon's result and consolidate both reviews without treating
  intentionally scoped decisions as defects.
- Resolve concrete plan gaps before creating the implementation issues.
- Apply this grouping guide to the revised catalog and live tracker: one
  primary scope, secondary touched scopes, and a separate dependency view.
- Create issues and native blocked-by links only after the plan is ready;
  include essential context rather than relying on unpublished source paths.
- Obtain explicit confirmation before publishing/synchronizing the older
  technical baseline or otherwise changing AGENTS.md beyond approved requests.

## References

- [Agent guide](../../AGENTS.md)
- [Ticket planning and scope grouping](../ticket-planning-and-grouping.md)
- [Phase 1 draft plan](../phase-1-implementation-plan.md)
- [Prior session context](20261027T092323Z-001-copilot-app-session-saving.md)
