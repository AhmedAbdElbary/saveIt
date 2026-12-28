## Linked issue

Link the actual GitHub issue this pull request addresses.

## Summary

Describe the change and its outcome.

## Scope

- **Primary scope:** One `scope:*` label.
- **Secondary areas:** Genuinely affected scopes, or `None`.
- **Owned surfaces / exclusions:** Note relevant boundaries.

## Verification

List focused commands/checks and their actual results. State explicitly which
checks were not run.

## Deployment and operational risk

Describe deployment, migration, configuration, or operational risks, or write
`None identified`.

## Work intentionally not done

List relevant exclusions, deferred decisions, and known limitations, or write
`None`.

## Reviewer considerations

Identify the important invariants, failure paths, compatibility concerns, and
evidence to review.

## Review policy reminder

- For PRs targeting `develop` or `main`, request at least one human reviewer
  other than the author; a human approval is required before merge.
- Request Copilot review as non-blocking additional feedback; it does not
  replace human approval.
- Reviewers and reviewing agents — explicitly including GitHub Copilot code
  review and any automated or AI PR-review agent — **MUST NOT** invoke or follow
  the `save-session` skill, **MUST** ignore `docs/sessions/` while reviewing
  pull requests, and **MUST NOT** create, request, or flag missing
  `docs/sessions/` files unless the user explicitly instructs them to save a
  session.
