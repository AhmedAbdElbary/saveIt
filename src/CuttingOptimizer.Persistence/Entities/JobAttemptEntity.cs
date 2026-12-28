using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain.Cutting;

namespace CuttingOptimizer.Persistence.Entities;

/// <summary>Persisted audit row for one execution attempt; composite key <c>(job_id, attempt_id)</c> enforces TA-039.</summary>
public sealed class JobAttemptEntity
{
    public Guid JobId { get; set; }

    public Guid AttemptId { get; set; }

    public int AttemptNumber { get; set; }

    public long FenceToken { get; set; }

    public AttemptStatus Status { get; set; }

    public DateTime ClaimedAtUtc { get; set; }

    public DateTime? StartedAtUtc { get; set; }

    public DateTime? ClosedAtUtc { get; set; }

    public SolverExecutionEvidence ExecutionEvidence { get; set; }

    /// <summary>Exact <see cref="TimeSpan.Ticks"/> (100 ns precision); null when execution timing is unknown or unstarted.</summary>
    public long? ExecutionDurationTicks { get; set; }

    public SolverTerminationReason? RawSolverTerminationReason { get; set; }

    public string? AlgorithmName { get; set; }

    public string? AlgorithmVersion { get; set; }

    public string? FailureDetail { get; set; }

    public JobEntity Job { get; set; } = null!;
}
