namespace CuttingOptimizer.Application.Jobs;

/// <summary>Outcome of durably requesting cancellation or timeout interruption on a job.</summary>
public enum InterruptionRecordOutcome { FinalizedImmediately, InterruptionRecordedPending, AlreadyTerminal, FenceOrLeaseInvalid, NotFound }

/// <summary>Result of an atomic interruption request or lease-free immediate convergence.</summary>
public sealed record InterruptionRecordResult(InterruptionRecordOutcome Outcome, JobStatusSnapshot? Snapshot);

/// <summary>Segregated atomic port for durable cancellation recording and immediate lease-free convergence.</summary>
public interface IJobCancellationPort
{
    Task<InterruptionRecordResult> RequestCancellationAsync(
        Guid jobId, DateTime utcNow, CancellationToken cancellationToken = default);
}
