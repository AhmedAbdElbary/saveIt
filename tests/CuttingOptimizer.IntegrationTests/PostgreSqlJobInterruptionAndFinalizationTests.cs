using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.IntegrationTests.Fixtures;
using CuttingOptimizer.Persistence.Jobs;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CuttingOptimizer.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class PostgreSqlJobInterruptionAndFinalizationTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(15);

    private readonly PostgreSqlContainerFixture _fixture;

    public PostgreSqlJobInterruptionAndFinalizationTests(PostgreSqlContainerFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Pre_claim_cancellation_finalizes_immediately_without_attempt_or_usage_row()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
        var seed = PersistedJobSeedBuilder.CreateQueuedJob(t0);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(ctx);
        }

        var clock = new ControlledTimeProvider(new DateTimeOffset(t0, TimeSpan.Zero));
        var cancelPort = new PostgreSqlJobCancellationPort(db.DataSource, clock);
        var leasePort = new PostgreSqlJobExecutionLeasePort(db.DataSource, clock);
        var tCancel = t0.AddSeconds(2);

        var result = await cancelPort.RequestCancellationAsync(seed.Job.JobId, tCancel);
        Assert.Equal(InterruptionRecordOutcome.FinalizedImmediately, result.Outcome);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(JobStatus.Cancelled, result.Snapshot!.Status);
        Assert.Equal(JobTerminationReason.Cancelled, result.Snapshot.CommittedTerminationReason);
        Assert.Null(result.Snapshot.RawSolverTerminationReason);
        Assert.Null(result.Snapshot.FailureReason);
        Assert.False(result.Snapshot.IsUsageEligible);
        Assert.Equal(0, result.Snapshot.AttemptCount);
        Assert.False(result.Snapshot.HasRetainedPlan);
        Assert.Equal(tCancel, result.Snapshot.CompletedAtUtc);

        // Subsequent claim must not acquire the cancelled job.
        var claimAttempt = await leasePort.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), tCancel.AddSeconds(1)));
        Assert.False(claimAttempt.IsClaimed);

        // Repeat cancellation cannot rewrite committed terminal outcome.
        var repeat = await cancelPort.RequestCancellationAsync(seed.Job.JobId, tCancel.AddSeconds(2));
        Assert.Equal(InterruptionRecordOutcome.AlreadyTerminal, repeat.Outcome);
        Assert.Equal(tCancel, repeat.Snapshot!.CompletedAtUtc);

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var job = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
        Assert.Equal(JobStatus.Cancelled, job.Status);
        Assert.Equal(1L, job.FenceToken);
        Assert.Equal(0, job.AttemptCount);
        Assert.Null(job.ActiveAttemptId);
        Assert.Null(job.InitialStartCommittedAtUtc);
        Assert.Equal(0, await verifyCtx.JobAttempts.CountAsync(a => a.JobId == seed.Job.JobId));
        Assert.Equal(0, await verifyCtx.JobUsageRecords.CountAsync(u => u.JobId == seed.Job.JobId));
        Assert.Equal(0, await verifyCtx.JobResults.CountAsync(r => r.JobId == seed.Job.JobId));

        var queryPort = new PostgreSqlJobQueryPort(verifyCtx);
        var usageAudit = await queryPort.GetUsageAuditAsync(seed.Job.JobId);
        Assert.NotNull(usageAudit);
        Assert.False(usageAudit!.IsUsageEligible);
        Assert.Empty(usageAudit.Attempts);

        var resultRead = await queryPort.GetCommittedResultAsync(seed.Job.JobId);
        Assert.Equal(CommittedJobResultAvailability.TerminalWithoutPlan, resultRead.Availability);
        Assert.Equal(JobStatus.Cancelled, resultRead.CurrentStatus);
    }

    [Fact]
    public async Task Claimed_unstarted_cancellation_blocks_start_and_closes_attempt_with_not_started_and_zero_eligibility()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 12, 5, 0, DateTimeKind.Utc);
        var attemptId = Guid.NewGuid();
        var seed = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(t0, attemptId: attemptId);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(ctx);
        }

        var clock = new ControlledTimeProvider(new DateTimeOffset(t0, TimeSpan.Zero));
        var cancelPort = new PostgreSqlJobCancellationPort(db.DataSource, clock);
        var leasePort = new PostgreSqlJobExecutionLeasePort(db.DataSource, clock);
        var finalizePort = new PostgreSqlJobFinalizationPort(db.DataSource, clock);

        var tCancel = t0.AddSeconds(5);
        var cancelResult = await cancelPort.RequestCancellationAsync(seed.Job.JobId, tCancel);
        Assert.Equal(InterruptionRecordOutcome.InterruptionRecordedPending, cancelResult.Outcome);
        Assert.Equal(JobStatus.Queued, cancelResult.Snapshot!.Status);
        Assert.Equal(JobInterruptionKind.Cancellation, cancelResult.Snapshot.PendingInterruption!.Kind);
        Assert.False(cancelResult.Snapshot.IsUsageEligible);

        // Start is blocked by the pending cancellation.
        var startResult = await leasePort.CommitComputationStartAsync(
            new CommitStartCommand(seed.Job.JobId, attemptId, seed.Job.FenceToken, "BoundedLocalSearch1D", "1.0.0", tCancel.AddSeconds(1)));
        Assert.Equal(CommitStartOutcome.BlockedByInterruption, startResult.Outcome);
        Assert.Null(startResult.InitialStartCommittedAtUtc);

        // Fenced worker closes the claimed-but-unstarted attempt honestly.
        var tFinalize = tCancel.AddSeconds(2);
        var finalizeResult = await finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            seed.Job.JobId,
            attemptId,
            seed.Job.FenceToken,
            RawSolverTerminationReason: null,
            ValidatedPlan: null,
            ExecutionDuration: null,
            AlgorithmName: null,
            AlgorithmVersion: null,
            FailureReason: null,
            FailureDetail: "Cancelled before computation start.",
            UtcNow: tFinalize));
        Assert.Equal(FinalizationOutcome.Finalized, finalizeResult.Outcome);
        Assert.Equal(JobStatus.Cancelled, finalizeResult.Snapshot!.Status);
        Assert.Equal(JobTerminationReason.Cancelled, finalizeResult.Snapshot.CommittedTerminationReason);
        Assert.False(finalizeResult.Snapshot.IsUsageEligible);

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var attempt = await verifyCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == seed.Job.JobId && a.AttemptId == attemptId);
        Assert.Equal(AttemptStatus.Cancelled, attempt.Status);
        Assert.Equal(SolverExecutionEvidence.NotStarted, attempt.ExecutionEvidence);
        Assert.Null(attempt.StartedAtUtc);
        Assert.Equal(tFinalize, attempt.ClosedAtUtc);
        Assert.Null(attempt.ExecutionDurationTicks);
        Assert.Null(attempt.RawSolverTerminationReason);
        Assert.Equal(0, await verifyCtx.JobUsageRecords.CountAsync(u => u.JobId == seed.Job.JobId));
        Assert.Equal(0, await verifyCtx.JobResults.CountAsync(r => r.JobId == seed.Job.JobId));
    }

    [Fact]
    public async Task Cancellation_during_retry_backoff_and_expired_leases_converges_without_new_claim()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 12, 10, 0, DateTimeKind.Utc);
        var startedRetry = PersistedJobSeedBuilder.CreateRetryPendingJob(t0, priorAttemptStarted: true);
        var unstartedRetry = PersistedJobSeedBuilder.CreateRetryPendingJob(t0.AddSeconds(1), priorAttemptStarted: false);
        var expiredUnstartedAttemptId = Guid.NewGuid();
        var expiredUnstarted = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(t0.AddSeconds(2), attemptId: expiredUnstartedAttemptId);
        var expiredStartedAttemptId = Guid.NewGuid();
        var expiredStarted = PersistedJobSeedBuilder.CreateRunningJob(t0.AddSeconds(3), attemptId: expiredStartedAttemptId);

        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await startedRetry.SaveAsync(ctx);
            await unstartedRetry.SaveAsync(ctx);
            await expiredUnstarted.SaveAsync(ctx);
            await expiredStarted.SaveAsync(ctx);
        }

        var clock = new ControlledTimeProvider(new DateTimeOffset(t0, TimeSpan.Zero));
        var cancelPort = new PostgreSqlJobCancellationPort(db.DataSource, clock);
        var leasePort = new PostgreSqlJobExecutionLeasePort(db.DataSource, clock);

        // 1. Started retry-pending job during backoff: preserves initial eligibility and updates single usage row to Cancelled without fabricating attempt 2.
        var tCancelBackoff = startedRetry.Job.NextAttemptAtUtc!.Value.AddMilliseconds(-500);
        var r1 = await cancelPort.RequestCancellationAsync(startedRetry.Job.JobId, tCancelBackoff);
        Assert.Equal(InterruptionRecordOutcome.FinalizedImmediately, r1.Outcome);
        Assert.True(r1.Snapshot!.IsUsageEligible);
        Assert.Equal(1, r1.Snapshot.AttemptCount);

        // 2. Unstarted retry-pending job during backoff: remains ineligible with 0 usage rows.
        var r2 = await cancelPort.RequestCancellationAsync(unstartedRetry.Job.JobId, unstartedRetry.Job.NextAttemptAtUtc!.Value.AddMilliseconds(-500));
        Assert.Equal(InterruptionRecordOutcome.FinalizedImmediately, r2.Outcome);
        Assert.False(r2.Snapshot!.IsUsageEligible);
        Assert.Equal(1, r2.Snapshot.AttemptCount);

        // 3. Expired pre-start claim at EXACT expiry boundary (==): closes as NotStarted, 0 usage rows, increments fence.
        var exactExpiry = expiredUnstarted.Job.LeaseExpiresAtUtc!.Value;
        var r3 = await cancelPort.RequestCancellationAsync(expiredUnstarted.Job.JobId, exactExpiry);
        Assert.Equal(InterruptionRecordOutcome.FinalizedImmediately, r3.Outcome);
        Assert.False(r3.Snapshot!.IsUsageEligible);

        // 4. Expired started claim (<): closes as Unknown with null duration, preserves eligibility, updates usage row.
        var afterExpiry = expiredStarted.Job.LeaseExpiresAtUtc!.Value.AddSeconds(1);
        var r4 = await cancelPort.RequestCancellationAsync(expiredStarted.Job.JobId, afterExpiry);
        Assert.Equal(InterruptionRecordOutcome.FinalizedImmediately, r4.Outcome);
        Assert.True(r4.Snapshot!.IsUsageEligible);

        // Zero jobs are claimable afterwards.
        Assert.False((await leasePort.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), afterExpiry.AddSeconds(60)))).IsClaimed);

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var queryPort = new PostgreSqlJobQueryPort(verifyCtx);

        var job1 = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == startedRetry.Job.JobId);
        Assert.Equal(startedRetry.Job.InitialStartCommittedAtUtc, job1.InitialStartCommittedAtUtc);
        Assert.Equal(startedRetry.Job.FenceToken + 1, job1.FenceToken);
        var usage1 = await verifyCtx.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == startedRetry.Job.JobId);
        Assert.Equal(JobStatus.Cancelled, usage1.Status);
        Assert.Equal(JobTerminationReason.Cancelled, usage1.CommittedTerminationReason);
        Assert.Equal(tCancelBackoff, usage1.CompletedAtUtc);
        Assert.Equal(1, await verifyCtx.JobAttempts.CountAsync(a => a.JobId == startedRetry.Job.JobId));
        Assert.NotNull(await queryPort.GetUsageAuditAsync(startedRetry.Job.JobId));

        Assert.Equal(0, await verifyCtx.JobUsageRecords.CountAsync(u => u.JobId == unstartedRetry.Job.JobId));
        Assert.Equal(0, await verifyCtx.JobUsageRecords.CountAsync(u => u.JobId == expiredUnstarted.Job.JobId));

        var att3 = await verifyCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == expiredUnstarted.Job.JobId && a.AttemptId == expiredUnstartedAttemptId);
        Assert.Equal(AttemptStatus.Cancelled, att3.Status);
        Assert.Equal(SolverExecutionEvidence.NotStarted, att3.ExecutionEvidence);
        Assert.Null(att3.ExecutionDurationTicks);
        var job3 = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == expiredUnstarted.Job.JobId);
        Assert.Equal(expiredUnstarted.Job.FenceToken + 1, job3.FenceToken);

        var att4 = await verifyCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == expiredStarted.Job.JobId && a.AttemptId == expiredStartedAttemptId);
        Assert.Equal(AttemptStatus.Cancelled, att4.Status);
        Assert.Equal(SolverExecutionEvidence.Unknown, att4.ExecutionEvidence);
        Assert.Null(att4.ExecutionDurationTicks);
        Assert.Null(att4.RawSolverTerminationReason);
        var usage4 = await verifyCtx.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == expiredStarted.Job.JobId);
        Assert.Equal(JobStatus.Cancelled, usage4.Status);
        Assert.Equal(JobTerminationReason.Cancelled, usage4.CommittedTerminationReason);
        Assert.NotNull(await queryPort.GetUsageAuditAsync(expiredStarted.Job.JobId));
    }

    [Fact]
    public async Task First_durably_recorded_interruption_wins_between_cancellation_and_timeout_including_repeat_on_expired_lease_d1()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 12, 15, 0, DateTimeKind.Utc);
        var attemptA = Guid.NewGuid();
        var jobCancelFirst = PersistedJobSeedBuilder.CreateRunningJob(t0, attemptId: attemptA);
        var attemptB = Guid.NewGuid();
        var jobTimeoutFirst = PersistedJobSeedBuilder.CreateRunningJob(t0.AddSeconds(1), attemptId: attemptB);

        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await jobCancelFirst.SaveAsync(ctx);
            await jobTimeoutFirst.SaveAsync(ctx);
        }

        var clock = new ControlledTimeProvider(new DateTimeOffset(t0, TimeSpan.Zero));
        var cancelPort = new PostgreSqlJobCancellationPort(db.DataSource, clock);
        var finalizePort = new PostgreSqlJobFinalizationPort(db.DataSource, clock);

        // Case 1: Cancel wins under row-lock contention, timeout arrives second and preserves Cancellation.
        var tCancel = t0.AddSeconds(5);
        var tTimeout = t0.AddSeconds(6);
        await using (var lockScope = await db.BeginTransactionScopeAsync())
        {
            await ExecAsync(
                lockScope.Connection,
                lockScope.Transaction,
                "SELECT job_id FROM public.jobs WHERE job_id = @id FOR UPDATE;",
                ("id", jobCancelFirst.Job.JobId));

            var cancelTask = cancelPort.RequestCancellationAsync(jobCancelFirst.Job.JobId, tCancel);
            await WaitForLockWaitAsync(db, "FROM public.jobs", "transactionid");
            await lockScope.RollbackAsync();

            var cancelResult = await cancelTask.WaitAsync(WaitTimeout);
            Assert.Equal(InterruptionRecordOutcome.InterruptionRecordedPending, cancelResult.Outcome);
            Assert.Equal(JobInterruptionKind.Cancellation, cancelResult.Snapshot!.PendingInterruption!.Kind);
        }

        var timeoutAfterCancel = await finalizePort.RecordTimeoutAsync(
            new RecordTimeoutCommand(jobCancelFirst.Job.JobId, attemptA, jobCancelFirst.Job.FenceToken, tTimeout));
        Assert.Equal(InterruptionRecordOutcome.InterruptionRecordedPending, timeoutAfterCancel.Outcome);
        Assert.Equal(JobInterruptionKind.Cancellation, timeoutAfterCancel.Snapshot!.PendingInterruption!.Kind);
        Assert.Equal(tCancel, timeoutAfterCancel.Snapshot.PendingInterruption.RecordedAtUtc);

        // Case 2: Timeout wins first, subsequent cancellation (even AFTER lease expiry!) preserves Timeout per D1 Option A.
        var tTimeoutFirst = t0.AddSeconds(6);
        var timeoutResult = await finalizePort.RecordTimeoutAsync(
            new RecordTimeoutCommand(jobTimeoutFirst.Job.JobId, attemptB, jobTimeoutFirst.Job.FenceToken, tTimeoutFirst));
        Assert.Equal(InterruptionRecordOutcome.InterruptionRecordedPending, timeoutResult.Outcome);
        Assert.Equal(JobInterruptionKind.Timeout, timeoutResult.Snapshot!.PendingInterruption!.Kind);

        var afterLeaseExpiry = jobTimeoutFirst.Job.LeaseExpiresAtUtc!.Value.AddSeconds(5);
        var cancelAfterTimeoutExpired = await cancelPort.RequestCancellationAsync(jobTimeoutFirst.Job.JobId, afterLeaseExpiry);
        Assert.Equal(InterruptionRecordOutcome.InterruptionRecordedPending, cancelAfterTimeoutExpired.Outcome);
        Assert.Equal(JobStatus.Running, cancelAfterTimeoutExpired.Snapshot!.Status);
        Assert.Equal(JobInterruptionKind.Timeout, cancelAfterTimeoutExpired.Snapshot.PendingInterruption!.Kind);
        Assert.Equal(tTimeoutFirst, cancelAfterTimeoutExpired.Snapshot.PendingInterruption.RecordedAtUtc);
    }

    [Fact]
    public async Task Cancel_recorded_before_terminal_commit_beats_success_and_preserves_raw_solver_evidence_via_query_port()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 12, 20, 0, DateTimeKind.Utc);
        var problem = PersistedJobSeedBuilder.CreateSampleProblem();
        var attemptId = Guid.NewGuid();
        var seed = PersistedJobSeedBuilder.CreateRunningJob(t0, attemptId: attemptId, problem: problem);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(ctx);
        }

        var plan = PersistedJobSeedBuilder.BuildValidatedSamplePlan(
            problem,
            algorithmName: PersistedJobSeedBuilder.DefaultAlgorithmName,
            algorithmVersion: PersistedJobSeedBuilder.DefaultAlgorithmVersion,
            solverTerminationReason: SolverTerminationReason.Completed);

        var clock = new ControlledTimeProvider(new DateTimeOffset(t0, TimeSpan.Zero));
        var cancelPort = new PostgreSqlJobCancellationPort(db.DataSource, clock);
        var finalizePort = new PostgreSqlJobFinalizationPort(db.DataSource, clock);

        var tCancel = t0.AddSeconds(5);
        var cancelResult = await cancelPort.RequestCancellationAsync(seed.Job.JobId, tCancel);
        Assert.Equal(InterruptionRecordOutcome.InterruptionRecordedPending, cancelResult.Outcome);

        var tFinalize = t0.AddSeconds(6);
        var duration = TimeSpan.FromMilliseconds(425);
        var finalized = await finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            seed.Job.JobId,
            attemptId,
            seed.Job.FenceToken,
            SolverTerminationReason.Completed,
            plan,
            duration,
            plan.AlgorithmName,
            plan.AlgorithmVersion,
            FailureReason: null,
            FailureDetail: "Cancellation won prior to terminal commit.",
            UtcNow: tFinalize));

        Assert.Equal(FinalizationOutcome.Finalized, finalized.Outcome);
        Assert.Equal(JobStatus.Cancelled, finalized.Snapshot!.Status);
        Assert.Equal(JobTerminationReason.Cancelled, finalized.Snapshot.CommittedTerminationReason);
        Assert.Equal(SolverTerminationReason.Completed, finalized.Snapshot.RawSolverTerminationReason);
        Assert.True(finalized.Snapshot.HasRetainedPlan);
        Assert.True(finalized.Snapshot.IsUsageEligible);

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var queryPort = new PostgreSqlJobQueryPort(verifyCtx);

        var committed = await queryPort.GetCommittedResultAsync(seed.Job.JobId);
        Assert.Equal(CommittedJobResultAvailability.Available, committed.Availability);
        Assert.Equal(JobStatus.Cancelled, committed.CurrentStatus);
        Assert.Equal(JobTerminationReason.Cancelled, committed.CommittedTerminationReason);
        Assert.NotNull(committed.Result);
        Assert.Equal(JobStatus.Cancelled, committed.Result!.Status);
        Assert.Equal(JobTerminationReason.Cancelled, committed.Result.CommittedTerminationReason);
        Assert.Equal(SolverTerminationReason.Completed, committed.Result.RawSolverTerminationReason);
        Assert.Equal(SolverTerminationReason.Completed, committed.Result.Plan.SolverTerminationReason);
        Assert.False(committed.Result.Plan.OptimalityProven);
        Assert.Equal(tFinalize, committed.Result.CommittedAtUtc);

        var usageAudit = await queryPort.GetUsageAuditAsync(seed.Job.JobId);
        Assert.NotNull(usageAudit);
        Assert.True(usageAudit!.IsUsageEligible);
        Assert.Equal(JobStatus.Cancelled, usageAudit.Status);
        Assert.Equal(JobTerminationReason.Cancelled, usageAudit.CommittedTerminationReason);
        Assert.Equal(SolverTerminationReason.Completed, usageAudit.RawSolverTerminationReason);
        var attempt = Assert.Single(usageAudit.Attempts);
        Assert.Equal(AttemptStatus.Cancelled, attempt.Status);
        Assert.Equal(SolverExecutionEvidence.Executed, attempt.ExecutionEvidence);
        Assert.Equal(duration, attempt.ExecutionDuration);
        Assert.Equal(SolverTerminationReason.Completed, attempt.RawSolverTerminationReason);
    }

    [Fact]
    public async Task Success_committed_first_blocks_concurrent_cancellation_and_hides_uncommitted_writes_until_commit()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 12, 25, 0, DateTimeKind.Utc);
        var problem = PersistedJobSeedBuilder.CreateSampleProblem();
        var attemptId = Guid.NewGuid();
        var seed = PersistedJobSeedBuilder.CreateRunningJob(t0, attemptId: attemptId, problem: problem);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(ctx);
        }

        var plan = PersistedJobSeedBuilder.BuildValidatedSamplePlan(problem, solverTerminationReason: SolverTerminationReason.Completed);

        const long advisoryLockKey = 20_014_2026_01L;
        await using var coordinator = await db.OpenConnectionAsync();
        await ExecAsync(
            coordinator,
            null,
            $"""
            CREATE OR REPLACE FUNCTION public.test_pause_before_final_commit()
            RETURNS trigger AS $$
            BEGIN
                PERFORM pg_advisory_lock({advisoryLockKey});
                PERFORM pg_advisory_unlock({advisoryLockKey});
                RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;

            CREATE TRIGGER tr_test_pause_result_insert
            AFTER INSERT ON public.job_results
            FOR EACH ROW
            EXECUTE FUNCTION public.test_pause_before_final_commit();
            """);

        var lockHeld = false;
        try
        {
            await ExecAsync(coordinator, null, "SELECT pg_advisory_lock(@key);", ("key", advisoryLockKey));
            lockHeld = true;

            var finalizePort = new PostgreSqlJobFinalizationPort(db.DataSource);
            var cancelPort = new PostgreSqlJobCancellationPort(db.DataSource);
            var tFinalize = t0.AddSeconds(5);

            var finalizeTask = finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
                seed.Job.JobId,
                attemptId,
                seed.Job.FenceToken,
                SolverTerminationReason.Completed,
                plan,
                TimeSpan.FromMilliseconds(200),
                plan.AlgorithmName,
                plan.AlgorithmVersion,
                FailureReason: null,
                FailureDetail: null,
                UtcNow: tFinalize));

            await WaitForLockWaitAsync(db, "job_results", "advisory");

            // Independent connection MUST NOT see any uncommitted terminal state, closure, usage update, or result.
            await using (var peekCtx = PersistedJobSeedBuilder.CreateDbContext(db))
            {
                var peekJob = await peekCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
                Assert.Equal(JobStatus.Running, peekJob.Status);
                Assert.Null(peekJob.CompletedAtUtc);
                Assert.False(peekJob.HasRetainedPlan);
                var peekAttempt = await peekCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == seed.Job.JobId && a.AttemptId == attemptId);
                Assert.Equal(AttemptStatus.Running, peekAttempt.Status);
                Assert.Null(peekAttempt.ClosedAtUtc);
                var peekUsage = await peekCtx.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == seed.Job.JobId);
                Assert.Equal(JobStatus.Running, peekUsage.Status);
                Assert.Null(peekUsage.CompletedAtUtc);
                Assert.Equal(0, await peekCtx.JobResults.CountAsync(r => r.JobId == seed.Job.JobId));
            }

            // Concurrent cancellation blocks on public.jobs row lock.
            var cancelTask = cancelPort.RequestCancellationAsync(seed.Job.JobId, tFinalize.AddSeconds(1));
            await WaitForLockWaitAsync(db, "FROM public.jobs", "transactionid");
            Assert.False(finalizeTask.IsCompleted);
            Assert.False(cancelTask.IsCompleted);

            // Release lock: finalization commits FIRST; cancellation observes AlreadyTerminal.
            await ExecAsync(coordinator, null, "SELECT pg_advisory_unlock(@key);", ("key", advisoryLockKey));
            lockHeld = false;

            var finalized = await finalizeTask.WaitAsync(WaitTimeout);
            var cancelled = await cancelTask.WaitAsync(WaitTimeout);

            Assert.Equal(FinalizationOutcome.Finalized, finalized.Outcome);
            Assert.Equal(JobStatus.Succeeded, finalized.Snapshot!.Status);
            Assert.Equal(InterruptionRecordOutcome.AlreadyTerminal, cancelled.Outcome);
            Assert.Equal(JobStatus.Succeeded, cancelled.Snapshot!.Status);
            Assert.Equal(JobTerminationReason.Completed, cancelled.Snapshot.CommittedTerminationReason);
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
                DROP TRIGGER IF EXISTS tr_test_pause_result_insert ON public.job_results;
                DROP FUNCTION IF EXISTS public.test_pause_before_final_commit();
                """);
        }
    }

    [Fact]
    public async Task Work_budget_exhausted_and_timeout_outcomes_match_qd041_and_round_trip_through_query_port()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 12, 30, 0, DateTimeKind.Utc);
        var problem = PersistedJobSeedBuilder.CreateSampleProblem();
        var budgetWithPlanId = Guid.NewGuid();
        var budgetNoPlanId = Guid.NewGuid();
        var timedOutWithPlanId = Guid.NewGuid();
        var timedOutNoPlanId = Guid.NewGuid();
        var explicitFailId = Guid.NewGuid();

        var budgetWithPlan = PersistedJobSeedBuilder.CreateRunningJob(t0, attemptId: budgetWithPlanId, problem: problem);
        var budgetNoPlan = PersistedJobSeedBuilder.CreateRunningJob(t0.AddSeconds(1), attemptId: budgetNoPlanId, problem: problem);
        var timedOutWithPlan = PersistedJobSeedBuilder.CreateRunningJob(t0.AddSeconds(2), attemptId: timedOutWithPlanId, problem: problem);
        var timedOutNoPlan = PersistedJobSeedBuilder.CreateRunningJob(t0.AddSeconds(3), attemptId: timedOutNoPlanId, problem: problem);
        var explicitFail = PersistedJobSeedBuilder.CreateRunningJob(t0.AddSeconds(4), attemptId: explicitFailId, problem: problem);

        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await budgetWithPlan.SaveAsync(ctx);
            await budgetNoPlan.SaveAsync(ctx);
            await timedOutWithPlan.SaveAsync(ctx);
            await timedOutNoPlan.SaveAsync(ctx);
            await explicitFail.SaveAsync(ctx);
        }

        var finalizePort = new PostgreSqlJobFinalizationPort(db.DataSource);
        var tDone = t0.AddSeconds(10);

        // 1. WorkBudgetExhausted WITH plan -> Succeeded / WorkBudgetExhausted.
        var wbePlan = PersistedJobSeedBuilder.BuildValidatedSamplePlan(problem, solverTerminationReason: SolverTerminationReason.WorkBudgetExhausted);
        var r1 = await finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            budgetWithPlan.Job.JobId, budgetWithPlanId, budgetWithPlan.Job.FenceToken,
            SolverTerminationReason.WorkBudgetExhausted, wbePlan, TimeSpan.FromMilliseconds(300),
            wbePlan.AlgorithmName, wbePlan.AlgorithmVersion, null, null, tDone));
        Assert.Equal(FinalizationOutcome.Finalized, r1.Outcome);
        Assert.Equal(JobStatus.Succeeded, r1.Snapshot!.Status);
        Assert.Equal(JobTerminationReason.WorkBudgetExhausted, r1.Snapshot.CommittedTerminationReason);
        Assert.Null(r1.Snapshot.FailureReason);

        // 2. WorkBudgetExhausted WITHOUT plan -> Failed / WorkBudgetExhausted / WorkBudgetExhaustedWithoutPlan.
        var r2 = await finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            budgetNoPlan.Job.JobId, budgetNoPlanId, budgetNoPlan.Job.FenceToken,
            SolverTerminationReason.WorkBudgetExhausted, null, TimeSpan.FromMilliseconds(150),
            PersistedJobSeedBuilder.DefaultAlgorithmName, PersistedJobSeedBuilder.DefaultAlgorithmVersion, null, "No incumbent.", tDone));
        Assert.Equal(FinalizationOutcome.Finalized, r2.Outcome);
        Assert.Equal(JobStatus.Failed, r2.Snapshot!.Status);
        Assert.Equal(JobTerminationReason.WorkBudgetExhausted, r2.Snapshot.CommittedTerminationReason);
        Assert.Equal(JobFailureReason.WorkBudgetExhaustedWithoutPlan, r2.Snapshot.FailureReason);

        // 3. Pending timeout + Completed raw plan -> TimedOut / TimedOut preserving raw Completed.
        var completedPlan = PersistedJobSeedBuilder.BuildValidatedSamplePlan(problem, solverTerminationReason: SolverTerminationReason.Completed);
        await finalizePort.RecordTimeoutAsync(new RecordTimeoutCommand(timedOutWithPlan.Job.JobId, timedOutWithPlanId, timedOutWithPlan.Job.FenceToken, tDone.AddSeconds(-1)));
        var r3 = await finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            timedOutWithPlan.Job.JobId, timedOutWithPlanId, timedOutWithPlan.Job.FenceToken,
            SolverTerminationReason.Completed, completedPlan, TimeSpan.FromSeconds(2),
            completedPlan.AlgorithmName, completedPlan.AlgorithmVersion, null, "Timeout beat completion.", tDone));
        Assert.Equal(FinalizationOutcome.Finalized, r3.Outcome);
        Assert.Equal(JobStatus.TimedOut, r3.Snapshot!.Status);
        Assert.Equal(JobTerminationReason.TimedOut, r3.Snapshot.CommittedTerminationReason);
        Assert.Equal(SolverTerminationReason.Completed, r3.Snapshot.RawSolverTerminationReason);

        // 4. Pending timeout WITHOUT plan or duration -> TimedOut with Unknown evidence.
        await finalizePort.RecordTimeoutAsync(new RecordTimeoutCommand(timedOutNoPlan.Job.JobId, timedOutNoPlanId, timedOutNoPlan.Job.FenceToken, tDone.AddSeconds(-1)));
        var r4 = await finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            timedOutNoPlan.Job.JobId, timedOutNoPlanId, timedOutNoPlan.Job.FenceToken,
            null, null, null, null, null, null, "Timed out with unknown duration.", tDone));
        Assert.Equal(FinalizationOutcome.Finalized, r4.Outcome);
        Assert.Equal(JobStatus.TimedOut, r4.Snapshot!.Status);

        // 5. Explicit ValidationBudgetExhausted failure.
        var r5 = await finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            explicitFail.Job.JobId, explicitFailId, explicitFail.Job.FenceToken,
            null, null, null, null, null, JobFailureReason.ValidationBudgetExhausted, "Validation budget elapsed.", tDone));
        Assert.Equal(FinalizationOutcome.Finalized, r5.Outcome);
        Assert.Equal(JobStatus.Failed, r5.Snapshot!.Status);
        Assert.Equal(JobFailureReason.ValidationBudgetExhausted, r5.Snapshot.FailureReason);

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var queryPort = new PostgreSqlJobQueryPort(verifyCtx);

        var q1 = await queryPort.GetCommittedResultAsync(budgetWithPlan.Job.JobId);
        Assert.Equal(CommittedJobResultAvailability.Available, q1.Availability);
        Assert.Equal(JobTerminationReason.WorkBudgetExhausted, q1.CommittedTerminationReason);

        var q2 = await queryPort.GetCommittedResultAsync(budgetNoPlan.Job.JobId);
        Assert.Equal(CommittedJobResultAvailability.TerminalWithoutPlan, q2.Availability);
        Assert.Equal(JobFailureReason.WorkBudgetExhaustedWithoutPlan, q2.FailureReason);

        var q3 = await queryPort.GetCommittedResultAsync(timedOutWithPlan.Job.JobId);
        Assert.Equal(CommittedJobResultAvailability.Available, q3.Availability);
        Assert.Equal(JobStatus.TimedOut, q3.Result!.Status);
        Assert.Equal(JobTerminationReason.TimedOut, q3.Result.CommittedTerminationReason);
        Assert.Equal(SolverTerminationReason.Completed, q3.Result.RawSolverTerminationReason);

        var u4 = await queryPort.GetUsageAuditAsync(timedOutNoPlan.Job.JobId);
        Assert.Equal(SolverExecutionEvidence.Unknown, Assert.Single(u4!.Attempts).ExecutionEvidence);
        Assert.Null(Assert.Single(u4.Attempts).ExecutionDuration);

        var u5 = await queryPort.GetUsageAuditAsync(explicitFail.Job.JobId);
        Assert.Equal(JobFailureReason.ValidationBudgetExhausted, u5!.FailureReason);
    }

    [Fact]
    public async Task Infrastructure_interruption_progresses_retry_backoff_aligns_usage_d3_and_exhausts_on_attempt_three()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 12, 35, 0, DateTimeKind.Utc);
        var attempt1 = Guid.NewGuid();
        var eligibleJob = PersistedJobSeedBuilder.CreateRunningJob(t0, attemptId: attempt1);
        var preStartAttempt1 = Guid.NewGuid();
        var ineligibleJob = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(t0.AddSeconds(1), attemptId: preStartAttempt1);
        var interruptedAttempt = Guid.NewGuid();
        var interruptedJob = PersistedJobSeedBuilder.CreateRunningJob(t0.AddSeconds(2), attemptId: interruptedAttempt);

        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await eligibleJob.SaveAsync(ctx);
            await ineligibleJob.SaveAsync(ctx);
            await interruptedJob.SaveAsync(ctx);
        }

        var clock = new ControlledTimeProvider(new DateTimeOffset(t0, TimeSpan.Zero));
        var leasePort = new PostgreSqlJobExecutionLeasePort(db.DataSource, clock);
        var cancelPort = new PostgreSqlJobCancellationPort(db.DataSource, clock);
        var finalizePort = new PostgreSqlJobFinalizationPort(db.DataSource, clock);

        // Pending interruption blocks RecordInfrastructureInterruptionAsync.
        await cancelPort.RequestCancellationAsync(interruptedJob.Job.JobId, t0.AddSeconds(5));
        var blocked = await finalizePort.RecordInfrastructureInterruptionAsync(new InfrastructureInterruptionCommand(
            interruptedJob.Job.JobId, interruptedAttempt, interruptedJob.Job.FenceToken,
            SolverExecutionEvidence.Unknown, null, "Host shutting down.", t0.AddSeconds(6)));
        Assert.Equal(InfrastructureInterruptionOutcome.BlockedByPendingInterruption, blocked.Outcome);

        // Eligible job: Attempt 1 -> 1s backoff (usage status = Queued per D3).
        var tFail1 = t0.AddSeconds(10);
        var fail1 = await finalizePort.RecordInfrastructureInterruptionAsync(new InfrastructureInterruptionCommand(
            eligibleJob.Job.JobId, attempt1, eligibleJob.Job.FenceToken,
            SolverExecutionEvidence.Unknown, null, "Transient disconnect 1.", tFail1));
        Assert.Equal(InfrastructureInterruptionOutcome.RetryScheduled, fail1.Outcome);
        Assert.Equal(tFail1.Add(JobExecutionPolicy.FirstRetryDelay), fail1.NextAttemptAtUtc);
        Assert.Equal(JobStatus.Queued, fail1.Snapshot!.Status);
        Assert.True(fail1.Snapshot.IsUsageEligible);

        await using (var checkCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var usage = await checkCtx.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == eligibleJob.Job.JobId);
            Assert.Equal(JobStatus.Queued, usage.Status);
            Assert.Null(usage.CompletedAtUtc);
            var queryPort = new PostgreSqlJobQueryPort(checkCtx);
            Assert.NotNull(await queryPort.GetUsageAuditAsync(eligibleJob.Job.JobId));
        }

        // Push other jobs out of claim queue by cancelling interruptedJob after closing or setting later due times on ineligibleJob.
        await using (var conn = await db.OpenConnectionAsync())
        {
            await ExecAsync(conn, null, "UPDATE public.jobs SET next_attempt_at_utc = @later WHERE job_id = @id;", ("later", t0.AddHours(1)), ("id", ineligibleJob.Job.JobId));
        }

        // Claim attempt 2 (due at tFail1 + 1s), start, fail -> 5s backoff.
        var attempt2 = Guid.NewGuid();
        var claim2 = await leasePort.TryClaimNextAsync(new ClaimAttemptCommand(attempt2, tFail1.AddSeconds(1)));
        Assert.True(claim2.IsClaimed);
        Assert.Equal(eligibleJob.Job.JobId, claim2.Lease!.JobId);
        Assert.Equal(2, claim2.Lease.AttemptNumber);
        Assert.True(claim2.Lease.IsUsageEligible);

        var tStart2 = tFail1.AddSeconds(2);
        Assert.Equal(CommitStartOutcome.Started, (await leasePort.CommitComputationStartAsync(
            new CommitStartCommand(eligibleJob.Job.JobId, attempt2, claim2.Lease.FenceToken, "Algo", "1.0.0", tStart2))).Outcome);

        var tFail2 = tStart2.AddSeconds(1);
        var fail2 = await finalizePort.RecordInfrastructureInterruptionAsync(new InfrastructureInterruptionCommand(
            eligibleJob.Job.JobId, attempt2, claim2.Lease.FenceToken,
            SolverExecutionEvidence.Unknown, null, "Transient disconnect 2.", tFail2));
        Assert.Equal(InfrastructureInterruptionOutcome.RetryScheduled, fail2.Outcome);
        Assert.Equal(tFail2.Add(JobExecutionPolicy.SecondRetryDelay), fail2.NextAttemptAtUtc);

        // Claim attempt 3 (due at tFail2 + 5s), start, fail -> ExhaustedAndFailed.
        var attempt3 = Guid.NewGuid();
        var claim3 = await leasePort.TryClaimNextAsync(new ClaimAttemptCommand(attempt3, tFail2.AddSeconds(5)));
        Assert.True(claim3.IsClaimed);
        Assert.Equal(3, claim3.Lease!.AttemptNumber);

        var tStart3 = tFail2.AddSeconds(6);
        Assert.Equal(CommitStartOutcome.Started, (await leasePort.CommitComputationStartAsync(
            new CommitStartCommand(eligibleJob.Job.JobId, attempt3, claim3.Lease.FenceToken, "Algo", "1.0.0", tStart3))).Outcome);

        var tFail3 = tStart3.AddSeconds(1);
        var fail3 = await finalizePort.RecordInfrastructureInterruptionAsync(new InfrastructureInterruptionCommand(
            eligibleJob.Job.JobId, attempt3, claim3.Lease.FenceToken,
            SolverExecutionEvidence.Executed, TimeSpan.FromMilliseconds(50), "Transient disconnect 3.", tFail3));
        Assert.Equal(InfrastructureInterruptionOutcome.ExhaustedAndFailed, fail3.Outcome);
        Assert.Null(fail3.NextAttemptAtUtc);
        Assert.Equal(JobStatus.Failed, fail3.Snapshot!.Status);
        Assert.Equal(JobFailureReason.InfrastructureRetriesExhausted, fail3.Snapshot.FailureReason);
        Assert.True(fail3.Snapshot.IsUsageEligible);

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var usageAudit = await new PostgreSqlJobQueryPort(verifyCtx).GetUsageAuditAsync(eligibleJob.Job.JobId);
        Assert.NotNull(usageAudit);
        Assert.Equal(JobStatus.Failed, usageAudit!.Status);
        Assert.Equal(JobFailureReason.InfrastructureRetriesExhausted, usageAudit.FailureReason);
        Assert.Equal(eligibleJob.Job.InitialStartCommittedAtUtc, usageAudit.InitialStartCommittedAtUtc);
        Assert.Equal(3, usageAudit.Attempts.Count);
        Assert.All(usageAudit.Attempts, static a => Assert.Equal(AttemptStatus.InfrastructureInterrupted, a.Status));

        // Pre-start infrastructure interruption keeps 0 usage rows and NotStarted evidence.
        var preFail = await finalizePort.RecordInfrastructureInterruptionAsync(new InfrastructureInterruptionCommand(
            ineligibleJob.Job.JobId, preStartAttempt1, ineligibleJob.Job.FenceToken,
            SolverExecutionEvidence.NotStarted, null, "Pre-start crash.", t0.AddSeconds(10)));
        Assert.Equal(InfrastructureInterruptionOutcome.RetryScheduled, preFail.Outcome);
        Assert.False(preFail.Snapshot!.IsUsageEligible);
        Assert.Equal(0, await verifyCtx.JobUsageRecords.CountAsync(u => u.JobId == ineligibleJob.Job.JobId));
    }

    [Fact]
    public async Task Elapsed_wait_lease_expiry_and_stale_owners_are_rejected_without_partial_writes()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 12, 40, 0, DateTimeKind.Utc);
        var attempt1 = Guid.NewGuid();
        var seed1 = PersistedJobSeedBuilder.CreateRunningJob(t0, attemptId: attempt1);
        var attempt2 = Guid.NewGuid();
        var seed2 = PersistedJobSeedBuilder.CreateRunningJob(t0.AddSeconds(1), attemptId: attempt2);
        var attempt3 = Guid.NewGuid();
        var seed3 = PersistedJobSeedBuilder.CreateRunningJob(t0.AddSeconds(2), attemptId: attempt3);
        var attempt4 = Guid.NewGuid();
        var seed4 = PersistedJobSeedBuilder.CreateRunningJob(t0.AddSeconds(3), attemptId: attempt4);

        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed1.SaveAsync(ctx);
            await seed2.SaveAsync(ctx);
            await seed3.SaveAsync(ctx);
            await seed4.SaveAsync(ctx);
        }

        // Case 1: RecordTimeoutAsync crosses expiry while blocked on public.jobs row lock.
        var clock1 = new ControlledTimeProvider(new DateTimeOffset(seed1.Job.LeaseExpiresAtUtc!.Value.AddSeconds(-1), TimeSpan.Zero));
        var port1 = new PostgreSqlJobFinalizationPort(db.DataSource, clock1);
        await using (var lockScope = await db.BeginTransactionScopeAsync())
        {
            await ExecAsync(lockScope.Connection, lockScope.Transaction, "SELECT job_id FROM public.jobs WHERE job_id = @id FOR UPDATE;", ("id", seed1.Job.JobId));
            var task = port1.RecordTimeoutAsync(new RecordTimeoutCommand(seed1.Job.JobId, attempt1, seed1.Job.FenceToken, clock1.GetUtcNow().UtcDateTime));
            await WaitForLockWaitAsync(db, "FROM public.jobs", "transactionid");
            clock1.Advance(TimeSpan.FromSeconds(2));
            await lockScope.RollbackAsync();
            Assert.Equal(InterruptionRecordOutcome.FenceOrLeaseInvalid, (await task.WaitAsync(WaitTimeout)).Outcome);
        }

        // Case 2: FinalizeTerminalOutcomeAsync crosses expiry while blocked on job_usage_records update (rolls back jobs + attempts too).
        var clock2 = new ControlledTimeProvider(new DateTimeOffset(seed2.Job.LeaseExpiresAtUtc!.Value.AddSeconds(-1), TimeSpan.Zero));
        var port2 = new PostgreSqlJobFinalizationPort(db.DataSource, clock2);
        var plan2 = PersistedJobSeedBuilder.BuildValidatedSamplePlan(PersistedJobSeedBuilder.CreateSampleProblem());
        await using (var lockScope = await db.BeginTransactionScopeAsync())
        {
            await ExecAsync(lockScope.Connection, lockScope.Transaction, "SELECT job_id FROM public.job_usage_records WHERE job_id = @id FOR UPDATE;", ("id", seed2.Job.JobId));
            var task = port2.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
                seed2.Job.JobId, attempt2, seed2.Job.FenceToken, SolverTerminationReason.Completed, plan2,
                TimeSpan.FromMilliseconds(100), plan2.AlgorithmName, plan2.AlgorithmVersion, null, null, clock2.GetUtcNow().UtcDateTime));
            await WaitForLockWaitAsync(db, "UPDATE public.job_usage_records", "transactionid");
            clock2.Advance(TimeSpan.FromSeconds(2));
            await lockScope.RollbackAsync();
            Assert.Equal(FinalizationOutcome.FenceOrLeaseInvalid, (await task.WaitAsync(WaitTimeout)).Outcome);
        }

        // Case 3: RecordInfrastructureInterruptionAsync crosses expiry while blocked on job_attempts row lock.
        var clock3 = new ControlledTimeProvider(new DateTimeOffset(seed3.Job.LeaseExpiresAtUtc!.Value.AddSeconds(-1), TimeSpan.Zero));
        var port3 = new PostgreSqlJobFinalizationPort(db.DataSource, clock3);
        await using (var lockScope = await db.BeginTransactionScopeAsync())
        {
            await ExecAsync(lockScope.Connection, lockScope.Transaction, "SELECT attempt_id FROM public.job_attempts WHERE job_id = @jobId AND attempt_id = @attemptId FOR UPDATE;", ("jobId", seed3.Job.JobId), ("attemptId", attempt3));
            var task = port3.RecordInfrastructureInterruptionAsync(new InfrastructureInterruptionCommand(
                seed3.Job.JobId, attempt3, seed3.Job.FenceToken, SolverExecutionEvidence.Unknown, null, "Wait expired.", clock3.GetUtcNow().UtcDateTime));
            await WaitForLockWaitAsync(db, "FROM public.job_attempts", "transactionid");
            clock3.Advance(TimeSpan.FromSeconds(2));
            await lockScope.RollbackAsync();
            Assert.Equal(InfrastructureInterruptionOutcome.FenceOrLeaseInvalid, (await task.WaitAsync(WaitTimeout)).Outcome);
        }

        // Case 4: RequestCancellationAsync crosses expiry while blocked on jobs lock -> converges immediately!
        var clock4 = new ControlledTimeProvider(new DateTimeOffset(seed4.Job.LeaseExpiresAtUtc!.Value.AddSeconds(-1), TimeSpan.Zero));
        var cancelPort4 = new PostgreSqlJobCancellationPort(db.DataSource, clock4);
        await using (var lockScope = await db.BeginTransactionScopeAsync())
        {
            await ExecAsync(lockScope.Connection, lockScope.Transaction, "SELECT job_id FROM public.jobs WHERE job_id = @id FOR UPDATE;", ("id", seed4.Job.JobId));
            var task = cancelPort4.RequestCancellationAsync(seed4.Job.JobId, clock4.GetUtcNow().UtcDateTime);
            await WaitForLockWaitAsync(db, "FROM public.jobs", "transactionid");
            clock4.Advance(TimeSpan.FromSeconds(2));
            await lockScope.RollbackAsync();
            Assert.Equal(InterruptionRecordOutcome.FinalizedImmediately, (await task.WaitAsync(WaitTimeout)).Outcome);
        }

        // Stale fence / wrong attempt / fence <= 0 / unknown job checks.
        var plainPort = new PostgreSqlJobFinalizationPort(db.DataSource);
        Assert.Equal(InterruptionRecordOutcome.FenceOrLeaseInvalid, (await plainPort.RecordTimeoutAsync(new RecordTimeoutCommand(seed1.Job.JobId, attempt1, 0, t0))).Outcome);
        Assert.Equal(InterruptionRecordOutcome.FenceOrLeaseInvalid, (await plainPort.RecordTimeoutAsync(new RecordTimeoutCommand(seed1.Job.JobId, attempt1, seed1.Job.FenceToken + 5, t0))).Outcome);
        Assert.Equal(InterruptionRecordOutcome.NotFound, (await plainPort.RecordTimeoutAsync(new RecordTimeoutCommand(Guid.NewGuid(), attempt1, 1, t0))).Outcome);
        Assert.Equal(FinalizationOutcome.FenceOrLeaseInvalid, (await plainPort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(seed1.Job.JobId, attempt1, 0, null, null, null, null, null, JobFailureReason.SolverFailed, null, t0))).Outcome);
        Assert.Equal(FinalizationOutcome.FenceOrLeaseInvalid, (await plainPort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(seed1.Job.JobId, Guid.NewGuid(), seed1.Job.FenceToken, null, null, null, null, null, JobFailureReason.SolverFailed, null, t0))).Outcome);
        Assert.Equal(FinalizationOutcome.NotFound, (await plainPort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(Guid.NewGuid(), attempt1, 1, null, null, null, null, null, JobFailureReason.SolverFailed, null, t0))).Outcome);
        Assert.Equal(InfrastructureInterruptionOutcome.FenceOrLeaseInvalid, (await plainPort.RecordInfrastructureInterruptionAsync(new InfrastructureInterruptionCommand(seed1.Job.JobId, attempt1, 0, SolverExecutionEvidence.Unknown, null, null, t0))).Outcome);
        Assert.Equal(InfrastructureInterruptionOutcome.NotFound, (await plainPort.RecordInfrastructureInterruptionAsync(new InfrastructureInterruptionCommand(Guid.NewGuid(), attempt1, 1, SolverExecutionEvidence.Unknown, null, null, t0))).Outcome);

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        foreach (var id in new[] { seed1.Job.JobId, seed2.Job.JobId, seed3.Job.JobId })
        {
            var job = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == id);
            Assert.Equal(JobStatus.Running, job.Status);
            Assert.Null(job.PendingInterruptionKind);
            Assert.False(job.HasRetainedPlan);
            Assert.Equal(0, await verifyCtx.JobResults.CountAsync(r => r.JobId == id));
        }

        var job4 = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed4.Job.JobId);
        Assert.Equal(JobStatus.Cancelled, job4.Status);
    }

    [Fact]
    public async Task Invalid_plan_evidence_and_metadata_conflicts_throw_and_leave_job_recoverable_d2()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 12, 45, 0, DateTimeKind.Utc);
        var problem = PersistedJobSeedBuilder.CreateSampleProblem();
        var otherProblem = PersistedJobSeedBuilder.CreateSampleProblem(material: "Aluminum");
        var attemptId = Guid.NewGuid();
        var seed = PersistedJobSeedBuilder.CreateRunningJob(t0, attemptId: attemptId, problem: problem);
        var unstartedAttemptId = Guid.NewGuid();
        var unstarted = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(t0.AddSeconds(1), attemptId: unstartedAttemptId, problem: problem);

        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(ctx);
            await unstarted.SaveAsync(ctx);
        }

        var finalizePort = new PostgreSqlJobFinalizationPort(db.DataSource);
        var tNow = t0.AddSeconds(5);

        // Wrong problem plan fails CuttingPlanValidator / PlanMatchesProblem check.
        var mismatchedPlan = PersistedJobSeedBuilder.BuildValidatedSamplePlan(otherProblem);
        await Assert.ThrowsAsync<InvalidOperationException>(() => finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            seed.Job.JobId, attemptId, seed.Job.FenceToken, SolverTerminationReason.Completed, mismatchedPlan,
            TimeSpan.FromMilliseconds(10), mismatchedPlan.AlgorithmName, mismatchedPlan.AlgorithmVersion, null, null, tNow)));

        // Raw reason mismatch with plan.SolverTerminationReason.
        var validPlan = PersistedJobSeedBuilder.BuildValidatedSamplePlan(problem, solverTerminationReason: SolverTerminationReason.Completed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            seed.Job.JobId, attemptId, seed.Job.FenceToken, SolverTerminationReason.WorkBudgetExhausted, validPlan,
            TimeSpan.FromMilliseconds(10), validPlan.AlgorithmName, validPlan.AlgorithmVersion, null, null, tNow)));

        // Completed without plan.
        await Assert.ThrowsAsync<InvalidOperationException>(() => finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            seed.Job.JobId, attemptId, seed.Job.FenceToken, SolverTerminationReason.Completed, null,
            TimeSpan.FromMilliseconds(10), validPlan.AlgorithmName, validPlan.AlgorithmVersion, null, null, tNow)));

        // Explicit failure with plan.
        await Assert.ThrowsAsync<InvalidOperationException>(() => finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            seed.Job.JobId, attemptId, seed.Job.FenceToken, null, validPlan,
            TimeSpan.FromMilliseconds(10), validPlan.AlgorithmName, validPlan.AlgorithmVersion, JobFailureReason.SolverFailed, null, tNow)));

        // Algorithm metadata conflict with started attempt.
        await Assert.ThrowsAsync<InvalidOperationException>(() => finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            seed.Job.JobId, attemptId, seed.Job.FenceToken, SolverTerminationReason.Completed, validPlan,
            TimeSpan.FromMilliseconds(10), "DifferentAlgo", validPlan.AlgorithmVersion, null, null, tNow)));

        // Negative execution duration.
        await Assert.ThrowsAsync<InvalidOperationException>(() => finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            seed.Job.JobId, attemptId, seed.Job.FenceToken, SolverTerminationReason.Completed, validPlan,
            TimeSpan.FromMilliseconds(-1), validPlan.AlgorithmName, validPlan.AlgorithmVersion, null, null, tNow)));

        // Unstarted attempt cannot report raw reason or plan.
        await Assert.ThrowsAsync<InvalidOperationException>(() => finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            unstarted.Job.JobId, unstartedAttemptId, unstarted.Job.FenceToken, SolverTerminationReason.Completed, validPlan,
            null, validPlan.AlgorithmName, validPlan.AlgorithmVersion, null, null, tNow)));

        // Infrastructure interruption evidence mismatches.
        await Assert.ThrowsAsync<InvalidOperationException>(() => finalizePort.RecordInfrastructureInterruptionAsync(new InfrastructureInterruptionCommand(
            seed.Job.JobId, attemptId, seed.Job.FenceToken, SolverExecutionEvidence.NotStarted, null, null, tNow)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => finalizePort.RecordInfrastructureInterruptionAsync(new InfrastructureInterruptionCommand(
            seed.Job.JobId, attemptId, seed.Job.FenceToken, SolverExecutionEvidence.Unknown, TimeSpan.FromMilliseconds(5), null, tNow)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => finalizePort.RecordInfrastructureInterruptionAsync(new InfrastructureInterruptionCommand(
            unstarted.Job.JobId, unstartedAttemptId, unstarted.Job.FenceToken, SolverExecutionEvidence.Unknown, null, null, tNow)));

        // Both jobs remain completely unmutated and recoverable.
        var recovered = await finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            seed.Job.JobId, attemptId, seed.Job.FenceToken, SolverTerminationReason.Completed, validPlan,
            TimeSpan.FromMilliseconds(25), validPlan.AlgorithmName, validPlan.AlgorithmVersion, null, null, tNow.AddSeconds(1)));
        Assert.Equal(FinalizationOutcome.Finalized, recovered.Outcome);
        Assert.Equal(JobStatus.Succeeded, recovered.Snapshot!.Status);
    }

    [Fact]
    public async Task FinalizeTerminalOutcomeAsync_rejects_inconsistent_attempt_count_without_committing_writes()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 12, 47, 0, DateTimeKind.Utc);
        var problem = PersistedJobSeedBuilder.CreateSampleProblem();
        var attemptId = Guid.NewGuid();
        var seed = PersistedJobSeedBuilder.CreateRunningJob(t0, attemptId: attemptId, problem: problem);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(ctx);
        }

        // Corrupt jobs.attempt_count so it disagrees with the active job_attempts.attempt_number (both stay within CHECK 1..3).
        await using (var conn = await db.OpenConnectionAsync())
        {
            await ExecAsync(
                conn,
                null,
                "UPDATE public.jobs SET attempt_count = 2 WHERE job_id = @id;",
                ("id", seed.Job.JobId));
        }

        var plan = PersistedJobSeedBuilder.BuildValidatedSamplePlan(problem, solverTerminationReason: SolverTerminationReason.Completed);
        var clock = new ControlledTimeProvider(new DateTimeOffset(t0, TimeSpan.Zero));
        var finalizePort = new PostgreSqlJobFinalizationPort(db.DataSource, clock);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            seed.Job.JobId,
            attemptId,
            seed.Job.FenceToken,
            SolverTerminationReason.Completed,
            plan,
            TimeSpan.FromMilliseconds(15),
            plan.AlgorithmName,
            plan.AlgorithmVersion,
            FailureReason: null,
            FailureDetail: null,
            UtcNow: t0.AddSeconds(5))));
        Assert.Contains("attempt count 2 disagrees with active attempt number 1", ex.Message, StringComparison.Ordinal);

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var job = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
        Assert.Equal(JobStatus.Running, job.Status);
        Assert.Null(job.CompletedAtUtc);
        Assert.Null(job.CommittedTerminationReason);
        Assert.Equal(attemptId, job.ActiveAttemptId);
        Assert.False(job.HasRetainedPlan);

        var attempt = await verifyCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == seed.Job.JobId && a.AttemptId == attemptId);
        Assert.Equal(AttemptStatus.Running, attempt.Status);
        Assert.Null(attempt.ClosedAtUtc);

        var usage = await verifyCtx.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == seed.Job.JobId);
        Assert.Equal(JobStatus.Running, usage.Status);
        Assert.Null(usage.CompletedAtUtc);

        Assert.Equal(0, await verifyCtx.JobResults.CountAsync(r => r.JobId == seed.Job.JobId));
    }

    [Fact]
    public async Task RequestCancellationAsync_rejects_inconsistent_attempt_count_without_committing_writes()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 12, 48, 0, DateTimeKind.Utc);
        var attemptId = Guid.NewGuid();
        var seed = PersistedJobSeedBuilder.CreateRunningJob(t0, attemptId: attemptId);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(ctx);
        }

        // Corrupt jobs.attempt_count so it disagrees with the open job_attempts.attempt_number (both stay within CHECK 1..3).
        await using (var conn = await db.OpenConnectionAsync())
        {
            await ExecAsync(
                conn,
                null,
                "UPDATE public.jobs SET attempt_count = 2 WHERE job_id = @id;",
                ("id", seed.Job.JobId));
        }

        var clock = new ControlledTimeProvider(new DateTimeOffset(t0, TimeSpan.Zero));
        var cancelPort = new PostgreSqlJobCancellationPort(db.DataSource, clock);
        var afterExpiry = seed.Job.LeaseExpiresAtUtc!.Value.AddSeconds(1);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => cancelPort.RequestCancellationAsync(seed.Job.JobId, afterExpiry));
        Assert.Contains("attempt count 2 disagrees with active attempt number 1", ex.Message, StringComparison.Ordinal);

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var job = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
        Assert.Equal(JobStatus.Running, job.Status);
        Assert.Null(job.PendingInterruptionKind);
        Assert.Null(job.CompletedAtUtc);
        Assert.Null(job.CommittedTerminationReason);
        Assert.Equal(attemptId, job.ActiveAttemptId);
        Assert.Equal(seed.Job.FenceToken, job.FenceToken);

        var attempt = await verifyCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == seed.Job.JobId && a.AttemptId == attemptId);
        Assert.Equal(AttemptStatus.Running, attempt.Status);
        Assert.Null(attempt.ClosedAtUtc);

        var usage = await verifyCtx.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == seed.Job.JobId);
        Assert.Equal(JobStatus.Running, usage.Status);
        Assert.Null(usage.CompletedAtUtc);
        Assert.Null(usage.CommittedTerminationReason);
    }

    [Fact]
    public async Task Commit_faults_roll_back_atomically_for_every_terminal_outcome_and_recover_on_retry()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 12, 50, 0, DateTimeKind.Utc);
        var problem = PersistedJobSeedBuilder.CreateSampleProblem();
        var planCompleted = PersistedJobSeedBuilder.BuildValidatedSamplePlan(problem, solverTerminationReason: SolverTerminationReason.Completed);

        var succeededSeed = PersistedJobSeedBuilder.CreateRunningJob(t0, problem: problem);
        var failedSeed = PersistedJobSeedBuilder.CreateRunningJob(t0.AddSeconds(1), problem: problem);
        var cancelledSeed = PersistedJobSeedBuilder.CreateRunningJob(t0.AddSeconds(2), problem: problem);
        var timedOutSeed = PersistedJobSeedBuilder.CreateRunningJob(t0.AddSeconds(3), problem: problem);
        var leaseFreeCancelSeed = PersistedJobSeedBuilder.CreateRetryPendingJob(t0.AddSeconds(4), priorAttemptStarted: true, problem: problem);
        var exhaustedSeed = PersistedJobSeedBuilder.CreateRunningJob(t0.AddSeconds(5), problem: problem);

        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await succeededSeed.SaveAsync(ctx);
            await failedSeed.SaveAsync(ctx);
            await cancelledSeed.SaveAsync(ctx);
            await timedOutSeed.SaveAsync(ctx);
            await leaseFreeCancelSeed.SaveAsync(ctx);
            await exhaustedSeed.SaveAsync(ctx);
        }

        // Advance exhaustedSeed's active attempt to attempt_number = 3 so infrastructure interruption triggers ExhaustedAndFailed.
        await using (var conn = await db.OpenConnectionAsync())
        {
            await ExecAsync(
                conn,
                null,
                """
                UPDATE public.job_attempts SET attempt_number = 3 WHERE job_id = @id;
                UPDATE public.jobs SET attempt_count = 3 WHERE job_id = @id;
                """,
                ("id", exhaustedSeed.Job.JobId));
        }

        var finalizePort = new PostgreSqlJobFinalizationPort(db.DataSource);
        var cancelPort = new PostgreSqlJobCancellationPort(db.DataSource);

        await cancelPort.RequestCancellationAsync(cancelledSeed.Job.JobId, t0.AddSeconds(6));
        await finalizePort.RecordTimeoutAsync(new RecordTimeoutCommand(
            timedOutSeed.Job.JobId, timedOutSeed.Job.ActiveAttemptId!.Value, timedOutSeed.Job.FenceToken, t0.AddSeconds(6)));

        await using var faultConn = await db.OpenConnectionAsync();

        // Install a BEFORE INSERT fault on job_results (for plan-retaining outcomes) and verify Succeeded, Cancelled, TimedOut roll back cleanly.
        await ExecAsync(
            faultConn,
            null,
            """
            CREATE OR REPLACE FUNCTION public.test_fail_tx()
            RETURNS trigger AS $$
            BEGIN
                RAISE EXCEPTION 'Simulated finalization failure' USING ERRCODE = '40001';
            END;
            $$ LANGUAGE plpgsql;

            CREATE TRIGGER tr_test_fail_result_insert
            BEFORE INSERT ON public.job_results
            FOR EACH ROW
            EXECUTE FUNCTION public.test_fail_tx();
            """);

        var tNow = t0.AddSeconds(10);
        await AssertRollbackAsync(() => finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            succeededSeed.Job.JobId, succeededSeed.Job.ActiveAttemptId!.Value, succeededSeed.Job.FenceToken,
            SolverTerminationReason.Completed, planCompleted, TimeSpan.FromMilliseconds(10),
            planCompleted.AlgorithmName, planCompleted.AlgorithmVersion, null, null, tNow)),
            db, succeededSeed.Job.JobId, JobStatus.Running, AttemptStatus.Running);

        await AssertRollbackAsync(() => finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            cancelledSeed.Job.JobId, cancelledSeed.Job.ActiveAttemptId!.Value, cancelledSeed.Job.FenceToken,
            SolverTerminationReason.Completed, planCompleted, TimeSpan.FromMilliseconds(10),
            planCompleted.AlgorithmName, planCompleted.AlgorithmVersion, null, null, tNow)),
            db, cancelledSeed.Job.JobId, JobStatus.Running, AttemptStatus.Running);

        await AssertRollbackAsync(() => finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            timedOutSeed.Job.JobId, timedOutSeed.Job.ActiveAttemptId!.Value, timedOutSeed.Job.FenceToken,
            SolverTerminationReason.Completed, planCompleted, TimeSpan.FromMilliseconds(10),
            planCompleted.AlgorithmName, planCompleted.AlgorithmVersion, null, null, tNow)),
            db, timedOutSeed.Job.JobId, JobStatus.Running, AttemptStatus.Running);

        await ExecAsync(faultConn, null, "DROP TRIGGER tr_test_fail_result_insert ON public.job_results;");

        // Install a DEFERRABLE INITIALLY DEFERRED commit-time fault on job_usage_records for ALL 6 outcomes.
        await ExecAsync(
            faultConn,
            null,
            """
            CREATE CONSTRAINT TRIGGER tr_test_fail_usage_commit
            AFTER UPDATE ON public.job_usage_records
            DEFERRABLE INITIALLY DEFERRED
            FOR EACH ROW
            EXECUTE FUNCTION public.test_fail_tx();
            """);

        await AssertRollbackAsync(() => finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            succeededSeed.Job.JobId, succeededSeed.Job.ActiveAttemptId!.Value, succeededSeed.Job.FenceToken,
            SolverTerminationReason.Completed, planCompleted, TimeSpan.FromMilliseconds(10),
            planCompleted.AlgorithmName, planCompleted.AlgorithmVersion, null, null, tNow)),
            db, succeededSeed.Job.JobId, JobStatus.Running, AttemptStatus.Running);

        await AssertRollbackAsync(() => finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            failedSeed.Job.JobId, failedSeed.Job.ActiveAttemptId!.Value, failedSeed.Job.FenceToken,
            null, null, null, null, null, JobFailureReason.SolverFailed, "Solver crashed.", tNow)),
            db, failedSeed.Job.JobId, JobStatus.Running, AttemptStatus.Running);

        await AssertRollbackAsync(() => finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            cancelledSeed.Job.JobId, cancelledSeed.Job.ActiveAttemptId!.Value, cancelledSeed.Job.FenceToken,
            SolverTerminationReason.Completed, planCompleted, TimeSpan.FromMilliseconds(10),
            planCompleted.AlgorithmName, planCompleted.AlgorithmVersion, null, null, tNow)),
            db, cancelledSeed.Job.JobId, JobStatus.Running, AttemptStatus.Running);

        await AssertRollbackAsync(() => finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            timedOutSeed.Job.JobId, timedOutSeed.Job.ActiveAttemptId!.Value, timedOutSeed.Job.FenceToken,
            SolverTerminationReason.Completed, planCompleted, TimeSpan.FromMilliseconds(10),
            planCompleted.AlgorithmName, planCompleted.AlgorithmVersion, null, null, tNow)),
            db, timedOutSeed.Job.JobId, JobStatus.Running, AttemptStatus.Running);

        await AssertRollbackAsync(() => cancelPort.RequestCancellationAsync(leaseFreeCancelSeed.Job.JobId, tNow),
            db, leaseFreeCancelSeed.Job.JobId, JobStatus.Queued, AttemptStatus.InfrastructureInterrupted);

        await AssertRollbackAsync(() => finalizePort.RecordInfrastructureInterruptionAsync(new InfrastructureInterruptionCommand(
            exhaustedSeed.Job.JobId, exhaustedSeed.Job.ActiveAttemptId!.Value, exhaustedSeed.Job.FenceToken,
            SolverExecutionEvidence.Unknown, null, "Final crash.", tNow)),
            db, exhaustedSeed.Job.JobId, JobStatus.Running, AttemptStatus.Running);

        // Remove fault trigger and verify EVERY outcome recovers cleanly on retry.
        await ExecAsync(
            faultConn,
            null,
            """
            DROP TRIGGER tr_test_fail_usage_commit ON public.job_usage_records;
            DROP FUNCTION public.test_fail_tx();
            """);

        var tRetry = tNow.AddSeconds(1);
        Assert.Equal(JobStatus.Succeeded, (await finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            succeededSeed.Job.JobId, succeededSeed.Job.ActiveAttemptId!.Value, succeededSeed.Job.FenceToken,
            SolverTerminationReason.Completed, planCompleted, TimeSpan.FromMilliseconds(10),
            planCompleted.AlgorithmName, planCompleted.AlgorithmVersion, null, null, tRetry))).Snapshot!.Status);
        Assert.Equal(JobStatus.Failed, (await finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            failedSeed.Job.JobId, failedSeed.Job.ActiveAttemptId!.Value, failedSeed.Job.FenceToken,
            null, null, null, null, null, JobFailureReason.SolverFailed, "Solver crashed.", tRetry))).Snapshot!.Status);
        Assert.Equal(JobStatus.Cancelled, (await finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            cancelledSeed.Job.JobId, cancelledSeed.Job.ActiveAttemptId!.Value, cancelledSeed.Job.FenceToken,
            SolverTerminationReason.Completed, planCompleted, TimeSpan.FromMilliseconds(10),
            planCompleted.AlgorithmName, planCompleted.AlgorithmVersion, null, null, tRetry))).Snapshot!.Status);
        Assert.Equal(JobStatus.TimedOut, (await finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            timedOutSeed.Job.JobId, timedOutSeed.Job.ActiveAttemptId!.Value, timedOutSeed.Job.FenceToken,
            SolverTerminationReason.Completed, planCompleted, TimeSpan.FromMilliseconds(10),
            planCompleted.AlgorithmName, planCompleted.AlgorithmVersion, null, null, tRetry))).Snapshot!.Status);
        Assert.Equal(InterruptionRecordOutcome.FinalizedImmediately, (await cancelPort.RequestCancellationAsync(leaseFreeCancelSeed.Job.JobId, tRetry)).Outcome);
        Assert.Equal(InfrastructureInterruptionOutcome.ExhaustedAndFailed, (await finalizePort.RecordInfrastructureInterruptionAsync(new InfrastructureInterruptionCommand(
            exhaustedSeed.Job.JobId, exhaustedSeed.Job.ActiveAttemptId!.Value, exhaustedSeed.Job.FenceToken,
            SolverExecutionEvidence.Unknown, null, "Final crash.", tRetry))).Outcome);
    }

    [Fact]
    public async Task Nul_and_backslash_metadata_round_trips_and_input_guards_reject_invalid_arguments()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        const string owner = "owner\\sec\0one";
        const string detail = "detail\\path\0end";
        var t0 = new DateTime(2026, 12, 23, 12, 55, 0, DateTimeKind.Utc);
        var problem = PersistedJobSeedBuilder.CreateSampleProblem();
        var attemptId = Guid.NewGuid();
        var seed = PersistedJobSeedBuilder.CreateRunningJob(t0, attemptId: attemptId, problem: problem, trustedOwner: owner);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(ctx);
        }

        var cancelPort = new PostgreSqlJobCancellationPort(db.DataSource);
        var finalizePort = new PostgreSqlJobFinalizationPort(db.DataSource);

        // Input guards.
        Assert.Throws<ArgumentNullException>(() => new PostgreSqlJobCancellationPort(null!));
        Assert.Throws<ArgumentNullException>(() => new PostgreSqlJobFinalizationPort(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => cancelPort.RequestCancellationAsync(Guid.Empty, t0));
        await Assert.ThrowsAsync<ArgumentException>(() => cancelPort.RequestCancellationAsync(seed.Job.JobId, DateTime.SpecifyKind(t0, DateTimeKind.Local)));
        await Assert.ThrowsAsync<ArgumentNullException>(() => finalizePort.RecordTimeoutAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => finalizePort.FinalizeTerminalOutcomeAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => finalizePort.RecordInfrastructureInterruptionAsync(null!));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            seed.Job.JobId, attemptId, 1, (SolverTerminationReason)999, null, null, null, null, null, null, t0)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            seed.Job.JobId, attemptId, 1, null, null, null, null, null, (JobFailureReason)999, null, t0)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => finalizePort.RecordInfrastructureInterruptionAsync(new InfrastructureInterruptionCommand(
            seed.Job.JobId, attemptId, 1, (SolverExecutionEvidence)999, null, null, t0)));

        var cancelRes = await cancelPort.RequestCancellationAsync(seed.Job.JobId, t0.AddSeconds(4));
        Assert.Equal(owner, cancelRes.Snapshot!.TrustedOwner);

        var plan = PersistedJobSeedBuilder.BuildValidatedSamplePlan(problem, solverTerminationReason: SolverTerminationReason.Completed);
        var finRes = await finalizePort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            seed.Job.JobId, attemptId, seed.Job.FenceToken, SolverTerminationReason.Completed, plan,
            TimeSpan.FromMilliseconds(10), plan.AlgorithmName, plan.AlgorithmVersion, null, detail, t0.AddSeconds(5)));
        Assert.Equal(owner, finRes.Snapshot!.TrustedOwner);

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var queryPort = new PostgreSqlJobQueryPort(verifyCtx);
        var audit = await queryPort.GetUsageAuditAsync(seed.Job.JobId);
        Assert.Equal(owner, audit!.TrustedOwner);
        Assert.Equal(detail, Assert.Single(audit.Attempts).FailureDetail);
    }

    private static async Task AssertRollbackAsync(
        Func<Task> action,
        PostgresTestDatabase db,
        Guid jobId,
        JobStatus expectedJobStatus,
        AttemptStatus expectedAttemptStatus)
    {
        var ex = await Assert.ThrowsAsync<PostgresException>(action);
        Assert.Equal(PostgresErrorCodes.SerializationFailure, ex.SqlState);

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var job = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == jobId);
        Assert.Equal(expectedJobStatus, job.Status);
        Assert.Null(job.CompletedAtUtc);
        Assert.False(job.HasRetainedPlan);

        var attempt = await verifyCtx.JobAttempts.AsNoTracking().OrderByDescending(a => a.AttemptNumber).FirstAsync(a => a.JobId == jobId);
        Assert.Equal(expectedAttemptStatus, attempt.Status);

        var usage = await verifyCtx.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == jobId);
        Assert.Equal(expectedJobStatus, usage.Status);
        Assert.Null(usage.CompletedAtUtc);

        Assert.Equal(0, await verifyCtx.JobResults.CountAsync(r => r.JobId == jobId));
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
