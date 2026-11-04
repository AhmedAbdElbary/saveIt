namespace CuttingOptimizer.Application.Execution;

public sealed class RequestedExecutionLimits(long candidateEvaluations, TimeSpan executionTime)
{
    public long CandidateEvaluations { get; } = candidateEvaluations;
    public TimeSpan ExecutionTime { get; } = executionTime;
}
