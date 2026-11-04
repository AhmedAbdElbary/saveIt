using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.Application.Execution;

public sealed class EffectiveExecutionLimits
{
    public const long MaximumCandidateEvaluations = 1_000_000;
    public static TimeSpan MaximumExecutionTime { get; } = TimeSpan.FromSeconds(10);

    private EffectiveExecutionLimits(long candidateEvaluations, TimeSpan executionTime)
    {
        CandidateEvaluations = candidateEvaluations;
        ExecutionTime = executionTime;
    }

    public long CandidateEvaluations { get; }
    public TimeSpan ExecutionTime { get; }

    public static CreationResult<EffectiveExecutionLimits> Create(RequestedExecutionLimits? requestedLimits = null)
    {
        var evaluations = requestedLimits?.CandidateEvaluations ?? MaximumCandidateEvaluations;
        var time = requestedLimits?.ExecutionTime ?? MaximumExecutionTime;
        var errors = new List<ValidationError>();
        if (evaluations <= 0 || evaluations > MaximumCandidateEvaluations)
        {
            errors.Add(new("requestedLimits.candidateEvaluations",
                $"Candidate evaluations must be between 1 and {MaximumCandidateEvaluations}."));
        }

        if (time <= TimeSpan.Zero || time > MaximumExecutionTime)
        {
            errors.Add(new("requestedLimits.executionTime", "Execution time must be positive and at most 10 seconds."));
        }

        return errors.Count == 0
            ? CreationResult<EffectiveExecutionLimits>.Success(new(evaluations, time))
            : CreationResult<EffectiveExecutionLimits>.Failure(errors);
    }
}
