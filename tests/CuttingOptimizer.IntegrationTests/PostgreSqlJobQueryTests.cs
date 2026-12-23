using System.Data.Common;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.IntegrationTests.Fixtures;
using CuttingOptimizer.Persistence;
using CuttingOptimizer.Persistence.Entities;
using CuttingOptimizer.Persistence.Jobs;
using CuttingOptimizer.Persistence.Serialization;
using CuttingOptimizer.Web.Contracts.V1;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace CuttingOptimizer.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class PostgreSqlJobQueryTests
{
    private readonly PostgreSqlContainerFixture _fixture;

    public PostgreSqlJobQueryTests(PostgreSqlContainerFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task ListJobsAsync_pages_tied_timestamps_deterministically_without_loading_jsonb_or_n_plus_one()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var tNew = new DateTime(2026, 12, 23, 10, 0, 10, DateTimeKind.Utc);
        var tTie = new DateTime(2026, 12, 23, 10, 0, 5, DateTimeKind.Utc);
        var tOld = new DateTime(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc);

        var idTie1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var idTie2 = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var idTie3 = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var idTie4 = Guid.Parse("44444444-4444-4444-4444-444444444444");
        var idNew = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var idOld = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");

        await using (var seedCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await PersistedJobSeedBuilder.CreateSucceededJob(tNew, jobId: idNew).SaveAsync(seedCtx);
            await PersistedJobSeedBuilder.CreateQueuedJob(tTie, jobId: idTie1).SaveAsync(seedCtx);
            await PersistedJobSeedBuilder.CreateRunningJob(tTie, jobId: idTie3).SaveAsync(seedCtx);
            await PersistedJobSeedBuilder.CreateFailedJob(tTie, jobId: idTie2).SaveAsync(seedCtx);
            await PersistedJobSeedBuilder.CreateCancelledJob(tTie, started: false, retainPlan: false, jobId: idTie4).SaveAsync(seedCtx);
            await PersistedJobSeedBuilder.CreateQueuedJob(tOld, jobId: idOld).SaveAsync(seedCtx);
        }

        var expectedOrder = new[] { idNew, idTie4, idTie3, idTie2, idTie1, idOld };
        var interceptor = new SqlCaptureInterceptor();
        var observed = new List<Guid>();
        JobListCursor? cursor = null;

        await using (var queryCtx = CreateInterceptedDbContext(db, interceptor))
        {
            var port = new PostgreSqlJobQueryPort(queryCtx);

            var page1 = await port.ListJobsAsync(new JobListQuery(pageSize: 2, after: cursor));
            Assert.True(page1.HasMore);
            Assert.NotNull(page1.NextCursor);
            Assert.Equal(2, page1.Items.Count);
            observed.AddRange(page1.Items.Select(static item => item.JobId));

            // Confirm emitted cursor round-trips through PagingCursorCodec contract.
            var token = PagingCursorCodec.Encode(page1.NextCursor);
            Assert.True(PagingCursorCodec.TryDecode(token, out cursor, out var cursorError));
            Assert.Null(cursorError);
            Assert.NotNull(cursor);

            var page2 = await port.ListJobsAsync(new JobListQuery(pageSize: 2, after: cursor));
            Assert.True(page2.HasMore);
            Assert.NotNull(page2.NextCursor);
            Assert.Equal(2, page2.Items.Count);
            observed.AddRange(page2.Items.Select(static item => item.JobId));

            var page3 = await port.ListJobsAsync(new JobListQuery(pageSize: 2, after: page2.NextCursor));
            Assert.False(page3.HasMore);
            Assert.Null(page3.NextCursor);
            Assert.Equal(2, page3.Items.Count);
            observed.AddRange(page3.Items.Select(static item => item.JobId));

            var pastEnd = await port.ListJobsAsync(new JobListQuery(pageSize: 5, after: new JobListCursor(tOld, idOld)));
            Assert.False(pastEnd.HasMore);
            Assert.Null(pastEnd.NextCursor);
            Assert.Empty(pastEnd.Items);
        }

        Assert.Equal(expectedOrder, observed);

        // Exactly 4 single-statement list queries; zero JSONB columns or child table joins.
        Assert.Equal(4, interceptor.CapturedCommands.Count);
        foreach (var sql in interceptor.CapturedCommands)
        {
            var lower = sql.ToLowerInvariant();
            Assert.DoesNotContain("problem_snapshot_json", lower, StringComparison.Ordinal);
            Assert.DoesNotContain("effective_limits_json", lower, StringComparison.Ordinal);
            Assert.DoesNotContain("plan_snapshot_json", lower, StringComparison.Ordinal);
            Assert.DoesNotContain("job_results", lower, StringComparison.Ordinal);
            Assert.DoesNotContain("job_attempts", lower, StringComparison.Ordinal);
            Assert.DoesNotContain("job_usage_records", lower, StringComparison.Ordinal);
            Assert.Contains("order by", lower, StringComparison.Ordinal);
            Assert.Contains("limit", lower, StringComparison.Ordinal);
        }

        // Confirm the cursor query emitted by EF Core uses a PostgreSQL row-value comparison
        // (created_at_utc, job_id) < (...) matching ix_jobs_list_keyset, not an OR predicate.
        var cursorSql = interceptor.CapturedCommands[1];
        Assert.Contains("created_at_utc", cursorSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("job_id", cursorSql, StringComparison.OrdinalIgnoreCase);
        Assert.Matches(@"(?i)order\s+by\s+.*created_at_utc\s+desc\s*,\s*.*job_id\s+desc", cursorSql);
        Assert.Matches(@"(?i)\(\s*[^()]*created_at_utc\s*,\s*[^()]*job_id\s*\)\s*<", cursorSql);
        Assert.DoesNotMatch(@"(?i)\bor\b", cursorSql);

        await using var conn = await db.OpenConnectionAsync();
        await using (var setCmd = conn.CreateCommand())
        {
            // Force planner evaluation of ix_jobs_list_keyset usability on a tiny 6-row table.
            setCmd.CommandText = "SET enable_seqscan = off;";
            await setCmd.ExecuteNonQueryAsync();
        }

        await using var explainCmd = conn.CreateCommand();
        explainCmd.CommandText = "EXPLAIN SELECT job_id FROM public.jobs WHERE (created_at_utc, job_id) < ($1, $2) ORDER BY created_at_utc DESC, job_id DESC LIMIT 3;";
        explainCmd.Parameters.AddWithValue(tTie);
        explainCmd.Parameters.AddWithValue(idTie4);
        var planLines = new List<string>();
        await using (var reader = await explainCmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                planLines.Add(reader.GetString(0));
            }
        }

        var explainText = string.Join('\n', planLines);
        Assert.Contains("ix_jobs_list_keyset", explainText, StringComparison.Ordinal);
        Assert.Matches(@"(?i)Index Cond:.*created_at_utc.*job_id", explainText);
        Assert.DoesNotContain("Filter:", explainText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ListJobsAsync_handles_empty_table_and_exact_page_size_overflow_guard()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        await using var ctx = PersistedJobSeedBuilder.CreateDbContext(db);
        var port = new PostgreSqlJobQueryPort(ctx);

        var empty = await port.ListJobsAsync(new JobListQuery(pageSize: 25));
        Assert.False(empty.HasMore);
        Assert.Null(empty.NextCursor);
        Assert.Empty(empty.Items);

        await Assert.ThrowsAsync<ArgumentNullException>(async () =>
        {
            await port.ListJobsAsync(null!);
        });

        await Assert.ThrowsAsync<OverflowException>(async () =>
        {
            await port.ListJobsAsync(new JobListQuery(pageSize: int.MaxValue));
        });
    }

    [Fact]
    public async Task GetStatusAsync_projects_scalar_fields_and_derives_eligibility_strictly_from_start_timestamp()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 10, 10, 0, DateTimeKind.Utc);
        var queued = PersistedJobSeedBuilder.CreateQueuedJob(t0);
        var claimed = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(t0.AddSeconds(1));
        var retryBeforeStart = PersistedJobSeedBuilder.CreateRetryPendingJob(t0.AddSeconds(2), priorAttemptStarted: false);
        var retryAfterStart = PersistedJobSeedBuilder.CreateRetryPendingJob(t0.AddSeconds(3), priorAttemptStarted: true);
        var running = PersistedJobSeedBuilder.CreateRunningJob(t0.AddSeconds(4));

        // Running job with a pending cancellation interruption recorded (not yet finalized).
        var problem = PersistedJobSeedBuilder.CreateSampleProblem();
        var limits = PersistedJobSeedBuilder.CreateSampleLimits();
        var pendingCancelState = OptimizationJobState.CreateAccepted(
            Guid.NewGuid(),
            "idem-pending-cancel",
            RequestFingerprintCalculator.Compute(problem).Value,
            "owner-\0-nul",
            problem,
            limits,
            t0.AddSeconds(5));
        var attemptId = Guid.NewGuid();
        pendingCancelState = pendingCancelState.TryClaimAttempt(attemptId, t0.AddSeconds(6)).Value!;
        pendingCancelState = pendingCancelState.TryCommitStart(attemptId, pendingCancelState.FenceToken, "Algo", "1.0", t0.AddSeconds(7)).Value!;
        pendingCancelState = pendingCancelState.RecordInterruption(JobInterruptionKind.Cancellation, t0.AddSeconds(8)).Value!;
        var pendingCancel = PersistedJobSeedBuilder.FromJobState(pendingCancelState);

        var cancelledBeforeStart = PersistedJobSeedBuilder.CreateCancelledJob(t0.AddSeconds(9), started: false, retainPlan: false);
        var succeeded = PersistedJobSeedBuilder.CreateSucceededJob(t0.AddSeconds(10));

        await using (var seedCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await queued.SaveAsync(seedCtx);
            await claimed.SaveAsync(seedCtx);
            await retryBeforeStart.SaveAsync(seedCtx);
            await retryAfterStart.SaveAsync(seedCtx);
            await running.SaveAsync(seedCtx);
            await pendingCancel.SaveAsync(seedCtx);
            await cancelledBeforeStart.SaveAsync(seedCtx);
            await succeeded.SaveAsync(seedCtx);
        }

        var interceptor = new SqlCaptureInterceptor();
        await using var ctx = CreateInterceptedDbContext(db, interceptor);
        var port = new PostgreSqlJobQueryPort(ctx);

        Assert.Null(await port.GetStatusAsync(Guid.NewGuid()));
        Assert.Null(await port.GetStatusAsync(Guid.Empty));

        var sQueued = await port.GetStatusAsync(queued.Job.JobId);
        Assert.NotNull(sQueued);
        Assert.Equal(JobStatus.Queued, sQueued.Status);
        Assert.False(sQueued.IsUsageEligible);
        Assert.Equal(0, sQueued.AttemptCount);
        Assert.False(sQueued.HasRetainedPlan);

        var sClaimed = await port.GetStatusAsync(claimed.Job.JobId);
        Assert.NotNull(sClaimed);
        Assert.Equal(JobStatus.Queued, sClaimed.Status);
        Assert.False(sClaimed.IsUsageEligible);
        Assert.Equal(1, sClaimed.AttemptCount);

        var sRetryBefore = await port.GetStatusAsync(retryBeforeStart.Job.JobId);
        Assert.NotNull(sRetryBefore);
        Assert.Equal(JobStatus.Queued, sRetryBefore.Status);
        Assert.False(sRetryBefore.IsUsageEligible);
        Assert.Equal(1, sRetryBefore.AttemptCount);

        var sRetryAfter = await port.GetStatusAsync(retryAfterStart.Job.JobId);
        Assert.NotNull(sRetryAfter);
        Assert.Equal(JobStatus.Queued, sRetryAfter.Status);
        Assert.True(sRetryAfter.IsUsageEligible);
        Assert.Equal(1, sRetryAfter.AttemptCount);

        var sRunning = await port.GetStatusAsync(running.Job.JobId);
        Assert.NotNull(sRunning);
        Assert.Equal(JobStatus.Running, sRunning.Status);
        Assert.True(sRunning.IsUsageEligible);
        Assert.Null(sRunning.PendingInterruption);

        var sPendingCancel = await port.GetStatusAsync(pendingCancel.Job.JobId);
        Assert.NotNull(sPendingCancel);
        Assert.Equal(JobStatus.Running, sPendingCancel.Status);
        Assert.Equal("owner-\0-nul", sPendingCancel.TrustedOwner);
        Assert.NotNull(sPendingCancel.PendingInterruption);
        Assert.Equal(JobInterruptionKind.Cancellation, sPendingCancel.PendingInterruption.Kind);
        Assert.Equal(t0.AddSeconds(8), sPendingCancel.PendingInterruption.RecordedAtUtc);
        Assert.Equal(DateTimeKind.Utc, sPendingCancel.PendingInterruption.RecordedAtUtc.Kind);

        var sCancelledBefore = await port.GetStatusAsync(cancelledBeforeStart.Job.JobId);
        Assert.NotNull(sCancelledBefore);
        Assert.Equal(JobStatus.Cancelled, sCancelledBefore.Status);
        Assert.False(sCancelledBefore.IsUsageEligible);
        Assert.Equal(JobTerminationReason.Cancelled, sCancelledBefore.CommittedTerminationReason);

        var sSucceeded = await port.GetStatusAsync(succeeded.Job.JobId);
        Assert.NotNull(sSucceeded);
        Assert.Equal(JobStatus.Succeeded, sSucceeded.Status);
        Assert.True(sSucceeded.IsUsageEligible);
        Assert.True(sSucceeded.HasRetainedPlan);
        Assert.Equal(JobTerminationReason.Completed, sSucceeded.CommittedTerminationReason);

        foreach (var sql in interceptor.CapturedCommands)
        {
            var lower = sql.ToLowerInvariant();
            Assert.DoesNotContain("problem_snapshot_json", lower, StringComparison.Ordinal);
            Assert.DoesNotContain("effective_limits_json", lower, StringComparison.Ordinal);
            Assert.DoesNotContain("plan_snapshot_json", lower, StringComparison.Ordinal);
            Assert.DoesNotContain("job_results", lower, StringComparison.Ordinal);
            Assert.DoesNotContain("job_attempts", lower, StringComparison.Ordinal);
            Assert.DoesNotContain("job_usage_records", lower, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task GetCommittedResultAsync_distinguishes_missing_unfinished_terminal_without_plan_and_available_plans()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 10, 20, 0, DateTimeKind.Utc);
        var queued = PersistedJobSeedBuilder.CreateQueuedJob(t0);
        var claimed = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(t0.AddSeconds(1));
        var retryPending = PersistedJobSeedBuilder.CreateRetryPendingJob(t0.AddSeconds(2), priorAttemptStarted: true);
        var running = PersistedJobSeedBuilder.CreateRunningJob(t0.AddSeconds(3));
        var failed = PersistedJobSeedBuilder.CreateFailedJob(t0.AddSeconds(4), JobFailureReason.SolverFailed);
        var cancelledUnstarted = PersistedJobSeedBuilder.CreateCancelledJob(t0.AddSeconds(5), started: false, retainPlan: false);
        var cancelledNoPlan = PersistedJobSeedBuilder.CreateCancelledJob(t0.AddSeconds(6), started: true, retainPlan: false);
        var timedOutNoPlan = PersistedJobSeedBuilder.CreateTimedOutJob(t0.AddSeconds(7), retainPlan: false);

        // Historical non-default settings: centimeter unit, partial kerf policy, trims, waste-first objective, custom limits, NUL-safe text.
        var cmProblem = PersistedJobSeedBuilder.CreateSampleProblem(
            unit: LengthUnit.Centimeter,
            material: "Aluminum\0Alloy",
            profile: "Tube\0-20x20",
            kerfMode: KerfAccountingMode.ActualCut,
            boundaryPolicy: ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd,
            objective: OptimizationObjective.WasteThenBars,
            stockInternalUnits: 160_000,
            bladeWidthInternalUnits: 4_800,
            startTrimInternalUnits: 8_000,
            endTrimInternalUnits: 3_200,
            minimumReusableInternalUnits: 16_000,
            pieces:
            [
                new RequiredPiece("A1", LengthOperations.FromInternalUnits(80_000, LengthUnit.Centimeter, allowZero: false), 1),
                new RequiredPiece("B2", LengthOperations.FromInternalUnits(64_000, LengthUnit.Centimeter, allowZero: false), 1)
            ]);
        var customLimits = PersistedJobSeedBuilder.CreateSampleLimits(candidateEvaluations: 4_321, executionTime: TimeSpan.FromMilliseconds(2_500));
        var succeeded = PersistedJobSeedBuilder.CreateSucceededJob(
            t0.AddSeconds(8),
            problem: cmProblem,
            limits: customLimits,
            algorithmName: "HistoricalAlgo\0Name",
            algorithmVersion: "0.9.1\0-beta");
        var cancelledWithPlan = PersistedJobSeedBuilder.CreateCancelledJob(
            t0.AddSeconds(9),
            started: true,
            retainPlan: true,
            rawSolverTerminationReason: SolverTerminationReason.Completed,
            executionDuration: TimeSpan.FromMilliseconds(350));
        var timedOutWithPlan = PersistedJobSeedBuilder.CreateTimedOutJob(
            t0.AddSeconds(10),
            retainPlan: true,
            rawSolverTerminationReason: SolverTerminationReason.TimedOut,
            executionDuration: TimeSpan.FromSeconds(2));

        await using (var seedCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await queued.SaveAsync(seedCtx);
            await claimed.SaveAsync(seedCtx);
            await retryPending.SaveAsync(seedCtx);
            await running.SaveAsync(seedCtx);
            await failed.SaveAsync(seedCtx);
            await cancelledUnstarted.SaveAsync(seedCtx);
            await cancelledNoPlan.SaveAsync(seedCtx);
            await timedOutNoPlan.SaveAsync(seedCtx);
            await succeeded.SaveAsync(seedCtx);
            await cancelledWithPlan.SaveAsync(seedCtx);
            await timedOutWithPlan.SaveAsync(seedCtx);

            // Inject a stray job_results row on a Running job to prove non-terminal queries never expose it.
            var strayPlan = PersistedJobSeedBuilder.BuildValidatedSamplePlan(PersistedJobSeedBuilder.CreateSampleProblem());
            seedCtx.JobResults.Add(new JobResultEntity
            {
                JobId = running.Job.JobId,
                SchemaVersion = SnapshotJsonSerializer.CurrentSchemaVersion,
                CommittedStatus = JobStatus.Succeeded,
                CommittedTerminationReason = JobTerminationReason.Completed,
                RawSolverTerminationReason = SolverTerminationReason.Completed,
                AlgorithmName = strayPlan.AlgorithmName,
                AlgorithmVersion = strayPlan.AlgorithmVersion,
                OptimalityProven = false,
                EffectiveLimitsJson = SnapshotJsonSerializer.SerializeEffectiveLimits(PersistedJobSeedBuilder.CreateSampleLimits()),
                PlanSnapshotJson = SnapshotJsonSerializer.SerializePlan(strayPlan),
                CommittedAtUtc = t0.AddSeconds(99)
            });
            await seedCtx.SaveChangesAsync();
        }

        var interceptor = new SqlCaptureInterceptor();
        await using var ctx = CreateInterceptedDbContext(db, interceptor);
        var port = new PostgreSqlJobQueryPort(ctx);

        // Missing -> NotFound
        var missing = await port.GetCommittedResultAsync(Guid.NewGuid());
        Assert.Equal(CommittedJobResultAvailability.NotFound, missing.Availability);
        Assert.Null(missing.CurrentStatus);
        Assert.Null(missing.Result);

        var emptyGuid = await port.GetCommittedResultAsync(Guid.Empty);
        Assert.Equal(CommittedJobResultAvailability.NotFound, emptyGuid.Availability);

        // Unfinished -> NotTerminal (even with stray job_results row)
        foreach (var unfinished in new[] { queued, claimed, retryPending, running })
        {
            var outcome = await port.GetCommittedResultAsync(unfinished.Job.JobId);
            Assert.Equal(CommittedJobResultAvailability.NotTerminal, outcome.Availability);
            Assert.Equal(unfinished.Job.Status, outcome.CurrentStatus);
            Assert.Null(outcome.CommittedTerminationReason);
            Assert.Null(outcome.FailureReason);
            Assert.Null(outcome.Result);
        }

        // Terminal without plan -> TerminalWithoutPlan
        var failedOutcome = await port.GetCommittedResultAsync(failed.Job.JobId);
        Assert.Equal(CommittedJobResultAvailability.TerminalWithoutPlan, failedOutcome.Availability);
        Assert.Equal(JobStatus.Failed, failedOutcome.CurrentStatus);
        Assert.Equal(JobTerminationReason.Failed, failedOutcome.CommittedTerminationReason);
        Assert.Equal(JobFailureReason.SolverFailed, failedOutcome.FailureReason);
        Assert.Null(failedOutcome.Result);

        foreach (var noPlan in new[] { cancelledUnstarted, cancelledNoPlan, timedOutNoPlan })
        {
            var outcome = await port.GetCommittedResultAsync(noPlan.Job.JobId);
            Assert.Equal(CommittedJobResultAvailability.TerminalWithoutPlan, outcome.Availability);
            Assert.Equal(noPlan.Job.Status, outcome.CurrentStatus);
            Assert.Equal(noPlan.Job.CommittedTerminationReason, outcome.CommittedTerminationReason);
            Assert.Null(outcome.Result);
        }

        // Succeeded historical snapshot fidelity
        var succeededOutcome = await port.GetCommittedResultAsync(succeeded.Job.JobId);
        Assert.Equal(CommittedJobResultAvailability.Available, succeededOutcome.Availability);
        Assert.NotNull(succeededOutcome.Result);
        var result = succeededOutcome.Result;
        Assert.Equal(succeeded.Job.JobId, result.JobId);
        Assert.Equal(JobStatus.Succeeded, result.Status);
        Assert.Equal(JobTerminationReason.Completed, result.CommittedTerminationReason);
        Assert.Equal(SolverTerminationReason.Completed, result.RawSolverTerminationReason);
        Assert.Equal(4_321, result.EffectiveLimits.CandidateEvaluations);
        Assert.Equal(TimeSpan.FromMilliseconds(2_500), result.EffectiveLimits.ExecutionTime);
        Assert.Equal(LengthUnit.Centimeter, result.Plan.Settings.Unit);
        Assert.Equal("Aluminum\0Alloy", result.Plan.Material);
        Assert.Equal("Tube\0-20x20", result.Plan.Profile);
        Assert.Equal("HistoricalAlgo\0Name", result.Plan.AlgorithmName);
        Assert.Equal("0.9.1\0-beta", result.Plan.AlgorithmVersion);
        Assert.Equal(ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd, result.Plan.Settings.BoundaryPolicy);
        Assert.Equal(OptimizationObjective.WasteThenBars, result.Plan.Settings.Objective);
        Assert.Equal(8_000, result.Plan.Settings.StartTrim.InternalValue);
        Assert.Equal(3_200, result.Plan.Settings.EndTrim.InternalValue);
        Assert.False(result.Plan.OptimalityProven);
        Assert.Equal(DateTimeKind.Utc, result.CommittedAtUtc.Kind);

        // Interrupted jobs with retained validated plans keep interrupted status and separate committed vs raw reason.
        var cancelPlanOutcome = await port.GetCommittedResultAsync(cancelledWithPlan.Job.JobId);
        Assert.Equal(CommittedJobResultAvailability.Available, cancelPlanOutcome.Availability);
        Assert.Equal(JobStatus.Cancelled, cancelPlanOutcome.Result!.Status);
        Assert.Equal(JobTerminationReason.Cancelled, cancelPlanOutcome.Result.CommittedTerminationReason);
        Assert.Equal(SolverTerminationReason.Completed, cancelPlanOutcome.Result.RawSolverTerminationReason);
        Assert.False(cancelPlanOutcome.Result.Plan.OptimalityProven);

        var timeoutPlanOutcome = await port.GetCommittedResultAsync(timedOutWithPlan.Job.JobId);
        Assert.Equal(CommittedJobResultAvailability.Available, timeoutPlanOutcome.Availability);
        Assert.Equal(JobStatus.TimedOut, timeoutPlanOutcome.Result!.Status);
        Assert.Equal(JobTerminationReason.TimedOut, timeoutPlanOutcome.Result.CommittedTerminationReason);
        Assert.Equal(SolverTerminationReason.TimedOut, timeoutPlanOutcome.Result.RawSolverTerminationReason);
        Assert.False(timeoutPlanOutcome.Result.Plan.OptimalityProven);

        // Every read executed as a single SQL statement, with both JSONB result columns
        // conditionally projected via SQL CASE WHEN so non-terminal / no-plan rows never transfer JSONB.
        Assert.Equal(13, interceptor.CapturedCommands.Count);
        foreach (var sql in interceptor.CapturedCommands)
        {
            Assert.Matches(@"(?is)CASE\s+WHEN\s+.*?\bTHEN\s+[^\s,()]*effective_limits_json\b", sql);
            Assert.Matches(@"(?is)CASE\s+WHEN\s+.*?\bTHEN\s+[^\s,()]*plan_snapshot_json\b", sql);
            Assert.DoesNotMatch(@"(?im)^\s*(?:[a-z0-9_""]+\.)?effective_limits_json\s*(?:,|FROM)", sql);
            Assert.DoesNotMatch(@"(?im)^\s*(?:[a-z0-9_""]+\.)?plan_snapshot_json\s*(?:,|FROM)", sql);
        }
    }

    [Fact]
    public async Task Queries_do_not_expose_uncommitted_transactions_or_dirty_tracked_entities()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 10, 30, 0, DateTimeKind.Utc);
        var seed = PersistedJobSeedBuilder.CreateRunningJob(t0);
        await using (var seedCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(seedCtx);
        }

        // Open a separate writer transaction updating the job to Succeeded with a committed result row.
        var completedAt = t0.AddSeconds(5);
        var plan = PersistedJobSeedBuilder.BuildValidatedSamplePlan(PersistedJobSeedBuilder.CreateSampleProblem());
        var limitsJson = SnapshotJsonSerializer.SerializeEffectiveLimits(PersistedJobSeedBuilder.CreateSampleLimits());
        var planJson = SnapshotJsonSerializer.SerializePlan(plan);

        await using var writerScope = await db.BeginTransactionScopeAsync();
        await using (var updateCmd = writerScope.Connection.CreateCommand())
        {
            updateCmd.Transaction = writerScope.Transaction;
            updateCmd.CommandText = """
                UPDATE public.jobs
                SET status = 'Succeeded',
                    committed_termination_reason = 'Completed',
                    raw_solver_termination_reason = 'Completed',
                    active_attempt_id = NULL,
                    lease_expires_at_utc = NULL,
                    has_retained_plan = TRUE,
                    updated_at_utc = @completedAt,
                    completed_at_utc = @completedAt
                WHERE job_id = @jobId;
                INSERT INTO public.job_results (
                    job_id, schema_version, committed_status, committed_termination_reason,
                    raw_solver_termination_reason, algorithm_name, algorithm_version,
                    optimality_proven, effective_limits_json, plan_snapshot_json, committed_at_utc
                ) VALUES (
                    @jobId, 1, 'Succeeded', 'Completed',
                    'Completed', @algoName, @algoVersion,
                    FALSE, CAST(@limitsJson AS jsonb), CAST(@planJson AS jsonb), @completedAt
                );
                """;
            updateCmd.Parameters.AddWithValue("jobId", seed.Job.JobId);
            updateCmd.Parameters.AddWithValue("completedAt", completedAt);
            updateCmd.Parameters.AddWithValue("algoName", plan.AlgorithmName);
            updateCmd.Parameters.AddWithValue("algoVersion", plan.AlgorithmVersion);
            updateCmd.Parameters.AddWithValue("limitsJson", limitsJson);
            updateCmd.Parameters.AddWithValue("planJson", planJson);
            await updateCmd.ExecuteNonQueryAsync();
        }

        // Reader on another connection must NOT see uncommitted terminal status or plan.
        await using (var readerCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var readerPort = new PostgreSqlJobQueryPort(readerCtx);
            var statusDuringTx = await readerPort.GetStatusAsync(seed.Job.JobId);
            Assert.NotNull(statusDuringTx);
            Assert.Equal(JobStatus.Running, statusDuringTx.Status);
            Assert.False(statusDuringTx.HasRetainedPlan);

            var resultDuringTx = await readerPort.GetCommittedResultAsync(seed.Job.JobId);
            Assert.Equal(CommittedJobResultAvailability.NotTerminal, resultDuringTx.Availability);
            Assert.Null(resultDuringTx.Result);
        }

        // Also insert a brand-new uncommitted job inside the writer transaction; list must hide it.
        var uncommittedNew = PersistedJobSeedBuilder.CreateQueuedJob(t0.AddSeconds(20));
        await using (var insertCmd = writerScope.Connection.CreateCommand())
        {
            insertCmd.Transaction = writerScope.Transaction;
            insertCmd.CommandText = """
                INSERT INTO public.jobs (
                    job_id, idempotency_key, request_fingerprint, trusted_owner, material, profile,
                    expanded_piece_count, schema_version, problem_snapshot_json, effective_limits_json,
                    status, fence_token, attempt_count, has_retained_plan, created_at_utc, updated_at_utc
                ) VALUES (
                    @jobId, @idemKey, @fp, @owner, @material, @profile,
                    @count, 1, CAST(@problem AS jsonb), CAST(@limits AS jsonb),
                    'Queued', 0, 0, FALSE, @created, @created
                );
                """;
            insertCmd.Parameters.AddWithValue("jobId", uncommittedNew.Job.JobId);
            insertCmd.Parameters.AddWithValue("idemKey", uncommittedNew.Job.IdempotencyKey);
            insertCmd.Parameters.AddWithValue("fp", uncommittedNew.Job.RequestFingerprint);
            insertCmd.Parameters.AddWithValue("owner", uncommittedNew.Job.TrustedOwner);
            insertCmd.Parameters.AddWithValue("material", uncommittedNew.Job.Material);
            insertCmd.Parameters.AddWithValue("profile", uncommittedNew.Job.Profile);
            insertCmd.Parameters.AddWithValue("count", uncommittedNew.Job.ExpandedPieceCount);
            insertCmd.Parameters.AddWithValue("problem", uncommittedNew.Job.ProblemSnapshotJson);
            insertCmd.Parameters.AddWithValue("limits", uncommittedNew.Job.EffectiveLimitsJson);
            insertCmd.Parameters.AddWithValue("created", uncommittedNew.Job.CreatedAtUtc);
            await insertCmd.ExecuteNonQueryAsync();
        }

        await using (var readerCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var readerPort = new PostgreSqlJobQueryPort(readerCtx);
            var listDuringTx = await readerPort.ListJobsAsync(new JobListQuery(pageSize: 10));
            Assert.Single(listDuringTx.Items);
            Assert.Equal(seed.Job.JobId, listDuringTx.Items[0].JobId);
            Assert.Equal(JobStatus.Running, listDuringTx.Items[0].Status);
        }

        // Roll back writer transaction; state must remain Running with no result row.
        await writerScope.RollbackAsync();

        await using (var dirtyCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var tracked = await dirtyCtx.Jobs.SingleAsync(job => job.JobId == seed.Job.JobId);
            tracked.Status = JobStatus.Succeeded;
            tracked.HasRetainedPlan = true;

            var port = new PostgreSqlJobQueryPort(dirtyCtx);
            var status = await port.GetStatusAsync(seed.Job.JobId);
            Assert.NotNull(status);
            Assert.Equal(JobStatus.Running, status.Status);
            Assert.False(status.HasRetainedPlan);

            var outcome = await port.GetCommittedResultAsync(seed.Job.JobId);
            Assert.Equal(CommittedJobResultAvailability.NotTerminal, outcome.Availability);

            var list = await port.ListJobsAsync(new JobListQuery(pageSize: 10));
            Assert.Single(list.Items);
            Assert.Equal(JobStatus.Running, list.Items[0].Status);
        }
    }

    [Fact]
    public async Task GetUsageAuditAsync_orders_attempts_preserves_unknown_crash_timings_and_exact_ticks()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 10, 40, 0, DateTimeKind.Utc);
        var ineligible = PersistedJobSeedBuilder.CreateCancelledJob(t0, started: false, retainPlan: false);

        // Multi-attempt job:
        // Attempt 1: claimed, crashed BEFORE start -> NotStarted, null duration.
        // Attempt 2: claimed, started (eligibility set once here!), crashed AFTER start -> Unknown, null duration.
        // Attempt 3: claimed, started, completed with exact 100 ns tick duration -> Executed.
        var problem = PersistedJobSeedBuilder.CreateSampleProblem();
        var limits = PersistedJobSeedBuilder.CreateSampleLimits(candidateEvaluations: 7_777, executionTime: TimeSpan.FromSeconds(4));
        var plan = PersistedJobSeedBuilder.BuildValidatedSamplePlan(problem, algorithmName: "RetryAlgo", algorithmVersion: "2.1.0");
        var exactDuration = TimeSpan.FromTicks(12_345_679); // 1.2345679 seconds (100 ns precision)

        var state = OptimizationJobState.CreateAccepted(
            Guid.NewGuid(),
            "idem-multi-attempt",
            RequestFingerprintCalculator.Compute(problem).Value,
            "owner-audit",
            problem,
            limits,
            t0.AddSeconds(1));

        var attempt1 = Guid.NewGuid();
        state = state.TryClaimAttempt(attempt1, t0.AddSeconds(2)).Value!;
        state = state.ReconcileInfrastructureInterruption(
            attempt1, state.FenceToken, SolverExecutionEvidence.NotStarted, executionDuration: null, "Crash before start", t0.AddSeconds(3)).Value!;

        var attempt2 = Guid.NewGuid();
        state = state.TryClaimAttempt(attempt2, t0.AddSeconds(5)).Value!;
        var eligibilityTime = t0.AddSeconds(6);
        state = state.TryCommitStart(attempt2, state.FenceToken, "RetryAlgo", "2.1.0", eligibilityTime).Value!;
        state = state.ReconcileInfrastructureInterruption(
            attempt2, state.FenceToken, SolverExecutionEvidence.Unknown, executionDuration: null, "Crash after start", t0.AddSeconds(7)).Value!;

        var attempt3 = Guid.NewGuid();
        state = state.TryClaimAttempt(attempt3, t0.AddSeconds(13)).Value!;
        state = state.TryCommitStart(attempt3, state.FenceToken, "RetryAlgo", "2.1.0", t0.AddSeconds(14)).Value!;
        state = state.FinalizeTerminalOutcome(
            attempt3, state.FenceToken, SolverTerminationReason.Completed, plan, exactDuration,
            "RetryAlgo", "2.1.0", explicitFailureReason: null, failureDetail: null, t0.AddSeconds(15)).Value!;

        var multiAttemptSeed = PersistedJobSeedBuilder.FromJobState(state);
        await using (var seedCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await ineligible.SaveAsync(seedCtx);
            await multiAttemptSeed.SaveAsync(seedCtx);
        }

        var interceptor = new SqlCaptureInterceptor();
        await using var ctx = CreateInterceptedDbContext(db, interceptor);
        var port = new PostgreSqlJobQueryPort(ctx);

        Assert.Null(await port.GetUsageAuditAsync(Guid.NewGuid()));
        Assert.Null(await port.GetUsageAuditAsync(Guid.Empty));

        var ineligibleAudit = await port.GetUsageAuditAsync(ineligible.Job.JobId);
        Assert.NotNull(ineligibleAudit);
        Assert.False(ineligibleAudit.IsUsageEligible);
        Assert.Null(ineligibleAudit.InitialStartCommittedAtUtc);
        Assert.Equal(JobStatus.Cancelled, ineligibleAudit.Status);
        Assert.Empty(ineligibleAudit.Attempts);

        var audit = await port.GetUsageAuditAsync(multiAttemptSeed.Job.JobId);
        Assert.NotNull(audit);
        Assert.True(audit.IsUsageEligible);
        Assert.Equal(eligibilityTime, audit.InitialStartCommittedAtUtc);
        Assert.Equal("owner-audit", audit.TrustedOwner);
        Assert.Equal(3, audit.ExpandedPieceCount);
        Assert.Equal(7_777, audit.EffectiveLimits.CandidateEvaluations);
        Assert.Equal(TimeSpan.FromSeconds(4), audit.EffectiveLimits.ExecutionTime);
        Assert.Equal(JobStatus.Succeeded, audit.Status);
        Assert.Equal("RetryAlgo", audit.AlgorithmName);
        Assert.Equal("2.1.0", audit.AlgorithmVersion);
        Assert.Equal(3, audit.Attempts.Count);

        Assert.Equal(1, audit.Attempts[0].AttemptNumber);
        Assert.Equal(attempt1, audit.Attempts[0].AttemptId);
        Assert.Equal(AttemptStatus.InfrastructureInterrupted, audit.Attempts[0].Status);
        Assert.Equal(SolverExecutionEvidence.NotStarted, audit.Attempts[0].ExecutionEvidence);
        Assert.Null(audit.Attempts[0].StartedAtUtc);
        Assert.Null(audit.Attempts[0].ExecutionDuration);
        Assert.Null(audit.Attempts[0].RawSolverTerminationReason);

        Assert.Equal(2, audit.Attempts[1].AttemptNumber);
        Assert.Equal(attempt2, audit.Attempts[1].AttemptId);
        Assert.Equal(AttemptStatus.InfrastructureInterrupted, audit.Attempts[1].Status);
        Assert.Equal(SolverExecutionEvidence.Unknown, audit.Attempts[1].ExecutionEvidence);
        Assert.Equal(eligibilityTime, audit.Attempts[1].StartedAtUtc);
        Assert.Null(audit.Attempts[1].ExecutionDuration);
        Assert.Null(audit.Attempts[1].RawSolverTerminationReason);

        Assert.Equal(3, audit.Attempts[2].AttemptNumber);
        Assert.Equal(attempt3, audit.Attempts[2].AttemptId);
        Assert.Equal(AttemptStatus.Succeeded, audit.Attempts[2].Status);
        Assert.Equal(SolverExecutionEvidence.Executed, audit.Attempts[2].ExecutionEvidence);
        Assert.Equal(exactDuration, audit.Attempts[2].ExecutionDuration);
        Assert.Equal(exactDuration.Ticks, audit.Attempts[2].ExecutionDuration!.Value.Ticks);
        Assert.Equal(SolverTerminationReason.Completed, audit.Attempts[2].RawSolverTerminationReason);

        // Single query per call; excludes problem_snapshot_json and plan_snapshot_json.
        Assert.Equal(4, interceptor.CapturedCommands.Count);
        foreach (var sql in interceptor.CapturedCommands)
        {
            var lower = sql.ToLowerInvariant();
            Assert.DoesNotContain("problem_snapshot_json", lower, StringComparison.Ordinal);
            Assert.DoesNotContain("plan_snapshot_json", lower, StringComparison.Ordinal);
            Assert.DoesNotContain("job_results", lower, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Corrupted_retained_plan_or_eligibility_record_throws_InvalidOperationException()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 23, 10, 50, 0, DateTimeKind.Utc);
        var missingResultJob = PersistedJobSeedBuilder.CreateSucceededJob(t0);
        var missingUsageJob = PersistedJobSeedBuilder.CreateRunningJob(t0.AddSeconds(1));

        await using (var seedCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await missingResultJob.SaveAsync(seedCtx);
            await missingUsageJob.SaveAsync(seedCtx);
        }

        await using (var conn = await db.OpenConnectionAsync())
        await using (var corruptCmd = conn.CreateCommand())
        {
            corruptCmd.CommandText = """
                DELETE FROM public.job_results WHERE job_id = @missingResultJobId;
                DELETE FROM public.job_usage_records WHERE job_id = @missingUsageJobId;
                """;
            corruptCmd.Parameters.AddWithValue("missingResultJobId", missingResultJob.Job.JobId);
            corruptCmd.Parameters.AddWithValue("missingUsageJobId", missingUsageJob.Job.JobId);
            await corruptCmd.ExecuteNonQueryAsync();
        }

        await using var ctx = PersistedJobSeedBuilder.CreateDbContext(db);
        var port = new PostgreSqlJobQueryPort(ctx);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await port.GetCommittedResultAsync(missingResultJob.Job.JobId);
        });

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await port.GetUsageAuditAsync(missingUsageJob.Job.JobId);
        });
    }

    [Fact]
    public async Task Database_failures_and_cancellations_propagate_explicitly_without_fallback()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var faultSeam = new PostgresFaultSeam();
        var interceptor = new FaultInjectingInterceptor(faultSeam);
        var jobId = Guid.NewGuid();

        await using (var ctx = CreateInterceptedDbContext(db, interceptor))
        {
            var port = new PostgreSqlJobQueryPort(ctx);

            faultSeam.EnqueueTransientPostgresFault("query");
            var statusTransientEx = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await port.GetStatusAsync(jobId);
            });
            var statusPgEx = Assert.IsType<PostgresException>(statusTransientEx.InnerException);
            Assert.Equal(PostgresErrorCodes.SerializationFailure, statusPgEx.SqlState);

            faultSeam.EnqueueConnectionFault("query");
            var listTransientEx = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await port.ListJobsAsync(new JobListQuery(pageSize: 10));
            });
            Assert.IsType<NpgsqlException>(listTransientEx.InnerException);

            faultSeam.EnqueueTransientPostgresFault("query");
            var resultTransientEx = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await port.GetCommittedResultAsync(jobId);
            });
            var resultPgEx = Assert.IsType<PostgresException>(resultTransientEx.InnerException);
            Assert.Equal(PostgresErrorCodes.SerializationFailure, resultPgEx.SqlState);

            faultSeam.EnqueueConnectionFault("query");
            var auditTransientEx = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await port.GetUsageAuditAsync(jobId);
            });
            Assert.IsType<NpgsqlException>(auditTransientEx.InnerException);

            using var cancelledCts = new CancellationTokenSource();
            await cancelledCts.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await port.GetStatusAsync(jobId, cancelledCts.Token);
            });
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await port.ListJobsAsync(new JobListQuery(pageSize: 10), cancelledCts.Token);
            });
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await port.GetCommittedResultAsync(jobId, cancelledCts.Token);
            });
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await port.GetUsageAuditAsync(jobId, cancelledCts.Token);
            });
        }

        // Also prove a dropped/missing schema error propagates as a real PostgresException (42P01).
        await using var emptyDb = await _fixture.CreateDatabaseAsync();
        await using var unmigratedCtx = PersistedJobSeedBuilder.CreateDbContext(emptyDb);
        var unmigratedPort = new PostgreSqlJobQueryPort(unmigratedCtx);

        var pgEx = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await unmigratedPort.ListJobsAsync(new JobListQuery(pageSize: 10));
        });
        Assert.Equal(PostgresErrorCodes.UndefinedTable, pgEx.SqlState);
    }

    private static CuttingOptimizerDbContext CreateInterceptedDbContext(
        PostgresTestDatabase database,
        IInterceptor interceptor)
    {
        var options = new DbContextOptionsBuilder<CuttingOptimizerDbContext>()
            .UseNpgsql(
                database.ConnectionString,
                static npgsql =>
                {
                    npgsql.SetPostgresVersion(18, 0);
                })
            .AddInterceptors(interceptor)
            .Options;

        return new CuttingOptimizerDbContext(options);
    }

    private sealed class SqlCaptureInterceptor : DbCommandInterceptor
    {
        private readonly List<string> _capturedCommands = new();

        public IReadOnlyList<string> CapturedCommands
        {
            get { return _capturedCommands; }
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            _capturedCommands.Add(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class FaultInjectingInterceptor : DbCommandInterceptor
    {
        private readonly PostgresFaultSeam _faultSeam;

        public FaultInjectingInterceptor(PostgresFaultSeam faultSeam)
        {
            _faultSeam = faultSeam;
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            await _faultSeam.CheckpointAsync("query", cancellationToken).ConfigureAwait(false);
            return result;
        }
    }
}
