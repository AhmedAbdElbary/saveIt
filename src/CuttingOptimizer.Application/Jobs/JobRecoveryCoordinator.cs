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
/// Thread-safe, bounded in-memory failure deferral tracker used by <see cref="JobRecoveryCoordinator"/>
/// so persistently failing oldest candidates cannot starve healthy jobs behind the query batch limit.
/// </summary>
public sealed class JobRecoveryFailureTracker
{
    public const int DefaultMaxTrackedEntries = 256;

    public static TimeSpan DefaultCooldownDuration { get; } = TimeSpan.FromSeconds(30);

    private readonly Lock _gate = new();
    private readonly TimeSpan _cooldownDuration;
    private readonly int _maxTrackedEntries;
    private readonly Dictionary<Guid, DateTime> _deferredUntilUtc = new();

    public JobRecoveryFailureTracker(
        TimeSpan? cooldownDuration = null,
        int maxTrackedEntries = DefaultMaxTrackedEntries)
    {
        var effectiveCooldown = cooldownDuration ?? DefaultCooldownDuration;
        if (effectiveCooldown <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(cooldownDuration), "Cooldown duration must be positive.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTrackedEntries);

        _cooldownDuration = effectiveCooldown;
        _maxTrackedEntries = maxTrackedEntries;
    }

    public int PruneAndCountActive(DateTime utcNow)
    {
        JobContractGuards.RequireUtc(utcNow, nameof(utcNow));

        lock (_gate)
        {
            PruneExpiredLocked(utcNow);
            return _deferredUntilUtc.Count;
        }
    }

    public bool IsDeferred(Guid jobId, DateTime utcNow)
    {
        JobContractGuards.RequireUtc(utcNow, nameof(utcNow));

        lock (_gate)
        {
            if (!_deferredUntilUtc.TryGetValue(jobId, out var deferredUntil))
            {
                return false;
            }

            if (deferredUntil <= utcNow)
            {
                _deferredUntilUtc.Remove(jobId);
                return false;
            }

            return true;
        }
    }

    public void RecordFailure(Guid jobId, DateTime utcNow)
    {
        JobContractGuards.RequireUtc(utcNow, nameof(utcNow));

        lock (_gate)
        {
            PruneExpiredLocked(utcNow);

            if (!_deferredUntilUtc.ContainsKey(jobId) && _deferredUntilUtc.Count >= _maxTrackedEntries)
            {
                EvictEarliestExpiringLocked();
            }

            _deferredUntilUtc[jobId] = utcNow.Add(_cooldownDuration);
        }
    }

    public void Clear(Guid jobId)
    {
        lock (_gate)
        {
            _deferredUntilUtc.Remove(jobId);
        }
    }

    private void PruneExpiredLocked(DateTime utcNow)
    {
        List<Guid>? expired = null;
        foreach (var entry in _deferredUntilUtc)
        {
            if (entry.Value <= utcNow)
            {
                expired ??= new List<Guid>();
                expired.Add(entry.Key);
            }
        }

        if (expired is null)
        {
            return;
        }

        for (var i = 0; i < expired.Count; i++)
        {
            _deferredUntilUtc.Remove(expired[i]);
        }
    }

    private void EvictEarliestExpiringLocked()
    {
        var hasCandidate = false;
        var oldestJobId = Guid.Empty;
        var oldestExpiry = DateTime.MaxValue;

        foreach (var entry in _deferredUntilUtc)
        {
            if (!hasCandidate || entry.Value < oldestExpiry)
            {
                hasCandidate = true;
                oldestJobId = entry.Key;
                oldestExpiry = entry.Value;
            }
        }

        if (hasCandidate)
        {
            _deferredUntilUtc.Remove(oldestJobId);
        }
    }
}

/// <summary>
/// Pure Application orchestrator for one bounded crash-recovery and interruption-convergence pass.
/// Dispatches each candidate at most once per pass, prioritizes pending interruptions over retries,
/// defers persistently failing candidates briefly to prevent backlog starvation, and isolates
/// per-candidate errors so a single corrupt or contended job cannot stall recovery.
/// </summary>
public sealed class JobRecoveryCoordinator
{
    public const int DefaultBatchSize = 25;
    public const int MaxQueryBatchSize = JobRecoveryFailureTracker.DefaultMaxTrackedEntries + DefaultBatchSize;

    public static TimeSpan PeriodicRecoveryInterval { get; } = TimeSpan.FromSeconds(5);

    private readonly IJobRecoveryPort _recoveryPort;
    private readonly TimeProvider _timeProvider;
    private readonly JobRecoveryFailureTracker _failureTracker;

    public JobRecoveryCoordinator(
        IJobRecoveryPort recoveryPort,
        TimeProvider? timeProvider = null,
        JobRecoveryFailureTracker? failureTracker = null)
    {
        ArgumentNullException.ThrowIfNull(recoveryPort);

        _recoveryPort = recoveryPort;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _failureTracker = failureTracker ?? new JobRecoveryFailureTracker();
    }

    /// <summary>Reconciles up to <see cref="DefaultBatchSize"/> jobs requiring recovery.</summary>
    public Task<JobRecoveryPassResult> RecoverPendingAsync(CancellationToken cancellationToken = default)
    {
        return RecoverPendingAsync(DefaultBatchSize, cancellationToken);
    }

    /// <summary>Reconciles up to <paramref name="maxCount"/> non-deferred jobs requiring recovery in a single bounded pass.</summary>
    public async Task<JobRecoveryPassResult> RecoverPendingAsync(
        int maxCount,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);

        var passUtcNow = GetUtcNow();
        var activeDeferredCount = _failureTracker.PruneAndCountActive(passUtcNow);
        var queryLimit = (int)Math.Min((long)maxCount + activeDeferredCount, MaxQueryBatchSize);

        var candidates = await _recoveryPort
            .FindJobsRequiringRecoveryAsync(passUtcNow, queryLimit, cancellationToken)
            .ConfigureAwait(false);

        var processedCount = 0;
        var finalizedCount = 0;
        var retryScheduledCount = 0;
        var exhaustedCount = 0;
        var skippedCount = 0;
        List<JobRecoveryCandidateFailure>? failures = null;

        for (var i = 0; i < candidates.Count; i++)
        {
            if (processedCount >= maxCount)
            {
                break;
            }

            cancellationToken.ThrowIfCancellationRequested();

            var candidate = candidates[i];
            if (_failureTracker.IsDeferred(candidate.JobId, GetUtcNow()))
            {
                skippedCount++;
                continue;
            }

            processedCount++;
            try
            {
                if (candidate.PendingInterruption is not null)
                {
                    var result = await _recoveryPort
                        .TryFinalizeLeaseFreeInterruptionAsync(candidate.JobId, GetUtcNow(), cancellationToken)
                        .ConfigureAwait(false);

                    _failureTracker.Clear(candidate.JobId);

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

                    _failureTracker.Clear(candidate.JobId);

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
                    _failureTracker.Clear(candidate.JobId);
                    skippedCount++;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _failureTracker.RecordFailure(candidate.JobId, GetUtcNow());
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
