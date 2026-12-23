using System.Data;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Persistence.Serialization;
using Npgsql;
using NpgsqlTypes;

namespace CuttingOptimizer.Persistence.Jobs;

/// <summary>
/// PostgreSQL 18 implementation of <see cref="IJobExecutionLeasePort"/> using independent
/// <see cref="IsolationLevel.ReadCommitted"/> transactions, row-level locking, increasing fence tokens,
/// and single-row logical usage eligibility enforcement.
/// </summary>
public sealed class PostgreSqlJobExecutionLeasePort : IJobExecutionLeasePort
{
    private const string SelectNextClaimableJobSql = """
        SELECT job_id,
               fence_token,
               attempt_count,
               initial_start_committed_at_utc,
               problem_snapshot_json,
               effective_limits_json
        FROM public.jobs
        WHERE status = 'Queued'
          AND active_attempt_id IS NULL
          AND pending_interruption_kind IS NULL
          AND (next_attempt_at_utc IS NULL OR next_attempt_at_utc <= @utcNow)
          AND attempt_count < @maxAttempts
        ORDER BY COALESCE(next_attempt_at_utc, created_at_utc) ASC, created_at_utc ASC, job_id ASC
        LIMIT 1
        FOR UPDATE SKIP LOCKED;
        """;

    private const string InsertClaimedAttemptSql = """
        INSERT INTO public.job_attempts (
            job_id,
            attempt_id,
            attempt_number,
            fence_token,
            status,
            claimed_at_utc,
            started_at_utc,
            closed_at_utc,
            execution_evidence,
            execution_duration_ticks,
            raw_solver_termination_reason,
            algorithm_name,
            algorithm_version,
            failure_detail
        ) VALUES (
            @jobId,
            @attemptId,
            @attemptNumber,
            @fenceToken,
            'Claimed',
            @claimedAtUtc,
            NULL,
            NULL,
            'NotStarted',
            NULL,
            NULL,
            NULL,
            NULL,
            NULL
        );
        """;

    private const string UpdateJobClaimSql = """
        UPDATE public.jobs
        SET active_attempt_id = @attemptId,
            fence_token = @nextFenceToken,
            lease_expires_at_utc = @leaseExpiresAtUtc,
            next_attempt_at_utc = NULL,
            attempt_count = @nextAttemptNumber,
            updated_at_utc = @utcNow
        WHERE job_id = @jobId
          AND status = 'Queued'
          AND active_attempt_id IS NULL
          AND pending_interruption_kind IS NULL
          AND fence_token = @observedFenceToken
          AND attempt_count = @observedAttemptCount;
        """;

    private const string LockJobForRenewalSql = """
        SELECT status,
               active_attempt_id,
               fence_token,
               lease_expires_at_utc,
               pending_interruption_kind,
               pending_interruption_at_utc
        FROM public.jobs
        WHERE job_id = @jobId
        FOR UPDATE;
        """;

    private const string UpdateJobLeaseRenewalSql = """
        UPDATE public.jobs
        SET lease_expires_at_utc = @newLeaseExpiresAtUtc,
            updated_at_utc = @utcNow
        WHERE job_id = @jobId
          AND status IN ('Queued', 'Running')
          AND active_attempt_id = @attemptId
          AND fence_token = @fenceToken
          AND lease_expires_at_utc > @utcNow;
        """;

    private const string LockJobForStartSql = """
        SELECT status,
               active_attempt_id,
               fence_token,
               lease_expires_at_utc,
               pending_interruption_kind,
               pending_interruption_at_utc,
               initial_start_committed_at_utc,
               trusted_owner,
               expanded_piece_count,
               schema_version,
               effective_limits_json
        FROM public.jobs
        WHERE job_id = @jobId
        FOR UPDATE;
        """;

    private const string LockAttemptForStartSql = """
        SELECT status,
               fence_token,
               started_at_utc,
               closed_at_utc
        FROM public.job_attempts
        WHERE job_id = @jobId
          AND attempt_id = @attemptId
        FOR UPDATE;
        """;

    private const string UpdateJobStartSql = """
        UPDATE public.jobs
        SET status = 'Running',
            algorithm_name = @algorithmName,
            algorithm_version = @algorithmVersion,
            initial_start_committed_at_utc = COALESCE(initial_start_committed_at_utc, @utcNow),
            updated_at_utc = @utcNow
        WHERE job_id = @jobId
          AND status = 'Queued'
          AND active_attempt_id = @attemptId
          AND fence_token = @fenceToken
          AND lease_expires_at_utc > @utcNow
          AND pending_interruption_kind IS NULL;
        """;

    private const string UpdateAttemptStartSql = """
        UPDATE public.job_attempts
        SET status = 'Running',
            started_at_utc = @utcNow,
            execution_evidence = 'Unknown',
            algorithm_name = @algorithmName,
            algorithm_version = @algorithmVersion
        WHERE job_id = @jobId
          AND attempt_id = @attemptId
          AND fence_token = @fenceToken
          AND status = 'Claimed'
          AND started_at_utc IS NULL
          AND closed_at_utc IS NULL;
        """;

    private const string InsertInitialUsageRecordSql = """
        INSERT INTO public.job_usage_records (
            job_id,
            eligibility_attempt_id,
            trusted_owner,
            expanded_piece_count,
            eligible_recorded_at_utc,
            schema_version,
            effective_limits_json,
            status,
            committed_termination_reason,
            raw_solver_termination_reason,
            failure_reason,
            algorithm_name,
            algorithm_version,
            completed_at_utc,
            updated_at_utc
        ) VALUES (
            @jobId,
            @attemptId,
            @trustedOwner,
            @expandedPieceCount,
            @utcNow,
            @schemaVersion,
            @effectiveLimitsJson,
            'Running',
            NULL,
            NULL,
            NULL,
            @algorithmName,
            @algorithmVersion,
            NULL,
            @utcNow
        );
        """;

    private const string UpdateExistingUsageRecordOnRetryStartSql = """
        UPDATE public.job_usage_records
        SET status = 'Running',
            algorithm_name = @algorithmName,
            algorithm_version = @algorithmVersion,
            updated_at_utc = @utcNow
        WHERE job_id = @jobId
          AND status IN ('Queued', 'Running')
          AND completed_at_utc IS NULL
          AND committed_termination_reason IS NULL;
        """;

    private readonly NpgsqlDataSource _dataSource;
    private readonly TimeProvider _timeProvider;

    public PostgreSqlJobExecutionLeasePort(NpgsqlDataSource dataSource, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _dataSource = dataSource;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<ClaimAttemptResult> TryClaimNextAsync(
        ClaimAttemptCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        RequireNonEmpty(command.AttemptId, nameof(command));
        RequireUtc(command.UtcNow, nameof(command));

        var entryTimestamp = _timeProvider.GetTimestamp();

        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection
            .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            .ConfigureAwait(false);

        ClaimCandidateRow? candidate;
        await using (var selectCommand = CreateCommand(connection, transaction, SelectNextClaimableJobSql))
        {
            AddTimestampTzParameter(selectCommand, "utcNow", command.UtcNow);
            AddIntParameter(selectCommand, "maxAttempts", JobExecutionPolicy.MaxAttempts);

            await using var reader = await selectCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return new ClaimAttemptResult(null);
            }

            candidate = new ClaimCandidateRow(
                reader.GetGuid(0),
                reader.GetInt64(1),
                reader.GetInt32(2),
                ReadNullableUtcDateTime(reader, 3),
                reader.GetString(4),
                reader.GetString(5));
        }

        var effectiveUtcNow = ComputeEffectiveUtcNow(command.UtcNow, entryTimestamp);
        var nextAttemptNumber = checked(candidate.AttemptCount + 1);
        var nextFenceToken = checked(candidate.FenceToken + 1);
        var leaseExpiresAtUtc = effectiveUtcNow.Add(JobExecutionPolicy.LeaseDuration);

        // Insert the attempt row before updating jobs.active_attempt_id so fk_jobs_active_attempt holds immediately as well as on commit.
        // Duplicate (job_id, attempt_id) intentionally fails with pk_job_attempts (23505) and rolls back cleanly per TA-039.
        await using (var insertAttemptCommand = CreateCommand(connection, transaction, InsertClaimedAttemptSql))
        {
            AddUuidParameter(insertAttemptCommand, "jobId", candidate.JobId);
            AddUuidParameter(insertAttemptCommand, "attemptId", command.AttemptId);
            AddIntParameter(insertAttemptCommand, "attemptNumber", nextAttemptNumber);
            AddBigIntParameter(insertAttemptCommand, "fenceToken", nextFenceToken);
            AddTimestampTzParameter(insertAttemptCommand, "claimedAtUtc", effectiveUtcNow);
            await insertAttemptCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var updateJobCommand = CreateCommand(connection, transaction, UpdateJobClaimSql))
        {
            AddUuidParameter(updateJobCommand, "attemptId", command.AttemptId);
            AddBigIntParameter(updateJobCommand, "nextFenceToken", nextFenceToken);
            AddTimestampTzParameter(updateJobCommand, "leaseExpiresAtUtc", leaseExpiresAtUtc);
            AddIntParameter(updateJobCommand, "nextAttemptNumber", nextAttemptNumber);
            AddTimestampTzParameter(updateJobCommand, "utcNow", effectiveUtcNow);
            AddUuidParameter(updateJobCommand, "jobId", candidate.JobId);
            AddBigIntParameter(updateJobCommand, "observedFenceToken", candidate.FenceToken);
            AddIntParameter(updateJobCommand, "observedAttemptCount", candidate.AttemptCount);

            var updatedRows = await updateJobCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            RequireSingleRowUpdated(updatedRows, "claim job");
        }

        // Hydrate and validate immutable snapshots before committing so corrupt rows never grant a lease.
        var problem = SnapshotJsonSerializer.DeserializeProblem(candidate.ProblemSnapshotJson);
        var effectiveLimits = SnapshotJsonSerializer.DeserializeEffectiveLimits(candidate.EffectiveLimitsJson);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        var lease = new JobExecutionLease(
            candidate.JobId,
            command.AttemptId,
            nextAttemptNumber,
            nextFenceToken,
            leaseExpiresAtUtc,
            problem,
            effectiveLimits,
            candidate.InitialStartCommittedAtUtc.HasValue);

        return new ClaimAttemptResult(lease);
    }

    public async Task<LeaseRenewalResult> RenewLeaseAsync(
        RenewLeaseCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        RequireNonEmpty(command.JobId, nameof(command));
        RequireNonEmpty(command.AttemptId, nameof(command));
        RequireUtc(command.UtcNow, nameof(command));

        if (command.FenceToken <= 0)
        {
            return new LeaseRenewalResult(LeaseRenewalOutcome.FenceMismatchOrNotFound, null, null);
        }

        var entryTimestamp = _timeProvider.GetTimestamp();

        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection
            .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            .ConfigureAwait(false);

        JobRenewalRow row;
        await using (var selectCommand = CreateCommand(connection, transaction, LockJobForRenewalSql))
        {
            AddUuidParameter(selectCommand, "jobId", command.JobId);

            await using var reader = await selectCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return new LeaseRenewalResult(LeaseRenewalOutcome.FenceMismatchOrNotFound, null, null);
            }

            row = new JobRenewalRow(
                ParseStrictEnum<JobStatus>(reader.GetString(0), "jobs.status"),
                ReadNullableGuid(reader, 1),
                reader.GetInt64(2),
                ReadNullableUtcDateTime(reader, 3),
                ReadPendingInterruption(reader, 4, 5));
        }

        if (IsTerminal(row.Status))
        {
            return new LeaseRenewalResult(LeaseRenewalOutcome.AlreadyTerminal, null, row.PendingInterruption);
        }

        var effectiveUtcNow = ComputeEffectiveUtcNow(command.UtcNow, entryTimestamp);

        if (!HasLiveLeaseOwnership(row.ActiveAttemptId, row.FenceToken, row.LeaseExpiresAtUtc, command.AttemptId, command.FenceToken, effectiveUtcNow))
        {
            return new LeaseRenewalResult(LeaseRenewalOutcome.FenceMismatchOrNotFound, null, row.PendingInterruption);
        }

        var newLeaseExpiresAtUtc = effectiveUtcNow.Add(JobExecutionPolicy.LeaseDuration);
        await using (var updateCommand = CreateCommand(connection, transaction, UpdateJobLeaseRenewalSql))
        {
            AddTimestampTzParameter(updateCommand, "newLeaseExpiresAtUtc", newLeaseExpiresAtUtc);
            AddTimestampTzParameter(updateCommand, "utcNow", effectiveUtcNow);
            AddUuidParameter(updateCommand, "jobId", command.JobId);
            AddUuidParameter(updateCommand, "attemptId", command.AttemptId);
            AddBigIntParameter(updateCommand, "fenceToken", command.FenceToken);

            var updatedRows = await updateCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            RequireSingleRowUpdated(updatedRows, "renew lease");
        }

        var preCommitUtcNow = ComputeEffectiveUtcNow(command.UtcNow, entryTimestamp);
        if (!HasLiveLeaseOwnership(row.ActiveAttemptId, row.FenceToken, row.LeaseExpiresAtUtc, command.AttemptId, command.FenceToken, preCommitUtcNow))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new LeaseRenewalResult(LeaseRenewalOutcome.FenceMismatchOrNotFound, null, row.PendingInterruption);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        return new LeaseRenewalResult(LeaseRenewalOutcome.Renewed, newLeaseExpiresAtUtc, row.PendingInterruption);
    }

    public async Task<CommitStartResult> CommitComputationStartAsync(
        CommitStartCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var entryTimestamp = _timeProvider.GetTimestamp();

        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection
            .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            .ConfigureAwait(false);

        JobStartRow jobRow;
        await using (var selectJobCommand = CreateCommand(connection, transaction, LockJobForStartSql))
        {
            AddUuidParameter(selectJobCommand, "jobId", command.JobId);

            await using var reader = await selectJobCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return new CommitStartResult(CommitStartOutcome.FenceOrLeaseInvalid, null, null);
            }

            jobRow = new JobStartRow(
                ParseStrictEnum<JobStatus>(reader.GetString(0), "jobs.status"),
                ReadNullableGuid(reader, 1),
                reader.GetInt64(2),
                ReadNullableUtcDateTime(reader, 3),
                ReadPendingInterruption(reader, 4, 5),
                ReadNullableUtcDateTime(reader, 6),
                reader.GetString(7),
                reader.GetInt64(8),
                reader.GetInt32(9),
                reader.GetString(10));
        }

        if (IsTerminal(jobRow.Status))
        {
            return new CommitStartResult(CommitStartOutcome.AlreadyTerminal, jobRow.InitialStartCommittedAtUtc, jobRow.PendingInterruption);
        }

        var effectiveUtcNow = ComputeEffectiveUtcNow(command.UtcNow, entryTimestamp);

        if (!HasLiveLeaseOwnership(jobRow.ActiveAttemptId, jobRow.FenceToken, jobRow.LeaseExpiresAtUtc, command.AttemptId, command.FenceToken, effectiveUtcNow))
        {
            return new CommitStartResult(CommitStartOutcome.FenceOrLeaseInvalid, jobRow.InitialStartCommittedAtUtc, jobRow.PendingInterruption);
        }

        if (jobRow.PendingInterruption is not null)
        {
            return new CommitStartResult(CommitStartOutcome.BlockedByInterruption, jobRow.InitialStartCommittedAtUtc, jobRow.PendingInterruption);
        }

        if (jobRow.Status != JobStatus.Queued)
        {
            return new CommitStartResult(CommitStartOutcome.FenceOrLeaseInvalid, jobRow.InitialStartCommittedAtUtc, null);
        }

        AttemptStartRow attemptRow;
        await using (var selectAttemptCommand = CreateCommand(connection, transaction, LockAttemptForStartSql))
        {
            AddUuidParameter(selectAttemptCommand, "jobId", command.JobId);
            AddUuidParameter(selectAttemptCommand, "attemptId", command.AttemptId);

            await using var reader = await selectAttemptCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return new CommitStartResult(CommitStartOutcome.FenceOrLeaseInvalid, jobRow.InitialStartCommittedAtUtc, null);
            }

            attemptRow = new AttemptStartRow(
                ParseStrictEnum<AttemptStatus>(reader.GetString(0), "job_attempts.status"),
                reader.GetInt64(1),
                ReadNullableUtcDateTime(reader, 2),
                ReadNullableUtcDateTime(reader, 3));
        }

        // Re-evaluate elapsed time after acquiring the attempt row lock so waits on either lock cannot bypass lease expiry.
        effectiveUtcNow = ComputeEffectiveUtcNow(command.UtcNow, entryTimestamp);

        if (!HasLiveLeaseOwnership(jobRow.ActiveAttemptId, jobRow.FenceToken, jobRow.LeaseExpiresAtUtc, command.AttemptId, command.FenceToken, effectiveUtcNow))
        {
            return new CommitStartResult(CommitStartOutcome.FenceOrLeaseInvalid, jobRow.InitialStartCommittedAtUtc, jobRow.PendingInterruption);
        }

        if (attemptRow.Status != AttemptStatus.Claimed
            || attemptRow.FenceToken != command.FenceToken
            || attemptRow.StartedAtUtc.HasValue
            || attemptRow.ClosedAtUtc.HasValue)
        {
            return new CommitStartResult(CommitStartOutcome.FenceOrLeaseInvalid, jobRow.InitialStartCommittedAtUtc, null);
        }

        var encodedAlgorithmName = PostgresNulCodec.Encode(command.AlgorithmName);
        var encodedAlgorithmVersion = PostgresNulCodec.Encode(command.AlgorithmVersion);
        var effectiveInitialStartUtc = jobRow.InitialStartCommittedAtUtc ?? effectiveUtcNow;

        await using (var updateJobCommand = CreateCommand(connection, transaction, UpdateJobStartSql))
        {
            AddTextParameter(updateJobCommand, "algorithmName", encodedAlgorithmName);
            AddTextParameter(updateJobCommand, "algorithmVersion", encodedAlgorithmVersion);
            AddTimestampTzParameter(updateJobCommand, "utcNow", effectiveUtcNow);
            AddUuidParameter(updateJobCommand, "jobId", command.JobId);
            AddUuidParameter(updateJobCommand, "attemptId", command.AttemptId);
            AddBigIntParameter(updateJobCommand, "fenceToken", command.FenceToken);

            var updatedJobRows = await updateJobCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            RequireSingleRowUpdated(updatedJobRows, "start job");
        }

        await using (var updateAttemptCommand = CreateCommand(connection, transaction, UpdateAttemptStartSql))
        {
            AddTimestampTzParameter(updateAttemptCommand, "utcNow", effectiveUtcNow);
            AddTextParameter(updateAttemptCommand, "algorithmName", encodedAlgorithmName);
            AddTextParameter(updateAttemptCommand, "algorithmVersion", encodedAlgorithmVersion);
            AddUuidParameter(updateAttemptCommand, "jobId", command.JobId);
            AddUuidParameter(updateAttemptCommand, "attemptId", command.AttemptId);
            AddBigIntParameter(updateAttemptCommand, "fenceToken", command.FenceToken);

            var updatedAttemptRows = await updateAttemptCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            RequireSingleRowUpdated(updatedAttemptRows, "start attempt");
        }

        if (!jobRow.InitialStartCommittedAtUtc.HasValue)
        {
            // trusted_owner was read directly from public.jobs where EF converters already stored it PostgresNulCodec-encoded;
            // pass it straight through to avoid double-encoding.
            await using var insertUsageCommand = CreateCommand(connection, transaction, InsertInitialUsageRecordSql);
            AddUuidParameter(insertUsageCommand, "jobId", command.JobId);
            AddUuidParameter(insertUsageCommand, "attemptId", command.AttemptId);
            AddTextParameter(insertUsageCommand, "trustedOwner", jobRow.EncodedTrustedOwner);
            AddBigIntParameter(insertUsageCommand, "expandedPieceCount", jobRow.ExpandedPieceCount);
            AddTimestampTzParameter(insertUsageCommand, "utcNow", effectiveUtcNow);
            AddIntParameter(insertUsageCommand, "schemaVersion", jobRow.SchemaVersion);
            AddJsonbParameter(insertUsageCommand, "effectiveLimitsJson", jobRow.EffectiveLimitsJson);
            AddTextParameter(insertUsageCommand, "algorithmName", encodedAlgorithmName);
            AddTextParameter(insertUsageCommand, "algorithmVersion", encodedAlgorithmVersion);

            await insertUsageCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await using var updateUsageCommand = CreateCommand(connection, transaction, UpdateExistingUsageRecordOnRetryStartSql);
            AddTextParameter(updateUsageCommand, "algorithmName", encodedAlgorithmName);
            AddTextParameter(updateUsageCommand, "algorithmVersion", encodedAlgorithmVersion);
            AddTimestampTzParameter(updateUsageCommand, "utcNow", effectiveUtcNow);
            AddUuidParameter(updateUsageCommand, "jobId", command.JobId);

            var updatedUsageRows = await updateUsageCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            RequireSingleRowUpdated(updatedUsageRows, "update usage record on retry start");
        }

        // Re-evaluate elapsed time after usage persistence so a wait on a locked usage row cannot commit after lease expiry.
        var preCommitUtcNow = ComputeEffectiveUtcNow(command.UtcNow, entryTimestamp);
        if (!HasLiveLeaseOwnership(jobRow.ActiveAttemptId, jobRow.FenceToken, jobRow.LeaseExpiresAtUtc, command.AttemptId, command.FenceToken, preCommitUtcNow))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new CommitStartResult(CommitStartOutcome.FenceOrLeaseInvalid, jobRow.InitialStartCommittedAtUtc, null);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        return new CommitStartResult(CommitStartOutcome.Started, effectiveInitialStartUtc, null);
    }

    private DateTime ComputeEffectiveUtcNow(DateTime commandUtcNow, long entryTimestamp)
    {
        var elapsed = _timeProvider.GetElapsedTime(entryTimestamp);
        if (elapsed <= TimeSpan.Zero)
        {
            return commandUtcNow;
        }

        return commandUtcNow.Add(elapsed);
    }

    private static bool IsTerminal(JobStatus status)
    {
        return status is JobStatus.Succeeded or JobStatus.Failed or JobStatus.Cancelled or JobStatus.TimedOut;
    }

    private static bool HasLiveLeaseOwnership(
        Guid? activeAttemptId,
        long currentFenceToken,
        DateTime? leaseExpiresAtUtc,
        Guid expectedAttemptId,
        long expectedFenceToken,
        DateTime utcNow)
    {
        return activeAttemptId.HasValue
            && activeAttemptId.Value == expectedAttemptId
            && currentFenceToken == expectedFenceToken
            && leaseExpiresAtUtc.HasValue
            && leaseExpiresAtUtc.Value > utcNow;
    }

    private static void RequireNonEmpty(Guid value, string paramName)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("Identifier must not be empty.", paramName);
        }
    }

    private static void RequireUtc(DateTime value, string paramName)
    {
        if (value.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException("Timestamps must have DateTimeKind.Utc.", paramName);
        }
    }

    private static void RequireSingleRowUpdated(int updatedRows, string operationName)
    {
        if (updatedRows != 1)
        {
            throw new InvalidOperationException($"Expected exactly 1 row updated for {operationName}, but got {updatedRows}.");
        }
    }

    private static Guid? ReadNullableGuid(NpgsqlDataReader reader, int ordinal)
    {
        return reader.IsDBNull(ordinal) ? null : reader.GetGuid(ordinal);
    }

    private static DateTime? ReadNullableUtcDateTime(NpgsqlDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        var value = reader.GetDateTime(ordinal);
        if (value.Kind != DateTimeKind.Utc)
        {
            throw new InvalidOperationException($"Database returned a non-UTC timestamp at column ordinal {ordinal}.");
        }

        return value;
    }

    private static JobInterruption? ReadPendingInterruption(NpgsqlDataReader reader, int kindOrdinal, int atOrdinal)
    {
        var kindIsNull = reader.IsDBNull(kindOrdinal);
        var atIsNull = reader.IsDBNull(atOrdinal);

        if (kindIsNull && atIsNull)
        {
            return null;
        }

        if (kindIsNull != atIsNull)
        {
            throw new InvalidOperationException("Persisted pending interruption kind and timestamp are out of sync.");
        }

        var kind = ParseStrictEnum<JobInterruptionKind>(reader.GetString(kindOrdinal), "jobs.pending_interruption_kind");
        var recordedAtUtc = ReadNullableUtcDateTime(reader, atOrdinal)!.Value;
        return new JobInterruption(kind, recordedAtUtc);
    }

    private static TEnum ParseStrictEnum<TEnum>(string value, string fieldName)
        where TEnum : struct, Enum
    {
        if (Enum.TryParse<TEnum>(value, ignoreCase: false, out var parsed)
            && Enum.IsDefined(parsed)
            && string.Equals(parsed.ToString(), value, StringComparison.Ordinal))
        {
            return parsed;
        }

        throw new InvalidOperationException($"Persisted {fieldName} value '{value}' is not a valid {typeof(TEnum).Name}.");
    }

    private static NpgsqlCommand CreateCommand(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private static void AddUuidParameter(NpgsqlCommand command, string name, Guid value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Uuid) { Value = value });
    }

    private static void AddBigIntParameter(NpgsqlCommand command, string name, long value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Bigint) { Value = value });
    }

    private static void AddIntParameter(NpgsqlCommand command, string name, int value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Integer) { Value = value });
    }

    private static void AddTextParameter(NpgsqlCommand command, string name, string value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = value });
    }

    private static void AddJsonbParameter(NpgsqlCommand command, string name, string value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Jsonb) { Value = value });
    }

    private static void AddTimestampTzParameter(NpgsqlCommand command, string name, DateTime value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = value });
    }

    private sealed record ClaimCandidateRow(
        Guid JobId,
        long FenceToken,
        int AttemptCount,
        DateTime? InitialStartCommittedAtUtc,
        string ProblemSnapshotJson,
        string EffectiveLimitsJson);

    private sealed record JobRenewalRow(
        JobStatus Status,
        Guid? ActiveAttemptId,
        long FenceToken,
        DateTime? LeaseExpiresAtUtc,
        JobInterruption? PendingInterruption);

    private sealed record JobStartRow(
        JobStatus Status,
        Guid? ActiveAttemptId,
        long FenceToken,
        DateTime? LeaseExpiresAtUtc,
        JobInterruption? PendingInterruption,
        DateTime? InitialStartCommittedAtUtc,
        string EncodedTrustedOwner,
        long ExpandedPieceCount,
        int SchemaVersion,
        string EffectiveLimitsJson);

    private sealed record AttemptStartRow(
        AttemptStatus Status,
        long FenceToken,
        DateTime? StartedAtUtc,
        DateTime? ClosedAtUtc);
}
