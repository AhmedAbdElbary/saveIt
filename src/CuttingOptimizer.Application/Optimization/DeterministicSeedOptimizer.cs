using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.Application.Optimization;

/// <summary>
/// Pure, deterministic in-house 1D seed generator producing one-piece-per-bar and
/// best-fit-decreasing seeds behind <see cref="ICuttingSeedOptimizer"/>.
/// Reuses shared Domain cutting, validation, and scoring rules. Does not enforce a complete
/// work-budget controller or prove global optimality.
/// </summary>
public sealed class DeterministicSeedOptimizer : ICuttingSeedOptimizer
{
    public const string DefaultAlgorithmName = "DeterministicSeed1D";
    public const string DefaultAlgorithmVersion = "1.0.0";

    /// <inheritdoc />
    public CuttingSeedOptimizationResult GenerateSeeds(
        CuttingProblem problem,
        ISeedSearchCheckpoint? checkpoint = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        var activeCheckpoint = checkpoint ?? NoOpSeedSearchCheckpoint.Instance;
        return SearchBudgetController.RequireCompleted(GenerateSeedsAsync(problem, activeCheckpoint));
    }

    internal static async ValueTask<CuttingSeedOptimizationResult> GenerateSeedsAsync(
        CuttingProblem problem,
        ISeedSearchCheckpoint activeCheckpoint,
        Func<ValueTask>? yieldIfDue = null)
    {
        var expansion = await ExpandAndSortPiecesAsync(problem, activeCheckpoint, yieldIfDue);
        if (expansion.StopReason is { } expansionStop)
        {
            return new CuttingSeedOptimizationResult(null, expansionStop, [], []);
        }

        var validatedSeeds = new List<ValidatedSeed>();

        var onePieceResult = await BuildOnePiecePerBarAsync(problem, expansion.Pieces, activeCheckpoint, yieldIfDue);
        if (onePieceResult.StopReason is { } onePieceStop)
        {
            return new CuttingSeedOptimizationResult(null, onePieceStop, [], []);
        }

        if (onePieceResult.Errors.Count != 0)
        {
            return new CuttingSeedOptimizationResult(null, SolverTerminationReason.Failed, [], onePieceResult.Errors);
        }

        var onePieceValidation = ValidateSeed(
            problem,
            SeedCandidateKind.OnePiecePerBar,
            onePieceResult.Bars,
            activeCheckpoint);
        if (onePieceValidation.StopReason is { } onePieceValidationStop)
        {
            return new CuttingSeedOptimizationResult(null, onePieceValidationStop, [], []);
        }

        if (onePieceValidation.Seed is null)
        {
            return new CuttingSeedOptimizationResult(
                null,
                SolverTerminationReason.Failed,
                [],
                onePieceValidation.Errors);
        }

        validatedSeeds.Add(onePieceValidation.Seed);

        var bestFitResult = await BuildBestFitDecreasingAsync(problem, expansion.Pieces, activeCheckpoint, yieldIfDue);
        if (bestFitResult.StopReason is { } bestFitStop)
        {
            return FinalizeSelectedPlan(problem, onePieceValidation.Seed, bestFitStop, validatedSeeds);
        }

        if (bestFitResult.Errors.Count != 0)
        {
            return new CuttingSeedOptimizationResult(
                null,
                SolverTerminationReason.Failed,
                ToPublicSeeds(validatedSeeds),
                bestFitResult.Errors);
        }

        var bestFitValidation = ValidateSeed(
            problem,
            SeedCandidateKind.BestFitDecreasing,
            bestFitResult.Bars,
            activeCheckpoint);
        if (bestFitValidation.StopReason is { } bestFitValidationStop)
        {
            return FinalizeSelectedPlan(problem, onePieceValidation.Seed, bestFitValidationStop, validatedSeeds);
        }

        if (bestFitValidation.Seed is null)
        {
            return new CuttingSeedOptimizationResult(
                null,
                SolverTerminationReason.Failed,
                ToPublicSeeds(validatedSeeds),
                bestFitValidation.Errors);
        }

        validatedSeeds.Add(bestFitValidation.Seed);

        var selectionStop = CheckCheckpoint(activeCheckpoint, SeedCheckpointStage.CandidateSelection, null);
        if (selectionStop is { } stopBeforeSelection)
        {
            return FinalizeSelectedPlan(problem, onePieceValidation.Seed, stopBeforeSelection, validatedSeeds);
        }

        var winnerPlan = CuttingPlanScoring.SelectBest(validatedSeeds.Select(GetSeedPlan));
        var winningSeed = FindSeedByPlan(validatedSeeds, winnerPlan);
        return FinalizeSelectedPlan(problem, winningSeed, SolverTerminationReason.Completed, validatedSeeds);
    }

    private static async ValueTask<ExpansionResult> ExpandAndSortPiecesAsync(
        CuttingProblem problem,
        ISeedSearchCheckpoint checkpoint,
        Func<ValueTask>? yieldIfDue)
    {
        var pieces = new List<ExpandedPiece>();
        foreach (var row in problem.Pieces)
        {
            for (long instanceIndex = 0; instanceIndex < row.Quantity; instanceIndex = checked(instanceIndex + 1))
            {
                if (yieldIfDue is not null)
                {
                    await yieldIfDue();
                }

                var stop = CheckCheckpoint(checkpoint, SeedCheckpointStage.DemandExpansion, null);
                if (stop is not null)
                {
                    return new ExpansionResult([], stop);
                }

                pieces.Add(new ExpandedPiece(row.LineId!, instanceIndex, row.Length));
            }
        }

        pieces.Sort(CompareExpandedPieces);
        return new ExpansionResult(pieces, null);
    }

    private static int CompareExpandedPieces(ExpandedPiece left, ExpandedPiece right)
    {
        var lengthComparison = right.Length.InternalValue.CompareTo(left.Length.InternalValue);
        if (lengthComparison != 0)
        {
            return lengthComparison;
        }

        var lineComparison = StringComparer.Ordinal.Compare(left.LineId, right.LineId);
        if (lineComparison != 0)
        {
            return lineComparison;
        }

        return left.InstanceIndex.CompareTo(right.InstanceIndex);
    }

    private static async ValueTask<SeedBuildResult> BuildOnePiecePerBarAsync(
        CuttingProblem problem,
        IReadOnlyList<ExpandedPiece> sortedPieces,
        ISeedSearchCheckpoint checkpoint,
        Func<ValueTask>? yieldIfDue)
    {
        var bars = new List<CandidateBar>(sortedPieces.Count);
        foreach (var piece in sortedPieces)
        {
            if (yieldIfDue is not null)
            {
                await yieldIfDue();
            }

            var stop = CheckCheckpoint(checkpoint, SeedCheckpointStage.PlacementEvaluation, SeedCandidateKind.OnePiecePerBar);
            if (stop is not null)
            {
                return new SeedBuildResult([], stop, []);
            }

            var barResult = CuttingBar.Create(problem.Settings);
            if (!barResult.IsSuccess)
            {
                return new SeedBuildResult([], null, barResult.Errors);
            }

            var evalResult = barResult.Value!.EvaluatePlacement(piece.Length);
            if (!evalResult.IsSuccess)
            {
                return new SeedBuildResult([], null, evalResult.Errors);
            }

            if (!evalResult.Value!.IsFeasible)
            {
                return new SeedBuildResult([], null, [CreateInfeasibleError(piece, evalResult.Value.FailureReason)]);
            }

            bars.Add(new CandidateBar([new CandidatePlacement(piece.LineId, piece.InstanceIndex, piece.Length)]));
        }

        return new SeedBuildResult(bars, null, []);
    }

    private static async ValueTask<SeedBuildResult> BuildBestFitDecreasingAsync(
        CuttingProblem problem,
        IReadOnlyList<ExpandedPiece> sortedPieces,
        ISeedSearchCheckpoint checkpoint,
        Func<ValueTask>? yieldIfDue)
    {
        var openBars = new List<OpenBar>();
        foreach (var piece in sortedPieces)
        {
            OpenBar? bestBar = null;
            CuttingBar? bestResultingBar = null;
            long bestRemaining = 0;

            foreach (var openBar in openBars)
            {
                if (yieldIfDue is not null)
                {
                    await yieldIfDue();
                }

                var stop = CheckCheckpoint(checkpoint, SeedCheckpointStage.PlacementEvaluation, SeedCandidateKind.BestFitDecreasing);
                if (stop is not null)
                {
                    return new SeedBuildResult([], stop, []);
                }

                var evalResult = openBar.CurrentBar.EvaluatePlacement(piece.Length);
                if (!evalResult.IsSuccess)
                {
                    return new SeedBuildResult([], null, evalResult.Errors);
                }

                if (!evalResult.Value!.IsFeasible)
                {
                    continue;
                }

                var candidateRemaining = evalResult.Value.ResultingBar!.RemainingLength.InternalValue;
                if (bestBar is null || candidateRemaining < bestRemaining)
                {
                    bestBar = openBar;
                    bestResultingBar = evalResult.Value.ResultingBar;
                    bestRemaining = candidateRemaining;
                }
            }

            if (bestBar is not null)
            {
                bestBar.CurrentBar = bestResultingBar!;
                bestBar.Placements.Add(new CandidatePlacement(piece.LineId, piece.InstanceIndex, piece.Length));
                continue;
            }

            var freshStop = CheckCheckpoint(checkpoint, SeedCheckpointStage.PlacementEvaluation, SeedCandidateKind.BestFitDecreasing);
            if (freshStop is not null)
            {
                return new SeedBuildResult([], freshStop, []);
            }

            var freshBarResult = CuttingBar.Create(problem.Settings);
            if (!freshBarResult.IsSuccess)
            {
                return new SeedBuildResult([], null, freshBarResult.Errors);
            }

            var freshEval = freshBarResult.Value!.EvaluatePlacement(piece.Length);
            if (!freshEval.IsSuccess)
            {
                return new SeedBuildResult([], null, freshEval.Errors);
            }

            if (!freshEval.Value!.IsFeasible)
            {
                return new SeedBuildResult([], null, [CreateInfeasibleError(piece, freshEval.Value.FailureReason)]);
            }

            openBars.Add(new OpenBar(
                freshEval.Value.ResultingBar!,
                [new CandidatePlacement(piece.LineId, piece.InstanceIndex, piece.Length)]));
        }

        var candidateBars = new List<CandidateBar>(openBars.Count);
        foreach (var openBar in openBars)
        {
            candidateBars.Add(new CandidateBar(openBar.Placements.ToArray()));
        }

        return new SeedBuildResult(candidateBars, null, []);
    }

    private static SeedValidationResult ValidateSeed(
        CuttingProblem problem,
        SeedCandidateKind kind,
        IReadOnlyList<CandidateBar> bars,
        ISeedSearchCheckpoint checkpoint)
    {
        var stop = CheckCheckpoint(checkpoint, SeedCheckpointStage.CandidateValidation, kind);
        if (stop is not null)
        {
            return new SeedValidationResult(null, stop, []);
        }

        var candidate = CuttingPlanCandidate.FromProblem(
            problem,
            bars,
            DefaultAlgorithmName,
            DefaultAlgorithmVersion,
            solverTerminationReason: null);
        var validation = CuttingPlanValidator.Validate(problem, candidate);
        if (!validation.IsSuccess)
        {
            return new SeedValidationResult(null, null, validation.Errors);
        }

        return new SeedValidationResult(new ValidatedSeed(kind, validation.Value!, bars), null, []);
    }

    private static CuttingSeedOptimizationResult FinalizeSelectedPlan(
        CuttingProblem problem,
        ValidatedSeed winningSeed,
        SolverTerminationReason finalReason,
        IReadOnlyList<ValidatedSeed> validatedSeeds)
    {
        var publicSeeds = ToPublicSeeds(validatedSeeds);
        var finalCandidate = CuttingPlanCandidate.FromProblem(
            problem,
            winningSeed.Bars,
            DefaultAlgorithmName,
            DefaultAlgorithmVersion,
            solverTerminationReason: finalReason,
            claimedTotals: winningSeed.Plan.Totals);
        var finalValidation = CuttingPlanValidator.Validate(problem, finalCandidate);
        if (!finalValidation.IsSuccess)
        {
            return new CuttingSeedOptimizationResult(
                null,
                SolverTerminationReason.Failed,
                publicSeeds,
                finalValidation.Errors);
        }

        return new CuttingSeedOptimizationResult(finalValidation.Value!, finalReason, publicSeeds, []);
    }

    private static SolverTerminationReason? CheckCheckpoint(
        ISeedSearchCheckpoint checkpoint,
        SeedCheckpointStage stage,
        SeedCandidateKind? seedKind)
    {
        var signal = checkpoint.Check(new SeedCheckpointEvent(stage, seedKind));
        switch (signal)
        {
            case SeedCheckpointSignal.Continue:
                return null;
            case SeedCheckpointSignal.WorkBudgetExhausted:
                return SolverTerminationReason.WorkBudgetExhausted;
            case SeedCheckpointSignal.Cancelled:
                return SolverTerminationReason.Cancelled;
            case SeedCheckpointSignal.TimedOut:
                return SolverTerminationReason.TimedOut;
            default:
                throw new ArgumentOutOfRangeException(
                    nameof(checkpoint),
                    signal,
                    "Checkpoint returned an undefined signal.");
        }
    }

    private static ValidationError CreateInfeasibleError(ExpandedPiece piece, PlacementFailureReason? reason)
    {
        var message = reason == PlacementFailureReason.FullKerfDoesNotFit
            ? $"Piece '{piece.LineId}' does not fit a fresh usable bar with the required kerf."
            : $"Piece '{piece.LineId}' exceeds the usable length of a fresh bar.";
        return new ValidationError($"demand[{piece.LineId}].length", message);
    }

    private static CuttingPlan GetSeedPlan(ValidatedSeed seed)
    {
        return seed.Plan;
    }

    private static ValidatedSeed FindSeedByPlan(IReadOnlyList<ValidatedSeed> seeds, CuttingPlan selectedPlan)
    {
        foreach (var seed in seeds)
        {
            if (ReferenceEquals(seed.Plan, selectedPlan))
            {
                return seed;
            }
        }

        throw new InvalidOperationException("Selected plan did not correspond to a validated seed.");
    }

    private static IReadOnlyList<CuttingSeedPlan> ToPublicSeeds(IReadOnlyList<ValidatedSeed> seeds)
    {
        var list = new List<CuttingSeedPlan>(seeds.Count);
        foreach (var seed in seeds)
        {
            list.Add(new CuttingSeedPlan(seed.Kind, seed.Plan));
        }

        return list;
    }

    private sealed record ExpandedPiece(string LineId, long InstanceIndex, Length Length);

    private sealed class OpenBar
    {
        public OpenBar(CuttingBar currentBar, List<CandidatePlacement> placements)
        {
            CurrentBar = currentBar;
            Placements = placements;
        }

        public CuttingBar CurrentBar { get; set; }

        public List<CandidatePlacement> Placements { get; }
    }

    private sealed record ExpansionResult(
        IReadOnlyList<ExpandedPiece> Pieces,
        SolverTerminationReason? StopReason);

    private sealed record SeedBuildResult(
        IReadOnlyList<CandidateBar> Bars,
        SolverTerminationReason? StopReason,
        IReadOnlyList<ValidationError> Errors);

    private sealed record ValidatedSeed(
        SeedCandidateKind Kind,
        CuttingPlan Plan,
        IReadOnlyList<CandidateBar> Bars);

    private sealed record SeedValidationResult(
        ValidatedSeed? Seed,
        SolverTerminationReason? StopReason,
        IReadOnlyList<ValidationError> Errors);
}
