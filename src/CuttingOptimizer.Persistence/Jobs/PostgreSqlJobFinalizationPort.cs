using System.Data;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.Persistence.Serialization;
using Npgsql;
using NpgsqlTypes;

namespace CuttingOptimizer.Persistence.Jobs;

/// <summary>
/// PostgreSQL 18 implementation of <see cref="IJobFinalizationPort"/> using independent
/// <see cref="IsolationLevel.ReadCommitted"/> transactions, canonical table locking
/// (<c>jobs</c> → <c>job_attempts</c> → <c>job_usage_records</c> → <c>job_results</c>),
/// <see cref="CuttingPlanValidator.Validate"/> replay prior to commit, and
/// <see cref="TimeProvider"/> elapsed-wait lease-expiry rechecks before commit.
/// </summary>
public sealed class PostgreSqlJobFinalizationPort : IJobFinalizationPort
{
    private const string LockJobForTimeoutSql = """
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

    private const string RecordPendingTimeoutSql = """
        UPDATE public.jobs
        SET pending_interruption_kind = 'Timeout',
            pending_interruption_at_utc = @utcNow,
            updated_at_utc = @utcNow
        WHERE job_id = @jobId
          AND status IN ('Queued', 'Running')
          AND active_attempt_id = @attemptId
          AND fence_token = @fenceToken
          AND lease_expires_at_utc > @utcNow
          AND pending_interruption_kind IS NULL;
        """;

    private const string LockJobForFinalizationSql = """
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
               completed_at_utc,
               algorithm_name,
               algorithm_version,
               problem_snapshot_json,
               effective_limits_json
        FROM public.jobs
        WHERE job_id = @jobId
        FOR UPDATE;
        """;

    private const string LockAttemptForFinalizationSql = """
        SELECT attempt_number,
               fence_token,
               status,
               started_at_utc,
               closed_at_utc,
               algorithm_name,
               algorithm_version
        FROM public.job_attempts
        WHERE job_id = @jobId
          AND attempt_id = @attemptId
        FOR UPDATE;
        """;

    private const string UpdateJobTerminalSql = """
        UPDATE public.jobs
        SET status = @status,
            committed_termination_reason = @committedTerminationReason,
            raw_solver_termination_reason = @rawSolverTerminationReason,
            failure_reason = @failureReason,
            algorithm_name = COALESCE(@algorithmName, algorithm_name),
            algorithm_version = COALESCE(@algorithmVersion, algorithm_version),
            active_attempt_id = NULL,
            lease_expires_at_utc = NULL,
            next_attempt_at_utc = NULL,
            has_retained_plan = @hasRetainedPlan,
            updated_at_utc = @utcNow,
            completed_at_utc = @utcNow
        WHERE job_id = @jobId
          AND status IN ('Queued', 'Running')
          AND active_attempt_id = @attemptId
          AND fence_token = @fenceToken
          AND lease_expires_at_utc > @utcNow;
        """;

    private const string UpdateAttemptTerminalSql = """
        UPDATE public.job_attempts
        SET status = @status,
            closed_at_utc = @utcNow,
            execution_evidence = @executionEvidence,
            execution_duration_ticks = @executionDurationTicks,
            raw_solver_termination_reason = @rawSolverTerminationReason,
            algorithm_name = @algorithmName,
            algorithm_version = @algorithmVersion,
            failure_detail = @failureDetail
        WHERE job_id = @jobId
          AND attempt_id = @attemptId
          AND fence_token = @fenceToken
          AND closed_at_utc IS NULL
          AND status IN ('Claimed', 'Running');
        """;

    private const string UpdateUsageTerminalSql = """
        UPDATE public.job_usage_records
        SET status = @status,
            committed_termination_reason = @committedTerminationReason,
            raw_solver_termination_reason = @rawSolverTerminationReason,
            failure_reason = @failureReason,
            algorithm_name = COALESCE(@algorithmName, algorithm_name),
            algorithm_version = COALESCE(@algorithmVersion, algorithm_version),
            completed_at_utc = @utcNow,
            updated_at_utc = @utcNow
        WHERE job_id = @jobId
          AND status IN ('Queued', 'Running')
          AND completed_at_utc IS NULL
          AND committed_termination_reason IS NULL;
        """;

    private const string InsertJobResultSql = """
        INSERT INTO public.job_results (
            job_id,
            schema_version,
            committed_status,
            committed_termination_reason,
            raw_solver_termination_reason,
            algorithm_name,
            algorithm_version,
            optimality_proven,
            effective_limits_json,
            plan_snapshot_json,
            committed_at_utc
        ) VALUES (
            @jobId,
            @schemaVersion,
            @committedStatus,
            @committedTerminationReason,
            @rawSolverTerminationReason,
            @algorithmName,
            @algorithmVersion,
            FALSE,
            @effectiveLimitsJson,
            @planSnapshotJson,
            @committedAtUtc
        );
        """;

    private const string UpdateAttemptInfrastructureInterruptedSql = """
        UPDATE public.job_attempts
        SET status = 'InfrastructureInterrupted',
            closed_at_utc = @utcNow,
            execution_evidence = @executionEvidence,
            execution_duration_ticks = @executionDurationTicks,
            raw_solver_termination_reason = NULL,
            failure_detail = @failureDetail
        WHERE job_id = @jobId
          AND attempt_id = @attemptId
          AND fence_token = @fenceToken
          AND closed_at_utc IS NULL
          AND status IN ('Claimed', 'Running');
        """;

    private const string UpdateJobRetryScheduledSql = """
        UPDATE public.jobs
        SET status = 'Queued',
            active_attempt_id = NULL,
            fence_token = @nextFenceToken,
            lease_expires_at_utc = NULL,
            next_attempt_at_utc = @nextAttemptAtUtc,
            updated_at_utc = @utcNow
        WHERE job_id = @jobId
          AND status IN ('Queued', 'Running')
          AND active_attempt_id = @attemptId
          AND fence_token = @observedFenceToken
          AND lease_expires_at_utc > @utcNow
          AND pending_interruption_kind IS NULL;
        """;

    private const string UpdateUsageRetryScheduledSql = """
        UPDATE public.job_usage_records
        SET status = 'Queued',
            updated_at_utc = @utcNow
        WHERE job_id = @jobId
          AND status IN ('Queued', 'Running')
          AND completed_at_utc IS NULL
          AND committed_termination_reason IS NULL;
        """;

    private const string UpdateJobInfrastructureExhaustedSql = """
        UPDATE public.jobs
        SET status = 'Failed',
            committed_termination_reason = 'Failed',
            failure_reason = 'InfrastructureRetriesExhausted',
            active_attempt_id = NULL,
            fence_token = @nextFenceToken,
            lease_expires_at_utc = NULL,
            next_attempt_at_utc = NULL,
            has_retained_plan = FALSE,
            updated_at_utc = @utcNow,
            completed_at_utc = @utcNow
        WHERE job_id = @jobId
          AND status IN ('Queued', 'Running')
          AND active_attempt_id = @attemptId
          AND fence_token = @observedFenceToken
          AND lease_expires_at_utc > @utcNow
          AND pending_interruption_kind IS NULL;
        """;

    private const string UpdateUsageInfrastructureExhaustedSql = """
        UPDATE public.job_usage_records
        SET status = 'Failed',
            committed_termination_reason = 'Failed',
            failure_reason = 'InfrastructureRetriesExhausted',
            completed_at_utc = @utcNow,
            updated_at_utc = @utcNow
        WHERE job_id = @jobId
          AND status IN ('Queued', 'Running')
          AND completed_at_utc IS NULL
          AND committed_termination_reason IS NULL;
        """;

    private readonly NpgsqlDataSource _dataSource;
    private readonly TimeProvider _timeProvider;

    public PostgreSqlJobFinalizationPort(NpgsqlDataSource dataSource, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _dataSource = dataSource;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<InterruptionRecordResult> RecordTimeoutAsync(
        RecordTimeoutCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        RequireNonEmpty(command.JobId, nameof(command));
        RequireNonEmpty(command.AttemptId, nameof(command));
        RequireUtc(command.UtcNow, nameof(command));

        if (command.FenceToken <= 0)
        {
            return new InterruptionRecordResult(InterruptionRecordOutcome.FenceOrLeaseInvalid, null);
        }

        var entryTimestamp = _timeProvider.GetTimestamp();

        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection
            .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            .ConfigureAwait(false);

        JobRow jobRow;
        await using (var selectJobCommand = CreateCommand(connection, transaction, LockJobForTimeoutSql))
        {
            AddUuidParameter(selectJobCommand, "jobId", command.JobId);

            await using var reader = await selectJobCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return new InterruptionRecordResult(InterruptionRecordOutcome.NotFound, null);
            }

            jobRow = ReadJobRow(reader);
        }

        if (IsTerminal(jobRow.Status))
        {
            return new InterruptionRecordResult(InterruptionRecordOutcome.AlreadyTerminal, BuildSnapshot(jobRow));
        }

        // Re-evaluate elapsed time after acquiring the job row lock so waits across lease expiry are rejected.
        var effectiveUtcNow = ComputeEffectiveUtcNow(command.UtcNow, entryTimestamp);

        if (!HasLiveLeaseOwnership(jobRow.ActiveAttemptId, jobRow.FenceToken, jobRow.LeaseExpiresAtUtc, command.AttemptId, command.FenceToken, effectiveUtcNow))
        {
            return new InterruptionRecordResult(InterruptionRecordOutcome.FenceOrLeaseInvalid, BuildSnapshot(jobRow));
        }

        // First durably recorded interruption wins: never overwrite an earlier Cancellation or Timeout.
        if (jobRow.PendingInterruption is not null)
        {
            return new InterruptionRecordResult(InterruptionRecordOutcome.InterruptionRecordedPending, BuildSnapshot(jobRow));
        }

        await using (var updateCommand = CreateCommand(connection, transaction, RecordPendingTimeoutSql))
        {
            AddTimestampTzParameter(updateCommand, "utcNow", effectiveUtcNow);
            AddUuidParameter(updateCommand, "jobId", command.JobId);
            AddUuidParameter(updateCommand, "attemptId", command.AttemptId);
            AddBigIntParameter(updateCommand, "fenceToken", command.FenceToken);

            var updatedRows = await updateCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            RequireSingleRowUpdated(updatedRows, "record pending timeout");
        }

        // Re-evaluate elapsed time before COMMIT so waits during update cannot bypass lease expiry.
        var preCommitUtcNow = ComputeEffectiveUtcNow(command.UtcNow, entryTimestamp);
        if (!HasLiveLeaseOwnership(jobRow.ActiveAttemptId, jobRow.FenceToken, jobRow.LeaseExpiresAtUtc, command.AttemptId, command.FenceToken, preCommitUtcNow))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new InterruptionRecordResult(InterruptionRecordOutcome.FenceOrLeaseInvalid, BuildSnapshot(jobRow));
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        var updatedSnapshot = new JobStatusSnapshot(
            jobRow.JobId,
            jobRow.TrustedOwner,
            jobRow.Status,
            new JobInterruption(JobInterruptionKind.Timeout, effectiveUtcNow),
            CommittedTerminationReason: null,
            jobRow.RawSolverTerminationReason,
            jobRow.FailureReason,
            jobRow.InitialStartCommittedAtUtc.HasValue,
            jobRow.AttemptCount,
            jobRow.HasRetainedPlan,
            jobRow.CreatedAtUtc,
            effectiveUtcNow,
            CompletedAtUtc: null);

        return new InterruptionRecordResult(InterruptionRecordOutcome.InterruptionRecordedPending, updatedSnapshot);
    }

    public async Task<FinalizationResult> FinalizeTerminalOutcomeAsync(
        FinalizeJobCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        RequireNonEmpty(command.JobId, nameof(command));
        RequireNonEmpty(command.AttemptId, nameof(command));
        RequireUtc(command.UtcNow, nameof(command));

        if (command.RawSolverTerminationReason.HasValue && !Enum.IsDefined(command.RawSolverTerminationReason.Value))
        {
            throw new ArgumentOutOfRangeException(nameof(command), "A defined raw solver termination reason is required.");
        }

        if (command.FailureReason.HasValue && !Enum.IsDefined(command.FailureReason.Value))
        {
            throw new ArgumentOutOfRangeException(nameof(command), "A defined job failure reason is required.");
        }

        if (command.FenceToken <= 0)
        {
            return new FinalizationResult(FinalizationOutcome.FenceOrLeaseInvalid, null);
        }

        var entryTimestamp = _timeProvider.GetTimestamp();

        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection
            .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            .ConfigureAwait(false);

        JobFinalizationRow jobRow;
        await using (var selectJobCommand = CreateCommand(connection, transaction, LockJobForFinalizationSql))
        {
            AddUuidParameter(selectJobCommand, "jobId", command.JobId);

            await using var reader = await selectJobCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return new FinalizationResult(FinalizationOutcome.NotFound, null);
            }

            jobRow = ReadJobFinalizationRow(reader);
        }

        if (IsTerminal(jobRow.Base.Status))
        {
            return new FinalizationResult(FinalizationOutcome.AlreadyTerminal, BuildSnapshot(jobRow.Base));
        }

        var effectiveUtcNow = ComputeEffectiveUtcNow(command.UtcNow, entryTimestamp);
        if (!HasLiveLeaseOwnership(jobRow.Base.ActiveAttemptId, jobRow.Base.FenceToken, jobRow.Base.LeaseExpiresAtUtc, command.AttemptId, command.FenceToken, effectiveUtcNow))
        {
            return new FinalizationResult(FinalizationOutcome.FenceOrLeaseInvalid, BuildSnapshot(jobRow.Base));
        }

        AttemptRow attemptRow;
        await using (var selectAttemptCommand = CreateCommand(connection, transaction, LockAttemptForFinalizationSql))
        {
            AddUuidParameter(selectAttemptCommand, "jobId", command.JobId);
            AddUuidParameter(selectAttemptCommand, "attemptId", command.AttemptId);

            await using var reader = await selectAttemptCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return new FinalizationResult(FinalizationOutcome.FenceOrLeaseInvalid, BuildSnapshot(jobRow.Base));
            }

            attemptRow = ReadAttemptRow(reader);
        }

        // Re-evaluate elapsed time after acquiring the attempt row lock so lock waits cannot bypass lease expiry.
        effectiveUtcNow = ComputeEffectiveUtcNow(command.UtcNow, entryTimestamp);
        if (!HasLiveLeaseOwnership(jobRow.Base.ActiveAttemptId, jobRow.Base.FenceToken, jobRow.Base.LeaseExpiresAtUtc, command.AttemptId, command.FenceToken, effectiveUtcNow))
        {
            return new FinalizationResult(FinalizationOutcome.FenceOrLeaseInvalid, BuildSnapshot(jobRow.Base));
        }

        if (attemptRow.FenceToken != command.FenceToken
            || attemptRow.ClosedAtUtc.HasValue
            || attemptRow.Status is not (AttemptStatus.Claimed or AttemptStatus.Running))
        {
            return new FinalizationResult(FinalizationOutcome.FenceOrLeaseInvalid, BuildSnapshot(jobRow.Base));
        }

        if (attemptRow.AttemptNumber != jobRow.Base.AttemptCount)
        {
            throw new InvalidOperationException(
                $"Job '{command.JobId}' attempt count {jobRow.Base.AttemptCount} disagrees with active attempt number {attemptRow.AttemptNumber}.");
        }

        var hasStarted = attemptRow.StartedAtUtc.HasValue;
        if (hasStarted && !jobRow.Base.InitialStartCommittedAtUtc.HasValue)
        {
            throw new InvalidOperationException(
                $"Job '{command.JobId}' has a started attempt '{command.AttemptId}' without initial_start_committed_at_utc.");
        }

        if (!hasStarted && (command.RawSolverTerminationReason.HasValue || command.ValidatedPlan is not null))
        {
            throw new InvalidOperationException("Unstarted attempt cannot report solver termination or retain a cutting plan.");
        }

        CuttingPlan? revalidatedPlan = null;
        string? planSnapshotJson = null;
        if (command.ValidatedPlan is not null)
        {
            var problem = SnapshotJsonSerializer.DeserializeProblem(jobRow.ProblemSnapshotJson);
            revalidatedPlan = RevalidatePlan(problem, command.ValidatedPlan);

            if (revalidatedPlan.SolverTerminationReason.HasValue
                && command.RawSolverTerminationReason != revalidatedPlan.SolverTerminationReason)
            {
                throw new InvalidOperationException("Raw solver termination reason does not match the validated plan.");
            }

            planSnapshotJson = SnapshotJsonSerializer.SerializePlan(revalidatedPlan);
        }

        var outcome = ResolveTerminalOutcome(
            jobRow.Base.PendingInterruption,
            command.RawSolverTerminationReason,
            revalidatedPlan,
            command.FailureReason);

        if (!hasStarted && outcome.Status == JobStatus.Succeeded)
        {
            throw new InvalidOperationException("Unstarted attempt cannot commit a Succeeded terminal outcome.");
        }

        ValidateAlgorithmMetadataConsistency(attemptRow, revalidatedPlan, command.AlgorithmName, command.AlgorithmVersion);

        var evidence = !hasStarted
            ? SolverExecutionEvidence.NotStarted
            : (command.ExecutionDuration.HasValue || command.RawSolverTerminationReason.HasValue || revalidatedPlan is not null
                ? SolverExecutionEvidence.Executed
                : SolverExecutionEvidence.Unknown);

        ValidateEvidenceAndDuration(hasStarted, evidence, command.ExecutionDuration);

        var attemptAlgorithmName = command.AlgorithmName ?? revalidatedPlan?.AlgorithmName ?? attemptRow.AlgorithmName;
        var attemptAlgorithmVersion = command.AlgorithmVersion ?? revalidatedPlan?.AlgorithmVersion ?? attemptRow.AlgorithmVersion;

        var encodedAttemptAlgorithmName = EncodeOptional(attemptAlgorithmName);
        var encodedAttemptAlgorithmVersion = EncodeOptional(attemptAlgorithmVersion);
        var encodedFailureDetail = EncodeOptional(command.FailureDetail);
        long? durationTicks = command.ExecutionDuration?.Ticks;

        await using (var updateJobCommand = CreateCommand(connection, transaction, UpdateJobTerminalSql))
        {
            AddTextParameter(updateJobCommand, "status", outcome.Status.ToString());
            AddTextParameter(updateJobCommand, "committedTerminationReason", outcome.Reason.ToString());
            AddNullableTextParameter(updateJobCommand, "rawSolverTerminationReason", command.RawSolverTerminationReason?.ToString());
            AddNullableTextParameter(updateJobCommand, "failureReason", outcome.FailureReason?.ToString());
            AddNullableTextParameter(updateJobCommand, "algorithmName", encodedAttemptAlgorithmName);
            AddNullableTextParameter(updateJobCommand, "algorithmVersion", encodedAttemptAlgorithmVersion);
            AddBooleanParameter(updateJobCommand, "hasRetainedPlan", outcome.RetainedPlan is not null);
            AddTimestampTzParameter(updateJobCommand, "utcNow", effectiveUtcNow);
            AddUuidParameter(updateJobCommand, "jobId", command.JobId);
            AddUuidParameter(updateJobCommand, "attemptId", command.AttemptId);
            AddBigIntParameter(updateJobCommand, "fenceToken", command.FenceToken);

            var updatedJobRows = await updateJobCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            RequireSingleRowUpdated(updatedJobRows, "finalize job terminal outcome");
        }

        var attemptStatus = MapAttemptStatus(outcome.Status);
        await using (var updateAttemptCommand = CreateCommand(connection, transaction, UpdateAttemptTerminalSql))
        {
            AddTextParameter(updateAttemptCommand, "status", attemptStatus.ToString());
            AddTimestampTzParameter(updateAttemptCommand, "utcNow", effectiveUtcNow);
            AddTextParameter(updateAttemptCommand, "executionEvidence", evidence.ToString());
            AddNullableBigIntParameter(updateAttemptCommand, "executionDurationTicks", durationTicks);
            AddNullableTextParameter(updateAttemptCommand, "rawSolverTerminationReason", command.RawSolverTerminationReason?.ToString());
            AddNullableTextParameter(updateAttemptCommand, "algorithmName", encodedAttemptAlgorithmName);
            AddNullableTextParameter(updateAttemptCommand, "algorithmVersion", encodedAttemptAlgorithmVersion);
            AddNullableTextParameter(updateAttemptCommand, "failureDetail", encodedFailureDetail);
            AddUuidParameter(updateAttemptCommand, "jobId", command.JobId);
            AddUuidParameter(updateAttemptCommand, "attemptId", command.AttemptId);
            AddBigIntParameter(updateAttemptCommand, "fenceToken", command.FenceToken);

            var updatedAttemptRows = await updateAttemptCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            RequireSingleRowUpdated(updatedAttemptRows, "close attempt on terminal finalization");
        }

        if (jobRow.Base.InitialStartCommittedAtUtc.HasValue)
        {
            await using var updateUsageCommand = CreateCommand(connection, transaction, UpdateUsageTerminalSql);
            AddTextParameter(updateUsageCommand, "status", outcome.Status.ToString());
            AddTextParameter(updateUsageCommand, "committedTerminationReason", outcome.Reason.ToString());
            AddNullableTextParameter(updateUsageCommand, "rawSolverTerminationReason", command.RawSolverTerminationReason?.ToString());
            AddNullableTextParameter(updateUsageCommand, "failureReason", outcome.FailureReason?.ToString());
            AddNullableTextParameter(updateUsageCommand, "algorithmName", encodedAttemptAlgorithmName);
            AddNullableTextParameter(updateUsageCommand, "algorithmVersion", encodedAttemptAlgorithmVersion);
            AddTimestampTzParameter(updateUsageCommand, "utcNow", effectiveUtcNow);
            AddUuidParameter(updateUsageCommand, "jobId", command.JobId);

            var updatedUsageRows = await updateUsageCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            RequireSingleRowUpdated(updatedUsageRows, "finalize usage record on terminal finalization");
        }

        if (outcome.RetainedPlan is not null)
        {
            await using var insertResultCommand = CreateCommand(connection, transaction, InsertJobResultSql);
            AddUuidParameter(insertResultCommand, "jobId", command.JobId);
            AddIntParameter(insertResultCommand, "schemaVersion", SnapshotJsonSerializer.CurrentSchemaVersion);
            AddTextParameter(insertResultCommand, "committedStatus", outcome.Status.ToString());
            AddTextParameter(insertResultCommand, "committedTerminationReason", outcome.Reason.ToString());
            AddNullableTextParameter(insertResultCommand, "rawSolverTerminationReason", command.RawSolverTerminationReason?.ToString());
            AddTextParameter(insertResultCommand, "algorithmName", PostgresNulCodec.Encode(outcome.RetainedPlan.AlgorithmName));
            AddTextParameter(insertResultCommand, "algorithmVersion", PostgresNulCodec.Encode(outcome.RetainedPlan.AlgorithmVersion));
            AddJsonbParameter(insertResultCommand, "effectiveLimitsJson", jobRow.EffectiveLimitsJson);
            AddJsonbParameter(insertResultCommand, "planSnapshotJson", planSnapshotJson!);
            AddTimestampTzParameter(insertResultCommand, "committedAtUtc", effectiveUtcNow);

            await insertResultCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Re-evaluate elapsed time after all writes so lock waits on attempts/usage/results cannot commit past lease expiry.
        var preCommitUtcNow = ComputeEffectiveUtcNow(command.UtcNow, entryTimestamp);
        if (!HasLiveLeaseOwnership(jobRow.Base.ActiveAttemptId, jobRow.Base.FenceToken, jobRow.Base.LeaseExpiresAtUtc, command.AttemptId, command.FenceToken, preCommitUtcNow))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new FinalizationResult(FinalizationOutcome.FenceOrLeaseInvalid, BuildSnapshot(jobRow.Base));
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        var finalizedSnapshot = new JobStatusSnapshot(
            jobRow.Base.JobId,
            jobRow.Base.TrustedOwner,
            outcome.Status,
            jobRow.Base.PendingInterruption,
            outcome.Reason,
            command.RawSolverTerminationReason,
            outcome.FailureReason,
            jobRow.Base.InitialStartCommittedAtUtc.HasValue,
            jobRow.Base.AttemptCount,
            outcome.RetainedPlan is not null,
            jobRow.Base.CreatedAtUtc,
            effectiveUtcNow,
            effectiveUtcNow);

        return new FinalizationResult(FinalizationOutcome.Finalized, finalizedSnapshot);
    }

    public async Task<InfrastructureInterruptionResult> RecordInfrastructureInterruptionAsync(
        InfrastructureInterruptionCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        RequireNonEmpty(command.JobId, nameof(command));
        RequireNonEmpty(command.AttemptId, nameof(command));
        RequireUtc(command.UtcNow, nameof(command));

        if (!Enum.IsDefined(command.ExecutionEvidence))
        {
            throw new ArgumentOutOfRangeException(nameof(command), "A defined solver execution evidence value is required.");
        }

        if (command.FenceToken <= 0)
        {
            return new InfrastructureInterruptionResult(InfrastructureInterruptionOutcome.FenceOrLeaseInvalid, null, null);
        }

        var entryTimestamp = _timeProvider.GetTimestamp();

        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection
            .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            .ConfigureAwait(false);

        JobRow jobRow;
        await using (var selectJobCommand = CreateCommand(connection, transaction, LockJobForTimeoutSql))
        {
            AddUuidParameter(selectJobCommand, "jobId", command.JobId);

            await using var reader = await selectJobCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return new InfrastructureInterruptionResult(InfrastructureInterruptionOutcome.NotFound, null, null);
            }

            jobRow = ReadJobRow(reader);
        }

        if (IsTerminal(jobRow.Status))
        {
            return new InfrastructureInterruptionResult(InfrastructureInterruptionOutcome.AlreadyTerminal, null, BuildSnapshot(jobRow));
        }

        var effectiveUtcNow = ComputeEffectiveUtcNow(command.UtcNow, entryTimestamp);
        if (!HasLiveLeaseOwnership(jobRow.ActiveAttemptId, jobRow.FenceToken, jobRow.LeaseExpiresAtUtc, command.AttemptId, command.FenceToken, effectiveUtcNow))
        {
            return new InfrastructureInterruptionResult(InfrastructureInterruptionOutcome.FenceOrLeaseInvalid, null, BuildSnapshot(jobRow));
        }

        if (jobRow.PendingInterruption is not null)
        {
            return new InfrastructureInterruptionResult(
                InfrastructureInterruptionOutcome.BlockedByPendingInterruption,
                null,
                BuildSnapshot(jobRow));
        }

        AttemptRow attemptRow;
        await using (var selectAttemptCommand = CreateCommand(connection, transaction, LockAttemptForFinalizationSql))
        {
            AddUuidParameter(selectAttemptCommand, "jobId", command.JobId);
            AddUuidParameter(selectAttemptCommand, "attemptId", command.AttemptId);

            await using var reader = await selectAttemptCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return new InfrastructureInterruptionResult(InfrastructureInterruptionOutcome.FenceOrLeaseInvalid, null, BuildSnapshot(jobRow));
            }

            attemptRow = ReadAttemptRow(reader);
        }

        // Re-evaluate elapsed time after acquiring the attempt row lock so lock waits cannot bypass lease expiry.
        effectiveUtcNow = ComputeEffectiveUtcNow(command.UtcNow, entryTimestamp);
        if (!HasLiveLeaseOwnership(jobRow.ActiveAttemptId, jobRow.FenceToken, jobRow.LeaseExpiresAtUtc, command.AttemptId, command.FenceToken, effectiveUtcNow))
        {
            return new InfrastructureInterruptionResult(InfrastructureInterruptionOutcome.FenceOrLeaseInvalid, null, BuildSnapshot(jobRow));
        }

        if (attemptRow.FenceToken != command.FenceToken
            || attemptRow.ClosedAtUtc.HasValue
            || attemptRow.Status is not (AttemptStatus.Claimed or AttemptStatus.Running))
        {
            return new InfrastructureInterruptionResult(InfrastructureInterruptionOutcome.FenceOrLeaseInvalid, null, BuildSnapshot(jobRow));
        }

        if (attemptRow.AttemptNumber != jobRow.AttemptCount)
        {
            throw new InvalidOperationException(
                $"Job '{command.JobId}' attempt count {jobRow.AttemptCount} disagrees with active attempt number {attemptRow.AttemptNumber}.");
        }

        var hasStarted = attemptRow.StartedAtUtc.HasValue;
        if (hasStarted && !jobRow.InitialStartCommittedAtUtc.HasValue)
        {
            throw new InvalidOperationException(
                $"Job '{command.JobId}' has a started attempt '{command.AttemptId}' without initial_start_committed_at_utc.");
        }

        ValidateEvidenceAndDuration(hasStarted, command.ExecutionEvidence, command.ExecutionDuration);

        var encodedFailureDetail = EncodeOptional(command.FailureDetail);
        long? durationTicks = command.ExecutionDuration?.Ticks;

        await using (var updateAttemptCommand = CreateCommand(connection, transaction, UpdateAttemptInfrastructureInterruptedSql))
        {
            AddTimestampTzParameter(updateAttemptCommand, "utcNow", effectiveUtcNow);
            AddTextParameter(updateAttemptCommand, "executionEvidence", command.ExecutionEvidence.ToString());
            AddNullableBigIntParameter(updateAttemptCommand, "executionDurationTicks", durationTicks);
            AddNullableTextParameter(updateAttemptCommand, "failureDetail", encodedFailureDetail);
            AddUuidParameter(updateAttemptCommand, "jobId", command.JobId);
            AddUuidParameter(updateAttemptCommand, "attemptId", command.AttemptId);
            AddBigIntParameter(updateAttemptCommand, "fenceToken", command.FenceToken);

            var updatedAttemptRows = await updateAttemptCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            RequireSingleRowUpdated(updatedAttemptRows, "close attempt on infrastructure interruption");
        }

        var nextFenceToken = checked(jobRow.FenceToken + 1);
        var retryDelay = JobExecutionPolicy.GetRetryDelay(jobRow.AttemptCount);

        if (retryDelay.HasValue)
        {
            var nextAttemptAtUtc = effectiveUtcNow.Add(retryDelay.Value);

            await using (var updateJobCommand = CreateCommand(connection, transaction, UpdateJobRetryScheduledSql))
            {
                AddBigIntParameter(updateJobCommand, "nextFenceToken", nextFenceToken);
                AddTimestampTzParameter(updateJobCommand, "nextAttemptAtUtc", nextAttemptAtUtc);
                AddTimestampTzParameter(updateJobCommand, "utcNow", effectiveUtcNow);
                AddUuidParameter(updateJobCommand, "jobId", command.JobId);
                AddUuidParameter(updateJobCommand, "attemptId", command.AttemptId);
                AddBigIntParameter(updateJobCommand, "observedFenceToken", command.FenceToken);

                var updatedJobRows = await updateJobCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                RequireSingleRowUpdated(updatedJobRows, "schedule retry after infrastructure interruption");
            }

            // D3: align eligible usage record status with Queued retry state (matches PostgreSqlJobExecutionLeasePort & PostgreSqlJobQueryPort).
            if (jobRow.InitialStartCommittedAtUtc.HasValue)
            {
                await using var updateUsageCommand = CreateCommand(connection, transaction, UpdateUsageRetryScheduledSql);
                AddTimestampTzParameter(updateUsageCommand, "utcNow", effectiveUtcNow);
                AddUuidParameter(updateUsageCommand, "jobId", command.JobId);

                var updatedUsageRows = await updateUsageCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                RequireSingleRowUpdated(updatedUsageRows, "align usage record to Queued on retry scheduling");
            }

            var preCommitRetryUtcNow = ComputeEffectiveUtcNow(command.UtcNow, entryTimestamp);
            if (!HasLiveLeaseOwnership(jobRow.ActiveAttemptId, jobRow.FenceToken, jobRow.LeaseExpiresAtUtc, command.AttemptId, command.FenceToken, preCommitRetryUtcNow))
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new InfrastructureInterruptionResult(InfrastructureInterruptionOutcome.FenceOrLeaseInvalid, null, BuildSnapshot(jobRow));
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            var retrySnapshot = new JobStatusSnapshot(
                jobRow.JobId,
                jobRow.TrustedOwner,
                JobStatus.Queued,
                PendingInterruption: null,
                CommittedTerminationReason: null,
                jobRow.RawSolverTerminationReason,
                FailureReason: null,
                jobRow.InitialStartCommittedAtUtc.HasValue,
                jobRow.AttemptCount,
                HasRetainedPlan: false,
                jobRow.CreatedAtUtc,
                effectiveUtcNow,
                CompletedAtUtc: null);

            return new InfrastructureInterruptionResult(InfrastructureInterruptionOutcome.RetryScheduled, nextAttemptAtUtc, retrySnapshot);
        }

        await using (var exhaustJobCommand = CreateCommand(connection, transaction, UpdateJobInfrastructureExhaustedSql))
        {
            AddBigIntParameter(exhaustJobCommand, "nextFenceToken", nextFenceToken);
            AddTimestampTzParameter(exhaustJobCommand, "utcNow", effectiveUtcNow);
            AddUuidParameter(exhaustJobCommand, "jobId", command.JobId);
            AddUuidParameter(exhaustJobCommand, "attemptId", command.AttemptId);
            AddBigIntParameter(exhaustJobCommand, "observedFenceToken", command.FenceToken);

            var updatedJobRows = await exhaustJobCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            RequireSingleRowUpdated(updatedJobRows, "exhaust retries and fail job");
        }

        if (jobRow.InitialStartCommittedAtUtc.HasValue)
        {
            await using var exhaustUsageCommand = CreateCommand(connection, transaction, UpdateUsageInfrastructureExhaustedSql);
            AddTimestampTzParameter(exhaustUsageCommand, "utcNow", effectiveUtcNow);
            AddUuidParameter(exhaustUsageCommand, "jobId", command.JobId);

            var updatedUsageRows = await exhaustUsageCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            RequireSingleRowUpdated(updatedUsageRows, "finalize usage record on retry exhaustion");
        }

        var preCommitExhaustUtcNow = ComputeEffectiveUtcNow(command.UtcNow, entryTimestamp);
        if (!HasLiveLeaseOwnership(jobRow.ActiveAttemptId, jobRow.FenceToken, jobRow.LeaseExpiresAtUtc, command.AttemptId, command.FenceToken, preCommitExhaustUtcNow))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new InfrastructureInterruptionResult(InfrastructureInterruptionOutcome.FenceOrLeaseInvalid, null, BuildSnapshot(jobRow));
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        var exhaustedSnapshot = new JobStatusSnapshot(
            jobRow.JobId,
            jobRow.TrustedOwner,
            JobStatus.Failed,
            PendingInterruption: null,
            JobTerminationReason.Failed,
            jobRow.RawSolverTerminationReason,
            JobFailureReason.InfrastructureRetriesExhausted,
            jobRow.InitialStartCommittedAtUtc.HasValue,
            jobRow.AttemptCount,
            HasRetainedPlan: false,
            jobRow.CreatedAtUtc,
            effectiveUtcNow,
            effectiveUtcNow);

        return new InfrastructureInterruptionResult(InfrastructureInterruptionOutcome.ExhaustedAndFailed, null, exhaustedSnapshot);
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

    private static CuttingPlan RevalidatePlan(CuttingProblem problem, CuttingPlan plan)
    {
        if (!PlanMatchesProblem(plan, problem))
        {
            throw new InvalidOperationException("Validated plan does not match the accepted problem snapshot.");
        }

        if (plan.Bars is null)
        {
            throw new InvalidOperationException("Validated plan bars collection is required.");
        }

        var candidateBars = new List<CandidateBar>(plan.Bars.Count);
        for (var i = 0; i < plan.Bars.Count; i++)
        {
            var bar = plan.Bars[i] ?? throw new InvalidOperationException($"Validated plan bar[{i}] must not be null.");
            if (bar.BarIndex != i)
            {
                throw new InvalidOperationException($"Validated plan bar[{i}] has mismatched bar index {bar.BarIndex}.");
            }

            if (bar.Placements is null)
            {
                throw new InvalidOperationException($"Validated plan bar[{i}] placements collection is required.");
            }

            var placements = new List<CandidatePlacement>(bar.Placements.Count);
            for (var j = 0; j < bar.Placements.Count; j++)
            {
                var placement = bar.Placements[j]
                    ?? throw new InvalidOperationException($"Validated plan bar[{i}].placements[{j}] must not be null.");
                placements.Add(new CandidatePlacement(placement.LineId, placement.InstanceIndex, placement.Length));
            }

            candidateBars.Add(new CandidateBar(placements));
        }

        var candidate = new CuttingPlanCandidate(
            plan.Material,
            plan.Profile,
            plan.Settings,
            candidateBars,
            plan.AlgorithmName,
            plan.AlgorithmVersion,
            plan.SolverTerminationReason,
            isComplete: true,
            optimalityProven: plan.OptimalityProven,
            claimedTotals: plan.Totals);

        var validation = CuttingPlanValidator.Validate(problem, candidate);
        if (!validation.IsSuccess || validation.Value is null)
        {
            var reason = string.Join("; ", validation.Errors.Select(static error => $"{error.Field}: {error.Reason}"));
            throw new InvalidOperationException($"Cutting plan failed domain re-validation before terminal commit: {reason}");
        }

        return validation.Value;
    }

    private static TerminalOutcomeResolution ResolveTerminalOutcome(
        JobInterruption? pendingInterruption,
        SolverTerminationReason? rawReason,
        CuttingPlan? revalidatedPlan,
        JobFailureReason? explicitFailureReason)
    {
        if (pendingInterruption is not null)
        {
            var isCancel = pendingInterruption.Kind == JobInterruptionKind.Cancellation;
            return new TerminalOutcomeResolution(
                isCancel ? JobStatus.Cancelled : JobStatus.TimedOut,
                isCancel ? JobTerminationReason.Cancelled : JobTerminationReason.TimedOut,
                FailureReason: null,
                revalidatedPlan);
        }

        if (explicitFailureReason.HasValue)
        {
            if (revalidatedPlan is not null)
            {
                throw new InvalidOperationException("A failed terminal outcome cannot retain a cutting plan.");
            }

            return new TerminalOutcomeResolution(
                JobStatus.Failed,
                JobTerminationReason.Failed,
                explicitFailureReason.Value,
                RetainedPlan: null);
        }

        return rawReason switch
        {
            SolverTerminationReason.Completed when revalidatedPlan is null =>
                throw new InvalidOperationException("Completed execution requires a validated cutting plan."),
            SolverTerminationReason.Completed =>
                new TerminalOutcomeResolution(JobStatus.Succeeded, JobTerminationReason.Completed, null, revalidatedPlan),
            SolverTerminationReason.WorkBudgetExhausted when revalidatedPlan is not null =>
                new TerminalOutcomeResolution(JobStatus.Succeeded, JobTerminationReason.WorkBudgetExhausted, null, revalidatedPlan),
            SolverTerminationReason.WorkBudgetExhausted =>
                new TerminalOutcomeResolution(JobStatus.Failed, JobTerminationReason.WorkBudgetExhausted, JobFailureReason.WorkBudgetExhaustedWithoutPlan, null),
            SolverTerminationReason.Cancelled =>
                new TerminalOutcomeResolution(JobStatus.Cancelled, JobTerminationReason.Cancelled, null, revalidatedPlan),
            SolverTerminationReason.TimedOut =>
                new TerminalOutcomeResolution(JobStatus.TimedOut, JobTerminationReason.TimedOut, null, revalidatedPlan),
            _ when revalidatedPlan is not null =>
                throw new InvalidOperationException("A failed terminal outcome cannot retain a cutting plan."),
            _ =>
                new TerminalOutcomeResolution(JobStatus.Failed, JobTerminationReason.Failed, JobFailureReason.SolverFailed, null)
        };
    }

    private static void ValidateAlgorithmMetadataConsistency(
        AttemptRow attempt,
        CuttingPlan? validatedPlan,
        string? algorithmName,
        string? algorithmVersion)
    {
        if (validatedPlan is not null)
        {
            if ((algorithmName is not null && !string.Equals(algorithmName, validatedPlan.AlgorithmName, StringComparison.Ordinal))
                || (algorithmVersion is not null && !string.Equals(algorithmVersion, validatedPlan.AlgorithmVersion, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException("Supplied algorithm metadata does not match the validated plan.");
            }

            if (attempt.StartedAtUtc.HasValue
                && ((attempt.AlgorithmName is not null && !string.Equals(attempt.AlgorithmName, validatedPlan.AlgorithmName, StringComparison.Ordinal))
                    || (attempt.AlgorithmVersion is not null && !string.Equals(attempt.AlgorithmVersion, validatedPlan.AlgorithmVersion, StringComparison.Ordinal))))
            {
                throw new InvalidOperationException("Started attempt algorithm metadata does not match the validated plan.");
            }
        }
        else if (attempt.StartedAtUtc.HasValue)
        {
            if ((algorithmName is not null && attempt.AlgorithmName is not null && !string.Equals(algorithmName, attempt.AlgorithmName, StringComparison.Ordinal))
                || (algorithmVersion is not null && attempt.AlgorithmVersion is not null && !string.Equals(algorithmVersion, attempt.AlgorithmVersion, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException("Supplied algorithm metadata conflicts with the started attempt.");
            }
        }
    }

    private static void ValidateEvidenceAndDuration(bool hasStarted, SolverExecutionEvidence evidence, TimeSpan? executionDuration)
    {
        if (!hasStarted && evidence != SolverExecutionEvidence.NotStarted)
        {
            throw new InvalidOperationException("Unstarted attempt can only be closed with NotStarted evidence.");
        }

        if (hasStarted && evidence == SolverExecutionEvidence.NotStarted)
        {
            throw new InvalidOperationException("Started attempt cannot be downgraded to NotStarted evidence.");
        }

        if (evidence != SolverExecutionEvidence.Executed && executionDuration.HasValue)
        {
            throw new InvalidOperationException("Execution duration is permitted only when execution is confirmed.");
        }

        if (executionDuration.HasValue && executionDuration.Value < TimeSpan.Zero)
        {
            throw new InvalidOperationException("Execution duration must be nonnegative.");
        }
    }

    private static bool PlanMatchesProblem(CuttingPlan plan, CuttingProblem problem)
    {
        if (!string.Equals(plan.Material, problem.Material, StringComparison.Ordinal)
            || !string.Equals(plan.Profile, problem.Profile, StringComparison.Ordinal)
            || !SettingsEqual(plan.Settings, problem.Settings)
            || plan.Pieces.Count != problem.Pieces.Count)
        {
            return false;
        }

        for (var i = 0; i < problem.Pieces.Count; i++)
        {
            var left = plan.Pieces[i];
            var right = problem.Pieces[i];
            if (!string.Equals(left.LineId, right.LineId, StringComparison.Ordinal)
                || left.Length.InternalValue != right.Length.InternalValue
                || left.Quantity != right.Quantity)
            {
                return false;
            }
        }

        return true;
    }

    private static bool SettingsEqual(CuttingSettings a, CuttingSettings b)
    {
        return Equals(a.Unit, b.Unit)
            && a.StockLength.InternalValue == b.StockLength.InternalValue
            && a.BladeWidth.InternalValue == b.BladeWidth.InternalValue
            && a.KerfAccountingMode == b.KerfAccountingMode
            && a.MinimumReusableLength.InternalValue == b.MinimumReusableLength.InternalValue
            && a.StartTrim.InternalValue == b.StartTrim.InternalValue
            && a.EndTrim.InternalValue == b.EndTrim.InternalValue
            && a.BoundaryPolicy == b.BoundaryPolicy
            && a.Objective == b.Objective;
    }

    private static AttemptStatus MapAttemptStatus(JobStatus status)
    {
        return status switch
        {
            JobStatus.Succeeded => AttemptStatus.Succeeded,
            JobStatus.Cancelled => AttemptStatus.Cancelled,
            JobStatus.TimedOut => AttemptStatus.TimedOut,
            _ => AttemptStatus.Failed
        };
    }

    private static JobRow ReadJobRow(NpgsqlDataReader reader)
    {
        return new JobRow(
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

    private static JobFinalizationRow ReadJobFinalizationRow(NpgsqlDataReader reader)
    {
        var baseRow = ReadJobRow(reader);
        return new JobFinalizationRow(
            baseRow,
            DecodeNullable(reader, 17),
            DecodeNullable(reader, 18),
            reader.GetString(19),
            reader.GetString(20));
    }

    private static AttemptRow ReadAttemptRow(NpgsqlDataReader reader)
    {
        return new AttemptRow(
            reader.GetInt32(0),
            reader.GetInt64(1),
            ParseStrictEnum<AttemptStatus>(reader.GetString(2), "job_attempts.status"),
            ReadNullableUtcDateTime(reader, 3),
            ReadNullableUtcDateTime(reader, 4),
            DecodeNullable(reader, 5),
            DecodeNullable(reader, 6));
    }

    private static JobStatusSnapshot BuildSnapshot(JobRow row)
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

    private static string? EncodeOptional(string? value)
    {
        return value is null ? null : PostgresNulCodec.Encode(value);
    }

    private static string? DecodeNullable(NpgsqlDataReader reader, int ordinal)
    {
        return reader.IsDBNull(ordinal) ? null : PostgresNulCodec.Decode(reader.GetString(ordinal));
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

    private static void AddNullableBigIntParameter(NpgsqlCommand command, string name, long? value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Bigint)
        {
            Value = value.HasValue ? value.Value : DBNull.Value
        });
    }

    private static void AddIntParameter(NpgsqlCommand command, string name, int value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Integer) { Value = value });
    }

    private static void AddBooleanParameter(NpgsqlCommand command, string name, bool value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Boolean) { Value = value });
    }

    private static void AddTextParameter(NpgsqlCommand command, string name, string value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = value });
    }

    private static void AddNullableTextParameter(NpgsqlCommand command, string name, string? value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Text)
        {
            Value = value is null ? DBNull.Value : value
        });
    }

    private static void AddJsonbParameter(NpgsqlCommand command, string name, string value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Jsonb) { Value = value });
    }

    private static void AddTimestampTzParameter(NpgsqlCommand command, string name, DateTime value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = value });
    }

    private sealed record JobRow(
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

    private sealed record JobFinalizationRow(
        JobRow Base,
        string? AlgorithmName,
        string? AlgorithmVersion,
        string ProblemSnapshotJson,
        string EffectiveLimitsJson);

    private sealed record AttemptRow(
        int AttemptNumber,
        long FenceToken,
        AttemptStatus Status,
        DateTime? StartedAtUtc,
        DateTime? ClosedAtUtc,
        string? AlgorithmName,
        string? AlgorithmVersion);

    private sealed record TerminalOutcomeResolution(
        JobStatus Status,
        JobTerminationReason Reason,
        JobFailureReason? FailureReason,
        CuttingPlan? RetainedPlan);
}
