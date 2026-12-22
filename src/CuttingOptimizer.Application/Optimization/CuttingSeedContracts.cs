using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.Application.Optimization;

/// <summary>Identifies which deterministic seed construction strategy produced a candidate plan.</summary>
public enum SeedCandidateKind
{
    OnePiecePerBar,
    BestFitDecreasing
}

/// <summary>Identifies the execution stage at which a cooperative checkpoint hook is invoked.</summary>
public enum SeedCheckpointStage
{
    DemandExpansion,
    PlacementEvaluation,
    CandidateValidation,
    CandidateSelection
}

/// <summary>Signal returned by a cooperative checkpoint seam during seed generation.</summary>
public enum SeedCheckpointSignal
{
    Continue,
    WorkBudgetExhausted,
    Cancelled,
    TimedOut
}

/// <summary>Checkpoint notification emitted before starting a unit of seed-generation work.</summary>
public readonly record struct SeedCheckpointEvent(
    SeedCheckpointStage Stage,
    SeedCandidateKind? SeedKind = null);

/// <summary>
/// Cooperative checkpoint seam enabling successor search budgets and interruption handling
/// without claiming that the complete work-budget controller exists in seed generation.
/// </summary>
public interface ISeedSearchCheckpoint
{
    /// <summary>Evaluates whether seed generation may begin the work described by <paramref name="checkpoint"/>.</summary>
    SeedCheckpointSignal Check(SeedCheckpointEvent checkpoint);
}

/// <summary>Default checkpoint implementation that always continues and enforces no budget or deadline.</summary>
public sealed class NoOpSeedSearchCheckpoint : ISeedSearchCheckpoint
{
    private NoOpSeedSearchCheckpoint()
    {
    }

    public static NoOpSeedSearchCheckpoint Instance { get; } = new();

    public SeedCheckpointSignal Check(SeedCheckpointEvent checkpoint)
    {
        return SeedCheckpointSignal.Continue;
    }
}

/// <summary>Immutable validated intermediate seed plan paired with its generating strategy.</summary>
public sealed record CuttingSeedPlan(SeedCandidateKind Kind, CuttingPlan Plan);

/// <summary>
/// Outcome of deterministic seed generation. Intermediate <see cref="Seeds"/> carry a null
/// <see cref="CuttingPlan.SolverTerminationReason"/>; when <see cref="SelectedPlan"/> is non-null,
/// its termination reason always equals <see cref="SolverTerminationReason"/>.
/// </summary>
public sealed class CuttingSeedOptimizationResult
{
    public CuttingSeedOptimizationResult(
        CuttingPlan? selectedPlan,
        SolverTerminationReason solverTerminationReason,
        IReadOnlyList<CuttingSeedPlan> seeds,
        IReadOnlyList<ValidationError> errors)
    {
        if (!Enum.IsDefined(solverTerminationReason))
        {
            throw new ArgumentOutOfRangeException(
                nameof(solverTerminationReason),
                "An established solver termination reason is required.");
        }

        ArgumentNullException.ThrowIfNull(seeds);
        ArgumentNullException.ThrowIfNull(errors);

        if (selectedPlan is not null && selectedPlan.SolverTerminationReason != solverTerminationReason)
        {
            throw new ArgumentException(
                "Selected plan termination reason must match the result termination reason.",
                nameof(selectedPlan));
        }

        SelectedPlan = selectedPlan;
        SolverTerminationReason = solverTerminationReason;
        Seeds = Array.AsReadOnly(seeds.ToArray());
        Errors = Array.AsReadOnly(errors.ToArray());
    }

    public CuttingPlan? SelectedPlan { get; }

    public SolverTerminationReason SolverTerminationReason { get; }

    public bool HasSelectedPlan
    {
        get
        {
            return SelectedPlan is not null;
        }
    }

    public IReadOnlyList<CuttingSeedPlan> Seeds { get; }

    public IReadOnlyList<ValidationError> Errors { get; }
}
