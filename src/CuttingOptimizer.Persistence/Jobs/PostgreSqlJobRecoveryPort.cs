using System.Data;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Persistence.Serialization;
using Npgsql;
using NpgsqlTypes;

namespace CuttingOptimizer.Persistence.Jobs;

/// <summary>
/// PostgreSQL 18 implementation of <see cref="IJobRecoveryPort"/> using independent
/// <see cref="IsolationLevel.ReadCommitted"/> transactions, canonical row-lock ordering
/// (<c>jobs</c> → <c>job_attempts</c> → <c>job_usage_records</c>), strict fencing CAS,
/// and <see cref="TimeProvider"/> elapsed-wait rechecks after every lock wait.
/// </summary>
public sealed class PostgreSqlJobRecoveryPort : IJobRecoveryPort
{
    private const string LeaseFreeClosureDetail = "Closed without live lease due to recorded interruption.";
    private const string ExpiredBeforeStartDetail = "Attempt lease expired before computation start committed.";
    private const string ExpiredAfterStartDetail = "Attempt lease expired after computation start committed; execution duration is unknown.";

    private const string FindCandidatesPageSql = """
        SELECT job_id,
               status,
               pending_interruption_kind,
               pending_interruption_at_utc,
               active_attempt_id,
               lease_expires_at_utc,
               ordering_timestamp_utc
        FROM (
            (
                SELECT job_id,
                       status,
                       pending_interruption_kind,
                       pending_interruption_at_utc,
                       active_attempt_id,
                       lease_expires_at_utc,
                       lease_expires_at_utc AS ordering_timestamp_utc
                FROM public.jobs
                WHERE active_attempt_id IS NOT NULL
                  AND status IN ('Queued', 'Running')
                  AND lease_expires_at_utc <= @utcNow
                ORDER BY lease_expires_at_utc ASC, job_id ASC
                LIMIT @maxCount
            )
            UNION ALL
            (
                SELECT job_id,
                       status,
                       pending_interruption_kind,
                       pending_interruption_at_utc,
                       active_attempt_id,
                       lease_expires_at_utc,
                       updated_at_utc AS ordering_timestamp_utc
                FROM public.jobs
                WHERE pending_interruption_kind IS NOT NULL
                  AND status IN ('Queued', 'Running')
                  AND active_attempt_id IS NULL
                ORDER BY updated_at_utc ASC, job_id ASC
                LIMIT @maxCount
            )
        ) AS recovery_candidates
        ORDER BY ordering_timestamp_utc ASC, job_id ASC
        LIMIT @maxCount;
        """;

    private const string FindCandidatesPageAfterCursorSql = """
        SELECT job_id,
               status,
               pending_interruption_kind,
               pending_interruption_at_utc,
               active_attempt_id,
               lease_expires_at_utc,
               ordering_timestamp_utc
        FROM (
            (
                SELECT job_id,
                       status,
                       pending_interruption_kind,
                       pending_interruption_at_utc,
                       active_attempt_id,
                       lease_expires_at_utc,
                       lease_expires_at_utc AS ordering_timestamp_utc
                FROM public.jobs
                WHERE active_attempt_id IS NOT NULL
                  AND status IN ('Queued', 'Running')
                  AND lease_expires_at_utc <= @utcNow
                  AND (lease_expires_at_utc, job_id) > (@afterOrderingTimestampUtc, @afterJobId)
                ORDER BY lease_expires_at_utc ASC, job_id ASC
                LIMIT @maxCount
            )
            UNION ALL
            (
                SELECT job_id,
                       status,
                       pending_interruption_kind,
                       pending_interruption_at_utc,
                       active_attempt_id,
                       lease_expires_at_utc,
                       updated_at_utc AS ordering_timestamp_utc
                FROM public.jobs
                WHERE pending_interruption_kind IS NOT NULL
                  AND status IN ('Queued', 'Running')
                  AND active_attempt_id IS NULL
                  AND (updated_at_utc, job_id) > (@afterOrderingTimestampUtc, @afterJobId)
                ORDER BY updated_at_utc ASC, job_id ASC
                LIMIT @maxCount
            )
        ) AS recovery_candidates
        ORDER BY ordering_timestamp_utc ASC, job_id ASC
        LIMIT @maxCount;
        """;

    private const string LockJobForRecoverySql = """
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

    private const string LockOpenAttemptsSql = """
        SELECT attempt_id,
               attempt_number,
               fence_token,
               started_at_utc,
               closed_at_utc
        FROM public.job_attempts
        WHERE job_id = @jobId
          AND closed_at_utc IS NULL
        FOR UPDATE;
        """;

    private const string CloseAttemptInterruptionSql = """
        UPDATE public.job_attempts
        SET status = @status,
            closed_at_utc = @utcNow,
            execution_evidence = @executionEvidence,
            execution_duration_ticks = NULL,
            raw_solver_termination_reason = NULL,
            failure_detail = @failureDetail
        WHERE job_id = @jobId
          AND attempt_id = @attemptId
          AND fence_token = @observedFenceToken
          AND closed_at_utc IS NULL
          AND status IN ('Claimed', 'Running');
        """;

    private const string FinalizeJobInterruptionSql = """
        UPDATE public.jobs
        SET status = @status,
            committed_termination_reason = @committedTerminationReason,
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
          AND pending_interruption_kind = @pendingKind
          AND fence_token = @observedFenceToken
          AND (active_attempt_id IS NULL OR lease_expires_at_utc <= @utcNow);
        """;

    private const string FinalizeUsageInterruptionSql = """
        UPDATE public.job_usage_records
        SET status = @status,
            committed_termination_reason = @committedTerminationReason,
            failure_reason = NULL,
            completed_at_utc = @utcNow,
            updated_at_utc = @utcNow
        WHERE job_id = @jobId
          AND status IN ('Queued', 'Running')
          AND completed_at_utc IS NULL
          AND committed_termination_reason IS NULL;
        """;

    private const string CloseAttemptInfrastructureInterruptedSql = """
        UPDATE public.job_attempts
        SET status = 'InfrastructureInterrupted',
            closed_at_utc = @utcNow,
            execution_evidence = @executionEvidence,
            execution_duration_ticks = NULL,
            raw_solver_termination_reason = NULL,
            failure_detail = @failureDetail
        WHERE job_id = @jobId
          AND attempt_id = @attemptId
          AND fence_token = @observedFenceToken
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
          AND lease_expires_at_utc <= @utcNow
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
          AND lease_expires_at_utc <= @utcNow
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

    public PostgreSqlJobRecoveryPort(NpgsqlDataSource dataSource, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _dataSource = dataSource;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<IReadOnlyList<RecoveryCandidate>> FindJobsRequiringRecoveryAsync(
        DateTime utcNow,
        int maxCount,
        CancellationToken cancellationToken = default)
    {
        var page = await FindJobsRequiringRecoveryPageAsync(utcNow, maxCount, afterCursor: null, cancellationToken)
            .ConfigureAwait(false);
        return page.Candidates;
    }

    public async Task<RecoveryCandidatePage> FindJobsRequiringRecoveryPageAsync(
        DateTime utcNow,
        int maxCount,
        JobRecoveryCursor? afterCursor,
        CancellationToken cancellationToken = default)
    {
        RequireUtc(utcNow, nameof(utcNow));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);

        if (afterCursor is not null)
        {
            RequireUtc(afterCursor.OrderingTimestampUtc, nameof(afterCursor));
            RequireNonEmpty(afterCursor.JobId, nameof(afterCursor));
        }

        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = afterCursor is null ? FindCandidatesPageSql : FindCandidatesPageAfterCursorSql;
        AddTimestampTzParameter(command, "utcNow", utcNow);
        AddIntParameter(command, "maxCount", maxCount);

        if (afterCursor is not null)
        {
            AddTimestampTzParameter(command, "afterOrderingTimestampUtc", afterCursor.OrderingTimestampUtc);
            AddUuidParameter(command, "afterJobId", afterCursor.JobId);
        }

        var candidates = new List<RecoveryCandidate>();
        DateTime lastOrderingTimestampUtc = default;
        var lastJobId = Guid.Empty;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var jobId = reader.GetGuid(0);
            lastOrderingTimestampUtc = ReadRequiredUtcDateTime(reader, 6);
            lastJobId = jobId;

            candidates.Add(new RecoveryCandidate(
                jobId,
                ParseStrictEnum<JobStatus>(reader.GetString(1), "jobs.status"),
                ReadPendingInterruption(reader, 2, 3),
                ReadNullableGuid(reader, 4),
                ReadNullableUtcDateTime(reader, 5)));
        }

        var nextCursor = candidates.Count == maxCount
            ? new JobRecoveryCursor(lastOrderingTimestampUtc, lastJobId)
            : null;

        return new RecoveryCandidatePage(Array.AsReadOnly(candidates.ToArray()), nextCursor);
    }

    public async Task<LeaseFreeFinalizationResult> TryFinalizeLeaseFreeInterruptionAsync(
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

        JobRecoveryRow jobRow;
        await using (var selectJobCommand = CreateCommand(connection, transaction, LockJobForRecoverySql))
        {
            AddUuidParameter(selectJobCommand, "jobId", jobId);

            await using var reader = await selectJobCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return new LeaseFreeFinalizationResult(LeaseFreeFinalizationOutcome.NotFound, null);
            }

            jobRow = ReadJobRecoveryRow(reader);
        }

        if (IsTerminal(jobRow.Status))
        {
            return new LeaseFreeFinalizationResult(LeaseFreeFinalizationOutcome.AlreadyTerminal, BuildSnapshot(jobRow));
        }

        if (jobRow.PendingInterruption is null)
        {
            return new LeaseFreeFinalizationResult(LeaseFreeFinalizationOutcome.NoPendingInterruption, BuildSnapshot(jobRow));
        }

        var effectiveUtcNow = ComputeEffectiveUtcNow(utcNow, entryTimestamp);
        if (HasLiveLease(jobRow.ActiveAttemptId, jobRow.LeaseExpiresAtUtc, effectiveUtcNow))
        {
            return new LeaseFreeFinalizationResult(LeaseFreeFinalizationOutcome.LiveLeaseStillActive, BuildSnapshot(jobRow));
        }

        var finalizedSnapshot = await FinalizePendingInterruptionCoreAsync(
            connection,
            transaction,
            jobRow,
            utcNow,
            entryTimestamp,
            cancellationToken).ConfigureAwait(false);

        if (finalizedSnapshot is null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new LeaseFreeFinalizationResult(LeaseFreeFinalizationOutcome.LiveLeaseStillActive, BuildSnapshot(jobRow));
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        return new LeaseFreeFinalizationResult(LeaseFreeFinalizationOutcome.Finalized, finalizedSnapshot);
    }

    public async Task<ExpiredLeaseReconciliationResult> ReconcileExpiredLeaseAsync(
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

        JobRecoveryRow jobRow;
        await using (var selectJobCommand = CreateCommand(connection, transaction, LockJobForRecoverySql))
        {
            AddUuidParameter(selectJobCommand, "jobId", jobId);

            await using var reader = await selectJobCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return new ExpiredLeaseReconciliationResult(ExpiredLeaseReconciliationOutcome.NotFound, null, null);
            }

            jobRow = ReadJobRecoveryRow(reader);
        }

        if (IsTerminal(jobRow.Status))
        {
            return new ExpiredLeaseReconciliationResult(ExpiredLeaseReconciliationOutcome.AlreadyTerminal, null, BuildSnapshot(jobRow));
        }

        if (!jobRow.ActiveAttemptId.HasValue)
        {
            return new ExpiredLeaseReconciliationResult(ExpiredLeaseReconciliationOutcome.NoActiveAttempt, null, BuildSnapshot(jobRow));
        }

        var effectiveUtcNow = ComputeEffectiveUtcNow(utcNow, entryTimestamp);
        if (HasLiveLease(jobRow.ActiveAttemptId, jobRow.LeaseExpiresAtUtc, effectiveUtcNow))
        {
            return new ExpiredLeaseReconciliationResult(ExpiredLeaseReconciliationOutcome.LiveLeaseStillActive, null, BuildSnapshot(jobRow));
        }

        // Durably recorded interruption beats infrastructure retry: converge terminally without starting a new solver claim.
        if (jobRow.PendingInterruption is not null)
        {
            var finalizedSnapshot = await FinalizePendingInterruptionCoreAsync(
                connection,
                transaction,
                jobRow,
                utcNow,
                entryTimestamp,
                cancellationToken).ConfigureAwait(false);

            if (finalizedSnapshot is null)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new ExpiredLeaseReconciliationResult(ExpiredLeaseReconciliationOutcome.LiveLeaseStillActive, null, BuildSnapshot(jobRow));
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            return new ExpiredLeaseReconciliationResult(
                ExpiredLeaseReconciliationOutcome.FinalizedInterruption,
                NextAttemptAtUtc: null,
                finalizedSnapshot);
        }

        var openAttempts = await LockOpenAttemptsAsync(connection, transaction, jobId, cancellationToken).ConfigureAwait(false);
        ValidateOpenAttemptsConsistency(jobRow, openAttempts);

        // Re-evaluate elapsed time after acquiring the attempt row lock so expiry and timestamps stay accurate.
        effectiveUtcNow = ComputeEffectiveUtcNow(utcNow, entryTimestamp);
        if (HasLiveLease(jobRow.ActiveAttemptId, jobRow.LeaseExpiresAtUtc, effectiveUtcNow))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new ExpiredLeaseReconciliationResult(ExpiredLeaseReconciliationOutcome.LiveLeaseStillActive, null, BuildSnapshot(jobRow));
        }

        var activeAttempt = openAttempts[0];
        var evidence = activeAttempt.StartedAtUtc.HasValue
            ? SolverExecutionEvidence.Unknown
            : SolverExecutionEvidence.NotStarted;
        var encodedDetail = PostgresNulCodec.Encode(
            activeAttempt.StartedAtUtc.HasValue ? ExpiredAfterStartDetail : ExpiredBeforeStartDetail);

        await using (var closeAttemptCommand = CreateCommand(connection, transaction, CloseAttemptInfrastructureInterruptedSql))
        {
            AddTimestampTzParameter(closeAttemptCommand, "utcNow", effectiveUtcNow);
            AddTextParameter(closeAttemptCommand, "executionEvidence", evidence.ToString());
            AddTextParameter(closeAttemptCommand, "failureDetail", encodedDetail);
            AddUuidParameter(closeAttemptCommand, "jobId", jobId);
            AddUuidParameter(closeAttemptCommand, "attemptId", activeAttempt.AttemptId);
            AddBigIntParameter(closeAttemptCommand, "observedFenceToken", jobRow.FenceToken);

            var closedRows = await closeAttemptCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            RequireSingleRowUpdated(closedRows, "close expired attempt as infrastructure interrupted");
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
                AddUuidParameter(updateJobCommand, "jobId", jobId);
                AddUuidParameter(updateJobCommand, "attemptId", activeAttempt.AttemptId);
                AddBigIntParameter(updateJobCommand, "observedFenceToken", jobRow.FenceToken);

                var updatedJobRows = await updateJobCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                RequireSingleRowUpdated(updatedJobRows, "schedule retry after expired lease");
            }

            if (jobRow.InitialStartCommittedAtUtc.HasValue)
            {
                // Preserve the single logical usage row and align its status with Queued retry state (matching P1-14).
                await using var updateUsageCommand = CreateCommand(connection, transaction, UpdateUsageRetryScheduledSql);
                AddTimestampTzParameter(updateUsageCommand, "utcNow", effectiveUtcNow);
                AddUuidParameter(updateUsageCommand, "jobId", jobId);

                var updatedUsageRows = await updateUsageCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                RequireSingleRowUpdated(updatedUsageRows, "align usage record to Queued on expired-lease retry");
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

            return new ExpiredLeaseReconciliationResult(
                ExpiredLeaseReconciliationOutcome.RetryScheduled,
                nextAttemptAtUtc,
                retrySnapshot);
        }

        await using (var exhaustJobCommand = CreateCommand(connection, transaction, UpdateJobInfrastructureExhaustedSql))
        {
            AddBigIntParameter(exhaustJobCommand, "nextFenceToken", nextFenceToken);
            AddTimestampTzParameter(exhaustJobCommand, "utcNow", effectiveUtcNow);
            AddUuidParameter(exhaustJobCommand, "jobId", jobId);
            AddUuidParameter(exhaustJobCommand, "attemptId", activeAttempt.AttemptId);
            AddBigIntParameter(exhaustJobCommand, "observedFenceToken", jobRow.FenceToken);

            var updatedJobRows = await exhaustJobCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            RequireSingleRowUpdated(updatedJobRows, "exhaust retries and fail job after expired lease");
        }

        if (jobRow.InitialStartCommittedAtUtc.HasValue)
        {
            await using var exhaustUsageCommand = CreateCommand(connection, transaction, UpdateUsageInfrastructureExhaustedSql);
            AddTimestampTzParameter(exhaustUsageCommand, "utcNow", effectiveUtcNow);
            AddUuidParameter(exhaustUsageCommand, "jobId", jobId);

            var updatedUsageRows = await exhaustUsageCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            RequireSingleRowUpdated(updatedUsageRows, "finalize usage record on expired-lease retry exhaustion");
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

        return new ExpiredLeaseReconciliationResult(
            ExpiredLeaseReconciliationOutcome.ExhaustedAndFailed,
            NextAttemptAtUtc: null,
            exhaustedSnapshot);
    }

    private async Task<JobStatusSnapshot?> FinalizePendingInterruptionCoreAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        JobRecoveryRow jobRow,
        DateTime commandUtcNow,
        long entryTimestamp,
        CancellationToken cancellationToken)
    {
        var openAttempts = await LockOpenAttemptsAsync(connection, transaction, jobRow.JobId, cancellationToken).ConfigureAwait(false);
        ValidateOpenAttemptsConsistency(jobRow, openAttempts);

        // Re-evaluate elapsed time after acquiring the attempt row lock to keep completion timestamps and lease checks accurate.
        var effectiveUtcNow = ComputeEffectiveUtcNow(commandUtcNow, entryTimestamp);
        if (HasLiveLease(jobRow.ActiveAttemptId, jobRow.LeaseExpiresAtUtc, effectiveUtcNow))
        {
            return null;
        }

        var pending = jobRow.PendingInterruption!;
        var isCancel = pending.Kind == JobInterruptionKind.Cancellation;
        var targetJobStatus = isCancel ? JobStatus.Cancelled : JobStatus.TimedOut;
        var targetTerminationReason = isCancel ? JobTerminationReason.Cancelled : JobTerminationReason.TimedOut;
        var targetAttemptStatus = isCancel ? AttemptStatus.Cancelled : AttemptStatus.TimedOut;

        if (openAttempts.Count == 1)
        {
            var attempt = openAttempts[0];
            var evidence = attempt.StartedAtUtc.HasValue
                ? SolverExecutionEvidence.Unknown
                : SolverExecutionEvidence.NotStarted;
            var encodedDetail = PostgresNulCodec.Encode(LeaseFreeClosureDetail);

            await using var closeAttemptCommand = CreateCommand(connection, transaction, CloseAttemptInterruptionSql);
            AddTextParameter(closeAttemptCommand, "status", targetAttemptStatus.ToString());
            AddTimestampTzParameter(closeAttemptCommand, "utcNow", effectiveUtcNow);
            AddTextParameter(closeAttemptCommand, "executionEvidence", evidence.ToString());
            AddTextParameter(closeAttemptCommand, "failureDetail", encodedDetail);
            AddUuidParameter(closeAttemptCommand, "jobId", jobRow.JobId);
            AddUuidParameter(closeAttemptCommand, "attemptId", attempt.AttemptId);
            AddBigIntParameter(closeAttemptCommand, "observedFenceToken", jobRow.FenceToken);

            var closedRows = await closeAttemptCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            RequireSingleRowUpdated(closedRows, "close attempt during lease-free interruption convergence");
        }

        var nextFenceToken = checked(jobRow.FenceToken + 1);
        await using (var finalizeJobCommand = CreateCommand(connection, transaction, FinalizeJobInterruptionSql))
        {
            AddTextParameter(finalizeJobCommand, "status", targetJobStatus.ToString());
            AddTextParameter(finalizeJobCommand, "committedTerminationReason", targetTerminationReason.ToString());
            AddBigIntParameter(finalizeJobCommand, "nextFenceToken", nextFenceToken);
            AddTimestampTzParameter(finalizeJobCommand, "utcNow", effectiveUtcNow);
            AddUuidParameter(finalizeJobCommand, "jobId", jobRow.JobId);
            AddTextParameter(finalizeJobCommand, "pendingKind", pending.Kind.ToString());
            AddBigIntParameter(finalizeJobCommand, "observedFenceToken", jobRow.FenceToken);

            var updatedJobRows = await finalizeJobCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            RequireSingleRowUpdated(updatedJobRows, "finalize job interruption without live lease");
        }

        if (jobRow.InitialStartCommittedAtUtc.HasValue)
        {
            await using var finalizeUsageCommand = CreateCommand(connection, transaction, FinalizeUsageInterruptionSql);
            AddTextParameter(finalizeUsageCommand, "status", targetJobStatus.ToString());
            AddTextParameter(finalizeUsageCommand, "committedTerminationReason", targetTerminationReason.ToString());
            AddTimestampTzParameter(finalizeUsageCommand, "utcNow", effectiveUtcNow);
            AddUuidParameter(finalizeUsageCommand, "jobId", jobRow.JobId);

            var updatedUsageRows = await finalizeUsageCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            RequireSingleRowUpdated(updatedUsageRows, "finalize usage record during lease-free interruption convergence");
        }

        return new JobStatusSnapshot(
            jobRow.JobId,
            jobRow.TrustedOwner,
            targetJobStatus,
            pending,
            targetTerminationReason,
            jobRow.RawSolverTerminationReason,
            FailureReason: null,
            jobRow.InitialStartCommittedAtUtc.HasValue,
            jobRow.AttemptCount,
            HasRetainedPlan: false,
            jobRow.CreatedAtUtc,
            effectiveUtcNow,
            effectiveUtcNow);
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

    private static async Task<List<OpenAttemptRow>> LockOpenAttemptsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid jobId,
        CancellationToken cancellationToken)
    {
        var openAttempts = new List<OpenAttemptRow>();
        await using var selectAttemptsCommand = CreateCommand(connection, transaction, LockOpenAttemptsSql);
        AddUuidParameter(selectAttemptsCommand, "jobId", jobId);

        await using var reader = await selectAttemptsCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            openAttempts.Add(new OpenAttemptRow(
                reader.GetGuid(0),
                reader.GetInt32(1),
                reader.GetInt64(2),
                ReadNullableUtcDateTime(reader, 3),
                ReadNullableUtcDateTime(reader, 4)));
        }

        return openAttempts;
    }

    private static void ValidateOpenAttemptsConsistency(JobRecoveryRow jobRow, List<OpenAttemptRow> openAttempts)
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

        if (openAttempts[0].FenceToken != jobRow.FenceToken)
        {
            throw new InvalidOperationException(
                $"Job '{jobRow.JobId}' fence token {jobRow.FenceToken} disagrees with active attempt fence token {openAttempts[0].FenceToken}.");
        }

        if (!jobRow.InitialStartCommittedAtUtc.HasValue && openAttempts[0].StartedAtUtc.HasValue)
        {
            throw new InvalidOperationException(
                $"Job '{jobRow.JobId}' has a started attempt '{openAttempts[0].AttemptId}' without initial_start_committed_at_utc.");
        }
    }

    private static bool HasLiveLease(Guid? activeAttemptId, DateTime? leaseExpiresAtUtc, DateTime utcNow)
    {
        return activeAttemptId.HasValue && leaseExpiresAtUtc.HasValue && leaseExpiresAtUtc.Value > utcNow;
    }

    private static bool IsTerminal(JobStatus status)
    {
        return status is JobStatus.Succeeded or JobStatus.Failed or JobStatus.Cancelled or JobStatus.TimedOut;
    }

    private static JobRecoveryRow ReadJobRecoveryRow(NpgsqlDataReader reader)
    {
        return new JobRecoveryRow(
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

    private static JobStatusSnapshot BuildSnapshot(JobRecoveryRow row)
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

    private static void AddIntParameter(NpgsqlCommand command, string name, int value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Integer) { Value = value });
    }

    private static void AddTextParameter(NpgsqlCommand command, string name, string value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = value });
    }

    private static void AddTimestampTzParameter(NpgsqlCommand command, string name, DateTime value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = value });
    }

    private sealed record JobRecoveryRow(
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
        long FenceToken,
        DateTime? StartedAtUtc,
        DateTime? ClosedAtUtc);
}
