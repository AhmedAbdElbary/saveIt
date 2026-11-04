# Length units

## User prompts

> remove any reference about [reserved brands] or any reserved brand/trademark from documention, just check the approach and let me decicde what to be implemented

> implement the takeaway you mentioned

> I want Length to have a properoty that resembles the display unit for the length

> I belive that Length.InternalUnits can be called InternalValue, I belive this is more descripotive

> also I want a base class for LengthUnit, because later on we may introduce area/volume or other units

> also introduce foundation for area or volume unit

> add comments in the code

> replace "canonical" with another more human word, add it to your memory

> add comments to legnthOperations.cs LengthUnit.cs and measurementUnits.cs

> why the changes in web?

## Agent questions and user answers

- Agent question (summarized from resumed context): Should `LengthUnit` become a typed unit derived from a shared `MeasurementUnit` base? User answer: Approved the shared base and typed length units.
- Agent question (summarized from resumed context): Should area and volume unit types be introduced now? User answer: Initially approved the catalogs, then chose to reduce scope to `LengthUnit` and `MeasurementUnit` only.
- Agent question (summarized from resumed context): Which replacement term and scope should be used for “canonical”? User answer: “stored,” for Length-related code, tests, and docs only (Recommended).
- Agent question (summarized from resumed context): What repository scope should the terminology preference use? User answer: This repository only.
- Agent question (summarized from resumed context): May the approved exact on-grid precision of up to 6/7/9 fractional digits in mm/cm/m be recorded as superseding the earlier 2/3/5-digit limit? User answer: Yes, record it as superseding.
