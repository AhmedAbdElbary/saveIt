using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain.Cutting;

namespace CuttingOptimizer.Persistence.Entities;

/// <summary>Persisted logical cutting optimization job row carrying lifecycle, lease, fencing, and immutable input snapshots.</summary>
public sealed class JobEntity
{
    public Guid JobId { get; set; }

    public string IdempotencyKey { get; set; } = string.Empty;

    public string RequestFingerprint { get; set; } = string.Empty;

    public string TrustedOwner { get; set; } = string.Empty;

    public string Material { get; set; } = string.Empty;

    public string Profile { get; set; } = string.Empty;

    public long ExpandedPieceCount { get; set; }

    public int SchemaVersion { get; set; }

    public string ProblemSnapshotJson { get; set; } = string.Empty;

    public string EffectiveLimitsJson { get; set; } = string.Empty;

    public JobStatus Status { get; set; }

    public JobInterruptionKind? PendingInterruptionKind { get; set; }

    public DateTime? PendingInterruptionAtUtc { get; set; }

    public JobTerminationReason? CommittedTerminationReason { get; set; }

    public SolverTerminationReason? RawSolverTerminationReason { get; set; }

    public JobFailureReason? FailureReason { get; set; }

    public string? AlgorithmName { get; set; }

    public string? AlgorithmVersion { get; set; }

    public DateTime? InitialStartCommittedAtUtc { get; set; }

    public Guid? ActiveAttemptId { get; set; }

    public long FenceToken { get; set; }

    public DateTime? LeaseExpiresAtUtc { get; set; }

    public DateTime? NextAttemptAtUtc { get; set; }

    public int AttemptCount { get; set; }

    public bool HasRetainedPlan { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    public DateTime? CompletedAtUtc { get; set; }

    /// <summary>PostgreSQL <c>xmin</c> system column mapped as an optimistic concurrency token.</summary>
    public uint Version { get; set; }

    public ICollection<JobAttemptEntity> Attempts { get; set; } = new List<JobAttemptEntity>();

    public JobUsageRecordEntity? UsageRecord { get; set; }

    public JobResultEntity? Result { get; set; }
}
