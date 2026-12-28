namespace CuttingOptimizer.Application.Execution;

/// <summary>Immutable requested budgets; the effective-limits factory validates them against trusted ceilings.</summary>
public sealed class RequestedExecutionLimits(long candidateEvaluations, TimeSpan executionTime)
{
    /// <summary>Requested search effort; must be positive and no greater than the configured server ceiling.</summary>
    public long CandidateEvaluations { get; } = candidateEvaluations;

    /// <summary>Requested cooperative duration; may shorten but never extend the configured server budget.</summary>
    public TimeSpan ExecutionTime { get; } = executionTime;
}
