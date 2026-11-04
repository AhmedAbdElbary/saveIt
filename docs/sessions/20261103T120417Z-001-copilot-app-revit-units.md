# Revit units research

## User prompts

> [[PLAN]] regartding the pr associated to this ticket
>
> I don't like the content of Length.cs, I see model properties mixed with behaviour , I want the model to have only proerties and behaviour or methods to relay into another file.

> [[PLAN]] <copilot-ref kind="pr" target-id="AhmedAbdElbary/saveIt#49" label="[Blocked] Exact metric length values and conversion" />

> Do we need to add format, value, units properties to length model?

> physical length in 0.01 mm units give me example of the storage value of 1 mm, 10 mm, 10 cm, 1 m and 1f

> what is the maximum stored value in meters

> tell me what we will need to support up to 10 km or to support imperial units?

> as a basic Idea, how would you support these new units in db?

> okay use 0.01mm=16 unit and update the documentation

> I don't like the current length and units approach, would you check the approach used by Revit

## Agent questions and user answers

- Agent question: In PR #49, `Length` currently combines its stored value with validation, parsing, and formatting. Should those methods move to a separate type, or do you only want them in a separate file while keeping the existing `Length` API?
- User answer: propose and wait for my confirmation
- Agent question: The repo guide requires your confirmation before I edit `AGENTS.md`, then requires its summary to stay synchronized with the specifications. May I update `AGENTS.md`, `docs/architecture-decisions-and-roadmap.md`, `docs/1d-cutting-logic.md`, `docs/phase-1-implementation-plan.md`, and `docs/ticket-assumptions-register.md` to record the approved `0.01 mm = 16 units` scale, the 10 km limit (`16,000,000,000` units), and that the current PR implementation still uses the old 100-units/mm scale? I would leave historical session records and code untouched; the exact imperial input syntax and supported fractions would remain explicitly unresolved.
- User answer: Yes, update these docs as described (Recommended)
