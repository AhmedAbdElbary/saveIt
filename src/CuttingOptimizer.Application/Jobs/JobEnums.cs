namespace CuttingOptimizer.Application.Jobs;

/// <summary>Public lifecycle states for a durable optimization job.</summary>
public enum JobStatus { Queued, Running, Succeeded, Failed, Cancelled, TimedOut }

/// <summary>Winning durable termination reason committed for a terminal job.</summary>
public enum JobTerminationReason { Completed, WorkBudgetExhausted, Cancelled, TimedOut, Failed }

/// <summary>Specific durable failure category when a job commits as <see cref="JobStatus.Failed"/>.</summary>
public enum JobFailureReason
{
    SolverFailed,
    WorkBudgetExhaustedWithoutPlan,
    InvalidCandidatePlan,
    InfrastructureRetriesExhausted,
    ValidationBudgetExhausted
}

/// <summary>Durably recorded external or deadline interruption kind.</summary>
public enum JobInterruptionKind { Cancellation, Timeout }

/// <summary>Audited lifecycle status of an individual execution attempt.</summary>
public enum AttemptStatus { Claimed, Running, Succeeded, Failed, Cancelled, TimedOut, InfrastructureInterrupted }

/// <summary>Honest execution certainty for an attempt; unknown crash intervals never claim execution.</summary>
public enum SolverExecutionEvidence { NotStarted, Unknown, Executed }

/// <summary>Approved Phase 1 single-replica lease, retry, and budget constants.</summary>
public static class JobExecutionPolicy
{
    public const int MaxAttempts = 3;
    public static TimeSpan FirstRetryDelay { get; } = TimeSpan.FromSeconds(1);
    public static TimeSpan SecondRetryDelay { get; } = TimeSpan.FromSeconds(5);
    public static TimeSpan LeaseDuration { get; } = TimeSpan.FromSeconds(30);
    public static TimeSpan LeaseRenewalInterval { get; } = TimeSpan.FromSeconds(5);
    public static TimeSpan WorkerPollInterval { get; } = TimeSpan.FromSeconds(1);
    public static TimeSpan ValidationFinalizationBudget { get; } = TimeSpan.FromSeconds(5);

    /// <summary>Returns the approved backoff delay after a failed infrastructure attempt, or null when exhausted.</summary>
    public static TimeSpan? GetRetryDelay(int attemptNumber)
    {
        if (attemptNumber < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(attemptNumber), "Attempt number must be positive.");
        }

        if (attemptNumber == 1)
        {
            return FirstRetryDelay;
        }

        return attemptNumber == 2 ? SecondRetryDelay : null;
    }
}
