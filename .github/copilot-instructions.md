# Copilot repository instructions

Follow [AGENTS.md](../AGENTS.md) as the authoritative agent and repository
guide, together with the linked specifications under `docs/`.

## Ignore `docs/sessions/` by default

- Ignore files under `docs/sessions/` while studying, planning, implementing,
  or reviewing code and pull requests unless explicitly instructed by the user.
- Keep the existing session-saving write policy in `AGENTS.md` and
  [save-session](skills/save-session/SKILL.md) intact when a task completion,
  handoff, or `/save-session` command requires writing a new session record;
  this rule only excludes `docs/sessions/` from routine study and review.

## Review and style conventions

- Follow [Repository branch and review policy](../docs/repository-branch-and-review-policy.md):
  feature and bug-fix branches start from and target `develop`; hotfixes start
  from and target `main` and merge back into `develop`. Copilot review is
  non-blocking feedback alongside required human approval.
- Use explicit curly-braced block bodies (`{ ... }`) for methods and functions
  (avoid expression-bodied `=>` methods in C#), per `AGENTS.md`.
