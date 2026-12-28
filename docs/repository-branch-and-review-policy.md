# Repository branch and review policy

This document defines the repository's long-lived branches, per-issue work
branches, merge flow, and pull-request review expectations. It records policy;
it does not configure or prove GitHub branch-protection enforcement.

## Branches

`main` and `develop` are the long-lived branches:

- `main` is the promotion destination for `develop`.
- `develop` is the integration branch for normal feature and bug-fix work.

`feature`, `bug`, and `hotfix` are per-issue work-branch categories, not
additional long-lived branches. Create a work branch for the actual GitHub
issue being addressed, using this format:

```text
<feature|bug|hotfix>/<issue-number>-<short-slug>
```

Use a short slug of no more than four hyphen-separated words. For example:

```text
feature/40-repo-setup-branch-policy
```

Select `develop` explicitly as the base for new feature and bug-fix ticket
branches, including agent sessions and worktrees. Do not inherit `main` merely
because it is the repository or tool default. Setting a pull request's target
to `develop` does not establish the work branch's base. Hotfixes retain the
`main`-base exception described below.

### Feature and bug-fix flow

1. Create a `feature/...` or `bug/...` branch from `develop`.
2. Open a pull request targeting `develop`.
3. Merge the reviewed change into `develop`.
4. Promote `develop` to `main` through the repository's release process.

### Hotfix flow

1. Create a `hotfix/...` branch from `main`.
2. Open a pull request targeting `main` and merge the reviewed fix there.
3. Merge the updated `main` back into `develop` so the hotfix is present in
   both long-lived branches.

## Pull-request review

- Pull requests targeting `develop` or `main` require at least one human
  approval before merge.
- The pull-request author chooses an eligible human reviewer. The author must
  not approve their own pull request.
- Request Copilot review as additional, non-blocking feedback. Copilot review
  does not replace the required human approval.
- Agents and reviewers (including Copilot review) must ignore files under
  `docs/sessions/` while studying or reviewing code and pull requests unless
  explicitly instructed by the user. Reviewing agents (including Copilot code
  review and PR-review agent runs) must also skip recording a session summary
  under `docs/sessions/` unless explicitly requested by the user.

This document describes the intended review policy. GitHub settings or rulesets
must be configured and verified separately to enforce it; the presence of this
file alone does not enforce branch restrictions or required approvals.
