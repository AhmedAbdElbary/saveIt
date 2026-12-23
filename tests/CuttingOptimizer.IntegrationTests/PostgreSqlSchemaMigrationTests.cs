using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.IntegrationTests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CuttingOptimizer.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class PostgreSqlSchemaMigrationTests
{
    private readonly PostgreSqlContainerFixture _fixture;

    public PostgreSqlSchemaMigrationTests(PostgreSqlContainerFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Migrations_apply_cleanly_on_empty_postgresql18_and_repeat_idempotently()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var dbContext = PersistedJobSeedBuilder.CreateDbContext(db);

        Assert.False(dbContext.Database.HasPendingModelChanges());

        await dbContext.Database.MigrateAsync();
        var appliedAfterFirst = (await dbContext.Database.GetAppliedMigrationsAsync()).ToArray();
        Assert.Single(appliedAfterFirst);

        // Re-applying migrations must be a no-op and leave __EFMigrationsHistory unchanged.
        await dbContext.Database.MigrateAsync();
        var appliedAfterSecond = (await dbContext.Database.GetAppliedMigrationsAsync()).ToArray();
        Assert.Equal(appliedAfterFirst, appliedAfterSecond);

        await using var connection = await db.OpenConnectionAsync();
        var tables = await ReadStringsAsync(
            connection,
            """
            SELECT table_name
            FROM information_schema.tables
            WHERE table_schema = 'public'
            ORDER BY table_name;
            """);
        Assert.Equal(["__EFMigrationsHistory", "job_attempts", "job_results", "job_usage_records", "jobs"], tables);

        var indexes = await ReadStringsAsync(
            connection,
            """
            SELECT indexname
            FROM pg_indexes
            WHERE schemaname = 'public'
              AND tablename IN ('jobs', 'job_attempts', 'job_usage_records', 'job_results')
            ORDER BY indexname;
            """);
        Assert.Contains("ux_jobs_idempotency_key", indexes);
        Assert.Contains("ix_jobs_claim_queue", indexes);
        Assert.Contains("ix_jobs_recovery_pending_interruption", indexes);
        Assert.Contains("ix_jobs_recovery_expired_lease", indexes);
        Assert.Contains("ix_jobs_list_keyset", indexes);
        Assert.Contains("ux_job_attempts_job_number", indexes);
        Assert.Contains("ux_job_attempts_job_fence", indexes);

        var keysetDef = await ReadScalarStringAsync(
            connection,
            "SELECT indexdef FROM pg_indexes WHERE schemaname = 'public' AND indexname = 'ix_jobs_list_keyset';");
        Assert.Contains("created_at_utc DESC, job_id DESC", keysetDef, StringComparison.Ordinal);

        var deferredFkCount = await ReadScalarLongAsync(
            connection,
            """
            SELECT COUNT(*)
            FROM pg_constraint
            WHERE conname = 'fk_jobs_active_attempt'
              AND contype = 'f'
              AND condeferrable = TRUE
              AND condeferred = TRUE;
            """);
        Assert.Equal(1L, deferredFkCount);
    }

    [Fact]
    public async Task Initial_migration_supports_down_and_up_round_trip_with_deferred_fk()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var dbContext = PersistedJobSeedBuilder.CreateDbContext(db);

        await dbContext.Database.MigrateAsync();
        var migrator = dbContext.GetService<IMigrator>();
        await migrator.MigrateAsync(Migration.InitialDatabase);

        await using (var connection = await db.OpenConnectionAsync())
        {
            var remainingTables = await ReadStringsAsync(
                connection,
                """
                SELECT table_name
                FROM information_schema.tables
                WHERE table_schema = 'public'
                  AND table_name <> '__EFMigrationsHistory'
                ORDER BY table_name;
                """);
            Assert.Empty(remainingTables);
        }

        await migrator.MigrateAsync();
        var applied = (await dbContext.Database.GetAppliedMigrationsAsync()).ToArray();
        Assert.Single(applied);
    }

    [Fact]
    public async Task Seed_builders_persist_all_lifecycle_states_without_submission_service()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
        var queued = PersistedJobSeedBuilder.CreateQueuedJob(t0);
        var claimedUnstarted = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(t0.AddSeconds(10));
        var retryIneligible = PersistedJobSeedBuilder.CreateRetryPendingJob(t0.AddSeconds(20), priorAttemptStarted: false);
        var retryEligible = PersistedJobSeedBuilder.CreateRetryPendingJob(t0.AddSeconds(30), priorAttemptStarted: true);
        var running = PersistedJobSeedBuilder.CreateRunningJob(t0.AddSeconds(40));
        var succeeded = PersistedJobSeedBuilder.CreateSucceededJob(t0.AddSeconds(50));
        var failed = PersistedJobSeedBuilder.CreateFailedJob(t0.AddSeconds(60), JobFailureReason.SolverFailed);
        var cancelledPreStart = PersistedJobSeedBuilder.CreateCancelledJob(t0.AddSeconds(70), started: false, retainPlan: false);
        var cancelledWithPlan = PersistedJobSeedBuilder.CreateCancelledJob(
            t0.AddSeconds(80),
            started: true,
            retainPlan: true,
            rawSolverTerminationReason: SolverTerminationReason.Completed,
            executionDuration: null);
        var timedOutNoPlan = PersistedJobSeedBuilder.CreateTimedOutJob(
            t0.AddSeconds(90),
            retainPlan: false,
            rawSolverTerminationReason: null,
            executionDuration: null);

        var seeds = new[]
        {
            queued, claimedUnstarted, retryIneligible, retryEligible, running,
            succeeded, failed, cancelledPreStart, cancelledWithPlan, timedOutNoPlan
        };

        foreach (var seed in seeds)
        {
            await using var writeContext = PersistedJobSeedBuilder.CreateDbContext(db);
            await seed.SaveAsync(writeContext);
        }

        await using var readContext = PersistedJobSeedBuilder.CreateDbContext(db);
        var jobs = await readContext.Jobs
            .AsNoTracking()
            .Include(static j => j.Attempts)
            .Include(static j => j.UsageRecord)
            .Include(static j => j.Result)
            .ToDictionaryAsync(static j => j.JobId);

        Assert.Equal(seeds.Length, jobs.Count);

        Assert.Equal(JobStatus.Queued, jobs[queued.Job.JobId].Status);
        Assert.Null(jobs[queued.Job.JobId].UsageRecord);
        Assert.Empty(jobs[queued.Job.JobId].Attempts);

        Assert.Equal(JobStatus.Queued, jobs[claimedUnstarted.Job.JobId].Status);
        Assert.NotNull(jobs[claimedUnstarted.Job.JobId].ActiveAttemptId);
        Assert.Null(jobs[claimedUnstarted.Job.JobId].UsageRecord);
        Assert.Equal(AttemptStatus.Claimed, Assert.Single(jobs[claimedUnstarted.Job.JobId].Attempts).Status);

        Assert.Equal(JobStatus.Queued, jobs[retryIneligible.Job.JobId].Status);
        Assert.NotNull(jobs[retryIneligible.Job.JobId].NextAttemptAtUtc);
        Assert.Null(jobs[retryIneligible.Job.JobId].UsageRecord);

        Assert.Equal(JobStatus.Queued, jobs[retryEligible.Job.JobId].Status);
        Assert.NotNull(jobs[retryEligible.Job.JobId].NextAttemptAtUtc);
        Assert.NotNull(jobs[retryEligible.Job.JobId].UsageRecord);
        Assert.Equal(SolverExecutionEvidence.Unknown, Assert.Single(jobs[retryEligible.Job.JobId].Attempts).ExecutionEvidence);

        Assert.Equal(JobStatus.Running, jobs[running.Job.JobId].Status);
        Assert.NotNull(jobs[running.Job.JobId].UsageRecord);

        Assert.Equal(JobStatus.Succeeded, jobs[succeeded.Job.JobId].Status);
        Assert.NotNull(jobs[succeeded.Job.JobId].Result);
        Assert.False(jobs[succeeded.Job.JobId].Result!.OptimalityProven);

        Assert.Equal(JobStatus.Failed, jobs[failed.Job.JobId].Status);
        Assert.Null(jobs[failed.Job.JobId].Result);

        Assert.Equal(JobStatus.Cancelled, jobs[cancelledPreStart.Job.JobId].Status);
        Assert.Null(jobs[cancelledPreStart.Job.JobId].UsageRecord);
        Assert.Empty(jobs[cancelledPreStart.Job.JobId].Attempts);

        var cancelledWithPlanRow = jobs[cancelledWithPlan.Job.JobId];
        Assert.Equal(JobStatus.Cancelled, cancelledWithPlanRow.Status);
        Assert.Equal(JobTerminationReason.Cancelled, cancelledWithPlanRow.CommittedTerminationReason);
        Assert.Equal(SolverTerminationReason.Completed, cancelledWithPlanRow.RawSolverTerminationReason);
        Assert.NotNull(cancelledWithPlanRow.Result);
        Assert.Equal(SolverTerminationReason.Completed, cancelledWithPlanRow.Result!.RawSolverTerminationReason);
        Assert.Null(Assert.Single(cancelledWithPlanRow.Attempts).ExecutionDurationTicks);

        var timedOutRow = jobs[timedOutNoPlan.Job.JobId];
        Assert.Equal(JobStatus.TimedOut, timedOutRow.Status);
        Assert.NotNull(timedOutRow.UsageRecord);
        Assert.Null(timedOutRow.Result);
        Assert.Equal(SolverExecutionEvidence.Unknown, Assert.Single(timedOutRow.Attempts).ExecutionEvidence);
        Assert.Null(Assert.Single(timedOutRow.Attempts).ExecutionDurationTicks);
    }

    private static async Task<List<string>> ReadStringsAsync(Npgsql.NpgsqlConnection connection, string sql)
    {
        var results = new List<string>();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            results.Add(reader.GetString(0));
        }

        return results;
    }

    private static async Task<string> ReadScalarStringAsync(Npgsql.NpgsqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync()) ?? string.Empty;
    }

    private static async Task<long> ReadScalarLongAsync(Npgsql.NpgsqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }
}
