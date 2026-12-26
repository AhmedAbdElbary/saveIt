using System.Data;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Persistence.Serialization;
using Npgsql;
using NpgsqlTypes;

namespace CuttingOptimizer.Persistence.Jobs;

/// <summary>
/// PostgreSQL 18 implementation of <see cref="IJobCancellationPort"/> using an independent
/// <see cref="IsolationLevel.ReadCommitted"/> transaction, row-level locking in canonical table order
/// (<c>jobs</c> → <c>job_attempts</c> → <c>job_usage_records</c>), first-recorded interruption CAS,
/// and immediate lease-free convergence when no live lease owns the job.
/// </summary>
public sealed class PostgreSqlJobCancellationPort : IJobCancellationPort
{
    private const string LeaseFreeClosureDetail = "Closed without live lease due to recorded interruption.";

    private const string LockJobForCancellationSql = """
        SELECT job_id,
               trusted_owner,
               status,
               pending_interruption_kind,
               pending_interruption_at_utc,
               committed_termination_reason,
               raw_solver_termination_reason,
               failure_reason,
               initial_start_committed_at_utc,
               active_attempt_id,
               fence_token,
               lease_expires_at_utc,
               attempt_count,
               has_retained_plan,
               created_at_utc,
               updated_at_utc,
               completed_at_utc
        FROM public.jobs
        WHERE job_id = @jobId
        FOR UPDATE;
        """;

    private const string RecordPendingCancellationSql = """
        UPDATE public.jobs
        SET pending_interruption_kind = 'Cancellation',
            pending_interruption_at_utc = @utcNow,
            updated_at_utc = @utcNow
        WHERE job_id = @jobId
          AND status IN ('Queued', 'Running')
          AND pending_interruption_kind IS NULL;
        """;

    private const string LockOpenAttemptsSql = """
        SELECT attempt_id,
               attempt_number,
               started_at_utc,
               closed_at_utc
        FROM public.job_attempts
        WHERE job_id = @jobId
          AND closed_at_utc IS NULL
        FOR UPDATE;
        """;

    private const string CloseAttemptLeaseFreeSql = """
        UPDATE public.job_attempts
        SET status = 'Cancelled',
            closed_at_utc = @utcNow,
            execution_evidence = @executionEvidence,
            execution_duration_ticks = NULL,
            raw_solver_termination_reason = NULL,
            failure_detail = @failureDetail
        WHERE job_id = @jobId
          AND attempt_id = @attemptId
          AND closed_at_utc IS NULL;
        """;

    private const string FinalizeJobCancelledLeaseFreeSql = """
        UPDATE public.jobs
        SET status = 'Cancelled',
            pending_interruption_kind = 'Cancellation',
            pending_interruption_at_utc = @utcNow,
            committed_termination_reason = 'Cancelled',
            failure_reason = NULL,
            active_attempt_id = NULL,
            fence_token = @nextFenceToken,
            lease_expires_at_utc = NULL,
            next_attempt_at_utc = NULL,
            has_retained_plan = FALSE,
            updated_at_utc = @utcNow,
            completed_at_utc = @utcNow
        WHERE job_id = @jobId
          AND status IN ('Queued', 'Running')
          AND pending_interruption_kind IS NULL
          AND fence_token = @observedFenceToken;
        """;

    private const string FinalizeUsageCancelledLeaseFreeSql = """
        UPDATE public.job_usage_records
        SET status = 'Cancelled',
            committed_termination_reason = 'Cancelled',
            failure_reason = NULL,
            completed_at_utc = @utcNow,
            updated_at_utc = @utcNow
        WHERE job_id = @jobId
          AND status IN ('Queued', 'Running')
          AND completed_at_utc IS NULL
          AND committed_termination_reason IS NULL;
        """;

    private readonly NpgsqlDataSource _dataSource;
    private readonly TimeProvider _timeProvider;

    public PostgreSqlJobCancellationPort(NpgsqlDataSource dataSource, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _dataSource = dataSource;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<InterruptionRecordResult> RequestCancellationAsync(
        Guid jobId,
        DateTime utcNow,
        CancellationToken cancellationToken = default)
    {
        RequireNonEmpty(jobId, nameof(jobId));
        RequireUtc(utcNow, nameof(utcNow));

        var entryTimestamp = _timeProvider.GetTimestamp();

        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection
            .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            .ConfigureAwait(false);

        JobCancellationRow jobRow;
        await using (var selectJobCommand = CreateCommand(connection, transaction, LockJobForCancellationSql))
        {
            AddUuidParameter(selectJobCommand, "jobId", jobId);

            await using var reader = await selectJobCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return new InterruptionRecordResult(InterruptionRecordOutcome.NotFound, null);
            }

            jobRow = ReadJobCancellationRow(reader);
        }

        if (IsTerminal(jobRow.Status))
        {
            return new InterruptionRecordResult(InterruptionRecordOutcome.AlreadyTerminal, BuildSnapshot(jobRow));
        }

        // First durably recorded interruption wins (D1 Option A): preserve existing pending interruption without overwriting or finalizing.
        if (jobRow.PendingInterruption is not null)
        {
            return new InterruptionRecordResult(InterruptionRecordOutcome.InterruptionRecordedPending, BuildSnapshot(jobRow));
        }

        // Re-evaluate elapsed time after acquiring the job row lock so waits across lease expiry converge without a live lease.
        var effectiveUtcNow = ComputeEffectiveUtcNow(utcNow, entryTimestamp);

        if (HasLiveLease(jobRow.ActiveAttemptId, jobRow.LeaseExpiresAtUtc, effectiveUtcNow))
        {
            await using (var updatePendingCommand = CreateCommand(connection, transaction, RecordPendingCancellationSql))
            {
                AddTimestampTzParameter(updatePendingCommand, "utcNow", effectiveUtcNow);
                AddUuidParameter(updatePendingCommand, "jobId", jobId);

                var updatedRows = await updatePendingCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                RequireSingleRowUpdated(updatedRows, "record pending cancellation");
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            var pendingSnapshot = new JobStatusSnapshot(
                jobRow.JobId,
                jobRow.TrustedOwner,
                jobRow.Status,
                new JobInterruption(JobInterruptionKind.Cancellation, effectiveUtcNow),
                CommittedTerminationReason: null,
                jobRow.RawSolverTerminationReason,
                jobRow.FailureReason,
                jobRow.InitialStartCommittedAtUtc.HasValue,
                jobRow.AttemptCount,
                jobRow.HasRetainedPlan,
                jobRow.CreatedAtUtc,
                effectiveUtcNow,
                CompletedAtUtc: null);

            return new InterruptionRecordResult(InterruptionRecordOutcome.InterruptionRecordedPending, pendingSnapshot);
        }

        var openAttempts = new List<OpenAttemptRow>();
        await using (var selectAttemptsCommand = CreateCommand(connection, transaction, LockOpenAttemptsSql))
        {
            AddUuidParameter(selectAttemptsCommand, "jobId", jobId);

            await using var reader = await selectAttemptsCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                openAttempts.Add(new OpenAttemptRow(
                    reader.GetGuid(0),
                    reader.GetInt32(1),
                    ReadNullableUtcDateTime(reader, 2),
                    ReadNullableUtcDateTime(reader, 3)));
            }
        }

        ValidateOpenAttemptsConsistency(jobRow, openAttempts);

        // Re-evaluate elapsed time after acquiring the attempt row lock to stamp accurate UTC completion time.
        effectiveUtcNow = ComputeEffectiveUtcNow(utcNow, entryTimestamp);

        if (openAttempts.Count == 1)
        {
            var attempt = openAttempts[0];
            var evidence = attempt.StartedAtUtc.HasValue
                ? SolverExecutionEvidence.Unknown
                : SolverExecutionEvidence.NotStarted;
            var encodedDetail = PostgresNulCodec.Encode(LeaseFreeClosureDetail);

            await using var closeAttemptCommand = CreateCommand(connection, transaction, CloseAttemptLeaseFreeSql);
            AddTimestampTzParameter(closeAttemptCommand, "utcNow", effectiveUtcNow);
            AddTextParameter(closeAttemptCommand, "executionEvidence", evidence.ToString());
            AddTextParameter(closeAttemptCommand, "failureDetail", encodedDetail);
            AddUuidParameter(closeAttemptCommand, "jobId", jobId);
            AddUuidParameter(closeAttemptCommand, "attemptId", attempt.AttemptId);

            var closedRows = await closeAttemptCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            RequireSingleRowUpdated(closedRows, "close attempt during lease-free cancellation");
        }

        var nextFenceToken = checked(jobRow.FenceToken + 1);
        await using (var finalizeJobCommand = CreateCommand(connection, transaction, FinalizeJobCancelledLeaseFreeSql))
        {
            AddTimestampTzParameter(finalizeJobCommand, "utcNow", effectiveUtcNow);
            AddBigIntParameter(finalizeJobCommand, "nextFenceToken", nextFenceToken);
            AddUuidParameter(finalizeJobCommand, "jobId", jobId);
            AddBigIntParameter(finalizeJobCommand, "observedFenceToken", jobRow.FenceToken);

            var updatedJobRows = await finalizeJobCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            RequireSingleRowUpdated(updatedJobRows, "finalize job cancelled without live lease");
        }

        if (jobRow.InitialStartCommittedAtUtc.HasValue)
        {
            await using var finalizeUsageCommand = CreateCommand(connection, transaction, FinalizeUsageCancelledLeaseFreeSql);
            AddTimestampTzParameter(finalizeUsageCommand, "utcNow", effectiveUtcNow);
            AddUuidParameter(finalizeUsageCommand, "jobId", jobId);

            var updatedUsageRows = await finalizeUsageCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            RequireSingleRowUpdated(updatedUsageRows, "finalize usage record cancelled without live lease");
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        var finalizedSnapshot = new JobStatusSnapshot(
            jobRow.JobId,
            jobRow.TrustedOwner,
            JobStatus.Cancelled,
            new JobInterruption(JobInterruptionKind.Cancellation, effectiveUtcNow),
            JobTerminationReason.Cancelled,
            jobRow.RawSolverTerminationReason,
            FailureReason: null,
            jobRow.InitialStartCommittedAtUtc.HasValue,
            jobRow.AttemptCount,
            HasRetainedPlan: false,
            jobRow.CreatedAtUtc,
            effectiveUtcNow,
            effectiveUtcNow);

        return new InterruptionRecordResult(InterruptionRecordOutcome.FinalizedImmediately, finalizedSnapshot);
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

    private static void ValidateOpenAttemptsConsistency(JobCancellationRow jobRow, List<OpenAttemptRow> openAttempts)
    {
        if (!jobRow.ActiveAttemptId.HasValue)
        {
            if (openAttempts.Count > 0)
            {
                throw new InvalidOperationException(
                    $"Job '{jobRow.JobId}' has no active attempt but contains {openAttempts.Count} unclosed attempt row(s).");
            }

            return;
        }

        if (openAttempts.Count != 1 || openAttempts[0].AttemptId != jobRow.ActiveAttemptId.Value)
        {
            throw new InvalidOperationException(
                $"Job '{jobRow.JobId}' active attempt '{jobRow.ActiveAttemptId.Value}' does not match unclosed attempt rows.");
        }

        if (openAttempts[0].AttemptNumber != jobRow.AttemptCount)
        {
            throw new InvalidOperationException(
                $"Job '{jobRow.JobId}' attempt count {jobRow.AttemptCount} disagrees with active attempt number {openAttempts[0].AttemptNumber}.");
        }

        if (!jobRow.InitialStartCommittedAtUtc.HasValue && openAttempts[0].StartedAtUtc.HasValue)
        {
            throw new InvalidOperationException(
                $"Job '{jobRow.JobId}' has a started attempt '{openAttempts[0].AttemptId}' without initial_start_committed_at_utc.");
        }
    }

    private static JobCancellationRow ReadJobCancellationRow(NpgsqlDataReader reader)
    {
        return new JobCancellationRow(
            reader.GetGuid(0),
            PostgresNulCodec.Decode(reader.GetString(1)),
            ParseStrictEnum<JobStatus>(reader.GetString(2), "jobs.status"),
            ReadPendingInterruption(reader, 3, 4),
            ReadNullableStrictEnum<JobTerminationReason>(reader, 5, "jobs.committed_termination_reason"),
            ReadNullableStrictEnum<SolverTerminationReason>(reader, 6, "jobs.raw_solver_termination_reason"),
            ReadNullableStrictEnum<JobFailureReason>(reader, 7, "jobs.failure_reason"),
            ReadNullableUtcDateTime(reader, 8),
            ReadNullableGuid(reader, 9),
            reader.GetInt64(10),
            ReadNullableUtcDateTime(reader, 11),
            reader.GetInt32(12),
            reader.GetBoolean(13),
            ReadRequiredUtcDateTime(reader, 14),
            ReadRequiredUtcDateTime(reader, 15),
            ReadNullableUtcDateTime(reader, 16));
    }

    private static JobStatusSnapshot BuildSnapshot(JobCancellationRow row)
    {
        return new JobStatusSnapshot(
            row.JobId,
            row.TrustedOwner,
            row.Status,
            row.PendingInterruption,
            row.CommittedTerminationReason,
            row.RawSolverTerminationReason,
            row.FailureReason,
            row.InitialStartCommittedAtUtc.HasValue,
            row.AttemptCount,
            row.HasRetainedPlan,
            row.CreatedAtUtc,
            row.UpdatedAtUtc,
            row.CompletedAtUtc);
    }

    private static bool IsTerminal(JobStatus status)
    {
        return status is JobStatus.Succeeded or JobStatus.Failed or JobStatus.Cancelled or JobStatus.TimedOut;
    }

    private static bool HasLiveLease(Guid? activeAttemptId, DateTime? leaseExpiresAtUtc, DateTime utcNow)
    {
        return activeAttemptId.HasValue && leaseExpiresAtUtc.HasValue && leaseExpiresAtUtc.Value > utcNow;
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

    private static DateTime ReadRequiredUtcDateTime(NpgsqlDataReader reader, int ordinal)
    {
        var value = reader.GetDateTime(ordinal);
        if (value.Kind != DateTimeKind.Utc)
        {
            throw new InvalidOperationException($"Database returned a non-UTC timestamp at column ordinal {ordinal}.");
        }

        return value;
    }

    private static DateTime? ReadNullableUtcDateTime(NpgsqlDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        return ReadRequiredUtcDateTime(reader, ordinal);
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
        var recordedAtUtc = ReadRequiredUtcDateTime(reader, atOrdinal);
        return new JobInterruption(kind, recordedAtUtc);
    }

    private static TEnum? ReadNullableStrictEnum<TEnum>(NpgsqlDataReader reader, int ordinal, string fieldName)
        where TEnum : struct, Enum
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        return ParseStrictEnum<TEnum>(reader.GetString(ordinal), fieldName);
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

    private static void AddTextParameter(NpgsqlCommand command, string name, string value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = value });
    }

    private static void AddTimestampTzParameter(NpgsqlCommand command, string name, DateTime value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = value });
    }

    private sealed record JobCancellationRow(
        Guid JobId,
        string TrustedOwner,
        JobStatus Status,
        JobInterruption? PendingInterruption,
        JobTerminationReason? CommittedTerminationReason,
        SolverTerminationReason? RawSolverTerminationReason,
        JobFailureReason? FailureReason,
        DateTime? InitialStartCommittedAtUtc,
        Guid? ActiveAttemptId,
        long FenceToken,
        DateTime? LeaseExpiresAtUtc,
        int AttemptCount,
        bool HasRetainedPlan,
        DateTime CreatedAtUtc,
        DateTime UpdatedAtUtc,
        DateTime? CompletedAtUtc);

    private sealed record OpenAttemptRow(
        Guid AttemptId,
        int AttemptNumber,
        DateTime? StartedAtUtc,
        DateTime? ClosedAtUtc);
}
