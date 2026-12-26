using System.Net;
using System.Text.Json;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Application.Optimization;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.IntegrationTests.Fixtures;
using CuttingOptimizer.Persistence.Jobs;
using CuttingOptimizer.Shared.Contracts.V1;
using CuttingOptimizer.Web.Contracts.V1;
using CuttingOptimizer.Web.Http;
using CuttingOptimizer.Web.Workers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace CuttingOptimizer.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class CancellationEndpointTests
{
    private static readonly DateTime BaseTimeUtc = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan LockWaitTimeout = TimeSpan.FromSeconds(10);

    private readonly PostgreSqlContainerFixture _fixture;

    public CancellationEndpointTests(PostgreSqlContainerFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Unconfigured_database_returns_400_for_invalid_job_id_and_503_for_valid_job_id()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(static builder =>
        {
            builder.UseSetting("ConnectionStrings:CuttingOptimizer", string.Empty);
        });
        using var client = factory.CreateClient();

        using (var nonUuidResp = await client.PostAsync("/api/v1/jobs/not-a-uuid/cancel", null))
        {
            var problem = await ReadProblemAsync(nonUuidResp);
            AssertProblemEnvelope(problem, 400, ApiContractConstants.ErrorCodes.InvalidJobId);
            Assert.Contains(problem.Errors, static e => e.Field == "id" && e.Code == ApiContractConstants.FieldErrorCodes.InvalidFormat);
        }

        using (var emptyGuidResp = await client.PostAsync($"/api/v1/jobs/{Guid.Empty:D}/cancel", null))
        {
            AssertProblemEnvelope(await ReadProblemAsync(emptyGuidResp), 400, ApiContractConstants.ErrorCodes.InvalidJobId);
        }

        using (var validIdResp = await client.PostAsync($"/api/v1/jobs/{Guid.NewGuid():D}/cancel", null))
        {
            var rawBody = await validIdResp.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.ServiceUnavailable, validIdResp.StatusCode);
            Assert.DoesNotContain("ConnectionString", rawBody, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Npgsql", rawBody, StringComparison.OrdinalIgnoreCase);
            var problem = JsonSerializer.Deserialize<ApiProblemDetails>(rawBody, ApiJsonSerialization.StrictOptions)!;
            AssertProblemEnvelope(problem, 503, ApiContractConstants.ErrorCodes.PersistenceUnavailable);
        }
    }

    [Fact]
    public async Task Invalid_job_id_returns_400_and_unknown_job_returns_404_without_body_or_idempotency_key()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        await using var factory = CreateWebFactory(db.ConnectionString, new ControlledTimeProvider(BaseTimeUtc));
        using var client = factory.CreateClient();

        using (var badResp = await client.PostAsync("/api/v1/jobs/bad-id/cancel", null))
        {
            var problem = await ReadProblemAsync(badResp);
            AssertProblemEnvelope(problem, 400, ApiContractConstants.ErrorCodes.InvalidJobId);
        }

        using (var notFoundResp = await client.PostAsync($"/api/v1/jobs/{Guid.NewGuid():D}/cancel", null))
        {
            var problem = await ReadProblemAsync(notFoundResp);
            AssertProblemEnvelope(problem, 404, ApiContractConstants.ErrorCodes.JobNotFound);
        }
    }

    [Fact]
    public async Task Cancel_queued_unstarted_job_finalizes_immediately_without_eligibility_and_blocks_claim()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var clock = new ControlledTimeProvider(BaseTimeUtc);
        var seed = PersistedJobSeedBuilder.CreateQueuedJob(BaseTimeUtc);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
        }

        clock.Advance(TimeSpan.FromSeconds(2));
        var cancelTime = clock.GetUtcNow().UtcDateTime;

        await using var factory = CreateWebFactory(db.ConnectionString, clock);
        using var client = factory.CreateClient();

        using var cancelResp = await client.PostAsync($"/api/v1/jobs/{seed.Job.JobId:D}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);
        var cancel = await ReadJsonAsync<JobCancellationResponse>(cancelResp);
        Assert.Equal(ApiContractConstants.SchemaVersion, cancel.SchemaVersion);
        Assert.Equal(seed.Job.JobId, cancel.JobId);
        Assert.Equal("FinalizedImmediately", cancel.Outcome);
        Assert.Equal("Cancelled", cancel.Status);
        Assert.Equal("Cancelled", cancel.TerminationReason);
        Assert.Equal(cancelTime, cancel.CancellationRequestedAtUtc);
        Assert.Equal(cancelTime, cancel.CompletedAtUtc);

        using var usageResp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/usage");
        Assert.Equal(HttpStatusCode.OK, usageResp.StatusCode);
        var usage = await ReadJsonAsync<JobUsageAuditResponse>(usageResp);
        Assert.False(usage.IsEligible);
        Assert.Null(usage.EligibleRecordedAtUtc);
        Assert.Equal("Cancelled", usage.Status);
        Assert.Empty(usage.Attempts);

        // Cancelled job must never be claimed by the worker.
        using (var scope = factory.Services.CreateScope())
        {
            var leasePort = scope.ServiceProvider.GetRequiredService<IJobExecutionLeasePort>();
            var claim = await leasePort.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), clock.GetUtcNow().UtcDateTime));
            Assert.False(claim.IsClaimed);
        }

        // Repeat cancel is idempotent and preserves the committed outcome and timestamps.
        clock.Advance(TimeSpan.FromSeconds(5));
        using var repeatResp = await client.PostAsync($"/api/v1/jobs/{seed.Job.JobId:D}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, repeatResp.StatusCode);
        var repeat = await ReadJsonAsync<JobCancellationResponse>(repeatResp);
        Assert.Equal("AlreadyTerminal", repeat.Outcome);
        Assert.Equal("Cancelled", repeat.Status);
        Assert.Equal("Cancelled", repeat.TerminationReason);
        Assert.Equal(cancelTime, repeat.CancellationRequestedAtUtc);
        Assert.Equal(cancelTime, repeat.CompletedAtUtc);
    }

    [Fact]
    public async Task Cancel_live_claimed_unstarted_attempt_records_pending_without_eligibility_and_blocks_start()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var clock = new ControlledTimeProvider(BaseTimeUtc);
        var attemptId = Guid.NewGuid();
        var seed = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(BaseTimeUtc, attemptId: attemptId);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
        }

        clock.Advance(TimeSpan.FromSeconds(3));
        var firstCancelTime = clock.GetUtcNow().UtcDateTime;

        await using var factory = CreateWebFactory(db.ConnectionString, clock);
        using var client = factory.CreateClient();

        using var firstResp = await client.PostAsync($"/api/v1/jobs/{seed.Job.JobId:D}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, firstResp.StatusCode);
        var first = await ReadJsonAsync<JobCancellationResponse>(firstResp);
        Assert.Equal("InterruptionRecordedPending", first.Outcome);
        Assert.Equal("Queued", first.Status);
        Assert.Null(first.TerminationReason);
        Assert.Null(first.CompletedAtUtc);
        Assert.Equal(firstCancelTime, first.CancellationRequestedAtUtc);

        // Repeat cancel while still pending must preserve original cancellation timestamp.
        clock.Advance(TimeSpan.FromSeconds(2));
        using var repeatResp = await client.PostAsync($"/api/v1/jobs/{seed.Job.JobId:D}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, repeatResp.StatusCode);
        var repeat = await ReadJsonAsync<JobCancellationResponse>(repeatResp);
        Assert.Equal("InterruptionRecordedPending", repeat.Outcome);
        Assert.Equal("Queued", repeat.Status);
        Assert.Null(repeat.TerminationReason);
        Assert.Null(repeat.CompletedAtUtc);
        Assert.Equal(firstCancelTime, repeat.CancellationRequestedAtUtc);

        // Claimed-but-unstarted attempt exists without usage eligibility.
        using (var usageResp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/usage"))
        {
            var usage = await ReadJsonAsync<JobUsageAuditResponse>(usageResp);
            Assert.False(usage.IsEligible);
            Assert.Null(usage.EligibleRecordedAtUtc);
            var attempt = Assert.Single(usage.Attempts);
            Assert.Equal(attemptId, attempt.AttemptId);
            Assert.Equal("NotStarted", attempt.ExecutionEvidence);
            Assert.Null(attempt.ExecutionDuration);
        }

        // Start commit is blocked by durable pending cancellation, and finalization closes the attempt honestly.
        using (var scope = factory.Services.CreateScope())
        {
            var leasePort = scope.ServiceProvider.GetRequiredService<IJobExecutionLeasePort>();
            var startResult = await leasePort.CommitComputationStartAsync(new CommitStartCommand(
                seed.Job.JobId,
                attemptId,
                seed.Job.FenceToken,
                BoundedLocalSearchOptimizer.DefaultAlgorithmName,
                BoundedLocalSearchOptimizer.DefaultAlgorithmVersion,
                clock.GetUtcNow().UtcDateTime));
            Assert.Equal(CommitStartOutcome.BlockedByInterruption, startResult.Outcome);
            Assert.Null(startResult.InitialStartCommittedAtUtc);

            var finalizationPort = scope.ServiceProvider.GetRequiredService<IJobFinalizationPort>();
            var finalization = await finalizationPort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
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
                clock.GetUtcNow().UtcDateTime));
            Assert.Equal(FinalizationOutcome.Finalized, finalization.Outcome);
        }

        using (var finalUsageResp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/usage"))
        {
            var usage = await ReadJsonAsync<JobUsageAuditResponse>(finalUsageResp);
            Assert.False(usage.IsEligible);
            Assert.Equal("Cancelled", usage.Status);
            var attempt = Assert.Single(usage.Attempts);
            Assert.Equal("Cancelled", attempt.Status);
            Assert.Equal("NotStarted", attempt.ExecutionEvidence);
            Assert.Null(attempt.ExecutionDuration);
            Assert.Null(attempt.RawSolverTerminationReason);
        }
    }

    [Fact]
    public async Task Cancel_expired_claimed_unstarted_attempt_finalizes_immediately_without_eligibility()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var clock = new ControlledTimeProvider(BaseTimeUtc);
        var attemptId = Guid.NewGuid();
        var seed = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(BaseTimeUtc, attemptId: attemptId);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
        }

        clock.Advance(JobExecutionPolicy.LeaseDuration + TimeSpan.FromSeconds(5));
        await using var factory = CreateWebFactory(db.ConnectionString, clock);
        using var client = factory.CreateClient();

        using var cancelResp = await client.PostAsync($"/api/v1/jobs/{seed.Job.JobId:D}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);
        var cancel = await ReadJsonAsync<JobCancellationResponse>(cancelResp);
        Assert.Equal("FinalizedImmediately", cancel.Outcome);
        Assert.Equal("Cancelled", cancel.Status);
        Assert.Equal("Cancelled", cancel.TerminationReason);
        Assert.NotNull(cancel.CompletedAtUtc);

        using var usageResp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/usage");
        var usage = await ReadJsonAsync<JobUsageAuditResponse>(usageResp);
        Assert.False(usage.IsEligible);
        var attempt = Assert.Single(usage.Attempts);
        Assert.Equal(attemptId, attempt.AttemptId);
        Assert.Equal("Cancelled", attempt.Status);
        Assert.Equal("NotStarted", attempt.ExecutionEvidence);
        Assert.Null(attempt.ExecutionDuration);
        Assert.Null(attempt.RawSolverTerminationReason);
    }

    [Fact]
    public async Task Cancel_started_running_job_preserves_eligibility_and_beats_concurrent_completion()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var clock = new ControlledTimeProvider(BaseTimeUtc);
        var problem = PersistedJobSeedBuilder.CreateSampleProblem();
        var limits = PersistedJobSeedBuilder.CreateSampleLimits();
        var attemptId = Guid.NewGuid();
        var state = OptimizationJobState.CreateAccepted(
            Guid.NewGuid(),
            $"idem-{Guid.NewGuid():N}",
            RequestFingerprintCalculator.Compute(problem).Value,
            PersistedJobSeedBuilder.DefaultOwner,
            problem,
            limits,
            BaseTimeUtc);
        state = state.TryClaimAttempt(attemptId, BaseTimeUtc.AddSeconds(1)).Value!;
        state = state.TryCommitStart(
            attemptId,
            state.FenceToken,
            BoundedLocalSearchOptimizer.DefaultAlgorithmName,
            BoundedLocalSearchOptimizer.DefaultAlgorithmVersion,
            BaseTimeUtc.AddSeconds(2)).Value!;
        var seed = PersistedJobSeedBuilder.FromJobState(state);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
        }

        var originalEligibleAt = seed.Job.InitialStartCommittedAtUtc;
        Assert.NotNull(originalEligibleAt);

        clock.Advance(TimeSpan.FromSeconds(4));
        await using var factory = CreateWebFactory(db.ConnectionString, clock);
        using var client = factory.CreateClient();

        using var cancelResp = await client.PostAsync($"/api/v1/jobs/{seed.Job.JobId:D}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);
        var cancel = await ReadJsonAsync<JobCancellationResponse>(cancelResp);
        Assert.Equal("InterruptionRecordedPending", cancel.Outcome);
        Assert.Equal("Running", cancel.Status);
        Assert.Null(cancel.TerminationReason);
        Assert.Null(cancel.CompletedAtUtc);
        Assert.Equal(clock.GetUtcNow().UtcDateTime, cancel.CancellationRequestedAtUtc);

        // Concurrent completion commits with a validated Completed plan; cancellation must win while preserving raw solver stop.
        var optimizer = new BoundedLocalSearchOptimizer();
        var rawResult = optimizer.Optimize(problem, limits, CancellationToken.None);
        Assert.NotNull(rawResult.SelectedPlan);

        using (var scope = factory.Services.CreateScope())
        {
            var finalizationPort = scope.ServiceProvider.GetRequiredService<IJobFinalizationPort>();
            var finalization = await finalizationPort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
                seed.Job.JobId,
                attemptId,
                seed.Job.FenceToken,
                SolverTerminationReason.Completed,
                rawResult.SelectedPlan,
                TimeSpan.FromMilliseconds(25),
                rawResult.SelectedPlan!.AlgorithmName,
                rawResult.SelectedPlan.AlgorithmVersion,
                FailureReason: null,
                FailureDetail: null,
                clock.GetUtcNow().UtcDateTime));
            Assert.Equal(FinalizationOutcome.Finalized, finalization.Outcome);
            Assert.Equal(JobStatus.Cancelled, finalization.Snapshot!.Status);
        }

        using (var resultResp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/result"))
        {
            Assert.Equal(HttpStatusCode.OK, resultResp.StatusCode);
            var result = await ReadJsonAsync<JobResultResponse>(resultResp);
            Assert.Equal("Cancelled", result.Status);
            Assert.Equal("Cancelled", result.TerminationReason);
            Assert.Equal("Completed", result.SolverTerminationReason);
            Assert.False(result.OptimalityProven);
        }

        using (var usageResp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/usage"))
        {
            var usage = await ReadJsonAsync<JobUsageAuditResponse>(usageResp);
            Assert.True(usage.IsEligible);
            Assert.Equal(originalEligibleAt, usage.EligibleRecordedAtUtc);
            Assert.Equal("Cancelled", usage.Status);
            Assert.Equal("Completed", usage.SolverTerminationReason);
        }
    }

    [Fact]
    public async Task Cancel_queued_retry_after_prior_start_preserves_eligibility_and_blocks_retry()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var clock = new ControlledTimeProvider(BaseTimeUtc);
        var seed = PersistedJobSeedBuilder.CreateRetryPendingJob(BaseTimeUtc, priorAttemptStarted: true);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
        }

        var originalEligibleAt = seed.Job.InitialStartCommittedAtUtc;
        Assert.NotNull(originalEligibleAt);

        clock.Advance(TimeSpan.FromSeconds(1));
        await using var factory = CreateWebFactory(db.ConnectionString, clock);
        using var client = factory.CreateClient();

        using var cancelResp = await client.PostAsync($"/api/v1/jobs/{seed.Job.JobId:D}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);
        var cancel = await ReadJsonAsync<JobCancellationResponse>(cancelResp);
        Assert.Equal("FinalizedImmediately", cancel.Outcome);
        Assert.Equal("Cancelled", cancel.Status);
        Assert.Equal("Cancelled", cancel.TerminationReason);

        using (var usageResp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/usage"))
        {
            var usage = await ReadJsonAsync<JobUsageAuditResponse>(usageResp);
            Assert.True(usage.IsEligible);
            Assert.Equal(originalEligibleAt, usage.EligibleRecordedAtUtc);
            Assert.Equal("Cancelled", usage.Status);
            Assert.Single(usage.Attempts);
        }

        // Advance well past the retry backoff delay and confirm no retry claim is ever issued.
        clock.Advance(TimeSpan.FromMinutes(1));
        using (var scope = factory.Services.CreateScope())
        {
            var leasePort = scope.ServiceProvider.GetRequiredService<IJobExecutionLeasePort>();
            var claim = await leasePort.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), clock.GetUtcNow().UtcDateTime));
            Assert.False(claim.IsClaimed);
        }
    }

    [Fact]
    public async Task Cancel_expired_lease_running_job_converges_cancelled_with_unknown_evidence_and_no_retry()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var clock = new ControlledTimeProvider(BaseTimeUtc);
        var attemptId = Guid.NewGuid();
        var seed = PersistedJobSeedBuilder.CreateRunningJob(BaseTimeUtc, attemptId: attemptId);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
        }

        clock.Advance(JobExecutionPolicy.LeaseDuration + TimeSpan.FromSeconds(5));
        await using var factory = CreateWebFactory(db.ConnectionString, clock);
        using var client = factory.CreateClient();

        using var cancelResp = await client.PostAsync($"/api/v1/jobs/{seed.Job.JobId:D}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);
        var cancel = await ReadJsonAsync<JobCancellationResponse>(cancelResp);
        Assert.Equal("FinalizedImmediately", cancel.Outcome);
        Assert.Equal("Cancelled", cancel.Status);
        Assert.Equal("Cancelled", cancel.TerminationReason);

        using (var usageResp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/usage"))
        {
            var usage = await ReadJsonAsync<JobUsageAuditResponse>(usageResp);
            Assert.True(usage.IsEligible);
            var attempt = Assert.Single(usage.Attempts);
            Assert.Equal(attemptId, attempt.AttemptId);
            Assert.Equal("Cancelled", attempt.Status);
            Assert.Equal("Unknown", attempt.ExecutionEvidence);
            Assert.Null(attempt.ExecutionDuration);
            Assert.Null(attempt.RawSolverTerminationReason);
        }

        using (var scope = factory.Services.CreateScope())
        {
            var leasePort = scope.ServiceProvider.GetRequiredService<IJobExecutionLeasePort>();
            var claim = await leasePort.TryClaimNextAsync(new ClaimAttemptCommand(Guid.NewGuid(), clock.GetUtcNow().UtcDateTime));
            Assert.False(claim.IsClaimed);
        }
    }

    [Fact]
    public async Task Cancel_already_terminal_jobs_returns_200_already_terminal_without_rewriting_state()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var succeeded = PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc);
        var failed = PersistedJobSeedBuilder.CreateFailedJob(BaseTimeUtc.AddSeconds(1));
        var timedOut = PersistedJobSeedBuilder.CreateTimedOutJob(BaseTimeUtc.AddSeconds(2), retainPlan: false);
        var cancelled = PersistedJobSeedBuilder.CreateCancelledJob(BaseTimeUtc.AddSeconds(3), started: false, retainPlan: false);

        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await succeeded.SaveAsync(setupDb);
            await failed.SaveAsync(setupDb);
            await timedOut.SaveAsync(setupDb);
            await cancelled.SaveAsync(setupDb);
        }

        var clock = new ControlledTimeProvider(BaseTimeUtc.AddMinutes(5));
        await using var factory = CreateWebFactory(db.ConnectionString, clock);
        using var client = factory.CreateClient();

        using (var resp = await client.PostAsync($"/api/v1/jobs/{succeeded.Job.JobId:D}/cancel", null))
        {
            var body = await ReadJsonAsync<JobCancellationResponse>(resp);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            Assert.Equal("AlreadyTerminal", body.Outcome);
            Assert.Equal("Succeeded", body.Status);
            Assert.Equal("Completed", body.TerminationReason);
            Assert.Null(body.CancellationRequestedAtUtc);
            Assert.Equal(succeeded.Job.CompletedAtUtc, body.CompletedAtUtc);
        }

        using (var resp = await client.PostAsync($"/api/v1/jobs/{failed.Job.JobId:D}/cancel", null))
        {
            var body = await ReadJsonAsync<JobCancellationResponse>(resp);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            Assert.Equal("AlreadyTerminal", body.Outcome);
            Assert.Equal("Failed", body.Status);
            Assert.Equal("Failed", body.TerminationReason);
            Assert.Null(body.CancellationRequestedAtUtc);
        }

        using (var resp = await client.PostAsync($"/api/v1/jobs/{timedOut.Job.JobId:D}/cancel", null))
        {
            var body = await ReadJsonAsync<JobCancellationResponse>(resp);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            Assert.Equal("AlreadyTerminal", body.Outcome);
            Assert.Equal("TimedOut", body.Status);
            Assert.Equal("TimedOut", body.TerminationReason);
            Assert.Null(body.CancellationRequestedAtUtc);
        }

        using (var resp = await client.PostAsync($"/api/v1/jobs/{cancelled.Job.JobId:D}/cancel", null))
        {
            var body = await ReadJsonAsync<JobCancellationResponse>(resp);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            Assert.Equal("AlreadyTerminal", body.Outcome);
            Assert.Equal("Cancelled", body.Status);
            Assert.Equal("Cancelled", body.TerminationReason);
            Assert.NotNull(body.CancellationRequestedAtUtc);
        }

        using (var resultResp = await client.GetAsync($"/api/v1/jobs/{succeeded.Job.JobId:D}/result"))
        {
            Assert.Equal(HttpStatusCode.OK, resultResp.StatusCode);
            var result = await ReadJsonAsync<JobResultResponse>(resultResp);
            Assert.Equal("Succeeded", result.Status);
            Assert.Equal("Completed", result.TerminationReason);
        }
    }

    [Fact]
    public async Task Timeout_recorded_first_beats_later_http_cancel_and_converges_to_timed_out()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var clock = new ControlledTimeProvider(BaseTimeUtc);
        var attemptId = Guid.NewGuid();
        var seed = PersistedJobSeedBuilder.CreateRunningJob(BaseTimeUtc, attemptId: attemptId);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
        }

        await using var factory = CreateWebFactory(db.ConnectionString, clock);
        using var client = factory.CreateClient();

        using (var scope = factory.Services.CreateScope())
        {
            var finalizationPort = scope.ServiceProvider.GetRequiredService<IJobFinalizationPort>();
            var timeoutResult = await finalizationPort.RecordTimeoutAsync(new RecordTimeoutCommand(
                seed.Job.JobId,
                attemptId,
                seed.Job.FenceToken,
                clock.GetUtcNow().UtcDateTime));
            Assert.Equal(InterruptionRecordOutcome.InterruptionRecordedPending, timeoutResult.Outcome);
        }

        clock.Advance(TimeSpan.FromSeconds(1));
        using (var cancelResp = await client.PostAsync($"/api/v1/jobs/{seed.Job.JobId:D}/cancel", null))
        {
            Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);
            var body = await ReadJsonAsync<JobCancellationResponse>(cancelResp);
            Assert.Equal("InterruptionRecordedPending", body.Outcome);
            Assert.Equal("Running", body.Status);
            Assert.Null(body.TerminationReason);
            Assert.Null(body.CompletedAtUtc);
            // Timeout won first: do not fabricate a cancellation timestamp.
            Assert.Null(body.CancellationRequestedAtUtc);
        }

        clock.Advance(JobExecutionPolicy.LeaseDuration + TimeSpan.FromSeconds(2));
        using (var scope = factory.Services.CreateScope())
        {
            var recoveryPort = scope.ServiceProvider.GetRequiredService<IJobRecoveryPort>();
            var recovery = await recoveryPort.ReconcileExpiredLeaseAsync(seed.Job.JobId, clock.GetUtcNow().UtcDateTime);
            Assert.Equal(ExpiredLeaseReconciliationOutcome.FinalizedInterruption, recovery.Outcome);
            Assert.Equal(JobStatus.TimedOut, recovery.Snapshot!.Status);
        }

        using (var repeatResp = await client.PostAsync($"/api/v1/jobs/{seed.Job.JobId:D}/cancel", null))
        {
            Assert.Equal(HttpStatusCode.OK, repeatResp.StatusCode);
            var body = await ReadJsonAsync<JobCancellationResponse>(repeatResp);
            Assert.Equal("AlreadyTerminal", body.Outcome);
            Assert.Equal("TimedOut", body.Status);
            Assert.Equal("TimedOut", body.TerminationReason);
            Assert.Null(body.CancellationRequestedAtUtc);
        }
    }

    [Fact]
    public async Task Cancel_racing_with_terminal_commit_cannot_rewrite_committed_succeeded_outcome()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var clock = new ControlledTimeProvider(BaseTimeUtc);
        var attemptId = Guid.NewGuid();
        var seed = PersistedJobSeedBuilder.CreateRunningJob(BaseTimeUtc, attemptId: attemptId);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
        }

        await using var factory = CreateWebFactory(db.ConnectionString, clock);
        using var client = factory.CreateClient();

        // Hold a real row lock while transitioning the job to terminal Succeeded, forcing HTTP /cancel to wait on PG Lock.
        await using var lockerConn = new NpgsqlConnection(db.ConnectionString);
        await lockerConn.OpenAsync();
        await using var lockerTx = await lockerConn.BeginTransactionAsync();

        var completedAt = clock.GetUtcNow().UtcDateTime.AddSeconds(2);
        await using (var lockCmd = new NpgsqlCommand(
            """
            UPDATE public.jobs
            SET status = 'Succeeded',
                committed_termination_reason = 'Completed',
                raw_solver_termination_reason = 'Completed',
                active_attempt_id = NULL,
                lease_expires_at_utc = NULL,
                completed_at_utc = @completedAt,
                updated_at_utc = @completedAt
            WHERE job_id = @jobId;
            """,
            lockerConn,
            lockerTx))
        {
            lockCmd.Parameters.AddWithValue("completedAt", completedAt);
            lockCmd.Parameters.AddWithValue("jobId", seed.Job.JobId);
            Assert.Equal(1, await lockCmd.ExecuteNonQueryAsync());
        }

        await using (var usageCmd = new NpgsqlCommand(
            """
            UPDATE public.job_usage_records
            SET status = 'Succeeded',
                committed_termination_reason = 'Completed',
                raw_solver_termination_reason = 'Completed',
                completed_at_utc = @completedAt,
                updated_at_utc = @completedAt
            WHERE job_id = @jobId;
            """,
            lockerConn,
            lockerTx))
        {
            usageCmd.Parameters.AddWithValue("completedAt", completedAt);
            usageCmd.Parameters.AddWithValue("jobId", seed.Job.JobId);
            Assert.Equal(1, await usageCmd.ExecuteNonQueryAsync());
        }

        var cancelTask = client.PostAsync($"/api/v1/jobs/{seed.Job.JobId:D}/cancel", null);
        await WaitForBlockedLockQueryAsync(db.ConnectionString, seed.Job.JobId, "pending_interruption_kind");

        await lockerTx.CommitAsync();

        using var cancelResp = await cancelTask.WaitAsync(LockWaitTimeout);
        Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);
        var body = await ReadJsonAsync<JobCancellationResponse>(cancelResp);
        Assert.Equal("AlreadyTerminal", body.Outcome);
        Assert.Equal("Succeeded", body.Status);
        Assert.Equal("Completed", body.TerminationReason);
        Assert.Null(body.CancellationRequestedAtUtc);
        Assert.Equal(completedAt, body.CompletedAtUtc);
    }

    [Fact]
    public async Task Cancel_racing_with_initial_start_obeys_durable_commit_ordering_for_both_orders()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        // Order A: HTTP cancel holds row lock and pauses inside BEFORE UPDATE on an advisory lock while
        // CommitComputationStartAsync is genuinely in flight waiting on the row lock -> cancel commits first,
        // start is blocked, and no usage record / eligibility is committed.
        var clockA = new ControlledTimeProvider(BaseTimeUtc);
        var attemptA = Guid.NewGuid();
        var seedA = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(BaseTimeUtc, attemptId: attemptA);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seedA.SaveAsync(setupDb);
        }

        await using (var factoryA = CreateWebFactory(db.ConnectionString, clockA))
        {
            const long advisoryLockKey = 240_180_001L;
            using var clientA = factoryA.CreateClient();
            await using var barrierConn = new NpgsqlConnection(db.ConnectionString);
            await barrierConn.OpenAsync();
            var advisoryLockHeld = false;

            try
            {
                await using (var acquireCmd = new NpgsqlCommand("SELECT pg_advisory_lock(@key);", barrierConn))
                {
                    acquireCmd.Parameters.AddWithValue("key", advisoryLockKey);
                    await acquireCmd.ExecuteScalarAsync();
                    advisoryLockHeld = true;
                }

                await using (var installTriggerCmd = new NpgsqlCommand(
                    $$"""
                    CREATE OR REPLACE FUNCTION public.pause_cancel_for_test_fn()
                    RETURNS trigger
                    LANGUAGE plpgsql
                    AS $$
                    BEGIN
                        IF NEW.job_id = '{{seedA.Job.JobId:D}}'::uuid AND NEW.pending_interruption_kind = 'Cancellation' THEN
                            PERFORM pg_advisory_lock({{advisoryLockKey}});
                            PERFORM pg_advisory_unlock({{advisoryLockKey}});
                        END IF;
                        RETURN NEW;
                    END;
                    $$;

                    DROP TRIGGER IF EXISTS pause_cancel_for_test ON public.jobs;
                    CREATE TRIGGER pause_cancel_for_test
                    BEFORE UPDATE ON public.jobs
                    FOR EACH ROW
                    EXECUTE FUNCTION public.pause_cancel_for_test_fn();
                    """,
                    barrierConn))
                {
                    await installTriggerCmd.ExecuteNonQueryAsync();
                }

                var cancelTask = clientA.PostAsync($"/api/v1/jobs/{seedA.Job.JobId:D}/cancel", null);
                await WaitForLockWaitEventAsync(
                    db.ConnectionString,
                    seedA.Job.JobId,
                    ["advisory"],
                    "pending_interruption_kind");

                using var startScope = factoryA.Services.CreateScope();
                var leasePort = startScope.ServiceProvider.GetRequiredService<IJobExecutionLeasePort>();
                var startTask = leasePort.CommitComputationStartAsync(new CommitStartCommand(
                    seedA.Job.JobId,
                    attemptA,
                    seedA.Job.FenceToken,
                    BoundedLocalSearchOptimizer.DefaultAlgorithmName,
                    BoundedLocalSearchOptimizer.DefaultAlgorithmVersion,
                    clockA.GetUtcNow().UtcDateTime));

                await WaitForLockWaitEventAsync(
                    db.ConnectionString,
                    seedA.Job.JobId,
                    ["transactionid", "tuple"],
                    "expanded_piece_count");

                await using (var releaseCmd = new NpgsqlCommand("SELECT pg_advisory_unlock(@key);", barrierConn))
                {
                    releaseCmd.Parameters.AddWithValue("key", advisoryLockKey);
                    await releaseCmd.ExecuteScalarAsync();
                    advisoryLockHeld = false;
                }

                using var cancelResp = await cancelTask.WaitAsync(LockWaitTimeout);
                Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);
                var cancelBody = await ReadJsonAsync<JobCancellationResponse>(cancelResp);
                Assert.Equal("InterruptionRecordedPending", cancelBody.Outcome);
                Assert.Equal("Queued", cancelBody.Status);

                var startResult = await startTask.WaitAsync(LockWaitTimeout);
                Assert.Equal(CommitStartOutcome.BlockedByInterruption, startResult.Outcome);
                Assert.Null(startResult.InitialStartCommittedAtUtc);
            }
            finally
            {
                if (advisoryLockHeld)
                {
                    await using var unlockCmd = new NpgsqlCommand("SELECT pg_advisory_unlock(@key);", barrierConn);
                    unlockCmd.Parameters.AddWithValue("key", advisoryLockKey);
                    await unlockCmd.ExecuteScalarAsync();
                }

                await using var cleanupCmd = new NpgsqlCommand(
                    """
                    DROP TRIGGER IF EXISTS pause_cancel_for_test ON public.jobs;
                    DROP FUNCTION IF EXISTS public.pause_cancel_for_test_fn();
                    """,
                    barrierConn);
                await cleanupCmd.ExecuteNonQueryAsync();
            }

            using var usageRespA = await clientA.GetAsync($"/api/v1/jobs/{seedA.Job.JobId:D}/usage");
            Assert.Equal(HttpStatusCode.OK, usageRespA.StatusCode);
            var usageA = await ReadJsonAsync<JobUsageAuditResponse>(usageRespA);
            Assert.False(usageA.IsEligible);
            Assert.Null(usageA.EligibleRecordedAtUtc);

            await using var verifyDbA = PersistedJobSeedBuilder.CreateDbContext(db);
            Assert.False(await verifyDbA.JobUsageRecords.AsNoTracking().AnyAsync(r => r.JobId == seedA.Job.JobId));
        }

        // Order B: start commits while HTTP cancel waits on PG row lock -> cancel sees Running, preserves eligibility.
        var clockB = new ControlledTimeProvider(BaseTimeUtc.AddSeconds(10));
        var attemptB = Guid.NewGuid();
        var seedB = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(clockB.GetUtcNow().UtcDateTime, attemptId: attemptB);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seedB.SaveAsync(setupDb);
        }

        await using (var factoryB = CreateWebFactory(db.ConnectionString, clockB))
        {
            using var clientB = factoryB.CreateClient();
            await using var lockerConn = new NpgsqlConnection(db.ConnectionString);
            await lockerConn.OpenAsync();
            await using var lockerTx = await lockerConn.BeginTransactionAsync();

            await using (var lockCmd = new NpgsqlCommand(
                "SELECT 1 FROM public.jobs WHERE job_id = @jobId FOR UPDATE;",
                lockerConn,
                lockerTx))
            {
                lockCmd.Parameters.AddWithValue("jobId", seedB.Job.JobId);
                await lockCmd.ExecuteScalarAsync();
            }

            var cancelTask = clientB.PostAsync($"/api/v1/jobs/{seedB.Job.JobId:D}/cancel", null);
            await WaitForBlockedLockQueryAsync(db.ConnectionString, seedB.Job.JobId, "FOR UPDATE");

            var startTime = clockB.GetUtcNow().UtcDateTime.AddSeconds(1);
            await using (var startJobCmd = new NpgsqlCommand(
                """
                UPDATE public.jobs
                SET status = 'Running',
                    algorithm_name = 'BoundedLocalSearch1D',
                    algorithm_version = '1.0.0',
                    initial_start_committed_at_utc = @startTime,
                    updated_at_utc = @startTime
                WHERE job_id = @jobId;
                """,
                lockerConn,
                lockerTx))
            {
                startJobCmd.Parameters.AddWithValue("startTime", startTime);
                startJobCmd.Parameters.AddWithValue("jobId", seedB.Job.JobId);
                Assert.Equal(1, await startJobCmd.ExecuteNonQueryAsync());
            }

            await using (var startAttemptCmd = new NpgsqlCommand(
                """
                UPDATE public.job_attempts
                SET status = 'Running',
                    started_at_utc = @startTime,
                    execution_evidence = 'Unknown',
                    algorithm_name = 'BoundedLocalSearch1D',
                    algorithm_version = '1.0.0'
                WHERE job_id = @jobId AND attempt_id = @attemptId;
                """,
                lockerConn,
                lockerTx))
            {
                startAttemptCmd.Parameters.AddWithValue("startTime", startTime);
                startAttemptCmd.Parameters.AddWithValue("jobId", seedB.Job.JobId);
                startAttemptCmd.Parameters.AddWithValue("attemptId", attemptB);
                Assert.Equal(1, await startAttemptCmd.ExecuteNonQueryAsync());
            }

            await using (var insertUsageCmd = new NpgsqlCommand(
                """
                INSERT INTO public.job_usage_records (
                    job_id, eligibility_attempt_id, trusted_owner, expanded_piece_count,
                    eligible_recorded_at_utc, schema_version, effective_limits_json, status,
                    algorithm_name, algorithm_version, updated_at_utc)
                SELECT
                    job_id, @attemptId, trusted_owner, expanded_piece_count,
                    @startTime, schema_version, effective_limits_json, 'Running',
                    'BoundedLocalSearch1D', '1.0.0', @startTime
                FROM public.jobs
                WHERE job_id = @jobId;
                """,
                lockerConn,
                lockerTx))
            {
                insertUsageCmd.Parameters.AddWithValue("attemptId", attemptB);
                insertUsageCmd.Parameters.AddWithValue("startTime", startTime);
                insertUsageCmd.Parameters.AddWithValue("jobId", seedB.Job.JobId);
                Assert.Equal(1, await insertUsageCmd.ExecuteNonQueryAsync());
            }

            await lockerTx.CommitAsync();

            using var cancelResp = await cancelTask.WaitAsync(LockWaitTimeout);
            Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);
            var cancelBody = await ReadJsonAsync<JobCancellationResponse>(cancelResp);
            Assert.Equal("InterruptionRecordedPending", cancelBody.Outcome);
            Assert.Equal("Running", cancelBody.Status);
            Assert.Null(cancelBody.TerminationReason);
            Assert.NotNull(cancelBody.CancellationRequestedAtUtc);

            using var usageResp = await clientB.GetAsync($"/api/v1/jobs/{seedB.Job.JobId:D}/usage");
            var usage = await ReadJsonAsync<JobUsageAuditResponse>(usageResp);
            Assert.True(usage.IsEligible);
            Assert.Equal(startTime, usage.EligibleRecordedAtUtc);
        }
    }

    [Fact]
    public async Task Persistence_failure_and_fence_conflict_return_redacted_problem_details()
    {
        const string sentinelSecret = "SuperSecretCancelPassword_98765";
        var unreachableConnStr = $"Host=127.0.0.1;Port=1;Database=missing_db;Username=secret_user;Password={sentinelSecret};Timeout=1;Command Timeout=1";

        await using (var downFactory = CreateWebFactory(unreachableConnStr, new ControlledTimeProvider(BaseTimeUtc)))
        {
            using var client = downFactory.CreateClient();
            using var resp = await client.PostAsync($"/api/v1/jobs/{Guid.NewGuid():D}/cancel", null);
            var rawBody = await resp.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.ServiceUnavailable, resp.StatusCode);
            Assert.DoesNotContain(sentinelSecret, rawBody, StringComparison.Ordinal);
            Assert.DoesNotContain("Npgsql", rawBody, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SELECT ", rawBody, StringComparison.OrdinalIgnoreCase);
            var problem = JsonSerializer.Deserialize<ApiProblemDetails>(rawBody, ApiJsonSerialization.StrictOptions)!;
            AssertProblemEnvelope(problem, 503, ApiContractConstants.ErrorCodes.PersistenceUnavailable);
        }

        await using (var conflictFactory = CreateStubCancellationFactory(new StubCancellationPort(
            new InterruptionRecordResult(InterruptionRecordOutcome.FenceOrLeaseInvalid, null))))
        {
            using var client = conflictFactory.CreateClient();
            using var resp = await client.PostAsync($"/api/v1/jobs/{Guid.NewGuid():D}/cancel", null);
            AssertProblemEnvelope(await ReadProblemAsync(resp), 409, ApiContractConstants.ErrorCodes.JobStateConflict);
        }

        await using (var throwFactory = CreateStubCancellationFactory(new StubCancellationPort(
            new PersistenceUnavailableException("secret internal SQL detail"))))
        {
            using var client = throwFactory.CreateClient();
            using var resp = await client.PostAsync($"/api/v1/jobs/{Guid.NewGuid():D}/cancel", null);
            var rawBody = await resp.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.ServiceUnavailable, resp.StatusCode);
            Assert.DoesNotContain("secret internal SQL detail", rawBody, StringComparison.Ordinal);
            var problem = JsonSerializer.Deserialize<ApiProblemDetails>(rawBody, ApiJsonSerialization.StrictOptions)!;
            AssertProblemEnvelope(problem, 503, ApiContractConstants.ErrorCodes.PersistenceUnavailable);
        }
    }

    private static WebApplicationFactory<Program> CreateWebFactory(
        string connectionString,
        TimeProvider timeProvider)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:CuttingOptimizer", connectionString);
            builder.ConfigureAppConfiguration(static (_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["TrustedOwnership:OwnerId"] = PersistedJobSeedBuilder.DefaultOwner
                });
            });
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(timeProvider);

                var workerDescriptors = services
                    .Where(static d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(DurableJobWorker))
                    .ToList();
                foreach (var descriptor in workerDescriptors)
                {
                    services.Remove(descriptor);
                }
            });
        });
    }

    private static WebApplicationFactory<Program> CreateStubCancellationFactory(IJobCancellationPort stubPort)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:CuttingOptimizer", string.Empty);
            builder.ConfigureServices(services =>
            {
                services.AddSingleton(stubPort);
            });
        });
    }

    private static async Task WaitForBlockedLockQueryAsync(string connectionString, Guid jobId, string expectedQueryFragment)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        var deadline = DateTime.UtcNow + LockWaitTimeout;

        while (DateTime.UtcNow < deadline)
        {
            await using var cmd = new NpgsqlCommand(
                """
                SELECT COUNT(*)
                FROM pg_stat_activity
                WHERE datname = current_database()
                  AND pid <> pg_backend_pid()
                  AND wait_event_type = 'Lock'
                  AND query ILIKE '%' || @fragment || '%';
                """,
                conn);
            cmd.Parameters.AddWithValue("fragment", expectedQueryFragment);
            var count = (long)(await cmd.ExecuteScalarAsync())!;
            if (count > 0)
            {
                return;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException($"Timed out waiting for blocked PostgreSQL lock query for job '{jobId}' containing '{expectedQueryFragment}'.");
    }

    private static async Task WaitForLockWaitEventAsync(
        string connectionString,
        Guid jobId,
        string[] allowedWaitEvents,
        string expectedQueryFragment)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        var deadline = DateTime.UtcNow + LockWaitTimeout;

        while (DateTime.UtcNow < deadline)
        {
            await using var cmd = new NpgsqlCommand(
                """
                SELECT COUNT(*)
                FROM pg_stat_activity
                WHERE datname = current_database()
                  AND pid <> pg_backend_pid()
                  AND wait_event_type = 'Lock'
                  AND wait_event = ANY(@waitEvents)
                  AND query ILIKE '%' || @fragment || '%';
                """,
                conn);
            cmd.Parameters.AddWithValue("waitEvents", allowedWaitEvents);
            cmd.Parameters.AddWithValue("fragment", expectedQueryFragment);
            var count = (long)(await cmd.ExecuteScalarAsync())!;
            if (count > 0)
            {
                return;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException(
            $"Timed out waiting for PostgreSQL lock wait event ({string.Join("|", allowedWaitEvents)}) for job '{jobId}' containing '{expectedQueryFragment}'.");
    }

    private static async Task<T> ReadJsonAsync<T>(HttpResponseMessage response)
    {
        var raw = await response.Content.ReadAsStringAsync();
        var deserialized = JsonSerializer.Deserialize<T>(raw, ApiJsonSerialization.StrictOptions);
        Assert.NotNull(deserialized);
        return deserialized!;
    }

    private static async Task<ApiProblemDetails> ReadProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return await ReadJsonAsync<ApiProblemDetails>(response);
    }

    private static void AssertProblemEnvelope(ApiProblemDetails problem, int expectedStatus, string expectedErrorCode)
    {
        Assert.Equal(expectedStatus, problem.Status);
        Assert.Equal(ApiContractConstants.SchemaVersion, problem.SchemaVersion);
        Assert.Equal(expectedErrorCode, problem.ErrorCode);
        Assert.Equal($"{ApiContractConstants.ErrorTypePrefix}{expectedErrorCode}", problem.Type);
    }

    private sealed class StubCancellationPort : IJobCancellationPort
    {
        private readonly InterruptionRecordResult? _result;
        private readonly Exception? _exception;

        public StubCancellationPort(InterruptionRecordResult result)
        {
            _result = result;
        }

        public StubCancellationPort(Exception exception)
        {
            _exception = exception;
        }

        public Task<InterruptionRecordResult> RequestCancellationAsync(
            Guid jobId,
            DateTime utcNow,
            CancellationToken cancellationToken = default)
        {
            if (_exception is not null)
            {
                throw _exception;
            }

            return Task.FromResult(_result!);
        }
    }
}
