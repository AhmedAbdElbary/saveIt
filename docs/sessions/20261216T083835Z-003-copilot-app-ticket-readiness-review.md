# Ticket readiness review

## User prompts

> Harden the exiting plan/tickets and make sure all of them is ready for excution

> create a pr merge these changes

> resolve pr comments

## Agent questions and user answers

- Agent question: The live tracker and tickets still point to October snapshots, while develop contains newer contracts and five completed Phase 1 tickets. Should I publish the readiness corrections directly to GitHub as well as update the local plan? I’ll preserve approved scope and leave unresolved decisions gated.
- User answer: Local plan plus live GitHub tracker and tickets
- Agent question: The closed baseline ticket (#7) requires the Phase 1 plan in the AGENTS.md authority index, but it’s missing on develop. May I add that one entry linking to the plan and its execution gates? No other guide changes.
- User answer: true
- Agent question: #11 calls for Application mappings, but the approved project references forbid Application → Shared. I recommend putting Shared DTO ↔ Application mapping in Web, keeping normalized request identity in Application and testing the mapping in IntegrationTests. This preserves TA-003 and adds no routes or references. Approve that clarification?
- User answer: true
- Agent question: #10 asks for a non-Web optimizer implementation with UnitTests, but UnitTests can reference only Domain and Application. I recommend keeping the in-house solver and its small interface in Application, separate from Domain rules. This resolves TA-008 without changing the project graph. Approve?
- User answer: true
- Agent question: For #4 (TA-007), I recommend an immutable ordered list of used bars and placements identified by ordinal line ID plus zero-based instance index. Replay each bar through CuttingBar, reject duplicates/missing instances or mismatched totals, and compare only the two approved score components. Equal scores tie; the solver keeps the first candidate in deterministic order. Approve this allocation and scoring contract?
- User answer: true
- Agent question: For the other part of #4 (TA-007), I recommend raw solver reasons Completed, WorkBudgetExhausted, Cancelled, TimedOut, and Failed, with no invented reason if the solver never reported one. #12 owns the separate durable outcome, effective execution limits and attempt evidence; #20 records the winning interruption without overwriting raw evidence. A completed heuristic never proves optimality. Approve?
- User answer: true
- Agent question: I found a second #7 gap: AGENTS.md and the roadmap still mark settled choices as open, including interruption precedence, budgets, Carbon, and SkiaSharp. May I expand the documentation edits to reconcile those stale passages and matching logic/UI references with the approved plan, while keeping genuinely pending choices open?
- User answer: true
