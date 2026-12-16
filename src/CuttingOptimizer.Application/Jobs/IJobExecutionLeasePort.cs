using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Domain.Cutting;

namespace CuttingOptimizer.Application.Jobs;

/// <summary>Atomic command to claim the next eligible queued job attempt.</summary>
public sealed record ClaimAttemptCommand(Guid AttemptId, DateTime UtcNow);

/// <summary>Fenced lease granted for a claimed-but-unstarted attempt.</summary>
public sealed record JobExecutionLease(
    Guid JobId, Guid AttemptId, int AttemptNumber, long FenceToken, DateTime LeaseExpiresAtUtc,
    CuttingProblem Problem, EffectiveExecutionLimits EffectiveLimits, bool IsUsageEligible);

/// <summary>Result of attempting to claim the next queued job.</summary>
public sealed record ClaimAttemptResult(JobExecutionLease? Lease)
{
    public bool IsClaimed { get { return Lease is not null; } }
}

/// <summary>Atomic command to extend a fenced attempt lease and observe pending interruptions.</summary>
public sealed record RenewLeaseCommand(Guid JobId, Guid AttemptId, long FenceToken, DateTime UtcNow);

public enum LeaseRenewalOutcome { Renewed, FenceMismatchOrNotFound, AlreadyTerminal }

public sealed record LeaseRenewalResult(
    LeaseRenewalOutcome Outcome, DateTime? LeaseExpiresAtUtc, JobInterruption? PendingInterruption);

/// <summary>Atomic command to commit computation start and establish usage eligibility before invoking the optimizer.</summary>
public sealed record CommitStartCommand(Guid JobId, Guid AttemptId, long FenceToken, DateTime UtcNow);

public enum CommitStartOutcome { Started, BlockedByInterruption, FenceOrLeaseInvalid, AlreadyTerminal }

public sealed record CommitStartResult(
    CommitStartOutcome Outcome, DateTime? InitialStartCommittedAtUtc, JobInterruption? BlockingInterruption);

/// <summary>Segregated atomic port for worker attempt claiming, lease renewal, and metered start commits.</summary>
public interface IJobExecutionLeasePort
{
    Task<ClaimAttemptResult> TryClaimNextAsync(ClaimAttemptCommand command, CancellationToken cancellationToken = default);
    Task<LeaseRenewalResult> RenewLeaseAsync(RenewLeaseCommand command, CancellationToken cancellationToken = default);
    Task<CommitStartResult> CommitComputationStartAsync(CommitStartCommand command, CancellationToken cancellationToken = default);
}
