# Exact metric length approvals

## User prompts

> [P1-02] Implement exact metric length values and conversion
>
> Implement exact Domain length values/parsing for the 0.01 mm grid. Read https://github.com/AhmedAbdElbary/saveIt/issues/2 for approved constraints. No rounding, binary floating-point or imperial units.
>
> Primary Domain: length/unit value objects and UnitTests only. No JSON, EF, UI, optimizer or engineering defaults.
>
> P1-01 accepted/integrated, including actual runner commands and reference rules.
>
> 1. Confirm decimal lexical grammar/presentation within this scope.
> 2. Implement checked Int64 canonical representation and mm/cm/m conversion.
> 3. Run focused boundary/property examples and document the contract.
>
> - 1 mm=100, 1 cm=1000, 1 m=100000 internal units.
> - Maximum individual value 1,000,000 mm is handled; overflow, invalid syntax, signs incompatible with the caller, excessive precision and 0.001 mm fail explicitly.
> - Very long decimals cannot silently round to a valid value.
> - Equivalent unit values preserve physical length exactly; formatting does not become a second rounding path.
>
> TA-005 covers remaining lexical/formatting choices. Obtain approval for material input behavior and record verification/issue reference; already approved metric resolution is not an open assumption.
>
> Implement the necessary changes to the repository so that the requirements specified in the <problem_statement> are met.

> I want changes to be based on develop

> I want the PR to be merged back to develop not to main, add this as a memory in the repo

> resume

> now develop is the base

> proceed

> is PR ready?

> yes

## Agent questions and user answers

- Agent question: May I merge `develop` into this working branch to bring in the required foundation?
- User answer: I want changes to be based on develop
- Agent question: Do you approve this input grammar? ASCII digits, optional decimal point followed by digits. No signs, whitespace, separators, exponents, or embedded unit suffixes. Maximum fractional digits: mm: 2, cm: 3, m: 5, including trailing zeros. Zero accepted only when the caller permits it.
- User answer: proceed
- Agent question: For formatting, do you approve invariant decimal text with no unit suffix, no unnecessary leading/trailing zeros, and no rounding? Zero would format as `0`; the selected unit remains separate. Every formatted value must parse back to the exact original length.
- User answer: is PR ready?
- Agent question: Do you approve that formatting contract?
- User answer: yes
