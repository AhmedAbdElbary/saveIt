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
}
