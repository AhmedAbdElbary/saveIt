using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.IntegrationTests.Fixtures;
using CuttingOptimizer.Persistence.Jobs;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CuttingOptimizer.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class PostgreSqlJobExecutionLeaseTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(15);

    private readonly PostgreSqlContainerFixture _fixture;

    public PostgreSqlJobExecutionLeaseTests(PostgreSqlContainerFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Concurrent_claimers_on_single_queued_job_yield_exactly_one_unstarted_claim()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var clock = new ControlledTimeProvider(new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero));
        var t0 = clock.GetUtcNow().UtcDateTime;
        var seed = PersistedJobSeedBuilder.CreateQueuedJob(t0);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(ctx);
        }

        const int workerCount = 4;
        var barrier = new DeterministicCheckpointBarrier(workerCount);
        var tClaim = clock.Advance(TimeSpan.FromSeconds(2)).UtcDateTime;
        var attemptIds = Enumerable.Range(0, workerCount).Select(static _ => Guid.NewGuid()).ToArray();
        var port = new PostgreSqlJobExecutionLeasePort(db.DataSource, clock);

        var results = await Task.WhenAll(attemptIds.Select(async attemptId =>
        {
            await barrier.SignalAndWaitAsync(WaitTimeout);
            return await port.TryClaimNextAsync(new ClaimAttemptCommand(attemptId, tClaim));
        }));

        var winners = results.Where(static result => result.IsClaimed).ToArray();
        Assert.Single(winners);
        Assert.Equal(workerCount - 1, results.Count(static result => !result.IsClaimed));

        var lease = winners[0].Lease!;
        Assert.Equal(seed.Job.JobId, lease.JobId);
        Assert.Contains(lease.AttemptId, attemptIds);
        Assert.Equal(1, lease.AttemptNumber);
        Assert.Equal(1L, lease.FenceToken);
        Assert.Equal(tClaim.Add(JobExecutionPolicy.LeaseDuration), lease.LeaseExpiresAtUtc);
        Assert.Equal(DateTimeKind.Utc, lease.LeaseExpiresAtUtc.Kind);
        Assert.False(lease.IsUsageEligible);
        Assert.Equal(seed.Job.Material, lease.Problem.Material);
        Assert.Equal(seed.Job.Profile, lease.Problem.Profile);

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var job = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
        Assert.Equal(JobStatus.Queued, job.Status);
        Assert.Equal(lease.AttemptId, job.ActiveAttemptId);
        Assert.Equal(1L, job.FenceToken);
        Assert.Equal(1, job.AttemptCount);
        Assert.Equal(tClaim.Add(JobExecutionPolicy.LeaseDuration), job.LeaseExpiresAtUtc);
        Assert.Null(job.InitialStartCommittedAtUtc);
        Assert.Null(job.NextAttemptAtUtc);

        var attempts = await verifyCtx.JobAttempts.AsNoTracking().Where(a => a.JobId == seed.Job.JobId).ToListAsync();
        var attempt = Assert.Single(attempts);
        Assert.Equal(lease.AttemptId, attempt.AttemptId);
        Assert.Equal(AttemptStatus.Claimed, attempt.Status);
        Assert.Equal(SolverExecutionEvidence.NotStarted, attempt.ExecutionEvidence);
        Assert.Null(attempt.StartedAtUtc);
        Assert.Null(attempt.ClosedAtUtc);
        Assert.Null(attempt.ExecutionDurationTicks);
        Assert.Null(attempt.RawSolverTerminationReason);

        Assert.Equal(0, await verifyCtx.JobUsageRecords.CountAsync(u => u.JobId == seed.Job.JobId));
    }

    [Fact]
    public async Task TryClaimNextAsync_skips_locked_rows_and_concurrent_claimers_take_distinct_jobs()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 10, 10, 0, DateTimeKind.Utc);
        var jobA = PersistedJobSeedBuilder.CreateQueuedJob(t0);
        var jobB = PersistedJobSeedBuilder.CreateQueuedJob(t0.AddSeconds(1));
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await jobA.SaveAsync(ctx);
            await jobB.SaveAsync(ctx);
        }

        var port = new PostgreSqlJobExecutionLeasePort(db.DataSource);
        var tClaim = t0.AddSeconds(5);

        // Hold an uncommitted FOR UPDATE lock on jobA; SKIP LOCKED must immediately claim jobB.
        await using (var lockScope = await db.BeginTransactionScopeAsync())
        {
            await ExecAsync(lockScope.Connection, lockScope.Transaction, "SELECT job_id FROM public.jobs WHERE job_id = @id FOR UPDATE;", ("id", jobA.Job.JobId));

            var claimedWhileLocked = await port.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), tClaim));
            Assert.True(claimedWhileLocked.IsClaimed);
            Assert.Equal(jobB.Job.JobId, claimedWhileLocked.Lease!.JobId);

            // Only locked jobA remains; SKIP LOCKED must return un-claimed without blocking.
            var skippedResult = await port.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), tClaim));
            Assert.False(skippedResult.IsClaimed);

            await lockScope.RollbackAsync();
        }

        // Release lock on jobA and verify it is now claimable.
        var afterUnlock = await port.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), tClaim));
        Assert.True(afterUnlock.IsClaimed);
        Assert.Equal(jobA.Job.JobId, afterUnlock.Lease!.JobId);
    }

    [Fact]
    public async Task TryClaimNextAsync_honors_ready_time_ordering_backoff_max_attempts_and_interruptions()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 10, 20, 0, DateTimeKind.Utc);
        var retryStarted = PersistedJobSeedBuilder.CreateRetryPendingJob(t0, priorAttemptStarted: true);
        // retryStarted has created=t0, attempt1 closed at t0+3s, next_attempt_at_utc = t0+4s.
        var newerFreshJob = PersistedJobSeedBuilder.CreateQueuedJob(t0.AddSeconds(10));
        var interruptedJob = PersistedJobSeedBuilder.CreateQueuedJob(t0.AddSeconds(-10));
        var interruptedRetry = PersistedJobSeedBuilder.CreateRetryPendingJob(t0.AddSeconds(-20), priorAttemptStarted: true);
        var cancelledJob = PersistedJobSeedBuilder.CreateCancelledJob(t0.AddSeconds(-30), started: false, retainPlan: false);
        var maxAttemptsJob = PersistedJobSeedBuilder.CreateQueuedJob(t0.AddSeconds(-40));

        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await retryStarted.SaveAsync(ctx);
            await newerFreshJob.SaveAsync(ctx);
            await interruptedJob.SaveAsync(ctx);
            await interruptedRetry.SaveAsync(ctx);
            await cancelledJob.SaveAsync(ctx);
            await maxAttemptsJob.SaveAsync(ctx);
        }

        // Mark pending interruptions and attempt exhaustion directly in Postgres.
        await using (var conn = await db.OpenConnectionAsync())
        {
            await ExecAsync(
                conn,
                null,
                "UPDATE public.jobs SET pending_interruption_kind = 'Cancellation', pending_interruption_at_utc = @at WHERE job_id IN (@id1, @id2);",
                ("at", t0.AddSeconds(3)),
                ("id1", interruptedJob.Job.JobId),
                ("id2", interruptedRetry.Job.JobId));
            await ExecAsync(
                conn,
                null,
                "UPDATE public.jobs SET attempt_count = @maxAttempts WHERE job_id = @id;",
                ("maxAttempts", JobExecutionPolicy.MaxAttempts),
                ("id", maxAttemptsJob.Job.JobId));
        }

        var port = new PostgreSqlJobExecutionLeasePort(db.DataSource);

        // Push newerFreshJob's ready time past retryStarted's due time so backoff blocking is asserted before newerFreshJob becomes eligible.
        await using (var conn = await db.OpenConnectionAsync())
        {
            await ExecAsync(
                conn,
                null,
                "UPDATE public.jobs SET next_attempt_at_utc = @due WHERE job_id = @id;",
                ("due", t0.AddSeconds(10)),
                ("id", newerFreshJob.Job.JobId));
        }

        var beforeBackoff = await port.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), t0.AddSeconds(3)));
        Assert.False(beforeBackoff.IsClaimed);

        // At exact retry backoff boundary (t0 + 4s), retryStarted (ready at t0+4s) claims BEFORE newerFreshJob (ready at t0+10s).
        var claimedRetry = await port.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), t0.AddSeconds(4)));
        Assert.True(claimedRetry.IsClaimed);
        Assert.Equal(retryStarted.Job.JobId, claimedRetry.Lease!.JobId);
        Assert.Equal(2, claimedRetry.Lease.AttemptNumber);
        Assert.True(claimedRetry.Lease.FenceToken > retryStarted.Job.FenceToken);
        Assert.True(claimedRetry.Lease.IsUsageEligible);

        // At t0 + 10s, newerFreshJob claims next.
        var claimedFresh = await port.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), t0.AddSeconds(10)));
        Assert.True(claimedFresh.IsClaimed);
        Assert.Equal(newerFreshJob.Job.JobId, claimedFresh.Lease!.JobId);
        Assert.False(claimedFresh.Lease.IsUsageEligible);

        // Interrupted, cancelled, and exhausted jobs remain unclaimable.
        var noneLeft = await port.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), t0.AddSeconds(100)));
        Assert.False(noneLeft.IsClaimed);
    }

    [Fact]
    public async Task TryClaimNextAsync_orders_simultaneously_due_jobs_by_ready_time_then_created_at_then_job_id()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 10, 25, 0, DateTimeKind.Utc);
        var tieLowerId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var tieHigherId = Guid.Parse("00000000-0000-0000-0000-000000000002");

        // All 7 jobs are simultaneously due at tClaim = t0 + 30s.
        var retryCreatedFirstDueLatest = PersistedJobSeedBuilder.CreateRetryPendingJob(t0, priorAttemptStarted: false);
        var retryCreatedSecondDueEarliest = PersistedJobSeedBuilder.CreateRetryPendingJob(t0.AddSeconds(5), priorAttemptStarted: false);
        var freshCreatedMiddle = PersistedJobSeedBuilder.CreateQueuedJob(t0.AddSeconds(15));
        var freshTieHigherId = PersistedJobSeedBuilder.CreateQueuedJob(t0.AddSeconds(16), jobId: tieHigherId);
        var freshTieLowerId = PersistedJobSeedBuilder.CreateQueuedJob(t0.AddSeconds(16), jobId: tieLowerId);
        var retryTieCreatedLater = PersistedJobSeedBuilder.CreateRetryPendingJob(t0.AddSeconds(14), priorAttemptStarted: false);
        var retryTieCreatedEarlier = PersistedJobSeedBuilder.CreateRetryPendingJob(t0.AddSeconds(12), priorAttemptStarted: false);

        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await retryCreatedFirstDueLatest.SaveAsync(ctx);
            await retryCreatedSecondDueEarliest.SaveAsync(ctx);
            await freshCreatedMiddle.SaveAsync(ctx);
            await freshTieHigherId.SaveAsync(ctx);
            await freshTieLowerId.SaveAsync(ctx);
            await retryTieCreatedLater.SaveAsync(ctx);
            await retryTieCreatedEarlier.SaveAsync(ctx);
        }

        // Set explicit retry ready times so ready-time order diverges from creation order and ties occur.
        await using (var conn = await db.OpenConnectionAsync())
        {
            await ExecAsync(conn, null, "UPDATE public.jobs SET next_attempt_at_utc = @due WHERE job_id = @id;", ("due", t0.AddSeconds(20)), ("id", retryCreatedFirstDueLatest.Job.JobId));
            await ExecAsync(conn, null, "UPDATE public.jobs SET next_attempt_at_utc = @due WHERE job_id = @id;", ("due", t0.AddSeconds(10)), ("id", retryCreatedSecondDueEarliest.Job.JobId));
            await ExecAsync(conn, null, "UPDATE public.jobs SET next_attempt_at_utc = @due WHERE job_id = @id;", ("due", t0.AddSeconds(18)), ("id", retryTieCreatedLater.Job.JobId));
            await ExecAsync(conn, null, "UPDATE public.jobs SET next_attempt_at_utc = @due WHERE job_id = @id;", ("due", t0.AddSeconds(18)), ("id", retryTieCreatedEarlier.Job.JobId));
        }

        Guid[] expectedOrder =
        [
            retryCreatedSecondDueEarliest.Job.JobId, // ready t0+10s (created t0+5s)
            freshCreatedMiddle.Job.JobId,            // ready t0+15s (created t0+15s)
            tieLowerId,                              // ready t0+16s, created t0+16s, lower job_id
            tieHigherId,                             // ready t0+16s, created t0+16s, higher job_id
            retryTieCreatedEarlier.Job.JobId,        // ready t0+18s, created t0+12s
            retryTieCreatedLater.Job.JobId,          // ready t0+18s, created t0+14s
            retryCreatedFirstDueLatest.Job.JobId     // ready t0+20s (created t0+0s)
        ];

        var port = new PostgreSqlJobExecutionLeasePort(db.DataSource);
        var tClaim = t0.AddSeconds(30);
        var actualOrder = new List<Guid>(expectedOrder.Length);

        for (var i = 0; i < expectedOrder.Length; i++)
        {
            var claimed = await port.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), tClaim));
            Assert.True(claimed.IsClaimed);
            actualOrder.Add(claimed.Lease!.JobId);
        }

        Assert.Equal(expectedOrder, actualOrder);
        Assert.False((await port.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), tClaim))).IsClaimed);
    }

    [Fact]
    public async Task RenewLeaseAsync_rejects_lease_that_expires_during_row_lock_wait()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 10, 45, 0, DateTimeKind.Utc);
        var attemptId = Guid.NewGuid();
        var seed = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(t0, attemptId: attemptId);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(ctx);
        }

        // Claim happened at t0+1s, so lease expires at t0+31s. Start renewal request at second 29 (t0+30s).
        var leaseExpiry = seed.Job.LeaseExpiresAtUtc!.Value;
        var clock = new ControlledTimeProvider(new DateTimeOffset(leaseExpiry.AddSeconds(-1), TimeSpan.Zero));
        var port = new PostgreSqlJobExecutionLeasePort(db.DataSource, clock);

        await using var lockScope = await db.BeginTransactionScopeAsync();
        await ExecAsync(
            lockScope.Connection,
            lockScope.Transaction,
            "SELECT job_id FROM public.jobs WHERE job_id = @id FOR UPDATE;",
            ("id", seed.Job.JobId));

        var renewTask = port.RenewLeaseAsync(
            new RenewLeaseCommand(seed.Job.JobId, attemptId, seed.Job.FenceToken, clock.GetUtcNow().UtcDateTime));
        await WaitForLockWaitAsync(db, "FROM public.jobs", "transactionid");
        Assert.False(renewTask.IsCompleted);

        // Advance clock 2s across expiry while blocked on the row lock (effectiveUtcNow = leaseExpiry + 1s).
        clock.Advance(TimeSpan.FromSeconds(2));
        await lockScope.RollbackAsync();

        var result = await renewTask.WaitAsync(WaitTimeout);
        Assert.Equal(LeaseRenewalOutcome.FenceMismatchOrNotFound, result.Outcome);
        Assert.Null(result.LeaseExpiresAtUtc);

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var job = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
        Assert.Equal(leaseExpiry, job.LeaseExpiresAtUtc);
    }

    [Fact]
    public async Task CommitComputationStartAsync_rejects_lease_that_expires_during_job_or_attempt_row_lock_wait()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 10, 48, 0, DateTimeKind.Utc);
        var attemptId1 = Guid.NewGuid();
        var seed1 = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(t0, attemptId: attemptId1);
        var attemptId2 = Guid.NewGuid();
        var seed2 = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(t0, attemptId: attemptId2);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed1.SaveAsync(ctx);
            await seed2.SaveAsync(ctx);
        }

        // Case 1: wait on public.jobs row lock crosses lease expiry.
        var expiry1 = seed1.Job.LeaseExpiresAtUtc!.Value;
        var clock1 = new ControlledTimeProvider(new DateTimeOffset(expiry1.AddSeconds(-1), TimeSpan.Zero));
        var port1 = new PostgreSqlJobExecutionLeasePort(db.DataSource, clock1);

        await using (var jobLockScope = await db.BeginTransactionScopeAsync())
        {
            await ExecAsync(
                jobLockScope.Connection,
                jobLockScope.Transaction,
                "SELECT job_id FROM public.jobs WHERE job_id = @id FOR UPDATE;",
                ("id", seed1.Job.JobId));

            var startTask1 = port1.CommitComputationStartAsync(
                new CommitStartCommand(seed1.Job.JobId, attemptId1, seed1.Job.FenceToken, "BoundedLocalSearch1D", "1.0.0", clock1.GetUtcNow().UtcDateTime));
            await WaitForLockWaitAsync(db, "FROM public.jobs", "transactionid");
            Assert.False(startTask1.IsCompleted);

            clock1.Advance(TimeSpan.FromSeconds(2));
            await jobLockScope.RollbackAsync();

            var result1 = await startTask1.WaitAsync(WaitTimeout);
            Assert.Equal(CommitStartOutcome.FenceOrLeaseInvalid, result1.Outcome);
            Assert.Null(result1.InitialStartCommittedAtUtc);
        }

        // Case 2: wait on public.job_attempts row lock crosses lease expiry after public.jobs lock is already acquired.
        var expiry2 = seed2.Job.LeaseExpiresAtUtc!.Value;
        var clock2 = new ControlledTimeProvider(new DateTimeOffset(expiry2.AddSeconds(-1), TimeSpan.Zero));
        var port2 = new PostgreSqlJobExecutionLeasePort(db.DataSource, clock2);

        await using (var attemptLockScope = await db.BeginTransactionScopeAsync())
        {
            await ExecAsync(
                attemptLockScope.Connection,
                attemptLockScope.Transaction,
                "SELECT attempt_id FROM public.job_attempts WHERE job_id = @jobId AND attempt_id = @attemptId FOR UPDATE;",
                ("jobId", seed2.Job.JobId),
                ("attemptId", attemptId2));

            var startTask2 = port2.CommitComputationStartAsync(
                new CommitStartCommand(seed2.Job.JobId, attemptId2, seed2.Job.FenceToken, "BoundedLocalSearch1D", "1.0.0", clock2.GetUtcNow().UtcDateTime));
            await WaitForLockWaitAsync(db, "FROM public.job_attempts", "transactionid");
            Assert.False(startTask2.IsCompleted);

            clock2.Advance(TimeSpan.FromSeconds(2));
            await attemptLockScope.RollbackAsync();

            var result2 = await startTask2.WaitAsync(WaitTimeout);
            Assert.Equal(CommitStartOutcome.FenceOrLeaseInvalid, result2.Outcome);
            Assert.Null(result2.InitialStartCommittedAtUtc);
        }

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        foreach (var (jobId, attemptId) in new[] { (seed1.Job.JobId, attemptId1), (seed2.Job.JobId, attemptId2) })
        {
            var job = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == jobId);
            Assert.Equal(JobStatus.Queued, job.Status);
            Assert.Null(job.InitialStartCommittedAtUtc);

            var attempt = await verifyCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == jobId && a.AttemptId == attemptId);
            Assert.Equal(AttemptStatus.Claimed, attempt.Status);
            Assert.Equal(SolverExecutionEvidence.NotStarted, attempt.ExecutionEvidence);
            Assert.Null(attempt.StartedAtUtc);

            Assert.Equal(0, await verifyCtx.JobUsageRecords.CountAsync(u => u.JobId == jobId));
        }
    }

    [Fact]
    public async Task CommitComputationStartAsync_rolls_back_retry_when_lease_expires_during_usage_row_lock_wait()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 10, 49, 0, DateTimeKind.Utc);
        var firstAttemptId = Guid.NewGuid();
        var retrySeed = PersistedJobSeedBuilder.CreateRetryPendingJob(t0, priorAttemptStarted: true, attemptId: firstAttemptId);
        var originalStartUtc = retrySeed.Job.InitialStartCommittedAtUtc!.Value;
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await retrySeed.SaveAsync(ctx);
        }

        var claimClock = new ControlledTimeProvider(new DateTimeOffset(t0.AddSeconds(10), TimeSpan.Zero));
        var claimPort = new PostgreSqlJobExecutionLeasePort(db.DataSource, claimClock);
        var secondAttemptId = Guid.NewGuid();
        var claim = await claimPort.TryClaimNextAsync(new ClaimAttemptCommand(secondAttemptId, claimClock.GetUtcNow().UtcDateTime));
        Assert.True(claim.IsClaimed);

        var expiry = claim.Lease!.LeaseExpiresAtUtc;
        var startClock = new ControlledTimeProvider(new DateTimeOffset(expiry.AddSeconds(-1), TimeSpan.Zero));
        var startPort = new PostgreSqlJobExecutionLeasePort(db.DataSource, startClock);

        await using (var usageLockScope = await db.BeginTransactionScopeAsync())
        {
            await ExecAsync(
                usageLockScope.Connection,
                usageLockScope.Transaction,
                "SELECT job_id FROM public.job_usage_records WHERE job_id = @jobId FOR UPDATE;",
                ("jobId", retrySeed.Job.JobId));

            var startTask = startPort.CommitComputationStartAsync(
                new CommitStartCommand(
                    retrySeed.Job.JobId,
                    secondAttemptId,
                    claim.Lease.FenceToken,
                    "BoundedLocalSearch1D",
                    "2.0.0",
                    startClock.GetUtcNow().UtcDateTime));

            await WaitForLockWaitAsync(db, "UPDATE public.job_usage_records", "transactionid");
            Assert.False(startTask.IsCompleted);

            startClock.Advance(TimeSpan.FromSeconds(2));
            await usageLockScope.RollbackAsync();

            var result = await startTask.WaitAsync(WaitTimeout);
            Assert.Equal(CommitStartOutcome.FenceOrLeaseInvalid, result.Outcome);
            Assert.Equal(originalStartUtc, result.InitialStartCommittedAtUtc);
            Assert.Null(result.BlockingInterruption);
        }

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var job = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == retrySeed.Job.JobId);
        Assert.Equal(JobStatus.Queued, job.Status);
        Assert.Equal(originalStartUtc, job.InitialStartCommittedAtUtc);
        Assert.Equal(PersistedJobSeedBuilder.DefaultAlgorithmVersion, job.AlgorithmVersion);

        var attempt2 = await verifyCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == retrySeed.Job.JobId && a.AttemptId == secondAttemptId);
        Assert.Equal(AttemptStatus.Claimed, attempt2.Status);
        Assert.Equal(SolverExecutionEvidence.NotStarted, attempt2.ExecutionEvidence);
        Assert.Null(attempt2.StartedAtUtc);

        var usage = await verifyCtx.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == retrySeed.Job.JobId);
        Assert.Equal(firstAttemptId, usage.EligibilityAttemptId);
        Assert.Equal(originalStartUtc, usage.EligibleRecordedAtUtc);
        Assert.Equal(JobStatus.Queued, usage.Status);
        Assert.Equal(PersistedJobSeedBuilder.DefaultAlgorithmVersion, usage.AlgorithmVersion);
    }

    [Fact]
    public async Task Duplicate_attempt_id_on_same_job_fails_with_23505_and_rolls_back_while_cross_job_reuse_succeeds_ta039()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 10, 30, 0, DateTimeKind.Utc);
        var reusedAttemptId = Guid.NewGuid();
        var retryJob = PersistedJobSeedBuilder.CreateRetryPendingJob(t0, priorAttemptStarted: false, attemptId: reusedAttemptId);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await retryJob.SaveAsync(ctx);
        }

        var port = new PostgreSqlJobExecutionLeasePort(db.DataSource);
        var tRetry = t0.AddSeconds(10);

        var ex = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await port.TryClaimNextAsync(new ClaimAttemptCommand(reusedAttemptId, tRetry));
        });
        Assert.Equal(PostgresErrorCodes.UniqueViolation, ex.SqlState);
        Assert.Equal("pk_job_attempts", ex.ConstraintName);

        // State, history, attempt count, fence token, lease, retry schedule, and eligibility remain untouched.
        await using (var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var job = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == retryJob.Job.JobId);
            Assert.Equal(JobStatus.Queued, job.Status);
            Assert.Null(job.ActiveAttemptId);
            Assert.Null(job.LeaseExpiresAtUtc);
            Assert.Equal(retryJob.Job.FenceToken, job.FenceToken);
            Assert.Equal(retryJob.Job.AttemptCount, job.AttemptCount);
            Assert.Equal(retryJob.Job.NextAttemptAtUtc, job.NextAttemptAtUtc);
            Assert.Null(job.InitialStartCommittedAtUtc);
            Assert.Equal(1, await verifyCtx.JobAttempts.CountAsync(a => a.JobId == retryJob.Job.JobId));
        }

        // Reusing the exact same AttemptId on a DIFFERENT logical job is allowed per TA-039.
        var otherJob = PersistedJobSeedBuilder.CreateQueuedJob(t0.AddSeconds(1));
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await otherJob.SaveAsync(ctx);
        }

        await using (var conn = await db.OpenConnectionAsync())
        {
            await ExecAsync(
                conn,
                null,
                "UPDATE public.jobs SET next_attempt_at_utc = @later WHERE job_id = @id;",
                ("later", tRetry.AddSeconds(30)),
                ("id", retryJob.Job.JobId));
        }

        var crossJobClaim = await port.TryClaimNextAsync(new ClaimAttemptCommand(reusedAttemptId, tRetry));
        Assert.True(crossJobClaim.IsClaimed);
        Assert.Equal(otherJob.Job.JobId, crossJobClaim.Lease!.JobId);
        Assert.Equal(reusedAttemptId, crossJobClaim.Lease.AttemptId);
    }

    [Fact]
    public async Task RenewLeaseAsync_extends_live_lease_surfaces_interruption_and_rejects_boundary_stale_and_terminal()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 10, 40, 0, DateTimeKind.Utc);
        var attemptId = Guid.NewGuid();
        var claimed = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(t0, attemptId: attemptId);
        var terminal = PersistedJobSeedBuilder.CreateSucceededJob(t0);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await claimed.SaveAsync(ctx);
            await terminal.SaveAsync(ctx);
        }

        var port = new PostgreSqlJobExecutionLeasePort(db.DataSource, new ControlledTimeProvider(new DateTimeOffset(t0, TimeSpan.Zero)));
        var claimTime = claimed.Job.LeaseExpiresAtUtc!.Value.Subtract(JobExecutionPolicy.LeaseDuration);

        // Renew at +5s extends expiry to +35s with unchanged fence.
        var tRenew = claimTime.AddSeconds(5);
        var renewed = await port.RenewLeaseAsync(new RenewLeaseCommand(claimed.Job.JobId, attemptId, claimed.Job.FenceToken, tRenew));
        Assert.Equal(LeaseRenewalOutcome.Renewed, renewed.Outcome);
        Assert.Equal(tRenew.Add(JobExecutionPolicy.LeaseDuration), renewed.LeaseExpiresAtUtc);
        Assert.Null(renewed.PendingInterruption);

        // Fence <= 0, wrong attempt, stale fence, and unknown job are rejected without mutation.
        Assert.Equal(
            LeaseRenewalOutcome.FenceMismatchOrNotFound,
            (await port.RenewLeaseAsync(new RenewLeaseCommand(claimed.Job.JobId, attemptId, 0, tRenew.AddSeconds(1)))).Outcome);
        Assert.Equal(
            LeaseRenewalOutcome.FenceMismatchOrNotFound,
            (await port.RenewLeaseAsync(new RenewLeaseCommand(claimed.Job.JobId, Guid.NewGuid(), claimed.Job.FenceToken, tRenew.AddSeconds(1)))).Outcome);
        Assert.Equal(
            LeaseRenewalOutcome.FenceMismatchOrNotFound,
            (await port.RenewLeaseAsync(new RenewLeaseCommand(claimed.Job.JobId, attemptId, claimed.Job.FenceToken + 99, tRenew.AddSeconds(1)))).Outcome);
        Assert.Equal(
            LeaseRenewalOutcome.FenceMismatchOrNotFound,
            (await port.RenewLeaseAsync(new RenewLeaseCommand(Guid.NewGuid(), attemptId, claimed.Job.FenceToken, tRenew.AddSeconds(1)))).Outcome);

        // Pending interruption on a live lease still renews and surfaces the interruption.
        var tInterrupt = tRenew.AddSeconds(2);
        await using (var conn = await db.OpenConnectionAsync())
        {
            await ExecAsync(
                conn,
                null,
                "UPDATE public.jobs SET pending_interruption_kind = 'Cancellation', pending_interruption_at_utc = @at WHERE job_id = @id;",
                ("at", tInterrupt),
                ("id", claimed.Job.JobId));
        }

        var tRenewInterrupted = tInterrupt.AddSeconds(1);
        var renewedWithInterruption = await port.RenewLeaseAsync(
            new RenewLeaseCommand(claimed.Job.JobId, attemptId, claimed.Job.FenceToken, tRenewInterrupted));
        Assert.Equal(LeaseRenewalOutcome.Renewed, renewedWithInterruption.Outcome);
        Assert.Equal(tRenewInterrupted.Add(JobExecutionPolicy.LeaseDuration), renewedWithInterruption.LeaseExpiresAtUtc);
        Assert.NotNull(renewedWithInterruption.PendingInterruption);
        Assert.Equal(JobInterruptionKind.Cancellation, renewedWithInterruption.PendingInterruption!.Kind);
        Assert.Equal(tInterrupt, renewedWithInterruption.PendingInterruption.RecordedAtUtc);

        // Exact expiry boundary (utcNow == lease_expires_at_utc) must be rejected.
        var atExpiry = renewedWithInterruption.LeaseExpiresAtUtc!.Value;
        var expiredResult = await port.RenewLeaseAsync(new RenewLeaseCommand(claimed.Job.JobId, attemptId, claimed.Job.FenceToken, atExpiry));
        Assert.Equal(LeaseRenewalOutcome.FenceMismatchOrNotFound, expiredResult.Outcome);
        Assert.Null(expiredResult.LeaseExpiresAtUtc);
        Assert.NotNull(expiredResult.PendingInterruption);

        // Terminal job returns AlreadyTerminal.
        var terminalResult = await port.RenewLeaseAsync(new RenewLeaseCommand(terminal.Job.JobId, Guid.NewGuid(), 1, tRenew));
        Assert.Equal(LeaseRenewalOutcome.AlreadyTerminal, terminalResult.Outcome);
    }

    [Fact]
    public async Task Stale_owner_after_expiry_and_takeover_cannot_renew_or_commit_start()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 10, 50, 0, DateTimeKind.Utc);
        var oldAttemptId = Guid.NewGuid();
        var oldClaimed = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(t0, attemptId: oldAttemptId);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await oldClaimed.SaveAsync(ctx);
        }

        var port = new PostgreSqlJobExecutionLeasePort(db.DataSource);
        var oldLeaseExpiry = oldClaimed.Job.LeaseExpiresAtUtc!.Value;

        // Before takeover, expired fence cannot commit start at exact expiry boundary.
        var expiredStart = await port.CommitComputationStartAsync(
            new CommitStartCommand(oldClaimed.Job.JobId, oldAttemptId, oldClaimed.Job.FenceToken, "Algo", "1.0.0", oldLeaseExpiry));
        Assert.Equal(CommitStartOutcome.FenceOrLeaseInvalid, expiredStart.Outcome);
        Assert.Null(expiredStart.InitialStartCommittedAtUtc);

        // Simulate expired-lease reconciliation returning the job to Queued with incremented fence 2.
        await using (var conn = await db.OpenConnectionAsync())
        {
            await ExecAsync(
                conn,
                null,
                """
                UPDATE public.job_attempts
                SET status = 'InfrastructureInterrupted',
                    closed_at_utc = @closedAt,
                    failure_detail = 'Lease expired before start.'
                WHERE job_id = @jobId AND attempt_id = @attemptId;
                UPDATE public.jobs
                SET active_attempt_id = NULL,
                    lease_expires_at_utc = NULL,
                    fence_token = 2,
                    next_attempt_at_utc = @nextAt,
                    updated_at_utc = @closedAt
                WHERE job_id = @jobId;
                """,
                ("closedAt", oldLeaseExpiry.AddSeconds(1)),
                ("nextAt", oldLeaseExpiry.AddSeconds(2)),
                ("jobId", oldClaimed.Job.JobId),
                ("attemptId", oldAttemptId));
        }

        // New worker claims attempt 2 with fence 3.
        var newAttemptId = Guid.NewGuid();
        var tTakeover = oldLeaseExpiry.AddSeconds(3);
        var takeover = await port.TryClaimNextAsync(new ClaimAttemptCommand(newAttemptId, tTakeover));
        Assert.True(takeover.IsClaimed);
        Assert.Equal(2, takeover.Lease!.AttemptNumber);
        Assert.Equal(3L, takeover.Lease.FenceToken);

        // Old owner (attempt 1, fence 1) is rejected on both renewal and start.
        Assert.Equal(
            LeaseRenewalOutcome.FenceMismatchOrNotFound,
            (await port.RenewLeaseAsync(new RenewLeaseCommand(oldClaimed.Job.JobId, oldAttemptId, oldClaimed.Job.FenceToken, tTakeover))).Outcome);
        Assert.Equal(
            CommitStartOutcome.FenceOrLeaseInvalid,
            (await port.CommitComputationStartAsync(
                new CommitStartCommand(oldClaimed.Job.JobId, oldAttemptId, oldClaimed.Job.FenceToken, "Algo", "1.0.0", tTakeover))).Outcome);

        // Ownership stays with attempt 2 (fence 3) and zero usage records exist.
        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var job = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == oldClaimed.Job.JobId);
        Assert.Equal(JobStatus.Queued, job.Status);
        Assert.Equal(newAttemptId, job.ActiveAttemptId);
        Assert.Equal(3L, job.FenceToken);
        Assert.Equal(0, await verifyCtx.JobUsageRecords.CountAsync(u => u.JobId == oldClaimed.Job.JobId));
    }

    [Fact]
    public async Task Cancel_committed_first_blocks_start_on_independent_connection_with_zero_eligibility()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 11, 0, 0, DateTimeKind.Utc);
        var attemptId = Guid.NewGuid();
        var seed = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(t0, attemptId: attemptId);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(ctx);
        }

        var port = new PostgreSqlJobExecutionLeasePort(db.DataSource);
        var tCancel = t0.AddSeconds(5);
        var tStart = t0.AddSeconds(6);

        await using var cancelScope = await db.BeginTransactionScopeAsync();
        await ExecAsync(
            cancelScope.Connection,
            cancelScope.Transaction,
            """
            SELECT job_id FROM public.jobs WHERE job_id = @id FOR UPDATE;
            UPDATE public.jobs
            SET pending_interruption_kind = 'Cancellation',
                pending_interruption_at_utc = @at,
                updated_at_utc = @at
            WHERE job_id = @id;
            """,
            ("id", seed.Job.JobId),
            ("at", tCancel));

        // Independent connection attempts CommitComputationStartAsync and blocks on the jobs row lock.
        var startTask = port.CommitComputationStartAsync(
            new CommitStartCommand(seed.Job.JobId, attemptId, seed.Job.FenceToken, "BoundedLocalSearch1D", "1.0.0", tStart));

        await WaitForLockWaitAsync(db, "FROM public.jobs", "transactionid");
        Assert.False(startTask.IsCompleted);

        // Commit cancellation first; start must unblock and observe BlockedByInterruption.
        await cancelScope.CommitAsync();
        var startResult = await startTask.WaitAsync(WaitTimeout);

        Assert.Equal(CommitStartOutcome.BlockedByInterruption, startResult.Outcome);
        Assert.Null(startResult.InitialStartCommittedAtUtc);
        Assert.NotNull(startResult.BlockingInterruption);
        Assert.Equal(JobInterruptionKind.Cancellation, startResult.BlockingInterruption!.Kind);
        Assert.Equal(tCancel, startResult.BlockingInterruption.RecordedAtUtc);

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var job = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
        Assert.Equal(JobStatus.Queued, job.Status);
        Assert.Null(job.InitialStartCommittedAtUtc);
        Assert.Equal(JobInterruptionKind.Cancellation, job.PendingInterruptionKind);

        var attempt = await verifyCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == seed.Job.JobId && a.AttemptId == attemptId);
        Assert.Equal(AttemptStatus.Claimed, attempt.Status);
        Assert.Equal(SolverExecutionEvidence.NotStarted, attempt.ExecutionEvidence);
        Assert.Null(attempt.StartedAtUtc);
        Assert.Null(attempt.ExecutionDurationTicks);
        Assert.Equal(0, await verifyCtx.JobUsageRecords.CountAsync(u => u.JobId == seed.Job.JobId));
    }

    [Fact]
    public async Task Start_committed_first_preserves_single_eligibility_when_cancellation_follows()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 11, 10, 0, DateTimeKind.Utc);
        var attemptId = Guid.NewGuid();
        var seed = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(t0, attemptId: attemptId);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(ctx);
        }

        const long advisoryLockKey = 17_013_2026_11L;
        await using var coordinator = await db.OpenConnectionAsync();
        await ExecAsync(
            coordinator,
            null,
            $"""
            CREATE OR REPLACE FUNCTION public.test_pause_before_start_commit()
            RETURNS trigger AS $$
            BEGIN
                PERFORM pg_advisory_lock({advisoryLockKey});
                PERFORM pg_advisory_unlock({advisoryLockKey});
                RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;

            CREATE TRIGGER tr_test_pause_usage_insert
            AFTER INSERT ON public.job_usage_records
            FOR EACH ROW
            EXECUTE FUNCTION public.test_pause_before_start_commit();
            """);

        var lockHeld = false;
        try
        {
            await ExecAsync(coordinator, null, "SELECT pg_advisory_lock(@key);", ("key", advisoryLockKey));
            lockHeld = true;

            var port = new PostgreSqlJobExecutionLeasePort(db.DataSource, new ControlledTimeProvider(new DateTimeOffset(t0, TimeSpan.Zero)));
            var tStart = t0.AddSeconds(5);
            var tCancel = t0.AddSeconds(6);

            // Start runs all 3 writes and pauses in the AFTER INSERT trigger right before COMMIT.
            var startTask = port.CommitComputationStartAsync(
                new CommitStartCommand(seed.Job.JobId, attemptId, seed.Job.FenceToken, "BoundedLocalSearch1D", "1.0.0", tStart));
            await WaitForLockWaitAsync(db, "job_usage_records", "advisory");

            // Cancellation runs on an independent connection and blocks waiting on the jobs row lock.
            var cancelTask = Task.Run(async () =>
            {
                await using var cancelConn = await db.OpenConnectionAsync();
                await ExecAsync(
                    cancelConn,
                    null,
                    """
                    UPDATE public.jobs
                    SET pending_interruption_kind = 'Cancellation',
                        pending_interruption_at_utc = @at,
                        updated_at_utc = @at
                    WHERE job_id = @id;
                    """,
                    ("at", tCancel),
                    ("id", seed.Job.JobId));
            });

            await WaitForLockWaitAsync(db, "pending_interruption_kind", "transactionid");
            Assert.False(startTask.IsCompleted);
            Assert.False(cancelTask.IsCompleted);

            // Release the advisory lock so start commits FIRST, then cancel unblocks and commits.
            await ExecAsync(coordinator, null, "SELECT pg_advisory_unlock(@key);", ("key", advisoryLockKey));
            lockHeld = false;

            var startResult = await startTask.WaitAsync(WaitTimeout);
            await cancelTask.WaitAsync(WaitTimeout);

            Assert.Equal(CommitStartOutcome.Started, startResult.Outcome);
            Assert.Equal(tStart, startResult.InitialStartCommittedAtUtc);
            Assert.Null(startResult.BlockingInterruption);

            await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
            var job = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
            Assert.Equal(JobStatus.Running, job.Status);
            Assert.Equal(tStart, job.InitialStartCommittedAtUtc);
            Assert.Equal(JobInterruptionKind.Cancellation, job.PendingInterruptionKind);
            Assert.Equal(tCancel, job.PendingInterruptionAtUtc);

            var attempt = await verifyCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == seed.Job.JobId && a.AttemptId == attemptId);
            Assert.Equal(AttemptStatus.Running, attempt.Status);
            Assert.Equal(SolverExecutionEvidence.Unknown, attempt.ExecutionEvidence);
            Assert.Equal(tStart, attempt.StartedAtUtc);
            Assert.Null(attempt.ExecutionDurationTicks);

            var usageRecords = await verifyCtx.JobUsageRecords.AsNoTracking().Where(u => u.JobId == seed.Job.JobId).ToListAsync();
            var usage = Assert.Single(usageRecords);
            Assert.Equal(attemptId, usage.EligibilityAttemptId);
            Assert.Equal(tStart, usage.EligibleRecordedAtUtc);
            Assert.Equal(JobStatus.Running, usage.Status);
        }
        finally
        {
            if (lockHeld)
            {
                await ExecAsync(coordinator, null, "SELECT pg_advisory_unlock(@key);", ("key", advisoryLockKey));
            }

            await ExecAsync(
                coordinator,
                null,
                """
                DROP TRIGGER IF EXISTS tr_test_pause_usage_insert ON public.job_usage_records;
                DROP FUNCTION IF EXISTS public.test_pause_before_start_commit();
                """);
        }
    }

    [Fact]
    public async Task Retry_after_started_attempt_preserves_original_eligibility_and_single_usage_row()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 11, 20, 0, DateTimeKind.Utc);
        var firstAttemptId = Guid.NewGuid();
        var retrySeed = PersistedJobSeedBuilder.CreateRetryPendingJob(t0, priorAttemptStarted: true, attemptId: firstAttemptId);
        var originalStartUtc = retrySeed.Job.InitialStartCommittedAtUtc!.Value;
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await retrySeed.SaveAsync(ctx);
        }

        var port = new PostgreSqlJobExecutionLeasePort(db.DataSource, new ControlledTimeProvider(new DateTimeOffset(t0, TimeSpan.Zero)));
        var secondAttemptId = Guid.NewGuid();
        var tRetryClaim = t0.AddSeconds(10);
        var claim = await port.TryClaimNextAsync(new ClaimAttemptCommand(secondAttemptId, tRetryClaim));
        Assert.True(claim.IsClaimed);
        Assert.True(claim.Lease!.IsUsageEligible);
        Assert.Equal(2, claim.Lease.AttemptNumber);

        var tRetryStart = tRetryClaim.AddSeconds(1);
        var startResult = await port.CommitComputationStartAsync(
            new CommitStartCommand(retrySeed.Job.JobId, secondAttemptId, claim.Lease.FenceToken, "BoundedLocalSearch1D", "2.0.0", tRetryStart));
        Assert.Equal(CommitStartOutcome.Started, startResult.Outcome);
        Assert.Equal(originalStartUtc, startResult.InitialStartCommittedAtUtc);

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var job = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == retrySeed.Job.JobId);
        Assert.Equal(JobStatus.Running, job.Status);
        Assert.Equal(originalStartUtc, job.InitialStartCommittedAtUtc);
        Assert.Equal("2.0.0", job.AlgorithmVersion);

        var usageRecords = await verifyCtx.JobUsageRecords.AsNoTracking().Where(u => u.JobId == retrySeed.Job.JobId).ToListAsync();
        var usage = Assert.Single(usageRecords);
        Assert.Equal(firstAttemptId, usage.EligibilityAttemptId);
        Assert.Equal(originalStartUtc, usage.EligibleRecordedAtUtc);
        Assert.Equal(JobStatus.Running, usage.Status);
        Assert.Equal("BoundedLocalSearch1D", usage.AlgorithmName);
        Assert.Equal("2.0.0", usage.AlgorithmVersion);
        Assert.Equal(tRetryStart, usage.UpdatedAtUtc);

        var attempt2 = await verifyCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == retrySeed.Job.JobId && a.AttemptId == secondAttemptId);
        Assert.Equal(AttemptStatus.Running, attempt2.Status);
        Assert.Equal(SolverExecutionEvidence.Unknown, attempt2.ExecutionEvidence);
        Assert.Equal(tRetryStart, attempt2.StartedAtUtc);
        Assert.Null(attempt2.ExecutionDurationTicks);
    }

    [Fact]
    public async Task Retry_after_pre_start_crash_establishes_eligibility_on_first_committed_start()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 11, 25, 0, DateTimeKind.Utc);
        var seed = PersistedJobSeedBuilder.CreateRetryPendingJob(t0, priorAttemptStarted: false);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(ctx);
        }

        var port = new PostgreSqlJobExecutionLeasePort(db.DataSource, new ControlledTimeProvider(new DateTimeOffset(t0, TimeSpan.Zero)));
        var secondAttemptId = Guid.NewGuid();
        var tClaim = t0.AddSeconds(10);
        var claim = await port.TryClaimNextAsync(new ClaimAttemptCommand(secondAttemptId, tClaim));
        Assert.True(claim.IsClaimed);
        Assert.False(claim.Lease!.IsUsageEligible);
        Assert.Equal(2, claim.Lease.AttemptNumber);

        var tStart = tClaim.AddSeconds(1);
        var startResult = await port.CommitComputationStartAsync(
            new CommitStartCommand(seed.Job.JobId, secondAttemptId, claim.Lease.FenceToken, "BoundedLocalSearch1D", "1.0.0", tStart));
        Assert.Equal(CommitStartOutcome.Started, startResult.Outcome);
        Assert.Equal(tStart, startResult.InitialStartCommittedAtUtc);

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var usage = await verifyCtx.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == seed.Job.JobId);
        Assert.Equal(secondAttemptId, usage.EligibilityAttemptId);
        Assert.Equal(tStart, usage.EligibleRecordedAtUtc);
    }

    [Fact]
    public async Task Start_persistence_fault_on_initial_insert_rolls_back_atomically_and_returns_no_start_authorization()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 11, 30, 0, DateTimeKind.Utc);
        var attemptId = Guid.NewGuid();
        var seed = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(t0, attemptId: attemptId);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(ctx);
        }

        await using var conn = await db.OpenConnectionAsync();
        await ExecAsync(
            conn,
            null,
            """
            CREATE OR REPLACE FUNCTION public.test_fail_usage_insert()
            RETURNS trigger AS $$
            BEGIN
                RAISE EXCEPTION 'Simulated start usage persistence failure' USING ERRCODE = '40001';
            END;
            $$ LANGUAGE plpgsql;

            CREATE TRIGGER tr_test_fail_usage_insert
            BEFORE INSERT ON public.job_usage_records
            FOR EACH ROW
            EXECUTE FUNCTION public.test_fail_usage_insert();
            """);

        var port = new PostgreSqlJobExecutionLeasePort(db.DataSource, new ControlledTimeProvider(new DateTimeOffset(t0, TimeSpan.Zero)));
        var tStart = t0.AddSeconds(5);

        var ex = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await port.CommitComputationStartAsync(
                new CommitStartCommand(seed.Job.JobId, attemptId, seed.Job.FenceToken, "BoundedLocalSearch1D", "1.0.0", tStart));
        });
        Assert.Equal(PostgresErrorCodes.SerializationFailure, ex.SqlState);

        // Fresh context confirms zero partial writes occurred.
        await using (var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var job = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
            Assert.Equal(JobStatus.Queued, job.Status);
            Assert.Null(job.InitialStartCommittedAtUtc);
            Assert.Null(job.AlgorithmName);
            Assert.Null(job.AlgorithmVersion);

            var attempt = await verifyCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == seed.Job.JobId && a.AttemptId == attemptId);
            Assert.Equal(AttemptStatus.Claimed, attempt.Status);
            Assert.Equal(SolverExecutionEvidence.NotStarted, attempt.ExecutionEvidence);
            Assert.Null(attempt.StartedAtUtc);

            Assert.Equal(0, await verifyCtx.JobUsageRecords.CountAsync(u => u.JobId == seed.Job.JobId));
        }

        // Removing the fault allows a clean retry.
        await ExecAsync(
            conn,
            null,
            """
            DROP TRIGGER tr_test_fail_usage_insert ON public.job_usage_records;
            DROP FUNCTION public.test_fail_usage_insert();
            """);

        var retryResult = await port.CommitComputationStartAsync(
            new CommitStartCommand(seed.Job.JobId, attemptId, seed.Job.FenceToken, "BoundedLocalSearch1D", "1.0.0", tStart.AddSeconds(1)));
        Assert.Equal(CommitStartOutcome.Started, retryResult.Outcome);
        Assert.Equal(tStart.AddSeconds(1), retryResult.InitialStartCommittedAtUtc);
    }

    [Fact]
    public async Task Start_persistence_fault_on_retry_update_and_deferred_commit_roll_back_atomically()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 11, 40, 0, DateTimeKind.Utc);
        var firstAttemptId = Guid.NewGuid();
        var retrySeed = PersistedJobSeedBuilder.CreateRetryPendingJob(t0, priorAttemptStarted: true, attemptId: firstAttemptId);
        var originalStartUtc = retrySeed.Job.InitialStartCommittedAtUtc!.Value;
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await retrySeed.SaveAsync(ctx);
        }

        var port = new PostgreSqlJobExecutionLeasePort(db.DataSource);
        var secondAttemptId = Guid.NewGuid();
        var claim = await port.TryClaimNextAsync(new ClaimAttemptCommand(secondAttemptId, t0.AddSeconds(10)));
        Assert.True(claim.IsClaimed);

        await using var conn = await db.OpenConnectionAsync();
        await ExecAsync(
            conn,
            null,
            """
            CREATE OR REPLACE FUNCTION public.test_fail_usage_update()
            RETURNS trigger AS $$
            BEGIN
                RAISE EXCEPTION 'Simulated retry usage update failure' USING ERRCODE = '40001';
            END;
            $$ LANGUAGE plpgsql;

            CREATE TRIGGER tr_test_fail_usage_update
            BEFORE UPDATE ON public.job_usage_records
            FOR EACH ROW
            EXECUTE FUNCTION public.test_fail_usage_update();
            """);

        var updateEx = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await port.CommitComputationStartAsync(
                new CommitStartCommand(retrySeed.Job.JobId, secondAttemptId, claim.Lease!.FenceToken, "BoundedLocalSearch1D", "2.0.0", t0.AddSeconds(11)));
        });
        Assert.Equal(PostgresErrorCodes.SerializationFailure, updateEx.SqlState);

        await ExecAsync(
            conn,
            null,
            """
            DROP TRIGGER tr_test_fail_usage_update ON public.job_usage_records;
            DROP FUNCTION public.test_fail_usage_update();
            """);

        // Now install a DEFERRABLE INITIALLY DEFERRED constraint trigger that fails only at COMMIT.
        await ExecAsync(
            conn,
            null,
            """
            CREATE OR REPLACE FUNCTION public.test_fail_on_commit()
            RETURNS trigger AS $$
            BEGIN
                RAISE EXCEPTION 'Simulated deferred commit failure' USING ERRCODE = '40001';
            END;
            $$ LANGUAGE plpgsql;

            CREATE CONSTRAINT TRIGGER tr_test_fail_on_commit
            AFTER UPDATE ON public.job_usage_records
            DEFERRABLE INITIALLY DEFERRED
            FOR EACH ROW
            EXECUTE FUNCTION public.test_fail_on_commit();
            """);

        var commitEx = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await port.CommitComputationStartAsync(
                new CommitStartCommand(retrySeed.Job.JobId, secondAttemptId, claim.Lease!.FenceToken, "BoundedLocalSearch1D", "2.0.0", t0.AddSeconds(12)));
        });
        Assert.Equal(PostgresErrorCodes.SerializationFailure, commitEx.SqlState);

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var job = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == retrySeed.Job.JobId);
        Assert.Equal(JobStatus.Queued, job.Status);
        Assert.Equal(originalStartUtc, job.InitialStartCommittedAtUtc);

        var attempt2 = await verifyCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == retrySeed.Job.JobId && a.AttemptId == secondAttemptId);
        Assert.Equal(AttemptStatus.Claimed, attempt2.Status);
        Assert.Equal(SolverExecutionEvidence.NotStarted, attempt2.ExecutionEvidence);
        Assert.Null(attempt2.StartedAtUtc);

        var usage = await verifyCtx.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == retrySeed.Job.JobId);
        Assert.Equal(firstAttemptId, usage.EligibilityAttemptId);
        Assert.Equal(originalStartUtc, usage.EligibleRecordedAtUtc);
        Assert.Equal(JobStatus.Queued, usage.Status);
        Assert.Equal(PersistedJobSeedBuilder.DefaultAlgorithmVersion, usage.AlgorithmVersion);
    }

    [Fact]
    public async Task Nul_and_backslash_owner_and_algorithm_metadata_round_trip_without_double_encoding()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        const string owner = "owner\\unit\0alpha";
        const string algorithmName = "Algo\\Name\0vX";
        const string algorithmVersion = "1.0\\rev\0a";

        var t0 = new DateTime(2026, 12, 23, 11, 50, 0, DateTimeKind.Utc);
        var attemptId = Guid.NewGuid();
        var seed = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(t0, attemptId: attemptId, trustedOwner: owner);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(ctx);
        }

        var port = new PostgreSqlJobExecutionLeasePort(db.DataSource);
        var startResult = await port.CommitComputationStartAsync(
            new CommitStartCommand(seed.Job.JobId, attemptId, seed.Job.FenceToken, algorithmName, algorithmVersion, t0.AddSeconds(5)));
        Assert.Equal(CommitStartOutcome.Started, startResult.Outcome);

        // Reading back through EF Core exercises PostgresNulCodec.Decode exactly once.
        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var job = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
        var attempt = await verifyCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == seed.Job.JobId && a.AttemptId == attemptId);
        var usage = await verifyCtx.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == seed.Job.JobId);

        Assert.Equal(owner, job.TrustedOwner);
        Assert.Equal(owner, usage.TrustedOwner);
        Assert.Equal(algorithmName, job.AlgorithmName);
        Assert.Equal(algorithmVersion, job.AlgorithmVersion);
        Assert.Equal(algorithmName, attempt.AlgorithmName);
        Assert.Equal(algorithmVersion, attempt.AlgorithmVersion);
        Assert.Equal(algorithmName, usage.AlgorithmName);
        Assert.Equal(algorithmVersion, usage.AlgorithmVersion);
    }

    [Fact]
    public async Task Terminal_double_start_corrupt_snapshot_and_input_guards_behave_explicitly()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
        var cancelled = PersistedJobSeedBuilder.CreateCancelledJob(t0, started: false, retainPlan: false);
        var running = PersistedJobSeedBuilder.CreateRunningJob(t0);
        var corrupt = PersistedJobSeedBuilder.CreateQueuedJob(t0.AddSeconds(-5));

        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await cancelled.SaveAsync(ctx);
            await running.SaveAsync(ctx);
            await corrupt.SaveAsync(ctx);
        }

        var port = new PostgreSqlJobExecutionLeasePort(db.DataSource);

        // Input guards.
        Assert.Throws<ArgumentNullException>(() => new PostgreSqlJobExecutionLeasePort(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => port.TryClaimNextAsync(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => port.TryClaimNextAsync(new ClaimAttemptCommand(Guid.Empty, t0)));
        await Assert.ThrowsAsync<ArgumentException>(() => port.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), DateTime.SpecifyKind(t0, DateTimeKind.Local))));
        await Assert.ThrowsAsync<ArgumentNullException>(() => port.RenewLeaseAsync(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => port.RenewLeaseAsync(new RenewLeaseCommand(Guid.Empty, Guid.NewGuid(), 1, t0)));
        await Assert.ThrowsAsync<ArgumentException>(() => port.RenewLeaseAsync(new RenewLeaseCommand(Guid.NewGuid(), Guid.Empty, 1, t0)));
        await Assert.ThrowsAsync<ArgumentException>(() => port.RenewLeaseAsync(new RenewLeaseCommand(Guid.NewGuid(), Guid.NewGuid(), 1, DateTime.SpecifyKind(t0, DateTimeKind.Unspecified))));
        await Assert.ThrowsAsync<ArgumentNullException>(() => port.CommitComputationStartAsync(null!));

        // Terminal job returns AlreadyTerminal on start.
        var terminalStart = await port.CommitComputationStartAsync(
            new CommitStartCommand(cancelled.Job.JobId, Guid.NewGuid(), 1, "Algo", "1.0.0", t0.AddSeconds(5)));
        Assert.Equal(CommitStartOutcome.AlreadyTerminal, terminalStart.Outcome);

        // Already-running attempt cannot re-commit start or insert a duplicate usage record.
        var doubleStart = await port.CommitComputationStartAsync(
            new CommitStartCommand(running.Job.JobId, running.Job.ActiveAttemptId!.Value, running.Job.FenceToken, "Algo", "1.0.0", t0.AddSeconds(5)));
        Assert.Equal(CommitStartOutcome.FenceOrLeaseInvalid, doubleStart.Outcome);
        Assert.Equal(running.Job.InitialStartCommittedAtUtc, doubleStart.InitialStartCommittedAtUtc);

        // Corrupt snapshot rolls back TryClaimNextAsync cleanly before COMMIT.
        await using (var conn = await db.OpenConnectionAsync())
        {
            await ExecAsync(
                conn,
                null,
                "UPDATE public.jobs SET problem_snapshot_json = '{\"schemaVersion\": 99}'::jsonb WHERE job_id = @id;",
                ("id", corrupt.Job.JobId));
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => port.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), t0.AddSeconds(5))));

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var corruptJob = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == corrupt.Job.JobId);
        Assert.Equal(JobStatus.Queued, corruptJob.Status);
        Assert.Null(corruptJob.ActiveAttemptId);
        Assert.Equal(0, corruptJob.AttemptCount);
        Assert.Equal(0L, corruptJob.FenceToken);
        Assert.Equal(0, await verifyCtx.JobAttempts.CountAsync(a => a.JobId == corrupt.Job.JobId));
    }

    private static async Task WaitForLockWaitAsync(
        PostgresTestDatabase database,
        string queryFragment,
        string expectedWaitEvent)
    {
        var deadline = DateTime.UtcNow.Add(WaitTimeout);
        while (DateTime.UtcNow < deadline)
        {
            await using var conn = await database.OpenConnectionAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT EXISTS (
                    SELECT 1
                    FROM pg_stat_activity
                    WHERE datname = current_database()
                      AND pid <> pg_backend_pid()
                      AND state = 'active'
                      AND wait_event_type = 'Lock'
                      AND wait_event = @waitEvent
                      AND query ILIKE @pattern
                );
                """;
            cmd.Parameters.AddWithValue("waitEvent", expectedWaitEvent);
            cmd.Parameters.AddWithValue("pattern", $"%{queryFragment}%");

            var found = (bool)(await cmd.ExecuteScalarAsync() ?? false);
            if (found)
            {
                return;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException($"Timed out waiting for PostgreSQL backend lock wait '{expectedWaitEvent}' matching query '{queryFragment}'.");
    }

    private static async Task ExecAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }

        await cmd.ExecuteNonQueryAsync();
    }
}
