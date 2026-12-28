using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.Application.Execution;

/// <summary>Immutable validated budgets; does not count candidates or schedule execution deadlines.</summary>
public sealed class EffectiveExecutionLimits
{
    private EffectiveExecutionLimits(long candidateEvaluations, TimeSpan executionTime)
    {
        CandidateEvaluations = candidateEvaluations;
        ExecutionTime = executionTime;
    }

    /// <summary>Validated work budget; a larger search is not proof of optimality.</summary>
    public long CandidateEvaluations { get; }

    /// <summary>Validated cooperative duration, not a hard process-termination guarantee.</summary>
    public TimeSpan ExecutionTime { get; }

    /// <summary>Resolves missing requests to server ceilings and rejects explicit violations without clamping.</summary>
    public static CreationResult<EffectiveExecutionLimits> Create(
        RequestedExecutionLimits? requestedLimits = null,
        ServerLimits? serverLimits = null)
    {
        serverLimits ??= ServerLimits.Default;
        var evaluations = requestedLimits?.CandidateEvaluations ?? serverLimits.MaximumCandidateEvaluations;
        var time = requestedLimits?.ExecutionTime ?? serverLimits.MaximumExecutionTime;
        var errors = new List<ValidationError>();
        if (evaluations <= 0 || evaluations > serverLimits.MaximumCandidateEvaluations)
        {
            errors.Add(new("requestedLimits.candidateEvaluations",
                $"Candidate evaluations must be between 1 and {serverLimits.MaximumCandidateEvaluations}."));
        }

        if (time <= TimeSpan.Zero || time > serverLimits.MaximumExecutionTime)
        {
            errors.Add(new("requestedLimits.executionTime",
                $"Execution time must be positive and at most {serverLimits.MaximumExecutionTime:c}."));
        }

        return errors.Count == 0
            ? CreationResult<EffectiveExecutionLimits>.Success(new(evaluations, time))
            : CreationResult<EffectiveExecutionLimits>.Failure(errors);
    }
}
