namespace CuttingOptimizer.Application.Jobs;

/// <summary>Distinguishes missing, non-terminal, terminal-without-plan, and committed-plan read states.</summary>
public enum CommittedJobResultAvailability { Available, NotTerminal, TerminalWithoutPlan, NotFound }

/// <summary>Explicit committed result read outcome preventing exposure of uncommitted or missing plans.</summary>
public sealed class CommittedJobResultReadOutcome(
    CommittedJobResultAvailability availability, JobStatus? currentStatus,
    JobTerminationReason? committedTerminationReason, JobFailureReason? failureReason, CommittedJobResult? result)
{
    public CommittedJobResultAvailability Availability { get; } = Enum.IsDefined(availability)
        ? availability : throw new ArgumentOutOfRangeException(nameof(availability));
    public JobStatus? CurrentStatus { get; } = currentStatus;
    public JobTerminationReason? CommittedTerminationReason { get; } = committedTerminationReason;
    public JobFailureReason? FailureReason { get; } = failureReason;
    public CommittedJobResult? Result { get; } = availability == CommittedJobResultAvailability.Available && result is null
        ? throw new ArgumentNullException(nameof(result), "Available result requires a committed job result.")
        : result;
}

/// <summary>Segregated bounded read port for status polling, cursor listing, committed results, and usage audits.</summary>
public interface IJobQueryPort
{
    Task<JobStatusSnapshot?> GetStatusAsync(Guid jobId, CancellationToken cancellationToken = default);
    Task<JobListPage> ListJobsAsync(JobListQuery query, CancellationToken cancellationToken = default);
    Task<CommittedJobResultReadOutcome> GetCommittedResultAsync(Guid jobId, CancellationToken cancellationToken = default);
    Task<JobUsageAudit?> GetUsageAuditAsync(Guid jobId, CancellationToken cancellationToken = default);
}
