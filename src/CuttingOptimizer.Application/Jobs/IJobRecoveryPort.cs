namespace CuttingOptimizer.Application.Jobs;

/// <summary>Lightweight descriptor of a non-terminal job requiring lease-free or expired-lease recovery.</summary>
public sealed record RecoveryCandidate(
    Guid JobId, JobStatus Status, JobInterruption? PendingInterruption, Guid? ActiveAttemptId, DateTime? LeaseExpiresAtUtc);

public enum LeaseFreeFinalizationOutcome
{
    Finalized,
    NoPendingInterruption,
    LiveLeaseStillActive,
    AlreadyTerminal,
    NotFound
}

public sealed record LeaseFreeFinalizationResult(LeaseFreeFinalizationOutcome Outcome, JobStatusSnapshot? Snapshot);

public enum ExpiredLeaseReconciliationOutcome
{
    FinalizedInterruption,
    RetryScheduled,
    ExhaustedAndFailed,
    LiveLeaseStillActive,
    NoActiveAttempt,
    AlreadyTerminal,
    NotFound
}

public sealed record ExpiredLeaseReconciliationResult(
    ExpiredLeaseReconciliationOutcome Outcome, DateTime? NextAttemptAtUtc, JobStatusSnapshot? Snapshot);

/// <summary>Segregated atomic port for converging lease-free interruptions and reconciling expired leases without starting a solver.</summary>
public interface IJobRecoveryPort
{
    Task<IReadOnlyList<RecoveryCandidate>> FindJobsRequiringRecoveryAsync(
        DateTime utcNow, int maxCount, CancellationToken cancellationToken = default);

    Task<LeaseFreeFinalizationResult> TryFinalizeLeaseFreeInterruptionAsync(
        Guid jobId, DateTime utcNow, CancellationToken cancellationToken = default);

    Task<ExpiredLeaseReconciliationResult> ReconcileExpiredLeaseAsync(
        Guid jobId, DateTime utcNow, CancellationToken cancellationToken = default);
}
