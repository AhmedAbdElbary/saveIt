using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Domain.Cutting;

namespace CuttingOptimizer.Application.Jobs;

/// <summary>First durably recorded interruption on a non-terminal job.</summary>
public sealed class JobInterruption(JobInterruptionKind kind, DateTime recordedAtUtc)
{
    public JobInterruptionKind Kind { get; } = Enum.IsDefined(kind) ? kind : throw new ArgumentOutOfRangeException(nameof(kind));
    public DateTime RecordedAtUtc { get; } = JobContractGuards.RequireUtc(recordedAtUtc, nameof(recordedAtUtc));
}

/// <summary>Immutable audit record for one execution attempt, preserving unknown crash evidence honestly.</summary>
public sealed class JobAttemptAudit(
    Guid attemptId, int attemptNumber, long fenceToken, AttemptStatus status,
    DateTime claimedAtUtc, DateTime? startedAtUtc, DateTime? closedAtUtc,
    SolverExecutionEvidence executionEvidence, TimeSpan? executionDuration,
    SolverTerminationReason? rawSolverTerminationReason, string? algorithmName,
    string? algorithmVersion, string? failureDetail)
{
    public Guid AttemptId { get; } = JobContractGuards.RequireNonEmpty(attemptId, nameof(attemptId));
    public int AttemptNumber { get; } = attemptNumber > 0 ? attemptNumber : throw new ArgumentOutOfRangeException(nameof(attemptNumber));
    public long FenceToken { get; } = fenceToken > 0 ? fenceToken : throw new ArgumentOutOfRangeException(nameof(fenceToken));
    public AttemptStatus Status { get; } = Enum.IsDefined(status) ? status : throw new ArgumentOutOfRangeException(nameof(status));
    public DateTime ClaimedAtUtc { get; } = JobContractGuards.RequireUtc(claimedAtUtc, nameof(claimedAtUtc));
    public DateTime? StartedAtUtc { get; } = JobContractGuards.RequireOptionalUtc(startedAtUtc, nameof(startedAtUtc));
    public DateTime? ClosedAtUtc { get; } = JobContractGuards.RequireOptionalUtc(closedAtUtc, nameof(closedAtUtc));
    public SolverExecutionEvidence ExecutionEvidence { get; } =
        JobContractGuards.ValidateAttemptEvidence(startedAtUtc.HasValue, executionEvidence, executionDuration, rawSolverTerminationReason);
    public TimeSpan? ExecutionDuration { get; } = executionDuration;
    public SolverTerminationReason? RawSolverTerminationReason { get; } = rawSolverTerminationReason;
    public string? AlgorithmName { get; } = algorithmName;
    public string? AlgorithmVersion { get; } = algorithmVersion;
    public string? FailureDetail { get; } = failureDetail;

    internal JobAttemptAudit WithStarted(DateTime startedAtUtc, string algorithmName, string algorithmVersion)
    {
        return new JobAttemptAudit(
            AttemptId, AttemptNumber, FenceToken, AttemptStatus.Running, ClaimedAtUtc,
            startedAtUtc, null, SolverExecutionEvidence.Unknown, null, null, algorithmName, algorithmVersion, null);
    }

    internal JobAttemptAudit WithClosed(
        AttemptStatus status, DateTime closedAtUtc, SolverExecutionEvidence evidence, TimeSpan? duration,
        SolverTerminationReason? rawReason, string? algorithmName, string? algorithmVersion, string? detail)
    {
        return new JobAttemptAudit(
            AttemptId, AttemptNumber, FenceToken, status, ClaimedAtUtc, StartedAtUtc, closedAtUtc,
            evidence, duration, rawReason, algorithmName ?? AlgorithmName, algorithmVersion ?? AlgorithmVersion, detail);
    }
}

/// <summary>Committed terminal result pairing durable outcome metadata with a validated <see cref="CuttingPlan"/>.</summary>
public sealed class CommittedJobResult(
    Guid jobId, JobStatus status, JobTerminationReason committedTerminationReason,
    SolverTerminationReason? rawSolverTerminationReason, EffectiveExecutionLimits effectiveLimits,
    CuttingPlan plan, DateTime committedAtUtc)
{
    public Guid JobId { get; } = JobContractGuards.RequireNonEmpty(jobId, nameof(jobId));
    public JobStatus Status { get; } = status is JobStatus.Succeeded or JobStatus.Cancelled or JobStatus.TimedOut
        ? status : throw new ArgumentOutOfRangeException(nameof(status), "Committed plans require Succeeded, Cancelled, or TimedOut status.");
    public JobTerminationReason CommittedTerminationReason { get; } = committedTerminationReason;
    public SolverTerminationReason? RawSolverTerminationReason { get; } = rawSolverTerminationReason;
    public EffectiveExecutionLimits EffectiveLimits { get; } = effectiveLimits ?? throw new ArgumentNullException(nameof(effectiveLimits));
    public CuttingPlan Plan { get; } = plan ?? throw new ArgumentNullException(nameof(plan));
    public DateTime CommittedAtUtc { get; } = JobContractGuards.RequireUtc(committedAtUtc, nameof(committedAtUtc));
}

/// <summary>Persisted job status view without full cutting-plan geometry.</summary>
public sealed record JobStatusSnapshot(
    Guid JobId, string TrustedOwner, JobStatus Status, JobInterruption? PendingInterruption,
    JobTerminationReason? CommittedTerminationReason, SolverTerminationReason? RawSolverTerminationReason,
    JobFailureReason? FailureReason, bool IsUsageEligible, int AttemptCount, bool HasRetainedPlan,
    DateTime CreatedAtUtc, DateTime UpdatedAtUtc, DateTime? CompletedAtUtc);

/// <summary>Bounded summary row for listing jobs without materializing full cutting plans.</summary>
public sealed record JobSummarySnapshot(
    Guid JobId, string TrustedOwner, string Material, string Profile, long ExpandedPieceCount,
    JobStatus Status, JobTerminationReason? CommittedTerminationReason, JobFailureReason? FailureReason,
    bool IsUsageEligible, int AttemptCount, bool HasRetainedPlan,
    DateTime CreatedAtUtc, DateTime UpdatedAtUtc, DateTime? CompletedAtUtc);

/// <summary>Authoritative logical-job usage and per-attempt audit snapshot.</summary>
public sealed class JobUsageAudit(
    Guid jobId, string trustedOwner, bool isUsageEligible, DateTime? initialStartCommittedAtUtc,
    long expandedPieceCount, EffectiveExecutionLimits effectiveLimits, JobStatus status,
    JobTerminationReason? committedTerminationReason, SolverTerminationReason? rawSolverTerminationReason,
    JobFailureReason? failureReason, string? algorithmName, string? algorithmVersion,
    DateTime createdAtUtc, DateTime? completedAtUtc, IReadOnlyList<JobAttemptAudit> attempts)
{
    public Guid JobId { get; } = jobId;
    public string TrustedOwner { get; } = trustedOwner;
    public bool IsUsageEligible { get; } = isUsageEligible;
    public DateTime? InitialStartCommittedAtUtc { get; } = initialStartCommittedAtUtc;
    public long ExpandedPieceCount { get; } = expandedPieceCount;
    public EffectiveExecutionLimits EffectiveLimits { get; } = effectiveLimits ?? throw new ArgumentNullException(nameof(effectiveLimits));
    public JobStatus Status { get; } = status;
    public JobTerminationReason? CommittedTerminationReason { get; } = committedTerminationReason;
    public SolverTerminationReason? RawSolverTerminationReason { get; } = rawSolverTerminationReason;
    public JobFailureReason? FailureReason { get; } = failureReason;
    public string? AlgorithmName { get; } = algorithmName;
    public string? AlgorithmVersion { get; } = algorithmVersion;
    public DateTime CreatedAtUtc { get; } = createdAtUtc;
    public DateTime? CompletedAtUtc { get; } = completedAtUtc;
    public IReadOnlyList<JobAttemptAudit> Attempts { get; } = Array.AsReadOnly((attempts ?? throw new ArgumentNullException(nameof(attempts))).ToArray());
}

/// <summary>Stable keyset cursor for bounded job listing queries.</summary>
public sealed record JobListCursor(DateTime CreatedAtUtc, Guid JobId);

/// <summary>Bounded cursor query for listing persisted jobs.</summary>
public sealed class JobListQuery(int pageSize, JobListCursor? after = null)
{
    public int PageSize { get; } = pageSize > 0 ? pageSize : throw new ArgumentOutOfRangeException(nameof(pageSize));
    public JobListCursor? After { get; } = after is null ? null : new JobListCursor(JobContractGuards.RequireUtc(after.CreatedAtUtc, nameof(after)), after.JobId);
}

/// <summary>One bounded page of lightweight job summaries.</summary>
public sealed class JobListPage(IReadOnlyList<JobSummarySnapshot> items, JobListCursor? nextCursor, bool hasMore)
{
    public IReadOnlyList<JobSummarySnapshot> Items { get; } = Array.AsReadOnly((items ?? throw new ArgumentNullException(nameof(items))).ToArray());
    public JobListCursor? NextCursor { get; } = nextCursor;
    public bool HasMore { get; } = hasMore;
}

internal static class JobContractGuards
{
    public static Guid RequireNonEmpty(Guid value, string paramName)
    {
        return value == Guid.Empty ? throw new ArgumentException("Identifier must not be empty.", paramName) : value;
    }

    public static DateTime RequireUtc(DateTime value, string paramName)
    {
        return value.Kind != DateTimeKind.Utc ? throw new ArgumentException("Timestamps must have DateTimeKind.Utc.", paramName) : value;
    }

    public static DateTime? RequireOptionalUtc(DateTime? value, string paramName)
    {
        return value.HasValue ? RequireUtc(value.Value, paramName) : null;
    }

    public static string RequireNonBlank(string? value, string paramName)
    {
        return string.IsNullOrWhiteSpace(value) ? throw new ArgumentException("Value must not be null or whitespace.", paramName) : value;
    }

    public static SolverExecutionEvidence ValidateAttemptEvidence(
        bool hasStarted, SolverExecutionEvidence evidence, TimeSpan? executionDuration, SolverTerminationReason? rawSolverTerminationReason)
    {
        if (!Enum.IsDefined(evidence)) { throw new ArgumentOutOfRangeException(nameof(evidence)); }
        if (rawSolverTerminationReason.HasValue && !Enum.IsDefined(rawSolverTerminationReason.Value)) { throw new ArgumentOutOfRangeException(nameof(rawSolverTerminationReason)); }
        if (!hasStarted && evidence != SolverExecutionEvidence.NotStarted) { throw new ArgumentException("Unstarted attempt can only carry NotStarted evidence.", nameof(evidence)); }
        if (hasStarted && evidence == SolverExecutionEvidence.NotStarted) { throw new ArgumentException("Unstarted evidence cannot carry a start timestamp.", nameof(evidence)); }
        if (evidence != SolverExecutionEvidence.Executed && executionDuration.HasValue) { throw new ArgumentException("Execution duration is permitted only when execution is confirmed.", nameof(executionDuration)); }
        if (evidence != SolverExecutionEvidence.Executed && rawSolverTerminationReason.HasValue) { throw new ArgumentException("Solver termination reason is permitted only when execution is confirmed.", nameof(rawSolverTerminationReason)); }
        if (executionDuration.HasValue && executionDuration.Value < TimeSpan.Zero) { throw new ArgumentOutOfRangeException(nameof(executionDuration)); }
        return evidence;
    }
}
