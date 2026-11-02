# Issue 40 branch policy

## User prompts

> Create a feature branch for the following issue: <copilot-ref kind="issue" target-id="https://github.com/AhmedAbdElbary/saveIt/issues/40" label="Issue #40" /> then plan it with me.

## Agent questions and user answers

- Agent question: Should `feature`, `bug`, and `hotfix` be branch prefixes (with `main` and `develop` as long-lived branches), or do you intend them to be separate branch names?
  - User answer: we already have a main and develop branch, you can add the rest (feature, bug, and hotfix without prefix)
- Agent question: What merge flow should the policy define for the five long-lived branches?
  - User answer: Let's go with the first option (A), but we need to update something: the feature is not the name of an existing branch; it will be the name of the created branch when the developer starts a feature (ticket or issue).
- Agent question: For each ticket branch, what exact naming form do you want: a category plus ticket slug, or only the ticket slug?
  - User answer: option A but add the assigne name as a prefix. (e.g., waelgazia-feature-issue description)
- Agent question: Should PRs targeting `develop` and `main` require an explicit human approval before merge, or should the policy only recommend review?
  - User answer: Require at least one human approval (Recommended)
- Agent question: Should Copilot review also be required before merge, or requested as a non-blocking review alongside the required human approval?
  - User answer: Request Copilot review, but keep it non-blocking (Recommended)
- Agent question: Only `AhmedAbdElbary` appears to have maintain/admin access besides the issue assignee. Should PRs default to requesting their human approval, with the author not approving their own PR?
  - User answer: Leave reviewer selection to each PR author
- Agent question: Given that GitHub currently denies this private repo’s ruleset API access for plan limits, should the initial deliverable document the required human approval and non-blocking Copilot review while treating GitHub enforcement as a follow-up when supported?
  - User answer: Yes—document policy now; enforcement is a separate follow-up (Recommended)
- Agent question: For the GitHub issue template, should we use a freeform Markdown template aligned to the repository’s ticket-planning skeleton, or a structured YAML issue form?
  - User answer: Markdown template aligned to the ticket-planning skeleton (Recommended)
