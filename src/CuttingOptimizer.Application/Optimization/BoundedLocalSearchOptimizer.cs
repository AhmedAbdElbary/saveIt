using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.Application.Optimization;

/// <summary>
/// Pure, deterministic 1D cutting-stock optimizer combining <see cref="ICuttingSeedOptimizer"/>
/// feasible seeds with bounded first-improvement relocation and split local search.
/// Enforces validated evaluation/time budgets and cooperative cancellation without claiming
/// global optimality.
/// </summary>
public sealed class BoundedLocalSearchOptimizer : ICuttingOptimizer
{
    public const string DefaultAlgorithmName = "BoundedLocalSearch1D";
    public const string DefaultAlgorithmVersion = "1.0.0";

    private readonly ICuttingSeedOptimizer _seedOptimizer;
    private readonly TimeProvider _timeProvider;

    public BoundedLocalSearchOptimizer(
        ICuttingSeedOptimizer? seedOptimizer = null,
        TimeProvider? timeProvider = null)
    {
        _seedOptimizer = seedOptimizer ?? new DeterministicSeedOptimizer();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public string AlgorithmName
    {
        get
        {
            return DefaultAlgorithmName;
        }
    }

    public string AlgorithmVersion
    {
        get
        {
            return DefaultAlgorithmVersion;
        }
    }

    /// <inheritdoc />
    public CuttingOptimizationResult Optimize(
        CuttingProblem problem,
        EffectiveExecutionLimits effectiveLimits,
        CancellationToken cancellationToken = default)
    {
        return SearchBudgetController.RequireCompleted(
            OptimizeCoreAsync(problem, effectiveLimits, cancellationToken, cooperativeYield: false));
    }

    /// <summary>
    /// Runs the same bounded search with cooperative yields in the built-in seed and move loops.
    /// Injected synchronous seed implementations still run synchronously.
    /// </summary>
    public ValueTask<CuttingOptimizationResult> OptimizeAsync(
        CuttingProblem problem,
        EffectiveExecutionLimits effectiveLimits,
        CancellationToken cancellationToken = default)
    {
        return OptimizeCoreAsync(problem, effectiveLimits, cancellationToken, cooperativeYield: true);
    }

    private async ValueTask<CuttingOptimizationResult> OptimizeCoreAsync(
        CuttingProblem problem,
        EffectiveExecutionLimits effectiveLimits,
        CancellationToken cancellationToken,
        bool cooperativeYield)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(effectiveLimits);

        var controller = new SearchBudgetController(effectiveLimits, _timeProvider, cancellationToken, cooperativeYield);
        var seedResult = cooperativeYield && _seedOptimizer is DeterministicSeedOptimizer
            ? await DeterministicSeedOptimizer.GenerateSeedsAsync(problem, controller, controller.YieldIfDueAsync)
            : _seedOptimizer.GenerateSeeds(problem, controller);

        if (seedResult.SolverTerminationReason != SolverTerminationReason.Completed)
        {
            if (seedResult.SelectedPlan is null || seedResult.SolverTerminationReason == SolverTerminationReason.Failed)
            {
                return CreateResult(
                    null,
                    seedResult.SolverTerminationReason,
                    controller,
                    seedResult.Seeds,
                    seedResult.Errors);
            }

            return FinalizePlan(
                problem,
                ToCandidateBars(seedResult.SelectedPlan),
                seedResult.SelectedPlan.Totals,
                seedResult.SolverTerminationReason,
                controller,
                seedResult.Seeds);
        }

        if (seedResult.SelectedPlan is null)
        {
            return CreateResult(
                null,
                SolverTerminationReason.Failed,
                controller,
                seedResult.Seeds,
                [new ValidationError("optimizer", "Seed optimizer completed without producing a selected plan.")]);
        }

        var incumbent = CreateWorkingIncumbent(seedResult.SelectedPlan);

        while (true)
        {
            var passStop = controller.CheckStage(SearchCheckpointStage.PassStart);
            if (passStop.HasValue)
            {
                return FinalizePlan(
                    problem,
                    ToCandidateBars(incumbent.Plan),
                    incumbent.Plan.Totals,
                    passStop.Value,
                    controller,
                    seedResult.Seeds);
            }

            var relocateExistingOutcome = await TryRelocateToExistingBarAsync(problem, incumbent, controller);
            if (relocateExistingOutcome.ImprovedIncumbent is not null)
            {
                incumbent = relocateExistingOutcome.ImprovedIncumbent;
                continue;
            }

            if (relocateExistingOutcome.StopReason.HasValue)
            {
                return FinalizePlan(
                    problem,
                    ToCandidateBars(incumbent.Plan),
                    incumbent.Plan.Totals,
                    relocateExistingOutcome.StopReason.Value,
                    controller,
                    seedResult.Seeds);
            }

            if (relocateExistingOutcome.Errors.Count != 0)
            {
                return CreateResult(
                    null,
                    SolverTerminationReason.Failed,
                    controller,
                    seedResult.Seeds,
                    relocateExistingOutcome.Errors);
            }

            if (problem.Settings.Objective == OptimizationObjective.WasteThenBars)
            {
                var relocateNewOutcome = await TryRelocateToNewBarAsync(problem, incumbent, controller);
                if (relocateNewOutcome.ImprovedIncumbent is not null)
                {
                    incumbent = relocateNewOutcome.ImprovedIncumbent;
                    continue;
                }

                if (relocateNewOutcome.StopReason.HasValue)
                {
                    return FinalizePlan(
                        problem,
                        ToCandidateBars(incumbent.Plan),
                        incumbent.Plan.Totals,
                        relocateNewOutcome.StopReason.Value,
                        controller,
                        seedResult.Seeds);
                }

                if (relocateNewOutcome.Errors.Count != 0)
                {
                    return CreateResult(
                        null,
                        SolverTerminationReason.Failed,
                        controller,
                        seedResult.Seeds,
                        relocateNewOutcome.Errors);
                }

                var splitOutcome = await TrySplitBarAsync(problem, incumbent, controller);
                if (splitOutcome.ImprovedIncumbent is not null)
                {
                    incumbent = splitOutcome.ImprovedIncumbent;
                    continue;
                }

                if (splitOutcome.StopReason.HasValue)
                {
                    return FinalizePlan(
                        problem,
                        ToCandidateBars(incumbent.Plan),
                        incumbent.Plan.Totals,
                        splitOutcome.StopReason.Value,
                        controller,
                        seedResult.Seeds);
                }

                if (splitOutcome.Errors.Count != 0)
                {
                    return CreateResult(
                        null,
                        SolverTerminationReason.Failed,
                        controller,
                        seedResult.Seeds,
                        splitOutcome.Errors);
                }
            }

            return FinalizePlan(
                problem,
                ToCandidateBars(incumbent.Plan),
                incumbent.Plan.Totals,
                SolverTerminationReason.Completed,
                controller,
                seedResult.Seeds);
        }
    }

    private static async ValueTask<MoveSearchOutcome> TryRelocateToExistingBarAsync(
        CuttingProblem problem,
        WorkingIncumbent incumbent,
        SearchBudgetController controller)
    {
        var bars = incumbent.Bars;
        if (bars.Count < 2)
        {
            return MoveSearchOutcome.None();
        }

        var objective = problem.Settings.Objective;
        var incumbentBarCount = bars.Count;
        var incumbentDiscarded = incumbent.Plan.Totals.TotalDiscardedInternalUnits;

        for (var srcIndex = 0; srcIndex < bars.Count; srcIndex++)
        {
            var srcBar = bars[srcIndex];
            var srcOldDiscarded = srcBar.DiscardedInternalUnits;

            for (var pieceIndex = 0; pieceIndex < srcBar.Placements.Count; pieceIndex++)
            {
                var moveStartStop = controller.CheckStage(SearchCheckpointStage.MoveStart);
                if (moveStartStop.HasValue)
                {
                    return MoveSearchOutcome.Stopped(moveStartStop.Value);
                }

                var movedPiece = srcBar.Placements[pieceIndex];
                CandidateBar? newSrcCandidate = null;
                long newSrcDiscarded = 0;

                if (srcBar.Placements.Count > 1)
                {
                    var srcPlacements = CopyPlacementsWithout(srcBar.Placements, pieceIndex);
                    var srcReplay = await ReplayBarAsync(
                        problem.Settings,
                        srcPlacements,
                        SearchCheckpointStage.RelocateEvaluation,
                        controller);
                    if (srcReplay.StopReason.HasValue)
                    {
                        return MoveSearchOutcome.Stopped(srcReplay.StopReason.Value);
                    }

                    if (srcReplay.Errors.Count != 0)
                    {
                        return MoveSearchOutcome.Failed(srcReplay.Errors);
                    }

                    if (srcReplay.ResultingBar is null)
                    {
                        continue;
                    }

                    newSrcCandidate = new CandidateBar(srcPlacements);
                    newSrcDiscarded = srcReplay.ResultingBar.DiscardedLength.InternalValue;
                }

                var candidateBarCount = newSrcCandidate is null ? incumbentBarCount - 1 : incumbentBarCount;

                for (var dstIndex = 0; dstIndex < bars.Count; dstIndex++)
                {
                    if (dstIndex == srcIndex)
                    {
                        continue;
                    }

                    var dstMoveStop = controller.CheckStage(SearchCheckpointStage.MoveStart);
                    if (dstMoveStop.HasValue)
                    {
                        return MoveSearchOutcome.Stopped(dstMoveStop.Value);
                    }

                    var dstBar = bars[dstIndex];
                    var dstPlacements = CopyPlacementsWithAppended(dstBar.Placements, movedPiece);
                    var dstReplay = await ReplayBarAsync(
                        problem.Settings,
                        dstPlacements,
                        SearchCheckpointStage.RelocateEvaluation,
                        controller);
                    if (dstReplay.StopReason.HasValue)
                    {
                        return MoveSearchOutcome.Stopped(dstReplay.StopReason.Value);
                    }

                    if (dstReplay.Errors.Count != 0)
                    {
                        return MoveSearchOutcome.Failed(dstReplay.Errors);
                    }

                    if (dstReplay.ResultingBar is null)
                    {
                        continue;
                    }

                    var newDstDiscarded = dstReplay.ResultingBar.DiscardedLength.InternalValue;
                    var candidateDiscarded = checked(
                        incumbentDiscarded
                        - srcOldDiscarded
                        - dstBar.DiscardedInternalUnits
                        + newSrcDiscarded
                        + newDstDiscarded);

                    if (CompareScore(
                        candidateBarCount,
                        candidateDiscarded,
                        objective,
                        incumbentBarCount,
                        incumbentDiscarded) >= 0)
                    {
                        continue;
                    }

                    var candidateBars = BuildRelocatedCandidateBars(
                        bars,
                        srcIndex,
                        newSrcCandidate,
                        dstIndex,
                        new CandidateBar(dstPlacements));
                    var validationOutcome = ValidateCandidateImprovement(
                        problem,
                        incumbent.Plan,
                        candidateBars,
                        controller);
                    if (validationOutcome.ImprovedIncumbent is not null ||
                        validationOutcome.StopReason.HasValue ||
                        validationOutcome.Errors.Count != 0)
                    {
                        return validationOutcome;
                    }
                }
            }
        }

        return MoveSearchOutcome.None();
    }

    private static async ValueTask<MoveSearchOutcome> TryRelocateToNewBarAsync(
        CuttingProblem problem,
        WorkingIncumbent incumbent,
        SearchBudgetController controller)
    {
        var bars = incumbent.Bars;
        var objective = problem.Settings.Objective;
        var incumbentBarCount = bars.Count;
        var incumbentDiscarded = incumbent.Plan.Totals.TotalDiscardedInternalUnits;
        var candidateBarCount = checked(incumbentBarCount + 1);

        for (var srcIndex = 0; srcIndex < bars.Count; srcIndex++)
        {
            var srcBar = bars[srcIndex];
            if (srcBar.Placements.Count < 2)
            {
                continue;
            }

            var srcOldDiscarded = srcBar.DiscardedInternalUnits;

            for (var pieceIndex = 0; pieceIndex < srcBar.Placements.Count; pieceIndex++)
            {
                var moveStartStop = controller.CheckStage(SearchCheckpointStage.MoveStart);
                if (moveStartStop.HasValue)
                {
                    return MoveSearchOutcome.Stopped(moveStartStop.Value);
                }

                var movedPiece = srcBar.Placements[pieceIndex];
                var srcPlacements = CopyPlacementsWithout(srcBar.Placements, pieceIndex);
                var srcReplay = await ReplayBarAsync(
                    problem.Settings,
                    srcPlacements,
                    SearchCheckpointStage.RelocateEvaluation,
                    controller);
                if (srcReplay.StopReason.HasValue)
                {
                    return MoveSearchOutcome.Stopped(srcReplay.StopReason.Value);
                }

                if (srcReplay.Errors.Count != 0)
                {
                    return MoveSearchOutcome.Failed(srcReplay.Errors);
                }

                if (srcReplay.ResultingBar is null)
                {
                    continue;
                }

                var newBarPlacements = new[] { movedPiece };
                var newBarReplay = await ReplayBarAsync(
                    problem.Settings,
                    newBarPlacements,
                    SearchCheckpointStage.RelocateEvaluation,
                    controller);
                if (newBarReplay.StopReason.HasValue)
                {
                    return MoveSearchOutcome.Stopped(newBarReplay.StopReason.Value);
                }

                if (newBarReplay.Errors.Count != 0)
                {
                    return MoveSearchOutcome.Failed(newBarReplay.Errors);
                }

                if (newBarReplay.ResultingBar is null)
                {
                    continue;
                }

                var candidateDiscarded = checked(
                    incumbentDiscarded
                    - srcOldDiscarded
                    + srcReplay.ResultingBar.DiscardedLength.InternalValue
                    + newBarReplay.ResultingBar.DiscardedLength.InternalValue);

                if (CompareScore(
                    candidateBarCount,
                    candidateDiscarded,
                    objective,
                    incumbentBarCount,
                    incumbentDiscarded) >= 0)
                {
                    continue;
                }

                var candidateBars = BuildReplacedWithAppendedCandidateBars(
                    bars,
                    srcIndex,
                    new CandidateBar(srcPlacements),
                    new CandidateBar(newBarPlacements));
                var validationOutcome = ValidateCandidateImprovement(
                    problem,
                    incumbent.Plan,
                    candidateBars,
                    controller);
                if (validationOutcome.ImprovedIncumbent is not null ||
                    validationOutcome.StopReason.HasValue ||
                    validationOutcome.Errors.Count != 0)
                {
                    return validationOutcome;
                }
            }
        }

        return MoveSearchOutcome.None();
    }

    private static async ValueTask<MoveSearchOutcome> TrySplitBarAsync(
        CuttingProblem problem,
        WorkingIncumbent incumbent,
        SearchBudgetController controller)
    {
        var bars = incumbent.Bars;
        var objective = problem.Settings.Objective;
        var incumbentBarCount = bars.Count;
        var incumbentDiscarded = incumbent.Plan.Totals.TotalDiscardedInternalUnits;
        var candidateBarCount = checked(incumbentBarCount + 1);

        for (var srcIndex = 0; srcIndex < bars.Count; srcIndex++)
        {
            var srcBar = bars[srcIndex];
            if (srcBar.Placements.Count < 2)
            {
                continue;
            }

            var srcOldDiscarded = srcBar.DiscardedInternalUnits;

            for (var splitIndex = 1; splitIndex < srcBar.Placements.Count; splitIndex++)
            {
                var moveStartStop = controller.CheckStage(SearchCheckpointStage.MoveStart);
                if (moveStartStop.HasValue)
                {
                    return MoveSearchOutcome.Stopped(moveStartStop.Value);
                }

                var prefixPlacements = CopyPlacementSlice(srcBar.Placements, 0, splitIndex);
                var prefixReplay = await ReplayBarAsync(
                    problem.Settings,
                    prefixPlacements,
                    SearchCheckpointStage.SplitEvaluation,
                    controller);
                if (prefixReplay.StopReason.HasValue)
                {
                    return MoveSearchOutcome.Stopped(prefixReplay.StopReason.Value);
                }

                if (prefixReplay.Errors.Count != 0)
                {
                    return MoveSearchOutcome.Failed(prefixReplay.Errors);
                }

                if (prefixReplay.ResultingBar is null)
                {
                    continue;
                }

                var suffixPlacements = CopyPlacementSlice(
                    srcBar.Placements,
                    splitIndex,
                    srcBar.Placements.Count - splitIndex);
                var suffixReplay = await ReplayBarAsync(
                    problem.Settings,
                    suffixPlacements,
                    SearchCheckpointStage.SplitEvaluation,
                    controller);
                if (suffixReplay.StopReason.HasValue)
                {
                    return MoveSearchOutcome.Stopped(suffixReplay.StopReason.Value);
                }

                if (suffixReplay.Errors.Count != 0)
                {
                    return MoveSearchOutcome.Failed(suffixReplay.Errors);
                }

                if (suffixReplay.ResultingBar is null)
                {
                    continue;
                }

                var candidateDiscarded = checked(
                    incumbentDiscarded
                    - srcOldDiscarded
                    + prefixReplay.ResultingBar.DiscardedLength.InternalValue
                    + suffixReplay.ResultingBar.DiscardedLength.InternalValue);

                if (CompareScore(
                    candidateBarCount,
                    candidateDiscarded,
                    objective,
                    incumbentBarCount,
                    incumbentDiscarded) >= 0)
                {
                    continue;
                }

                var candidateBars = BuildReplacedWithAppendedCandidateBars(
                    bars,
                    srcIndex,
                    new CandidateBar(prefixPlacements),
                    new CandidateBar(suffixPlacements));
                var validationOutcome = ValidateCandidateImprovement(
                    problem,
                    incumbent.Plan,
                    candidateBars,
                    controller);
                if (validationOutcome.ImprovedIncumbent is not null ||
                    validationOutcome.StopReason.HasValue ||
                    validationOutcome.Errors.Count != 0)
                {
                    return validationOutcome;
                }
            }
        }

        return MoveSearchOutcome.None();
    }

    private static async ValueTask<BarReplayResult> ReplayBarAsync(
        CuttingSettings settings,
        IReadOnlyList<CandidatePlacement> placements,
        SearchCheckpointStage evaluationStage,
        SearchBudgetController controller)
    {
        var barResult = CuttingBar.Create(settings);
        if (!barResult.IsSuccess)
        {
            return new BarReplayResult(null, null, barResult.Errors);
        }

        var currentBar = barResult.Value!;
        foreach (var placement in placements)
        {
            await controller.YieldIfDueAsync();
            var stop = controller.CheckEvaluation(evaluationStage);
            if (stop.HasValue)
            {
                return new BarReplayResult(null, stop.Value, []);
            }

            var evalResult = currentBar.EvaluatePlacement(placement.Length);
            if (!evalResult.IsSuccess)
            {
                return new BarReplayResult(null, null, evalResult.Errors);
            }

            if (!evalResult.Value!.IsFeasible)
            {
                return new BarReplayResult(null, null, []);
            }

            currentBar = evalResult.Value.ResultingBar!;
        }

        return new BarReplayResult(currentBar, null, []);
    }

    private static MoveSearchOutcome ValidateCandidateImprovement(
        CuttingProblem problem,
        CuttingPlan incumbentPlan,
        IReadOnlyList<CandidateBar> candidateBars,
        SearchBudgetController controller)
    {
        var validationStop = controller.CheckEvaluation(SearchCheckpointStage.CandidateValidation);
        if (validationStop.HasValue)
        {
            return MoveSearchOutcome.Stopped(validationStop.Value);
        }

        var candidate = CuttingPlanCandidate.FromProblem(
            problem,
            candidateBars,
            DefaultAlgorithmName,
            DefaultAlgorithmVersion,
            solverTerminationReason: null);
        var validation = CuttingPlanValidator.Validate(problem, candidate);
        if (!validation.IsSuccess)
        {
            return MoveSearchOutcome.Failed(validation.Errors);
        }

        var validatedPlan = validation.Value!;
        if (CuttingPlanScoring.Compare(validatedPlan, incumbentPlan) < 0)
        {
            return MoveSearchOutcome.Improved(CreateWorkingIncumbent(validatedPlan));
        }

        return MoveSearchOutcome.None();
    }

    private static CuttingOptimizationResult FinalizePlan(
        CuttingProblem problem,
        IReadOnlyList<CandidateBar> bars,
        CuttingPlanTotals claimedTotals,
        SolverTerminationReason finalReason,
        SearchBudgetController controller,
        IReadOnlyList<CuttingSeedPlan> seeds)
    {
        var finalCandidate = CuttingPlanCandidate.FromProblem(
            problem,
            bars,
            DefaultAlgorithmName,
            DefaultAlgorithmVersion,
            solverTerminationReason: finalReason,
            claimedTotals: claimedTotals);
        var finalValidation = CuttingPlanValidator.Validate(problem, finalCandidate);
        if (!finalValidation.IsSuccess)
        {
            return CreateResult(
                null,
                SolverTerminationReason.Failed,
                controller,
                seeds,
                finalValidation.Errors);
        }

        return CreateResult(
            finalValidation.Value!,
            finalReason,
            controller,
            seeds,
            []);
    }

    private static CuttingOptimizationResult CreateResult(
        CuttingPlan? selectedPlan,
        SolverTerminationReason reason,
        SearchBudgetController controller,
        IReadOnlyList<CuttingSeedPlan> seeds,
        IReadOnlyList<ValidationError> errors)
    {
        return new CuttingOptimizationResult(
            selectedPlan,
            reason,
            DefaultAlgorithmName,
            DefaultAlgorithmVersion,
            controller.EvaluationsUsed,
            controller.WorkBudget,
            controller.LastCheckpoint,
            seeds,
            errors);
    }

    private static WorkingIncumbent CreateWorkingIncumbent(CuttingPlan plan)
    {
        var workingBars = new List<WorkingBar>(plan.Bars.Count);
        foreach (var bar in plan.Bars)
        {
            var placements = new List<CandidatePlacement>(bar.Placements.Count);
            foreach (var placement in bar.Placements)
            {
                placements.Add(new CandidatePlacement(placement.LineId, placement.InstanceIndex, placement.Length));
            }

            workingBars.Add(new WorkingBar(placements, bar.Accounting.DiscardedLength.InternalValue));
        }

        return new WorkingIncumbent(plan, workingBars);
    }

    private static IReadOnlyList<CandidateBar> ToCandidateBars(CuttingPlan plan)
    {
        var candidateBars = new List<CandidateBar>(plan.Bars.Count);
        foreach (var bar in plan.Bars)
        {
            var placements = new CandidatePlacement[bar.Placements.Count];
            for (var i = 0; i < bar.Placements.Count; i++)
            {
                var placement = bar.Placements[i];
                placements[i] = new CandidatePlacement(placement.LineId, placement.InstanceIndex, placement.Length);
            }

            candidateBars.Add(new CandidateBar(placements));
        }

        return candidateBars;
    }

    private static CandidatePlacement[] CopyPlacementsWithout(
        IReadOnlyList<CandidatePlacement> placements,
        int excludedIndex)
    {
        var copy = new CandidatePlacement[placements.Count - 1];
        var targetIndex = 0;
        for (var i = 0; i < placements.Count; i++)
        {
            if (i == excludedIndex)
            {
                continue;
            }

            copy[targetIndex++] = placements[i];
        }

        return copy;
    }

    private static CandidatePlacement[] CopyPlacementsWithAppended(
        IReadOnlyList<CandidatePlacement> placements,
        CandidatePlacement appended)
    {
        var copy = new CandidatePlacement[placements.Count + 1];
        for (var i = 0; i < placements.Count; i++)
        {
            copy[i] = placements[i];
        }

        copy[placements.Count] = appended;
        return copy;
    }

    private static CandidatePlacement[] CopyPlacementSlice(
        IReadOnlyList<CandidatePlacement> placements,
        int startIndex,
        int count)
    {
        var copy = new CandidatePlacement[count];
        for (var i = 0; i < count; i++)
        {
            copy[i] = placements[startIndex + i];
        }

        return copy;
    }

    private static IReadOnlyList<CandidateBar> BuildRelocatedCandidateBars(
        IReadOnlyList<WorkingBar> bars,
        int srcIndex,
        CandidateBar? newSrcCandidate,
        int dstIndex,
        CandidateBar newDstCandidate)
    {
        var result = new List<CandidateBar>(newSrcCandidate is null ? bars.Count - 1 : bars.Count);
        for (var i = 0; i < bars.Count; i++)
        {
            if (i == srcIndex)
            {
                if (newSrcCandidate is not null)
                {
                    result.Add(newSrcCandidate);
                }

                continue;
            }

            if (i == dstIndex)
            {
                result.Add(newDstCandidate);
                continue;
            }

            result.Add(new CandidateBar(bars[i].Placements));
        }

        return result;
    }

    private static IReadOnlyList<CandidateBar> BuildReplacedWithAppendedCandidateBars(
        IReadOnlyList<WorkingBar> bars,
        int replacedIndex,
        CandidateBar replacement,
        CandidateBar appended)
    {
        var result = new List<CandidateBar>(bars.Count + 1);
        for (var i = 0; i < bars.Count; i++)
        {
            result.Add(i == replacedIndex ? replacement : new CandidateBar(bars[i].Placements));
        }

        result.Add(appended);
        return result;
    }

    private static int CompareScore(
        int candidateBars,
        long candidateDiscarded,
        OptimizationObjective objective,
        int incumbentBars,
        long incumbentDiscarded)
    {
        var primaryComparison = objective == OptimizationObjective.BarsThenWaste
            ? candidateBars.CompareTo(incumbentBars)
            : candidateDiscarded.CompareTo(incumbentDiscarded);
        if (primaryComparison != 0)
        {
            return primaryComparison;
        }

        return objective == OptimizationObjective.BarsThenWaste
            ? candidateDiscarded.CompareTo(incumbentDiscarded)
            : candidateBars.CompareTo(incumbentBars);
    }

    private sealed record WorkingBar(IReadOnlyList<CandidatePlacement> Placements, long DiscardedInternalUnits);

    private sealed record WorkingIncumbent(CuttingPlan Plan, IReadOnlyList<WorkingBar> Bars);

    private sealed record BarReplayResult(
        CuttingBar? ResultingBar,
        SolverTerminationReason? StopReason,
        IReadOnlyList<ValidationError> Errors);

    private sealed class MoveSearchOutcome
    {
        private MoveSearchOutcome(
            WorkingIncumbent? improvedIncumbent,
            SolverTerminationReason? stopReason,
            IReadOnlyList<ValidationError> errors)
        {
            ImprovedIncumbent = improvedIncumbent;
            StopReason = stopReason;
            Errors = errors;
        }

        public WorkingIncumbent? ImprovedIncumbent { get; }

        public SolverTerminationReason? StopReason { get; }

        public IReadOnlyList<ValidationError> Errors { get; }

        public static MoveSearchOutcome None()
        {
            return new MoveSearchOutcome(null, null, []);
        }

        public static MoveSearchOutcome Improved(WorkingIncumbent incumbent)
        {
            return new MoveSearchOutcome(incumbent, null, []);
        }

        public static MoveSearchOutcome Stopped(SolverTerminationReason reason)
        {
            return new MoveSearchOutcome(null, reason, []);
        }

        public static MoveSearchOutcome Failed(IReadOnlyList<ValidationError> errors)
        {
            return new MoveSearchOutcome(null, null, errors);
        }
    }
}
