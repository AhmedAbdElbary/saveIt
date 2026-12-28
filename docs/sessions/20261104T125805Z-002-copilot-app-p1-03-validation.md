# P1-03 validation approvals

## User prompts

> Implement the necessary changes to the repository so that the requirements specified in the <problem_statement> are met.

> merge develop into branch

> Propose a plan to this ticket, include files being touched/introduced and brief of changes in erach file and why it is needed

> for the proposed domain files, I do not like this structure, and naming is not human friendly, please suggest another structure and mention the design pattern used

> Implement the plan:
>
> ## Recommended structure: organize by business concept
>
> Use **Settings** and **Cutting** folders instead of placing unrelated types at the Domain root. Prefer names describing what users work with—settings, required pieces, and a cutting problem—not implementation terms such as “structural demand.”
>
> ### Proposed files
>
> | Absolute path | Responsibility and why it is needed |
> |---|---|
> | `/home/runner/work/saveIt/saveIt/src/CuttingOptimizer.Domain/Settings/CuttingSettings.cs` | Immutable settings snapshot: units, stock length, blade width, trims, reusable threshold, accounting policy, and objective. Keeps related configuration together. |
> | `/home/runner/work/saveIt/saveIt/src/CuttingOptimizer.Domain/Settings/KerfAccountingMode.cs` | Names the approved accounting choices explicitly, rather than hiding them in a generic `CuttingPolicies` file. |
> | `/home/runner/work/saveIt/saveIt/src/CuttingOptimizer.Domain/Settings/ActualCutBoundaryPolicy.cs` | Names the full/partial-kerf boundary choices and their scope. |
> | `/home/runner/work/saveIt/saveIt/src/CuttingOptimizer.Domain/Settings/OptimizationObjective.cs` | Represents `BarsThenWaste` and `WasteThenBars`. |
> | `/home/runner/work/saveIt/saveIt/src/CuttingOptimizer.Domain/Cutting/RequiredPiece.cs` | One demand line: line ID, piece length, and quantity. “Required piece” describes the business need; quantity remains unexpanded. |
> | `/home/runner/work/saveIt/saveIt/src/CuttingOptimizer.Domain/Cutting/CuttingProblem.cs` | Immutable combination of material, profile, settings, and required pieces. Owns a defensive snapshot of the collection. Represents input—not a job or a feasible solution. |
> | `/home/runner/work/saveIt/saveIt/src/CuttingOptimizer.Domain/Cutting/CuttingProblemFactory.cs` | Validates settings and demand together before creating a structurally valid `CuttingProblem`. Centralizes duplicate-ID, trim, policy, and checked demand-cap rules. |
> | `/home/runner/work/saveIt/saveIt/src/CuttingOptimizer.Domain/Validation/ValidationError.cs` | Describes a rejected field and reason without depending on HTTP or JSON. Exact error vocabulary remains subject to confirmation. |
>
> Existing length files stay unchanged. Effective execution limits remain in **Application**, because server execution policy is not a physical cutting rule.
>
> ## Design patterns used
>
> ### 1. Immutable Domain Model
> Settings and required pieces are immutable values; `CuttingProblem` holds their immutable snapshot. This prevents caller changes from invalidating previously checked input.
>
> ### 2. Factory Pattern
> `CuttingProblemFactory` is the controlled creation boundary. It checks cross-field rules before returning a problem, avoiding scattered validation and partially initialized objects.
>
> This is a straightforward factory—not an Abstract Factory framework.
>
> ### 3. Notification Pattern
> Creation reports validation errors as data, allowing callers to present actionable feedback without using exceptions for ordinary invalid input.
>
> The factory’s success means **structurally valid only**. Kerf-aware fresh-bar feasibility still belongs to P1-04 and later composition in P1-12.
>
> ## Why this is simpler
>
> - Business concepts determine the folders and names.
> - One creation boundary replaces separate, overlapping validators.
> - Each enum has a discoverable filename.
> - No speculative repositories, strategies, or generic specification framework.
> - This is not a persisted aggregate or durable job model.
>
> **Would you approve this structure as the replacement?** TA-006’s identifier grammar remains a separate, unresolved decision.

> list some accepted values and rejected values

> for names, allow spaces, Slash, Parentheses, Non-ASCII characters

> ys

> make a base validation class with variation for names and for id

> names allow internal spaces but reject blank values trim leading/trailing whitespace

> yes

## Agent questions and user answers

- Agent question: May I merge `develop` into this branch to obtain the accepted prerequisites?
- User answer: merge develop into branch
- Agent question: Do you approve this identifier rule for `lineId`, `material`, and `profile`? Non-empty ASCII letters, digits, hyphens, underscores, and periods. No spaces, trimming, or case conversion. Case-sensitive ordinal line-ID uniqueness. Maximum 64 characters for line IDs; 128 for material/profile.
- User answer: list some accepted values and rejected values
- Agent question: Does “names” mean **material and profile only**, leaving `lineId` restricted to ASCII letters, digits, hyphens, underscores, and periods?
- User answer: ys
- Agent question: For material/profile whitespace, I recommend **allowing internal spaces, rejecting blank names and leading/trailing whitespace, and never silently trimming**. Do you approve?
- User answer: make a base validation class with variation for names and for id
- Agent question: Still awaiting your decision: should names allow internal spaces but reject blank values and leading/trailing whitespace, without automatic trimming?
- User answer: names allow internal spaces but reject blank values trim leading/trailing whitespace
- Agent question: For the 128-character name limit, I recommend counting **Unicode code points after trimming**, so supplementary characters count once. Do you approve?
- User answer: yes
