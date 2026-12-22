using System.Text.Json.Nodes;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.IntegrationTests.Fixtures;
using CuttingOptimizer.Persistence.Entities;
using CuttingOptimizer.Persistence.Serialization;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CuttingOptimizer.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class PostgreSqlSchemaConstraintsAndRoundTripTests
{
    private readonly PostgreSqlContainerFixture _fixture;

    public PostgreSqlSchemaConstraintsAndRoundTripTests(PostgreSqlContainerFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Unique_constraints_enforce_idempotency_key_and_per_job_attempt_identity_ta039()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 22, 13, 0, 0, DateTimeKind.Utc);
        var sharedAttemptId = Guid.NewGuid();
        var jobA = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(t0, attemptId: sharedAttemptId, idempotencyKey: "dup-key-1");
        var jobB = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(t0.AddSeconds(1), attemptId: sharedAttemptId, idempotencyKey: "distinct-key-2");

        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await jobA.SaveAsync(ctx);
        }

        // TA-039: reusing the same AttemptId on a DIFFERENT logical job is permitted.
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await jobB.SaveAsync(ctx);
        }

        // Duplicate idempotency_key must fail with PostgreSQL unique violation 23505.
        var dupIdempotency = PersistedJobSeedBuilder.CreateQueuedJob(t0.AddSeconds(2), idempotencyKey: "dup-key-1");
        var idemEx = await Assert.ThrowsAsync<DbUpdateException>(async () =>
        {
            await using var ctx = PersistedJobSeedBuilder.CreateDbContext(db);
            await dupIdempotency.SaveAsync(ctx);
        });
        var idemPg = Assert.IsType<PostgresException>(idemEx.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, idemPg.SqlState);
        Assert.Equal("ux_jobs_idempotency_key", idemPg.ConstraintName);

        // TA-039: reusing the same AttemptId within the SAME logical job fails with 23505 on pk_job_attempts.
        var dupAttemptEx = await Assert.ThrowsAsync<DbUpdateException>(async () =>
        {
            await using var ctx = PersistedJobSeedBuilder.CreateDbContext(db);
            ctx.JobAttempts.Add(new JobAttemptEntity
            {
                JobId = jobA.Job.JobId,
                AttemptId = sharedAttemptId,
                AttemptNumber = 2,
                FenceToken = 2,
                Status = AttemptStatus.Claimed,
                ClaimedAtUtc = t0.AddSeconds(5),
                ExecutionEvidence = SolverExecutionEvidence.NotStarted
            });
            await ctx.SaveChangesAsync();
        });
        var dupAttemptPg = Assert.IsType<PostgresException>(dupAttemptEx.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, dupAttemptPg.SqlState);
        Assert.Equal("pk_job_attempts", dupAttemptPg.ConstraintName);

        // Duplicate (job_id, attempt_number) and (job_id, fence_token) fail with 23505.
        var dupNumberEx = await Assert.ThrowsAsync<DbUpdateException>(async () =>
        {
            await using var ctx = PersistedJobSeedBuilder.CreateDbContext(db);
            ctx.JobAttempts.Add(new JobAttemptEntity
            {
                JobId = jobA.Job.JobId,
                AttemptId = Guid.NewGuid(),
                AttemptNumber = 1,
                FenceToken = 2,
                Status = AttemptStatus.Claimed,
                ClaimedAtUtc = t0.AddSeconds(5),
                ExecutionEvidence = SolverExecutionEvidence.NotStarted
            });
            await ctx.SaveChangesAsync();
        });
        Assert.Equal("ux_job_attempts_job_number", Assert.IsType<PostgresException>(dupNumberEx.InnerException).ConstraintName);

        var dupFenceEx = await Assert.ThrowsAsync<DbUpdateException>(async () =>
        {
            await using var ctx = PersistedJobSeedBuilder.CreateDbContext(db);
            ctx.JobAttempts.Add(new JobAttemptEntity
            {
                JobId = jobA.Job.JobId,
                AttemptId = Guid.NewGuid(),
                AttemptNumber = 2,
                FenceToken = 1,
                Status = AttemptStatus.Claimed,
                ClaimedAtUtc = t0.AddSeconds(5),
                ExecutionEvidence = SolverExecutionEvidence.NotStarted
            });
            await ctx.SaveChangesAsync();
        });
        Assert.Equal("ux_job_attempts_job_fence", Assert.IsType<PostgresException>(dupFenceEx.InnerException).ConstraintName);
    }

    [Fact]
    public async Task Single_logical_eligibility_and_restrict_delete_and_deferred_fk_are_enforced()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 22, 13, 10, 0, DateTimeKind.Utc);
        var running = PersistedJobSeedBuilder.CreateRunningJob(t0);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await running.SaveAsync(ctx);
        }

        // Second usage eligibility row for the same job fails with 23505 on pk_job_usage_records.
        var dupUsageEx = await Assert.ThrowsAsync<DbUpdateException>(async () =>
        {
            await using var ctx = PersistedJobSeedBuilder.CreateDbContext(db);
            ctx.JobUsageRecords.Add(new JobUsageRecordEntity
            {
                JobId = running.Job.JobId,
                EligibilityAttemptId = running.Attempts[0].AttemptId,
                TrustedOwner = running.Job.TrustedOwner,
                ExpandedPieceCount = running.Job.ExpandedPieceCount,
                EligibleRecordedAtUtc = t0.AddSeconds(5),
                SchemaVersion = SnapshotJsonSerializer.CurrentSchemaVersion,
                EffectiveLimitsJson = running.Job.EffectiveLimitsJson,
                Status = JobStatus.Running,
                UpdatedAtUtc = t0.AddSeconds(5)
            });
            await ctx.SaveChangesAsync();
        });
        var dupUsagePg = Assert.IsType<PostgresException>(dupUsageEx.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, dupUsagePg.SqlState);
        Assert.Equal("pk_job_usage_records", dupUsagePg.ConstraintName);

        // Deleting a job that has attempts/usage fails with PostgreSQL RESTRICT violation (23001).
        await using var deleteConn = await db.OpenConnectionAsync();
        var deleteEx = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var cmd = deleteConn.CreateCommand();
            cmd.CommandText = "DELETE FROM public.jobs WHERE job_id = @id;";
            cmd.Parameters.AddWithValue("id", running.Job.JobId);
            await cmd.ExecuteNonQueryAsync();
        });
        Assert.Equal(PostgresErrorCodes.RestrictViolation, deleteEx.SqlState);

        // Dangling active_attempt_id must fail at COMMIT because fk_jobs_active_attempt is DEFERRABLE INITIALLY DEFERRED.
        // Use a raw NpgsqlTransaction here because a failed deferred COMMIT auto-rolls back the server transaction.
        var danglingSeed = PersistedJobSeedBuilder.CreateQueuedJob(t0.AddSeconds(20));
        var commitEx = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var conn = await db.OpenConnectionAsync();
            await using var tx = await conn.BeginTransactionAsync();
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO public.jobs (
                    job_id, idempotency_key, request_fingerprint, trusted_owner,
                    material, profile, expanded_piece_count, schema_version,
                    problem_snapshot_json, effective_limits_json, status,
                    active_attempt_id, fence_token, lease_expires_at_utc,
                    attempt_count, has_retained_plan, created_at_utc, updated_at_utc
                ) VALUES (
                    @jobId, @idemKey, @fp, @owner,
                    @material, @profile, @expanded, 1,
                    @problemJson::jsonb, @limitsJson::jsonb, 'Queued',
                    @missingAttemptId, 1, @leaseExpires,
                    1, FALSE, @now, @now
                );
                """;
            cmd.Parameters.AddWithValue("jobId", danglingSeed.Job.JobId);
            cmd.Parameters.AddWithValue("idemKey", danglingSeed.Job.IdempotencyKey);
            cmd.Parameters.AddWithValue("fp", danglingSeed.Job.RequestFingerprint);
            cmd.Parameters.AddWithValue("owner", danglingSeed.Job.TrustedOwner);
            cmd.Parameters.AddWithValue("material", danglingSeed.Job.Material);
            cmd.Parameters.AddWithValue("profile", danglingSeed.Job.Profile);
            cmd.Parameters.AddWithValue("expanded", danglingSeed.Job.ExpandedPieceCount);
            cmd.Parameters.AddWithValue("problemJson", danglingSeed.Job.ProblemSnapshotJson);
            cmd.Parameters.AddWithValue("limitsJson", danglingSeed.Job.EffectiveLimitsJson);
            cmd.Parameters.AddWithValue("missingAttemptId", Guid.NewGuid());
            cmd.Parameters.AddWithValue("leaseExpires", t0.AddSeconds(50));
            cmd.Parameters.AddWithValue("now", t0.AddSeconds(20));
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();
        });
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, commitEx.SqlState);
        Assert.Equal("fk_jobs_active_attempt", commitEx.ConstraintName);
    }

    [Fact]
    public async Task Check_constraints_reject_invalid_enums_evidence_duration_fingerprint_and_optimality()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 22, 13, 20, 0, DateTimeKind.Utc);
        var succeeded = PersistedJobSeedBuilder.CreateSucceededJob(t0);
        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await succeeded.SaveAsync(ctx);
        }

        await using var conn = await db.OpenConnectionAsync();

        // Non-hex fingerprint rejected.
        var fpEx = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await ExecAsync(conn, $"UPDATE public.jobs SET request_fingerprint = 'not-a-sha256' WHERE job_id = '{succeeded.Job.JobId}';");
        });
        Assert.Equal(PostgresErrorCodes.CheckViolation, fpEx.SqlState);
        Assert.Equal("ck_jobs_request_fingerprint_hex", fpEx.ConstraintName);

        // Non-null duration with Unknown evidence rejected.
        var evidenceEx = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await ExecAsync(
                conn,
                $"UPDATE public.job_attempts SET execution_evidence = 'Unknown', raw_solver_termination_reason = NULL WHERE job_id = '{succeeded.Job.JobId}';");
        });
        Assert.Equal(PostgresErrorCodes.CheckViolation, evidenceEx.SqlState);
        Assert.Equal("ck_job_attempts_duration_only_executed", evidenceEx.ConstraintName);

        // Negative duration rejected.
        var negDurationEx = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await ExecAsync(
                conn,
                $"UPDATE public.job_attempts SET execution_duration_ticks = -1 WHERE job_id = '{succeeded.Job.JobId}';");
        });
        Assert.Equal(PostgresErrorCodes.CheckViolation, negDurationEx.SqlState);
        Assert.Equal("ck_job_attempts_duration_nonnegative", negDurationEx.ConstraintName);

        // optimality_proven = TRUE rejected.
        var optEx = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await ExecAsync(
                conn,
                $"UPDATE public.job_results SET optimality_proven = TRUE WHERE job_id = '{succeeded.Job.JobId}';");
        });
        Assert.Equal(PostgresErrorCodes.CheckViolation, optEx.SqlState);
        Assert.Equal("ck_job_results_optimality_proven_false", optEx.ConstraintName);

        // Failed status cannot carry a job_results row.
        var resultStatusEx = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await ExecAsync(
                conn,
                $"UPDATE public.job_results SET committed_status = 'Failed', committed_termination_reason = 'Failed' WHERE job_id = '{succeeded.Job.JobId}';");
        });
        Assert.Equal(PostgresErrorCodes.CheckViolation, resultStatusEx.SqlState);
        Assert.Equal("ck_job_results_committed_status", resultStatusEx.ConstraintName);
    }

    [Fact]
    public async Task Xmin_concurrency_token_rejects_stale_updates_across_independent_contexts()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 22, 13, 30, 0, DateTimeKind.Utc);
        var queued = PersistedJobSeedBuilder.CreateQueuedJob(t0);
        await using (var seedCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await queued.SaveAsync(seedCtx);
        }

        await using var ctxA = PersistedJobSeedBuilder.CreateDbContext(db);
        await using var ctxB = PersistedJobSeedBuilder.CreateDbContext(db);

        var loadedA = await ctxA.Jobs.SingleAsync(j => j.JobId == queued.Job.JobId);
        var loadedB = await ctxB.Jobs.SingleAsync(j => j.JobId == queued.Job.JobId);

        loadedA.FenceToken = 1;
        loadedA.UpdatedAtUtc = t0.AddSeconds(1);
        await ctxA.SaveChangesAsync();

        loadedB.FenceToken = 2;
        loadedB.UpdatedAtUtc = t0.AddSeconds(2);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => ctxB.SaveChangesAsync());
    }

    [Fact]
    public async Task Utc_timestamps_non_utc_rejection_exact_ticks_and_nullable_duration_round_trip()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        // Microsecond-aligned UTC timestamp matches PostgreSQL timestamptz precision exactly.
        var createdAt = new DateTime(2026, 12, 22, 14, 5, 6, 123, DateTimeKind.Utc).AddTicks(4560);
        var exactDurationWithOddTick = TimeSpan.FromTicks(9_876_543L);
        var succeeded = PersistedJobSeedBuilder.CreateSucceededJob(
            createdAt,
            executionDuration: exactDurationWithOddTick);

        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await succeeded.SaveAsync(ctx);
        }

        await using (var readCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var job = await readCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == succeeded.Job.JobId);
            var attempt = await readCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == succeeded.Job.JobId);
            var usage = await readCtx.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == succeeded.Job.JobId);
            var result = await readCtx.JobResults.AsNoTracking().SingleAsync(r => r.JobId == succeeded.Job.JobId);

            Assert.Equal(DateTimeKind.Utc, job.CreatedAtUtc.Kind);
            Assert.Equal(createdAt, job.CreatedAtUtc);
            Assert.Equal(DateTimeKind.Utc, usage.EligibleRecordedAtUtc.Kind);
            Assert.Equal(DateTimeKind.Utc, result.CommittedAtUtc.Kind);
            Assert.Equal(exactDurationWithOddTick.Ticks, attempt.ExecutionDurationTicks);
        }

        // Non-UTC DateTime must be rejected by the value converter before sending SQL to PostgreSQL.
        var unspecified = new DateTime(2026, 12, 22, 14, 5, 6, DateTimeKind.Unspecified);
        var badJob = PersistedJobSeedBuilder.CreateQueuedJob(createdAt);
        badJob.Job.UpdatedAtUtc = unspecified;

        var nonUtcEx = await Assert.ThrowsAsync<DbUpdateException>(async () =>
        {
            await using var ctx = PersistedJobSeedBuilder.CreateDbContext(db);
            await badJob.SaveAsync(ctx);
        });
        var innerArgEx = Assert.IsType<ArgumentException>(nonUtcEx.InnerException);
        Assert.Contains("UTC", innerArgEx.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Immutable_snapshots_round_trip_exact_values_and_historical_limits_and_reject_tampering()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var problem = PersistedJobSeedBuilder.CreateSampleProblem(
            unit: LengthUnit.Centimeter,
            material: "Alüminyum / Αλουμίνιο",
            profile: "T-Slot 30×30",
            kerfMode: KerfAccountingMode.ActualCut,
            boundaryPolicy: ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd,
            objective: OptimizationObjective.WasteThenBars,
            stockInternalUnits: 160_000,
            bladeWidthInternalUnits: 4_800,
            startTrimInternalUnits: 8_000,
            endTrimInternalUnits: 3_200,
            minimumReusableInternalUnits: 24_000,
            pieces:
            [
                new RequiredPiece("PART-A", LengthOperations.FromInternalUnits(148_000, LengthUnit.Centimeter, allowZero: false), 1),
                new RequiredPiece("PART-B", LengthOperations.FromInternalUnits(32_000, LengthUnit.Centimeter, allowZero: false), 2)
            ]);

        var limitsExceedingDefaults = PersistedJobSeedBuilder.CreateSampleLimits(
            candidateEvaluations: 2_500_000,
            executionTime: TimeSpan.FromTicks(150_000_003L));

        var t0 = new DateTime(2026, 12, 22, 15, 0, 0, DateTimeKind.Utc);
        var seed = PersistedJobSeedBuilder.CreateSucceededJob(
            t0,
            problem: problem,
            limits: limitsExceedingDefaults,
            rawSolverTerminationReason: SolverTerminationReason.WorkBudgetExhausted);

        await using (var ctx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(ctx);
        }

        await using var readCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var persistedJob = await readCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
        var persistedResult = await readCtx.JobResults.AsNoTracking().SingleAsync(r => r.JobId == seed.Job.JobId);

        var hydratedProblem = SnapshotJsonSerializer.DeserializeProblem(persistedJob.ProblemSnapshotJson);
        Assert.Equal("Alüminyum / Αλουμίνιο", hydratedProblem.Material);
        Assert.Equal(LengthUnit.Centimeter, hydratedProblem.Settings.Unit);
        Assert.Equal(ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd, hydratedProblem.Settings.BoundaryPolicy);
        Assert.Equal(OptimizationObjective.WasteThenBars, hydratedProblem.Settings.Objective);
        Assert.Equal(8_000, hydratedProblem.Settings.StartTrim.InternalValue);
        Assert.Equal(3_200, hydratedProblem.Settings.EndTrim.InternalValue);
        Assert.Equal(24_000, hydratedProblem.Settings.MinimumReusableLength.InternalValue);
        Assert.Equal(2, hydratedProblem.Pieces.Count);

        var hydratedLimits = SnapshotJsonSerializer.DeserializeEffectiveLimits(persistedJob.EffectiveLimitsJson);
        Assert.Equal(2_500_000, hydratedLimits.CandidateEvaluations);
        Assert.Equal(TimeSpan.FromTicks(150_000_003L), hydratedLimits.ExecutionTime);

        var hydratedPlan = SnapshotJsonSerializer.DeserializePlan(persistedResult.PlanSnapshotJson);
        Assert.False(hydratedPlan.OptimalityProven);
        Assert.Equal(SolverTerminationReason.WorkBudgetExhausted, hydratedPlan.SolverTerminationReason);
        Assert.Equal(3, hydratedPlan.Totals.TotalPieceCount);

        // Tampering tests: unsupported schemaVersion, unknown property, duplicate property, tampered totals.
        var badVersion = JsonNode.Parse(persistedJob.ProblemSnapshotJson)!.AsObject();
        badVersion["schemaVersion"] = 99;
        Assert.Throws<InvalidOperationException>(() => SnapshotJsonSerializer.DeserializeProblem(badVersion.ToJsonString()));

        var extraProp = JsonNode.Parse(persistedJob.EffectiveLimitsJson)!.AsObject();
        extraProp["unexpected"] = 1;
        Assert.Throws<InvalidOperationException>(() => SnapshotJsonSerializer.DeserializeEffectiveLimits(extraProp.ToJsonString()));

        const string dupJson = "{\"schemaVersion\":1,\"schemaVersion\":1,\"candidateEvaluations\":100,\"executionTimeTicks\":1000}";
        Assert.Throws<InvalidOperationException>(() => SnapshotJsonSerializer.DeserializeEffectiveLimits(dupJson));

        var tamperedPlan = JsonNode.Parse(persistedResult.PlanSnapshotJson)!.AsObject();
        tamperedPlan["totals"]!["totalDiscardedInternalUnits"] = 1;
        Assert.Throws<InvalidOperationException>(() => SnapshotJsonSerializer.DeserializePlan(tamperedPlan.ToJsonString()));

        var tamperedKerf = JsonNode.Parse(persistedResult.PlanSnapshotJson)!.AsObject();
        tamperedKerf["bars"]![0]!["placements"]![0]!["accountedKerfInternalUnits"] = 999_999;
        Assert.Throws<InvalidOperationException>(() => SnapshotJsonSerializer.DeserializePlan(tamperedKerf.ToJsonString()));
    }

    [Fact]
    public async Task Nul_and_backslash_text_round_trips_losslessly_across_columns_and_jsonb_snapshots()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        const string material = "Steel\0\\0A";
        var profile128Scalars = string.Concat(Enumerable.Repeat("X\0", 64));
        const string owner = "Owner\0\\X";
        const string algorithmName = "Algo\0\\0Name";
        const string algorithmVersion = "1.0\0\\v";
        const string failureDetail = "detail\0with\\escapes\\0";

        var problem = PersistedJobSeedBuilder.CreateSampleProblem(
            material: material,
            profile: profile128Scalars);
        var t0 = new DateTime(2026, 12, 22, 16, 0, 0, DateTimeKind.Utc);
        var seed = PersistedJobSeedBuilder.CreateSucceededJob(
            t0,
            problem: problem,
            trustedOwner: owner,
            algorithmName: algorithmName,
            algorithmVersion: algorithmVersion,
            failureDetail: failureDetail);

        await using (var writeCtx = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(writeCtx);
        }

        // Confirm raw PostgreSQL storage contains encoded text (never raw U+0000).
        await using (var conn = await db.OpenConnectionAsync())
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT material, char_length(profile) FROM public.jobs WHERE job_id = @id;";
            cmd.Parameters.AddWithValue("id", seed.Job.JobId);
            await using var reader = await cmd.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal("Steel\\0\\\\0A", reader.GetString(0));
            Assert.Equal(64 * 3, reader.GetInt32(1));
        }

        await using var readCtx = PersistedJobSeedBuilder.CreateDbContext(db);
        var job = await readCtx.Jobs.AsNoTracking().SingleAsync(j => j.JobId == seed.Job.JobId);
        var attempt = await readCtx.JobAttempts.AsNoTracking().SingleAsync(a => a.JobId == seed.Job.JobId);
        var usage = await readCtx.JobUsageRecords.AsNoTracking().SingleAsync(u => u.JobId == seed.Job.JobId);
        var result = await readCtx.JobResults.AsNoTracking().SingleAsync(r => r.JobId == seed.Job.JobId);

        Assert.Equal(material, job.Material);
        Assert.Equal(profile128Scalars, job.Profile);
        Assert.Equal(owner, job.TrustedOwner);
        Assert.Equal(algorithmName, job.AlgorithmName);
        Assert.Equal(algorithmVersion, job.AlgorithmVersion);

        Assert.Equal(algorithmName, attempt.AlgorithmName);
        Assert.Equal(algorithmVersion, attempt.AlgorithmVersion);
        Assert.Equal(failureDetail, attempt.FailureDetail);

        Assert.Equal(owner, usage.TrustedOwner);
        Assert.Equal(algorithmName, usage.AlgorithmName);
        Assert.Equal(algorithmVersion, usage.AlgorithmVersion);

        Assert.Equal(algorithmName, result.AlgorithmName);
        Assert.Equal(algorithmVersion, result.AlgorithmVersion);

        var hydratedProblem = SnapshotJsonSerializer.DeserializeProblem(job.ProblemSnapshotJson);
        Assert.Equal(material, hydratedProblem.Material);
        Assert.Equal(profile128Scalars, hydratedProblem.Profile);

        var hydratedPlan = SnapshotJsonSerializer.DeserializePlan(result.PlanSnapshotJson);
        Assert.Equal(material, hydratedPlan.Material);
        Assert.Equal(profile128Scalars, hydratedPlan.Profile);
        Assert.Equal(algorithmName, hydratedPlan.AlgorithmName);
        Assert.Equal(algorithmVersion, hydratedPlan.AlgorithmVersion);

        Assert.Throws<InvalidOperationException>(() => PostgresNulCodec.Decode("trailing\\"));
        Assert.Throws<InvalidOperationException>(() => PostgresNulCodec.Decode("bad\\n"));
    }

    [Theory]
    [InlineData("0")]
    [InlineData(" ActualCut ")]
    [InlineData("ActualCut,ActualCut")]
    [InlineData("actualcut")]
    public void Strict_enum_parsing_rejects_alternate_spellings_in_snapshots(string invalidEnumSpelling)
    {
        var problem = PersistedJobSeedBuilder.CreateSampleProblem();
        var plan = PersistedJobSeedBuilder.BuildValidatedSamplePlan(problem);

        var problemJson = JsonNode.Parse(SnapshotJsonSerializer.SerializeProblem(problem))!.AsObject();
        problemJson["settings"]!["kerfAccountingMode"] = invalidEnumSpelling;
        Assert.Throws<InvalidOperationException>(() => SnapshotJsonSerializer.DeserializeProblem(problemJson.ToJsonString()));

        var planJson = JsonNode.Parse(SnapshotJsonSerializer.SerializePlan(plan))!.AsObject();
        planJson["settings"]!["kerfAccountingMode"] = invalidEnumSpelling;
        Assert.Throws<InvalidOperationException>(() => SnapshotJsonSerializer.DeserializePlan(planJson.ToJsonString()));
    }

    private static async Task ExecAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
