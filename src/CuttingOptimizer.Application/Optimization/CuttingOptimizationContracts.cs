using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.Application.Optimization;

/// <summary>Identifies the execution stage at which a cooperative search checkpoint fired.</summary>
public enum SearchCheckpointStage
{
    SeedDemandExpansion,
    SeedPlacementEvaluation,
    SeedCandidateValidation,
    SeedCandidateSelection,
    PassStart,
    MoveStart,
    RelocateEvaluation,
    SplitEvaluation,
    CandidateValidation
}

/// <summary>Snapshot of the checkpoint reached during bounded optimization search.</summary>
public readonly record struct SearchCheckpointEvent(
    SearchCheckpointStage Stage,
    long EvaluationsUsed,
    SeedCandidateKind? SeedKind = null);

/// <summary>
/// Immutable solver-level outcome of bounded 1D optimization. When <see cref="SelectedPlan"/>
/// is non-null, its termination reason and algorithm metadata always match this result.
/// Heuristic search never claims global optimality.
/// </summary>
public sealed class CuttingOptimizationResult
{
    public CuttingOptimizationResult(
        CuttingPlan? selectedPlan,
        SolverTerminationReason solverTerminationReason,
        string algorithmName,
        string algorithmVersion,
        long evaluationsUsed,
        long workBudget,
        SearchCheckpointEvent? lastCheckpoint,
        IReadOnlyList<CuttingSeedPlan> seeds,
        IReadOnlyList<ValidationError> errors)
    {
        if (!Enum.IsDefined(solverTerminationReason))
        {
            throw new ArgumentOutOfRangeException(
                nameof(solverTerminationReason),
                "An established solver termination reason is required.");
        }

        if (string.IsNullOrWhiteSpace(algorithmName))
        {
            throw new ArgumentException("Algorithm name is required.", nameof(algorithmName));
        }

        if (string.IsNullOrWhiteSpace(algorithmVersion))
        {
            throw new ArgumentException("Algorithm version is required.", nameof(algorithmVersion));
        }

        if (evaluationsUsed < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(evaluationsUsed),
                "Evaluations used cannot be negative.");
        }

        if (workBudget <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(workBudget),
                "Work budget must be positive.");
        }

        if (evaluationsUsed > workBudget)
        {
            throw new ArgumentOutOfRangeException(
                nameof(evaluationsUsed),
                "Evaluations used cannot exceed the work budget.");
        }

        if (lastCheckpoint.HasValue)
        {
            if (!Enum.IsDefined(lastCheckpoint.Value.Stage))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(lastCheckpoint),
                    "Last checkpoint stage must be a defined value.");
            }

            if (lastCheckpoint.Value.EvaluationsUsed < 0 || lastCheckpoint.Value.EvaluationsUsed > workBudget)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(lastCheckpoint),
                    "Last checkpoint evaluation count must be between zero and the work budget.");
            }
        }

        ArgumentNullException.ThrowIfNull(seeds);
        ArgumentNullException.ThrowIfNull(errors);

        if (selectedPlan is not null)
        {
            if (selectedPlan.SolverTerminationReason != solverTerminationReason)
            {
                throw new ArgumentException(
                    "Selected plan termination reason must match the result termination reason.",
                    nameof(selectedPlan));
            }

            if (!string.Equals(selectedPlan.AlgorithmName, algorithmName, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    "Selected plan algorithm name must match the result algorithm name.",
                    nameof(selectedPlan));
            }

            if (!string.Equals(selectedPlan.AlgorithmVersion, algorithmVersion, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    "Selected plan algorithm version must match the result algorithm version.",
                    nameof(selectedPlan));
            }
        }

        SelectedPlan = selectedPlan;
        SolverTerminationReason = solverTerminationReason;
        AlgorithmName = algorithmName;
        AlgorithmVersion = algorithmVersion;
        EvaluationsUsed = evaluationsUsed;
        WorkBudget = workBudget;
        LastCheckpoint = lastCheckpoint;
        Seeds = Array.AsReadOnly(seeds.ToArray());
        Errors = Array.AsReadOnly(errors.ToArray());
    }

    public CuttingPlan? SelectedPlan { get; }

    public SolverTerminationReason SolverTerminationReason { get; }

    public string AlgorithmName { get; }

    public string AlgorithmVersion { get; }

    public bool OptimalityProven
    {
        get
        {
            return false;
        }
    }

    public bool HasSelectedPlan
    {
        get
        {
            return SelectedPlan is not null;
        }
    }

    public long EvaluationsUsed { get; }

    public long WorkBudget { get; }

    public SearchCheckpointEvent? LastCheckpoint { get; }

    public IReadOnlyList<CuttingSeedPlan> Seeds { get; }

    public IReadOnlyList<ValidationError> Errors { get; }
}
