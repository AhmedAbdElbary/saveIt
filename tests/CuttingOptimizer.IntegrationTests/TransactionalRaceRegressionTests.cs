using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Application.Optimization;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.IntegrationTests.Fixtures;
using CuttingOptimizer.Persistence.Jobs;
using CuttingOptimizer.Shared.Contracts.V1;
using CuttingOptimizer.Web.Contracts.V1;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace CuttingOptimizer.IntegrationTests;

/// <summary>
/// Deterministic multi-connection and HTTP transactional race regressions verifying idempotency,
/// stale-fence rejection, lease-renewal vs. recovery serialization, and full-worker cancel-vs-finalization ordering.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class TransactionalRaceRegressionTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(15);

    private readonly PostgreSqlContainerFixture _fixture;

    public TransactionalRaceRegressionTests(PostgreSqlContainerFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Concurrent_http_submissions_yield_one_job_for_identical_and_409_for_conflict()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        await using var factory = CreateWebFactory(db.ConnectionString, "race-submit-owner");
        using var client = factory.CreateClient();

        await using var coordinator = await db.OpenConnectionAsync();

        // Sub-case A: Park winner's AFTER INSERT transaction inside PostgreSQL so all 3 identical competitors
        // genuinely collide on the unique idempotency_key index while the winner's transaction is open.
        const long identicalLockKey = 35_030_2026_11L;
        const string identicalTrigger = "tr_p130_pause_identical_insert";
        const string identicalFunction = "fn_p130_pause_identical_insert";
        var identicalLockHeld = false;
        Task<(string? Location, JobSubmissionResponse Body)>[] identicalTasks = [];

        try
        {
            await PostgresBarrierHelpers.InstallAdvisoryPauseTriggerAsync(
                db,
                "jobs",
                identicalTrigger,
                identicalFunction,
                "AFTER INSERT",
                identicalLockKey,
                whenClause: "NEW.idempotency_key = 'race-identical-key'");
            await PostgresBarrierHelpers.AcquireAdvisoryLockAsync(coordinator, identicalLockKey);
            identicalLockHeld = true;

            const int identicalCompetitors = 3;
            var identicalPayload = BuildSubmitJson(pieceLengthMm: "48");

            var winnerTask = Task.Run(async () =>
            {
                using var request = CreateSubmitRequest(identicalPayload, "race-identical-key");
                using var response = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                var body = await ReadJsonAsync<JobSubmissionResponse>(response);
                return (Location: response.Headers.Location?.OriginalString, Body: body);
            });

            var winnerBackendPid = await PostgresBarrierHelpers.WaitForAdvisoryLockWaiterAsync(db, identicalLockKey, WaitTimeout);

            var competitorTasks = Enumerable.Range(0, identicalCompetitors).Select(_ => Task.Run(async () =>
            {
                using var request = CreateSubmitRequest(identicalPayload, "race-identical-key");
                using var response = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                var body = await ReadJsonAsync<JobSubmissionResponse>(response);
                return (Location: response.Headers.Location?.OriginalString, Body: body);
            })).ToArray();

            identicalTasks = [winnerTask, .. competitorTasks];

            await PostgresBarrierHelpers.WaitForInsertLockWaitCountAsync(
                db,
                "INSERT INTO public.jobs",
                identicalCompetitors,
                WaitTimeout);
            Assert.True(
                await PostgresBarrierHelpers.IsBackendWaitingOnAdvisoryLockAsync(db, winnerBackendPid, identicalLockKey),
                "Winner INSERT backend exited advisory lock before releasing the barrier.");

            await PostgresBarrierHelpers.ReleaseAdvisoryLockAsync(coordinator, identicalLockKey);
            identicalLockHeld = false;

            var identicalResults = await Task.WhenAll(identicalTasks).WaitAsync(WaitTimeout);
            var firstAccepted = Assert.Single(identicalResults, static r => !r.Body.IsIdempotentReplay);
            var replays = identicalResults.Where(static r => r.Body.IsIdempotentReplay).ToArray();
            Assert.Equal(identicalCompetitors, replays.Length);

            foreach (var replay in replays)
            {
                Assert.Equal(firstAccepted.Body.JobId, replay.Body.JobId);
                Assert.Equal(firstAccepted.Location, replay.Location);
                Assert.Equal(firstAccepted.Body.CreatedAtUtc, replay.Body.CreatedAtUtc);
            }
        }
        finally
        {
            if (identicalLockHeld)
            {
                try
                {
                    await PostgresBarrierHelpers.ReleaseAdvisoryLockAsync(coordinator, identicalLockKey);
                }
                catch
                {
                }
            }

            if (identicalTasks.Length > 0)
            {
                try
                {
                    await Task.WhenAll(identicalTasks).WaitAsync(WaitTimeout);
                }
                catch
                {
                }
            }

            try
            {
                await PostgresBarrierHelpers.DropTriggerAndFunctionAsync(db, "jobs", identicalTrigger, identicalFunction);
            }
            catch
            {
            }
        }

        // Sub-case B: Park winner's AFTER INSERT transaction inside PostgreSQL so the conflicting payload
        // genuinely blocks on the unique idempotency_key index and resolves to 409 idempotency_key_conflict.
        const long conflictLockKey = 35_030_2026_12L;
        const string conflictTrigger = "tr_p130_pause_conflict_insert";
        const string conflictFunction = "fn_p130_pause_conflict_insert";
        var conflictLockHeld = false;
        Task<(HttpStatusCode Status, string RawBody)>[] conflictTasks = [];

        try
        {
            await PostgresBarrierHelpers.InstallAdvisoryPauseTriggerAsync(
                db,
                "jobs",
                conflictTrigger,
                conflictFunction,
                "AFTER INSERT",
                conflictLockKey,
                whenClause: "NEW.idempotency_key = 'race-conflict-key'");
            await PostgresBarrierHelpers.AcquireAdvisoryLockAsync(coordinator, conflictLockKey);
            conflictLockHeld = true;

            var payloadA = BuildSubmitJson(pieceLengthMm: "47");
            var payloadB = BuildSubmitJson(pieceLengthMm: "49");

            var conflictWinnerTask = Task.Run(async () =>
            {
                using var request = CreateSubmitRequest(payloadA, "race-conflict-key");
                using var response = await client.SendAsync(request);
                var raw = await response.Content.ReadAsStringAsync();
                return (Status: response.StatusCode, RawBody: raw);
            });

            var conflictWinnerBackendPid = await PostgresBarrierHelpers.WaitForAdvisoryLockWaiterAsync(db, conflictLockKey, WaitTimeout);

            var conflictCompetitorTask = Task.Run(async () =>
            {
                using var request = CreateSubmitRequest(payloadB, "race-conflict-key");
                using var response = await client.SendAsync(request);
                var raw = await response.Content.ReadAsStringAsync();
                return (Status: response.StatusCode, RawBody: raw);
            });

            conflictTasks = [conflictWinnerTask, conflictCompetitorTask];

            await PostgresBarrierHelpers.WaitForInsertLockWaitCountAsync(
                db,
                "INSERT INTO public.jobs",
                1,
                WaitTimeout);
            Assert.True(
                await PostgresBarrierHelpers.IsBackendWaitingOnAdvisoryLockAsync(db, conflictWinnerBackendPid, conflictLockKey),
                "Conflict winner INSERT backend exited advisory lock before releasing the barrier.");

            await PostgresBarrierHelpers.ReleaseAdvisoryLockAsync(coordinator, conflictLockKey);
            conflictLockHeld = false;

            var conflictResults = await Task.WhenAll(conflictTasks).WaitAsync(WaitTimeout);
            var winnerResult = await conflictWinnerTask;
            var competitorResult = await conflictCompetitorTask;
            Assert.Equal(HttpStatusCode.Accepted, winnerResult.Status);
            Assert.Equal(HttpStatusCode.Conflict, competitorResult.Status);
            var problem = JsonSerializer.Deserialize<ApiProblemDetails>(competitorResult.RawBody, ApiJsonSerialization.StrictOptions)!;
            Assert.Equal(ApiContractConstants.ErrorCodes.IdempotencyKeyConflict, problem.ErrorCode);
            Assert.Equal(2, conflictResults.Length);
        }
        finally
        {
            if (conflictLockHeld)
            {
                try
                {
                    await PostgresBarrierHelpers.ReleaseAdvisoryLockAsync(coordinator, conflictLockKey);
                }
                catch
                {
                }
            }

            if (conflictTasks.Length > 0)
            {
                try
                {
                    await Task.WhenAll(conflictTasks).WaitAsync(WaitTimeout);
                }
                catch
                {
                }
            }

            try
            {
                await PostgresBarrierHelpers.DropTriggerAndFunctionAsync(db, "jobs", conflictTrigger, conflictFunction);
            }
            catch
            {
            }
        }

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        Assert.Equal(2, await verifyCtx.Jobs.CountAsync());
        Assert.Equal(0, await verifyCtx.JobUsageRecords.CountAsync());
    }

    [Fact]
    public async Task Stale_fenced_worker_cannot_renew_start_or_finalize_after_attempt_two_takeover()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 27, 1, 0, 0, DateTimeKind.Utc);
        var attempt1Id = Guid.NewGuid();
        var problem = PersistedJobSeedBuilder.CreateSampleProblem();
        var seed = PersistedJobSeedBuilder.CreateRunningJob(t0, attemptId: attempt1Id, problem: problem);
        var jobId = seed.Job.JobId;
        var staleFence = seed.Job.FenceToken;
        var originalEligibilityUtc = seed.Job.InitialStartCommittedAtUtc!.Value;

        await using (var setupCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupCtx);
        }

        var leaseExpiry = seed.Job.LeaseExpiresAtUtc!.Value;
        var tRecover = leaseExpiry.AddSeconds(1);

        var recoveryPort = new PostgreSqlJobRecoveryPort(db.DataSource);
        var leasePort = new PostgreSqlJobExecutionLeasePort(db.DataSource);
        var finalizationPort = new PostgreSqlJobFinalizationPort(db.DataSource);

        var reconciled = await recoveryPort.ReconcileExpiredLeaseAsync(jobId, tRecover);
        Assert.Equal(ExpiredLeaseReconciliationOutcome.RetryScheduled, reconciled.Outcome);
        Assert.NotNull(reconciled.NextAttemptAtUtc);

        // Attempt #2 claims after backoff and commits start.
        var tClaim2 = reconciled.NextAttemptAtUtc!.Value;
        var attempt2Id = Guid.NewGuid();
        var claim2 = await leasePort.TryClaimNextAsync(new ClaimAttemptCommand(attempt2Id, tClaim2));
        Assert.True(claim2.IsClaimed);
        Assert.Equal(2, claim2.Lease!.AttemptNumber);
        Assert.True(claim2.Lease.FenceToken > staleFence);

        var tStart2 = tClaim2.AddSeconds(1);
        var start2 = await leasePort.CommitComputationStartAsync(new CommitStartCommand(
            jobId,
            attempt2Id,
            claim2.Lease.FenceToken,
            "BoundedLocalSearch1D",
            "1.0.0",
            tStart2));
        Assert.Equal(CommitStartOutcome.Started, start2.Outcome);

        var plan = PersistedJobSeedBuilder.BuildValidatedSamplePlan(problem, "BoundedLocalSearch1D", "1.0.0");

        // While attempt #2 owns the live lease, stale attempt #1 is rejected on every fenced write port.
        var staleRenewLive = await leasePort.RenewLeaseAsync(new RenewLeaseCommand(jobId, attempt1Id, staleFence, tStart2.AddSeconds(1)));
        Assert.Equal(LeaseRenewalOutcome.FenceMismatchOrNotFound, staleRenewLive.Outcome);

        var staleStartLive = await leasePort.CommitComputationStartAsync(new CommitStartCommand(
            jobId, attempt1Id, staleFence, "BoundedLocalSearch1D", "1.0.0", tStart2.AddSeconds(1)));
        Assert.Equal(CommitStartOutcome.FenceOrLeaseInvalid, staleStartLive.Outcome);

        var staleTimeoutLive = await finalizationPort.RecordTimeoutAsync(new RecordTimeoutCommand(
            jobId, attempt1Id, staleFence, tStart2.AddSeconds(1)));
        Assert.Equal(InterruptionRecordOutcome.FenceOrLeaseInvalid, staleTimeoutLive.Outcome);

        var staleFinalizeLive = await finalizationPort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            jobId, attempt1Id, staleFence, SolverTerminationReason.Completed, plan,
            TimeSpan.FromSeconds(1), plan.AlgorithmName, plan.AlgorithmVersion, null, null, tStart2.AddSeconds(1)));
        Assert.Equal(FinalizationOutcome.FenceOrLeaseInvalid, staleFinalizeLive.Outcome);

        var staleInterruptLive = await finalizationPort.RecordInfrastructureInterruptionAsync(new InfrastructureInterruptionCommand(
            jobId, attempt1Id, staleFence, SolverExecutionEvidence.Unknown, null, "Stale worker error.", tStart2.AddSeconds(1)));
        Assert.Equal(InfrastructureInterruptionOutcome.FenceOrLeaseInvalid, staleInterruptLive.Outcome);

        // Attempt #2 finishes and commits Succeeded atomically.
        var tComplete = tStart2.AddSeconds(2);
        var duration2 = TimeSpan.FromMilliseconds(250);
        var finalize2 = await finalizationPort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            jobId, attempt2Id, claim2.Lease.FenceToken, SolverTerminationReason.Completed, plan,
            duration2, plan.AlgorithmName, plan.AlgorithmVersion, null, null, tComplete));
        Assert.Equal(FinalizationOutcome.Finalized, finalize2.Outcome);

        // Stale attempt #1 still cannot mutate the committed terminal outcome.
        var staleFinalizeAfterTerminal = await finalizationPort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
            jobId, attempt1Id, staleFence, SolverTerminationReason.Failed, null,
            TimeSpan.FromSeconds(1), plan.AlgorithmName, plan.AlgorithmVersion, JobFailureReason.SolverFailed, "Late stale failure.", tComplete.AddSeconds(1)));
        Assert.Equal(FinalizationOutcome.AlreadyTerminal, staleFinalizeAfterTerminal.Outcome);

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var job = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == jobId);
        Assert.Equal(JobStatus.Succeeded, job.Status);
        Assert.Equal(JobTerminationReason.Completed, job.CommittedTerminationReason);
        Assert.Equal(2, job.AttemptCount);
        Assert.True(job.HasRetainedPlan);

        var attempt1 = await verifyCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == jobId && a.AttemptId == attempt1Id);
        Assert.Equal(AttemptStatus.InfrastructureInterrupted, attempt1.Status);
        Assert.Equal(SolverExecutionEvidence.Unknown, attempt1.ExecutionEvidence);
        Assert.Null(attempt1.ExecutionDurationTicks);

        var attempt2 = await verifyCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == jobId && a.AttemptId == attempt2Id);
        Assert.Equal(AttemptStatus.Succeeded, attempt2.Status);
        Assert.Equal(SolverExecutionEvidence.Executed, attempt2.ExecutionEvidence);
        Assert.Equal(duration2.Ticks, attempt2.ExecutionDurationTicks);

        var usage = await verifyCtx.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == jobId);
        Assert.Equal(attempt1Id, usage.EligibilityAttemptId);
        Assert.Equal(originalEligibilityUtc, usage.EligibleRecordedAtUtc);
        Assert.Equal(JobStatus.Succeeded, usage.Status);
        Assert.Equal(1, await verifyCtx.JobResults.CountAsync(r => r.JobId == jobId));
    }

    [Fact]
    public async Task Concurrent_renew_lease_and_reconcile_expired_lease_serialize_without_split_brain()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 27, 2, 0, 0, DateTimeKind.Utc);
        var attemptId = Guid.NewGuid();
        var seed = PersistedJobSeedBuilder.CreateRunningJob(t0, attemptId: attemptId);
        var jobId = seed.Job.JobId;
        var initialFence = seed.Job.FenceToken;
        var leaseExpiry = seed.Job.LeaseExpiresAtUtc!.Value;

        await using (var setupCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupCtx);
        }

        // Order A: Queue renew (transactionid waiter) FIRST and recovery (tuple waiter, clock past original expiry) SECOND
        // while coordinator holds public.jobs FOR UPDATE. Release lock -> renew commits first, recovery re-reads live lease.
        var renewClockA = new ControlledTimeProvider(new DateTimeOffset(leaseExpiry.AddSeconds(-1), TimeSpan.Zero));
        var recoveryClockA = new ControlledTimeProvider(new DateTimeOffset(leaseExpiry.AddSeconds(1), TimeSpan.Zero));
        var leasePortA = new PostgreSqlJobExecutionLeasePort(db.DataSource, renewClockA);
        var recoveryPortA = new PostgreSqlJobRecoveryPort(db.DataSource, recoveryClockA);

        await using (var lockScope = await db.BeginTransactionScopeAsync())
        {
            await PostgresBarrierHelpers.ExecAsync(
                lockScope.Connection,
                lockScope.Transaction,
                "SELECT job_id FROM public.jobs WHERE job_id = @jobId FOR UPDATE;",
                default,
                ("jobId", jobId));

            var renewTaskA = leasePortA.RenewLeaseAsync(new RenewLeaseCommand(jobId, attemptId, initialFence, renewClockA.GetUtcNow().UtcDateTime));
            await PostgresBarrierHelpers.WaitForRowLockWaitCountAsync(db, "FROM public.jobs", 1, WaitTimeout);

            var recoveryTaskA = recoveryPortA.ReconcileExpiredLeaseAsync(jobId, recoveryClockA.GetUtcNow().UtcDateTime);
            await PostgresBarrierHelpers.WaitForRowLockWaitCountAsync(db, "FROM public.jobs", 2, WaitTimeout);

            await lockScope.CommitAsync();

            var renewResultA = await renewTaskA.WaitAsync(WaitTimeout);
            var recoveryResultA = await recoveryTaskA.WaitAsync(WaitTimeout);
            Assert.Equal(LeaseRenewalOutcome.Renewed, renewResultA.Outcome);
            Assert.True(renewResultA.LeaseExpiresAtUtc!.Value > leaseExpiry.AddSeconds(1));
            Assert.Equal(ExpiredLeaseReconciliationOutcome.LiveLeaseStillActive, recoveryResultA.Outcome);
        }

        await using (var midVerifyCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var midJob = await midVerifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == jobId);
            Assert.Equal(JobStatus.Running, midJob.Status);
            Assert.Equal(attemptId, midJob.ActiveAttemptId);
            Assert.Equal(initialFence, midJob.FenceToken);

            var midAttempt = await midVerifyCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == jobId && a.AttemptId == attemptId);
            Assert.Equal(AttemptStatus.Running, midAttempt.Status);
            Assert.Null(midAttempt.ClosedAtUtc);

            var midUsage = await midVerifyCtx.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == jobId);
            Assert.Equal(JobStatus.Running, midUsage.Status);
        }

        // Order B: Both renew and recovery block on public.jobs row lock and cross expiry together ->
        // strict single-winner serialization: renew is rejected, recovery schedules retry once.
        DateTime renewedExpiry;
        await using (var checkCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            renewedExpiry = await checkCtx.Jobs.AsNoTracking()
                .Where(j => j.JobId == jobId)
                .Select(j => j.LeaseExpiresAtUtc!.Value)
                .SingleAsync();
        }

        var renewClockB = new ControlledTimeProvider(new DateTimeOffset(renewedExpiry.AddSeconds(-1), TimeSpan.Zero));
        var recoveryClockB = new ControlledTimeProvider(new DateTimeOffset(renewedExpiry.AddSeconds(-1), TimeSpan.Zero));
        var leasePortB = new PostgreSqlJobExecutionLeasePort(db.DataSource, renewClockB);
        var recoveryPortB = new PostgreSqlJobRecoveryPort(db.DataSource, recoveryClockB);

        await using (var lockScope = await db.BeginTransactionScopeAsync())
        {
            await PostgresBarrierHelpers.ExecAsync(
                lockScope.Connection,
                lockScope.Transaction,
                "SELECT job_id FROM public.jobs WHERE job_id = @jobId FOR UPDATE;",
                default,
                ("jobId", jobId));

            var renewTaskB = leasePortB.RenewLeaseAsync(new RenewLeaseCommand(jobId, attemptId, initialFence, renewClockB.GetUtcNow().UtcDateTime));
            var recoverTaskB = recoveryPortB.ReconcileExpiredLeaseAsync(jobId, recoveryClockB.GetUtcNow().UtcDateTime);

            await PostgresBarrierHelpers.WaitForRowLockWaitCountAsync(db, "FROM public.jobs", 2, WaitTimeout);

            // Advance both clocks across expiry while blocked on the jobs row lock.
            renewClockB.Advance(TimeSpan.FromSeconds(2));
            recoveryClockB.Advance(TimeSpan.FromSeconds(2));
            await lockScope.CommitAsync();

            var renewResultB = await renewTaskB.WaitAsync(WaitTimeout);
            var recoverResultB = await recoverTaskB.WaitAsync(WaitTimeout);

            Assert.Equal(LeaseRenewalOutcome.FenceMismatchOrNotFound, renewResultB.Outcome);
            Assert.Equal(ExpiredLeaseReconciliationOutcome.RetryScheduled, recoverResultB.Outcome);
            Assert.NotNull(recoverResultB.NextAttemptAtUtc);
        }

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var finalJob = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == jobId);
        Assert.Equal(JobStatus.Queued, finalJob.Status);
        Assert.Null(finalJob.ActiveAttemptId);
        Assert.Equal(initialFence + 1, finalJob.FenceToken);
        Assert.NotNull(finalJob.NextAttemptAtUtc);
        Assert.NotNull(finalJob.InitialStartCommittedAtUtc);

        var closedAttempt = await verifyCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == jobId && a.AttemptId == attemptId);
        Assert.Equal(AttemptStatus.InfrastructureInterrupted, closedAttempt.Status);
        Assert.Equal(SolverExecutionEvidence.Unknown, closedAttempt.ExecutionEvidence);
        Assert.Null(closedAttempt.ExecutionDurationTicks);
    }

    [Fact]
    public async Task Full_worker_finalization_vs_http_cancel_preserves_raw_solver_evidence_and_single_outcome()
    {
        // Order A: HTTP cancel commits while real worker is inside optimizer before finalization commit ->
        // finalization commits Cancelled while preserving raw solver Completed evidence and validated plan.
        await using (var dbA = await _fixture.CreateDatabaseAsync())
        {
            await PersistedJobSeedBuilder.ApplyMigrationsAsync(dbA);
            var enteredOptimizer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseOptimizer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var clockA = new ControlledTimeProvider(new DateTimeOffset(2026, 12, 27, 3, 0, 0, TimeSpan.Zero));
            var gateOptimizer = new GateBeforeReturnOptimizer(enteredOptimizer, releaseOptimizer, clockA);

            await using var factoryA = CreateWebFactory(dbA.ConnectionString, "race-fin-owner", clockA, gateOptimizer);
            using var clientA = factoryA.CreateClient();

            using var submitResp = await clientA.SendAsync(CreateSubmitRequest(BuildSubmitJson("48"), "race-fin-order-a"));
            Assert.Equal(HttpStatusCode.Accepted, submitResp.StatusCode);
            var submitted = await ReadJsonAsync<JobSubmissionResponse>(submitResp);
            var jobId = submitted.JobId;

            using var scope = factoryA.Services.CreateScope();
            var executor = scope.ServiceProvider.GetRequiredService<JobAttemptExecutor>();
            var workerTask = Task.Run(async () =>
            {
                return await executor.ExecuteNextAsync();
            });

            await enteredOptimizer.Task.WaitAsync(WaitTimeout);

            using (var cancelResp = await clientA.PostAsync($"/api/v1/jobs/{jobId:D}/cancel", content: null))
            {
                Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);
                var cancelBody = await ReadJsonAsync<JobCancellationResponse>(cancelResp);
                Assert.Equal("InterruptionRecordedPending", cancelBody.Outcome);
                Assert.Equal("Running", cancelBody.Status);
            }

            releaseOptimizer.TrySetResult(true);
            var cycle = await workerTask.WaitAsync(WaitTimeout);
            Assert.Equal(JobExecutionCycleOutcome.CompletedTerminalCommit, cycle.Outcome);

            using (var statusResp = await clientA.GetAsync($"/api/v1/jobs/{jobId:D}"))
            {
                Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);
                var status = await ReadJsonAsync<JobStatusResponse>(statusResp);
                Assert.Equal("Cancelled", status.Status);
                Assert.Equal("Cancelled", status.TerminationReason);
                Assert.Equal("Completed", status.SolverTerminationReason);
                Assert.True(status.HasRetainedPlan);
            }

            using (var resultResp = await clientA.GetAsync($"/api/v1/jobs/{jobId:D}/result"))
            {
                Assert.Equal(HttpStatusCode.OK, resultResp.StatusCode);
                var result = await ReadJsonAsync<JobResultResponse>(resultResp);
                Assert.Equal("Cancelled", result.Status);
                Assert.Equal("Cancelled", result.TerminationReason);
                Assert.Equal("Completed", result.SolverTerminationReason);
                Assert.False(result.OptimalityProven);
            }

            await using var verifyCtxA = PersistedJobSeedBuilder.CreateDbContext(dbA);
            var usageA = await verifyCtxA.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == jobId);
            Assert.Equal(JobStatus.Cancelled, usageA.Status);
            Assert.Equal(JobTerminationReason.Cancelled, usageA.CommittedTerminationReason);
            Assert.Equal(SolverTerminationReason.Completed, usageA.RawSolverTerminationReason);
        }

        // Order B: Real worker enters finalization and pauses on AFTER INSERT job_results trigger ->
        // HTTP cancel blocks on public.jobs row lock -> finalization commits FIRST -> cancel returns AlreadyTerminal Succeeded.
        const long lockKey = 35_030_2026_05L;
        const string triggerName = "tr_p130_pause_race_result";
        const string functionName = "fn_p130_pause_race_result";

        await using var dbB = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(dbB);
        await using var coordinator = await dbB.OpenConnectionAsync();
        var lockHeld = false;

        try
        {
            await PostgresBarrierHelpers.InstallAdvisoryPauseTriggerAsync(
                dbB,
                "job_results",
                triggerName,
                functionName,
                "AFTER INSERT",
                lockKey);
            await PostgresBarrierHelpers.AcquireAdvisoryLockAsync(coordinator, lockKey);
            lockHeld = true;

            var clockB = new ControlledTimeProvider(new DateTimeOffset(2026, 12, 27, 4, 0, 0, TimeSpan.Zero));
            await using var factoryB = CreateWebFactory(dbB.ConnectionString, "race-fin-owner", clockB);
            using var clientB = factoryB.CreateClient();

            using var submitResp = await clientB.SendAsync(CreateSubmitRequest(BuildSubmitJson("48"), "race-fin-order-b"));
            Assert.Equal(HttpStatusCode.Accepted, submitResp.StatusCode);
            var submitted = await ReadJsonAsync<JobSubmissionResponse>(submitResp);
            var jobId = submitted.JobId;

            using var scope = factoryB.Services.CreateScope();
            var executor = scope.ServiceProvider.GetRequiredService<JobAttemptExecutor>();
            var workerTask = executor.ExecuteNextAsync();

            await PostgresBarrierHelpers.WaitForAdvisoryLockWaiterAsync(dbB, lockKey, WaitTimeout);

            var cancelTask = clientB.PostAsync($"/api/v1/jobs/{jobId:D}/cancel", content: null);
            await PostgresBarrierHelpers.WaitForLockWaitAsync(dbB, "transactionid", "pending_interruption_kind", WaitTimeout);
            Assert.False(cancelTask.IsCompleted);

            await PostgresBarrierHelpers.ReleaseAdvisoryLockAsync(coordinator, lockKey);
            lockHeld = false;

            var cycle = await workerTask.WaitAsync(WaitTimeout);
            Assert.Equal(JobExecutionCycleOutcome.CompletedTerminalCommit, cycle.Outcome);

            using var cancelResp = await cancelTask.WaitAsync(WaitTimeout);
            Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);
            var cancelBody = await ReadJsonAsync<JobCancellationResponse>(cancelResp);
            Assert.Equal("AlreadyTerminal", cancelBody.Outcome);
            Assert.Equal("Succeeded", cancelBody.Status);
            Assert.Equal("Completed", cancelBody.TerminationReason);
            Assert.Null(cancelBody.CancellationRequestedAtUtc);
            Assert.NotNull(cancelBody.CompletedAtUtc);

            await using var verifyCtxB = PersistedJobSeedBuilder.CreateDbContext(dbB);
            var jobB = await verifyCtxB.Jobs.AsNoTracking().SingleAsync(j => j.JobId == jobId);
            Assert.Equal(JobStatus.Succeeded, jobB.Status);
            Assert.Null(jobB.PendingInterruptionKind);
            var usageB = await verifyCtxB.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == jobId);
            Assert.Equal(JobStatus.Succeeded, usageB.Status);
            Assert.Equal(1, await verifyCtxB.JobResults.CountAsync(r => r.JobId == jobId));
        }
        finally
        {
            if (lockHeld)
            {
                try
                {
                    await PostgresBarrierHelpers.ReleaseAdvisoryLockAsync(coordinator, lockKey);
                }
                catch
                {
                }
            }

            try
            {
                await PostgresBarrierHelpers.DropTriggerAndFunctionAsync(dbB, "job_results", triggerName, functionName);
            }
            catch
            {
            }
        }
    }

    private static WebApplicationFactory<Program> CreateWebFactory(
        string connectionString,
        string ownerId,
        TimeProvider? timeProvider = null,
        ICuttingOptimizer? optimizerOverride = null)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:CuttingOptimizer", connectionString);
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["TrustedOwnership:OwnerId"] = ownerId
                });
            });
            builder.ConfigureServices(services =>
            {
                var workerDescriptors = services
                    .Where(static d => d.ServiceType == typeof(IHostedService)
                        && d.ImplementationType?.Name == "DurableJobWorker")
                    .ToList();
                foreach (var descriptor in workerDescriptors)
                {
                    services.Remove(descriptor);
                }

                if (timeProvider is not null)
                {
                    services.Replace(ServiceDescriptor.Singleton(timeProvider));
                }

                if (optimizerOverride is not null)
                {
                    services.Replace(ServiceDescriptor.Singleton(optimizerOverride));
                }
            });
        });
    }

    private static HttpRequestMessage CreateSubmitRequest(string jsonPayload, string idempotencyKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/jobs")
        {
            Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private static string BuildSubmitJson(string pieceLengthMm)
    {
        return $$"""
            {
              "schemaVersion": 1,
              "unit": "mm",
              "material": "Steel",
              "profile": "Box-40x40",
              "settings": {
                "stockLength": "100",
                "bladeWidth": "3",
                "kerfAccountingMode": "ActualCut",
                "actualCutBoundaryPolicy": "RequireFullKerf",
                "startTrim": "0",
                "endTrim": "0",
                "minReusableRemnant": "10",
                "objective": "BarsThenWaste"
              },
              "demand": [
                { "lineId": "L1", "length": "{{pieceLengthMm}}", "quantity": 1 },
                { "lineId": "L2", "length": "49", "quantity": 1 }
              ]
            }
            """;
    }

    private static async Task<T> ReadJsonAsync<T>(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();
        var value = JsonSerializer.Deserialize<T>(json, ApiJsonSerialization.StrictOptions);
        return value ?? throw new InvalidOperationException($"Failed to deserialize response as {typeof(T).Name}: {json}");
    }

    private sealed class GateBeforeReturnOptimizer : ICuttingOptimizer
    {
        private readonly BoundedLocalSearchOptimizer _inner;
        private readonly TaskCompletionSource<bool> _entered;
        private readonly TaskCompletionSource<bool> _release;

        public GateBeforeReturnOptimizer(
            TaskCompletionSource<bool> entered,
            TaskCompletionSource<bool> release,
            TimeProvider timeProvider)
        {
            _inner = new BoundedLocalSearchOptimizer(timeProvider: timeProvider);
            _entered = entered;
            _release = release;
        }

        public string AlgorithmName
        {
            get { return _inner.AlgorithmName; }
        }

        public string AlgorithmVersion
        {
            get { return _inner.AlgorithmVersion; }
        }

        public CuttingOptimizationResult Optimize(
            CuttingProblem problem,
            EffectiveExecutionLimits effectiveLimits,
            CancellationToken cancellationToken = default)
        {
            var result = _inner.Optimize(problem, effectiveLimits, cancellationToken);
            _entered.TrySetResult(true);
            _release.Task.WaitAsync(WaitTimeout).GetAwaiter().GetResult();
            return result;
        }
    }
}
