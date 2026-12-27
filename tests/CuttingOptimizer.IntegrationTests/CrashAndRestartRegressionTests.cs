using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.IntegrationTests.Fixtures;
using CuttingOptimizer.Persistence.Jobs;
using CuttingOptimizer.Shared.Contracts.V1;
using CuttingOptimizer.Web.Contracts.V1;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit.Abstractions;

namespace CuttingOptimizer.IntegrationTests;

/// <summary>
/// TA-032 real child-process crash (<c>Process.Kill</c> on owned PID only) and restart recovery
/// regressions against isolated PostgreSQL 18 databases using deterministic advisory-lock barriers.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class CrashAndRestartRegressionTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(20);

    private readonly PostgreSqlContainerFixture _fixture;
    private readonly ITestOutputHelper _output;

    public CrashAndRestartRegressionTests(PostgreSqlContainerFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    [Fact]
    public async Task Process_crash_during_finalization_hides_uncommitted_result_and_restart_recovers_with_single_eligibility()
    {
        const long lockKey = 35_030_2026_01L;
        const string triggerName = "tr_p130_pause_result_insert";
        const string functionName = "fn_p130_pause_result_insert";

        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        await using var coordinator = await db.OpenConnectionAsync();
        var lockHeld = false;

        try
        {
            await PostgresBarrierHelpers.InstallAdvisoryPauseTriggerAsync(
                db,
                "job_results",
                triggerName,
                functionName,
                "BEFORE INSERT",
                lockKey);
            await PostgresBarrierHelpers.AcquireAdvisoryLockAsync(coordinator, lockKey);
            lockHeld = true;

            Guid jobId;
            Guid attempt1Id;
            int process1Pid;
            int blockedBackendPid;

            await using (var process1 = await OwnedWebHostProcess.StartAsync(db.ConnectionString, ownerId: "p130-owner"))
            {
                process1Pid = process1.ProcessId;
                var submitted = await SubmitJobAsync(process1.HttpClient, "p130-crash-finalize-1");
                jobId = submitted.JobId;

                blockedBackendPid = await PostgresBarrierHelpers.WaitForAdvisoryLockWaiterAsync(db, lockKey, WaitTimeout);

                // Uncommitted terminal outcome and retained plan must stay invisible over both HTTP and independent DB reads.
                using (var statusResp = await process1.HttpClient.GetAsync($"/api/v1/jobs/{jobId:D}"))
                {
                    Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);
                    var status = await ReadJsonAsync<JobStatusResponse>(statusResp);
                    Assert.Equal("Running", status.Status);
                    Assert.False(status.HasRetainedPlan);
                    Assert.Null(status.CompletedAtUtc);
                    Assert.Equal(1, status.AttemptCount);
                }

                using (var resultResp = await process1.HttpClient.GetAsync($"/api/v1/jobs/{jobId:D}/result"))
                {
                    Assert.Equal(HttpStatusCode.Conflict, resultResp.StatusCode);
                    var problem = await ReadJsonAsync<ApiProblemDetails>(resultResp);
                    Assert.Equal(ApiContractConstants.ErrorCodes.JobNotTerminal, problem.ErrorCode);
                }

                using (var usageResp = await process1.HttpClient.GetAsync($"/api/v1/jobs/{jobId:D}/usage"))
                {
                    Assert.Equal(HttpStatusCode.OK, usageResp.StatusCode);
                    var usage = await ReadJsonAsync<JobUsageAuditResponse>(usageResp);
                    Assert.True(usage.IsEligible);
                    Assert.Equal("Running", usage.Status);
                    var inFlightAttempt = Assert.Single(usage.Attempts);
                    attempt1Id = inFlightAttempt.AttemptId;
                    Assert.Equal("Running", inFlightAttempt.Status);
                    Assert.Equal("Unknown", inFlightAttempt.ExecutionEvidence);
                    Assert.Null(inFlightAttempt.ExecutionDuration);
                }

                await using (var preCrashCtx = PersistedJobSeedBuilder.CreateDbContext(db))
                {
                    Assert.Equal(0, await preCrashCtx.JobResults.CountAsync(r => r.JobId == jobId));
                }

                Assert.True(
                    await PostgresBarrierHelpers.IsBackendWaitingOnAdvisoryLockAsync(db, blockedBackendPid, lockKey),
                    $"PG backend PID {blockedBackendPid} is no longer parked on advisory lock {lockKey} before killing Process #{process1Pid}.");
                _output.WriteLine($"[TA-032 S1] Killing owned Process #1 PID={process1Pid} while PG backend PID={blockedBackendPid} is parked before job_results INSERT.");
                await process1.KillCrashAsync();
                Assert.True(process1.HasExited);
            }

            await PostgresBarrierHelpers.ReleaseAdvisoryLockAsync(coordinator, lockKey);
            lockHeld = false;
            await PostgresBarrierHelpers.WaitForBackendExitAsync(db, blockedBackendPid, WaitTimeout);
            await PostgresBarrierHelpers.DropTriggerAndFunctionAsync(db, "job_results", triggerName, functionName);

            // Verify PostgreSQL rolled back uncommitted finalization while keeping the committed metered start.
            await using (var postCrashCtx = PersistedJobSeedBuilder.CreateDbContext(db))
            {
                var jobAfterCrash = await postCrashCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == jobId);
                Assert.Equal(JobStatus.Running, jobAfterCrash.Status);
                Assert.NotNull(jobAfterCrash.InitialStartCommittedAtUtc);
                Assert.False(jobAfterCrash.HasRetainedPlan);
                Assert.Equal(0, await postCrashCtx.JobResults.CountAsync(r => r.JobId == jobId));
                Assert.Equal(1, await postCrashCtx.JobUsageRecords.CountAsync(u => u.JobId == jobId));
            }

            // Explicit simulated lease expiry after real PID kill (avoids 30s sleep).
            await PostgresBarrierHelpers.ExpireActiveLeaseAsync(db, jobId, DateTime.UtcNow.AddSeconds(-5));

            await using var process2 = await OwnedWebHostProcess.StartAsync(db.ConnectionString, ownerId: "p130-owner");
            _output.WriteLine($"[TA-032 S1] Started Process #2 PID={process2.ProcessId} to recover job {jobId:D}.");

            var finalStatus = await PollUntilTerminalAsync(process2.HttpClient, jobId);
            Assert.Equal("Succeeded", finalStatus.Status);
            Assert.Equal("Completed", finalStatus.TerminationReason);
            Assert.Equal("Completed", finalStatus.SolverTerminationReason);
            Assert.True(finalStatus.HasRetainedPlan);
            Assert.Equal(2, finalStatus.AttemptCount);

            using (var resultResp = await process2.HttpClient.GetAsync($"/api/v1/jobs/{jobId:D}/result"))
            {
                Assert.Equal(HttpStatusCode.OK, resultResp.StatusCode);
                var result = await ReadJsonAsync<JobResultResponse>(resultResp);
                Assert.Equal("Succeeded", result.Status);
                Assert.False(result.OptimalityProven);
                Assert.NotEmpty(result.Bars);
            }

            using (var usageResp = await process2.HttpClient.GetAsync($"/api/v1/jobs/{jobId:D}/usage"))
            {
                Assert.Equal(HttpStatusCode.OK, usageResp.StatusCode);
                var usage = await ReadJsonAsync<JobUsageAuditResponse>(usageResp);
                Assert.True(usage.IsEligible);
                Assert.Equal("p130-owner", usage.OwnerId);
                Assert.Equal(2, usage.Attempts.Count);

                var crashedAttempt = usage.Attempts.Single(a => a.AttemptNumber == 1);
                Assert.Equal(attempt1Id, crashedAttempt.AttemptId);
                Assert.Equal("InfrastructureInterrupted", crashedAttempt.Status);
                Assert.Equal("Unknown", crashedAttempt.ExecutionEvidence);
                Assert.Null(crashedAttempt.ExecutionDuration);

                var succeededAttempt = usage.Attempts.Single(a => a.AttemptNumber == 2);
                Assert.Equal("Succeeded", succeededAttempt.Status);
                Assert.Equal("Executed", succeededAttempt.ExecutionEvidence);
                Assert.NotNull(succeededAttempt.ExecutionDuration);
            }

            await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
            var usageRow = await verifyCtx.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == jobId);
            Assert.Equal(attempt1Id, usageRow.EligibilityAttemptId);
            Assert.Equal(JobStatus.Succeeded, usageRow.Status);
            Assert.Equal(1, await verifyCtx.JobResults.CountAsync(r => r.JobId == jobId));
        }
        finally
        {
            await SafeCleanupBarrierAsync(db, coordinator, "job_results", triggerName, functionName, lockKey, lockHeld);
        }
    }

    [Fact]
    public async Task Process_crash_after_start_and_http_cancel_converges_on_restart_without_attempt_two()
    {
        const long lockKey = 35_030_2026_02L;
        const string triggerName = "tr_p130_pause_cancel_result_insert";
        const string functionName = "fn_p130_pause_cancel_result_insert";

        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        await using var coordinator = await db.OpenConnectionAsync();
        var lockHeld = false;

        try
        {
            await PostgresBarrierHelpers.InstallAdvisoryPauseTriggerAsync(
                db,
                "job_results",
                triggerName,
                functionName,
                "BEFORE INSERT",
                lockKey);
            await PostgresBarrierHelpers.AcquireAdvisoryLockAsync(coordinator, lockKey);
            lockHeld = true;

            Guid jobId;
            Guid attempt1Id;
            int blockedBackendPid;

            await using (var process1 = await OwnedWebHostProcess.StartAsync(db.ConnectionString, ownerId: "p130-cancel-owner"))
            {
                var submitted = await SubmitJobAsync(process1.HttpClient, "p130-crash-cancel-1");
                jobId = submitted.JobId;

                blockedBackendPid = await PostgresBarrierHelpers.WaitForAdvisoryLockWaiterAsync(db, lockKey, WaitTimeout);

                await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
                {
                    var attempt = await ctx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == jobId);
                    attempt1Id = attempt.AttemptId;
                }

                Assert.True(
                    await PostgresBarrierHelpers.IsBackendWaitingOnAdvisoryLockAsync(db, blockedBackendPid, lockKey),
                    $"PG backend PID {blockedBackendPid} is no longer parked on advisory lock {lockKey} before killing Process #{process1.ProcessId}.");
                _output.WriteLine($"[TA-032 S2] Killing owned Process #1 PID={process1.ProcessId} (backend PID={blockedBackendPid}) after metered start committed.");
                await process1.KillCrashAsync();
            }

            await PostgresBarrierHelpers.ReleaseAdvisoryLockAsync(coordinator, lockKey);
            lockHeld = false;
            await PostgresBarrierHelpers.WaitForBackendExitAsync(db, blockedBackendPid, WaitTimeout);
            await PostgresBarrierHelpers.DropTriggerAndFunctionAsync(db, "job_results", triggerName, functionName);

            // Lease is still live after crash rollback: HTTP cancel durably records InterruptionRecordedPending.
            await using (var cancelFactory = CreateNonWorkerFactory(db.ConnectionString, "p130-cancel-owner"))
            using (var cancelClient = cancelFactory.CreateClient())
            {
                using var cancelResp = await cancelClient.PostAsync($"/api/v1/jobs/{jobId:D}/cancel", content: null);
                Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);
                var cancelBody = await ReadJsonAsync<JobCancellationResponse>(cancelResp);
                Assert.Equal("InterruptionRecordedPending", cancelBody.Outcome);
                Assert.Equal("Running", cancelBody.Status);
                Assert.NotNull(cancelBody.CancellationRequestedAtUtc);
            }

            // Explicit simulated lease expiry after real PID kill, then Process #2 startup recovery converges without retry.
            await PostgresBarrierHelpers.ExpireActiveLeaseAsync(db, jobId, DateTime.UtcNow.AddSeconds(-5));

            await using var process2 = await OwnedWebHostProcess.StartAsync(db.ConnectionString, ownerId: "p130-cancel-owner");
            _output.WriteLine($"[TA-032 S2] Started Process #2 PID={process2.ProcessId} to converge cancelled job {jobId:D}.");

            var finalStatus = await PollUntilTerminalAsync(process2.HttpClient, jobId);
            Assert.Equal("Cancelled", finalStatus.Status);
            Assert.Equal("Cancelled", finalStatus.TerminationReason);
            Assert.False(finalStatus.HasRetainedPlan);
            Assert.Equal(1, finalStatus.AttemptCount);

            using (var resultResp = await process2.HttpClient.GetAsync($"/api/v1/jobs/{jobId:D}/result"))
            {
                Assert.Equal(HttpStatusCode.NotFound, resultResp.StatusCode);
                var problem = await ReadJsonAsync<ApiProblemDetails>(resultResp);
                Assert.Equal(ApiContractConstants.ErrorCodes.ResultNotAvailable, problem.ErrorCode);
            }

            using (var usageResp = await process2.HttpClient.GetAsync($"/api/v1/jobs/{jobId:D}/usage"))
            {
                Assert.Equal(HttpStatusCode.OK, usageResp.StatusCode);
                var usage = await ReadJsonAsync<JobUsageAuditResponse>(usageResp);
                Assert.True(usage.IsEligible);
                Assert.Equal("Cancelled", usage.Status);
                var attempt = Assert.Single(usage.Attempts);
                Assert.Equal(attempt1Id, attempt.AttemptId);
                Assert.Equal("Cancelled", attempt.Status);
                Assert.Equal("Unknown", attempt.ExecutionEvidence);
                Assert.Null(attempt.ExecutionDuration);
            }

            await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
            var usageRow = await verifyCtx.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == jobId);
            Assert.Equal(attempt1Id, usageRow.EligibilityAttemptId);
            Assert.Equal(JobStatus.Cancelled, usageRow.Status);
            Assert.Equal(0, await verifyCtx.JobResults.CountAsync(r => r.JobId == jobId));
        }
        finally
        {
            await SafeCleanupBarrierAsync(db, coordinator, "job_results", triggerName, functionName, lockKey, lockHeld);
        }
    }

    [Fact]
    public async Task Process_crash_on_final_retry_attempt_exhausts_to_failed_with_no_attempt_four()
    {
        const long lockKey = 35_030_2026_03L;
        const string triggerName = "tr_p130_pause_exhaust_result_insert";
        const string functionName = "fn_p130_pause_exhaust_result_insert";

        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        // Seed two prior started infrastructure-interrupted attempts so Process #1 executes attempt #3 (final allowed attempt).
        // Truncate to PostgreSQL timestamptz microsecond precision (10 ticks) for exact round-trip comparison.
        var rawUtc = DateTime.UtcNow.AddSeconds(-30);
        var baseUtc = new DateTime(rawUtc.Ticks - (rawUtc.Ticks % 10), DateTimeKind.Utc);
        var attempt1Id = Guid.NewGuid();
        var seed = PersistedJobSeedBuilder.CreateRetryPendingJob(
            baseUtc,
            priorAttemptStarted: true,
            attemptId: attempt1Id,
            trustedOwner: "p130-exhaust-owner");
        var jobId = seed.Job.JobId;
        var originalEligibilityUtc = seed.Job.InitialStartCommittedAtUtc!.Value;

        await using (var seedCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(seedCtx);
        }

        // Advance cleanly through attempt #2 as an expired started infrastructure interruption so attempt #3 is due now.
        var leasePort = new PostgreSqlJobExecutionLeasePort(db.DataSource);
        var claim2 = await leasePort.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), baseUtc.AddSeconds(10)));
        Assert.True(claim2.IsClaimed);
        Assert.Equal(2, claim2.Lease!.AttemptNumber);
        var start2 = await leasePort.CommitComputationStartAsync(new CommitStartCommand(
            jobId,
            claim2.Lease.AttemptId,
            claim2.Lease.FenceToken,
            "BoundedLocalSearch1D",
            "1.0.0",
            baseUtc.AddSeconds(11)));
        Assert.Equal(CommitStartOutcome.Started, start2.Outcome);

        var finalizationPort = new PostgreSqlJobFinalizationPort(db.DataSource);
        var interrupt2 = await finalizationPort.RecordInfrastructureInterruptionAsync(new InfrastructureInterruptionCommand(
            jobId,
            claim2.Lease.AttemptId,
            claim2.Lease.FenceToken,
            SolverExecutionEvidence.Unknown,
            ExecutionDuration: null,
            FailureDetail: "Simulated prior crash on attempt 2.",
            baseUtc.AddSeconds(12)));
        Assert.Equal(InfrastructureInterruptionOutcome.RetryScheduled, interrupt2.Outcome);

        await using (var dueConn = await db.OpenConnectionAsync())
        {
            await PostgresBarrierHelpers.ExecAsync(
                dueConn,
                transaction: null,
                "UPDATE public.jobs SET next_attempt_at_utc = @dueUtc WHERE job_id = @jobId;",
                default,
                ("dueUtc", DateTime.UtcNow.AddSeconds(-2)),
                ("jobId", jobId));
        }

        await using var coordinator = await db.OpenConnectionAsync();
        var lockHeld = false;

        try
        {
            await PostgresBarrierHelpers.InstallAdvisoryPauseTriggerAsync(
                db,
                "job_results",
                triggerName,
                functionName,
                "BEFORE INSERT",
                lockKey);
            await PostgresBarrierHelpers.AcquireAdvisoryLockAsync(coordinator, lockKey);
            lockHeld = true;

            int blockedBackendPid;
            Guid attempt3Id;

            await using (var process1 = await OwnedWebHostProcess.StartAsync(db.ConnectionString, ownerId: "p130-exhaust-owner"))
            {
                blockedBackendPid = await PostgresBarrierHelpers.WaitForAdvisoryLockWaiterAsync(db, lockKey, WaitTimeout);

                await using (var midCtx = PersistedJobSeedBuilder.CreateDbContext(db))
                {
                    var midJob = await midCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == jobId);
                    Assert.Equal(JobStatus.Running, midJob.Status);
                    Assert.Equal(3, midJob.AttemptCount);
                    var attempt3 = await midCtx.JobAttempts.AsNoTracking()
                        .SingleAsync(a => a.JobId == jobId && a.AttemptNumber == 3);
                    attempt3Id = attempt3.AttemptId;
                    Assert.Equal(AttemptStatus.Running, attempt3.Status);
                    Assert.Equal(SolverExecutionEvidence.Unknown, attempt3.ExecutionEvidence);
                }

                Assert.True(
                    await PostgresBarrierHelpers.IsBackendWaitingOnAdvisoryLockAsync(db, blockedBackendPid, lockKey),
                    $"PG backend PID {blockedBackendPid} is no longer parked on advisory lock {lockKey} before killing Process #{process1.ProcessId}.");
                _output.WriteLine($"[TA-032 S3] Killing owned Process #1 PID={process1.ProcessId} on final attempt #3 ({attempt3Id:D}), backend PID={blockedBackendPid}.");
                await process1.KillCrashAsync();
            }

            await PostgresBarrierHelpers.ReleaseAdvisoryLockAsync(coordinator, lockKey);
            lockHeld = false;
            await PostgresBarrierHelpers.WaitForBackendExitAsync(db, blockedBackendPid, WaitTimeout);
            await PostgresBarrierHelpers.DropTriggerAndFunctionAsync(db, "job_results", triggerName, functionName);

            await PostgresBarrierHelpers.ExpireActiveLeaseAsync(db, jobId, DateTime.UtcNow.AddSeconds(-5));

            await using var process2 = await OwnedWebHostProcess.StartAsync(db.ConnectionString, ownerId: "p130-exhaust-owner");
            _output.WriteLine($"[TA-032 S3] Started Process #2 PID={process2.ProcessId} to exhaust job {jobId:D}.");

            var finalStatus = await PollUntilTerminalAsync(process2.HttpClient, jobId);
            Assert.Equal("Failed", finalStatus.Status);
            Assert.Equal("Failed", finalStatus.TerminationReason);
            Assert.Equal("InfrastructureRetriesExhausted", finalStatus.FailureReason);
            Assert.False(finalStatus.HasRetainedPlan);
            Assert.Equal(3, finalStatus.AttemptCount);

            using (var resultResp = await process2.HttpClient.GetAsync($"/api/v1/jobs/{jobId:D}/result"))
            {
                Assert.Equal(HttpStatusCode.NotFound, resultResp.StatusCode);
            }

            using (var usageResp = await process2.HttpClient.GetAsync($"/api/v1/jobs/{jobId:D}/usage"))
            {
                Assert.Equal(HttpStatusCode.OK, usageResp.StatusCode);
                var usage = await ReadJsonAsync<JobUsageAuditResponse>(usageResp);
                Assert.True(usage.IsEligible);
                Assert.Equal("Failed", usage.Status);
                Assert.Equal("InfrastructureRetriesExhausted", usage.FailureReason);
                Assert.Equal(3, usage.Attempts.Count);

                var attempt3 = usage.Attempts.Single(a => a.AttemptNumber == 3);
                Assert.Equal(attempt3Id, attempt3.AttemptId);
                Assert.Equal("InfrastructureInterrupted", attempt3.Status);
                Assert.Equal("Unknown", attempt3.ExecutionEvidence);
                Assert.Null(attempt3.ExecutionDuration);
            }

            await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
            var usageRow = await verifyCtx.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == jobId);
            Assert.Equal(attempt1Id, usageRow.EligibilityAttemptId);
            Assert.Equal(originalEligibilityUtc, usageRow.EligibleRecordedAtUtc);
            Assert.Equal(JobStatus.Failed, usageRow.Status);
            Assert.Equal(JobFailureReason.InfrastructureRetriesExhausted, usageRow.FailureReason);
            Assert.Equal(0, await verifyCtx.JobResults.CountAsync(r => r.JobId == jobId));
        }
        finally
        {
            await SafeCleanupBarrierAsync(db, coordinator, "job_results", triggerName, functionName, lockKey, lockHeld);
        }
    }

    [Fact]
    public async Task Process_crash_before_start_commit_and_cancel_closes_attempt_with_zero_eligibility()
    {
        const long lockKey = 35_030_2026_04L;
        const string triggerName = "tr_p130_pause_usage_insert";
        const string functionName = "fn_p130_pause_usage_insert";

        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        await using var coordinator = await db.OpenConnectionAsync();
        var lockHeld = false;

        try
        {
            await PostgresBarrierHelpers.InstallAdvisoryPauseTriggerAsync(
                db,
                "job_usage_records",
                triggerName,
                functionName,
                "BEFORE INSERT",
                lockKey);
            await PostgresBarrierHelpers.AcquireAdvisoryLockAsync(coordinator, lockKey);
            lockHeld = true;

            Guid jobId;
            Guid attempt1Id;
            int blockedBackendPid;

            await using (var process1 = await OwnedWebHostProcess.StartAsync(db.ConnectionString, ownerId: "p130-prestart-owner"))
            {
                var submitted = await SubmitJobAsync(process1.HttpClient, "p130-crash-prestart-1");
                jobId = submitted.JobId;

                blockedBackendPid = await PostgresBarrierHelpers.WaitForAdvisoryLockWaiterAsync(db, lockKey, WaitTimeout);

                await using (var midCtx = PersistedJobSeedBuilder.CreateDbContext(db))
                {
                    var attempt = await midCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == jobId);
                    attempt1Id = attempt.AttemptId;
                    Assert.Equal(AttemptStatus.Claimed, attempt.Status);
                    Assert.Equal(SolverExecutionEvidence.NotStarted, attempt.ExecutionEvidence);
                    Assert.Null(attempt.StartedAtUtc);
                    Assert.Equal(0, await midCtx.JobUsageRecords.CountAsync(u => u.JobId == jobId));
                }

                Assert.True(
                    await PostgresBarrierHelpers.IsBackendWaitingOnAdvisoryLockAsync(db, blockedBackendPid, lockKey),
                    $"PG backend PID {blockedBackendPid} is no longer parked on advisory lock {lockKey} before killing Process #{process1.ProcessId}.");
                _output.WriteLine($"[TA-032 S4] Killing owned Process #1 PID={process1.ProcessId} (backend PID={blockedBackendPid}) inside unstarted CommitComputationStartAsync.");
                await process1.KillCrashAsync();
            }

            await PostgresBarrierHelpers.ReleaseAdvisoryLockAsync(coordinator, lockKey);
            lockHeld = false;
            await PostgresBarrierHelpers.WaitForBackendExitAsync(db, blockedBackendPid, WaitTimeout);
            await PostgresBarrierHelpers.DropTriggerAndFunctionAsync(db, "job_usage_records", triggerName, functionName);

            await using (var postCrashCtx = PersistedJobSeedBuilder.CreateDbContext(db))
            {
                var job = await postCrashCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == jobId);
                Assert.Equal(JobStatus.Queued, job.Status);
                Assert.Null(job.InitialStartCommittedAtUtc);
                Assert.Equal(1, job.AttemptCount);
                Assert.Equal(0, await postCrashCtx.JobUsageRecords.CountAsync(u => u.JobId == jobId));
            }

            await PostgresBarrierHelpers.ExpireActiveLeaseAsync(db, jobId, DateTime.UtcNow.AddSeconds(-5));

            // Lease-free cancellation closes the existing unstarted attempt honestly without creating eligibility.
            await using (var cancelFactory = CreateNonWorkerFactory(db.ConnectionString, "p130-prestart-owner"))
            using (var cancelClient = cancelFactory.CreateClient())
            {
                using var cancelResp = await cancelClient.PostAsync($"/api/v1/jobs/{jobId:D}/cancel", content: null);
                Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);
                var cancelBody = await ReadJsonAsync<JobCancellationResponse>(cancelResp);
                Assert.Equal("FinalizedImmediately", cancelBody.Outcome);
                Assert.Equal("Cancelled", cancelBody.Status);
                Assert.Equal("Cancelled", cancelBody.TerminationReason);
            }

            // Starting Process #2 afterwards must never claim attempt #2 or create usage eligibility.
            await using var process2 = await OwnedWebHostProcess.StartAsync(db.ConnectionString, ownerId: "p130-prestart-owner");
            using (var usageResp = await process2.HttpClient.GetAsync($"/api/v1/jobs/{jobId:D}/usage"))
            {
                Assert.Equal(HttpStatusCode.OK, usageResp.StatusCode);
                var usage = await ReadJsonAsync<JobUsageAuditResponse>(usageResp);
                Assert.False(usage.IsEligible);
                Assert.Null(usage.EligibleRecordedAtUtc);
                Assert.Equal("Cancelled", usage.Status);
                var attempt = Assert.Single(usage.Attempts);
                Assert.Equal(attempt1Id, attempt.AttemptId);
                Assert.Equal("Cancelled", attempt.Status);
                Assert.Equal("NotStarted", attempt.ExecutionEvidence);
                Assert.Null(attempt.StartedAtUtc);
                Assert.Null(attempt.ExecutionDuration);
            }

            await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
            Assert.Equal(0, await verifyCtx.JobUsageRecords.CountAsync(u => u.JobId == jobId));
            Assert.Equal(1, await verifyCtx.JobAttempts.CountAsync(a => a.JobId == jobId));
        }
        finally
        {
            await SafeCleanupBarrierAsync(db, coordinator, "job_usage_records", triggerName, functionName, lockKey, lockHeld);
        }
    }

    private static async Task SafeCleanupBarrierAsync(
        PostgresTestDatabase db,
        Npgsql.NpgsqlConnection coordinator,
        string tableName,
        string triggerName,
        string functionName,
        long lockKey,
        bool lockHeld)
    {
        if (lockHeld)
        {
            try
            {
                await PostgresBarrierHelpers.ReleaseAdvisoryLockAsync(coordinator, lockKey);
            }
            catch
            {
                // Best-effort cleanup after test teardown.
            }
        }

        try
        {
            await PostgresBarrierHelpers.DropTriggerAndFunctionAsync(db, tableName, triggerName, functionName);
        }
        catch
        {
            // Best-effort cleanup; isolated test database is dropped immediately after test.
        }
    }

    private static async Task<JobSubmissionResponse> SubmitJobAsync(HttpClient client, string idempotencyKey)
    {
        const string payload = """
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
                { "lineId": "L1", "length": "48", "quantity": 1 },
                { "lineId": "L2", "length": "49", "quantity": 1 }
              ]
            }
            """;

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/jobs")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return await ReadJsonAsync<JobSubmissionResponse>(response);
    }

    private static async Task<JobStatusResponse> PollUntilTerminalAsync(HttpClient client, Guid jobId)
    {
        var deadline = DateTime.UtcNow.Add(WaitTimeout);
        while (DateTime.UtcNow < deadline)
        {
            using var response = await client.GetAsync($"/api/v1/jobs/{jobId:D}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var status = await ReadJsonAsync<JobStatusResponse>(response);
            if (status.Status is "Succeeded" or "Failed" or "Cancelled" or "TimedOut")
            {
                return status;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"Timed out waiting for job '{jobId:D}' to reach terminal state.");
    }

    private static WebApplicationFactory<Program> CreateNonWorkerFactory(string connectionString, string ownerId)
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
            builder.ConfigureServices(static services =>
            {
                var workerDescriptors = services
                    .Where(static d => d.ServiceType == typeof(IHostedService)
                        && d.ImplementationType?.Name == "DurableJobWorker")
                    .ToList();
                foreach (var descriptor in workerDescriptors)
                {
                    services.Remove(descriptor);
                }
            });
        });
    }

    private static async Task<T> ReadJsonAsync<T>(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();
        var value = JsonSerializer.Deserialize<T>(json, ApiJsonSerialization.StrictOptions);
        return value ?? throw new InvalidOperationException($"Failed to deserialize response as {typeof(T).Name}: {json}");
    }
}
