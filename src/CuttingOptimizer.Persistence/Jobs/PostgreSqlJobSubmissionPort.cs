using System.Data;
using System.Data.Common;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Persistence.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CuttingOptimizer.Persistence.Jobs;

/// <summary>
/// PostgreSQL 18 atomic implementation of <see cref="IJobSubmissionPort"/> using targeted
/// <c>INSERT ... ON CONFLICT (idempotency_key) DO NOTHING RETURNING</c> inside an owned
/// <see cref="IsolationLevel.ReadCommitted"/> transaction (TA-016).
/// </summary>
public sealed class PostgreSqlJobSubmissionPort : IJobSubmissionPort
{
    private const int Sha256HexLength = 64;

    private const string InsertReturningSql = """
        INSERT INTO public.jobs (
            job_id,
            idempotency_key,
            request_fingerprint,
            trusted_owner,
            material,
            profile,
            expanded_piece_count,
            schema_version,
            problem_snapshot_json,
            effective_limits_json,
            status,
            pending_interruption_kind,
            pending_interruption_at_utc,
            committed_termination_reason,
            raw_solver_termination_reason,
            failure_reason,
            algorithm_name,
            algorithm_version,
            initial_start_committed_at_utc,
            active_attempt_id,
            fence_token,
            lease_expires_at_utc,
            next_attempt_at_utc,
            attempt_count,
            has_retained_plan,
            created_at_utc,
            updated_at_utc,
            completed_at_utc
        )
        VALUES (
            @job_id,
            @idempotency_key,
            @request_fingerprint,
            @trusted_owner,
            @material,
            @profile,
            @expanded_piece_count,
            @schema_version,
            CAST(@problem_snapshot_json AS jsonb),
            CAST(@effective_limits_json AS jsonb),
            @status,
            NULL,
            NULL,
            NULL,
            NULL,
            NULL,
            NULL,
            NULL,
            NULL,
            NULL,
            0,
            NULL,
            NULL,
            0,
            FALSE,
            @created_at_utc,
            @updated_at_utc,
            NULL
        )
        ON CONFLICT (idempotency_key) DO NOTHING
        RETURNING
            job_id,
            trusted_owner,
            status,
            pending_interruption_kind,
            pending_interruption_at_utc,
            committed_termination_reason,
            raw_solver_termination_reason,
            failure_reason,
            initial_start_committed_at_utc,
            attempt_count,
            has_retained_plan,
            created_at_utc,
            updated_at_utc,
            completed_at_utc;
        """;

    private const string SelectByIdempotencyKeySql = """
        SELECT
            request_fingerprint,
            job_id,
            trusted_owner,
            status,
            pending_interruption_kind,
            pending_interruption_at_utc,
            committed_termination_reason,
            raw_solver_termination_reason,
            failure_reason,
            initial_start_committed_at_utc,
            attempt_count,
            has_retained_plan,
            created_at_utc,
            updated_at_utc,
            completed_at_utc
        FROM public.jobs
        WHERE idempotency_key = @idempotency_key;
        """;

    private readonly CuttingOptimizerDbContext _dbContext;

    public PostgreSqlJobSubmissionPort(CuttingOptimizerDbContext dbContext)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
    }

    public async Task<JobAcceptanceResult> AcceptAsync(
        JobSubmissionCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ValidateCommandInvariants(command);

        var acceptedState = OptimizationJobState.CreateAccepted(
            command.JobId,
            command.IdempotencyKey,
            command.RequestFingerprint,
            command.TrustedOwner,
            command.Problem,
            command.EffectiveLimits,
            command.SubmittedAtUtc);

        var problemJson = SnapshotJsonSerializer.SerializeProblem(acceptedState.Problem);
        var limitsJson = SnapshotJsonSerializer.SerializeEffectiveLimits(acceptedState.EffectiveLimits);
        var encodedOwner = PostgresNulCodec.Encode(acceptedState.TrustedOwner);
        var encodedMaterial = PostgresNulCodec.Encode(acceptedState.Problem.Material);
        var encodedProfile = PostgresNulCodec.Encode(acceptedState.Problem.Profile);

        if (_dbContext.Database.CurrentTransaction is not null)
        {
            throw new InvalidOperationException(
                "Durable job acceptance requires owning its own transaction and cannot run inside an active ambient transaction.");
        }

        var connection = _dbContext.Database.GetDbConnection();
        var openedConnection = false;
        if (connection.State != ConnectionState.Open)
        {
            await _dbContext.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            openedConnection = true;
        }

        try
        {
            await using var transaction = await _dbContext.Database
                .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
                .ConfigureAwait(false);
            var dbTransaction = transaction.GetDbTransaction();

            var insertedSnapshot = await TryInsertJobAsync(
                connection,
                dbTransaction,
                acceptedState,
                encodedOwner,
                encodedMaterial,
                encodedProfile,
                problemJson,
                limitsJson,
                cancellationToken).ConfigureAwait(false);

            if (insertedSnapshot is not null)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new JobAcceptanceResult(JobAcceptanceOutcome.Accepted, insertedSnapshot);
            }

            var existing = await ReadExistingByIdempotencyKeyAsync(
                connection,
                dbTransaction,
                command.IdempotencyKey,
                cancellationToken).ConfigureAwait(false);

            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);

            if (existing is null)
            {
                throw new InvalidOperationException(
                    $"Idempotency conflict occurred for key '{command.IdempotencyKey}', but no persisted job row was visible in READ COMMITTED snapshot.");
            }

            var isMatch = string.Equals(existing.RequestFingerprint, command.RequestFingerprint, StringComparison.Ordinal)
                && string.Equals(existing.Snapshot.TrustedOwner, command.TrustedOwner, StringComparison.Ordinal);

            return isMatch
                ? new JobAcceptanceResult(JobAcceptanceOutcome.IdempotentReplay, existing.Snapshot)
                : new JobAcceptanceResult(JobAcceptanceOutcome.IdempotencyConflict, null);
        }
        finally
        {
            if (openedConnection)
            {
                await _dbContext.Database.CloseConnectionAsync().ConfigureAwait(false);
            }
        }
    }

    private static void ValidateCommandInvariants(JobSubmissionCommand command)
    {
        if (IdempotencyKeyRules.Validate(command.IdempotencyKey, out var keyError) != IdempotencyKeyValidationStatus.Valid)
        {
            throw new ArgumentException(keyError, nameof(command));
        }

        if (!IsLowercaseSha256Hex(command.RequestFingerprint))
        {
            throw new ArgumentException("Request fingerprint must be a 64-character lowercase hexadecimal SHA-256 digest.", nameof(command));
        }

        if (string.IsNullOrWhiteSpace(command.TrustedOwner))
        {
            throw new ArgumentException("Trusted owner must not be null or whitespace.", nameof(command));
        }

        // Defense-in-depth for TA-015: direct port callers cannot bypass fresh-bar feasibility checks.
        var feasibility = JobSubmissionPreflightValidator.ValidateFreshBarFeasibility(command.Problem);
        if (!feasibility.IsSuccess)
        {
            var reason = string.Join("; ", feasibility.Errors.Select(static error => $"{error.Field}: {error.Reason}"));
            throw new InvalidOperationException($"Job submission failed fresh-bar feasibility validation: {reason}");
        }
    }

    private static bool IsLowercaseSha256Hex(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length != Sha256HexLength)
        {
            return false;
        }

        foreach (var ch in value)
        {
            var isHexDigit = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f');
            if (!isHexDigit)
            {
                return false;
            }
        }

        return true;
    }

    private static async Task<JobStatusSnapshot?> TryInsertJobAsync(
        DbConnection connection,
        DbTransaction dbTransaction,
        OptimizationJobState state,
        string encodedOwner,
        string encodedMaterial,
        string encodedProfile,
        string problemJson,
        string limitsJson,
        CancellationToken cancellationToken)
    {
        await using var sqlCommand = connection.CreateCommand();
        sqlCommand.Transaction = dbTransaction;
        sqlCommand.CommandText = InsertReturningSql;

        AddParameter(sqlCommand, "@job_id", state.JobId);
        AddParameter(sqlCommand, "@idempotency_key", state.IdempotencyKey);
        AddParameter(sqlCommand, "@request_fingerprint", state.RequestFingerprint);
        AddParameter(sqlCommand, "@trusted_owner", encodedOwner);
        AddParameter(sqlCommand, "@material", encodedMaterial);
        AddParameter(sqlCommand, "@profile", encodedProfile);
        AddParameter(sqlCommand, "@expanded_piece_count", state.ExpandedPieceCount);
        AddParameter(sqlCommand, "@schema_version", SnapshotJsonSerializer.CurrentSchemaVersion);
        AddParameter(sqlCommand, "@problem_snapshot_json", problemJson);
        AddParameter(sqlCommand, "@effective_limits_json", limitsJson);
        AddParameter(sqlCommand, "@status", state.Status.ToString());
        AddParameter(sqlCommand, "@created_at_utc", state.CreatedAtUtc);
        AddParameter(sqlCommand, "@updated_at_utc", state.UpdatedAtUtc);

        await using var reader = await sqlCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return ReadStatusSnapshot(reader, offset: 0);
    }

    private static async Task<ExistingJobIdentity?> ReadExistingByIdempotencyKeyAsync(
        DbConnection connection,
        DbTransaction dbTransaction,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        await using var sqlCommand = connection.CreateCommand();
        sqlCommand.Transaction = dbTransaction;
        sqlCommand.CommandText = SelectByIdempotencyKeySql;

        AddParameter(sqlCommand, "@idempotency_key", idempotencyKey);

        await using var reader = await sqlCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var requestFingerprint = reader.GetString(0);
        var snapshot = ReadStatusSnapshot(reader, offset: 1);
        return new ExistingJobIdentity(requestFingerprint, snapshot);
    }

    private static JobStatusSnapshot ReadStatusSnapshot(DbDataReader reader, int offset)
    {
        var jobId = reader.GetGuid(offset + 0);
        var trustedOwner = PostgresNulCodec.Decode(reader.GetString(offset + 1));
        var status = ParseStrictEnum<JobStatus>(reader.GetString(offset + 2), "status");

        var pendingKindRaw = reader.IsDBNull(offset + 3) ? null : reader.GetString(offset + 3);
        var pendingAtUtc = ReadOptionalUtc(reader, offset + 4, "pending_interruption_at_utc");
        JobInterruption? pendingInterruption = null;
        if (pendingKindRaw is not null || pendingAtUtc.HasValue)
        {
            if (pendingKindRaw is null || !pendingAtUtc.HasValue)
            {
                throw new InvalidOperationException("Persisted pending interruption columns are inconsistent.");
            }

            var pendingKind = ParseStrictEnum<JobInterruptionKind>(pendingKindRaw, "pending_interruption_kind");
            pendingInterruption = new JobInterruption(pendingKind, pendingAtUtc.Value);
        }

        var committedTerminationReason = ParseOptionalStrictEnum<JobTerminationReason>(reader, offset + 5, "committed_termination_reason");
        var rawSolverTerminationReason = ParseOptionalStrictEnum<SolverTerminationReason>(reader, offset + 6, "raw_solver_termination_reason");
        var failureReason = ParseOptionalStrictEnum<JobFailureReason>(reader, offset + 7, "failure_reason");
        var initialStartCommittedAtUtc = ReadOptionalUtc(reader, offset + 8, "initial_start_committed_at_utc");
        var attemptCount = reader.GetInt32(offset + 9);
        var hasRetainedPlan = reader.GetBoolean(offset + 10);
        var createdAtUtc = ReadRequiredUtc(reader, offset + 11, "created_at_utc");
        var updatedAtUtc = ReadRequiredUtc(reader, offset + 12, "updated_at_utc");
        var completedAtUtc = ReadOptionalUtc(reader, offset + 13, "completed_at_utc");

        return new JobStatusSnapshot(
            jobId,
            trustedOwner,
            status,
            pendingInterruption,
            committedTerminationReason,
            rawSolverTerminationReason,
            failureReason,
            initialStartCommittedAtUtc.HasValue,
            attemptCount,
            hasRetainedPlan,
            createdAtUtc,
            updatedAtUtc,
            completedAtUtc);
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static DateTime ReadRequiredUtc(DbDataReader reader, int ordinal, string columnName)
    {
        var value = reader.GetDateTime(ordinal);
        if (value.Kind != DateTimeKind.Utc)
        {
            throw new InvalidOperationException($"Database returned a non-UTC timestamp for '{columnName}'.");
        }

        return value;
    }

    private static DateTime? ReadOptionalUtc(DbDataReader reader, int ordinal, string columnName)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        return ReadRequiredUtc(reader, ordinal, columnName);
    }

    private static TEnum ParseStrictEnum<TEnum>(string value, string columnName)
        where TEnum : struct, Enum
    {
        if (Enum.TryParse<TEnum>(value, ignoreCase: false, out var parsed)
            && Enum.IsDefined(parsed)
            && string.Equals(parsed.ToString(), value, StringComparison.Ordinal))
        {
            return parsed;
        }

        throw new InvalidOperationException($"Persisted {typeof(TEnum).Name} value '{value}' in '{columnName}' is invalid.");
    }

    private static TEnum? ParseOptionalStrictEnum<TEnum>(DbDataReader reader, int ordinal, string columnName)
        where TEnum : struct, Enum
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        return ParseStrictEnum<TEnum>(reader.GetString(ordinal), columnName);
    }

    private sealed record ExistingJobIdentity(string RequestFingerprint, JobStatusSnapshot Snapshot);
}
