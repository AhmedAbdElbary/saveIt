using System.Net;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Application.Optimization;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.IntegrationTests.Fixtures;
using CuttingOptimizer.Persistence;
using CuttingOptimizer.Web.Workers;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CuttingOptimizer.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class DurableJobWorkerIntegrationTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(15);

    private readonly PostgreSqlContainerFixture _fixture;

    public DurableJobWorkerIntegrationTests(PostgreSqlContainerFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public void Web_host_skips_worker_without_connection_string_and_validates_scopes_when_configured()
    {
        using (var factoryWithoutDb = new WebApplicationFactory<Program>())
        {
            using var scope = factoryWithoutDb.Services.CreateScope();
            Assert.Null(scope.ServiceProvider.GetService<IJobExecutionLeasePort>());
            Assert.Empty(factoryWithoutDb.Services.GetServices<IHostedService>().OfType<DurableJobWorker>());
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCuttingOptimizerPersistence("Host=127.0.0.1;Port=5432;Database=unused;Username=u;Password=p");
        services.AddDurableJobWorker();

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        Assert.Single(provider.GetServices<IHostedService>().OfType<DurableJobWorker>());
        Assert.IsType<BoundedLocalSearchOptimizer>(provider.GetRequiredService<ICuttingOptimizer>());
        using var verifyScope = provider.CreateScope();
        Assert.NotNull(verifyScope.ServiceProvider.GetRequiredService<JobAttemptExecutor>());
        Assert.NotNull(verifyScope.ServiceProvider.GetRequiredService<IJobExecutionLeasePort>());
        Assert.NotNull(verifyScope.ServiceProvider.GetRequiredService<IJobFinalizationPort>());
        Assert.NotNull(verifyScope.ServiceProvider.GetRequiredService<IJobSubmissionPort>());
        Assert.NotNull(verifyScope.ServiceProvider.GetRequiredService<IJobQueryPort>());
        Assert.NotNull(verifyScope.ServiceProvider.GetRequiredService<IJobCancellationPort>());
    }

    [Fact]
    public async Task Persisted_job_survives_request_scope_and_executes_to_validated_completion_with_real_optimizer()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        Guid jobId;
        await using (var factory = CreateWebFactory(db.ConnectionString))
        {
            using (var requestScope = factory.Services.CreateScope())
            {
                var submission = requestScope.ServiceProvider.GetRequiredService<IJobSubmissionPort>();
                var problem = PersistedJobSeedBuilder.CreateSampleProblem();
                var limits = PersistedJobSeedBuilder.CreateSampleLimits(candidateEvaluations: 50_000, executionTime: TimeSpan.FromSeconds(5));
                var submitResult = await submission.AcceptAsync(
                    new JobSubmissionCommand(
                        Guid.NewGuid(),
                        $"idem-e2e-{Guid.NewGuid():N}",
                        RequestFingerprintCalculator.Compute(problem).Value,
                        "internal-owner",
                        problem,
                        limits,
                        DateTime.UtcNow));

                Assert.Equal(JobAcceptanceOutcome.Accepted, submitResult.Outcome);
                Assert.NotNull(submitResult.Snapshot);
                jobId = submitResult.Snapshot!.JobId;
            }

            // Force host startup by calling an HTTP endpoint; worker executes the persisted job asynchronously.
            using var client = factory.CreateClient();
            using var response = await client.GetAsync("/");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            await WaitForTerminalStatusAsync(db, jobId, JobStatus.Succeeded);
        }

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var query = new CuttingOptimizer.Persistence.Jobs.PostgreSqlJobQueryPort(verifyCtx);
        var committed = await query.GetCommittedResultAsync(jobId);
        Assert.Equal(CommittedJobResultAvailability.Available, committed.Availability);
        Assert.NotNull(committed.Result);
        Assert.Equal(JobStatus.Succeeded, committed.Result!.Status);
        Assert.Equal(JobTerminationReason.Completed, committed.Result.CommittedTerminationReason);
        Assert.Equal(BoundedLocalSearchOptimizer.DefaultAlgorithmName, committed.Result.Plan.AlgorithmName);
        Assert.Equal(BoundedLocalSearchOptimizer.DefaultAlgorithmVersion, committed.Result.Plan.AlgorithmVersion);
        Assert.False(committed.Result.Plan.OptimalityProven);

        var usage = await query.GetUsageAuditAsync(jobId);
        Assert.NotNull(usage);
        Assert.True(usage!.IsUsageEligible);
        Assert.Single(usage.Attempts);
        Assert.Equal(AttemptStatus.Succeeded, usage.Attempts[0].Status);
        Assert.Equal(SolverExecutionEvidence.Executed, usage.Attempts[0].ExecutionEvidence);
        Assert.NotNull(usage.Attempts[0].ExecutionDuration);
    }

    [Fact]
    public async Task Smaller_requested_evaluation_budget_produces_work_budget_exhausted_with_validated_plan()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        // Large enough problem to exceed a tiny evaluation budget during seed/local search,
        // while still finishing seeds within a slightly larger budget or producing a retained plan.
        var pieces = new List<RequiredPiece>();
        for (var i = 0; i < 6; i++)
        {
            pieces.Add(new RequiredPiece($"P{i}", LengthOperations.FromInternalUnits(32_000 + (i * 4_800), LengthUnit.Millimeter, allowZero: false), 2));
        }

        var problem = PersistedJobSeedBuilder.CreateSampleProblem(
            stockInternalUnits: 160_000,
            bladeWidthInternalUnits: 4_800,
            pieces: pieces);
        var tightLimits = PersistedJobSeedBuilder.CreateSampleLimits(
            candidateEvaluations: 30,
            executionTime: TimeSpan.FromSeconds(5));

        var seed = PersistedJobSeedBuilder.CreateQueuedJob(DateTime.UtcNow.AddSeconds(-1), problem: problem, limits: tightLimits);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(ctx);
        }

        using var host = BuildWorkerHost(db.ConnectionString, optimizer: null, TimeProvider.System);
        await host.StartAsync();

        var snapshot = await WaitForTerminalStatusAsync(db, seed.Job.JobId, JobStatus.Succeeded);
        await host.StopAsync();

        Assert.Equal(JobTerminationReason.WorkBudgetExhausted, snapshot.CommittedTerminationReason);
        Assert.Equal(SolverTerminationReason.WorkBudgetExhausted, snapshot.RawSolverTerminationReason);
        Assert.True(snapshot.HasRetainedPlan);
        Assert.True(snapshot.IsUsageEligible);
    }

    [Fact]
    public async Task Concurrent_user_cancellation_stops_long_solve_and_commits_cancelled_not_succeeded()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var seed = PersistedJobSeedBuilder.CreateQueuedJob(DateTime.UtcNow.AddSeconds(-1));
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(ctx);
        }

        var clock = new ControlledTimeProvider(DateTimeOffset.UtcNow);
        var enteredSolve = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var solverSawCancel = false;
        var fakeOptimizer = new BlockingFakeOptimizer((_, limits, token) =>
        {
            enteredSolve.TrySetResult();
            solverSawCancel = token.WaitHandle.WaitOne(TestTimeout);
            return new CuttingOptimizationResult(
                null,
                SolverTerminationReason.Cancelled,
                "BlockingFake",
                "1.0.0",
                1,
                limits.CandidateEvaluations,
                null,
                [],
                []);
        });

        using var host = BuildWorkerHost(db.ConnectionString, fakeOptimizer, clock);
        await host.StartAsync();
        await enteredSolve.Task.WaitAsync(TestTimeout);

        // Request durable cancellation while attempt is running.
        using (var scope = host.Services.CreateScope())
        {
            var cancelPort = scope.ServiceProvider.GetRequiredService<IJobCancellationPort>();
            var cancelResult = await cancelPort.RequestCancellationAsync(seed.Job.JobId, clock.GetUtcNow().UtcDateTime);
            Assert.Equal(InterruptionRecordOutcome.InterruptionRecordedPending, cancelResult.Outcome);
        }

        // Advance controlled clock by 5s so the renewal loop polls PostgreSQL and surfaces the cancellation.
        clock.Advance(JobExecutionPolicy.LeaseRenewalInterval);

        var snapshot = await WaitForTerminalStatusAsync(db, seed.Job.JobId, JobStatus.Cancelled);
        await host.StopAsync();

        Assert.True(solverSawCancel);
        Assert.Equal(JobTerminationReason.Cancelled, snapshot.CommittedTerminationReason);
        Assert.True(snapshot.IsUsageEligible);
        Assert.False(snapshot.HasRetainedPlan);
    }

    [Fact]
    public async Task Host_shutdown_mid_solve_records_infrastructure_interruption_and_schedules_retry_not_user_cancellation()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var seed = PersistedJobSeedBuilder.CreateQueuedJob(DateTime.UtcNow.AddSeconds(-1));
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(ctx);
        }

        var enteredSolve = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeOptimizer = new BlockingFakeOptimizer((_, limits, token) =>
        {
            enteredSolve.TrySetResult();
            token.WaitHandle.WaitOne(TestTimeout);
            return new CuttingOptimizationResult(
                null,
                SolverTerminationReason.Cancelled,
                "BlockingFake",
                "1.0.0",
                1,
                limits.CandidateEvaluations,
                null,
                [],
                []);
        });

        using var host = BuildWorkerHost(db.ConnectionString, fakeOptimizer, TimeProvider.System);
        await host.StartAsync();
        await enteredSolve.Task.WaitAsync(TestTimeout);

        // Graceful host shutdown must be classified as InfrastructureInterrupted (queued retry), NOT Cancelled.
        await host.StopAsync();

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var job = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
        Assert.Equal(JobStatus.Queued, job.Status);
        Assert.Null(job.PendingInterruptionKind);
        Assert.Null(job.ActiveAttemptId);
        Assert.NotNull(job.NextAttemptAtUtc);
        Assert.Equal(1, job.AttemptCount);
        Assert.NotNull(job.InitialStartCommittedAtUtc);

        var attempt = await verifyCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == seed.Job.JobId);
        Assert.Equal(AttemptStatus.InfrastructureInterrupted, attempt.Status);
        Assert.Equal(SolverExecutionEvidence.Executed, attempt.ExecutionEvidence);
        Assert.NotNull(attempt.ClosedAtUtc);
    }

    [Fact]
    public async Task Multiple_queued_jobs_execute_sequentially_with_peak_concurrency_of_one()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var created = DateTime.UtcNow.AddSeconds(-3);
        var jobIds = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            for (var i = 0; i < jobIds.Length; i++)
            {
                await PersistedJobSeedBuilder.CreateQueuedJob(created.AddMilliseconds(i * 10), jobId: jobIds[i]).SaveAsync(ctx);
            }
        }

        var active = 0;
        var peak = 0;
        var realOptimizer = new BoundedLocalSearchOptimizer();
        var trackingOptimizer = new BlockingFakeOptimizer(
            (problem, limits, token) =>
            {
                var current = Interlocked.Increment(ref active);
                UpdateMax(ref peak, current);
                try
                {
                    Thread.Sleep(50);
                    return realOptimizer.Optimize(problem, limits, token);
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
            },
            realOptimizer.AlgorithmName,
            realOptimizer.AlgorithmVersion);

        using var host = BuildWorkerHost(db.ConnectionString, trackingOptimizer, TimeProvider.System);
        await host.StartAsync();

        foreach (var id in jobIds)
        {
            await WaitForTerminalStatusAsync(db, id, JobStatus.Succeeded);
        }

        await host.StopAsync();
        Assert.Equal(1, peak);
    }

    [Fact]
    public async Task Slow_failing_poll_cycle_still_waits_full_poll_interval_before_retrying()
    {
        var clock = new ControlledTimeProvider(DateTimeOffset.UtcNow);
        var claimCalls = 0;
        var firstFailureReturned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondClaimStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(clock);
        services.AddScoped<IJobExecutionLeasePort>(_ =>
        {
            return new SlowFailingLeasePort(
                clock,
                () =>
                {
                    var current = Interlocked.Increment(ref claimCalls);
                    if (current == 2)
                    {
                        secondClaimStarted.TrySetResult();
                    }

                    return current;
                },
                () =>
                {
                    firstFailureReturned.TrySetResult();
                });
        });
        services.AddScoped<IJobFinalizationPort>(_ =>
        {
            return new UnusedFinalizationPort();
        });
        services.AddScoped<IJobRecoveryPort>(_ =>
        {
            return new UnusedRecoveryPort();
        });
        services.AddDurableJobWorker();

        using var provider = services.BuildServiceProvider();
        var worker = provider.GetServices<IHostedService>().OfType<DurableJobWorker>().Single();
        await worker.StartAsync(CancellationToken.None);

        // First cycle takes longer than 1s (advances clock by 2s) and then throws.
        await firstFailureReturned.Task.WaitAsync(TestTimeout);
        await Task.Delay(50);

        // Advancing by 999ms must NOT trigger the next poll yet; full 1s cooldown is required.
        clock.Advance(TimeSpan.FromMilliseconds(999));
        await Task.Delay(50);
        Assert.Equal(1, Volatile.Read(ref claimCalls));

        // Completing the full 1s cooldown triggers the second poll cycle.
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await secondClaimStarted.Task.WaitAsync(TestTimeout);

        await worker.StopAsync(CancellationToken.None);
        Assert.Equal(2, Volatile.Read(ref claimCalls));
    }

    [Fact]
    public async Task Startup_recovery_failure_blocks_claiming_and_retries_after_full_cooldown_before_claiming()
    {
        var clock = new ControlledTimeProvider(DateTimeOffset.UtcNow);
        var recoveryCalls = 0;
        var claimCalls = 0;
        var firstRecoveryFailed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRecoverySucceeded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstClaimStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(clock);
        services.AddScoped<IJobExecutionLeasePort>(_ =>
        {
            return new CountingEmptyLeasePort(() =>
            {
                if (Interlocked.Increment(ref claimCalls) == 1)
                {
                    firstClaimStarted.TrySetResult();
                }
            });
        });
        services.AddScoped<IJobFinalizationPort>(_ =>
        {
            return new UnusedFinalizationPort();
        });
        services.AddScoped<IJobRecoveryPort>(_ =>
        {
            return new ScriptedRecoveryPort((utcNow, maxCount, cursor) =>
            {
                var call = Interlocked.Increment(ref recoveryCalls);
                if (call == 1)
                {
                    firstRecoveryFailed.TrySetResult();
                    return Task.FromException<RecoveryCandidatePage>(new InvalidOperationException("Simulated startup recovery outage."));
                }

                if (call == 2)
                {
                    secondRecoverySucceeded.TrySetResult();
                }

                return Task.FromResult(new RecoveryCandidatePage(Array.Empty<RecoveryCandidate>(), null));
            });
        });
        services.AddDurableJobWorker();

        using var provider = services.BuildServiceProvider();
        var worker = provider.GetServices<IHostedService>().OfType<DurableJobWorker>().Single();
        await worker.StartAsync(CancellationToken.None);

        await firstRecoveryFailed.Task.WaitAsync(TestTimeout);
        await Task.Delay(50);
        Assert.Equal(1, Volatile.Read(ref recoveryCalls));
        Assert.Equal(0, Volatile.Read(ref claimCalls));

        // 999ms is strictly shorter than the 1s cooldown: startup recovery must not retry and claiming must stay blocked.
        clock.Advance(TimeSpan.FromMilliseconds(999));
        await Task.Delay(50);
        Assert.Equal(1, Volatile.Read(ref recoveryCalls));
        Assert.Equal(0, Volatile.Read(ref claimCalls));

        // Completing the full 1s cooldown retries startup recovery and allows claiming once it succeeds.
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await secondRecoverySucceeded.Task.WaitAsync(TestTimeout);
        await firstClaimStarted.Task.WaitAsync(TestTimeout);

        await worker.StopAsync(CancellationToken.None);
        Assert.Equal(2, Volatile.Read(ref recoveryCalls));
        Assert.Equal(1, Volatile.Read(ref claimCalls));
    }

    [Fact]
    public async Task Periodic_recovery_failure_waits_cooldown_resumes_claiming_and_does_not_retry_before_5s()
    {
        var clock = new ControlledTimeProvider(DateTimeOffset.UtcNow);
        var recoveryCalls = 0;
        var claimCalls = 0;
        var startupRecoveryDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRecoveryFailed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thirdRecoveryDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource? nextClaimSignal = null;

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(clock);
        services.AddScoped<IJobExecutionLeasePort>(_ =>
        {
            return new CountingEmptyLeasePort(() =>
            {
                Interlocked.Increment(ref claimCalls);
                Volatile.Read(ref nextClaimSignal)?.TrySetResult();
            });
        });
        services.AddScoped<IJobFinalizationPort>(_ =>
        {
            return new UnusedFinalizationPort();
        });
        services.AddScoped<IJobRecoveryPort>(_ =>
        {
            return new ScriptedRecoveryPort((utcNow, maxCount, cursor) =>
            {
                var call = Interlocked.Increment(ref recoveryCalls);
                if (call == 1)
                {
                    startupRecoveryDone.TrySetResult();
                    return Task.FromResult(new RecoveryCandidatePage(Array.Empty<RecoveryCandidate>(), null));
                }

                if (call == 2)
                {
                    secondRecoveryFailed.TrySetResult();
                    return Task.FromException<RecoveryCandidatePage>(new InvalidOperationException("Simulated periodic recovery outage."));
                }

                if (call == 3)
                {
                    thirdRecoveryDone.TrySetResult();
                }

                return Task.FromResult(new RecoveryCandidatePage(Array.Empty<RecoveryCandidate>(), null));
            });
        });
        services.AddDurableJobWorker();

        using var provider = services.BuildServiceProvider();
        var worker = provider.GetServices<IHostedService>().OfType<DurableJobWorker>().Single();
        await worker.StartAsync(CancellationToken.None);

        await startupRecoveryDone.Task.WaitAsync(TestTimeout);
        await Task.Delay(50);

        // Advance through 4 idle 1s ticks: periodic recovery must NOT fire before 5s elapses.
        for (var i = 0; i < 4; i++)
        {
            var tick = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref nextClaimSignal, tick);
            clock.Advance(JobExecutionPolicy.WorkerPollInterval);
            await tick.Task.WaitAsync(TestTimeout);
            Assert.Equal(1, Volatile.Read(ref recoveryCalls));
        }

        // Advance the 5th second: periodic recovery fires and throws.
        clock.Advance(JobExecutionPolicy.WorkerPollInterval);
        await secondRecoveryFailed.Task.WaitAsync(TestTimeout);
        await Task.Delay(50);
        var claimsAtFailure = Volatile.Read(ref claimCalls);

        // 999ms cooldown check: neither claiming nor recovery runs yet.
        clock.Advance(TimeSpan.FromMilliseconds(999));
        await Task.Delay(50);
        Assert.Equal(claimsAtFailure, Volatile.Read(ref claimCalls));
        Assert.Equal(2, Volatile.Read(ref recoveryCalls));

        // At 1s after failure, normal claiming resumes while periodic recovery stays deferred until 5s.
        var resumedClaim = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref nextClaimSignal, resumedClaim);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await resumedClaim.Task.WaitAsync(TestTimeout);
        Assert.Equal(claimsAtFailure + 1, Volatile.Read(ref claimCalls));
        Assert.Equal(2, Volatile.Read(ref recoveryCalls));

        // Advance 3 more idle seconds (total 4s since failure): still must NOT rerun periodic recovery.
        for (var i = 0; i < 3; i++)
        {
            var tick = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref nextClaimSignal, tick);
            clock.Advance(JobExecutionPolicy.WorkerPollInterval);
            await tick.Task.WaitAsync(TestTimeout);
            Assert.Equal(2, Volatile.Read(ref recoveryCalls));
        }

        // At 5s since the failed periodic pass, periodic recovery runs again and succeeds.
        clock.Advance(JobExecutionPolicy.WorkerPollInterval);
        await thirdRecoveryDone.Task.WaitAsync(TestTimeout);

        await worker.StopAsync(CancellationToken.None);
        Assert.Equal(3, Volatile.Read(ref recoveryCalls));
    }

    [Fact]
    public async Task Running_worker_periodically_recovers_expired_lease_without_restart_and_preserves_single_eligibility()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 26, 15, 0, 0, DateTimeKind.Utc);
        var clock = new ControlledTimeProvider(new DateTimeOffset(t0, TimeSpan.Zero));
        var seed = PersistedJobSeedBuilder.CreateRunningJob(t0);
        await using (var dbContext = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(dbContext);
        }

        // At t0 the lease is still live (CreateRunningJob claims at t0+1s, expires at t0+31s).
        Assert.True(seed.Job.LeaseExpiresAtUtc!.Value > t0);

        var passCompleted = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var claimCompleted = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var completedPasses = 0;
        var completedClaims = 0;

        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddCuttingOptimizerPersistence(db.ConnectionString);
        builder.Services.AddScoped<IJobExecutionLeasePort>(sp =>
        {
            var inner = new CuttingOptimizer.Persistence.Jobs.PostgreSqlJobExecutionLeasePort(
                sp.GetRequiredService<Npgsql.NpgsqlDataSource>(),
                sp.GetRequiredService<TimeProvider>());
            return new ObservingLeasePort(inner, () =>
            {
                var count = Interlocked.Increment(ref completedClaims);
                claimCompleted.TrySetResult(count);
            });
        });
        builder.Services.AddScoped<IJobRecoveryPort>(sp =>
        {
            var inner = new CuttingOptimizer.Persistence.Jobs.PostgreSqlJobRecoveryPort(
                sp.GetRequiredService<Npgsql.NpgsqlDataSource>(),
                sp.GetRequiredService<TimeProvider>());
            return new ObservingRecoveryPort(inner, () =>
            {
                var count = Interlocked.Increment(ref completedPasses);
                passCompleted.TrySetResult(count);
            });
        });
        builder.Services.AddDurableJobWorker();
        using var host = builder.Build();
        await host.StartAsync();

        try
        {
            // Wait for startup recovery AND the subsequent idle claim attempt so the worker parks in its 1s delay.
            await passCompleted.Task.WaitAsync(TestTimeout);
            await claimCompleted.Task.WaitAsync(TestTimeout);
            await Task.Delay(50);

            await using (var initialCheck = PersistedJobSeedBuilder.CreateDbContext(db))
            {
                var job = await initialCheck.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
                Assert.Equal(JobStatus.Running, job.Status);
                Assert.Equal(seed.Job.FenceToken, job.FenceToken);
                Assert.Equal(1, job.AttemptCount);
            }

            // Advance in 1s poll steps (matching the worker's 1s delay) past lease expiry (t0+35s) WITHOUT restarting the worker.
            CuttingOptimizer.Persistence.Entities.JobEntity? recoveredJob = null;
            for (var second = 1; second <= 40 && recoveredJob is null; second++)
            {
                var expectRecovery = second % (int)JobRecoveryCoordinator.PeriodicRecoveryInterval.TotalSeconds == 0;
                if (expectRecovery)
                {
                    passCompleted = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                }

                claimCompleted = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                clock.Advance(JobExecutionPolicy.WorkerPollInterval);

                if (expectRecovery)
                {
                    await passCompleted.Task.WaitAsync(TestTimeout);
                }

                await claimCompleted.Task.WaitAsync(TestTimeout);
                await Task.Delay(15);

                if (expectRecovery)
                {
                    await using var checkDb = PersistedJobSeedBuilder.CreateDbContext(db);
                    var current = await checkDb.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
                    if (current.Status == JobStatus.Queued && current.NextAttemptAtUtc.HasValue)
                    {
                        recoveredJob = current;
                    }
                }
            }

            Assert.NotNull(recoveredJob);
            Assert.Equal(seed.Job.FenceToken + 1, recoveredJob.FenceToken);
            Assert.Equal(1, recoveredJob.AttemptCount);

            // Advance past the 1s retry backoff so the same running worker executes attempt #2 to completion.
            clock.Advance(JobExecutionPolicy.FirstRetryDelay);
            var finalSnapshot = await WaitForTerminalStatusAsync(db, seed.Job.JobId, JobStatus.Succeeded);
            Assert.True(finalSnapshot.IsUsageEligible);
            Assert.Equal(2, finalSnapshot.AttemptCount);
        }
        finally
        {
            await host.StopAsync();
        }

        await using var verifyDb = PersistedJobSeedBuilder.CreateDbContext(db);
        var attempts = await verifyDb.JobAttempts
            .AsNoTracking()
            .Where(a => a.JobId == seed.Job.JobId)
            .OrderBy(a => a.AttemptNumber)
            .ToListAsync();
        Assert.Equal(2, attempts.Count);
        Assert.Equal(AttemptStatus.InfrastructureInterrupted, attempts[0].Status);
        Assert.Equal(SolverExecutionEvidence.Unknown, attempts[0].ExecutionEvidence);
        Assert.Null(attempts[0].ExecutionDurationTicks);
        Assert.Equal(AttemptStatus.Succeeded, attempts[1].Status);
        Assert.Equal(SolverExecutionEvidence.Executed, attempts[1].ExecutionEvidence);

        var usageRows = await verifyDb.JobUsageRecords.AsNoTracking().Where(u => u.JobId == seed.Job.JobId).ToListAsync();
        Assert.Single(usageRows);
        Assert.Equal(attempts[0].AttemptId, usageRows[0].EligibilityAttemptId);
        Assert.Equal(JobStatus.Succeeded, usageRows[0].Status);
    }

    private static WebApplicationFactory<Program> CreateWebFactory(string connectionString)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                // UseSetting applies before minimal-hosting top-level statements read builder.Configuration.
                builder.UseSetting("ConnectionStrings:CuttingOptimizer", connectionString);
            });
    }

    private static IHost BuildWorkerHost(string connectionString, ICuttingOptimizer? optimizer, TimeProvider timeProvider)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(timeProvider);
        if (optimizer is not null)
        {
            builder.Services.AddSingleton(optimizer);
        }

        builder.Services.AddCuttingOptimizerPersistence(connectionString);
        builder.Services.AddDurableJobWorker();
        return builder.Build();
    }

    private static async Task<JobStatusSnapshot> WaitForTerminalStatusAsync(
        PostgresTestDatabase db,
        Guid jobId,
        JobStatus expectedStatus)
    {
        var deadline = DateTime.UtcNow.Add(TestTimeout);
        while (DateTime.UtcNow < deadline)
        {
            await using var ctx = PersistedJobSeedBuilder.CreateDbContext(db);
            var query = new CuttingOptimizer.Persistence.Jobs.PostgreSqlJobQueryPort(ctx);
            var snapshot = await query.GetStatusAsync(jobId);
            if (snapshot is not null
                && snapshot.Status is JobStatus.Succeeded or JobStatus.Failed or JobStatus.Cancelled or JobStatus.TimedOut)
            {
                Assert.Equal(expectedStatus, snapshot.Status);
                return snapshot;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"Timed out waiting for job '{jobId}' to reach status '{expectedStatus}'.");
    }

    private static void UpdateMax(ref int target, int candidate)
    {
        int snapshot;
        do
        {
            snapshot = Volatile.Read(ref target);
            if (candidate <= snapshot)
            {
                return;
            }
        }
        while (Interlocked.CompareExchange(ref target, candidate, snapshot) != snapshot);
    }

    private sealed class BlockingFakeOptimizer : ICuttingOptimizer
    {
        private readonly Func<CuttingProblem, EffectiveExecutionLimits, CancellationToken, CuttingOptimizationResult> _onOptimize;
        private readonly string _algorithmName;
        private readonly string _algorithmVersion;

        public BlockingFakeOptimizer(
            Func<CuttingProblem, EffectiveExecutionLimits, CancellationToken, CuttingOptimizationResult> onOptimize,
            string algorithmName = "BlockingFake",
            string algorithmVersion = "1.0.0")
        {
            _onOptimize = onOptimize;
            _algorithmName = algorithmName;
            _algorithmVersion = algorithmVersion;
        }

        public string AlgorithmName
        {
            get
            {
                return _algorithmName;
            }
        }

        public string AlgorithmVersion
        {
            get
            {
                return _algorithmVersion;
            }
        }

        public CuttingOptimizationResult Optimize(
            CuttingProblem problem,
            EffectiveExecutionLimits effectiveLimits,
            CancellationToken cancellationToken = default)
        {
            return _onOptimize(problem, effectiveLimits, cancellationToken);
        }
    }

    private sealed class SlowFailingLeasePort : IJobExecutionLeasePort
    {
        private readonly ControlledTimeProvider _clock;
        private readonly Func<int> _onClaimAttempt;
        private readonly Action _onFirstFailureReturned;

        public SlowFailingLeasePort(
            ControlledTimeProvider clock,
            Func<int> onClaimAttempt,
            Action onFirstFailureReturned)
        {
            _clock = clock;
            _onClaimAttempt = onClaimAttempt;
            _onFirstFailureReturned = onFirstFailureReturned;
        }

        public Task<ClaimAttemptResult> TryClaimNextAsync(ClaimAttemptCommand command, CancellationToken cancellationToken = default)
        {
            var attempt = _onClaimAttempt();
            if (attempt == 1)
            {
                _clock.Advance(TimeSpan.FromSeconds(2));
                _onFirstFailureReturned();
                return Task.FromException<ClaimAttemptResult>(new InvalidOperationException("Simulated slow DB outage."));
            }

            return Task.FromResult(new ClaimAttemptResult(null));
        }

        public Task<LeaseRenewalResult> RenewLeaseAsync(RenewLeaseCommand command, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<CommitStartResult> CommitComputationStartAsync(CommitStartCommand command, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class UnusedFinalizationPort : IJobFinalizationPort
    {
        public Task<InterruptionRecordResult> RecordTimeoutAsync(RecordTimeoutCommand command, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<FinalizationResult> FinalizeTerminalOutcomeAsync(FinalizeJobCommand command, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<InfrastructureInterruptionResult> RecordInfrastructureInterruptionAsync(
            InfrastructureInterruptionCommand command,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class UnusedRecoveryPort : IJobRecoveryPort
    {
        public Task<IReadOnlyList<RecoveryCandidate>> FindJobsRequiringRecoveryAsync(
            DateTime utcNow,
            int maxCount,
            CancellationToken cancellationToken = default)
        {
            IReadOnlyList<RecoveryCandidate> empty = Array.Empty<RecoveryCandidate>();
            return Task.FromResult(empty);
        }

        public Task<RecoveryCandidatePage> FindJobsRequiringRecoveryPageAsync(
            DateTime utcNow,
            int maxCount,
            JobRecoveryCursor? afterCursor,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new RecoveryCandidatePage(Array.Empty<RecoveryCandidate>(), null));
        }

        public Task<LeaseFreeFinalizationResult> TryFinalizeLeaseFreeInterruptionAsync(
            Guid jobId,
            DateTime utcNow,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<ExpiredLeaseReconciliationResult> ReconcileExpiredLeaseAsync(
            Guid jobId,
            DateTime utcNow,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class CountingEmptyLeasePort : IJobExecutionLeasePort
    {
        private readonly Action _onClaimAttempt;

        public CountingEmptyLeasePort(Action onClaimAttempt)
        {
            _onClaimAttempt = onClaimAttempt;
        }

        public Task<ClaimAttemptResult> TryClaimNextAsync(ClaimAttemptCommand command, CancellationToken cancellationToken = default)
        {
            _onClaimAttempt();
            return Task.FromResult(new ClaimAttemptResult(null));
        }

        public Task<LeaseRenewalResult> RenewLeaseAsync(RenewLeaseCommand command, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<CommitStartResult> CommitComputationStartAsync(CommitStartCommand command, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class ScriptedRecoveryPort : IJobRecoveryPort
    {
        private readonly Func<DateTime, int, JobRecoveryCursor?, Task<RecoveryCandidatePage>> _findPage;

        public ScriptedRecoveryPort(Func<DateTime, int, JobRecoveryCursor?, Task<RecoveryCandidatePage>> findPage)
        {
            _findPage = findPage;
        }

        public Task<IReadOnlyList<RecoveryCandidate>> FindJobsRequiringRecoveryAsync(
            DateTime utcNow,
            int maxCount,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<RecoveryCandidatePage> FindJobsRequiringRecoveryPageAsync(
            DateTime utcNow,
            int maxCount,
            JobRecoveryCursor? afterCursor,
            CancellationToken cancellationToken = default)
        {
            return _findPage(utcNow, maxCount, afterCursor);
        }

        public Task<LeaseFreeFinalizationResult> TryFinalizeLeaseFreeInterruptionAsync(
            Guid jobId,
            DateTime utcNow,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<ExpiredLeaseReconciliationResult> ReconcileExpiredLeaseAsync(
            Guid jobId,
            DateTime utcNow,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class ObservingRecoveryPort : IJobRecoveryPort
    {
        private readonly IJobRecoveryPort _inner;
        private readonly Action _onPageQueried;

        public ObservingRecoveryPort(IJobRecoveryPort inner, Action onPageQueried)
        {
            _inner = inner;
            _onPageQueried = onPageQueried;
        }

        public Task<IReadOnlyList<RecoveryCandidate>> FindJobsRequiringRecoveryAsync(
            DateTime utcNow,
            int maxCount,
            CancellationToken cancellationToken = default)
        {
            return _inner.FindJobsRequiringRecoveryAsync(utcNow, maxCount, cancellationToken);
        }

        public async Task<RecoveryCandidatePage> FindJobsRequiringRecoveryPageAsync(
            DateTime utcNow,
            int maxCount,
            JobRecoveryCursor? afterCursor,
            CancellationToken cancellationToken = default)
        {
            var page = await _inner.FindJobsRequiringRecoveryPageAsync(utcNow, maxCount, afterCursor, cancellationToken)
                .ConfigureAwait(false);
            _onPageQueried();
            return page;
        }

        public Task<LeaseFreeFinalizationResult> TryFinalizeLeaseFreeInterruptionAsync(
            Guid jobId,
            DateTime utcNow,
            CancellationToken cancellationToken = default)
        {
            return _inner.TryFinalizeLeaseFreeInterruptionAsync(jobId, utcNow, cancellationToken);
        }

        public Task<ExpiredLeaseReconciliationResult> ReconcileExpiredLeaseAsync(
            Guid jobId,
            DateTime utcNow,
            CancellationToken cancellationToken = default)
        {
            return _inner.ReconcileExpiredLeaseAsync(jobId, utcNow, cancellationToken);
        }
    }

    private sealed class ObservingLeasePort : IJobExecutionLeasePort
    {
        private readonly IJobExecutionLeasePort _inner;
        private readonly Action _onClaimCompleted;

        public ObservingLeasePort(IJobExecutionLeasePort inner, Action onClaimCompleted)
        {
            _inner = inner;
            _onClaimCompleted = onClaimCompleted;
        }

        public async Task<ClaimAttemptResult> TryClaimNextAsync(ClaimAttemptCommand command, CancellationToken cancellationToken = default)
        {
            var result = await _inner.TryClaimNextAsync(command, cancellationToken).ConfigureAwait(false);
            _onClaimCompleted();
            return result;
        }

        public Task<LeaseRenewalResult> RenewLeaseAsync(RenewLeaseCommand command, CancellationToken cancellationToken = default)
        {
            return _inner.RenewLeaseAsync(command, cancellationToken);
        }

        public Task<CommitStartResult> CommitComputationStartAsync(CommitStartCommand command, CancellationToken cancellationToken = default)
        {
            return _inner.CommitComputationStartAsync(command, cancellationToken);
        }
    }
}
