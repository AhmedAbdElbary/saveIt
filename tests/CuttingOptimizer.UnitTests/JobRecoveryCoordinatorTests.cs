using CuttingOptimizer.Application.Jobs;

namespace CuttingOptimizer.UnitTests;

public sealed class JobRecoveryCoordinatorTests
{
    private static readonly DateTime BaseUtc = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Constructor_rejects_null_port()
    {
        Assert.Throws<ArgumentNullException>(() =>
        {
            _ = new JobRecoveryCoordinator(null!);
        });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-100)]
    public async Task RecoverPendingAsync_rejects_non_positive_max_count(int maxCount)
    {
        var port = new FakeJobRecoveryPort();
        var coordinator = new JobRecoveryCoordinator(port, new FixedTimeProvider(BaseUtc));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
        {
            return coordinator.RecoverPendingAsync(maxCount);
        });
    }

    [Fact]
    public async Task RecoverPendingAsync_uses_default_batch_size_and_returns_empty_summary_when_no_candidates()
    {
        var port = new FakeJobRecoveryPort();
        var coordinator = new JobRecoveryCoordinator(port, new FixedTimeProvider(BaseUtc));

        var result = await coordinator.RecoverPendingAsync();

        Assert.Equal(JobRecoveryCoordinator.DefaultBatchSize, port.LastMaxCount);
        Assert.Equal(BaseUtc, port.LastFindUtcNow);
        Assert.Equal(0, result.CandidatesFound);
        Assert.Equal(0, result.FinalizedInterruptionCount);
        Assert.Equal(0, result.RetryScheduledCount);
        Assert.Equal(0, result.ExhaustedAndFailedCount);
        Assert.Equal(0, result.SkippedCount);
        Assert.Empty(result.Failures);
        Assert.False(result.HasRecoveredAny);
    }

    [Fact]
    public async Task RecoverPendingAsync_prioritizes_pending_interruption_even_when_active_attempt_is_present()
    {
        var jobId = Guid.NewGuid();
        var attemptId = Guid.NewGuid();
        var port = new FakeJobRecoveryPort
        {
            Candidates =
            [
                new RecoveryCandidate(
                    jobId,
                    JobStatus.Running,
                    new JobInterruption(JobInterruptionKind.Cancellation, BaseUtc.AddSeconds(-10)),
                    attemptId,
                    BaseUtc.AddSeconds(-5))
            ],
            LeaseFreeHandler = static (id, utcNow) =>
            {
                return Task.FromResult(new LeaseFreeFinalizationResult(LeaseFreeFinalizationOutcome.Finalized, null));
            }
        };

        var coordinator = new JobRecoveryCoordinator(port, new FixedTimeProvider(BaseUtc));

        var result = await coordinator.RecoverPendingAsync();

        Assert.Equal([jobId], port.LeaseFreeCalls);
        Assert.Empty(port.ExpiredLeaseCalls);
        Assert.Equal(1, result.CandidatesFound);
        Assert.Equal(1, result.FinalizedInterruptionCount);
        Assert.Equal(0, result.RetryScheduledCount);
        Assert.Equal(0, result.ExhaustedAndFailedCount);
        Assert.Equal(0, result.SkippedCount);
        Assert.True(result.HasRecoveredAny);
    }

    [Fact]
    public async Task RecoverPendingAsync_tallies_all_outcomes_and_calls_each_candidate_once()
    {
        var cancelJobId = Guid.NewGuid();
        var timeoutJobId = Guid.NewGuid();
        var retryJobId = Guid.NewGuid();
        var exhaustedJobId = Guid.NewGuid();
        var finalizedOnReconcileJobId = Guid.NewGuid();
        var liveLeaseJobId = Guid.NewGuid();
        var noOpCandidateJobId = Guid.NewGuid();
        var skippedLeaseFreeJobId = Guid.NewGuid();

        var port = new FakeJobRecoveryPort
        {
            Candidates =
            [
                new RecoveryCandidate(cancelJobId, JobStatus.Queued, new JobInterruption(JobInterruptionKind.Cancellation, BaseUtc.AddSeconds(-20)), null, null),
                new RecoveryCandidate(timeoutJobId, JobStatus.Running, new JobInterruption(JobInterruptionKind.Timeout, BaseUtc.AddSeconds(-15)), Guid.NewGuid(), BaseUtc.AddSeconds(-5)),
                new RecoveryCandidate(retryJobId, JobStatus.Running, null, Guid.NewGuid(), BaseUtc.AddSeconds(-5)),
                new RecoveryCandidate(exhaustedJobId, JobStatus.Running, null, Guid.NewGuid(), BaseUtc.AddSeconds(-4)),
                new RecoveryCandidate(finalizedOnReconcileJobId, JobStatus.Running, null, Guid.NewGuid(), BaseUtc.AddSeconds(-3)),
                new RecoveryCandidate(liveLeaseJobId, JobStatus.Running, null, Guid.NewGuid(), BaseUtc.AddSeconds(-2)),
                new RecoveryCandidate(noOpCandidateJobId, JobStatus.Queued, null, null, null),
                new RecoveryCandidate(skippedLeaseFreeJobId, JobStatus.Queued, new JobInterruption(JobInterruptionKind.Cancellation, BaseUtc.AddSeconds(-1)), null, null)
            ],
            LeaseFreeHandler = (id, utcNow) =>
            {
                var outcome = id == skippedLeaseFreeJobId
                    ? LeaseFreeFinalizationOutcome.AlreadyTerminal
                    : LeaseFreeFinalizationOutcome.Finalized;
                return Task.FromResult(new LeaseFreeFinalizationResult(outcome, null));
            },
            ExpiredLeaseHandler = (id, utcNow) =>
            {
                if (id == retryJobId)
                {
                    return Task.FromResult(new ExpiredLeaseReconciliationResult(ExpiredLeaseReconciliationOutcome.RetryScheduled, utcNow.AddSeconds(1), null));
                }

                if (id == exhaustedJobId)
                {
                    return Task.FromResult(new ExpiredLeaseReconciliationResult(ExpiredLeaseReconciliationOutcome.ExhaustedAndFailed, null, null));
                }

                if (id == finalizedOnReconcileJobId)
                {
                    return Task.FromResult(new ExpiredLeaseReconciliationResult(ExpiredLeaseReconciliationOutcome.FinalizedInterruption, null, null));
                }

                return Task.FromResult(new ExpiredLeaseReconciliationResult(ExpiredLeaseReconciliationOutcome.LiveLeaseStillActive, null, null));
            }
        };

        var coordinator = new JobRecoveryCoordinator(port, new FixedTimeProvider(BaseUtc));

        var result = await coordinator.RecoverPendingAsync(maxCount: 10);

        Assert.Equal(10, port.LastMaxCount);
        Assert.Equal(8, result.CandidatesFound);
        Assert.Equal(3, result.FinalizedInterruptionCount);
        Assert.Equal(1, result.RetryScheduledCount);
        Assert.Equal(1, result.ExhaustedAndFailedCount);
        Assert.Equal(3, result.SkippedCount);
        Assert.Empty(result.Failures);
        Assert.Equal([cancelJobId, timeoutJobId, skippedLeaseFreeJobId], port.LeaseFreeCalls);
        Assert.Equal([retryJobId, exhaustedJobId, finalizedOnReconcileJobId, liveLeaseJobId], port.ExpiredLeaseCalls);
    }

    [Fact]
    public async Task RecoverPendingAsync_isolates_candidate_failure_without_retrying_or_halting_remaining_candidates()
    {
        var failingJobId = Guid.NewGuid();
        var healthyJobId = Guid.NewGuid();
        var expectedError = new InvalidOperationException("Corrupt attempt row.");

        var port = new FakeJobRecoveryPort
        {
            Candidates =
            [
                new RecoveryCandidate(failingJobId, JobStatus.Running, null, Guid.NewGuid(), BaseUtc.AddSeconds(-10)),
                new RecoveryCandidate(healthyJobId, JobStatus.Running, null, Guid.NewGuid(), BaseUtc.AddSeconds(-5))
            ],
            ExpiredLeaseHandler = (id, utcNow) =>
            {
                if (id == failingJobId)
                {
                    throw expectedError;
                }

                return Task.FromResult(new ExpiredLeaseReconciliationResult(ExpiredLeaseReconciliationOutcome.RetryScheduled, utcNow.AddSeconds(1), null));
            }
        };

        var coordinator = new JobRecoveryCoordinator(port, new FixedTimeProvider(BaseUtc));

        var result = await coordinator.RecoverPendingAsync();

        Assert.Equal([failingJobId, healthyJobId], port.ExpiredLeaseCalls);
        Assert.Equal(2, result.CandidatesFound);
        Assert.Equal(1, result.RetryScheduledCount);
        Assert.Single(result.Failures);
        Assert.Equal(failingJobId, result.Failures[0].JobId);
        Assert.Same(expectedError, result.Failures[0].Error);
        Assert.True(result.HasRecoveredAny);
    }

    [Fact]
    public async Task RecoverPendingAsync_rethrows_when_cancellation_is_requested()
    {
        var firstJobId = Guid.NewGuid();
        var secondJobId = Guid.NewGuid();
        using var cts = new CancellationTokenSource();

        var port = new FakeJobRecoveryPort
        {
            Candidates =
            [
                new RecoveryCandidate(firstJobId, JobStatus.Running, null, Guid.NewGuid(), BaseUtc.AddSeconds(-10)),
                new RecoveryCandidate(secondJobId, JobStatus.Running, null, Guid.NewGuid(), BaseUtc.AddSeconds(-5))
            ],
            ExpiredLeaseHandler = (id, utcNow) =>
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            }
        };

        var coordinator = new JobRecoveryCoordinator(port, new FixedTimeProvider(BaseUtc));

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
        {
            return coordinator.RecoverPendingAsync(cts.Token);
        });

        Assert.Equal([firstJobId], port.ExpiredLeaseCalls);
    }

    [Fact]
    public async Task RecoverPendingAsync_stops_before_next_candidate_when_token_already_cancelled()
    {
        var firstJobId = Guid.NewGuid();
        var secondJobId = Guid.NewGuid();
        using var cts = new CancellationTokenSource();

        var port = new FakeJobRecoveryPort
        {
            Candidates =
            [
                new RecoveryCandidate(firstJobId, JobStatus.Running, null, Guid.NewGuid(), BaseUtc.AddSeconds(-10)),
                new RecoveryCandidate(secondJobId, JobStatus.Running, null, Guid.NewGuid(), BaseUtc.AddSeconds(-5))
            ],
            ExpiredLeaseHandler = (id, utcNow) =>
            {
                cts.Cancel();
                return Task.FromResult(new ExpiredLeaseReconciliationResult(ExpiredLeaseReconciliationOutcome.RetryScheduled, utcNow.AddSeconds(1), null));
            }
        };

        var coordinator = new JobRecoveryCoordinator(port, new FixedTimeProvider(BaseUtc));

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
        {
            return coordinator.RecoverPendingAsync(cts.Token);
        });

        Assert.Equal([firstJobId], port.ExpiredLeaseCalls);
    }

    [Fact]
    public async Task RecoverPendingAsync_defers_persistently_failing_head_batch_so_candidate_26_is_not_starved()
    {
        var clock = new AdvanceableTimeProvider(BaseUtc);
        var tracker = new JobRecoveryFailureTracker(TimeSpan.FromSeconds(30), maxTrackedEntries: 256);

        var failingIds = new List<Guid>(JobRecoveryCoordinator.DefaultBatchSize);
        var allCandidates = new List<RecoveryCandidate>(JobRecoveryCoordinator.DefaultBatchSize + 1);
        for (var i = 0; i < JobRecoveryCoordinator.DefaultBatchSize; i++)
        {
            var id = Guid.NewGuid();
            failingIds.Add(id);
            allCandidates.Add(new RecoveryCandidate(
                id,
                JobStatus.Running,
                null,
                Guid.NewGuid(),
                BaseUtc.AddMinutes(-10).AddSeconds(i)));
        }

        var healthyId = Guid.NewGuid();
        allCandidates.Add(new RecoveryCandidate(
            healthyId,
            JobStatus.Running,
            null,
            Guid.NewGuid(),
            BaseUtc.AddMinutes(-1)));

        var failingSet = failingIds.ToHashSet();
        var port = new FakeJobRecoveryPort
        {
            FindHandler = (utcNow, maxCount) =>
            {
                return Task.FromResult<IReadOnlyList<RecoveryCandidate>>(allCandidates.Take(maxCount).ToArray());
            },
            ExpiredLeaseHandler = (id, utcNow) =>
            {
                if (failingSet.Contains(id))
                {
                    throw new InvalidOperationException("Persistent failure.");
                }

                allCandidates.RemoveAll(candidate => candidate.JobId == id);
                return Task.FromResult(new ExpiredLeaseReconciliationResult(
                    ExpiredLeaseReconciliationOutcome.RetryScheduled,
                    utcNow.AddSeconds(1),
                    null));
            }
        };

        var coordinator = new JobRecoveryCoordinator(port, clock, tracker);

        // Pass 1: oldest 25 candidates fail and enter cooldown deferral.
        var pass1 = await coordinator.RecoverPendingAsync();
        Assert.Equal(25, port.LastMaxCount);
        Assert.Equal(25, pass1.CandidatesFound);
        Assert.Equal(25, pass1.Failures.Count);
        Assert.Equal(0, pass1.RetryScheduledCount);

        // Pass 2 (within 30s cooldown): query widens past deferred 25, skips them, and recovers #26.
        clock.Advance(TimeSpan.FromSeconds(5));
        port.ExpiredLeaseCalls.Clear();
        var pass2 = await coordinator.RecoverPendingAsync();
        Assert.Equal(50, port.LastMaxCount);
        Assert.Equal(26, pass2.CandidatesFound);
        Assert.Equal(25, pass2.SkippedCount);
        Assert.Equal(1, pass2.RetryScheduledCount);
        Assert.Empty(pass2.Failures);
        Assert.Equal([healthyId], port.ExpiredLeaseCalls);

        // Pass 3 (after cooldown expires): deferred candidates are retried again.
        clock.Advance(TimeSpan.FromSeconds(25));
        port.ExpiredLeaseCalls.Clear();
        var pass3 = await coordinator.RecoverPendingAsync();
        Assert.Equal(25, port.LastMaxCount);
        Assert.Equal(25, pass3.CandidatesFound);
        Assert.Equal(25, pass3.Failures.Count);
        Assert.Equal(25, port.ExpiredLeaseCalls.Count);
    }

    [Fact]
    public void FailureTracker_bounds_entries_by_evicting_earliest_expiring()
    {
        var tracker = new JobRecoveryFailureTracker(TimeSpan.FromSeconds(30), maxTrackedEntries: 2);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var third = Guid.NewGuid();

        tracker.RecordFailure(first, BaseUtc);
        tracker.RecordFailure(second, BaseUtc.AddSeconds(10));
        tracker.RecordFailure(third, BaseUtc.AddSeconds(20));

        Assert.False(tracker.IsDeferred(first, BaseUtc.AddSeconds(20)));
        Assert.True(tracker.IsDeferred(second, BaseUtc.AddSeconds(20)));
        Assert.True(tracker.IsDeferred(third, BaseUtc.AddSeconds(20)));
        Assert.Equal(2, tracker.PruneAndCountActive(BaseUtc.AddSeconds(20)));
    }

    private sealed class FakeJobRecoveryPort : IJobRecoveryPort
    {
        public IReadOnlyList<RecoveryCandidate> Candidates { get; set; } = [];

        public Func<DateTime, int, Task<IReadOnlyList<RecoveryCandidate>>>? FindHandler { get; set; }

        public Func<Guid, DateTime, Task<LeaseFreeFinalizationResult>>? LeaseFreeHandler { get; set; }

        public Func<Guid, DateTime, Task<ExpiredLeaseReconciliationResult>>? ExpiredLeaseHandler { get; set; }

        public int LastMaxCount { get; private set; }

        public DateTime LastFindUtcNow { get; private set; }

        public List<Guid> LeaseFreeCalls { get; } = [];

        public List<Guid> ExpiredLeaseCalls { get; } = [];

        public Task<IReadOnlyList<RecoveryCandidate>> FindJobsRequiringRecoveryAsync(
            DateTime utcNow,
            int maxCount,
            CancellationToken cancellationToken = default)
        {
            LastFindUtcNow = utcNow;
            LastMaxCount = maxCount;
            if (FindHandler is not null)
            {
                return FindHandler(utcNow, maxCount);
            }

            return Task.FromResult(Candidates);
        }

        public Task<LeaseFreeFinalizationResult> TryFinalizeLeaseFreeInterruptionAsync(
            Guid jobId,
            DateTime utcNow,
            CancellationToken cancellationToken = default)
        {
            LeaseFreeCalls.Add(jobId);
            if (LeaseFreeHandler is null)
            {
                return Task.FromResult(new LeaseFreeFinalizationResult(LeaseFreeFinalizationOutcome.NoPendingInterruption, null));
            }

            return LeaseFreeHandler(jobId, utcNow);
        }

        public Task<ExpiredLeaseReconciliationResult> ReconcileExpiredLeaseAsync(
            Guid jobId,
            DateTime utcNow,
            CancellationToken cancellationToken = default)
        {
            ExpiredLeaseCalls.Add(jobId);
            if (ExpiredLeaseHandler is null)
            {
                return Task.FromResult(new ExpiredLeaseReconciliationResult(ExpiredLeaseReconciliationOutcome.NoActiveAttempt, null, null));
            }

            return ExpiredLeaseHandler(jobId, utcNow);
        }
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _utcNow;

        public FixedTimeProvider(DateTime utcNow)
        {
            _utcNow = new DateTimeOffset(utcNow, TimeSpan.Zero);
        }

        public override DateTimeOffset GetUtcNow()
        {
            return _utcNow;
        }
    }

    private sealed class AdvanceableTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public AdvanceableTimeProvider(DateTime utcNow)
        {
            _utcNow = new DateTimeOffset(utcNow, TimeSpan.Zero);
        }

        public void Advance(TimeSpan delta)
        {
            _utcNow = _utcNow.Add(delta);
        }

        public override DateTimeOffset GetUtcNow()
        {
            return _utcNow;
        }
    }
}
