using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain.Cutting;

namespace CuttingOptimizer.Persistence.Entities;

/// <summary>Authoritative single logical-job usage eligibility row created only when initial computation start commits.</summary>
public sealed class JobUsageRecordEntity
{
    public Guid JobId { get; set; }

    public Guid EligibilityAttemptId { get; set; }

    public string TrustedOwner { get; set; } = string.Empty;

    public long ExpandedPieceCount { get; set; }

    public DateTime EligibleRecordedAtUtc { get; set; }

    public int SchemaVersion { get; set; }

    public string EffectiveLimitsJson { get; set; } = string.Empty;

    public JobStatus Status { get; set; }

    public JobTerminationReason? CommittedTerminationReason { get; set; }

    public SolverTerminationReason? RawSolverTerminationReason { get; set; }

    public JobFailureReason? FailureReason { get; set; }

    public string? AlgorithmName { get; set; }

    public string? AlgorithmVersion { get; set; }

    public DateTime? CompletedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    /// <summary>PostgreSQL <c>xmin</c> system column mapped as an optimistic concurrency token.</summary>
    public uint Version { get; set; }

    public JobEntity Job { get; set; } = null!;

    public JobAttemptEntity EligibilityAttempt { get; set; } = null!;
}
