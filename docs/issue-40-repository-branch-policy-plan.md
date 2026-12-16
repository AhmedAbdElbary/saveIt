# Issue #40: Repository setup and branch policy plan

**Issue:** [#40 — Repo Setup and branch policy](https://github.com/AhmedAbdElbary/saveIt/issues/40)
**Primary scope:** Documentation (`scope:docs`)
**Status:** Policy and templates merged to `main` (PR #47) and present on
`develop`; Issue #40 closed. GitHub branch protection and ruleset enforcement
remain deferred due to private-repository HTTP 403 plan restrictions.

## Outcome

Document a consistent per-issue branch workflow and pull-request review policy,
and add GitHub issue and pull-request templates. This is repository governance
work only; it does not implement application features.

## Scope

- **Secondary areas:** None.
- **Owned surfaces (proposed):** `docs/repository-branch-and-review-policy.md`,
  `.github/ISSUE_TEMPLATE/repository_work.md`, and
  `.github/PULL_REQUEST_TEMPLATE.md`.
- **Out of scope:** Application code, changing repository visibility or plan,
  and claiming that branch protection or rulesets have been configured.

## Dependencies and entry conditions

- **Blocked by:** None.
- The Markdown issue template must follow
  [Ticket planning and scope grouping](ticket-planning-and-grouping.md).

## Approved branch policy

- `main` and `develop` are the long-lived branches.
- `feature`, `bug`, and `hotfix` are work categories in per-issue branch names,
  not additional long-lived branches.
- Use this branch-name format:
  `<feature|bug|hotfix>/<issue-number>-<short-slug>`. The issue number must
  refer to an actual issue, and the short slug must contain no more than four
  hyphen-separated words. For example:
  `feature/40-repo-setup-branch-policy`.
- Feature and bug-fix branches start from and merge into `develop`; promote
  `develop` to `main`.
- Hotfix branches start from `main`, merge into `main`, then merge the updated
  `main` back into `develop`.

## Approved pull-request review policy

- Pull requests targeting `develop` or `main` require at least one human
  approval before merge.
- The pull-request author chooses an eligible human reviewer; the author must
  not approve their own pull request.
- Request Copilot review, but keep it non-blocking.

## GitHub enforcement status

The repository is private. During planning, the GitHub rulesets API returned a
plan restriction and branch-protection reads returned 404; subsequent live
checks on `rulesets`, `branches/main/protection`, and
`branches/develop/protection` return HTTP 403 (`Upgrade to GitHub Pro or make
this repository public to enable this feature.`), leaving `main` and `develop`
unprotected on GitHub. Therefore this plan documents the intended review policy
and explicitly keeps GitHub branch protection and ruleset enforcement deferred
rather than asserting that GitHub currently enforces it. Configure enforcement
as a separate follow-up when supported and authorized; do not change repository
visibility or plan as part of this work.

## Assumptions

**Assumptions: None identified.** The branch flow, naming convention, review
requirements, Markdown issue-template format, and deferral of GitHub enforcement
were confirmed by the user. The API limitation above is verified planning
evidence, not an assumption that protection is active.

## Execution chunks

1. Add branch and review guidance reflecting the approved branch roles,
   naming format, merge flow, and review requirements.
2. Add the Markdown issue template using repository ticket-planning guidance,
   plus a PR template with issue, scope, validation, risk, and review sections.
3. Check agreement between the policy, templates, and this plan; document that
   GitHub enforcement remains a follow-up.

## Acceptance criteria

- [x] The policy distinguishes `main` and `develop` from per-issue
  `feature`/`bug`/`hotfix` branches.
- [x] The branch format is
  `<feature|bug|hotfix>/<issue-number>-<short-slug>`, with no more than four
  hyphen-separated words in the slug.
- [x] Feature and bug-fix branches start from and merge into `develop`;
  `develop` is promoted to `main`.
- [x] Hotfix branches start from and merge into `main`, then updated `main` is
  merged back into `develop`.
- [x] PRs targeting `develop` or `main` require human approval; reviewer
  selection belongs to the PR author; Copilot review is requested but
  non-blocking.
- [x] After it is merged to the default branch, GitHub offers the Markdown
  issue template when creating an issue, with a clear title and description.
- [x] The issue template prompts for one outcome and why it matters; exactly
  one primary `scope:*`, genuinely affected secondary scopes, owned surfaces,
  and exclusions.
- [x] It asks for approved context and accessible references, direct blockers
  and entry conditions, scoped decisions and approval stop conditions, and
  assumption-register IDs or `Assumptions: None identified`.
- [x] It prompts for bounded execution chunks; objective, stage-testable
  acceptance checkboxes including failure/negative cases; focused verification;
  reviewer considerations; and a truthful handoff.
- [x] It works across phases and accounts for feature, decision, and
  verification ticket expectations; it requires actual issue links and does
  not invent references/defaults or depend on hidden chat context.
- [x] Writing an issue does not imply authorization to implement or publish.
- [x] After it is merged to the default branch, GitHub offers the PR template;
  it captures the linked issue, scope/change summary, verification evidence,
  deployment risks, work intentionally not done, and reviewer considerations.
- [x] Documentation does not claim that GitHub protections are configured.
- [x] No application code, visibility change, or plan change is included.

## Verification

Review the policy and templates against this plan and the ticket-planning guide.
This checkout contains planning documentation rather than an application
solution or test suite, so no application build or test command applies.

## Reviewer considerations

Check branch-flow consistency, real issue references, the four-word slug cap,
the required human reviewer, non-blocking Copilot review, GitHub-recognized
template paths, and the explicit enforcement limitation.
