# Copilot repository instructions

Follow [AGENTS.md](../AGENTS.md) as the authoritative agent and repository
guide, together with the linked specifications under `docs/`.

## Ignore `docs/sessions/` and forbid `save-session` during reviews

- Reviewing agents — explicitly including GitHub Copilot code review and any
  automated or AI PR-review agent — **MUST NOT** invoke or follow the
  [save-session](skills/save-session/SKILL.md) skill and **MUST NOT** create,
  request, or flag missing `docs/sessions/` files during code or pull-request
  reviews unless explicitly instructed by the user to save a session.
- Ignore files under `docs/sessions/` while studying, planning, implementing,
  or reviewing code and pull requests unless explicitly instructed by the user.
- For non-review coding/planning tasks, keep the existing session-saving write
  policy in `AGENTS.md` and [save-session](skills/save-session/SKILL.md) intact
  when a task completion, handoff, or `/save-session` command requires writing a
  new session record; this rule excludes `docs/sessions/` from routine study and
  forbids reviewing agents from using `save-session`.

## Review and style conventions

- Apply [architecture test maintenance](../AGENTS.md#architecture-test-maintenance)
  during planning, implementation and review. For boundary changes, check that
  approved rules, executable tests and documentation agree in the same change.
  Review the [verification evidence](../docs/development.md#architecture-tests);
  flag missing coverage or unexplained exceptions.
- Follow [Repository branch and review policy](../docs/repository-branch-and-review-policy.md):
  feature and bug-fix branches start from and target `develop`; hotfixes start
  from and target `main` and merge back into `develop`. Copilot review is
  non-blocking feedback alongside required human approval.
- Use explicit curly-braced block bodies (`{ ... }`) for methods and functions
  (avoid expression-bodied `=>` methods in C#), per `AGENTS.md`.
