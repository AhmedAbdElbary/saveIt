using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.Application.Jobs;

/// <summary>Explicit reason a lifecycle transition was rejected by domain invariants.</summary>
public enum TransitionFailureReason
{
    AlreadyTerminal, InvalidState, FenceMismatch, AttemptMismatch, LeaseNotExpired, LeaseExpired,
    PendingInterruptionBlocksClaim, PendingInterruptionBlocksStart, RetryDelayNotElapsed,
    RetryBudgetExhausted, DuplicateAttemptId, InterruptionAlreadyRecorded, InvalidPlan, LiveLeaseActive
}

/// <summary>Result of applying a lifecycle transition without throwing for domain race/rejection paths.</summary>
public sealed class TransitionResult<T> where T : class
{
    private TransitionResult(T? value, TransitionFailureReason? failureReason, string? message)
    {
        Value = value;
        FailureReason = failureReason;
        Message = message;
    }

    public T? Value { get; }
    public TransitionFailureReason? FailureReason { get; }
    public string? Message { get; }
    public bool IsSuccess { get { return Value is not null; } }

    public static TransitionResult<T> Success(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(value, null, null);
    }

    public static TransitionResult<T> Failure(TransitionFailureReason reason, string message)
    {
        JobContractGuards.RequireNonBlank(message, nameof(message));
        return new(null, reason, message);
    }
}

/// <summary>Immutable logical job lifecycle state enforcing eligibility, fencing, interruption, and atomic terminal rules.</summary>
public sealed record OptimizationJobState
{
    private OptimizationJobState() { }

    public Guid JobId { get; private init; }
    public string IdempotencyKey { get; private init; } = string.Empty;
    public string RequestFingerprint { get; private init; } = string.Empty;
    public string TrustedOwner { get; private init; } = string.Empty;
    public CuttingProblem Problem { get; private init; } = null!;
    public EffectiveExecutionLimits EffectiveLimits { get; private init; } = null!;
    public long ExpandedPieceCount { get; private init; }
    public JobStatus Status { get; private init; }
    public JobInterruption? PendingInterruption { get; private init; }
    public JobTerminationReason? CommittedTerminationReason { get; private init; }
    public SolverTerminationReason? RawSolverTerminationReason { get; private init; }
    public JobFailureReason? FailureReason { get; private init; }
    public string? AlgorithmName { get; private init; }
    public string? AlgorithmVersion { get; private init; }
    public DateTime? InitialStartCommittedAtUtc { get; private init; }
    public bool IsUsageEligible { get { return InitialStartCommittedAtUtc.HasValue; } }
    public bool IsTerminal { get { return Status is JobStatus.Succeeded or JobStatus.Failed or JobStatus.Cancelled or JobStatus.TimedOut; } }
    public int AttemptCount { get { return Attempts.Count; } }
    public Guid? ActiveAttemptId { get; private init; }
    public long FenceToken { get; private init; }
    public DateTime? LeaseExpiresAtUtc { get; private init; }
    public DateTime? NextAttemptAtUtc { get; private init; }
    public CuttingPlan? RetainedPlan { get; private init; }
    public DateTime CreatedAtUtc { get; private init; }
    public DateTime UpdatedAtUtc { get; private init; }
    public DateTime? CompletedAtUtc { get; private init; }
    public IReadOnlyList<JobAttemptAudit> Attempts { get; private init; } = Array.AsReadOnly(Array.Empty<JobAttemptAudit>());

    /// <summary>Creates a newly accepted durable job in <see cref="JobStatus.Queued"/> with no usage eligibility.</summary>
    public static OptimizationJobState CreateAccepted(
        Guid jobId, string idempotencyKey, string requestFingerprint, string trustedOwner,
        CuttingProblem problem, EffectiveExecutionLimits effectiveLimits, DateTime createdAtUtc)
    {
        JobContractGuards.RequireNonEmpty(jobId, nameof(jobId));
        JobContractGuards.RequireNonBlank(idempotencyKey, nameof(idempotencyKey));
        JobContractGuards.RequireNonBlank(requestFingerprint, nameof(requestFingerprint));
        JobContractGuards.RequireNonBlank(trustedOwner, nameof(trustedOwner));
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(effectiveLimits);
        JobContractGuards.RequireUtc(createdAtUtc, nameof(createdAtUtc));

        long expandedCount = 0;
        foreach (var piece in problem.Pieces) { expandedCount = checked(expandedCount + piece.Quantity); }

        return new OptimizationJobState
        {
            JobId = jobId, IdempotencyKey = idempotencyKey, RequestFingerprint = requestFingerprint,
            TrustedOwner = trustedOwner, Problem = problem, EffectiveLimits = effectiveLimits,
            ExpandedPieceCount = expandedCount, Status = JobStatus.Queued,
            CreatedAtUtc = createdAtUtc, UpdatedAtUtc = createdAtUtc
        };
    }

    public bool HasLiveLease(DateTime utcNow)
    {
        JobContractGuards.RequireUtc(utcNow, nameof(utcNow));
        return ActiveAttemptId.HasValue && LeaseExpiresAtUtc.HasValue && LeaseExpiresAtUtc.Value > utcNow;
    }

    /// <summary>Claims an unstarted attempt lease while keeping <see cref="Status"/> as <see cref="JobStatus.Queued"/> until start commits.</summary>
    public TransitionResult<OptimizationJobState> TryClaimAttempt(Guid attemptId, DateTime utcNow)
    {
        JobContractGuards.RequireNonEmpty(attemptId, nameof(attemptId));
        JobContractGuards.RequireUtc(utcNow, nameof(utcNow));
        if (IsTerminal) { return Fail(TransitionFailureReason.AlreadyTerminal, "Terminal jobs cannot be claimed."); }
        if (PendingInterruption is not null) { return Fail(TransitionFailureReason.PendingInterruptionBlocksClaim, "Pending interruption blocks new claims or retries."); }
        if (Status != JobStatus.Queued || ActiveAttemptId.HasValue) { return Fail(TransitionFailureReason.InvalidState, "Only an unleased queued job can be claimed."); }
        if (NextAttemptAtUtc.HasValue && NextAttemptAtUtc.Value > utcNow) { return Fail(TransitionFailureReason.RetryDelayNotElapsed, "Retry backoff delay has not elapsed."); }
        if (AttemptCount >= JobExecutionPolicy.MaxAttempts) { return Fail(TransitionFailureReason.RetryBudgetExhausted, "Maximum attempt limit reached."); }
        if (Attempts.Any(existing => existing.AttemptId == attemptId))
        {
            return Fail(TransitionFailureReason.DuplicateAttemptId, "Attempt identifier must be unique within a logical job.");
        }

        var nextFence = checked(FenceToken + 1);
        var attempt = new JobAttemptAudit(
            attemptId, checked(AttemptCount + 1), nextFence, AttemptStatus.Claimed,
            utcNow, null, null, SolverExecutionEvidence.NotStarted, null, null, null, null, null);
        return Ok(this with
        {
            Status = JobStatus.Queued, ActiveAttemptId = attemptId, FenceToken = nextFence,
            LeaseExpiresAtUtc = utcNow.Add(JobExecutionPolicy.LeaseDuration), NextAttemptAtUtc = null,
            UpdatedAtUtc = utcNow, Attempts = Array.AsReadOnly(Attempts.Concat([attempt]).ToArray())
        });
    }

    /// <summary>Renews an active fenced lease and surfaces any pending durable interruption.</summary>
    public TransitionResult<OptimizationJobState> RenewLease(Guid attemptId, long fenceToken, DateTime utcNow)
    {
        var guard = ValidateOwner(attemptId, fenceToken, requireLiveLease: true, utcNow);
        return guard ?? Ok(this with { LeaseExpiresAtUtc = utcNow.Add(JobExecutionPolicy.LeaseDuration), UpdatedAtUtc = utcNow });
    }

    /// <summary>Atomically transitions claimed-but-unstarted to <see cref="JobStatus.Running"/> and establishes eligibility once.</summary>
    public TransitionResult<OptimizationJobState> TryCommitStart(
        Guid attemptId, long fenceToken, string algorithmName, string algorithmVersion, DateTime utcNow)
    {
        JobContractGuards.RequireNonBlank(algorithmName, nameof(algorithmName));
        JobContractGuards.RequireNonBlank(algorithmVersion, nameof(algorithmVersion));
        var guard = ValidateOwner(attemptId, fenceToken, requireLiveLease: true, utcNow);
        if (guard is not null) { return guard; }
        if (PendingInterruption is not null) { return Fail(TransitionFailureReason.PendingInterruptionBlocksStart, "Pending interruption prevents computation start."); }

        var active = Attempts[^1];
        if (Status != JobStatus.Queued || active.Status != AttemptStatus.Claimed)
        {
            return Fail(TransitionFailureReason.InvalidState, "Job must be queued with a claimed unstarted attempt.");
        }

        return Ok(this with
        {
            Status = JobStatus.Running,
            AlgorithmName = algorithmName,
            AlgorithmVersion = algorithmVersion,
            InitialStartCommittedAtUtc = InitialStartCommittedAtUtc ?? utcNow,
            UpdatedAtUtc = utcNow,
            Attempts = ReplaceLastAttempt(Attempts, active.WithStarted(utcNow, algorithmName, algorithmVersion))
        });
    }

    /// <summary>Records the first durable interruption; immediately finalizes cancellation if no live lease exists.</summary>
    public TransitionResult<OptimizationJobState> RecordInterruption(JobInterruptionKind kind, DateTime utcNow)
    {
        if (!Enum.IsDefined(kind)) { throw new ArgumentOutOfRangeException(nameof(kind), "A defined interruption kind is required."); }
        JobContractGuards.RequireUtc(utcNow, nameof(utcNow));
        if (IsTerminal) { return Fail(TransitionFailureReason.AlreadyTerminal, "Terminal outcomes cannot be rewritten."); }
        if (PendingInterruption is not null) { return Fail(TransitionFailureReason.InterruptionAlreadyRecorded, "First durably recorded interruption wins."); }

        var withPending = this with { PendingInterruption = new JobInterruption(kind, utcNow), UpdatedAtUtc = utcNow };
        return kind == JobInterruptionKind.Cancellation && !withPending.HasLiveLease(utcNow)
            ? withPending.FinalizeLeaseFreeInterruption(utcNow)
            : Ok(withPending);
    }

    /// <summary>Atomically commits terminal outcome, attempt closure, usage evidence, and optional validated plan.</summary>
    public TransitionResult<OptimizationJobState> FinalizeTerminalOutcome(
        Guid attemptId, long fenceToken, SolverTerminationReason? rawSolverTerminationReason,
        CuttingPlan? validatedPlan, TimeSpan? executionDuration, string? algorithmName,
        string? algorithmVersion, JobFailureReason? explicitFailureReason, string? failureDetail, DateTime utcNow)
    {
        var guard = ValidateOwner(attemptId, fenceToken, requireLiveLease: true, utcNow);
        if (guard is not null) { return guard; }
        if (rawSolverTerminationReason.HasValue && !Enum.IsDefined(rawSolverTerminationReason.Value))
        {
            throw new ArgumentOutOfRangeException(nameof(rawSolverTerminationReason));
        }

        var active = Attempts[^1];
        if (!active.StartedAtUtc.HasValue && (rawSolverTerminationReason.HasValue || validatedPlan is not null))
        {
            return Fail(TransitionFailureReason.InvalidState, "Unstarted attempt cannot report solver termination or retain a plan.");
        }

        if (validatedPlan is not null && !PlanMatchesProblem(validatedPlan, Problem))
        {
            return Fail(TransitionFailureReason.InvalidPlan, "Validated plan does not match the accepted problem.");
        }

        if (validatedPlan is not null && validatedPlan.SolverTerminationReason.HasValue && rawSolverTerminationReason != validatedPlan.SolverTerminationReason)
        {
            return Fail(TransitionFailureReason.InvalidPlan, "Solver termination reason does not match the validated plan.");
        }

        var outcome = ResolveTerminalOutcome(rawSolverTerminationReason, validatedPlan, explicitFailureReason);
        if (!outcome.IsValid) { return Fail(TransitionFailureReason.InvalidPlan, outcome.ErrorMessage!); }
        if (!active.StartedAtUtc.HasValue && outcome.Status == JobStatus.Succeeded)
        {
            return Fail(TransitionFailureReason.InvalidState, "Unstarted attempt cannot succeed.");
        }

        if (HasAlgorithmMetadataConflict(active, validatedPlan, algorithmName, algorithmVersion, out var conflictReason, out var conflictMessage))
        {
            return Fail(conflictReason, conflictMessage!);
        }

        var evidence = !active.StartedAtUtc.HasValue
            ? SolverExecutionEvidence.NotStarted
            : (executionDuration.HasValue || rawSolverTerminationReason.HasValue || validatedPlan is not null
                ? SolverExecutionEvidence.Executed
                : SolverExecutionEvidence.Unknown);
        if (!ValidateEvidence(active.StartedAtUtc.HasValue, evidence, executionDuration, out var evidenceError))
        {
            return Fail(TransitionFailureReason.InvalidState, evidenceError!);
        }

        var attemptAlgorithmName = algorithmName ?? validatedPlan?.AlgorithmName ?? active.AlgorithmName;
        var attemptAlgorithmVersion = algorithmVersion ?? validatedPlan?.AlgorithmVersion ?? active.AlgorithmVersion;
        var closed = active.WithClosed(
            MapAttemptStatus(outcome.Status), utcNow, evidence, executionDuration,
            rawSolverTerminationReason, attemptAlgorithmName, attemptAlgorithmVersion, failureDetail);

        return Ok(this with
        {
            Status = outcome.Status, CommittedTerminationReason = outcome.Reason,
            RawSolverTerminationReason = rawSolverTerminationReason, FailureReason = outcome.FailureReason,
            AlgorithmName = attemptAlgorithmName ?? AlgorithmName,
            AlgorithmVersion = attemptAlgorithmVersion ?? AlgorithmVersion,
            ActiveAttemptId = null,
            LeaseExpiresAtUtc = null, NextAttemptAtUtc = null, RetainedPlan = outcome.RetainedPlan,
            UpdatedAtUtc = utcNow, CompletedAtUtc = utcNow, Attempts = ReplaceLastAttempt(Attempts, closed)
        });
    }

    /// <summary>Finalizes a pending interruption when no live attempt lease remains, without starting another solver.</summary>
    public TransitionResult<OptimizationJobState> FinalizeLeaseFreeInterruption(DateTime utcNow)
    {
        JobContractGuards.RequireUtc(utcNow, nameof(utcNow));
        if (IsTerminal) { return Fail(TransitionFailureReason.AlreadyTerminal, "Terminal outcomes cannot be rewritten."); }
        if (PendingInterruption is null) { return Fail(TransitionFailureReason.InvalidState, "No pending interruption exists to finalize."); }
        if (HasLiveLease(utcNow)) { return Fail(TransitionFailureReason.LiveLeaseActive, "Active live lease still owns finalization."); }

        var isCancel = PendingInterruption.Kind == JobInterruptionKind.Cancellation;
        var updatedAttempts = Attempts;
        if (Attempts.Count > 0 && !Attempts[^1].ClosedAtUtc.HasValue)
        {
            var active = Attempts[^1];
            var evidence = active.StartedAtUtc.HasValue ? SolverExecutionEvidence.Unknown : SolverExecutionEvidence.NotStarted;
            updatedAttempts = ReplaceLastAttempt(Attempts, active.WithClosed(
                isCancel ? AttemptStatus.Cancelled : AttemptStatus.TimedOut, utcNow, evidence, null, null,
                active.AlgorithmName, active.AlgorithmVersion, "Closed without live lease due to recorded interruption."));
        }

        return Ok(this with
        {
            Status = isCancel ? JobStatus.Cancelled : JobStatus.TimedOut,
            CommittedTerminationReason = isCancel ? JobTerminationReason.Cancelled : JobTerminationReason.TimedOut,
            FailureReason = null, ActiveAttemptId = null, FenceToken = checked(FenceToken + 1),
            LeaseExpiresAtUtc = null, NextAttemptAtUtc = null, RetainedPlan = null,
            UpdatedAtUtc = utcNow, CompletedAtUtc = utcNow, Attempts = updatedAttempts
        });
    }

    /// <summary>Closes an active or expired attempt after infrastructure interruption and schedules a bounded retry or exhausts.</summary>
    public TransitionResult<OptimizationJobState> ReconcileInfrastructureInterruption(
        Guid? expectedAttemptId, long? expectedFenceToken, SolverExecutionEvidence evidence,
        TimeSpan? executionDuration, string? failureDetail, DateTime utcNow)
    {
        JobContractGuards.RequireUtc(utcNow, nameof(utcNow));
        if (IsTerminal) { return Fail(TransitionFailureReason.AlreadyTerminal, "Terminal outcomes cannot be rewritten."); }
        if (!ActiveAttemptId.HasValue) { return Fail(TransitionFailureReason.InvalidState, "No active attempt exists to reconcile."); }
        if (expectedAttemptId.HasValue != expectedFenceToken.HasValue)
        {
            return Fail(TransitionFailureReason.InvalidState, "Both attemptId and fenceToken are required for worker reconciliation, or neither for expired-lease recovery.");
        }

        if (expectedAttemptId.HasValue)
        {
            if (ActiveAttemptId != expectedAttemptId.Value) { return Fail(TransitionFailureReason.AttemptMismatch, "Attempt does not match the active owner."); }
            if (FenceToken != expectedFenceToken!.Value) { return Fail(TransitionFailureReason.FenceMismatch, "Stale fencing token cannot reconcile."); }
            if (!HasLiveLease(utcNow)) { return Fail(TransitionFailureReason.LeaseExpired, "Attempt lease has expired."); }
        }
        else if (HasLiveLease(utcNow))
        {
            return Fail(TransitionFailureReason.LeaseNotExpired, "Cannot reconcile an unexpired lease without matching fence.");
        }

        if (PendingInterruption is not null)
        {
            return HasLiveLease(utcNow)
                ? Fail(TransitionFailureReason.PendingInterruptionBlocksClaim, "Pending interruption blocks retry; finalize interruption instead.")
                : FinalizeLeaseFreeInterruption(utcNow);
        }

        var active = Attempts[^1];
        if (!ValidateEvidence(active.StartedAtUtc.HasValue, evidence, executionDuration, out var evidenceError))
        {
            return Fail(TransitionFailureReason.InvalidState, evidenceError!);
        }

        var updatedAttempts = ReplaceLastAttempt(Attempts, active.WithClosed(
            AttemptStatus.InfrastructureInterrupted, utcNow, evidence, executionDuration, null,
            active.AlgorithmName, active.AlgorithmVersion, failureDetail));
        var nextFence = checked(FenceToken + 1);
        var retryDelay = JobExecutionPolicy.GetRetryDelay(AttemptCount);

        return Ok(retryDelay.HasValue
            ? this with
            {
                Status = JobStatus.Queued, ActiveAttemptId = null, FenceToken = nextFence, LeaseExpiresAtUtc = null,
                NextAttemptAtUtc = utcNow.Add(retryDelay.Value), UpdatedAtUtc = utcNow, Attempts = updatedAttempts
            }
            : this with
            {
                Status = JobStatus.Failed, CommittedTerminationReason = JobTerminationReason.Failed,
                FailureReason = JobFailureReason.InfrastructureRetriesExhausted, ActiveAttemptId = null,
                FenceToken = nextFence, LeaseExpiresAtUtc = null, NextAttemptAtUtc = null,
                UpdatedAtUtc = utcNow, CompletedAtUtc = utcNow, Attempts = updatedAttempts
            });
    }

    public JobStatusSnapshot ToStatusSnapshot()
    {
        return new JobStatusSnapshot(
            JobId, TrustedOwner, Status, PendingInterruption, CommittedTerminationReason, RawSolverTerminationReason,
            FailureReason, IsUsageEligible, AttemptCount, RetainedPlan is not null, CreatedAtUtc, UpdatedAtUtc, CompletedAtUtc);
    }

    public JobSummarySnapshot ToSummarySnapshot()
    {
        return new JobSummarySnapshot(
            JobId, TrustedOwner, Problem.Material, Problem.Profile, ExpandedPieceCount, Status,
            CommittedTerminationReason, FailureReason, IsUsageEligible, AttemptCount, RetainedPlan is not null,
            CreatedAtUtc, UpdatedAtUtc, CompletedAtUtc);
    }

    public JobUsageAudit ToUsageAudit()
    {
        return new JobUsageAudit(
            JobId, TrustedOwner, IsUsageEligible, InitialStartCommittedAtUtc, ExpandedPieceCount, EffectiveLimits,
            Status, CommittedTerminationReason, RawSolverTerminationReason, FailureReason, AlgorithmName, AlgorithmVersion,
            CreatedAtUtc, CompletedAtUtc, Attempts);
    }

    public CommittedJobResult? ToCommittedResult()
    {
        if (!IsTerminal || RetainedPlan is null || !CommittedTerminationReason.HasValue || !CompletedAtUtc.HasValue) { return null; }
        return new CommittedJobResult(
            JobId, Status, CommittedTerminationReason.Value, RawSolverTerminationReason,
            EffectiveLimits, RetainedPlan, CompletedAtUtc.Value);
    }

    private TransitionResult<OptimizationJobState>? ValidateOwner(Guid attemptId, long fenceToken, bool requireLiveLease, DateTime utcNow)
    {
        JobContractGuards.RequireUtc(utcNow, nameof(utcNow));
        if (IsTerminal) { return Fail(TransitionFailureReason.AlreadyTerminal, "Terminal outcomes cannot be rewritten."); }
        if (ActiveAttemptId != attemptId) { return Fail(TransitionFailureReason.AttemptMismatch, "Attempt does not match active owner."); }
        if (FenceToken != fenceToken) { return Fail(TransitionFailureReason.FenceMismatch, "Fencing token does not match current owner."); }
        if (requireLiveLease && (!LeaseExpiresAtUtc.HasValue || LeaseExpiresAtUtc.Value <= utcNow)) { return Fail(TransitionFailureReason.LeaseExpired, "Attempt lease has expired."); }
        return null;
    }

    private (bool IsValid, JobStatus Status, JobTerminationReason Reason, JobFailureReason? FailureReason, CuttingPlan? RetainedPlan, string? ErrorMessage)
        ResolveTerminalOutcome(SolverTerminationReason? rawReason, CuttingPlan? validatedPlan, JobFailureReason? explicitFailureReason)
    {
        if (PendingInterruption is not null)
        {
            var isCancel = PendingInterruption.Kind == JobInterruptionKind.Cancellation;
            return (true, isCancel ? JobStatus.Cancelled : JobStatus.TimedOut,
                isCancel ? JobTerminationReason.Cancelled : JobTerminationReason.TimedOut, null, validatedPlan, null);
        }

        if (explicitFailureReason.HasValue)
        {
            return validatedPlan is not null
                ? (false, default, default, null, null, "A failed terminal outcome cannot retain a cutting plan.")
                : (true, JobStatus.Failed, JobTerminationReason.Failed, explicitFailureReason.Value, null, null);
        }

        return rawReason switch
        {
            SolverTerminationReason.Completed when validatedPlan is null =>
                (false, default, default, null, null, "Completed execution requires a validated cutting plan."),
            SolverTerminationReason.Completed =>
                (true, JobStatus.Succeeded, JobTerminationReason.Completed, null, validatedPlan, null),
            SolverTerminationReason.WorkBudgetExhausted when validatedPlan is not null =>
                (true, JobStatus.Succeeded, JobTerminationReason.WorkBudgetExhausted, null, validatedPlan, null),
            SolverTerminationReason.WorkBudgetExhausted =>
                (true, JobStatus.Failed, JobTerminationReason.WorkBudgetExhausted, JobFailureReason.WorkBudgetExhaustedWithoutPlan, null, null),
            SolverTerminationReason.Cancelled =>
                (true, JobStatus.Cancelled, JobTerminationReason.Cancelled, null, validatedPlan, null),
            SolverTerminationReason.TimedOut =>
                (true, JobStatus.TimedOut, JobTerminationReason.TimedOut, null, validatedPlan, null),
            _ when validatedPlan is not null =>
                (false, default, default, null, null, "A failed terminal outcome cannot retain a cutting plan."),
            _ => (true, JobStatus.Failed, JobTerminationReason.Failed, JobFailureReason.SolverFailed, null, null)
        };
    }

    private static bool HasAlgorithmMetadataConflict(
        JobAttemptAudit active, CuttingPlan? validatedPlan, string? algorithmName, string? algorithmVersion,
        out TransitionFailureReason reason, out string? message)
    {
        reason = default;
        message = null;
        if (validatedPlan is not null)
        {
            if ((algorithmName is not null && !string.Equals(algorithmName, validatedPlan.AlgorithmName, StringComparison.Ordinal)) ||
                (algorithmVersion is not null && !string.Equals(algorithmVersion, validatedPlan.AlgorithmVersion, StringComparison.Ordinal)))
            {
                reason = TransitionFailureReason.InvalidPlan;
                message = "Supplied algorithm metadata does not match the validated plan.";
                return true;
            }

            if (active.StartedAtUtc.HasValue &&
                ((active.AlgorithmName is not null && !string.Equals(active.AlgorithmName, validatedPlan.AlgorithmName, StringComparison.Ordinal)) ||
                 (active.AlgorithmVersion is not null && !string.Equals(active.AlgorithmVersion, validatedPlan.AlgorithmVersion, StringComparison.Ordinal))))
            {
                reason = TransitionFailureReason.InvalidPlan;
                message = "Started attempt algorithm metadata does not match the validated plan.";
                return true;
            }
        }
        else if (active.StartedAtUtc.HasValue)
        {
            if ((algorithmName is not null && active.AlgorithmName is not null && !string.Equals(algorithmName, active.AlgorithmName, StringComparison.Ordinal)) ||
                (algorithmVersion is not null && active.AlgorithmVersion is not null && !string.Equals(algorithmVersion, active.AlgorithmVersion, StringComparison.Ordinal)))
            {
                reason = TransitionFailureReason.InvalidState;
                message = "Supplied algorithm metadata conflicts with the started attempt.";
                return true;
            }
        }

        return false;
    }

    private static TransitionResult<OptimizationJobState> Ok(OptimizationJobState state) { return TransitionResult<OptimizationJobState>.Success(state); }
    private static TransitionResult<OptimizationJobState> Fail(TransitionFailureReason reason, string message) { return TransitionResult<OptimizationJobState>.Failure(reason, message); }

    private static IReadOnlyList<JobAttemptAudit> ReplaceLastAttempt(IReadOnlyList<JobAttemptAudit> existing, JobAttemptAudit replacement)
    {
        var copy = existing.ToArray();
        copy[^1] = replacement;
        return Array.AsReadOnly(copy);
    }

    private static bool ValidateEvidence(bool hasStarted, SolverExecutionEvidence evidence, TimeSpan? executionDuration, out string? error)
    {
        error = null;
        if (!hasStarted && evidence != SolverExecutionEvidence.NotStarted) { error = "Unstarted attempt can only be closed with NotStarted evidence."; return false; }
        if (hasStarted && evidence == SolverExecutionEvidence.NotStarted) { error = "Started attempt cannot be downgraded to NotStarted evidence."; return false; }
        if (evidence != SolverExecutionEvidence.Executed && executionDuration.HasValue) { error = "Execution duration is permitted only when execution is confirmed."; return false; }
        if (executionDuration.HasValue && executionDuration.Value < TimeSpan.Zero) { error = "Execution duration must be nonnegative."; return false; }
        return true;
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

    private static bool PlanMatchesProblem(CuttingPlan plan, CuttingProblem problem)
    {
        if (!string.Equals(plan.Material, problem.Material, StringComparison.Ordinal) ||
            !string.Equals(plan.Profile, problem.Profile, StringComparison.Ordinal) ||
            !SettingsEqual(plan.Settings, problem.Settings) ||
            plan.Pieces.Count != problem.Pieces.Count)
        {
            return false;
        }

        for (var i = 0; i < problem.Pieces.Count; i++)
        {
            var (left, right) = (plan.Pieces[i], problem.Pieces[i]);
            if (!string.Equals(left.LineId, right.LineId, StringComparison.Ordinal) ||
                left.Length.InternalValue != right.Length.InternalValue ||
                left.Quantity != right.Quantity)
            {
                return false;
            }
        }

        return true;
    }

    private static bool SettingsEqual(CuttingSettings a, CuttingSettings b)
    {
        return Equals(a.Unit, b.Unit)
            && a.StockLength.InternalValue == b.StockLength.InternalValue && a.BladeWidth.InternalValue == b.BladeWidth.InternalValue
            && a.KerfAccountingMode == b.KerfAccountingMode && a.MinimumReusableLength.InternalValue == b.MinimumReusableLength.InternalValue
            && a.StartTrim.InternalValue == b.StartTrim.InternalValue && a.EndTrim.InternalValue == b.EndTrim.InternalValue
            && a.BoundaryPolicy == b.BoundaryPolicy && a.Objective == b.Objective;
    }
}
