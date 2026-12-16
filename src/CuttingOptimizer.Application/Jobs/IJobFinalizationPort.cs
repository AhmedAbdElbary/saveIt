using CuttingOptimizer.Domain.Cutting;

namespace CuttingOptimizer.Application.Jobs;

/// <summary>Atomic command for a fenced worker to record the first durable timeout interruption.</summary>
public sealed record RecordTimeoutCommand(Guid JobId, Guid AttemptId, long FenceToken, DateTime UtcNow);

/// <summary>One atomic terminal commit payload covering job status, attempt closure, usage update, and optional validated plan.</summary>
public sealed record FinalizeJobCommand(
    Guid JobId, Guid AttemptId, long FenceToken, SolverTerminationReason? RawSolverTerminationReason,
    CuttingPlan? ValidatedPlan, TimeSpan? ExecutionDuration, string? AlgorithmName,
    string? AlgorithmVersion, JobFailureReason? FailureReason, string? FailureDetail, DateTime UtcNow);

public enum FinalizationOutcome { Finalized, FenceOrLeaseInvalid, AlreadyTerminal, NotFound }

public sealed record FinalizationResult(FinalizationOutcome Outcome, JobStatusSnapshot? Snapshot);

/// <summary>Atomic command to close an attempt interrupted by infrastructure failure or host shutdown.</summary>
public sealed record InfrastructureInterruptionCommand(
    Guid JobId, Guid AttemptId, long FenceToken, SolverExecutionEvidence ExecutionEvidence,
    TimeSpan? ExecutionDuration, string? FailureDetail, DateTime UtcNow);

public enum InfrastructureInterruptionOutcome
{
    RetryScheduled,
    ExhaustedAndFailed,
    BlockedByPendingInterruption,
    FenceOrLeaseInvalid,
    AlreadyTerminal,
    NotFound
}

public sealed record InfrastructureInterruptionResult(
    InfrastructureInterruptionOutcome Outcome, DateTime? NextAttemptAtUtc, JobStatusSnapshot? Snapshot);

/// <summary>Segregated atomic port for fenced timeout recording, terminal finalization, and infrastructure interruption handling.</summary>
public interface IJobFinalizationPort
{
    Task<InterruptionRecordResult> RecordTimeoutAsync(RecordTimeoutCommand command, CancellationToken cancellationToken = default);
    Task<FinalizationResult> FinalizeTerminalOutcomeAsync(FinalizeJobCommand command, CancellationToken cancellationToken = default);
    Task<InfrastructureInterruptionResult> RecordInfrastructureInterruptionAsync(
        InfrastructureInterruptionCommand command, CancellationToken cancellationToken = default);
}
