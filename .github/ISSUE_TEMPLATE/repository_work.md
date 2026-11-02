---
name: Repository work item
about: Plan one scoped feature, decision, or verification ticket
---

# Work item

## Issue title

Write a concise, outcome-focused title for this issue.

## Ticket type

Choose one: **Feature**, **Decision**, or **Verification**.

- A feature ticket delivers one implemented capability and owns its focused
  tests.
- A decision ticket delivers an approved contract and examples, not application
  code.
- A verification ticket delivers reproducible evidence, not a vague instruction
  to "test everything."

## Outcome

Describe one concrete, independently reviewable outcome and why it matters.

## Scope and grouping

- **Primary scope:** Choose exactly one existing `scope:*` label from the
  [repository scope taxonomy](https://github.com/AhmedAbdElbary/saveIt/blob/main/docs/ticket-planning-and-grouping.md#scope-taxonomy).
- **Secondary areas:** List only genuinely affected scopes, or `None`.
- **Owned surfaces:** Name bounded files, modules, or proposed paths.
- **Out of scope:** State explicit exclusions.

## Context and approved contracts

Link accessible, authoritative requirements, interfaces, examples, and exact
prerequisite artifacts. Distinguish approved requirements from proposed changes
and illustrative examples. Inline essential context if a required reference is
not yet accessible.

## Dependencies and entry conditions

- **Blocked by:** Link direct prerequisite issues that exist, or `None`.
- **Required artifacts/approvals:** Identify what must be accepted and
  available before implementation; do not treat issue closure alone as proof.
- **Parallel work/shared-file ownership:** Identify safe parallel work and the
  owner of any shared files or integration points, or `None`.

Use actual GitHub links for referenced issues. Do not invent issue numbers or
links. Once this issue exists, use its actual link when recording it in the
assumption register.

## Scoped decisions

List unresolved choices this ticket owns, who must approve them, and what work
must stop if approval or a prerequisite contract is unavailable. Write `None`
only when no scoped decision remains. An issue description is not approval to
implement an unresolved choice.

## Assumptions

Link each applicable `TA-NNN` entry in the
[ticket assumptions register](https://github.com/AhmedAbdElbary/saveIt/blob/main/docs/ticket-assumptions-register.md),
including its impact, status, and approval or verification evidence. Write
`Assumptions: None identified` only after checking the register and the ticket's
requirements. Add the actual issue link to the register once this issue exists.

## Execution chunks

1. Establish entry conditions and confirm the scoped contract.
2. Deliver the selected ticket type's outcome with its required evidence and
   focused tests or verification.
3. Review acceptance, record actual results and limitations, and complete the
   handoff.

Adjust these bounded chunks to the ticket; do not expand them into an entire
subsystem.

## Acceptance criteria

- [ ] State observable, objective outcomes that can be checked at this ticket's
  stage.
- [ ] Include relevant failure, boundary, or negative cases.
- [ ] State prohibited side effects or scope expansion where relevant.

For **Decision** tickets, criteria must verify that the contract and examples
are explicit and approved before dependent implementation. For **Verification**
tickets, criteria must identify reproducible evidence and what it establishes.
For **Feature** tickets, include the feature's focused regression tests.

## Verification

Name only existing or approved tools and focused checks. Report exact commands
and results when work is complete; mark checks not run rather than implying
success.

## Reviewer considerations

List the specific invariants, risks, compatibility concerns, failure behavior,
and evidence a reviewer should inspect.

## Handoff

At completion, record changed contracts, actual commands and results,
limitations, pending approvals, and the session-record reference. Do not
fabricate evidence before the work is done.

Writing this issue does not itself authorize implementation, publication,
commit, merge, or changes to product requirements.
