# Phase 1 plan, agent-ready tickets, and assumption tracking

## Metadata

- Saved at (UTC): 2026-10-27T11:07:45Z
- Daily sequence: 003
- IDE/harness: GitHub Copilot app (`copilot-app`)
- Trigger: task completion
- Context coverage: the visible Phase 1 planning decisions, independent reviews,
  grouping/assumption-guide requests, and actual GitHub issue publication.
  Earlier session summaries are historical, not the latest planning baseline.

## Goal

Create a complete Phase 1 implementation plan with bounded independently
understandable work tickets, testable deliverables, execution chunks, reviewer
guidance, explicit dependencies and parallel lanes. Persist reusable grouping
and assumption conventions and make every published work ticket AI-agent-ready.

## User-approved decisions

- PostgreSQL for local development and server, superseding SQLite/dual-provider
  requirements. PostgreSQL 18 is the test/deployment baseline.
- Exact mm/cm/m conversion to checked Int64 units at 0.01 mm; no rounding.
  Units/stock/blade width/kerf mode/remnant threshold require explicit input.
  Only zero trims, RequireFullKerf, and stock-first objective default.
- Reusable settings use files only. The UI draft is transient; per-job effective
  settings/results still persist. The portable JSON schema is deferred to its
  own approval gate and is not approved by the separate API schema.
- Known input errors, caps and fresh-bar infeasibility reject before acceptance.
  Initial capacities: 1,000 rows, 10,000 expanded pieces, 1 MiB request/config,
  1,000,000 mm per individual length.
- Deterministic one-piece-per-bar and best-fit-decreasing seeds plus bounded
  improving relocation/split moves; stable ordering and no optimality claim.
- One active solver, 1,000,000 evaluations/10 seconds per attempt, separate
  5-second validation/finalization budget, three attempts total and infrastructure
  retry delays of 1 and 5 seconds. These are starting limits to measure.
- One replica, CAS claims/fencing, 30-second lease/5-second renewal/1-second poll.
  Eligibility follows initial start commit, not visible state/attempt count.
  First durably recorded interruption wins; every terminal outcome finalizes
  state/attempt/usage/retained valid plan atomically before visibility.
- Keep usage evidence/known timings separate from unknown crash intervals;
  no automatic deletion, pricing, payments or invoicing.
- Frozen versioned API resources and request/result conventions are in the plan.
  Remaining envelope/paging/details are scoped, not permission to guess.
- Native Blazor/HTML with official Carbon styles/tokens/icons/local Sass;
  manual rows, transient settings, file actions, illustrative preview, job
  control, saved results/PDF. No CSV or profile management.
- MIT SkiaSharp reporting with verified licensed bundled font/native Linux assets.
  Single-host restricted Linux Docker Compose Web/worker/PostgreSQL target;
  no public ingress or actual host provisioning.
- PostgreSQL Testcontainers, xUnit, ASP.NET hosting, Playwright Chromium/a11y,
  pinned stable dependencies and Linux CI.
- Remaining design decisions belong within their affected tickets, not another
  blocking up-front interview. Consequential assumptions still require approval.
- Scope grouping has its own reusable guide linked from AGENTS.md. Every ticket
  assumption belongs in a separate human-readable register with actual issue
  links, status, consequences and approval/verification evidence.
- Commit/push/merge/PR permission was skipped, not granted. No such Git operation
  was performed.

## Work performed and current state

Created `docs/phase-1-implementation-plan.md`, initially with 34 packages.
Independent read-only reviews used the requested Claude Opus 5.5 and Gemini
4 Argon models. Both verified the initial declared DAG/fixtures but identified
hidden ownership/dependency and lifecycle gaps.

Corrected the plan without changing approved product policies: model contracts
precede mappings; read queries and shared HTTP plumbing have owners; the settings
form no longer waits for file approval; cancellation converges during retry
backoff/pre-start claims; retained metadata reflects the committed outcome;
PDF UI action, fresh-bar preflight and early browser CI have explicit owners.
Budget/transport/reference-matrix details remain scoped approval choices.

Added three bounded integration packages, yielding 37 work packages P1-00 through
P1-36. Added the reusable grouping guide, a 37-record assumptions register, and
AGENTS.md instructions linking both.

Created 37 GitHub work issues plus one tracker, 13 scope labels, and 94 native
blocked-by edges. Each work issue has its own scope, exclusions, chunks, testable
acceptance, reviewer checks, scoped assumptions, actual dependency links and
minimal accessible context/handoff instructions. Source guides are also posted
as tracker comments so agents do not depend on hidden local conversation context.

The application is still not implemented. Repository documentation files remain
uncommitted; P1-00 is the explicit approval/synchronization/publication gate.
The tracker/issue bodies are published; that is distinct from committing source
documents or claiming all tickets are already unblocked.

## Files and artifacts

- `docs/phase-1-implementation-plan.md`: revised baseline, 37 bounded packages,
  grouped index, canonical DAG, parallel-work guidance and actual GitHub map.
- `docs/ticket-planning-and-grouping.md`: reusable taxonomy/template/conventions.
- `docs/ticket-assumptions-register.md`: TA-001 through TA-037 with actual issue
  numbers and clear pending/invalid/verification statuses.
- `AGENTS.md`: required grouping/register references and maintenance instructions.
- GitHub tracker: https://github.com/AhmedAbdElbary/saveIt/issues/2
- The plan's GitHub index maps every P1 ID to its real issue number. Do not infer
  numbers from plan sequence; parallel creation assigned them out of order.
- Existing administrative issue #1 remains unchanged.
- Earlier architecture/logic/UI drafts and save-session skill remain local.

## Checks actually performed

- Both independent draft reviews were collected and their concrete gaps
  consolidated before publishing work issues.
- Verified the corrected 37-node graph has no cycles/unknown references and
  matches the catalog's prose dependencies.
- Verified all 37 work issues exist with unique plan IDs and proper primary scope
  labels, complete agent-ready sections, at least three acceptance checkboxes,
  context/assumption sources and handoff metadata.
- Added and read back all 37 native dependency sets: 94 actual direct edges.
  Verified all 94 actual prerequisite URLs also appear in issue bodies.
- Verified published grouping/assumption reference comments exactly match the
  corresponding local files, and all 37 assumption rows have actual issue links.
- Verified the existing administrative issue remained unchanged.
- `git diff --check` completed successfully for tracked changes. No application
  build/test execution was claimed; no application or test projects exist.

## Open questions and blockers

- P1-00 must obtain confirmation, synchronize all approved decisions into older
  documents/AGENTS.md, and publish an accessible source revision. Older technical
  sections still contain superseded SQLite/open-decision wording; do not revive it.
- Portable JSON schema approval remains P1-19. Only file-dependent work is blocked
  by it, not the settings form/preview/manual workflow.
- Other consequential details are explicitly assigned to ticket Chunk 1 and
  linked assumption records. Recording/creating a ticket is not approval.
- No GitHub publication/linking failure remains outstanding.

## Next steps

- Begin with P1-00's publication investigation/confirmation, then follow actual
  prerequisite readiness rather than numeric order or scope labels.
- After scaffolding, domain, database-fixture and Carbon-shell lanes can proceed
  independently. Use the plan's collision ownership for shared files.
- Keep the assumption register and actual issue references synchronized during
  implementation/review; record new assumptions before relying on them.
- Save task/handoff context and obtain confirmation before guide/approved-policy
  changes. Do not claim a closed issue proves implemented acceptance.

## References

- [Implementation plan and live issue map](../phase-1-implementation-plan.md)
- [Ticket grouping guide](../ticket-planning-and-grouping.md)
- [Ticket assumptions register](../ticket-assumptions-register.md)
- [Agent guide](../../AGENTS.md)
- [Prior planning state](20261027T102849Z-002-copilot-app-ticket-grouping.md)
