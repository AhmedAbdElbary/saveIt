# Architecture review and session saving

## Metadata

- Saved at (UTC): 2026-10-27T09:23:23Z
- Daily sequence: 001
- IDE/harness: GitHub Copilot app (`copilot-app`)
- Trigger: task completion
- Context coverage: the visible architecture-review conversation, subsequent
  approved documentation resolutions, and the session-saving setup. No unseen
  conversations or external session histories are included.

## Goal

Review the supplied architecture plan against this repository, document
user-approved decisions and agent guidance, independently cross-check the
documentation, resolve the selected review concerns, and add reusable session
saving under `docs/sessions/`.

## User-approved decisions

- Preserve the internal single-owner Phase 1 scope and the stack/project
  boundaries in the authoritative roadmap. The repository has no implemented
  .NET application yet.
- The durable computation-start commit defines usage eligibility, even if a
  crash occurs before actual solver invocation. Keep execution uncertainty
  explicit; pricing and actual customer charging are not implemented.
- Make near-end kerf configurable in actual-cut mode:
  `RequireFullKerf` is the default; `AllowPartialKerfAtStockEnd` permits blade
  overhang and counts only removed stock material. Reject the partial policy
  under conservative accounting.
- Cancellation and computation start follow durable-commit ordering, with
  atomic cancellation/ownership checks at claims, retries, and start.
  Cancellation first prevents initial eligibility and computation; start first
  preserves eligibility. Cancellation also prevents subsequent retry claims.
- Accepted cancellation beats success until terminal commit. Every terminal
  outcome atomically finalizes state, any applicable attempt closure, usage,
  and any retained validated plan before exposure.
- Conservative feasibility explicitly requires `P + K <= R`; with positive
  kerf, `P == R` is infeasible. Only actual-cut has the exact-fit exemption.
- Use cooperative solver deadlines with a separate bounded finalization budget.
  Completed-plan reproducibility does not cover interrupted incumbents.
- Keep all Phase 1 features and sequence delivery through the roadmap's
  dependency-ordered acceptance gates.
- Use Carbon Design System while retaining Blazor. The configuration screen
  needs one shared live annotated stock preview with per-setting feedback.
  Preview evaluation shares server-side domain rules but invokes no optimizer,
  creates no optimization job, and creates no usage eligibility.
- Keep `AGENTS.md` synchronized with verified project state only after user
  confirmation. Agents must obtain approval for unresolved assumptions instead
  of silently selecting defaults or swallowing errors.
- Save structured context summaries, not verbatim transcripts, automatically
  after completed tasks and before visible handoffs/resets, plus on
  `/save-session`. Abrupt closure/unannounced context loss cannot guarantee a
  save.
- Use `YYYYMMDDTHHMMSSZ-NNN-harness-slug-subject-slug.md`: UTC save time, a
  checkout-local sequence incrementing within each UTC day, and safe lowercase
  kebab-case harness/subject names. Every save is a new file.

## Work performed and current state

The supplied plan was incorporated into the repository, with dedicated cutting
logic and UI specifications. The historical consolidated brief now points to
the superseding specifications.

`AGENTS.md` was expanded into a project guide covering approved requirements,
architecture, testing expectations, open decisions, user approvals, and
confirmation-gated guide maintenance. The three approved review resolutions
were propagated through the guide, roadmap, logic, UI criteria, and delivery
gates.

A repository-local `save-session` skill now documents automatic/manual saving,
the naming procedure, privacy limits, and this summary's content structure.
`AGENTS.md` links to it and documents `/save-session [subject]` as an agent
command, not a shell command. No application/UI implementation was added.

## Files and artifacts

These changes have not been committed by this agent:

- `AGENTS.md`
- `.github/skills/save-session/SKILL.md`
- `docs/architecture-decisions-and-roadmap.md`
- `docs/1d-cutting-logic.md`
- `docs/ui-design-and-settings-preview.md`
- `docs/20261024-Initial project brief consolidation with gemini.md`
- This session record under `docs/sessions/`.

The new guide/specifications/skill were untracked when last checked; the
historical consolidated brief was modified. Recheck status before continuing.

## Checks actually performed

- Read the existing repository briefs and inspected the checkout inventory.
- Two independent read-only reviews used OpenAI GPT-6.1 Sol and Anthropic Claude
  Opus 5.5, each at maximum reasoning effort. Both confirmed the worked examples
  and preservation of approved decisions; their findings were consolidated
  before requesting user approval for the three resolutions.
- Consulted official Carbon, EF Core, and GitHub Copilot documentation for
  relevant technology claims and supported project-skill setup.
- Checked documentation whitespace with `git diff --check` and inspected the
  changed files and required wording.
- Confirmed GitHub documents `.github/skills/<name>/SKILL.md` as a project-skill
  location, slash-name invocation, and Copilot app support for repository skills.
- Attempted to load `save-session` through this running session's skill tool:
  it returned "Skill not found." The current skill catalog has not discovered
  the new file. This record follows the skill instructions directly rather
  than claiming successful native command loading.
- No .NET builds or application tests were run; there is no .NET solution or
  application test tooling in the repository.

## Open questions and blockers

- Native skill discovery is not verified in the running session. Check
  Customize > Skills or a fresh session; until discovered, ask the agent to
  follow `.github/skills/save-session/SKILL.md` directly.
- The roadmap's intentionally open implementation decisions remain unresolved,
  including algorithm/tie-breaks, unit names and representations, schemas,
  numeric budgets, worker primitives, cancellation-versus-timeout precedence,
  metering details, PDF library, and Blazor-compatible Carbon integration.
- Review suggestions also identified saved-settings storage/defaults and the
  concrete internal hosting/access mechanism as topics to clarify before
  dependent implementation. No option for those topics was selected here.
- No other blocker was identified for the documentation changes.

## Next steps

- Use `/save-session` or `/save-session <subject>` for a manual save once the
  harness discovers the skill; the linked procedure is available directly.
- Follow the roadmap's acceptance gates for future implementation. Obtain
  approval before resolving their open decisions.
- Recheck actual repository state and obtain confirmation before future updates
  to `AGENTS.md`. Do not treat this historical summary as new authority.

## References

- [Agent guide](../../AGENTS.md)
- [Save-session skill](../../.github/skills/save-session/SKILL.md)
- [Architecture decisions and roadmap](../architecture-decisions-and-roadmap.md)
- [1D cutting logic](../1d-cutting-logic.md)
- [UI design and settings preview](../ui-design-and-settings-preview.md)
