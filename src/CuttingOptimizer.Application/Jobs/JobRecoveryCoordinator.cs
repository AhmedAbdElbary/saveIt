namespace CuttingOptimizer.Application.Jobs;

/// <summary>Per-candidate error captured during a bounded recovery pass without halting healthy jobs.</summary>
public sealed record JobRecoveryCandidateFailure(Guid JobId, Exception Error);

/// <summary>Structured, logger-agnostic summary returned by <see cref="JobRecoveryCoordinator"/>.</summary>
public sealed record JobRecoveryPassResult(
    int CandidatesFound,
    int FinalizedInterruptionCount,
    int RetryScheduledCount,
    int ExhaustedAndFailedCount,
    int SkippedCount,
    IReadOnlyList<JobRecoveryCandidateFailure> Failures)
{
    public bool HasRecoveredAny
    {
        get
        {
            return FinalizedInterruptionCount > 0
                || RetryScheduledCount > 0
                || ExhaustedAndFailedCount > 0;
        }
    }
}

/// <summary>
/// Pure Application orchestrator for one bounded crash-recovery and interruption-convergence pass.
/// Dispatches each candidate at most once per pass, prioritizes pending interruptions over retries,
/// and isolates per-candidate errors so a single corrupt or contended job cannot stall recovery.
/// </summary>
public sealed class JobRecoveryCoordinator
{
    public const int DefaultBatchSize = 25;

    public static TimeSpan PeriodicRecoveryInterval { get; } = TimeSpan.FromSeconds(5);

    private readonly IJobRecoveryPort _recoveryPort;
    private readonly TimeProvider _timeProvider;

    public JobRecoveryCoordinator(IJobRecoveryPort recoveryPort, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(recoveryPort);

        _recoveryPort = recoveryPort;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Reconciles up to <see cref="DefaultBatchSize"/> jobs requiring recovery.</summary>
    public Task<JobRecoveryPassResult> RecoverPendingAsync(CancellationToken cancellationToken = default)
    {
        return RecoverPendingAsync(DefaultBatchSize, cancellationToken);
    }

    /// <summary>Reconciles up to <paramref name="maxCount"/> jobs requiring recovery in a single bounded pass.</summary>
    public async Task<JobRecoveryPassResult> RecoverPendingAsync(
        int maxCount,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);

        var candidates = await _recoveryPort
            .FindJobsRequiringRecoveryAsync(GetUtcNow(), maxCount, cancellationToken)
            .ConfigureAwait(false);

        var finalizedCount = 0;
        var retryScheduledCount = 0;
        var exhaustedCount = 0;
        var skippedCount = 0;
        List<JobRecoveryCandidateFailure>? failures = null;

        for (var i = 0; i < candidates.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var candidate = candidates[i];
            try
            {
                if (candidate.PendingInterruption is not null)
                {
                    var result = await _recoveryPort
                        .TryFinalizeLeaseFreeInterruptionAsync(candidate.JobId, GetUtcNow(), cancellationToken)
                        .ConfigureAwait(false);

                    if (result.Outcome == LeaseFreeFinalizationOutcome.Finalized)
                    {
                        finalizedCount++;
                    }
                    else
                    {
                        skippedCount++;
                    }
                }
                else if (candidate.ActiveAttemptId.HasValue)
                {
                    var result = await _recoveryPort
                        .ReconcileExpiredLeaseAsync(candidate.JobId, GetUtcNow(), cancellationToken)
                        .ConfigureAwait(false);

                    switch (result.Outcome)
                    {
                        case ExpiredLeaseReconciliationOutcome.FinalizedInterruption:
                            finalizedCount++;
                            break;

                        case ExpiredLeaseReconciliationOutcome.RetryScheduled:
                            retryScheduledCount++;
                            break;

                        case ExpiredLeaseReconciliationOutcome.ExhaustedAndFailed:
                            exhaustedCount++;
                            break;

                        default:
                            skippedCount++;
                            break;
                    }
                }
                else
                {
                    skippedCount++;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failures ??= new List<JobRecoveryCandidateFailure>();
                failures.Add(new JobRecoveryCandidateFailure(candidate.JobId, ex));
            }
        }

        IReadOnlyList<JobRecoveryCandidateFailure> failureList = failures is null
            ? Array.Empty<JobRecoveryCandidateFailure>()
            : Array.AsReadOnly(failures.ToArray());

        return new JobRecoveryPassResult(
            candidates.Count,
            finalizedCount,
            retryScheduledCount,
            exhaustedCount,
            skippedCount,
            failureList);
    }

    private DateTime GetUtcNow()
    {
        return _timeProvider.GetUtcNow().UtcDateTime;
    }
}
