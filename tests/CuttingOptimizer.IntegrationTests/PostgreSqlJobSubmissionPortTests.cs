using System.Data;
using System.Data.Common;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.IntegrationTests.Fixtures;
using CuttingOptimizer.Persistence;
using CuttingOptimizer.Persistence.Jobs;
using CuttingOptimizer.Persistence.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace CuttingOptimizer.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class PostgreSqlJobSubmissionPortTests
{
    private readonly PostgreSqlContainerFixture _fixture;

    public PostgreSqlJobSubmissionPortTests(PostgreSqlContainerFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Accept_persists_queued_job_snapshot_with_zero_attempts_usage_or_results()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 10, 10, 0, DateTimeKind.Utc);
        var problem = CreateProblem("100", "3", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf, [("L1", "48", 2), ("L2", "49", 1)]);
        var fingerprint = RequestFingerprintCalculator.Compute(problem).Value;
        var limits = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(50_000, TimeSpan.FromSeconds(4)), ServerLimits.Default).Value!;
        var jobId = Guid.NewGuid();

        JobAcceptanceResult accepted;
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var port = new PostgreSqlJobSubmissionPort(ctx);
            accepted = await port.AcceptAsync(new JobSubmissionCommand(
                jobId,
                "accept-basic-1",
                fingerprint,
                "internal-owner",
                problem,
                limits,
                t0));
        }

        Assert.Equal(JobAcceptanceOutcome.Accepted, accepted.Outcome);
        Assert.NotNull(accepted.Snapshot);
        Assert.Equal(jobId, accepted.Snapshot!.JobId);
        Assert.Equal("internal-owner", accepted.Snapshot.TrustedOwner);
        Assert.Equal(JobStatus.Queued, accepted.Snapshot.Status);
        Assert.Null(accepted.Snapshot.PendingInterruption);
        Assert.Null(accepted.Snapshot.CommittedTerminationReason);
        Assert.Null(accepted.Snapshot.RawSolverTerminationReason);
        Assert.Null(accepted.Snapshot.FailureReason);
        Assert.False(accepted.Snapshot.IsUsageEligible);
        Assert.Equal(0, accepted.Snapshot.AttemptCount);
        Assert.False(accepted.Snapshot.HasRetainedPlan);
        Assert.Equal(t0, accepted.Snapshot.CreatedAtUtc);
        Assert.Equal(t0, accepted.Snapshot.UpdatedAtUtc);
        Assert.Null(accepted.Snapshot.CompletedAtUtc);

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var row = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == jobId);
        Assert.Equal("accept-basic-1", row.IdempotencyKey);
        Assert.Equal(fingerprint, row.RequestFingerprint);
        Assert.Equal(3, row.ExpandedPieceCount);
        Assert.Equal(0, row.FenceToken);
        Assert.Equal(0, row.AttemptCount);
        Assert.Null(row.InitialStartCommittedAtUtc);
        Assert.Null(row.ActiveAttemptId);
        Assert.Null(row.LeaseExpiresAtUtc);
        Assert.Null(row.NextAttemptAtUtc);
        Assert.Equal(0, await verifyCtx.JobAttempts.CountAsync());
        Assert.Equal(0, await verifyCtx.JobUsageRecords.CountAsync());
        Assert.Equal(0, await verifyCtx.JobResults.CountAsync());

        var roundTrippedProblem = SnapshotJsonSerializer.DeserializeProblem(row.ProblemSnapshotJson);
        var roundTrippedLimits = SnapshotJsonSerializer.DeserializeEffectiveLimits(row.EffectiveLimitsJson);
        Assert.Equal(problem.Material, roundTrippedProblem.Material);
        Assert.Equal(problem.Profile, roundTrippedProblem.Profile);
        Assert.Equal(problem.Pieces.Count, roundTrippedProblem.Pieces.Count);
        Assert.Equal(50_000, roundTrippedLimits.CandidateEvaluations);
        Assert.Equal(TimeSpan.FromSeconds(4), roundTrippedLimits.ExecutionTime);
    }

    [Fact]
    public async Task Concurrent_identical_submissions_across_independent_connections_produce_one_job()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        const int contenders = 6;
        var barrier = new DeterministicCheckpointBarrier(contenders);
        var problem = CreateProblem("100", "3", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf, [("L1", "48", 1)]);
        var fingerprint = RequestFingerprintCalculator.Compute(problem).Value;
        var baseTime = new DateTime(2026, 12, 23, 10, 20, 0, DateTimeKind.Utc);
        var serverLimits = new ServerLimits(DemandLimits.Default, 1_000_000, TimeSpan.FromSeconds(10));
        var effectiveLimits = EffectiveExecutionLimits.Create(null, serverLimits).Value!;

        var tasks = Enumerable.Range(0, contenders).Select(async index =>
        {
            await using var ctx = PersistedJobSeedBuilder.CreateDbContext(db);
            var port = new PostgreSqlJobSubmissionPort(ctx);
            var command = new JobSubmissionCommand(
                Guid.NewGuid(),
                "concurrent-identical-key",
                fingerprint,
                "internal-owner",
                problem,
                effectiveLimits,
                baseTime.AddMilliseconds(index));

            await barrier.SignalAndWaitAsync(TimeSpan.FromSeconds(15));
            return await port.AcceptAsync(command);
        }).ToArray();

        var results = await Task.WhenAll(tasks);

        var accepted = Assert.Single(results, static r => r.Outcome == JobAcceptanceOutcome.Accepted);
        var replays = results.Where(static r => r.Outcome == JobAcceptanceOutcome.IdempotentReplay).ToArray();
        Assert.Equal(contenders - 1, replays.Length);

        var winnerId = accepted.Snapshot!.JobId;
        var winnerCreatedAt = accepted.Snapshot.CreatedAtUtc;
        foreach (var replay in replays)
        {
            Assert.NotNull(replay.Snapshot);
            Assert.Equal(winnerId, replay.Snapshot!.JobId);
            Assert.Equal(winnerCreatedAt, replay.Snapshot.CreatedAtUtc);
            Assert.False(replay.Snapshot.IsUsageEligible);
        }

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        Assert.Equal(1, await verifyCtx.Jobs.CountAsync());
        Assert.Equal(0, await verifyCtx.JobAttempts.CountAsync());
        Assert.Equal(0, await verifyCtx.JobUsageRecords.CountAsync());
        Assert.Equal(0, await verifyCtx.JobResults.CountAsync());
    }

    [Fact]
    public async Task Concurrent_conflicting_payload_and_owner_mismatch_return_conflict_with_null_snapshot()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var barrier = new DeterministicCheckpointBarrier(2);
        var problemA = CreateProblem("100", "3", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf, [("L1", "48", 1)]);
        var problemB = CreateProblem("100", "3", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf, [("L1", "49", 1)]);
        var limits = EffectiveExecutionLimits.Create(null, ServerLimits.Default).Value!;
        var t0 = new DateTime(2026, 12, 23, 10, 30, 0, DateTimeKind.Utc);

        var taskA = Task.Run(async () =>
        {
            await using var ctx = PersistedJobSeedBuilder.CreateDbContext(db);
            var port = new PostgreSqlJobSubmissionPort(ctx);
            await barrier.SignalAndWaitAsync(TimeSpan.FromSeconds(15));
            return await port.AcceptAsync(new JobSubmissionCommand(
                Guid.NewGuid(),
                "conflict-key-1",
                RequestFingerprintCalculator.Compute(problemA).Value,
                "owner-a",
                problemA,
                limits,
                t0));
        });

        var taskB = Task.Run(async () =>
        {
            await using var ctx = PersistedJobSeedBuilder.CreateDbContext(db);
            var port = new PostgreSqlJobSubmissionPort(ctx);
            await barrier.SignalAndWaitAsync(TimeSpan.FromSeconds(15));
            return await port.AcceptAsync(new JobSubmissionCommand(
                Guid.NewGuid(),
                "conflict-key-1",
                RequestFingerprintCalculator.Compute(problemB).Value,
                "owner-a",
                problemB,
                limits,
                t0.AddSeconds(1)));
        });

        var results = await Task.WhenAll(taskA, taskB);
        var resultA = await taskA;
        var winner = Assert.Single(results, static r => r.Outcome == JobAcceptanceOutcome.Accepted);
        var loser = Assert.Single(results, static r => r.Outcome == JobAcceptanceOutcome.IdempotencyConflict);
        Assert.NotNull(winner.Snapshot);
        Assert.Null(loser.Snapshot);

        // Same fingerprint under a different trusted owner must also conflict without leaking the existing snapshot.
        var winnerProblem = winner.Snapshot!.JobId == resultA.Snapshot?.JobId ? problemA : problemB;
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var port = new PostgreSqlJobSubmissionPort(ctx);
            var ownerMismatch = await port.AcceptAsync(new JobSubmissionCommand(
                Guid.NewGuid(),
                "conflict-key-1",
                RequestFingerprintCalculator.Compute(winnerProblem).Value,
                "owner-other",
                winnerProblem,
                limits,
                t0.AddSeconds(2)));
            Assert.Equal(JobAcceptanceOutcome.IdempotencyConflict, ownerMismatch.Outcome);
            Assert.Null(ownerMismatch.Snapshot);
        }

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        Assert.Equal(1, await verifyCtx.Jobs.CountAsync());
    }

    [Fact]
    public async Task Replay_preserves_original_settings_and_limits_despite_changed_server_defaults()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 10, 40, 0, DateTimeKind.Utc);
        var originalLimits = new ServerLimits(DemandLimits.Default, 1_000_000, TimeSpan.FromSeconds(10));
        var updatedLimits = new ServerLimits(DemandLimits.Default, 250_000, TimeSpan.FromSeconds(3));
        var settings = CreateSettings(LengthUnit.Millimeter, "100", "3", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf);

        var firstJobId = Guid.NewGuid();
        JobSubmissionResult firstResult;
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var service = new JobSubmissionService(new PostgreSqlJobSubmissionPort(ctx), originalLimits);
            firstResult = await service.SubmitAsync(new JobSubmissionRequest(
                firstJobId,
                "replay-defaults-key",
                "internal-owner",
                "Steel",
                "Box-40x40",
                settings,
                [
                    new RequiredPiece("B", LengthOperations.Parse("49", LengthUnit.Millimeter, allowZero: false), 1),
                    new RequiredPiece("A", LengthOperations.Parse("48", LengthUnit.Millimeter, allowZero: false), 1)
                ],
                requestedLimits: null,
                t0));
        }

        Assert.Equal(JobSubmissionOutcome.Accepted, firstResult.Outcome);

        // Equivalent demand order and spelling (048.0 mm == 48 mm) under changed server defaults must replay.
        JobSubmissionResult replayResult;
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var service = new JobSubmissionService(new PostgreSqlJobSubmissionPort(ctx), updatedLimits);
            replayResult = await service.SubmitAsync(new JobSubmissionRequest(
                Guid.NewGuid(),
                "replay-defaults-key",
                "internal-owner",
                "  Steel  ",
                "Box-40x40",
                settings,
                [
                    new RequiredPiece("A", LengthOperations.Parse("048.0", LengthUnit.Millimeter, allowZero: false), 1),
                    new RequiredPiece("B", LengthOperations.Parse("49.00", LengthUnit.Millimeter, allowZero: false), 1)
                ],
                requestedLimits: null,
                t0.AddMinutes(5)));
        }

        Assert.Equal(JobSubmissionOutcome.IdempotentReplay, replayResult.Outcome);
        Assert.NotNull(replayResult.Snapshot);
        Assert.Equal(firstJobId, replayResult.Snapshot!.JobId);
        Assert.Equal(t0, replayResult.Snapshot.CreatedAtUtc);

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var stored = await verifyCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == firstJobId);
        var persistedLimits = SnapshotJsonSerializer.DeserializeEffectiveLimits(stored.EffectiveLimitsJson);
        Assert.Equal(1_000_000, persistedLimits.CandidateEvaluations);
        Assert.Equal(TimeSpan.FromSeconds(10), persistedLimits.ExecutionTime);

        // Changing display unit from mm to cm changes fingerprint and conflicts under the same key.
        var cmSettings = CreateSettings(LengthUnit.Centimeter, "10", "0.3", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var service = new JobSubmissionService(new PostgreSqlJobSubmissionPort(ctx), updatedLimits);
            var unitConflict = await service.SubmitAsync(new JobSubmissionRequest(
                Guid.NewGuid(),
                "replay-defaults-key",
                "internal-owner",
                "Steel",
                "Box-40x40",
                cmSettings,
                [
                    new RequiredPiece("A", LengthOperations.Parse("4.8", LengthUnit.Centimeter, allowZero: false), 1),
                    new RequiredPiece("B", LengthOperations.Parse("4.9", LengthUnit.Centimeter, allowZero: false), 1)
                ],
                requestedLimits: null,
                t0.AddMinutes(6)));
            Assert.Equal(JobSubmissionOutcome.IdempotencyConflict, unitConflict.Outcome);
            Assert.Null(unitConflict.Snapshot);
        }
    }

    [Fact]
    public async Task Replay_of_progressed_job_returns_current_status_eligibility_and_interruption()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 10, 45, 0, DateTimeKind.Utc);
        var problem = PersistedJobSeedBuilder.CreateSampleProblem();
        var limits = PersistedJobSeedBuilder.CreateSampleLimits();
        var running = PersistedJobSeedBuilder.CreateRunningJob(t0, idempotencyKey: "progressed-key", problem: problem, limits: limits);
        running.Job.PendingInterruptionKind = JobInterruptionKind.Cancellation;
        running.Job.PendingInterruptionAtUtc = t0.AddSeconds(5);

        await using (var seedCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await running.SaveAsync(seedCtx);
        }

        await using var ctx = PersistedJobSeedBuilder.CreateDbContext(db);
        var port = new PostgreSqlJobSubmissionPort(ctx);
        var replay = await port.AcceptAsync(new JobSubmissionCommand(
            Guid.NewGuid(),
            "progressed-key",
            running.Job.RequestFingerprint,
            running.Job.TrustedOwner,
            problem,
            limits,
            t0.AddSeconds(10)));

        Assert.Equal(JobAcceptanceOutcome.IdempotentReplay, replay.Outcome);
        Assert.NotNull(replay.Snapshot);
        Assert.Equal(running.Job.JobId, replay.Snapshot!.JobId);
        Assert.Equal(JobStatus.Running, replay.Snapshot.Status);
        Assert.True(replay.Snapshot.IsUsageEligible);
        Assert.Equal(1, replay.Snapshot.AttemptCount);
        Assert.NotNull(replay.Snapshot.PendingInterruption);
        Assert.Equal(JobInterruptionKind.Cancellation, replay.Snapshot.PendingInterruption!.Kind);
        Assert.Equal(t0.AddSeconds(5), replay.Snapshot.PendingInterruption.RecordedAtUtc);
    }

    [Fact]
    public async Task Fresh_bar_rejection_ta015_leaves_zero_rows_via_both_service_and_direct_port()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 10, 50, 0, DateTimeKind.Utc);
        var actualFullInfeasible = CreateProblem("100", "3", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf, [("L1", "99", 1)]);
        var conservativeInfeasible = CreateProblem("100", "3", KerfAccountingMode.ConservativePerPiece, ActualCutBoundaryPolicy.RequireFullKerf, [("L1", "100", 1)]);
        var partialFeasible = CreateProblem("100", "3", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd, [("L1", "99", 1)]);
        var limits = EffectiveExecutionLimits.Create(null, ServerLimits.Default).Value!;

        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var port = new PostgreSqlJobSubmissionPort(ctx);
            var service = new JobSubmissionService(port, ServerLimits.Default);

            var s1 = await service.SubmitAsync(new JobSubmissionRequest(
                Guid.NewGuid(), "rej-full", "owner", actualFullInfeasible.Material, actualFullInfeasible.Profile,
                actualFullInfeasible.Settings, actualFullInfeasible.Pieces, null, t0));
            Assert.Equal(JobSubmissionOutcome.ValidationFailed, s1.Outcome);

            var s2 = await service.SubmitAsync(new JobSubmissionRequest(
                Guid.NewGuid(), "rej-cons", "owner", conservativeInfeasible.Material, conservativeInfeasible.Profile,
                conservativeInfeasible.Settings, conservativeInfeasible.Pieces, null, t0));
            Assert.Equal(JobSubmissionOutcome.ValidationFailed, s2.Outcome);

            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await port.AcceptAsync(new JobSubmissionCommand(
                    Guid.NewGuid(), "direct-full", RequestFingerprintCalculator.Compute(actualFullInfeasible).Value,
                    "owner", actualFullInfeasible, limits, t0));
            });

            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await port.AcceptAsync(new JobSubmissionCommand(
                    Guid.NewGuid(), "direct-cons", RequestFingerprintCalculator.Compute(conservativeInfeasible).Value,
                    "owner", conservativeInfeasible, limits, t0));
            });
        }

        await using (var verifyEmptyCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            Assert.Equal(0, await verifyEmptyCtx.Jobs.CountAsync());
            Assert.Equal(0, await verifyEmptyCtx.JobAttempts.CountAsync());
            Assert.Equal(0, await verifyEmptyCtx.JobUsageRecords.CountAsync());
            Assert.Equal(0, await verifyEmptyCtx.JobResults.CountAsync());
        }

        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var port = new PostgreSqlJobSubmissionPort(ctx);
            var accepted = await port.AcceptAsync(new JobSubmissionCommand(
                Guid.NewGuid(),
                "accept-partial-99",
                RequestFingerprintCalculator.Compute(partialFeasible).Value,
                "owner",
                partialFeasible,
                limits,
                t0));
            Assert.Equal(JobAcceptanceOutcome.Accepted, accepted.Outcome);
            Assert.False(accepted.Snapshot!.IsUsageEligible);
        }

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        Assert.Equal(1, await verifyCtx.Jobs.CountAsync());
        Assert.Equal(0, await verifyCtx.JobUsageRecords.CountAsync());
    }

    [Fact]
    public async Task Duplicate_job_id_with_distinct_idempotency_key_fails_loudly_on_pk_jobs()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 11, 0, 0, DateTimeKind.Utc);
        var sharedJobId = Guid.NewGuid();
        var problem = CreateProblem("100", "3", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf, [("L1", "48", 1)]);
        var fingerprint = RequestFingerprintCalculator.Compute(problem).Value;
        var limits = EffectiveExecutionLimits.Create(null, ServerLimits.Default).Value!;

        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var port = new PostgreSqlJobSubmissionPort(ctx);
            var first = await port.AcceptAsync(new JobSubmissionCommand(
                sharedJobId, "pk-key-1", fingerprint, "owner", problem, limits, t0));
            Assert.Equal(JobAcceptanceOutcome.Accepted, first.Outcome);
        }

        var ex = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var ctx = PersistedJobSeedBuilder.CreateDbContext(db);
            var port = new PostgreSqlJobSubmissionPort(ctx);
            await port.AcceptAsync(new JobSubmissionCommand(
                sharedJobId, "pk-key-2", fingerprint, "owner", problem, limits, t0.AddSeconds(1)));
        });

        Assert.Equal(PostgresErrorCodes.UniqueViolation, ex.SqlState);
        Assert.Equal("pk_jobs", ex.ConstraintName);
    }

    [Fact]
    public async Task Commit_failure_via_deferred_trigger_and_interceptor_rolls_back_cleanly_and_allows_retry()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        await using (var conn = await db.OpenConnectionAsync())
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                CREATE OR REPLACE FUNCTION public.fail_deferred_job_insert()
                RETURNS trigger AS $$
                BEGIN
                    IF NEW.idempotency_key = 'deferred-fail-key' THEN
                        RAISE EXCEPTION 'Simulated deferred commit failure' USING ERRCODE = 'P0001';
                    END IF;
                    RETURN NEW;
                END;
                $$ LANGUAGE plpgsql;

                CREATE CONSTRAINT TRIGGER tr_fail_deferred_job_insert
                    AFTER INSERT ON public.jobs
                    DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW
                    EXECUTE FUNCTION public.fail_deferred_job_insert();
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        var t0 = new DateTime(2026, 12, 23, 11, 5, 0, DateTimeKind.Utc);
        var problem = CreateProblem("100", "3", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf, [("L1", "48", 1)]);
        var fingerprint = RequestFingerprintCalculator.Compute(problem).Value;
        var limits = EffectiveExecutionLimits.Create(null, ServerLimits.Default).Value!;

        var pgEx = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var ctx = PersistedJobSeedBuilder.CreateDbContext(db);
            var port = new PostgreSqlJobSubmissionPort(ctx);
            await port.AcceptAsync(new JobSubmissionCommand(
                Guid.NewGuid(), "deferred-fail-key", fingerprint, "owner", problem, limits, t0));
        });
        Assert.Equal("P0001", pgEx.SqlState);

        // Ambient transaction rejection must fail loudly without modifying database state.
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        await using (var ambientTx = await ctx.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            var port = new PostgreSqlJobSubmissionPort(ctx);
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await port.AcceptAsync(new JobSubmissionCommand(
                    Guid.NewGuid(), "ambient-key", fingerprint, "owner", problem, limits, t0));
            });
            await ambientTx.RollbackAsync();
        }

        // DbTransactionInterceptor failing before commit must propagate and leave zero rows.
        var interceptor = new ThrowOnceBeforeCommitInterceptor();
        var interceptedOptions = new DbContextOptionsBuilder<CuttingOptimizerDbContext>()
            .UseNpgsql(db.ConnectionString, static npgsql =>
            {
                npgsql.SetPostgresVersion(18, 0);
            })
            .AddInterceptors(interceptor)
            .Options;

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var ctx = new CuttingOptimizerDbContext(interceptedOptions);
            var port = new PostgreSqlJobSubmissionPort(ctx);
            await port.AcceptAsync(new JobSubmissionCommand(
                Guid.NewGuid(), "interceptor-fail-key", fingerprint, "owner", problem, limits, t0));
        });

        await using (var verifyEmptyCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            Assert.Equal(0, await verifyEmptyCtx.Jobs.CountAsync());
        }

        // Subsequent retry with the same key after transient commit failure succeeds cleanly.
        await using (var ctx = new CuttingOptimizerDbContext(interceptedOptions))
        {
            var port = new PostgreSqlJobSubmissionPort(ctx);
            var retry = await port.AcceptAsync(new JobSubmissionCommand(
                Guid.NewGuid(), "interceptor-fail-key", fingerprint, "owner", problem, limits, t0.AddSeconds(1)));
            Assert.Equal(JobAcceptanceOutcome.Accepted, retry.Outcome);
        }

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        Assert.Equal(1, await verifyCtx.Jobs.CountAsync());
    }

    [Fact]
    public async Task Nul_characters_in_owner_material_and_profile_round_trip_losslessly()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 11, 10, 0, DateTimeKind.Utc);
        var owner = "owner\\path\0unit";
        var material = "Alu\\6060\0T6";
        var profile = "Slot\\20x20\0A";
        var settings = CreateSettings(LengthUnit.Millimeter, "100", "3", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf);
        var problem = CuttingProblemFactory.Create(
            material,
            profile,
            settings,
            [new RequiredPiece("L1", LengthOperations.Parse("48", LengthUnit.Millimeter, allowZero: false), 1)]).Value!;
        var fingerprint = RequestFingerprintCalculator.Compute(problem).Value;
        var limits = EffectiveExecutionLimits.Create(null, ServerLimits.Default).Value!;

        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var port = new PostgreSqlJobSubmissionPort(ctx);
            var accepted = await port.AcceptAsync(new JobSubmissionCommand(
                Guid.NewGuid(), "nul-roundtrip-key", fingerprint, owner, problem, limits, t0));
            Assert.Equal(JobAcceptanceOutcome.Accepted, accepted.Outcome);
            Assert.Equal(owner, accepted.Snapshot!.TrustedOwner);

            var replay = await port.AcceptAsync(new JobSubmissionCommand(
                Guid.NewGuid(), "nul-roundtrip-key", fingerprint, owner, problem, limits, t0.AddSeconds(1)));
            Assert.Equal(JobAcceptanceOutcome.IdempotentReplay, replay.Outcome);
            Assert.Equal(owner, replay.Snapshot!.TrustedOwner);
        }

        await using var verifyCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var stored = await verifyCtx.Jobs.AsNoTracking().SingleAsync();
        Assert.Equal(owner, stored.TrustedOwner);
        Assert.Equal(material, stored.Material);
        Assert.Equal(profile, stored.Profile);
    }

    private static CuttingProblem CreateProblem(
        string stockMm,
        string bladeMm,
        KerfAccountingMode mode,
        ActualCutBoundaryPolicy boundary,
        IReadOnlyList<(string LineId, string LengthMm, long Quantity)> rows)
    {
        var mm = LengthUnit.Millimeter;
        var settings = CreateSettings(mm, stockMm, bladeMm, mode, boundary);
        var pieces = rows.Select(row => new RequiredPiece(
            row.LineId,
            LengthOperations.Parse(row.LengthMm, mm, allowZero: false),
            row.Quantity)).ToArray();

        var result = CuttingProblemFactory.Create("Steel", "Box-40x40", settings, pieces);
        Assert.True(result.IsSuccess);
        return result.Value!;
    }

    private static CuttingSettings CreateSettings(
        LengthUnit unit,
        string stock,
        string blade,
        KerfAccountingMode mode,
        ActualCutBoundaryPolicy boundary)
    {
        var zero = LengthOperations.Parse("0", unit, allowZero: true);
        return new CuttingSettings(
            unit,
            LengthOperations.Parse(stock, unit, allowZero: false),
            LengthOperations.Parse(blade, unit, allowZero: true),
            mode,
            zero,
            zero,
            zero,
            boundary,
            OptimizationObjective.BarsThenWaste);
    }

    private sealed class ThrowOnceBeforeCommitInterceptor : DbTransactionInterceptor
    {
        private int _triggered;

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _triggered, 1) == 0)
            {
                throw new InvalidOperationException("Simulated persistence failure before commit.");
            }

            return new ValueTask<InterceptionResult>(result);
        }
    }
}
