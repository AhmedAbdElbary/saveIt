using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Domain.Cutting;

namespace CuttingOptimizer.Application.Jobs;

/// <summary>Atomic command to durably accept a validated cutting optimization job.</summary>
public sealed class JobSubmissionCommand(
    Guid jobId, string idempotencyKey, string requestFingerprint, string trustedOwner,
    CuttingProblem problem, EffectiveExecutionLimits effectiveLimits, DateTime submittedAtUtc)
{
    public Guid JobId { get; } = JobContractGuards.RequireNonEmpty(jobId, nameof(jobId));
    public string IdempotencyKey { get; } = JobContractGuards.RequireNonBlank(idempotencyKey, nameof(idempotencyKey));
    public string RequestFingerprint { get; } = JobContractGuards.RequireNonBlank(requestFingerprint, nameof(requestFingerprint));
    public string TrustedOwner { get; } = JobContractGuards.RequireNonBlank(trustedOwner, nameof(trustedOwner));
    public CuttingProblem Problem { get; } = problem ?? throw new ArgumentNullException(nameof(problem));
    public EffectiveExecutionLimits EffectiveLimits { get; } = effectiveLimits ?? throw new ArgumentNullException(nameof(effectiveLimits));
    public DateTime SubmittedAtUtc { get; } = JobContractGuards.RequireUtc(submittedAtUtc, nameof(submittedAtUtc));
}

/// <summary>Outcome of an atomic idempotent job-acceptance write.</summary>
public enum JobAcceptanceOutcome { Accepted, IdempotentReplay, IdempotencyConflict }

/// <summary>Result of attempting durable job acceptance.</summary>
public sealed record JobAcceptanceResult(JobAcceptanceOutcome Outcome, JobStatusSnapshot? Snapshot);

/// <summary>Segregated atomic port for durable job acceptance and idempotent replay detection.</summary>
public interface IJobSubmissionPort
{
    Task<JobAcceptanceResult> AcceptAsync(JobSubmissionCommand command, CancellationToken cancellationToken = default);
}
