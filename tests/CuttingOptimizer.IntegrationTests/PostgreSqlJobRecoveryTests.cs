using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Application.Optimization;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.IntegrationTests.Fixtures;
using CuttingOptimizer.Persistence;
using CuttingOptimizer.Persistence.Jobs;
using CuttingOptimizer.Web.Workers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace CuttingOptimizer.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class PostgreSqlJobRecoveryTests
{
    private static readonly DateTime BaseUtc = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(15);

    private readonly PostgreSqlContainerFixture _fixture;

    public PostgreSqlJobRecoveryTests(PostgreSqlContainerFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public void Service_registration_wires_recovery_port_and_coordinator_with_scope_validation()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCuttingOptimizerPersistence("Host=127.0.0.1;Port=5432;Database=unused;Username=u;Password=p");
        services.AddDurableJobWorker();

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        using var scope = provider.CreateScope();
        Assert.IsType<PostgreSqlJobRecoveryPort>(scope.ServiceProvider.GetRequiredService<IJobRecoveryPort>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<JobRecoveryCoordinator>());
        Assert.Single(provider.GetServices<IHostedService>().OfType<DurableJobWorker>());
    }

    [Fact]
    public async Task FindJobsRequiringRecoveryAsync_returns_only_expired_and_lease_free_interrupted_jobs()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var expiredRunning = PersistedJobSeedBuilder.CreateRunningJob(BaseUtc.AddMinutes(-2));
        var expiredUnstarted = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(BaseUtc.AddMinutes(-2));
        var liveRunning = PersistedJobSeedBuilder.CreateRunningJob(BaseUtc.AddSeconds(-5));
        var normalQueued = PersistedJobSeedBuilder.CreateQueuedJob(BaseUtc.AddMinutes(-1));
        var retryPending = PersistedJobSeedBuilder.CreateRetryPendingJob(BaseUtc.AddMinutes(-1), priorAttemptStarted: true);
        var succeeded = PersistedJobSeedBuilder.CreateSucceededJob(BaseUtc.AddMinutes(-1));

        var leaseFreeCancel = PersistedJobSeedBuilder.CreateRetryPendingJob(BaseUtc.AddMinutes(-1), priorAttemptStarted: true);
        leaseFreeCancel.Job.PendingInterruptionKind = JobInterruptionKind.Cancellation;
        leaseFreeCancel.Job.PendingInterruptionAtUtc = BaseUtc.AddSeconds(-10);

        var liveWithCancel = PersistedJobSeedBuilder.CreateRunningJob(BaseUtc.AddSeconds(-5));
        liveWithCancel.Job.PendingInterruptionKind = JobInterruptionKind.Cancellation;
        liveWithCancel.Job.PendingInterruptionAtUtc = BaseUtc.AddSeconds(-1);

        var expiredWithTimeout = PersistedJobSeedBuilder.CreateRunningJob(BaseUtc.AddMinutes(-2));
        expiredWithTimeout.Job.PendingInterruptionKind = JobInterruptionKind.Timeout;
        expiredWithTimeout.Job.PendingInterruptionAtUtc = BaseUtc.AddMinutes(-1);

        await using (var dbContext = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await expiredRunning.SaveAsync(dbContext);
            await expiredUnstarted.SaveAsync(dbContext);
            await liveRunning.SaveAsync(dbContext);
            await normalQueued.SaveAsync(dbContext);
            await retryPending.SaveAsync(dbContext);
            await succeeded.SaveAsync(dbContext);
            await leaseFreeCancel.SaveAsync(dbContext);
            await liveWithCancel.SaveAsync(dbContext);
            await expiredWithTimeout.SaveAsync(dbContext);
        }

        await using var dataSource = NpgsqlDataSource.Create(db.ConnectionString);
        var recoveryPort = new PostgreSqlJobRecoveryPort(dataSource, new ControlledTimeProvider(BaseUtc));

        var candidates = await recoveryPort.FindJobsRequiringRecoveryAsync(BaseUtc, maxCount: 25);
        var foundIds = candidates.Select(static c => c.JobId).ToHashSet();

        Assert.Contains(expiredRunning.Job.JobId, foundIds);
        Assert.Contains(expiredUnstarted.Job.JobId, foundIds);
        Assert.Contains(leaseFreeCancel.Job.JobId, foundIds);
        Assert.Contains(expiredWithTimeout.Job.JobId, foundIds);

        Assert.DoesNotContain(liveRunning.Job.JobId, foundIds);
        Assert.DoesNotContain(liveWithCancel.Job.JobId, foundIds);
        Assert.DoesNotContain(normalQueued.Job.JobId, foundIds);
        Assert.DoesNotContain(retryPending.Job.JobId, foundIds);
        Assert.DoesNotContain(succeeded.Job.JobId, foundIds);
    }

    [Fact]
    public async Task FindJobsRequiringRecoveryPageAsync_paginates_deterministically_with_timestamp_ties_and_wraps()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var sharedCreatedAt = BaseUtc.AddMinutes(-2);
        var seeds = new List<PersistedJobSeed>(5);
        for (var i = 0; i < 5; i++)
        {
            seeds.Add(PersistedJobSeedBuilder.CreateRunningJob(sharedCreatedAt));
        }

        await using (var dbContext = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            for (var i = 0; i < seeds.Count; i++)
            {
                await seeds[i].SaveAsync(dbContext);
            }
        }

        // All five jobs share the exact same lease_expires_at_utc, so PostgreSQL breaks ties strictly by job_id ASC.
        var expectedOrder = seeds
            .Select(static s => s.Job.JobId)
            .OrderBy(static id => id)
            .ToArray();

        await using var dataSource = NpgsqlDataSource.Create(db.ConnectionString);
        var recoveryPort = new PostgreSqlJobRecoveryPort(dataSource, new ControlledTimeProvider(BaseUtc));

        var page1 = await recoveryPort.FindJobsRequiringRecoveryPageAsync(BaseUtc, maxCount: 2, afterCursor: null);
        Assert.Equal(2, page1.Candidates.Count);
        Assert.NotNull(page1.NextCursor);
        Assert.Equal(expectedOrder[0], page1.Candidates[0].JobId);
        Assert.Equal(expectedOrder[1], page1.Candidates[1].JobId);

        var page2 = await recoveryPort.FindJobsRequiringRecoveryPageAsync(BaseUtc, maxCount: 2, afterCursor: page1.NextCursor);
        Assert.Equal(2, page2.Candidates.Count);
        Assert.NotNull(page2.NextCursor);
        Assert.Equal(expectedOrder[2], page2.Candidates[0].JobId);
        Assert.Equal(expectedOrder[3], page2.Candidates[1].JobId);

        var page3 = await recoveryPort.FindJobsRequiringRecoveryPageAsync(BaseUtc, maxCount: 2, afterCursor: page2.NextCursor);
        Assert.Single(page3.Candidates);
        Assert.Null(page3.NextCursor);
        Assert.Equal(expectedOrder[4], page3.Candidates[0].JobId);

        // Cursor pointing at or beyond the final row returns an empty page with null NextCursor.
        var tailCursor = new JobRecoveryCursor(page3.Candidates[0].LeaseExpiresAtUtc!.Value, expectedOrder[4]);
        var emptyTail = await recoveryPort.FindJobsRequiringRecoveryPageAsync(BaseUtc, maxCount: 2, afterCursor: tailCursor);
        Assert.Empty(emptyTail.Candidates);
        Assert.Null(emptyTail.NextCursor);
    }

    [Fact]
    public async Task FindJobsRequiringRecoveryPageAsync_merges_expired_leases_and_lease_free_interruptions_without_duplicates()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var sharedCreatedAt = BaseUtc.AddMinutes(-3);
        var expiredA = PersistedJobSeedBuilder.CreateRunningJob(sharedCreatedAt);
        var expiredB = PersistedJobSeedBuilder.CreateRunningJob(sharedCreatedAt.AddSeconds(10));
        var expiredWithCancel = PersistedJobSeedBuilder.CreateRunningJob(sharedCreatedAt.AddSeconds(20));
        expiredWithCancel.Job.PendingInterruptionKind = JobInterruptionKind.Cancellation;
        expiredWithCancel.Job.PendingInterruptionAtUtc = BaseUtc.AddMinutes(-1);

        var leaseFreeCancel = PersistedJobSeedBuilder.CreateRetryPendingJob(sharedCreatedAt, priorAttemptStarted: true);
        leaseFreeCancel.Job.PendingInterruptionKind = JobInterruptionKind.Cancellation;
        leaseFreeCancel.Job.PendingInterruptionAtUtc = sharedCreatedAt.AddSeconds(5);
        leaseFreeCancel.Job.UpdatedAtUtc = expiredA.Job.LeaseExpiresAtUtc!.Value;

        var leaseFreeTimeout = PersistedJobSeedBuilder.CreateRetryPendingJob(sharedCreatedAt, priorAttemptStarted: false);
        leaseFreeTimeout.Job.PendingInterruptionKind = JobInterruptionKind.Timeout;
        leaseFreeTimeout.Job.PendingInterruptionAtUtc = sharedCreatedAt.AddSeconds(15);
        leaseFreeTimeout.Job.UpdatedAtUtc = expiredB.Job.LeaseExpiresAtUtc!.Value.AddSeconds(5);

        await using (var dbContext = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await expiredA.SaveAsync(dbContext);
            await expiredB.SaveAsync(dbContext);
            await expiredWithCancel.SaveAsync(dbContext);
            await leaseFreeCancel.SaveAsync(dbContext);
            await leaseFreeTimeout.SaveAsync(dbContext);
        }

        var expectedOrder = new (DateTime OrderTs, Guid JobId)[]
        {
            (expiredA.Job.LeaseExpiresAtUtc!.Value, expiredA.Job.JobId),
            (leaseFreeCancel.Job.UpdatedAtUtc, leaseFreeCancel.Job.JobId),
            (expiredB.Job.LeaseExpiresAtUtc!.Value, expiredB.Job.JobId),
            (leaseFreeTimeout.Job.UpdatedAtUtc, leaseFreeTimeout.Job.JobId),
            (expiredWithCancel.Job.LeaseExpiresAtUtc!.Value, expiredWithCancel.Job.JobId)
        }
        .OrderBy(static entry => entry.OrderTs)
        .ThenBy(static entry => entry.JobId)
        .Select(static entry => entry.JobId)
        .ToArray();

        await using var dataSource = NpgsqlDataSource.Create(db.ConnectionString);
        var recoveryPort = new PostgreSqlJobRecoveryPort(dataSource, new ControlledTimeProvider(BaseUtc));

        var seen = new List<Guid>();
        JobRecoveryCursor? cursor = null;
        do
        {
            var page = await recoveryPort.FindJobsRequiringRecoveryPageAsync(BaseUtc, maxCount: 2, afterCursor: cursor);
            for (var i = 0; i < page.Candidates.Count; i++)
            {
                seen.Add(page.Candidates[i].JobId);
            }

            cursor = page.NextCursor;
        }
        while (cursor is not null);

        Assert.Equal(expectedOrder, seen);
        Assert.Equal(expectedOrder.Length, seen.Distinct().Count());
    }

    [Fact]
    public async Task Restart_after_start_before_solver_invocation_preserves_single_eligibility_and_unknown_duration()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var clock = new ControlledTimeProvider(BaseUtc);
        var seed = PersistedJobSeedBuilder.CreateQueuedJob(BaseUtc);
        await using (var dbContext = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(dbContext);
        }

        await using var dataSource = NpgsqlDataSource.Create(db.ConnectionString);
        var leasePort = new PostgreSqlJobExecutionLeasePort(dataSource, clock);
        var finalizationPort = new PostgreSqlJobFinalizationPort(dataSource, clock);
        var recoveryPort = new PostgreSqlJobRecoveryPort(dataSource, clock);

        var attempt1Id = Guid.NewGuid();
        var claim1 = await leasePort.TryClaimNextAsync(new ClaimAttemptCommand(attempt1Id, clock.GetUtcNow().UtcDateTime));
        Assert.True(claim1.IsClaimed);
        var lease1 = claim1.Lease!;

        var startTime = clock.GetUtcNow().UtcDateTime;
        var start1 = await leasePort.CommitComputationStartAsync(new CommitStartCommand(
            lease1.JobId,
            lease1.AttemptId,
            lease1.FenceToken,
            "BoundedLocalSearch1D",
            "1.0.0",
            startTime));
        Assert.Equal(CommitStartOutcome.Started, start1.Outcome);

        // Simulate abrupt process crash after start commit but before solver invocation: lease expires.
        clock.Advance(JobExecutionPolicy.LeaseDuration);
        var recoveryTime = clock.GetUtcNow().UtcDateTime;

        var reconcile1 = await recoveryPort.ReconcileExpiredLeaseAsync(lease1.JobId, recoveryTime);
        Assert.Equal(ExpiredLeaseReconciliationOutcome.RetryScheduled, reconcile1.Outcome);
        Assert.Equal(recoveryTime.Add(JobExecutionPolicy.FirstRetryDelay), reconcile1.NextAttemptAtUtc);
        Assert.NotNull(reconcile1.Snapshot);
        Assert.Equal(JobStatus.Queued, reconcile1.Snapshot.Status);
        Assert.True(reconcile1.Snapshot.IsUsageEligible);

        // Retry must NOT be claimable before the 1s delay elapses.
        var prematureClaim = await leasePort.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), recoveryTime.AddMilliseconds(500)));
        Assert.False(prematureClaim.IsClaimed);

        // Stale crashed worker attempt #1 must be rejected on every mutation path.
        var staleRenew = await leasePort.RenewLeaseAsync(new RenewLeaseCommand(lease1.JobId, lease1.AttemptId, lease1.FenceToken, recoveryTime));
        Assert.Equal(LeaseRenewalOutcome.FenceMismatchOrNotFound, staleRenew.Outcome);

        var staleFinalize = await finalizationPort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            lease1.JobId,
            lease1.AttemptId,
            lease1.FenceToken,
            SolverTerminationReason.Completed,
            PersistedJobSeedBuilder.BuildValidatedSamplePlan(lease1.Problem, "BoundedLocalSearch1D", "1.0.0"),
            TimeSpan.FromMilliseconds(10),
            "BoundedLocalSearch1D",
            "1.0.0",
            FailureReason: null,
            FailureDetail: null,
            recoveryTime));
        Assert.Equal(FinalizationOutcome.FenceOrLeaseInvalid, staleFinalize.Outcome);

        // Advance past 1s backoff, claim attempt #2, start and complete.
        clock.Advance(JobExecutionPolicy.FirstRetryDelay);
        var attempt2Id = Guid.NewGuid();
        var claim2 = await leasePort.TryClaimNextAsync(new ClaimAttemptCommand(attempt2Id, clock.GetUtcNow().UtcDateTime));
        Assert.True(claim2.IsClaimed);
        Assert.Equal(2, claim2.Lease!.AttemptNumber);
        Assert.True(claim2.Lease.IsUsageEligible);

        var start2 = await leasePort.CommitComputationStartAsync(new CommitStartCommand(
            claim2.Lease.JobId,
            claim2.Lease.AttemptId,
            claim2.Lease.FenceToken,
            "BoundedLocalSearch1D",
            "1.0.0",
            clock.GetUtcNow().UtcDateTime));
        Assert.Equal(CommitStartOutcome.Started, start2.Outcome);
        Assert.Equal(startTime, start2.InitialStartCommittedAtUtc);

        var plan = PersistedJobSeedBuilder.BuildValidatedSamplePlan(claim2.Lease.Problem, "BoundedLocalSearch1D", "1.0.0");
        var finalize2 = await finalizationPort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            claim2.Lease.JobId,
            claim2.Lease.AttemptId,
            claim2.Lease.FenceToken,
            SolverTerminationReason.Completed,
            plan,
            TimeSpan.FromMilliseconds(25),
            "BoundedLocalSearch1D",
            "1.0.0",
            FailureReason: null,
            FailureDetail: null,
            clock.GetUtcNow().UtcDateTime));
        Assert.Equal(FinalizationOutcome.Finalized, finalize2.Outcome);

        await using var verifyDb = PersistedJobSeedBuilder.CreateDbContext(db);
        var usageRows = await verifyDb.JobUsageRecords.Where(u => u.JobId == seed.Job.JobId).ToListAsync();
        Assert.Single(usageRows);
        Assert.Equal(attempt1Id, usageRows[0].EligibilityAttemptId);
        Assert.Equal(startTime, usageRows[0].EligibleRecordedAtUtc);
        Assert.Equal(JobStatus.Succeeded, usageRows[0].Status);

        var attempts = await verifyDb.JobAttempts
            .Where(a => a.JobId == seed.Job.JobId)
            .OrderBy(a => a.AttemptNumber)
            .ToListAsync();
        Assert.Equal(2, attempts.Count);
        Assert.Equal(AttemptStatus.InfrastructureInterrupted, attempts[0].Status);
        Assert.Equal(SolverExecutionEvidence.Unknown, attempts[0].ExecutionEvidence);
        Assert.Null(attempts[0].ExecutionDurationTicks);
        Assert.Null(attempts[0].RawSolverTerminationReason);
        Assert.Equal(AttemptStatus.Succeeded, attempts[1].Status);
        Assert.Equal(SolverExecutionEvidence.Executed, attempts[1].ExecutionEvidence);
        Assert.Equal(TimeSpan.FromMilliseconds(25).Ticks, attempts[1].ExecutionDurationTicks);
    }

    [Fact]
    public async Task Three_expired_attempts_schedule_1s_5s_then_exhaust_atomically_with_usage()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var clock = new ControlledTimeProvider(BaseUtc);
        var seed = PersistedJobSeedBuilder.CreateQueuedJob(BaseUtc);
        await using (var dbContext = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(dbContext);
        }

        await using var dataSource = NpgsqlDataSource.Create(db.ConnectionString);
        var leasePort = new PostgreSqlJobExecutionLeasePort(dataSource, clock);
        var recoveryPort = new PostgreSqlJobRecoveryPort(dataSource, clock);

        // Attempt 1: starts (establishes eligibility), then expires -> 1s retry.
        var claim1 = await leasePort.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), clock.GetUtcNow().UtcDateTime));
        Assert.True(claim1.IsClaimed);
        var start1 = await leasePort.CommitComputationStartAsync(new CommitStartCommand(
            claim1.Lease!.JobId, claim1.Lease.AttemptId, claim1.Lease.FenceToken, "Algo", "1.0.0", clock.GetUtcNow().UtcDateTime));
        Assert.Equal(CommitStartOutcome.Started, start1.Outcome);

        clock.Advance(JobExecutionPolicy.LeaseDuration);
        var r1 = await recoveryPort.ReconcileExpiredLeaseAsync(seed.Job.JobId, clock.GetUtcNow().UtcDateTime);
        Assert.Equal(ExpiredLeaseReconciliationOutcome.RetryScheduled, r1.Outcome);
        Assert.Equal(clock.GetUtcNow().UtcDateTime.Add(JobExecutionPolicy.FirstRetryDelay), r1.NextAttemptAtUtc);
        Assert.True(r1.Snapshot!.IsUsageEligible);

        await using (var checkUsage1 = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var usage = await checkUsage1.JobUsageRecords.SingleAsync(u => u.JobId == seed.Job.JobId);
            Assert.Equal(JobStatus.Queued, usage.Status);
            Assert.Null(usage.CompletedAtUtc);
        }

        // Attempt 2: claimed but unstarted, then expires -> 5s retry, preserving eligibility from attempt 1.
        clock.Advance(JobExecutionPolicy.FirstRetryDelay);
        var claim2 = await leasePort.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), clock.GetUtcNow().UtcDateTime));
        Assert.True(claim2.IsClaimed);
        Assert.Equal(2, claim2.Lease!.AttemptNumber);
        Assert.True(claim2.Lease.IsUsageEligible);

        clock.Advance(JobExecutionPolicy.LeaseDuration);
        var r2 = await recoveryPort.ReconcileExpiredLeaseAsync(seed.Job.JobId, clock.GetUtcNow().UtcDateTime);
        Assert.Equal(ExpiredLeaseReconciliationOutcome.RetryScheduled, r2.Outcome);
        Assert.Equal(clock.GetUtcNow().UtcDateTime.Add(JobExecutionPolicy.SecondRetryDelay), r2.NextAttemptAtUtc);
        Assert.True(r2.Snapshot!.IsUsageEligible);

        // Must not be claimable before 5s elapses.
        var tooEarlyClaim = await leasePort.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), clock.GetUtcNow().UtcDateTime.AddSeconds(4)));
        Assert.False(tooEarlyClaim.IsClaimed);

        // Attempt 3: claimed and started, then expires -> exhausted atomically with usage record.
        clock.Advance(JobExecutionPolicy.SecondRetryDelay);
        var claim3 = await leasePort.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), clock.GetUtcNow().UtcDateTime));
        Assert.True(claim3.IsClaimed);
        Assert.Equal(3, claim3.Lease!.AttemptNumber);

        var start3 = await leasePort.CommitComputationStartAsync(new CommitStartCommand(
            claim3.Lease.JobId, claim3.Lease.AttemptId, claim3.Lease.FenceToken, "Algo", "1.0.0", clock.GetUtcNow().UtcDateTime));
        Assert.Equal(CommitStartOutcome.Started, start3.Outcome);

        clock.Advance(JobExecutionPolicy.LeaseDuration);
        var r3 = await recoveryPort.ReconcileExpiredLeaseAsync(seed.Job.JobId, clock.GetUtcNow().UtcDateTime);
        Assert.Equal(ExpiredLeaseReconciliationOutcome.ExhaustedAndFailed, r3.Outcome);
        Assert.Null(r3.NextAttemptAtUtc);
        Assert.Equal(JobStatus.Failed, r3.Snapshot!.Status);
        Assert.Equal(JobTerminationReason.Failed, r3.Snapshot.CommittedTerminationReason);
        Assert.Equal(JobFailureReason.InfrastructureRetriesExhausted, r3.Snapshot.FailureReason);
        Assert.True(r3.Snapshot.IsUsageEligible);

        // Repeating recovery reports AlreadyTerminal without mutating rows.
        var r4 = await recoveryPort.ReconcileExpiredLeaseAsync(seed.Job.JobId, clock.GetUtcNow().UtcDateTime.AddSeconds(10));
        Assert.Equal(ExpiredLeaseReconciliationOutcome.AlreadyTerminal, r4.Outcome);

        await using var verifyDb = PersistedJobSeedBuilder.CreateDbContext(db);
        var job = await verifyDb.Jobs.SingleAsync(j => j.JobId == seed.Job.JobId);
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Null(job.ActiveAttemptId);
        Assert.Null(job.LeaseExpiresAtUtc);
        Assert.Null(job.NextAttemptAtUtc);
        Assert.Equal(3, job.AttemptCount);

        var usageFinal = await verifyDb.JobUsageRecords.SingleAsync(u => u.JobId == seed.Job.JobId);
        Assert.Equal(JobStatus.Failed, usageFinal.Status);
        Assert.Equal(JobTerminationReason.Failed, usageFinal.CommittedTerminationReason);
        Assert.Equal(JobFailureReason.InfrastructureRetriesExhausted, usageFinal.FailureReason);
        Assert.NotNull(usageFinal.CompletedAtUtc);

        var attempts = await verifyDb.JobAttempts.Where(a => a.JobId == seed.Job.JobId).OrderBy(a => a.AttemptNumber).ToListAsync();
        Assert.Equal(3, attempts.Count);
        Assert.Equal(SolverExecutionEvidence.Unknown, attempts[0].ExecutionEvidence);
        Assert.Equal(SolverExecutionEvidence.NotStarted, attempts[1].ExecutionEvidence);
        Assert.Equal(SolverExecutionEvidence.Unknown, attempts[2].ExecutionEvidence);
        Assert.All(attempts, static a =>
        {
            Assert.Equal(AttemptStatus.InfrastructureInterrupted, a.Status);
            Assert.Null(a.ExecutionDurationTicks);
            Assert.Null(a.RawSolverTerminationReason);
        });
    }

    [Fact]
    public async Task Three_expired_unstarted_attempts_exhaust_without_creating_usage_eligibility()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var clock = new ControlledTimeProvider(BaseUtc);
        var seed = PersistedJobSeedBuilder.CreateQueuedJob(BaseUtc);
        await using (var dbContext = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(dbContext);
        }

        await using var dataSource = NpgsqlDataSource.Create(db.ConnectionString);
        var leasePort = new PostgreSqlJobExecutionLeasePort(dataSource, clock);
        var recoveryPort = new PostgreSqlJobRecoveryPort(dataSource, clock);

        for (var i = 1; i <= 3; i++)
        {
            var claim = await leasePort.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), clock.GetUtcNow().UtcDateTime));
            Assert.True(claim.IsClaimed);
            Assert.Equal(i, claim.Lease!.AttemptNumber);
            clock.Advance(JobExecutionPolicy.LeaseDuration);

            var rec = await recoveryPort.ReconcileExpiredLeaseAsync(seed.Job.JobId, clock.GetUtcNow().UtcDateTime);
            if (i == 1)
            {
                Assert.Equal(ExpiredLeaseReconciliationOutcome.RetryScheduled, rec.Outcome);
                Assert.False(rec.Snapshot!.IsUsageEligible);
                clock.Advance(JobExecutionPolicy.FirstRetryDelay);
            }
            else if (i == 2)
            {
                Assert.Equal(ExpiredLeaseReconciliationOutcome.RetryScheduled, rec.Outcome);
                Assert.False(rec.Snapshot!.IsUsageEligible);
                clock.Advance(JobExecutionPolicy.SecondRetryDelay);
            }
            else
            {
                Assert.Equal(ExpiredLeaseReconciliationOutcome.ExhaustedAndFailed, rec.Outcome);
                Assert.False(rec.Snapshot!.IsUsageEligible);
                Assert.Equal(JobFailureReason.InfrastructureRetriesExhausted, rec.Snapshot.FailureReason);
            }
        }

        await using var verifyDb = PersistedJobSeedBuilder.CreateDbContext(db);
        Assert.Empty(await verifyDb.JobUsageRecords.Where(u => u.JobId == seed.Job.JobId).ToListAsync());
        var attempts = await verifyDb.JobAttempts.Where(a => a.JobId == seed.Job.JobId).ToListAsync();
        Assert.Equal(3, attempts.Count);
        Assert.All(attempts, static a =>
        {
            Assert.Equal(SolverExecutionEvidence.NotStarted, a.ExecutionEvidence);
            Assert.Null(a.ExecutionDurationTicks);
        });
    }

    [Fact]
    public async Task Expired_lease_with_pending_cancellation_or_timeout_converges_without_retry()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var cancelUnstarted = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(BaseUtc.AddMinutes(-2));
        cancelUnstarted.Job.PendingInterruptionKind = JobInterruptionKind.Cancellation;
        cancelUnstarted.Job.PendingInterruptionAtUtc = BaseUtc.AddMinutes(-1);

        var timeoutStarted = PersistedJobSeedBuilder.CreateRunningJob(BaseUtc.AddMinutes(-2));
        timeoutStarted.Job.PendingInterruptionKind = JobInterruptionKind.Timeout;
        timeoutStarted.Job.PendingInterruptionAtUtc = BaseUtc.AddMinutes(-1);

        var leaseFreeTimeout = PersistedJobSeedBuilder.CreateRetryPendingJob(BaseUtc.AddMinutes(-2), priorAttemptStarted: true);
        leaseFreeTimeout.Job.PendingInterruptionKind = JobInterruptionKind.Timeout;
        leaseFreeTimeout.Job.PendingInterruptionAtUtc = BaseUtc.AddMinutes(-1);

        var leaseFreeCancel = PersistedJobSeedBuilder.CreateRetryPendingJob(BaseUtc.AddMinutes(-2), priorAttemptStarted: false);
        leaseFreeCancel.Job.PendingInterruptionKind = JobInterruptionKind.Cancellation;
        leaseFreeCancel.Job.PendingInterruptionAtUtc = BaseUtc.AddMinutes(-1);

        await using (var dbContext = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await cancelUnstarted.SaveAsync(dbContext);
            await timeoutStarted.SaveAsync(dbContext);
            await leaseFreeTimeout.SaveAsync(dbContext);
            await leaseFreeCancel.SaveAsync(dbContext);
        }

        await using var dataSource = NpgsqlDataSource.Create(db.ConnectionString);
        var recoveryPort = new PostgreSqlJobRecoveryPort(dataSource, new ControlledTimeProvider(BaseUtc));

        // ReconcileExpiredLeaseAsync on pending interruption converges terminally without scheduling a retry.
        var recCancel = await recoveryPort.ReconcileExpiredLeaseAsync(cancelUnstarted.Job.JobId, BaseUtc);
        Assert.Equal(ExpiredLeaseReconciliationOutcome.FinalizedInterruption, recCancel.Outcome);
        Assert.Null(recCancel.NextAttemptAtUtc);
        Assert.Equal(JobStatus.Cancelled, recCancel.Snapshot!.Status);
        Assert.False(recCancel.Snapshot.IsUsageEligible);

        var recTimeout = await recoveryPort.ReconcileExpiredLeaseAsync(timeoutStarted.Job.JobId, BaseUtc);
        Assert.Equal(ExpiredLeaseReconciliationOutcome.FinalizedInterruption, recTimeout.Outcome);
        Assert.Null(recTimeout.NextAttemptAtUtc);
        Assert.Equal(JobStatus.TimedOut, recTimeout.Snapshot!.Status);
        Assert.True(recTimeout.Snapshot.IsUsageEligible);

        // TryFinalizeLeaseFreeInterruptionAsync handles both Timeout and Cancellation without active attempt.
        var lfTimeout = await recoveryPort.TryFinalizeLeaseFreeInterruptionAsync(leaseFreeTimeout.Job.JobId, BaseUtc);
        Assert.Equal(LeaseFreeFinalizationOutcome.Finalized, lfTimeout.Outcome);
        Assert.Equal(JobStatus.TimedOut, lfTimeout.Snapshot!.Status);
        Assert.True(lfTimeout.Snapshot.IsUsageEligible);

        var lfCancel = await recoveryPort.TryFinalizeLeaseFreeInterruptionAsync(leaseFreeCancel.Job.JobId, BaseUtc);
        Assert.Equal(LeaseFreeFinalizationOutcome.Finalized, lfCancel.Outcome);
        Assert.Equal(JobStatus.Cancelled, lfCancel.Snapshot!.Status);
        Assert.False(lfCancel.Snapshot.IsUsageEligible);

        await using var verifyDb = PersistedJobSeedBuilder.CreateDbContext(db);
        var cancelAttempt = await verifyDb.JobAttempts.SingleAsync(a => a.JobId == cancelUnstarted.Job.JobId);
        Assert.Equal(AttemptStatus.Cancelled, cancelAttempt.Status);
        Assert.Equal(SolverExecutionEvidence.NotStarted, cancelAttempt.ExecutionEvidence);
        Assert.Null(cancelAttempt.ExecutionDurationTicks);
        Assert.Empty(await verifyDb.JobUsageRecords.Where(u => u.JobId == cancelUnstarted.Job.JobId).ToListAsync());

        var timeoutAttempt = await verifyDb.JobAttempts.SingleAsync(a => a.JobId == timeoutStarted.Job.JobId);
        Assert.Equal(AttemptStatus.TimedOut, timeoutAttempt.Status);
        Assert.Equal(SolverExecutionEvidence.Unknown, timeoutAttempt.ExecutionEvidence);
        Assert.Null(timeoutAttempt.ExecutionDurationTicks);
        var timeoutUsage = await verifyDb.JobUsageRecords.SingleAsync(u => u.JobId == timeoutStarted.Job.JobId);
        Assert.Equal(JobStatus.TimedOut, timeoutUsage.Status);
        Assert.Equal(JobTerminationReason.TimedOut, timeoutUsage.CommittedTerminationReason);

        var lfTimeoutUsage = await verifyDb.JobUsageRecords.SingleAsync(u => u.JobId == leaseFreeTimeout.Job.JobId);
        Assert.Equal(JobStatus.TimedOut, lfTimeoutUsage.Status);
        Assert.Equal(JobTerminationReason.TimedOut, lfTimeoutUsage.CommittedTerminationReason);
        Assert.Empty(await verifyDb.JobUsageRecords.Where(u => u.JobId == leaseFreeCancel.Job.JobId).ToListAsync());
    }

    [Fact]
    public async Task Live_lease_is_never_reconciled_or_finalized_by_recovery()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var seed = PersistedJobSeedBuilder.CreateRunningJob(BaseUtc);
        seed.Job.PendingInterruptionKind = JobInterruptionKind.Cancellation;
        seed.Job.PendingInterruptionAtUtc = BaseUtc.AddSeconds(3);
        await using (var dbContext = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(dbContext);
        }

        await using var dataSource = NpgsqlDataSource.Create(db.ConnectionString);
        var recoveryPort = new PostgreSqlJobRecoveryPort(dataSource, new ControlledTimeProvider(BaseUtc.AddSeconds(5)));

        var rec = await recoveryPort.ReconcileExpiredLeaseAsync(seed.Job.JobId, BaseUtc.AddSeconds(5));
        Assert.Equal(ExpiredLeaseReconciliationOutcome.LiveLeaseStillActive, rec.Outcome);

        var lf = await recoveryPort.TryFinalizeLeaseFreeInterruptionAsync(seed.Job.JobId, BaseUtc.AddSeconds(5));
        Assert.Equal(LeaseFreeFinalizationOutcome.LiveLeaseStillActive, lf.Outcome);

        var noOp = await recoveryPort.ReconcileExpiredLeaseAsync(Guid.NewGuid(), BaseUtc.AddSeconds(5));
        Assert.Equal(ExpiredLeaseReconciliationOutcome.NotFound, noOp.Outcome);
    }

    [Fact]
    public async Task Concurrent_recovery_calls_only_advance_fence_once()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var seed = PersistedJobSeedBuilder.CreateRunningJob(BaseUtc.AddMinutes(-2));
        await using (var dbContext = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(dbContext);
        }

        await using var dataSource = NpgsqlDataSource.Create(db.ConnectionString);
        var portA = new PostgreSqlJobRecoveryPort(dataSource, new ControlledTimeProvider(BaseUtc));
        var portB = new PostgreSqlJobRecoveryPort(dataSource, new ControlledTimeProvider(BaseUtc));

        var results = await Task.WhenAll(
            portA.ReconcileExpiredLeaseAsync(seed.Job.JobId, BaseUtc),
            portB.ReconcileExpiredLeaseAsync(seed.Job.JobId, BaseUtc));

        Assert.Single(results, static r => r.Outcome == ExpiredLeaseReconciliationOutcome.RetryScheduled);
        Assert.Single(results, static r => r.Outcome == ExpiredLeaseReconciliationOutcome.NoActiveAttempt);

        await using var verifyDb = PersistedJobSeedBuilder.CreateDbContext(db);
        var job = await verifyDb.Jobs.SingleAsync(j => j.JobId == seed.Job.JobId);
        Assert.Equal(seed.Job.FenceToken + 1, job.FenceToken);
        Assert.Equal(JobStatus.Queued, job.Status);
    }

    [Fact]
    public async Task Worker_recovers_expired_attempt_on_startup_and_completes_retry_with_real_optimizer()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var expiredAt = DateTime.UtcNow.AddSeconds(-30);
        var seed = PersistedJobSeedBuilder.CreateRunningJob(expiredAt.AddSeconds(-35));
        await using (var dbContext = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(dbContext);
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCuttingOptimizerPersistence(db.ConnectionString);
        services.AddDurableJobWorker();

        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        var worker = provider.GetServices<IHostedService>().OfType<DurableJobWorker>().Single();
        await worker.StartAsync(CancellationToken.None);

        try
        {
            using var timeoutCts = new CancellationTokenSource(TestTimeout);
            while (true)
            {
                await using var checkDb = PersistedJobSeedBuilder.CreateDbContext(db);
                var current = await checkDb.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId, timeoutCts.Token);
                if (current.Status == JobStatus.Succeeded)
                {
                    break;
                }

                await Task.Delay(50, timeoutCts.Token);
            }
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }

        await using var verifyDb = PersistedJobSeedBuilder.CreateDbContext(db);
        var attempts = await verifyDb.JobAttempts
            .Where(a => a.JobId == seed.Job.JobId)
            .OrderBy(a => a.AttemptNumber)
            .ToListAsync();
        Assert.Equal(2, attempts.Count);
        Assert.Equal(AttemptStatus.InfrastructureInterrupted, attempts[0].Status);
        Assert.Equal(SolverExecutionEvidence.Unknown, attempts[0].ExecutionEvidence);
        Assert.Null(attempts[0].ExecutionDurationTicks);
        Assert.Equal(AttemptStatus.Succeeded, attempts[1].Status);
        Assert.Equal(SolverExecutionEvidence.Executed, attempts[1].ExecutionEvidence);

        var usage = await verifyDb.JobUsageRecords.SingleAsync(u => u.JobId == seed.Job.JobId);
        Assert.Equal(attempts[0].AttemptId, usage.EligibilityAttemptId);
        Assert.Equal(JobStatus.Succeeded, usage.Status);
    }

    [Fact]
    public async Task Worker_host_stop_recovers_on_next_worker_startup_without_cancelling_job()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var seed = PersistedJobSeedBuilder.CreateQueuedJob(DateTime.UtcNow.AddSeconds(-5));
        await using (var dbContext = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(dbContext);
        }

        var enteredSolver = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockingOptimizer = new BlockingCancellableOptimizer(enteredSolver);

        // First worker starts the job, enters the solver, and receives host stop.
        var services1 = new ServiceCollection();
        services1.AddLogging();
        services1.AddSingleton<ICuttingOptimizer>(blockingOptimizer);
        services1.AddCuttingOptimizerPersistence(db.ConnectionString);
        services1.AddDurableJobWorker();

        await using (var provider1 = services1.BuildServiceProvider())
        {
            var worker1 = provider1.GetServices<IHostedService>().OfType<DurableJobWorker>().Single();
            await worker1.StartAsync(CancellationToken.None);
            await enteredSolver.Task.WaitAsync(TestTimeout);
            await worker1.StopAsync(CancellationToken.None);
        }

        await using (var midDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var midJob = await midDb.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
            Assert.Equal(JobStatus.Queued, midJob.Status);
            Assert.Null(midJob.PendingInterruptionKind);
            Assert.NotNull(midJob.NextAttemptAtUtc);
            Assert.NotNull(midJob.InitialStartCommittedAtUtc);
        }

        // Second worker starts up and completes retry #2 cleanly with real optimizer.
        var services2 = new ServiceCollection();
        services2.AddLogging();
        services2.AddCuttingOptimizerPersistence(db.ConnectionString);
        services2.AddDurableJobWorker();

        await using (var provider2 = services2.BuildServiceProvider())
        {
            var worker2 = provider2.GetServices<IHostedService>().OfType<DurableJobWorker>().Single();
            await worker2.StartAsync(CancellationToken.None);

            try
            {
                using var timeoutCts = new CancellationTokenSource(TestTimeout);
                while (true)
                {
                    await using var checkDb = PersistedJobSeedBuilder.CreateDbContext(db);
                    var current = await checkDb.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId, timeoutCts.Token);
                    if (current.Status == JobStatus.Succeeded)
                    {
                        break;
                    }

                    await Task.Delay(50, timeoutCts.Token);
                }
            }
            finally
            {
                await worker2.StopAsync(CancellationToken.None);
            }
        }

        await using var verifyDb = PersistedJobSeedBuilder.CreateDbContext(db);
        var attempts = await verifyDb.JobAttempts.Where(a => a.JobId == seed.Job.JobId).OrderBy(a => a.AttemptNumber).ToListAsync();
        Assert.Equal(2, attempts.Count);
        Assert.Equal(AttemptStatus.InfrastructureInterrupted, attempts[0].Status);
        Assert.Equal(AttemptStatus.Succeeded, attempts[1].Status);
        Assert.Single(await verifyDb.JobUsageRecords.Where(u => u.JobId == seed.Job.JobId).ToListAsync());
    }

    [Fact]
    public async Task Retry_scheduling_rolls_back_atomically_when_usage_update_fails_and_recovers_after_fault_clears()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var clock = new ControlledTimeProvider(BaseUtc);
        var seed = PersistedJobSeedBuilder.CreateRunningJob(BaseUtc.AddMinutes(-2));
        await using (var dbContext = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(dbContext);
        }

        await using var dataSource = NpgsqlDataSource.Create(db.ConnectionString);
        var recoveryPort = new PostgreSqlJobRecoveryPort(dataSource, clock);
        var (triggerName, functionName) = await InstallUsageUpdateFaultTriggerAsync(dataSource);

        try
        {
            await Assert.ThrowsAsync<PostgresException>(() =>
            {
                return recoveryPort.ReconcileExpiredLeaseAsync(seed.Job.JobId, BaseUtc);
            });

            await using var verifyAfterFault = PersistedJobSeedBuilder.CreateDbContext(db);
            var job = await verifyAfterFault.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
            Assert.Equal(JobStatus.Running, job.Status);
            Assert.Equal(seed.Job.FenceToken, job.FenceToken);
            Assert.Equal(seed.Job.ActiveAttemptId, job.ActiveAttemptId);
            Assert.Equal(seed.Job.LeaseExpiresAtUtc, job.LeaseExpiresAtUtc);
            Assert.Null(job.NextAttemptAtUtc);

            var attempt = await verifyAfterFault.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == seed.Job.JobId);
            Assert.Equal(AttemptStatus.Running, attempt.Status);
            Assert.Null(attempt.ClosedAtUtc);
            Assert.Equal(SolverExecutionEvidence.Unknown, attempt.ExecutionEvidence);
            Assert.Null(attempt.FailureDetail);

            var usage = await verifyAfterFault.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == seed.Job.JobId);
            Assert.Equal(JobStatus.Running, usage.Status);
            Assert.Null(usage.CompletedAtUtc);
        }
        finally
        {
            await DropUsageUpdateFaultTriggerAsync(dataSource, triggerName, functionName);
        }

        var retryResult = await recoveryPort.ReconcileExpiredLeaseAsync(seed.Job.JobId, BaseUtc);
        Assert.Equal(ExpiredLeaseReconciliationOutcome.RetryScheduled, retryResult.Outcome);
        Assert.Equal(BaseUtc.Add(JobExecutionPolicy.FirstRetryDelay), retryResult.NextAttemptAtUtc);

        await using var verifyAfterRetry = PersistedJobSeedBuilder.CreateDbContext(db);
        var recoveredJob = await verifyAfterRetry.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
        Assert.Equal(JobStatus.Queued, recoveredJob.Status);
        Assert.Equal(seed.Job.FenceToken + 1, recoveredJob.FenceToken);
        Assert.Null(recoveredJob.ActiveAttemptId);

        var recoveredAttempt = await verifyAfterRetry.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == seed.Job.JobId);
        Assert.Equal(AttemptStatus.InfrastructureInterrupted, recoveredAttempt.Status);
        Assert.NotNull(recoveredAttempt.ClosedAtUtc);

        var recoveredUsage = await verifyAfterRetry.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == seed.Job.JobId);
        Assert.Equal(JobStatus.Queued, recoveredUsage.Status);
        Assert.Null(recoveredUsage.CompletedAtUtc);
    }

    [Fact]
    public async Task Retry_exhaustion_rolls_back_atomically_when_usage_update_fails_and_recovers_after_fault_clears()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var clock = new ControlledTimeProvider(BaseUtc);
        var seed = PersistedJobSeedBuilder.CreateQueuedJob(BaseUtc);
        await using (var dbContext = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(dbContext);
        }

        await using var dataSource = NpgsqlDataSource.Create(db.ConnectionString);
        var leasePort = new PostgreSqlJobExecutionLeasePort(dataSource, clock);
        var recoveryPort = new PostgreSqlJobRecoveryPort(dataSource, clock);

        // Advance cleanly to attempt #3 (started and expired) so the next recovery triggers exhaustion.
        for (var attemptNumber = 1; attemptNumber <= 3; attemptNumber++)
        {
            var claim = await leasePort.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), clock.GetUtcNow().UtcDateTime));
            Assert.True(claim.IsClaimed);
            Assert.Equal(attemptNumber, claim.Lease!.AttemptNumber);

            if (attemptNumber is 1 or 3)
            {
                var start = await leasePort.CommitComputationStartAsync(new CommitStartCommand(
                    claim.Lease.JobId,
                    claim.Lease.AttemptId,
                    claim.Lease.FenceToken,
                    "Algo",
                    "1.0.0",
                    clock.GetUtcNow().UtcDateTime));
                Assert.Equal(CommitStartOutcome.Started, start.Outcome);
            }

            clock.Advance(JobExecutionPolicy.LeaseDuration);

            if (attemptNumber == 1)
            {
                var r1 = await recoveryPort.ReconcileExpiredLeaseAsync(seed.Job.JobId, clock.GetUtcNow().UtcDateTime);
                Assert.Equal(ExpiredLeaseReconciliationOutcome.RetryScheduled, r1.Outcome);
                clock.Advance(JobExecutionPolicy.FirstRetryDelay);
            }
            else if (attemptNumber == 2)
            {
                var r2 = await recoveryPort.ReconcileExpiredLeaseAsync(seed.Job.JobId, clock.GetUtcNow().UtcDateTime);
                Assert.Equal(ExpiredLeaseReconciliationOutcome.RetryScheduled, r2.Outcome);
                clock.Advance(JobExecutionPolicy.SecondRetryDelay);
            }
        }

        var faultTime = clock.GetUtcNow().UtcDateTime;
        long preFaultFence;
        Guid? preFaultAttemptId;
        await using (var snapshotDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var preFaultJob = await snapshotDb.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
            preFaultFence = preFaultJob.FenceToken;
            preFaultAttemptId = preFaultJob.ActiveAttemptId;
        }

        var (triggerName, functionName) = await InstallUsageUpdateFaultTriggerAsync(dataSource);
        try
        {
            await Assert.ThrowsAsync<PostgresException>(() =>
            {
                return recoveryPort.ReconcileExpiredLeaseAsync(seed.Job.JobId, faultTime);
            });

            await using var verifyAfterFault = PersistedJobSeedBuilder.CreateDbContext(db);
            var job = await verifyAfterFault.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
            Assert.Equal(JobStatus.Running, job.Status);
            Assert.Null(job.CommittedTerminationReason);
            Assert.Null(job.FailureReason);
            Assert.Null(job.CompletedAtUtc);
            Assert.Equal(preFaultFence, job.FenceToken);
            Assert.Equal(preFaultAttemptId, job.ActiveAttemptId);

            var attempt3 = await verifyAfterFault.JobAttempts.AsNoTracking()
                .SingleAsync(a => a.JobId == seed.Job.JobId && a.AttemptNumber == 3);
            Assert.Equal(AttemptStatus.Running, attempt3.Status);
            Assert.Null(attempt3.ClosedAtUtc);

            var usage = await verifyAfterFault.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == seed.Job.JobId);
            Assert.Equal(JobStatus.Running, usage.Status);
            Assert.Null(usage.CommittedTerminationReason);
            Assert.Null(usage.FailureReason);
            Assert.Null(usage.CompletedAtUtc);
        }
        finally
        {
            await DropUsageUpdateFaultTriggerAsync(dataSource, triggerName, functionName);
        }

        var exhausted = await recoveryPort.ReconcileExpiredLeaseAsync(seed.Job.JobId, faultTime);
        Assert.Equal(ExpiredLeaseReconciliationOutcome.ExhaustedAndFailed, exhausted.Outcome);

        await using var verifyAfterRetry = PersistedJobSeedBuilder.CreateDbContext(db);
        var finalJob = await verifyAfterRetry.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
        Assert.Equal(JobStatus.Failed, finalJob.Status);
        Assert.Equal(JobFailureReason.InfrastructureRetriesExhausted, finalJob.FailureReason);
        Assert.Equal(preFaultFence + 1, finalJob.FenceToken);

        var finalAttempt3 = await verifyAfterRetry.JobAttempts.AsNoTracking()
            .SingleAsync(a => a.JobId == seed.Job.JobId && a.AttemptNumber == 3);
        Assert.Equal(AttemptStatus.InfrastructureInterrupted, finalAttempt3.Status);
        Assert.NotNull(finalAttempt3.ClosedAtUtc);

        var finalUsage = await verifyAfterRetry.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == seed.Job.JobId);
        Assert.Equal(JobStatus.Failed, finalUsage.Status);
        Assert.Equal(JobFailureReason.InfrastructureRetriesExhausted, finalUsage.FailureReason);
        Assert.NotNull(finalUsage.CompletedAtUtc);
    }

    [Fact]
    public async Task Interruption_convergence_rolls_back_atomically_when_usage_update_fails_and_recovers_after_fault_clears()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var clock = new ControlledTimeProvider(BaseUtc);

        var leaseFreeCancel = PersistedJobSeedBuilder.CreateRetryPendingJob(BaseUtc.AddMinutes(-2), priorAttemptStarted: true);
        leaseFreeCancel.Job.PendingInterruptionKind = JobInterruptionKind.Cancellation;
        leaseFreeCancel.Job.PendingInterruptionAtUtc = BaseUtc.AddMinutes(-1);

        var expiredTimeout = PersistedJobSeedBuilder.CreateRunningJob(BaseUtc.AddMinutes(-2));
        expiredTimeout.Job.PendingInterruptionKind = JobInterruptionKind.Timeout;
        expiredTimeout.Job.PendingInterruptionAtUtc = BaseUtc.AddMinutes(-1);

        await using (var dbContext = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await leaseFreeCancel.SaveAsync(dbContext);
            await expiredTimeout.SaveAsync(dbContext);
        }

        await using var dataSource = NpgsqlDataSource.Create(db.ConnectionString);
        var recoveryPort = new PostgreSqlJobRecoveryPort(dataSource, clock);
        var (triggerName, functionName) = await InstallUsageUpdateFaultTriggerAsync(dataSource);

        try
        {
            await Assert.ThrowsAsync<PostgresException>(() =>
            {
                return recoveryPort.TryFinalizeLeaseFreeInterruptionAsync(leaseFreeCancel.Job.JobId, BaseUtc);
            });

            await Assert.ThrowsAsync<PostgresException>(() =>
            {
                return recoveryPort.ReconcileExpiredLeaseAsync(expiredTimeout.Job.JobId, BaseUtc);
            });

            await using var verifyAfterFault = PersistedJobSeedBuilder.CreateDbContext(db);

            var cancelJob = await verifyAfterFault.Jobs.AsNoTracking().SingleAsync(j => j.JobId == leaseFreeCancel.Job.JobId);
            Assert.Equal(JobStatus.Queued, cancelJob.Status);
            Assert.Null(cancelJob.CommittedTerminationReason);
            Assert.Null(cancelJob.CompletedAtUtc);
            Assert.Equal(leaseFreeCancel.Job.FenceToken, cancelJob.FenceToken);

            var cancelUsage = await verifyAfterFault.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == leaseFreeCancel.Job.JobId);
            Assert.Equal(JobStatus.Queued, cancelUsage.Status);
            Assert.Null(cancelUsage.CompletedAtUtc);

            var timeoutJob = await verifyAfterFault.Jobs.AsNoTracking().SingleAsync(j => j.JobId == expiredTimeout.Job.JobId);
            Assert.Equal(JobStatus.Running, timeoutJob.Status);
            Assert.Null(timeoutJob.CommittedTerminationReason);
            Assert.Null(timeoutJob.CompletedAtUtc);
            Assert.Equal(expiredTimeout.Job.FenceToken, timeoutJob.FenceToken);
            Assert.Equal(expiredTimeout.Job.ActiveAttemptId, timeoutJob.ActiveAttemptId);

            var timeoutAttempt = await verifyAfterFault.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == expiredTimeout.Job.JobId);
            Assert.Equal(AttemptStatus.Running, timeoutAttempt.Status);
            Assert.Null(timeoutAttempt.ClosedAtUtc);

            var timeoutUsage = await verifyAfterFault.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == expiredTimeout.Job.JobId);
            Assert.Equal(JobStatus.Running, timeoutUsage.Status);
            Assert.Null(timeoutUsage.CompletedAtUtc);
        }
        finally
        {
            await DropUsageUpdateFaultTriggerAsync(dataSource, triggerName, functionName);
        }

        var lfResult = await recoveryPort.TryFinalizeLeaseFreeInterruptionAsync(leaseFreeCancel.Job.JobId, BaseUtc);
        Assert.Equal(LeaseFreeFinalizationOutcome.Finalized, lfResult.Outcome);
        Assert.Equal(JobStatus.Cancelled, lfResult.Snapshot!.Status);

        var recResult = await recoveryPort.ReconcileExpiredLeaseAsync(expiredTimeout.Job.JobId, BaseUtc);
        Assert.Equal(ExpiredLeaseReconciliationOutcome.FinalizedInterruption, recResult.Outcome);
        Assert.Equal(JobStatus.TimedOut, recResult.Snapshot!.Status);

        await using var verifyAfterRetry = PersistedJobSeedBuilder.CreateDbContext(db);
        var finalCancelUsage = await verifyAfterRetry.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == leaseFreeCancel.Job.JobId);
        Assert.Equal(JobStatus.Cancelled, finalCancelUsage.Status);
        Assert.NotNull(finalCancelUsage.CompletedAtUtc);

        var finalTimeoutAttempt = await verifyAfterRetry.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == expiredTimeout.Job.JobId);
        Assert.Equal(AttemptStatus.TimedOut, finalTimeoutAttempt.Status);
        Assert.Equal(SolverExecutionEvidence.Unknown, finalTimeoutAttempt.ExecutionEvidence);
        Assert.Null(finalTimeoutAttempt.ExecutionDurationTicks);

        var finalTimeoutUsage = await verifyAfterRetry.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == expiredTimeout.Job.JobId);
        Assert.Equal(JobStatus.TimedOut, finalTimeoutUsage.Status);
        Assert.NotNull(finalTimeoutUsage.CompletedAtUtc);
    }

    [Fact]
    public async Task ReconcileExpiredLeaseAsync_schedules_retry_when_lease_expires_during_job_row_lock_wait()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var seed = PersistedJobSeedBuilder.CreateRunningJob(BaseUtc);
        await using (var dbContext = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(dbContext);
        }

        var leaseExpiry = seed.Job.LeaseExpiresAtUtc!.Value;
        var clock = new ControlledTimeProvider(new DateTimeOffset(leaseExpiry.AddSeconds(-1), TimeSpan.Zero));
        var recoveryPort = new PostgreSqlJobRecoveryPort(db.DataSource, clock);

        await using var lockScope = await db.BeginTransactionScopeAsync();
        await using (var lockCmd = lockScope.Connection.CreateCommand())
        {
            lockCmd.Transaction = lockScope.Transaction;
            lockCmd.CommandText = "SELECT job_id FROM public.jobs WHERE job_id = @id FOR UPDATE;";
            lockCmd.Parameters.AddWithValue("id", seed.Job.JobId);
            await lockCmd.ExecuteScalarAsync();
        }

        var reconcileTask = recoveryPort.ReconcileExpiredLeaseAsync(seed.Job.JobId, clock.GetUtcNow().UtcDateTime);
        await WaitForLockWaitAsync(db, "FROM public.jobs", "transactionid");
        Assert.False(reconcileTask.IsCompleted);

        // Advance clock across expiry while blocked on the job row lock (effectiveUtcNow = leaseExpiry + 1s).
        clock.Advance(TimeSpan.FromSeconds(2));
        await lockScope.RollbackAsync();

        var result = await reconcileTask.WaitAsync(TestTimeout);
        Assert.Equal(ExpiredLeaseReconciliationOutcome.RetryScheduled, result.Outcome);
        Assert.Equal(leaseExpiry.AddSeconds(1).Add(JobExecutionPolicy.FirstRetryDelay), result.NextAttemptAtUtc);

        await using var verifyDb = PersistedJobSeedBuilder.CreateDbContext(db);
        var job = await verifyDb.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
        Assert.Equal(JobStatus.Queued, job.Status);
        Assert.Equal(seed.Job.FenceToken + 1, job.FenceToken);
        Assert.Null(job.ActiveAttemptId);
        Assert.Null(job.LeaseExpiresAtUtc);

        var attempt = await verifyDb.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == seed.Job.JobId);
        Assert.Equal(AttemptStatus.InfrastructureInterrupted, attempt.Status);
        Assert.Equal(SolverExecutionEvidence.Unknown, attempt.ExecutionEvidence);
        Assert.Null(attempt.ExecutionDurationTicks);

        var usage = await verifyDb.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == seed.Job.JobId);
        Assert.Equal(JobStatus.Queued, usage.Status);
        Assert.Null(usage.CompletedAtUtc);
    }

    [Fact]
    public async Task ReconcileExpiredLeaseAsync_rejects_lease_that_is_renewed_during_job_row_lock_wait()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var seed = PersistedJobSeedBuilder.CreateRunningJob(BaseUtc);
        await using (var dbContext = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(dbContext);
        }

        var leaseExpiry = seed.Job.LeaseExpiresAtUtc!.Value;
        var renewedExpiry = leaseExpiry.AddSeconds(30);
        var checkTime = leaseExpiry.AddSeconds(1);
        var clock = new ControlledTimeProvider(new DateTimeOffset(checkTime, TimeSpan.Zero));
        var recoveryPort = new PostgreSqlJobRecoveryPort(db.DataSource, clock);

        await using var lockScope = await db.BeginTransactionScopeAsync();
        await using (var renewCmd = lockScope.Connection.CreateCommand())
        {
            renewCmd.Transaction = lockScope.Transaction;
            renewCmd.CommandText = """
                UPDATE public.jobs
                SET lease_expires_at_utc = @renewedExpiry,
                    updated_at_utc = @updatedAt
                WHERE job_id = @id;
                """;
            renewCmd.Parameters.AddWithValue("renewedExpiry", renewedExpiry);
            renewCmd.Parameters.AddWithValue("updatedAt", checkTime);
            renewCmd.Parameters.AddWithValue("id", seed.Job.JobId);
            Assert.Equal(1, await renewCmd.ExecuteNonQueryAsync());
        }

        var reconcileTask = recoveryPort.ReconcileExpiredLeaseAsync(seed.Job.JobId, checkTime);
        await WaitForLockWaitAsync(db, "FROM public.jobs", "transactionid");
        Assert.False(reconcileTask.IsCompleted);

        // Commit the renewal so recovery sees the live renewed lease after acquiring the lock.
        await lockScope.CommitAsync();

        var result = await reconcileTask.WaitAsync(TestTimeout);
        Assert.Equal(ExpiredLeaseReconciliationOutcome.LiveLeaseStillActive, result.Outcome);
        Assert.Null(result.NextAttemptAtUtc);

        await using var verifyDb = PersistedJobSeedBuilder.CreateDbContext(db);
        var job = await verifyDb.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
        Assert.Equal(JobStatus.Running, job.Status);
        Assert.Equal(seed.Job.FenceToken, job.FenceToken);
        Assert.Equal(seed.Job.ActiveAttemptId, job.ActiveAttemptId);
        Assert.Equal(renewedExpiry, job.LeaseExpiresAtUtc);

        var attempt = await verifyDb.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == seed.Job.JobId);
        Assert.Equal(AttemptStatus.Running, attempt.Status);
        Assert.Null(attempt.ClosedAtUtc);

        var usage = await verifyDb.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == seed.Job.JobId);
        Assert.Equal(JobStatus.Running, usage.Status);
        Assert.Null(usage.CompletedAtUtc);
    }

    private static async Task WaitForLockWaitAsync(
        PostgresTestDatabase database,
        string queryFragment,
        string expectedWaitEvent)
    {
        var deadline = DateTime.UtcNow.Add(TestTimeout);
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

        throw new TimeoutException($"Timed out waiting for PostgreSQL lock wait '{expectedWaitEvent}' on '{queryFragment}'.");
    }

    private static async Task<(string TriggerName, string FunctionName)> InstallUsageUpdateFaultTriggerAsync(NpgsqlDataSource dataSource)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var functionName = $"public.fn_fault_usage_{suffix}";
        var triggerName = $"tr_fault_usage_{suffix}";

        await using var connection = await dataSource.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            CREATE FUNCTION {functionName}() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'Simulated usage update failure';
            END;
            $$;

            CREATE TRIGGER {triggerName}
            BEFORE UPDATE ON public.job_usage_records
            FOR EACH ROW
            EXECUTE FUNCTION {functionName}();
            """;
        await command.ExecuteNonQueryAsync();

        return (triggerName, functionName);
    }

    private static async Task DropUsageUpdateFaultTriggerAsync(
        NpgsqlDataSource dataSource,
        string triggerName,
        string functionName)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            DROP TRIGGER IF EXISTS {triggerName} ON public.job_usage_records;
            DROP FUNCTION IF EXISTS {functionName}();
            """;
        await command.ExecuteNonQueryAsync();
    }

    private sealed class BlockingCancellableOptimizer : ICuttingOptimizer
    {
        private readonly TaskCompletionSource _entered;

        public BlockingCancellableOptimizer(TaskCompletionSource entered)
        {
            _entered = entered;
        }

        public string AlgorithmName
        {
            get
            {
                return "BlockingTestOptimizer";
            }
        }

        public string AlgorithmVersion
        {
            get
            {
                return "1.0.0";
            }
        }

        public CuttingOptimizationResult Optimize(
            CuttingProblem problem,
            EffectiveExecutionLimits limits,
            CancellationToken cancellationToken = default)
        {
            _entered.TrySetResult();
            cancellationToken.WaitHandle.WaitOne();
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Unreachable after cancellation.");
        }

        public Task<CuttingOptimizationResult> OptimizeAsync(
            CuttingProblem problem,
            EffectiveExecutionLimits limits,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Optimize(problem, limits, cancellationToken));
        }
    }
}
