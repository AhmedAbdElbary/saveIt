namespace CuttingOptimizer.Application.Execution;

public sealed class RequestedExecutionLimits(long candidateEvaluations, TimeSpan executionTime)
{
    /// <summary>Requested search effort; must be positive and no greater than the configured server ceiling.</summary>
    public long CandidateEvaluations { get; } = candidateEvaluations;

    /// <summary>Requested cooperative duration; may shorten but never extend the configured server budget.</summary>
    public TimeSpan ExecutionTime { get; } = executionTime;
}
