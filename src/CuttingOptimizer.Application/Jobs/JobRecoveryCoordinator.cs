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
/// Thread-safe, O(1)-memory pagination state holding the next keyset cursor across bounded
/// recovery passes so arbitrarily large backlogs of failing oldest jobs cannot starve later jobs.
/// </summary>
public sealed class JobRecoveryScanState
{
    private readonly Lock _gate = new();
    private JobRecoveryCursor? _nextCursor;

    public JobRecoveryCursor? GetNextCursor()
    {
        lock (_gate)
        {
            return _nextCursor;
        }
    }

    public void SetNextCursor(JobRecoveryCursor? cursor)
    {
        lock (_gate)
        {
            _nextCursor = cursor;
        }
    }
}

/// <summary>
/// Pure Application orchestrator for one bounded crash-recovery and interruption-convergence pass.
/// Rotates across the recovery backlog using persistent keyset pagination (strictly bounded per pass),
/// prioritizes pending interruptions over retries, and isolates per-candidate errors so failing jobs
/// cannot stall or starve healthy candidates regardless of backlog size.
/// </summary>
public sealed class JobRecoveryCoordinator
{
    public const int DefaultBatchSize = 25;

    public static TimeSpan PeriodicRecoveryInterval { get; } = TimeSpan.FromSeconds(5);

    private readonly IJobRecoveryPort _recoveryPort;
    private readonly TimeProvider _timeProvider;
    private readonly JobRecoveryScanState _scanState;

    public JobRecoveryCoordinator(
        IJobRecoveryPort recoveryPort,
        TimeProvider? timeProvider = null,
        JobRecoveryScanState? scanState = null)
    {
        ArgumentNullException.ThrowIfNull(recoveryPort);

        _recoveryPort = recoveryPort;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _scanState = scanState ?? new JobRecoveryScanState();
    }

    /// <summary>Reconciles up to <see cref="DefaultBatchSize"/> jobs requiring recovery.</summary>
    public Task<JobRecoveryPassResult> RecoverPendingAsync(CancellationToken cancellationToken = default)
    {
        return RecoverPendingAsync(DefaultBatchSize, cancellationToken);
    }

    /// <summary>Reconciles one bounded keyset page of up to <paramref name="maxCount"/> recovery candidates.</summary>
    public async Task<JobRecoveryPassResult> RecoverPendingAsync(
        int maxCount,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);

        var startCursor = _scanState.GetNextCursor();
        var page = await _recoveryPort
            .FindJobsRequiringRecoveryPageAsync(GetUtcNow(), maxCount, startCursor, cancellationToken)
            .ConfigureAwait(false);

        // If the tail cursor now sits past the end of the backlog, wrap immediately once so we do not waste a poll tick.
        if (page.Candidates.Count == 0 && startCursor is not null)
        {
            _scanState.SetNextCursor(null);
            page = await _recoveryPort
                .FindJobsRequiringRecoveryPageAsync(GetUtcNow(), maxCount, afterCursor: null, cancellationToken)
                .ConfigureAwait(false);
        }

        var finalizedCount = 0;
        var retryScheduledCount = 0;
        var exhaustedCount = 0;
        var skippedCount = 0;
        List<JobRecoveryCandidateFailure>? failures = null;

        for (var i = 0; i < page.Candidates.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var candidate = page.Candidates[i];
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

        _scanState.SetNextCursor(page.NextCursor);

        IReadOnlyList<JobRecoveryCandidateFailure> failureList = failures is null
            ? Array.Empty<JobRecoveryCandidateFailure>()
            : Array.AsReadOnly(failures.ToArray());

        return new JobRecoveryPassResult(
            page.Candidates.Count,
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
