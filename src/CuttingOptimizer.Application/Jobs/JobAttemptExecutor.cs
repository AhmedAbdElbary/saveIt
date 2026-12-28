using CuttingOptimizer.Application.Optimization;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.Application.Jobs;

/// <summary>Outcome category for one bounded durable worker execution cycle.</summary>
public enum JobExecutionCycleOutcome
{
    NoJobAvailable,
    StoppedBeforeStart,
    StartBlockedByInterruption,
    StartRejected,
    StartPersistenceFailed,
    CompletedTerminalCommit,
    InfrastructureInterrupted,
    LeaseOwnershipLost,
    FinalizationPersistenceFailed
}

/// <summary>Structured, logger-agnostic outcome returned by <see cref="JobAttemptExecutor"/>.</summary>
public sealed record JobExecutionCycleResult(
    JobExecutionCycleOutcome Outcome,
    Guid? JobId = null,
    Guid? AttemptId = null,
    long? FenceToken = null,
    JobStatusSnapshot? Snapshot = null,
    DateTime? NextAttemptAtUtc = null,
    string? Detail = null,
    Exception? Error = null);

/// <summary>
/// Pure Application orchestrator for one durable job attempt: claims a fenced lease, commits
/// metered start strictly before invoking <see cref="ICuttingOptimizer"/>, renews the lease
/// every 5 seconds while surfacing pending interruptions cooperatively, enforces the separate
/// 5-second validation/finalization budget (TA-017), distinguishes host shutdown from user
/// cancellation, and commits outcomes atomically through <see cref="IJobFinalizationPort"/>.
/// </summary>
public sealed class JobAttemptExecutor
{
    private const int MaxFailureDetailLength = 512;

    private readonly IJobExecutionLeasePort _leasePort;
    private readonly IJobFinalizationPort _finalizationPort;
    private readonly ICuttingOptimizer _optimizer;
    private readonly TimeProvider _timeProvider;
    private readonly Func<CuttingProblem, CuttingPlanCandidate, CreationResult<CuttingPlan>> _planValidator;

    public JobAttemptExecutor(
        IJobExecutionLeasePort leasePort,
        IJobFinalizationPort finalizationPort,
        ICuttingOptimizer optimizer,
        TimeProvider? timeProvider = null)
        : this(leasePort, finalizationPort, optimizer, timeProvider, CuttingPlanValidator.Validate)
    {
    }

    public JobAttemptExecutor(
        IJobExecutionLeasePort leasePort,
        IJobFinalizationPort finalizationPort,
        ICuttingOptimizer optimizer,
        TimeProvider? timeProvider,
        Func<CuttingProblem, CuttingPlanCandidate, CreationResult<CuttingPlan>> planValidator)
    {
        ArgumentNullException.ThrowIfNull(leasePort);
        ArgumentNullException.ThrowIfNull(finalizationPort);
        ArgumentNullException.ThrowIfNull(optimizer);
        ArgumentNullException.ThrowIfNull(planValidator);

        _leasePort = leasePort;
        _finalizationPort = finalizationPort;
        _optimizer = optimizer;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _planValidator = planValidator;
    }

    /// <summary>
    /// Attempts to claim and execute at most one durable job attempt cooperatively within its
    /// persisted effective limits and the approved lifecycle/finalization budgets.
    /// </summary>
    public async Task<JobExecutionCycleResult> ExecuteNextAsync(CancellationToken workerStoppingToken = default)
    {
        var attemptId = Guid.NewGuid();
        var claimResult = await _leasePort
            .TryClaimNextAsync(new ClaimAttemptCommand(attemptId, GetUtcNow()), workerStoppingToken)
            .ConfigureAwait(false);

        if (!claimResult.IsClaimed || claimResult.Lease is null)
        {
            return new JobExecutionCycleResult(JobExecutionCycleOutcome.NoJobAvailable);
        }

        var lease = claimResult.Lease;

        if (workerStoppingToken.IsCancellationRequested)
        {
            return await HandleStopBeforeStartAsync(lease).ConfigureAwait(false);
        }

        var startCommand = new CommitStartCommand(
            lease.JobId,
            lease.AttemptId,
            lease.FenceToken,
            _optimizer.AlgorithmName,
            _optimizer.AlgorithmVersion,
            GetUtcNow());

        CommitStartResult startResult;
        try
        {
            startResult = await _leasePort
                .CommitComputationStartAsync(startCommand, workerStoppingToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (workerStoppingToken.IsCancellationRequested)
        {
            // Commit outcome is ambiguous (PostgreSQL rejects NotStarted if committed and Unknown if rolled back).
            // Leave the lease recoverable for P1-16 without invoking the optimizer or guessing execution evidence.
            return new JobExecutionCycleResult(
                JobExecutionCycleOutcome.StoppedBeforeStart,
                lease.JobId,
                lease.AttemptId,
                lease.FenceToken,
                Detail: "Host stopped during ambiguous computation start commit; leaving lease recoverable without invoking optimizer or guessing execution evidence.",
                Error: ex);
        }
        catch (Exception ex)
        {
            return new JobExecutionCycleResult(
                JobExecutionCycleOutcome.StartPersistenceFailed,
                lease.JobId,
                lease.AttemptId,
                lease.FenceToken,
                Detail: TruncateDetail($"Failed to persist computation start before invoking optimizer: {ex.Message}"),
                Error: ex);
        }

        if (startResult.Outcome == CommitStartOutcome.BlockedByInterruption)
        {
            return await HandleStartBlockedByInterruptionAsync(lease, startResult.BlockingInterruption).ConfigureAwait(false);
        }

        if (startResult.Outcome != CommitStartOutcome.Started)
        {
            return new JobExecutionCycleResult(
                JobExecutionCycleOutcome.StartRejected,
                lease.JobId,
                lease.AttemptId,
                lease.FenceToken,
                Detail: $"Computation start rejected with outcome '{startResult.Outcome}'.");
        }

        return await RunStartedAttemptAsync(lease, workerStoppingToken).ConfigureAwait(false);
    }

    private async Task<JobExecutionCycleResult> HandleStopBeforeStartAsync(JobExecutionLease lease)
    {
        using var shutdownCts = new CancellationTokenSource(JobExecutionPolicy.ValidationFinalizationBudget, _timeProvider);
        try
        {
            var result = await _finalizationPort.RecordInfrastructureInterruptionAsync(
                new InfrastructureInterruptionCommand(
                    lease.JobId,
                    lease.AttemptId,
                    lease.FenceToken,
                    SolverExecutionEvidence.NotStarted,
                    ExecutionDuration: null,
                    FailureDetail: "Worker host stopped before computation start committed.",
                    GetUtcNow()),
                shutdownCts.Token).ConfigureAwait(false);

            if (result.Outcome == InfrastructureInterruptionOutcome.BlockedByPendingInterruption)
            {
                // A durable cancellation or timeout was recorded after claim; close the unstarted attempt atomically.
                var honorCommand = new FinalizeJobCommand(
                    lease.JobId,
                    lease.AttemptId,
                    lease.FenceToken,
                    RawSolverTerminationReason: null,
                    ValidatedPlan: null,
                    ExecutionDuration: null,
                    AlgorithmName: null,
                    AlgorithmVersion: null,
                    FailureReason: null,
                    FailureDetail: "Worker host stopped before computation start committed after durable interruption was recorded.",
                    GetUtcNow());

                return await ExecuteFinalizationCommitAsync(lease, honorCommand, shutdownCts.Token, lastRenewalError: null).ConfigureAwait(false);
            }

            return new JobExecutionCycleResult(
                JobExecutionCycleOutcome.StoppedBeforeStart,
                lease.JobId,
                lease.AttemptId,
                lease.FenceToken,
                Snapshot: result.Snapshot,
                NextAttemptAtUtc: result.NextAttemptAtUtc,
                Detail: $"Host stopped before start commit; interruption outcome '{result.Outcome}'.");
        }
        catch (Exception ex)
        {
            return new JobExecutionCycleResult(
                JobExecutionCycleOutcome.FinalizationPersistenceFailed,
                lease.JobId,
                lease.AttemptId,
                lease.FenceToken,
                Detail: TruncateDetail($"Host stopped before start commit and releasing unstarted lease failed: {ex.Message}"),
                Error: ex);
        }
    }

    private async Task<JobExecutionCycleResult> HandleStartBlockedByInterruptionAsync(
        JobExecutionLease lease,
        JobInterruption? blockingInterruption)
    {
        using var budgetCts = new CancellationTokenSource(JobExecutionPolicy.ValidationFinalizationBudget, _timeProvider);
        var interruptionLabel = blockingInterruption?.Kind.ToString() ?? "Unknown";

        try
        {
            var finalizationResult = await _finalizationPort.FinalizeTerminalOutcomeAsync(
                new FinalizeJobCommand(
                    lease.JobId,
                    lease.AttemptId,
                    lease.FenceToken,
                    RawSolverTerminationReason: null,
                    ValidatedPlan: null,
                    ExecutionDuration: null,
                    AlgorithmName: null,
                    AlgorithmVersion: null,
                    FailureReason: null,
                    FailureDetail: $"Attempt blocked before start by durable interruption ({interruptionLabel}).",
                    GetUtcNow()),
                budgetCts.Token).ConfigureAwait(false);

            return new JobExecutionCycleResult(
                JobExecutionCycleOutcome.StartBlockedByInterruption,
                lease.JobId,
                lease.AttemptId,
                lease.FenceToken,
                Snapshot: finalizationResult.Snapshot,
                Detail: $"Start blocked by {interruptionLabel}; unstarted attempt finalization outcome '{finalizationResult.Outcome}'.");
        }
        catch (Exception ex)
        {
            return new JobExecutionCycleResult(
                JobExecutionCycleOutcome.FinalizationPersistenceFailed,
                lease.JobId,
                lease.AttemptId,
                lease.FenceToken,
                Detail: TruncateDetail($"Start blocked by {interruptionLabel}; unstarted finalization failed and remains recoverable: {ex.Message}"),
                Error: ex);
        }
    }

    private async Task<JobExecutionCycleResult> RunStartedAttemptAsync(
        JobExecutionLease lease,
        CancellationToken workerStoppingToken)
    {
        var renewalState = new RenewalState(lease.LeaseExpiresAtUtc);

        var initialRemainingLease = lease.LeaseExpiresAtUtc - GetUtcNow();
        if (initialRemainingLease <= TimeSpan.Zero)
        {
            return new JobExecutionCycleResult(
                JobExecutionCycleOutcome.LeaseOwnershipLost,
                lease.JobId,
                lease.AttemptId,
                lease.FenceToken,
                Detail: "Claim lease expired before immediate post-start renewal could run; optimizer invocation skipped.");
        }

        using var initialLeaseDeadlineCts = new CancellationTokenSource(initialRemainingLease, _timeProvider);
        using var initialRenewCallCts = CancellationTokenSource.CreateLinkedTokenSource(
            workerStoppingToken,
            initialLeaseDeadlineCts.Token);

        // CommitComputationStartAsync does not extend the 30s claim lease; renew immediately before invoking Optimize.
        LeaseRenewalResult initialRenewal;
        try
        {
            initialRenewal = await _leasePort.RenewLeaseAsync(
                new RenewLeaseCommand(lease.JobId, lease.AttemptId, lease.FenceToken, GetUtcNow()),
                initialRenewCallCts.Token)
                .WaitAsync(initialLeaseDeadlineCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (workerStoppingToken.IsCancellationRequested)
        {
            return await HandleInfrastructureInterruptionAsync(
                lease,
                SolverExecutionEvidence.Unknown,
                executionDuration: null,
                "Worker host stopped after start commit before optimizer invocation.",
                lastRenewalError: null).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (initialLeaseDeadlineCts.IsCancellationRequested)
        {
            return new JobExecutionCycleResult(
                JobExecutionCycleOutcome.LeaseOwnershipLost,
                lease.JobId,
                lease.AttemptId,
                lease.FenceToken,
                Detail: "Claim lease expired while immediate post-start lease renewal was in flight; optimizer invocation skipped.",
                Error: ex);
        }
        catch (Exception ex)
        {
            // Never invoke Optimize without a confirmed live lease renewal.
            return await HandleInfrastructureInterruptionAsync(
                lease,
                SolverExecutionEvidence.Unknown,
                executionDuration: null,
                TruncateDetail($"Immediate post-start lease renewal failed before optimizer invocation: {ex.Message}"),
                lastRenewalError: ex).ConfigureAwait(false);
        }

        if (initialRenewal.Outcome is LeaseRenewalOutcome.FenceMismatchOrNotFound or LeaseRenewalOutcome.AlreadyTerminal)
        {
            return new JobExecutionCycleResult(
                JobExecutionCycleOutcome.LeaseOwnershipLost,
                lease.JobId,
                lease.AttemptId,
                lease.FenceToken,
                Detail: $"Immediate post-start lease renewal returned '{initialRenewal.Outcome}'; optimizer invocation skipped.");
        }

        if (initialRenewal.PendingInterruption is not null)
        {
            using var interruptionBudgetCts = new CancellationTokenSource(JobExecutionPolicy.ValidationFinalizationBudget, _timeProvider);
            var honorCommand = new FinalizeJobCommand(
                lease.JobId,
                lease.AttemptId,
                lease.FenceToken,
                RawSolverTerminationReason: null,
                ValidatedPlan: null,
                ExecutionDuration: null,
                AlgorithmName: _optimizer.AlgorithmName,
                AlgorithmVersion: _optimizer.AlgorithmVersion,
                FailureReason: null,
                FailureDetail: $"Attempt interrupted after start commit before optimizer invocation ({initialRenewal.PendingInterruption.Kind}).",
                GetUtcNow());

            return await ExecuteFinalizationCommitAsync(
                lease,
                honorCommand,
                interruptionBudgetCts.Token,
                lastRenewalError: null).ConfigureAwait(false);
        }

        if (initialRenewal.LeaseExpiresAtUtc.HasValue)
        {
            renewalState.UpdateLeaseExpiry(initialRenewal.LeaseExpiresAtUtc.Value);
        }

        var leaseInterruptionCts = new CancellationTokenSource();
        var renewalCts = new CancellationTokenSource();
        var solverCts = CancellationTokenSource.CreateLinkedTokenSource(workerStoppingToken, leaseInterruptionCts.Token);

        var renewalTask = RunLeaseRenewalLoopAsync(lease, renewalState, leaseInterruptionCts, renewalCts.Token);

        var executionStartTimestamp = _timeProvider.GetTimestamp();
        CuttingOptimizationResult? optimizerResult = null;
        Exception? solverException = null;

        try
        {
            optimizerResult = await Task.Run(
                () =>
                {
                    return _optimizer.Optimize(lease.Problem, lease.EffectiveLimits, solverCts.Token);
                },
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            solverException = ex;
        }
        finally
        {
            solverCts.Dispose();
        }

        var executionDuration = ClampNonNegative(_timeProvider.GetElapsedTime(executionStartTimestamp));
        // TA-017: capture the 5-second post-Optimize budget start immediately before renewal cleanup.
        var finalizationStartTimestamp = _timeProvider.GetTimestamp();

        var drained = await StopRenewalLoopAsync(renewalCts, leaseInterruptionCts, renewalTask, finalizationStartTimestamp)
            .ConfigureAwait(false);
        if (!drained)
        {
            // Keep the attempt cleanly recoverable once its lease expires; never block past the 5s post-Optimize budget.
            return new JobExecutionCycleResult(
                JobExecutionCycleOutcome.FinalizationPersistenceFailed,
                lease.JobId,
                lease.AttemptId,
                lease.FenceToken,
                Detail: AppendRenewalWarning(
                    "Lease renewal loop did not drain within the 5-second post-Optimize budget; skipping finalization so the attempt remains recoverable.",
                    renewalState.LastRenewalError),
                Error: new TimeoutException("Lease renewal cleanup exceeded the 5-second post-Optimize validation/finalization budget."));
        }

        if (renewalState.LostLeaseOwnership)
        {
            return new JobExecutionCycleResult(
                JobExecutionCycleOutcome.LeaseOwnershipLost,
                lease.JobId,
                lease.AttemptId,
                lease.FenceToken,
                Detail: AppendRenewalWarning(
                    "Lease ownership was lost during execution; terminal commit skipped.",
                    renewalState.LastRenewalError),
                Error: renewalState.LastRenewalError);
        }

        var observedInterruption = renewalState.ObservedPendingInterruption;
        var hostStoppedWithoutDurableInterruption = workerStoppingToken.IsCancellationRequested && !observedInterruption.HasValue;

        if (solverException is OperationCanceledException && hostStoppedWithoutDurableInterruption)
        {
            return await HandleInfrastructureInterruptionAsync(
                lease,
                SolverExecutionEvidence.Executed,
                executionDuration,
                "Worker host stopped during attempt execution.",
                renewalState.LastRenewalError).ConfigureAwait(false);
        }

        if (solverException is not null)
        {
            return await FinalizeFailureAsync(
                lease,
                executionDuration,
                JobFailureReason.SolverFailed,
                TruncateDetail($"Optimizer threw {solverException.GetType().Name}: {solverException.Message}"),
                renewalState.LastRenewalError).ConfigureAwait(false);
        }

        if (hostStoppedWithoutDurableInterruption
            && optimizerResult!.SolverTerminationReason == SolverTerminationReason.Cancelled)
        {
            return await HandleInfrastructureInterruptionAsync(
                lease,
                SolverExecutionEvidence.Executed,
                executionDuration,
                "Worker host stopped during cooperative solver execution.",
                renewalState.LastRenewalError).ConfigureAwait(false);
        }

        return await ValidateAndFinalizeAsync(
            lease,
            optimizerResult!,
            executionDuration,
            finalizationStartTimestamp,
            observedInterruption,
            renewalState.LastRenewalError).ConfigureAwait(false);
    }

    private async Task RunLeaseRenewalLoopAsync(
        JobExecutionLease lease,
        RenewalState renewalState,
        CancellationTokenSource leaseInterruptionCts,
        CancellationToken renewalToken)
    {
        try
        {
            while (!renewalToken.IsCancellationRequested)
            {
                var remainingLease = renewalState.ConfirmedLeaseExpiresAtUtc - GetUtcNow();
                if (remainingLease <= TimeSpan.Zero)
                {
                    renewalState.MarkLeaseLost();
                    await CancelQuietlyAsync(leaseInterruptionCts).ConfigureAwait(false);
                    return;
                }

                var nextWait = remainingLease < JobExecutionPolicy.LeaseRenewalInterval
                    ? remainingLease
                    : JobExecutionPolicy.LeaseRenewalInterval;

                using (var timer = new PeriodicTimer(nextWait, _timeProvider))
                {
                    if (!await timer.WaitForNextTickAsync(renewalToken).ConfigureAwait(false))
                    {
                        return;
                    }
                }

                remainingLease = renewalState.ConfirmedLeaseExpiresAtUtc - GetUtcNow();
                if (remainingLease <= TimeSpan.Zero)
                {
                    renewalState.MarkLeaseLost();
                    await CancelQuietlyAsync(leaseInterruptionCts).ConfigureAwait(false);
                    return;
                }

                using var leaseDeadlineCts = new CancellationTokenSource(remainingLease, _timeProvider);
                using var renewCallCts = CancellationTokenSource.CreateLinkedTokenSource(renewalToken, leaseDeadlineCts.Token);

                LeaseRenewalResult renewalResult;
                try
                {
                    renewalResult = await _leasePort.RenewLeaseAsync(
                        new RenewLeaseCommand(lease.JobId, lease.AttemptId, lease.FenceToken, GetUtcNow()),
                        renewCallCts.Token)
                        .WaitAsync(leaseDeadlineCts.Token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (renewalToken.IsCancellationRequested)
                {
                    return;
                }
                catch (OperationCanceledException ex) when (leaseDeadlineCts.IsCancellationRequested)
                {
                    renewalState.RecordRenewalError(ex);
                    renewalState.MarkLeaseLost();
                    await CancelQuietlyAsync(leaseInterruptionCts).ConfigureAwait(false);
                    return;
                }
                catch (Exception ex)
                {
                    renewalState.RecordRenewalError(ex);
                    if (renewalState.ConfirmedLeaseExpiresAtUtc <= GetUtcNow())
                    {
                        renewalState.MarkLeaseLost();
                        await CancelQuietlyAsync(leaseInterruptionCts).ConfigureAwait(false);
                        return;
                    }

                    continue;
                }

                if (renewalResult.Outcome == LeaseRenewalOutcome.Renewed && renewalResult.LeaseExpiresAtUtc.HasValue)
                {
                    renewalState.UpdateLeaseExpiry(renewalResult.LeaseExpiresAtUtc.Value);
                }

                if (renewalResult.PendingInterruption is not null)
                {
                    renewalState.RecordPendingInterruption(renewalResult.PendingInterruption.Kind);
                    await CancelQuietlyAsync(leaseInterruptionCts).ConfigureAwait(false);
                }

                if (renewalResult.Outcome is LeaseRenewalOutcome.FenceMismatchOrNotFound or LeaseRenewalOutcome.AlreadyTerminal)
                {
                    renewalState.MarkLeaseLost();
                    await CancelQuietlyAsync(leaseInterruptionCts).ConfigureAwait(false);
                    return;
                }

                if (renewalResult.PendingInterruption is not null)
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (renewalToken.IsCancellationRequested)
        {
        }
    }

    private async Task<JobExecutionCycleResult> ValidateAndFinalizeAsync(
        JobExecutionLease lease,
        CuttingOptimizationResult optimizerResult,
        TimeSpan executionDuration,
        long finalizationStartTimestamp,
        JobInterruptionKind? observedInterruption,
        Exception? lastRenewalError)
    {
        // TA-017: carry remaining 5-second budget from when Optimize returned through renewal cleanup, validation, and finalization.
        var remainingBudget = JobExecutionPolicy.ValidationFinalizationBudget
            - ClampNonNegative(_timeProvider.GetElapsedTime(finalizationStartTimestamp));

        // Validate BEFORE recording durable Timeout so invalid plans or metadata mismatches commit Failed(InvalidCandidatePlan)
        // instead of letting a pre-recorded Timeout mask the invalid outcome.
        var validationOutcome = remainingBudget <= TimeSpan.Zero
            ? PreCommitValidationOutcome.BudgetExpired()
            : ValidateOptimizerResultWithinBudget(lease.Problem, optimizerResult, finalizationStartTimestamp);

        var shouldRecordTimeout = optimizerResult.SolverTerminationReason == SolverTerminationReason.TimedOut
            && !observedInterruption.HasValue
            && (validationOutcome.IsValid || validationOutcome.IsBudgetExpired);

        if (shouldRecordTimeout)
        {
            remainingBudget = JobExecutionPolicy.ValidationFinalizationBudget
                - ClampNonNegative(_timeProvider.GetElapsedTime(finalizationStartTimestamp));
            var timeoutTokenBudget = remainingBudget > TimeSpan.Zero
                ? remainingBudget
                : JobExecutionPolicy.ValidationFinalizationBudget;
            using var timeoutCts = new CancellationTokenSource(timeoutTokenBudget, _timeProvider);

            try
            {
                var timeoutRecord = await _finalizationPort.RecordTimeoutAsync(
                    new RecordTimeoutCommand(lease.JobId, lease.AttemptId, lease.FenceToken, GetUtcNow()),
                    timeoutCts.Token).ConfigureAwait(false);

                if (timeoutRecord.Outcome is InterruptionRecordOutcome.FenceOrLeaseInvalid
                    or InterruptionRecordOutcome.AlreadyTerminal
                    or InterruptionRecordOutcome.NotFound)
                {
                    return new JobExecutionCycleResult(
                        JobExecutionCycleOutcome.LeaseOwnershipLost,
                        lease.JobId,
                        lease.AttemptId,
                        lease.FenceToken,
                        Snapshot: timeoutRecord.Snapshot,
                        Detail: AppendRenewalWarning(
                            $"Timeout interruption recording returned '{timeoutRecord.Outcome}'; finalization skipped.",
                            lastRenewalError),
                        Error: lastRenewalError);
                }

                if (timeoutRecord.Snapshot?.PendingInterruption is not null)
                {
                    observedInterruption = timeoutRecord.Snapshot.PendingInterruption.Kind;
                }
            }
            catch (Exception ex)
            {
                return new JobExecutionCycleResult(
                    JobExecutionCycleOutcome.FinalizationPersistenceFailed,
                    lease.JobId,
                    lease.AttemptId,
                    lease.FenceToken,
                    Detail: TruncateDetail(AppendRenewalWarning(
                        $"Failed to record timeout interruption within finalization budget; job remains recoverable: {ex.Message}",
                        lastRenewalError)),
                    Error: ex);
            }
        }

        remainingBudget = JobExecutionPolicy.ValidationFinalizationBudget
            - ClampNonNegative(_timeProvider.GetElapsedTime(finalizationStartTimestamp));

        if (validationOutcome.IsBudgetExpired || (validationOutcome.IsValid && remainingBudget <= TimeSpan.Zero))
        {
            return await CommitValidationBudgetExhaustedAsync(
                lease,
                optimizerResult.SolverTerminationReason,
                executionDuration,
                lastRenewalError).ConfigureAwait(false);
        }

        var finalizeTokenBudget = remainingBudget > TimeSpan.Zero
            ? remainingBudget
            : JobExecutionPolicy.ValidationFinalizationBudget;
        using var finalizationCts = new CancellationTokenSource(finalizeTokenBudget, _timeProvider);

        var command = BuildFinalizeCommand(lease, optimizerResult, validationOutcome, executionDuration);
        return await ExecuteFinalizationCommitAsync(lease, command, finalizationCts.Token, lastRenewalError).ConfigureAwait(false);
    }

    private PreCommitValidationOutcome ValidateOptimizerResultWithinBudget(
        CuttingProblem problem,
        CuttingOptimizationResult optimizerResult,
        long finalizationStartTimestamp)
    {
        if (!string.Equals(optimizerResult.AlgorithmName, _optimizer.AlgorithmName, StringComparison.Ordinal)
            || !string.Equals(optimizerResult.AlgorithmVersion, _optimizer.AlgorithmVersion, StringComparison.Ordinal))
        {
            return PreCommitValidationOutcome.Invalid(
                "Optimizer result algorithm metadata does not match the started attempt.");
        }

        if (optimizerResult.SolverTerminationReason == SolverTerminationReason.Completed
            && optimizerResult.SelectedPlan is null)
        {
            return PreCommitValidationOutcome.Invalid(
                "Optimizer reported Completed without a cutting plan.");
        }

        if (optimizerResult.SolverTerminationReason == SolverTerminationReason.Failed
            || optimizerResult.SelectedPlan is null)
        {
            return PreCommitValidationOutcome.Valid(null);
        }

        if (IsFinalizationBudgetElapsed(finalizationStartTimestamp))
        {
            return PreCommitValidationOutcome.BudgetExpired();
        }

        var plan = optimizerResult.SelectedPlan;
        if (!string.Equals(plan.AlgorithmName, optimizerResult.AlgorithmName, StringComparison.Ordinal)
            || !string.Equals(plan.AlgorithmVersion, optimizerResult.AlgorithmVersion, StringComparison.Ordinal)
            || plan.SolverTerminationReason != optimizerResult.SolverTerminationReason)
        {
            return PreCommitValidationOutcome.Invalid(
                "Selected cutting plan metadata or termination reason disagrees with optimizer result.");
        }

        CuttingPlanCandidate candidate;
        try
        {
            candidate = ToCandidate(plan);
        }
        catch (Exception ex)
        {
            return PreCommitValidationOutcome.Invalid(
                TruncateDetail($"Failed to reconstruct cutting plan candidate for validation: {ex.Message}"));
        }

        if (IsFinalizationBudgetElapsed(finalizationStartTimestamp))
        {
            return PreCommitValidationOutcome.BudgetExpired();
        }

        var validationResult = _planValidator(problem, candidate);

        if (IsFinalizationBudgetElapsed(finalizationStartTimestamp))
        {
            return PreCommitValidationOutcome.BudgetExpired();
        }

        if (!validationResult.IsSuccess || validationResult.Value is null)
        {
            var reason = string.Join("; ", validationResult.Errors.Select(static error => $"{error.Field}: {error.Reason}"));
            return PreCommitValidationOutcome.Invalid(
                TruncateDetail($"Candidate cutting plan failed domain validation: {reason}"));
        }

        return PreCommitValidationOutcome.Valid(validationResult.Value);
    }

    private async Task<JobExecutionCycleResult> CommitValidationBudgetExhaustedAsync(
        JobExecutionLease lease,
        SolverTerminationReason rawSolverTerminationReason,
        TimeSpan executionDuration,
        Exception? lastRenewalError)
    {
        // TA-017: validation budget expired before DB commit; attempt one bounded terminal commit.
        using var guardCts = new CancellationTokenSource(JobExecutionPolicy.ValidationFinalizationBudget, _timeProvider);
        var command = new FinalizeJobCommand(
            lease.JobId,
            lease.AttemptId,
            lease.FenceToken,
            RawSolverTerminationReason: rawSolverTerminationReason,
            ValidatedPlan: null,
            ExecutionDuration: executionDuration,
            AlgorithmName: _optimizer.AlgorithmName,
            AlgorithmVersion: _optimizer.AlgorithmVersion,
            FailureReason: JobFailureReason.ValidationBudgetExhausted,
            FailureDetail: "Validation budget of 5 seconds elapsed before plan validation completed.",
            GetUtcNow());

        return await ExecuteFinalizationCommitAsync(lease, command, guardCts.Token, lastRenewalError).ConfigureAwait(false);
    }

    private async Task<JobExecutionCycleResult> HandleInfrastructureInterruptionAsync(
        JobExecutionLease lease,
        SolverExecutionEvidence executionEvidence,
        TimeSpan? executionDuration,
        string failureDetail,
        Exception? lastRenewalError)
    {
        // Bounded shutdown token is NOT linked to workerStoppingToken so graceful stop can close the attempt.
        using var shutdownCts = new CancellationTokenSource(JobExecutionPolicy.ValidationFinalizationBudget, _timeProvider);
        InfrastructureInterruptionResult interruptionResult;
        try
        {
            interruptionResult = await _finalizationPort.RecordInfrastructureInterruptionAsync(
                new InfrastructureInterruptionCommand(
                    lease.JobId,
                    lease.AttemptId,
                    lease.FenceToken,
                    executionEvidence,
                    executionDuration,
                    failureDetail,
                    GetUtcNow()),
                shutdownCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new JobExecutionCycleResult(
                JobExecutionCycleOutcome.FinalizationPersistenceFailed,
                lease.JobId,
                lease.AttemptId,
                lease.FenceToken,
                Detail: TruncateDetail(AppendRenewalWarning(
                    $"Failed to record infrastructure interruption; job remains recoverable: {ex.Message}",
                    lastRenewalError)),
                Error: ex);
        }

        if (interruptionResult.Outcome == InfrastructureInterruptionOutcome.BlockedByPendingInterruption)
        {
            // A durable user cancellation or timeout won the race; honor it atomically.
            var honorCommand = new FinalizeJobCommand(
                lease.JobId,
                lease.AttemptId,
                lease.FenceToken,
                RawSolverTerminationReason: null,
                ValidatedPlan: null,
                ExecutionDuration: executionDuration,
                AlgorithmName: _optimizer.AlgorithmName,
                AlgorithmVersion: _optimizer.AlgorithmVersion,
                FailureReason: null,
                FailureDetail: "Worker host stopped after durable interruption was already recorded.",
                GetUtcNow());

            return await ExecuteFinalizationCommitAsync(lease, honorCommand, shutdownCts.Token, lastRenewalError).ConfigureAwait(false);
        }

        if (interruptionResult.Outcome is InfrastructureInterruptionOutcome.FenceOrLeaseInvalid
            or InfrastructureInterruptionOutcome.AlreadyTerminal
            or InfrastructureInterruptionOutcome.NotFound)
        {
            return new JobExecutionCycleResult(
                JobExecutionCycleOutcome.LeaseOwnershipLost,
                lease.JobId,
                lease.AttemptId,
                lease.FenceToken,
                Snapshot: interruptionResult.Snapshot,
                Detail: AppendRenewalWarning(
                    $"Infrastructure interruption returned '{interruptionResult.Outcome}'.",
                    lastRenewalError),
                Error: lastRenewalError);
        }

        return new JobExecutionCycleResult(
            JobExecutionCycleOutcome.InfrastructureInterrupted,
            lease.JobId,
            lease.AttemptId,
            lease.FenceToken,
            Snapshot: interruptionResult.Snapshot,
            NextAttemptAtUtc: interruptionResult.NextAttemptAtUtc,
            Detail: AppendRenewalWarning(
                $"Recorded infrastructure interruption with outcome '{interruptionResult.Outcome}'.",
                lastRenewalError),
            Error: lastRenewalError);
    }

    private async Task<JobExecutionCycleResult> FinalizeFailureAsync(
        JobExecutionLease lease,
        TimeSpan executionDuration,
        JobFailureReason failureReason,
        string failureDetail,
        Exception? lastRenewalError)
    {
        using var finalizationCts = new CancellationTokenSource(JobExecutionPolicy.ValidationFinalizationBudget, _timeProvider);
        var command = new FinalizeJobCommand(
            lease.JobId,
            lease.AttemptId,
            lease.FenceToken,
            RawSolverTerminationReason: null,
            ValidatedPlan: null,
            ExecutionDuration: executionDuration,
            AlgorithmName: _optimizer.AlgorithmName,
            AlgorithmVersion: _optimizer.AlgorithmVersion,
            FailureReason: failureReason,
            FailureDetail: failureDetail,
            GetUtcNow());

        return await ExecuteFinalizationCommitAsync(lease, command, finalizationCts.Token, lastRenewalError).ConfigureAwait(false);
    }

    private async Task<JobExecutionCycleResult> ExecuteFinalizationCommitAsync(
        JobExecutionLease lease,
        FinalizeJobCommand command,
        CancellationToken cancellationToken,
        Exception? lastRenewalError)
    {
        FinalizationResult finalizationResult;
        try
        {
            finalizationResult = await _finalizationPort
                .FinalizeTerminalOutcomeAsync(command, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // TA-017: never send a competing ValidationBudgetExhausted write after a DB failure or ambiguous timeout.
            return new JobExecutionCycleResult(
                JobExecutionCycleOutcome.FinalizationPersistenceFailed,
                lease.JobId,
                lease.AttemptId,
                lease.FenceToken,
                Detail: TruncateDetail(AppendRenewalWarning(
                    $"Atomic terminal finalization failed; job remains recoverable: {ex.Message}",
                    lastRenewalError)),
                Error: ex);
        }

        if (finalizationResult.Outcome != FinalizationOutcome.Finalized)
        {
            return new JobExecutionCycleResult(
                JobExecutionCycleOutcome.LeaseOwnershipLost,
                lease.JobId,
                lease.AttemptId,
                lease.FenceToken,
                Snapshot: finalizationResult.Snapshot,
                Detail: AppendRenewalWarning(
                    $"Terminal finalization returned '{finalizationResult.Outcome}'.",
                    lastRenewalError),
                Error: lastRenewalError);
        }

        return new JobExecutionCycleResult(
            JobExecutionCycleOutcome.CompletedTerminalCommit,
            lease.JobId,
            lease.AttemptId,
            lease.FenceToken,
            Snapshot: finalizationResult.Snapshot,
            Detail: AppendRenewalWarning(
                $"Committed terminal status '{finalizationResult.Snapshot?.Status}'.",
                lastRenewalError),
            Error: lastRenewalError);
    }

    private FinalizeJobCommand BuildFinalizeCommand(
        JobExecutionLease lease,
        CuttingOptimizationResult optimizerResult,
        PreCommitValidationOutcome validationOutcome,
        TimeSpan executionDuration)
    {
        if (!validationOutcome.IsValid)
        {
            return new FinalizeJobCommand(
                lease.JobId,
                lease.AttemptId,
                lease.FenceToken,
                RawSolverTerminationReason: optimizerResult.SolverTerminationReason,
                ValidatedPlan: null,
                ExecutionDuration: executionDuration,
                AlgorithmName: _optimizer.AlgorithmName,
                AlgorithmVersion: _optimizer.AlgorithmVersion,
                FailureReason: JobFailureReason.InvalidCandidatePlan,
                FailureDetail: validationOutcome.ErrorDetail,
                GetUtcNow());
        }

        if (optimizerResult.SolverTerminationReason == SolverTerminationReason.Failed)
        {
            var failureDetail = optimizerResult.Errors.Count > 0
                ? TruncateDetail(string.Join("; ", optimizerResult.Errors.Select(static error => $"{error.Field}: {error.Reason}")))
                : "Optimizer terminated with Failed status.";

            return new FinalizeJobCommand(
                lease.JobId,
                lease.AttemptId,
                lease.FenceToken,
                RawSolverTerminationReason: optimizerResult.SolverTerminationReason,
                ValidatedPlan: null,
                ExecutionDuration: executionDuration,
                AlgorithmName: _optimizer.AlgorithmName,
                AlgorithmVersion: _optimizer.AlgorithmVersion,
                FailureReason: JobFailureReason.SolverFailed,
                FailureDetail: failureDetail,
                GetUtcNow());
        }

        return new FinalizeJobCommand(
            lease.JobId,
            lease.AttemptId,
            lease.FenceToken,
            RawSolverTerminationReason: optimizerResult.SolverTerminationReason,
            ValidatedPlan: validationOutcome.ValidatedPlan,
            ExecutionDuration: executionDuration,
            AlgorithmName: optimizerResult.AlgorithmName,
            AlgorithmVersion: optimizerResult.AlgorithmVersion,
            FailureReason: null,
            FailureDetail: optimizerResult.SolverTerminationReason == SolverTerminationReason.WorkBudgetExhausted
                && validationOutcome.ValidatedPlan is null
                ? "Work budget exhausted before a feasible plan was produced."
                : null,
            GetUtcNow());
    }

    private bool IsFinalizationBudgetElapsed(long finalizationStartTimestamp)
    {
        return _timeProvider.GetElapsedTime(finalizationStartTimestamp) >= JobExecutionPolicy.ValidationFinalizationBudget;
    }

    private DateTime GetUtcNow()
    {
        return _timeProvider.GetUtcNow().UtcDateTime;
    }

    private async Task<bool> StopRenewalLoopAsync(
        CancellationTokenSource renewalCts,
        CancellationTokenSource leaseInterruptionCts,
        Task renewalTask,
        long finalizationStartTimestamp)
    {
        await CancelQuietlyAsync(renewalCts).ConfigureAwait(false);

        var remainingCleanupBudget = JobExecutionPolicy.ValidationFinalizationBudget
            - ClampNonNegative(_timeProvider.GetElapsedTime(finalizationStartTimestamp));

        if (remainingCleanupBudget <= TimeSpan.Zero)
        {
            if (renewalTask.IsCompleted)
            {
                ObserveCompletedRenewal(renewalTask, renewalCts, leaseInterruptionCts);
                return true;
            }

            ScheduleDeferredRenewalDisposal(renewalTask, renewalCts, leaseInterruptionCts);
            return false;
        }

        using var cleanupBudgetCts = new CancellationTokenSource(remainingCleanupBudget, _timeProvider);
        try
        {
            await renewalTask.WaitAsync(cleanupBudgetCts.Token).ConfigureAwait(false);
            renewalCts.Dispose();
            leaseInterruptionCts.Dispose();
            return true;
        }
        catch (OperationCanceledException) when (cleanupBudgetCts.IsCancellationRequested)
        {
            ScheduleDeferredRenewalDisposal(renewalTask, renewalCts, leaseInterruptionCts);
            return false;
        }
        catch (OperationCanceledException)
        {
            renewalCts.Dispose();
            leaseInterruptionCts.Dispose();
            return true;
        }
    }

    private static void ObserveCompletedRenewal(
        Task renewalTask,
        CancellationTokenSource renewalCts,
        CancellationTokenSource leaseInterruptionCts)
    {
        _ = renewalTask.Exception;
        renewalCts.Dispose();
        leaseInterruptionCts.Dispose();
    }

    private static void ScheduleDeferredRenewalDisposal(
        Task renewalTask,
        CancellationTokenSource renewalCts,
        CancellationTokenSource leaseInterruptionCts)
    {
        _ = renewalTask.ContinueWith(
            static (completedTask, state) =>
            {
                _ = completedTask.Exception;
                var sources = (CancellationTokenSource[])state!;
                sources[0].Dispose();
                sources[1].Dispose();
            },
            new[] { renewalCts, leaseInterruptionCts },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static async Task CancelQuietlyAsync(CancellationTokenSource cts)
    {
        try
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static CuttingPlanCandidate ToCandidate(CuttingPlan plan)
    {
        var candidateBars = new List<CandidateBar>(plan.Bars.Count);
        for (var i = 0; i < plan.Bars.Count; i++)
        {
            var bar = plan.Bars[i];
            var placements = new List<CandidatePlacement>(bar.Placements.Count);
            for (var j = 0; j < bar.Placements.Count; j++)
            {
                var placement = bar.Placements[j];
                placements.Add(new CandidatePlacement(placement.LineId, placement.InstanceIndex, placement.Length));
            }

            candidateBars.Add(new CandidateBar(placements));
        }

        return new CuttingPlanCandidate(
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
    }

    private static TimeSpan ClampNonNegative(TimeSpan duration)
    {
        return duration < TimeSpan.Zero ? TimeSpan.Zero : duration;
    }

    private static string AppendRenewalWarning(string message, Exception? renewalError)
    {
        if (renewalError is null)
        {
            return message;
        }

        return $"{message} (Prior lease renewal error: {renewalError.GetType().Name}: {renewalError.Message})";
    }

    private static string TruncateDetail(string detail)
    {
        if (detail.Length <= MaxFailureDetailLength)
        {
            return detail;
        }

        return detail[..MaxFailureDetailLength];
    }

    private sealed class RenewalState
    {
        private readonly Lock _gate = new();
        private DateTime _confirmedLeaseExpiresAtUtc;
        private JobInterruptionKind? _observedPendingInterruption;
        private bool _lostLeaseOwnership;
        private Exception? _lastRenewalError;

        public RenewalState(DateTime initialLeaseExpiresAtUtc)
        {
            _confirmedLeaseExpiresAtUtc = initialLeaseExpiresAtUtc;
        }

        public DateTime ConfirmedLeaseExpiresAtUtc
        {
            get
            {
                lock (_gate)
                {
                    return _confirmedLeaseExpiresAtUtc;
                }
            }
        }

        public JobInterruptionKind? ObservedPendingInterruption
        {
            get
            {
                lock (_gate)
                {
                    return _observedPendingInterruption;
                }
            }
        }

        public bool LostLeaseOwnership
        {
            get
            {
                lock (_gate)
                {
                    return _lostLeaseOwnership;
                }
            }
        }

        public Exception? LastRenewalError
        {
            get
            {
                lock (_gate)
                {
                    return _lastRenewalError;
                }
            }
        }

        public void UpdateLeaseExpiry(DateTime leaseExpiresAtUtc)
        {
            lock (_gate)
            {
                _confirmedLeaseExpiresAtUtc = leaseExpiresAtUtc;
            }
        }

        public void RecordPendingInterruption(JobInterruptionKind kind)
        {
            lock (_gate)
            {
                _observedPendingInterruption ??= kind;
            }
        }

        public void MarkLeaseLost()
        {
            lock (_gate)
            {
                _lostLeaseOwnership = true;
            }
        }

        public void RecordRenewalError(Exception ex)
        {
            lock (_gate)
            {
                _lastRenewalError = ex;
            }
        }
    }

    private sealed record PreCommitValidationOutcome(
        bool IsValid,
        bool IsBudgetExpired,
        CuttingPlan? ValidatedPlan,
        string? ErrorDetail)
    {
        public static PreCommitValidationOutcome Valid(CuttingPlan? plan)
        {
            return new PreCommitValidationOutcome(true, false, plan, null);
        }

        public static PreCommitValidationOutcome Invalid(string detail)
        {
            return new PreCommitValidationOutcome(false, false, null, detail);
        }

        public static PreCommitValidationOutcome BudgetExpired()
        {
            return new PreCommitValidationOutcome(false, true, null, null);
        }
    }
}
