using System.Reflection;
using System.Runtime.CompilerServices;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.UnitTests;

public class JobLifecycleTests
{
    private static readonly DateTime T0 = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Public_statuses_and_execution_policy_match_approved_baseline()
    {
        Assert.Equal(
            [
                JobStatus.Queued,
                JobStatus.Running,
                JobStatus.Succeeded,
                JobStatus.Failed,
                JobStatus.Cancelled,
                JobStatus.TimedOut
            ],
            Enum.GetValues<JobStatus>());

        Assert.Equal(3, JobExecutionPolicy.MaxAttempts);
        Assert.Equal(TimeSpan.FromSeconds(1), JobExecutionPolicy.FirstRetryDelay);
        Assert.Equal(TimeSpan.FromSeconds(5), JobExecutionPolicy.SecondRetryDelay);
        Assert.Equal(TimeSpan.FromSeconds(30), JobExecutionPolicy.LeaseDuration);
        Assert.Equal(TimeSpan.FromSeconds(5), JobExecutionPolicy.LeaseRenewalInterval);
        Assert.Equal(TimeSpan.FromSeconds(1), JobExecutionPolicy.WorkerPollInterval);
        Assert.Equal(TimeSpan.FromSeconds(5), JobExecutionPolicy.ValidationFinalizationBudget);
        Assert.Equal(TimeSpan.FromSeconds(1), JobExecutionPolicy.GetRetryDelay(1));
        Assert.Equal(TimeSpan.FromSeconds(5), JobExecutionPolicy.GetRetryDelay(2));
        Assert.Null(JobExecutionPolicy.GetRetryDelay(3));
    }

    [Fact]
    public void Lifecycle_contracts_are_immutable_and_reject_invalid_timestamps_or_evidence()
    {
        var types = new[]
        {
            typeof(OptimizationJobState),
            typeof(JobAttemptAudit),
            typeof(JobInterruption),
            typeof(CommittedJobResult),
            typeof(JobStatusSnapshot),
            typeof(JobSummarySnapshot),
            typeof(JobUsageAudit),
            typeof(JobListQuery),
            typeof(JobListPage),
            typeof(JobSubmissionCommand)
        };

        foreach (var type in types)
        {
            Assert.All(type.GetProperties(), property =>
            {
                var setMethod = property.SetMethod;
                var isMutablePublicSetter = setMethod is not null
                    && setMethod.IsPublic
                    && !setMethod.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit));
                Assert.False(isMutablePublicSetter);
            });
        }

        Assert.Throws<ArgumentException>(() =>
        {
            return new JobInterruption(JobInterruptionKind.Cancellation, new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Unspecified));
        });

        Assert.Throws<ArgumentException>(() =>
        {
            return new JobAttemptAudit(
                Guid.NewGuid(), 1, 1, AttemptStatus.Running, T0, T0, T0.AddSeconds(1),
                SolverExecutionEvidence.Unknown, TimeSpan.FromSeconds(1), null, null, null, null);
        });

        Assert.Throws<ArgumentException>(() =>
        {
            return new JobAttemptAudit(
                Guid.NewGuid(), 1, 1, AttemptStatus.Cancelled, T0, T0, T0.AddSeconds(1),
                SolverExecutionEvidence.NotStarted, null, null, null, null, null);
        });

        Assert.Throws<ArgumentException>(() =>
        {
            return new JobAttemptAudit(
                Guid.NewGuid(), 1, 1, AttemptStatus.Cancelled, T0, null, T0.AddSeconds(1),
                SolverExecutionEvidence.Unknown, null, null, null, null, null);
        });

        Assert.Throws<ArgumentException>(() =>
        {
            return new JobAttemptAudit(
                Guid.NewGuid(), 1, 1, AttemptStatus.Cancelled, T0, null, T0.AddSeconds(1),
                SolverExecutionEvidence.Executed, null, null, null, null, null);
        });

        Assert.Throws<ArgumentException>(() =>
        {
            return new JobAttemptAudit(
                Guid.NewGuid(), 1, 1, AttemptStatus.Failed, T0, T0, T0.AddSeconds(1),
                SolverExecutionEvidence.Unknown, null, SolverTerminationReason.Completed, "HeuristicA", "1.0.0", null);
        });

        Assert.Throws<ArgumentException>(() =>
        {
            return new JobAttemptAudit(
                Guid.NewGuid(), 1, 1, AttemptStatus.Cancelled, T0, null, T0.AddSeconds(1),
                SolverExecutionEvidence.NotStarted, null, SolverTerminationReason.Cancelled, null, null, null);
        });
    }

    [Fact]
    public void Accepted_job_starts_queued_and_ineligible_with_checked_expanded_count()
    {
        var problem = CreateProblem([new("line-1", Units(48), 2), new("line-2", Units(49), 3)], blade: Units(3));
        var limits = EffectiveExecutionLimits.Create().Value!;
        var job = OptimizationJobState.CreateAccepted(
            Guid.NewGuid(), "key-1", "fp-1", "internal-owner", problem, limits, T0);

        Assert.Equal(JobStatus.Queued, job.Status);
        Assert.False(job.IsUsageEligible);
        Assert.Null(job.InitialStartCommittedAtUtc);
        Assert.Equal(0, job.AttemptCount);
        Assert.Equal(0, job.FenceToken);
        Assert.Equal(5, job.ExpandedPieceCount);
        Assert.Null(job.ActiveAttemptId);
        Assert.Null(job.ToCommittedResult());
    }

    [Fact]
    public void Claimed_but_unstarted_attempt_keeps_queued_and_ineligible_until_start_commits()
    {
        var job = CreateJob();
        var attempt1 = Guid.NewGuid();
        var claimed = job.TryClaimAttempt(attempt1, T0.AddSeconds(1)).Value!;

        Assert.Equal(JobStatus.Queued, claimed.Status);
        Assert.Equal(attempt1, claimed.ActiveAttemptId);
        Assert.Equal(1, claimed.FenceToken);
        Assert.Equal(1, claimed.AttemptCount);
        Assert.Equal(AttemptStatus.Claimed, claimed.Attempts[0].Status);
        Assert.Null(claimed.Attempts[0].StartedAtUtc);
        Assert.False(claimed.IsUsageEligible);
        Assert.True(claimed.HasLiveLease(T0.AddSeconds(30)));
        Assert.False(claimed.HasLiveLease(T0.AddSeconds(31)));

        var started = claimed.TryCommitStart(attempt1, 1, "HeuristicA", "1.0.0", T0.AddSeconds(2)).Value!;
        Assert.Equal(JobStatus.Running, started.Status);
        Assert.True(started.IsUsageEligible);
        Assert.Equal(T0.AddSeconds(2), started.InitialStartCommittedAtUtc);
        Assert.Equal("HeuristicA", started.AlgorithmName);
        Assert.Equal("1.0.0", started.AlgorithmVersion);
        Assert.Equal(AttemptStatus.Running, started.Attempts[0].Status);
        Assert.Equal(T0.AddSeconds(2), started.Attempts[0].StartedAtUtc);
        Assert.Equal("HeuristicA", started.Attempts[0].AlgorithmName);
        Assert.Equal("1.0.0", started.Attempts[0].AlgorithmVersion);
    }

    [Fact]
    public void Pre_start_crash_keeps_ineligible_while_post_start_crash_preserves_eligibility_and_unknown_duration()
    {
        var job = CreateJob();
        var attempt1 = Guid.NewGuid();
        var claimed1 = job.TryClaimAttempt(attempt1, T0.AddSeconds(1)).Value!;

        // Crash before start: lease expires and reconciles with NotStarted and no eligibility.
        var afterPreStartCrash = claimed1.ReconcileInfrastructureInterruption(
            null, null, SolverExecutionEvidence.NotStarted, null, "Pre-start lease expired", T0.AddSeconds(32)).Value!;

        Assert.Equal(JobStatus.Queued, afterPreStartCrash.Status);
        Assert.False(afterPreStartCrash.IsUsageEligible);
        Assert.Equal(T0.AddSeconds(33), afterPreStartCrash.NextAttemptAtUtc);
        Assert.Equal(SolverExecutionEvidence.NotStarted, afterPreStartCrash.Attempts[0].ExecutionEvidence);
        Assert.Null(afterPreStartCrash.Attempts[0].ExecutionDuration);

        // Retry 2 commits start -> becomes eligible, then crashes after start -> unknown evidence/duration preserved.
        var attempt2 = Guid.NewGuid();
        var claimed2 = afterPreStartCrash.TryClaimAttempt(attempt2, T0.AddSeconds(33)).Value!;
        var started2 = claimed2.TryCommitStart(attempt2, claimed2.FenceToken, "HeuristicA", "1.0.0", T0.AddSeconds(34)).Value!;
        Assert.True(started2.IsUsageEligible);
        var initialStart = started2.InitialStartCommittedAtUtc;

        var afterPostStartCrash = started2.ReconcileInfrastructureInterruption(
            null, null, SolverExecutionEvidence.Unknown, null, "Post-start worker crash", T0.AddSeconds(65)).Value!;

        Assert.Equal(JobStatus.Queued, afterPostStartCrash.Status);
        Assert.True(afterPostStartCrash.IsUsageEligible);
        Assert.Equal(initialStart, afterPostStartCrash.InitialStartCommittedAtUtc);
        Assert.Equal(T0.AddSeconds(70), afterPostStartCrash.NextAttemptAtUtc);
        Assert.Equal(SolverExecutionEvidence.Unknown, afterPostStartCrash.Attempts[1].ExecutionEvidence);
        Assert.Null(afterPostStartCrash.Attempts[1].ExecutionDuration);
        Assert.Equal("HeuristicA", afterPostStartCrash.Attempts[1].AlgorithmName);
        Assert.Equal("1.0.0", afterPostStartCrash.Attempts[1].AlgorithmVersion);

        // Attempt 3 commits start: InitialStartCommittedAtUtc remains the first start commit timestamp.
        var attempt3 = Guid.NewGuid();
        var claimed3 = afterPostStartCrash.TryClaimAttempt(attempt3, T0.AddSeconds(70)).Value!;
        var started3 = claimed3.TryCommitStart(attempt3, claimed3.FenceToken, "HeuristicA", "1.0.0", T0.AddSeconds(71)).Value!;
        Assert.Equal(initialStart, started3.InitialStartCommittedAtUtc);
    }

    [Fact]
    public void Cancellation_before_claim_finalizes_without_phantom_attempt_or_eligibility()
    {
        var job = CreateJob();
        var cancelled = job.RecordInterruption(JobInterruptionKind.Cancellation, T0.AddSeconds(1)).Value!;

        Assert.Equal(JobStatus.Cancelled, cancelled.Status);
        Assert.Equal(JobTerminationReason.Cancelled, cancelled.CommittedTerminationReason);
        Assert.False(cancelled.IsUsageEligible);
        Assert.Equal(0, cancelled.AttemptCount);
        Assert.Empty(cancelled.Attempts);
        Assert.Null(cancelled.ToCommittedResult());

        var claimRejected = cancelled.TryClaimAttempt(Guid.NewGuid(), T0.AddSeconds(2));
        Assert.False(claimRejected.IsSuccess);
        Assert.Equal(TransitionFailureReason.AlreadyTerminal, claimRejected.FailureReason);
    }

    [Fact]
    public void Cancellation_after_claim_blocks_start_and_preserves_ineligibility()
    {
        var job = CreateJob();
        var attempt1 = Guid.NewGuid();
        var claimed = job.TryClaimAttempt(attempt1, T0.AddSeconds(1)).Value!;
        var withPendingCancel = claimed.RecordInterruption(JobInterruptionKind.Cancellation, T0.AddSeconds(2)).Value!;

        Assert.Equal(JobStatus.Queued, withPendingCancel.Status);
        Assert.NotNull(withPendingCancel.PendingInterruption);

        var startBlocked = withPendingCancel.TryCommitStart(attempt1, 1, "HeuristicA", "1.0.0", T0.AddSeconds(3));
        Assert.False(startBlocked.IsSuccess);
        Assert.Equal(TransitionFailureReason.PendingInterruptionBlocksStart, startBlocked.FailureReason);

        var finalized = withPendingCancel.FinalizeTerminalOutcome(
            attempt1, 1, null, null, null, null, null, null, "Cancelled before start", T0.AddSeconds(4)).Value!;

        Assert.Equal(JobStatus.Cancelled, finalized.Status);
        Assert.False(finalized.IsUsageEligible);
        Assert.Equal(AttemptStatus.Cancelled, finalized.Attempts[0].Status);
        Assert.Equal(SolverExecutionEvidence.NotStarted, finalized.Attempts[0].ExecutionEvidence);
        Assert.Null(finalized.Attempts[0].ExecutionDuration);
    }

    [Fact]
    public void Cancellation_beats_solver_completion_until_terminal_commit_and_retains_validated_plan()
    {
        var job = CreateJob();
        var attempt1 = Guid.NewGuid();
        var started = job.TryClaimAttempt(attempt1, T0.AddSeconds(1)).Value!
            .TryCommitStart(attempt1, 1, "HeuristicA", "1.0.0", T0.AddSeconds(2)).Value!;
        var pendingCancel = started.RecordInterruption(JobInterruptionKind.Cancellation, T0.AddSeconds(3)).Value!;
        var plan = CreateValidPlan(job.Problem, SolverTerminationReason.Completed);

        var finalized = pendingCancel.FinalizeTerminalOutcome(
            attempt1, 1, SolverTerminationReason.Completed, plan, TimeSpan.FromMilliseconds(50),
            "HeuristicA", "1.0.0", null, null, T0.AddSeconds(4)).Value!;

        Assert.Equal(JobStatus.Cancelled, finalized.Status);
        Assert.Equal(JobTerminationReason.Cancelled, finalized.CommittedTerminationReason);
        Assert.Equal(SolverTerminationReason.Completed, finalized.RawSolverTerminationReason);
        Assert.True(finalized.IsUsageEligible);
        Assert.Same(plan, finalized.RetainedPlan);

        var committed = finalized.ToCommittedResult()!;
        Assert.Equal(JobStatus.Cancelled, committed.Status);
        Assert.Equal(JobTerminationReason.Cancelled, committed.CommittedTerminationReason);
        Assert.Equal(SolverTerminationReason.Completed, committed.RawSolverTerminationReason);
        Assert.Same(plan, committed.Plan);
        Assert.False(committed.Plan.OptimalityProven);
    }

    [Fact]
    public void First_durably_recorded_interruption_wins_and_terminal_state_cannot_be_rewritten()
    {
        var job = CreateJob();
        var attempt1 = Guid.NewGuid();
        var started = job.TryClaimAttempt(attempt1, T0.AddSeconds(1)).Value!
            .TryCommitStart(attempt1, 1, "HeuristicA", "1.0.0", T0.AddSeconds(2)).Value!;

        var timedOutFirst = started.RecordInterruption(JobInterruptionKind.Timeout, T0.AddSeconds(3)).Value!;
        var secondCancel = timedOutFirst.RecordInterruption(JobInterruptionKind.Cancellation, T0.AddSeconds(4));

        Assert.False(secondCancel.IsSuccess);
        Assert.Equal(TransitionFailureReason.InterruptionAlreadyRecorded, secondCancel.FailureReason);

        var finalized = timedOutFirst.FinalizeTerminalOutcome(
            attempt1, 1, SolverTerminationReason.Cancelled, null, TimeSpan.FromMilliseconds(20),
            "HeuristicA", "1.0.0", null, null, T0.AddSeconds(5)).Value!;

        Assert.Equal(JobStatus.TimedOut, finalized.Status);
        Assert.Equal(JobTerminationReason.TimedOut, finalized.CommittedTerminationReason);
        Assert.Equal(SolverTerminationReason.Cancelled, finalized.RawSolverTerminationReason);

        var rewrite = finalized.RecordInterruption(JobInterruptionKind.Cancellation, T0.AddSeconds(6));
        Assert.False(rewrite.IsSuccess);
        Assert.Equal(TransitionFailureReason.AlreadyTerminal, rewrite.FailureReason);

        // Inverse ordering: Cancellation recorded first wins over later Timeout.
        var inverseAttempt = Guid.NewGuid();
        var inverseStarted = CreateJob().TryClaimAttempt(inverseAttempt, T0.AddSeconds(1)).Value!
            .TryCommitStart(inverseAttempt, 1, "HeuristicA", "1.0.0", T0.AddSeconds(2)).Value!;
        var cancelledFirst = inverseStarted.RecordInterruption(JobInterruptionKind.Cancellation, T0.AddSeconds(3)).Value!;
        var secondTimeout = cancelledFirst.RecordInterruption(JobInterruptionKind.Timeout, T0.AddSeconds(4));

        Assert.False(secondTimeout.IsSuccess);
        Assert.Equal(TransitionFailureReason.InterruptionAlreadyRecorded, secondTimeout.FailureReason);

        var inverseFinalized = cancelledFirst.FinalizeTerminalOutcome(
            inverseAttempt, 1, SolverTerminationReason.TimedOut, null, TimeSpan.FromMilliseconds(25),
            "HeuristicA", "1.0.0", null, null, T0.AddSeconds(5)).Value!;

        Assert.Equal(JobStatus.Cancelled, inverseFinalized.Status);
        Assert.Equal(JobTerminationReason.Cancelled, inverseFinalized.CommittedTerminationReason);
        Assert.Equal(SolverTerminationReason.TimedOut, inverseFinalized.RawSolverTerminationReason);
        Assert.Equal(SolverExecutionEvidence.Executed, inverseFinalized.Attempts[0].ExecutionEvidence);
        Assert.Equal(TransitionFailureReason.AlreadyTerminal, inverseFinalized.RecordInterruption(JobInterruptionKind.Timeout, T0.AddSeconds(6)).FailureReason);
    }

    [Fact]
    public void Stale_fence_and_expired_lease_cannot_renew_start_or_commit()
    {
        var job = CreateJob();
        var attempt1 = Guid.NewGuid();
        var claimed = job.TryClaimAttempt(attempt1, T0.AddSeconds(1)).Value!;

        Assert.Equal(TransitionFailureReason.FenceMismatch, claimed.RenewLease(attempt1, 99, T0.AddSeconds(5)).FailureReason);
        Assert.Equal(TransitionFailureReason.AttemptMismatch, claimed.TryCommitStart(Guid.NewGuid(), 1, "HeuristicA", "1.0.0", T0.AddSeconds(5)).FailureReason);
        Assert.Equal(TransitionFailureReason.LeaseExpired, claimed.RenewLease(attempt1, 1, T0.AddSeconds(31)).FailureReason);
        Assert.Equal(TransitionFailureReason.LeaseExpired, claimed.TryCommitStart(attempt1, 1, "HeuristicA", "1.0.0", T0.AddSeconds(31)).FailureReason);
        Assert.Equal(TransitionFailureReason.LeaseExpired, claimed.FinalizeTerminalOutcome(
            attempt1, 1, null, null, null, null, null, JobFailureReason.SolverFailed, "expired", T0.AddSeconds(31)).FailureReason);
        Assert.Equal(TransitionFailureReason.LeaseExpired, claimed.ReconcileInfrastructureInterruption(
            attempt1, 1, SolverExecutionEvidence.NotStarted, null, "expired", T0.AddSeconds(31)).FailureReason);
        Assert.Equal(TransitionFailureReason.LeaseNotExpired, claimed.ReconcileInfrastructureInterruption(
            null, null, SolverExecutionEvidence.NotStarted, null, "still live", T0.AddSeconds(10)).FailureReason);
        Assert.Equal(TransitionFailureReason.InvalidState, claimed.ReconcileInfrastructureInterruption(
            attempt1, null, SolverExecutionEvidence.NotStarted, null, "partial id", T0.AddSeconds(10)).FailureReason);
        Assert.Equal(TransitionFailureReason.InvalidState, claimed.ReconcileInfrastructureInterruption(
            null, 1, SolverExecutionEvidence.NotStarted, null, "partial fence", T0.AddSeconds(10)).FailureReason);

        var renewed = claimed.RenewLease(attempt1, 1, T0.AddSeconds(10)).Value!;
        Assert.Equal(T0.AddSeconds(40), renewed.LeaseExpiresAtUtc);

        var reconciled = renewed.ReconcileInfrastructureInterruption(
            null, null, SolverExecutionEvidence.NotStarted, null, "Lease expired", T0.AddSeconds(41)).Value!;
        var attempt2 = Guid.NewGuid();
        var claimed2 = reconciled.TryClaimAttempt(attempt2, T0.AddSeconds(42)).Value!;

        var staleCommit = claimed2.FinalizeTerminalOutcome(
            attempt1, 1, SolverTerminationReason.Failed, null, null, null, null, null, null, T0.AddSeconds(43));
        Assert.False(staleCommit.IsSuccess);
        Assert.Equal(TransitionFailureReason.AttemptMismatch, staleCommit.FailureReason);

        var wrongFence = claimed2.FinalizeTerminalOutcome(
            attempt2, 1, SolverTerminationReason.Failed, null, null, null, null, null, null, T0.AddSeconds(43));
        Assert.False(wrongFence.IsSuccess);
        Assert.Equal(TransitionFailureReason.FenceMismatch, wrongFence.FailureReason);
    }

    [Fact]
    public void Work_budget_exhaustion_succeeds_only_with_valid_plan_and_rejects_mismatched_plan()
    {
        var job = CreateJob();
        var attempt1 = Guid.NewGuid();
        var started = job.TryClaimAttempt(attempt1, T0.AddSeconds(1)).Value!
            .TryCommitStart(attempt1, 1, "HeuristicA", "1.0.0", T0.AddSeconds(2)).Value!;
        var validPlan = CreateValidPlan(job.Problem, SolverTerminationReason.WorkBudgetExhausted);

        var succeeded = started.FinalizeTerminalOutcome(
            attempt1, 1, SolverTerminationReason.WorkBudgetExhausted, validPlan, TimeSpan.FromSeconds(1),
            null, null, null, null, T0.AddSeconds(3)).Value!;
        Assert.Equal(JobStatus.Succeeded, succeeded.Status);
        Assert.Equal(JobTerminationReason.WorkBudgetExhausted, succeeded.CommittedTerminationReason);
        Assert.Same(validPlan, succeeded.RetainedPlan);

        var failed = started.FinalizeTerminalOutcome(
            attempt1, 1, SolverTerminationReason.WorkBudgetExhausted, null, TimeSpan.FromSeconds(1),
            "HeuristicA", "1.0.0", null, null, T0.AddSeconds(3)).Value!;
        Assert.Equal(JobStatus.Failed, failed.Status);
        Assert.Equal(JobTerminationReason.WorkBudgetExhausted, failed.CommittedTerminationReason);
        Assert.Equal(JobFailureReason.WorkBudgetExhaustedWithoutPlan, failed.FailureReason);
        Assert.Null(failed.RetainedPlan);

        var otherProblem = CreateProblem([new("other-1", Units(40), 1)], blade: Units(3));
        var otherPlan = CreateValidPlan(otherProblem, SolverTerminationReason.Completed);
        var mismatched = started.FinalizeTerminalOutcome(
            attempt1, 1, SolverTerminationReason.Completed, otherPlan, TimeSpan.FromSeconds(1),
            null, null, null, null, T0.AddSeconds(3));
        Assert.False(mismatched.IsSuccess);
        Assert.Equal(TransitionFailureReason.InvalidPlan, mismatched.FailureReason);
    }

    [Fact]
    public void Infrastructure_retries_enforce_backoff_and_exhaust_at_three_attempts()
    {
        var job = CreateJob();

        var c1 = job.TryClaimAttempt(Guid.NewGuid(), T0).Value!;
        var r1 = c1.ReconcileInfrastructureInterruption(c1.ActiveAttemptId, c1.FenceToken, SolverExecutionEvidence.NotStarted, null, "err1", T0.AddSeconds(1)).Value!;
        Assert.Equal(TransitionFailureReason.RetryDelayNotElapsed, r1.TryClaimAttempt(Guid.NewGuid(), T0.AddSeconds(1)).FailureReason);

        var c2 = r1.TryClaimAttempt(Guid.NewGuid(), T0.AddSeconds(2)).Value!;
        var r2 = c2.ReconcileInfrastructureInterruption(c2.ActiveAttemptId, c2.FenceToken, SolverExecutionEvidence.NotStarted, null, "err2", T0.AddSeconds(3)).Value!;
        Assert.Equal(TransitionFailureReason.RetryDelayNotElapsed, r2.TryClaimAttempt(Guid.NewGuid(), T0.AddSeconds(7)).FailureReason);

        var c3 = r2.TryClaimAttempt(Guid.NewGuid(), T0.AddSeconds(8)).Value!;
        var r3 = c3.ReconcileInfrastructureInterruption(c3.ActiveAttemptId, c3.FenceToken, SolverExecutionEvidence.NotStarted, null, "err3", T0.AddSeconds(9)).Value!;

        Assert.Equal(JobStatus.Failed, r3.Status);
        Assert.Equal(JobTerminationReason.Failed, r3.CommittedTerminationReason);
        Assert.Equal(JobFailureReason.InfrastructureRetriesExhausted, r3.FailureReason);
        Assert.Equal(3, r3.AttemptCount);
        Assert.False(r3.IsUsageEligible);

        // Started job exhausting 3 attempts preserves algorithm provenance across closed attempts and usage audit.
        var startedJob = CreateJob();
        var s1 = startedJob.TryClaimAttempt(Guid.NewGuid(), T0).Value!;
        s1 = s1.TryCommitStart(s1.ActiveAttemptId!.Value, s1.FenceToken, "HeuristicA", "1.0.0", T0.AddSeconds(1)).Value!;
        var sr1 = s1.ReconcileInfrastructureInterruption(s1.ActiveAttemptId, s1.FenceToken, SolverExecutionEvidence.Unknown, null, "crash1", T0.AddSeconds(2)).Value!;
        var s2 = sr1.TryClaimAttempt(Guid.NewGuid(), T0.AddSeconds(3)).Value!;
        s2 = s2.TryCommitStart(s2.ActiveAttemptId!.Value, s2.FenceToken, "HeuristicA", "1.0.0", T0.AddSeconds(4)).Value!;
        var sr2 = s2.ReconcileInfrastructureInterruption(s2.ActiveAttemptId, s2.FenceToken, SolverExecutionEvidence.Executed, TimeSpan.FromMilliseconds(42), "infra-after-exec", T0.AddSeconds(5)).Value!;
        var s3 = sr2.TryClaimAttempt(Guid.NewGuid(), T0.AddSeconds(10)).Value!;
        s3 = s3.TryCommitStart(s3.ActiveAttemptId!.Value, s3.FenceToken, "HeuristicA", "1.0.0", T0.AddSeconds(11)).Value!;
        var sr3 = s3.ReconcileInfrastructureInterruption(s3.ActiveAttemptId, s3.FenceToken, SolverExecutionEvidence.Unknown, null, "crash3", T0.AddSeconds(12)).Value!;

        Assert.Equal(JobStatus.Failed, sr3.Status);
        Assert.Equal(JobFailureReason.InfrastructureRetriesExhausted, sr3.FailureReason);
        var exhaustedAudit = sr3.ToUsageAudit();
        Assert.Equal("HeuristicA", exhaustedAudit.AlgorithmName);
        Assert.Equal("1.0.0", exhaustedAudit.AlgorithmVersion);
        Assert.Equal(SolverExecutionEvidence.Executed, exhaustedAudit.Attempts[1].ExecutionEvidence);
        Assert.Equal(TimeSpan.FromMilliseconds(42), exhaustedAudit.Attempts[1].ExecutionDuration);
        Assert.All(exhaustedAudit.Attempts, attempt =>
        {
            Assert.Equal("HeuristicA", attempt.AlgorithmName);
            Assert.Equal("1.0.0", attempt.AlgorithmVersion);
        });
    }

    [Fact]
    public void Lease_free_cancellation_and_recovery_converge_without_starting_another_attempt()
    {
        // Case 1: Retry-pending eligible job cancelled during 1s backoff.
        var job = CreateJob();
        var a1 = Guid.NewGuid();
        var retryPending = job.TryClaimAttempt(a1, T0).Value!
            .TryCommitStart(a1, 1, "HeuristicA", "1.0.0", T0.AddSeconds(1)).Value!
            .ReconcileInfrastructureInterruption(a1, 1, SolverExecutionEvidence.Unknown, null, "shutdown", T0.AddSeconds(2)).Value!;

        var cancelledInBackoff = retryPending.RecordInterruption(JobInterruptionKind.Cancellation, T0.AddSeconds(2)).Value!;
        Assert.Equal(JobStatus.Cancelled, cancelledInBackoff.Status);
        Assert.True(cancelledInBackoff.IsUsageEligible);
        Assert.Equal(1, cancelledInBackoff.AttemptCount);
        Assert.Null(cancelledInBackoff.NextAttemptAtUtc);

        // Case 2: Expired pre-start claim converges via cancellation without new attempt or eligibility.
        var a2 = Guid.NewGuid();
        var expiredPreStart = CreateJob().TryClaimAttempt(a2, T0).Value!;
        var cancelledExpiredClaim = expiredPreStart.RecordInterruption(JobInterruptionKind.Cancellation, T0.AddSeconds(31)).Value!;
        Assert.Equal(JobStatus.Cancelled, cancelledExpiredClaim.Status);
        Assert.False(cancelledExpiredClaim.IsUsageEligible);
        Assert.Equal(1, cancelledExpiredClaim.AttemptCount);
        Assert.Equal(AttemptStatus.Cancelled, cancelledExpiredClaim.Attempts[0].Status);
        Assert.Equal(SolverExecutionEvidence.NotStarted, cancelledExpiredClaim.Attempts[0].ExecutionEvidence);
        Assert.Equal(2, cancelledExpiredClaim.FenceToken);

        // Case 3: Pending Timeout recorded while live, worker crashes, lease expires -> worker recovery converges without new attempt.
        var a3 = Guid.NewGuid();
        var liveTimeout = CreateJob().TryClaimAttempt(a3, T0).Value!
            .TryCommitStart(a3, 1, "HeuristicA", "1.0.0", T0.AddSeconds(1)).Value!
            .RecordInterruption(JobInterruptionKind.Timeout, T0.AddSeconds(5)).Value!;

        Assert.Equal(TransitionFailureReason.LiveLeaseActive, liveTimeout.FinalizeLeaseFreeInterruption(T0.AddSeconds(10)).FailureReason);

        var recoveredTimeout = liveTimeout.FinalizeLeaseFreeInterruption(T0.AddSeconds(31)).Value!;
        Assert.Equal(JobStatus.TimedOut, recoveredTimeout.Status);
        Assert.Equal(JobTerminationReason.TimedOut, recoveredTimeout.CommittedTerminationReason);
        Assert.True(recoveredTimeout.IsUsageEligible);
        Assert.Equal(1, recoveredTimeout.AttemptCount);
        Assert.Equal(AttemptStatus.TimedOut, recoveredTimeout.Attempts[0].Status);
        Assert.Equal(SolverExecutionEvidence.Unknown, recoveredTimeout.Attempts[0].ExecutionEvidence);
        Assert.Null(recoveredTimeout.Attempts[0].ExecutionDuration);
        Assert.Equal("HeuristicA", recoveredTimeout.Attempts[0].AlgorithmName);
        Assert.Equal("1.0.0", recoveredTimeout.Attempts[0].AlgorithmVersion);
        var timeoutAudit = recoveredTimeout.ToUsageAudit();
        Assert.Equal("HeuristicA", timeoutAudit.AlgorithmName);
        Assert.Equal("1.0.0", timeoutAudit.AlgorithmVersion);
        Assert.Equal("HeuristicA", timeoutAudit.Attempts[0].AlgorithmName);
        Assert.Equal("1.0.0", timeoutAudit.Attempts[0].AlgorithmVersion);
    }

    [Fact]
    public void Segregated_ports_and_read_outcomes_expose_focused_capabilities()
    {
        Assert.Equal(["AcceptAsync"], GetMethodNames(typeof(IJobSubmissionPort)));
        Assert.Equal(["CommitComputationStartAsync", "RenewLeaseAsync", "TryClaimNextAsync"], GetMethodNames(typeof(IJobExecutionLeasePort)));
        Assert.Equal(["RequestCancellationAsync"], GetMethodNames(typeof(IJobCancellationPort)));
        Assert.Equal(["FinalizeTerminalOutcomeAsync", "RecordInfrastructureInterruptionAsync", "RecordTimeoutAsync"], GetMethodNames(typeof(IJobFinalizationPort)));
        Assert.Equal(["FindJobsRequiringRecoveryAsync", "FindJobsRequiringRecoveryPageAsync", "ReconcileExpiredLeaseAsync", "TryFinalizeLeaseFreeInterruptionAsync"], GetMethodNames(typeof(IJobRecoveryPort)));
        Assert.Equal(["GetByIdempotencyKeyAsync", "GetCommittedResultAsync", "GetStatusAsync", "GetUsageAuditAsync", "ListJobsAsync"], GetMethodNames(typeof(IJobQueryPort)));

        Assert.Null(typeof(JobSummarySnapshot).GetProperty("Plan"));
        Assert.Null(typeof(JobSummarySnapshot).GetProperty("Bars"));
        Assert.Contains(InterruptionRecordOutcome.FenceOrLeaseInvalid, Enum.GetValues<InterruptionRecordOutcome>());
        Assert.Throws<ArgumentNullException>(() =>
        {
            return new CommittedJobResultReadOutcome(
                CommittedJobResultAvailability.Available, JobStatus.Succeeded, JobTerminationReason.Completed, null, null);
        });
    }

    [Fact]
    public void Unstarted_attempt_rejects_solver_completion_or_plan_and_started_attempt_confirms_execution_without_duration()
    {
        var job = CreateJob();
        var attempt1 = Guid.NewGuid();
        var claimed = job.TryClaimAttempt(attempt1, T0.AddSeconds(1)).Value!;
        var plan = CreateValidPlan(job.Problem, SolverTerminationReason.Completed);

        Assert.Equal(TransitionFailureReason.InvalidState, claimed.FinalizeTerminalOutcome(
            attempt1, 1, SolverTerminationReason.Completed, plan, null, null, null, null, null, T0.AddSeconds(2)).FailureReason);
        Assert.Equal(TransitionFailureReason.InvalidState, claimed.FinalizeTerminalOutcome(
            attempt1, 1, SolverTerminationReason.Failed, null, null, null, null, null, null, T0.AddSeconds(2)).FailureReason);
        Assert.Equal(TransitionFailureReason.InvalidState, claimed.FinalizeTerminalOutcome(
            attempt1, 1, null, plan, null, null, null, null, null, T0.AddSeconds(2)).FailureReason);

        var started = claimed.TryCommitStart(attempt1, 1, "HeuristicA", "1.0.0", T0.AddSeconds(2)).Value!;
        var finalizedWithoutDuration = started.FinalizeTerminalOutcome(
            attempt1, 1, SolverTerminationReason.Completed, plan, null, null, null, null, null, T0.AddSeconds(3)).Value!;
        Assert.Equal(SolverExecutionEvidence.Executed, finalizedWithoutDuration.Attempts[0].ExecutionEvidence);
        Assert.Null(finalizedWithoutDuration.Attempts[0].ExecutionDuration);

        var cancelledWithoutSolverSignal = started.RecordInterruption(JobInterruptionKind.Cancellation, T0.AddSeconds(3)).Value!
            .FinalizeTerminalOutcome(attempt1, 1, null, null, null, null, null, null, "Aborted", T0.AddSeconds(4)).Value!;
        Assert.Equal(SolverExecutionEvidence.Unknown, cancelledWithoutSolverSignal.Attempts[0].ExecutionEvidence);
        Assert.Null(cancelledWithoutSolverSignal.Attempts[0].ExecutionDuration);
        Assert.Equal("HeuristicA", cancelledWithoutSolverSignal.Attempts[0].AlgorithmName);
        Assert.Equal("1.0.0", cancelledWithoutSolverSignal.Attempts[0].AlgorithmVersion);
    }

    [Fact]
    public void Algorithm_metadata_requires_non_blank_start_inputs_and_rejects_terminal_conflicts()
    {
        var job = CreateJob();
        var attempt1 = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() =>
        {
            return new CommitStartCommand(job.JobId, attempt1, 1, " ", "1.0.0", T0);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            return new CommitStartCommand(job.JobId, attempt1, 1, "HeuristicA", "", T0);
        });

        var claimed = job.TryClaimAttempt(attempt1, T0.AddSeconds(1)).Value!;
        Assert.Throws<ArgumentException>(() =>
        {
            return claimed.TryCommitStart(attempt1, 1, "HeuristicA", " ", T0.AddSeconds(2));
        });

        var startedOtherAlg = claimed.TryCommitStart(attempt1, 1, "OtherAlg", "2.0.0", T0.AddSeconds(2)).Value!;
        var plan = CreateValidPlan(job.Problem, SolverTerminationReason.Completed);

        Assert.Equal(TransitionFailureReason.InvalidPlan, startedOtherAlg.FinalizeTerminalOutcome(
            attempt1, 1, SolverTerminationReason.Completed, plan, null, null, null, null, null, T0.AddSeconds(3)).FailureReason);

        var startedMatchingAlg = claimed.TryCommitStart(attempt1, 1, "HeuristicA", "1.0.0", T0.AddSeconds(2)).Value!;
        Assert.Equal(TransitionFailureReason.InvalidPlan, startedMatchingAlg.FinalizeTerminalOutcome(
            attempt1, 1, SolverTerminationReason.Completed, plan, null, "WrongAlg", null, null, null, T0.AddSeconds(3)).FailureReason);
        Assert.Equal(TransitionFailureReason.InvalidPlan, startedMatchingAlg.FinalizeTerminalOutcome(
            attempt1, 1, SolverTerminationReason.Completed, plan, null, null, "9.9.9", null, null, T0.AddSeconds(3)).FailureReason);
        Assert.Equal(TransitionFailureReason.InvalidPlan, startedMatchingAlg.FinalizeTerminalOutcome(
            attempt1, 1, SolverTerminationReason.WorkBudgetExhausted, plan, null, null, null, null, null, T0.AddSeconds(3)).FailureReason);
        Assert.Equal(TransitionFailureReason.InvalidPlan, startedMatchingAlg.FinalizeTerminalOutcome(
            attempt1, 1, null, plan, null, null, null, null, null, T0.AddSeconds(3)).FailureReason);
        Assert.Equal(TransitionFailureReason.InvalidState, startedMatchingAlg.FinalizeTerminalOutcome(
            attempt1, 1, SolverTerminationReason.Failed, null, null, "WrongAlg", null, null, null, T0.AddSeconds(3)).FailureReason);

        // Unstarted retry closed after an earlier started attempt does not copy attempt 1 algorithm into attempt 2 audit.
        var afterCrash = startedMatchingAlg.ReconcileInfrastructureInterruption(
            attempt1, 1, SolverExecutionEvidence.Unknown, null, "crash", T0.AddSeconds(3)).Value!;
        var attempt2 = Guid.NewGuid();
        var claimedRetry = afterCrash.TryClaimAttempt(attempt2, T0.AddSeconds(4)).Value!;
        var pendingCancel = claimedRetry.RecordInterruption(JobInterruptionKind.Cancellation, T0.AddSeconds(5)).Value!;
        var finalizedRetryCancel = pendingCancel.FinalizeTerminalOutcome(
            attempt2, claimedRetry.FenceToken, null, null, null, null, null, null, "Cancelled before retry start", T0.AddSeconds(6)).Value!;

        var retryAudit = finalizedRetryCancel.ToUsageAudit();
        Assert.Equal("HeuristicA", retryAudit.AlgorithmName);
        Assert.Equal("1.0.0", retryAudit.AlgorithmVersion);
        Assert.Equal("HeuristicA", retryAudit.Attempts[0].AlgorithmName);
        Assert.Equal("1.0.0", retryAudit.Attempts[0].AlgorithmVersion);
        Assert.Null(retryAudit.Attempts[1].AlgorithmName);
        Assert.Null(retryAudit.Attempts[1].AlgorithmVersion);
    }

    [Fact]
    public void Duplicate_attempt_id_is_rejected_across_pre_start_and_post_start_retries_without_mutating_state()
    {
        var attemptA = Guid.NewGuid();
        var attemptB = Guid.NewGuid();
        var attemptC = Guid.NewGuid();

        // Pre-start crash recovery: A -> A rejected after 1s backoff; fresh B succeeds; then A -> B -> A rejected after 5s backoff.
        var preStartCrash1 = CreateJob()
            .TryClaimAttempt(attemptA, T0).Value!
            .ReconcileInfrastructureInterruption(attemptA, 1, SolverExecutionEvidence.NotStarted, null, "pre-start crash 1", T0.AddSeconds(1)).Value!;
        Assert.False(preStartCrash1.IsUsageEligible);
        var retryReady1 = T0.AddSeconds(2);
        var duplicateAA = preStartCrash1.TryClaimAttempt(attemptA, retryReady1);
        Assert.False(duplicateAA.IsSuccess);
        Assert.Equal(TransitionFailureReason.DuplicateAttemptId, duplicateAA.FailureReason);
        Assert.Equal(1, preStartCrash1.AttemptCount);
        Assert.Equal(2, preStartCrash1.FenceToken);
        Assert.Null(preStartCrash1.ActiveAttemptId);
        Assert.Null(preStartCrash1.LeaseExpiresAtUtc);
        Assert.Equal(retryReady1, preStartCrash1.NextAttemptAtUtc);
        Assert.False(preStartCrash1.IsUsageEligible);

        var claimedB = preStartCrash1.TryClaimAttempt(attemptB, retryReady1).Value!;
        Assert.Equal(2, claimedB.AttemptCount);
        Assert.Equal(3, claimedB.FenceToken);
        Assert.Equal(attemptB, claimedB.Attempts[1].AttemptId);
        Assert.False(claimedB.IsUsageEligible);

        var preStartCrash2 = claimedB
            .ReconcileInfrastructureInterruption(attemptB, 3, SolverExecutionEvidence.NotStarted, null, "pre-start crash 2", T0.AddSeconds(3)).Value!;
        var retryReady2 = T0.AddSeconds(8);
        var duplicateABA = preStartCrash2.TryClaimAttempt(attemptA, retryReady2);
        Assert.False(duplicateABA.IsSuccess);
        Assert.Equal(TransitionFailureReason.DuplicateAttemptId, duplicateABA.FailureReason);
        Assert.Equal(2, preStartCrash2.AttemptCount);
        Assert.Equal(4, preStartCrash2.FenceToken);
        Assert.False(preStartCrash2.IsUsageEligible);

        var claimedC = preStartCrash2.TryClaimAttempt(attemptC, retryReady2).Value!;
        Assert.Equal(3, claimedC.AttemptCount);
        Assert.Equal(5, claimedC.FenceToken);

        // Post-start crash recovery preserves one eligibility event without inventing execution duration and blocks duplicate IDs.
        var postStartCrash1 = CreateJob()
            .TryClaimAttempt(attemptA, T0).Value!
            .TryCommitStart(attemptA, 1, "HeuristicA", "1.0.0", T0.AddSeconds(1)).Value!
            .ReconcileInfrastructureInterruption(attemptA, 1, SolverExecutionEvidence.Unknown, null, "post-start crash", T0.AddSeconds(2)).Value!;
        Assert.True(postStartCrash1.IsUsageEligible);
        Assert.Null(postStartCrash1.Attempts[0].ExecutionDuration);

        var duplicatePostStart = postStartCrash1.TryClaimAttempt(attemptA, T0.AddSeconds(3));
        Assert.Equal(TransitionFailureReason.DuplicateAttemptId, duplicatePostStart.FailureReason);
        Assert.True(postStartCrash1.IsUsageEligible);
        Assert.Equal(1, postStartCrash1.AttemptCount);

        var cancelledQueuedRetry = postStartCrash1.RecordInterruption(JobInterruptionKind.Cancellation, T0.AddSeconds(3)).Value!;
        Assert.Equal(JobStatus.Cancelled, cancelledQueuedRetry.Status);
        Assert.True(cancelledQueuedRetry.IsUsageEligible);
        Assert.Equal(TransitionFailureReason.AlreadyTerminal, cancelledQueuedRetry.TryClaimAttempt(attemptB, T0.AddSeconds(4)).FailureReason);
    }

    [Fact]
    public void TryClaimAttempt_preserves_failure_precedence_before_duplicate_attempt_id_check()
    {
        var attemptA = Guid.NewGuid();
        var active = CreateJob().TryClaimAttempt(attemptA, T0).Value!;
        Assert.Throws<ArgumentException>(() =>
        {
            return active.TryClaimAttempt(Guid.Empty, T0.AddSeconds(1));
        });
        Assert.Equal(TransitionFailureReason.InvalidState, active.TryClaimAttempt(attemptA, T0.AddSeconds(1)).FailureReason);

        var backoff = active.ReconcileInfrastructureInterruption(
            attemptA, 1, SolverExecutionEvidence.NotStarted, null, "crash", T0.AddSeconds(1)).Value!;
        Assert.Equal(TransitionFailureReason.RetryDelayNotElapsed, backoff.TryClaimAttempt(attemptA, T0.AddSeconds(1)).FailureReason);

        var attemptB = Guid.NewGuid();
        var attemptC = Guid.NewGuid();
        var threeAttempts = backoff
            .TryClaimAttempt(attemptB, T0.AddSeconds(2)).Value!
            .ReconcileInfrastructureInterruption(attemptB, 3, SolverExecutionEvidence.NotStarted, null, "crash 2", T0.AddSeconds(3)).Value!
            .TryClaimAttempt(attemptC, T0.AddSeconds(8)).Value!;
        var terminal = threeAttempts.FinalizeTerminalOutcome(
            attemptC, threeAttempts.FenceToken, null, null, null, null, null, JobFailureReason.SolverFailed, "failed", T0.AddSeconds(9)).Value!;
        Assert.Equal(TransitionFailureReason.AlreadyTerminal, terminal.TryClaimAttempt(attemptA, T0.AddSeconds(10)).FailureReason);
    }

    private static OptimizationJobState CreateJob()
    {
        var problem = CreateProblem([new("line-1", Units(48), 1), new("line-2", Units(49), 1)], blade: Units(3));
        var limits = EffectiveExecutionLimits.Create().Value!;
        return OptimizationJobState.CreateAccepted(
            Guid.NewGuid(), "idem-1", "fingerprint-1", "internal-owner", problem, limits, T0);
    }

    private static CuttingProblem CreateProblem(IEnumerable<RequiredPiece> pieces, Length blade)
    {
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            Units(100),
            blade,
            KerfAccountingMode.ActualCut,
            default);
        return CuttingProblemFactory.Create("Steel", "Tube", settings, pieces).Value!;
    }

    private static Length Units(long internalUnits)
    {
        return LengthOperations.FromInternalUnits(internalUnits, LengthUnit.Millimeter, allowZero: true);
    }

    private static CuttingPlan CreateValidPlan(CuttingProblem problem, SolverTerminationReason? reason)
    {
        var placements = problem.Pieces.Select(static piece =>
        {
            return new CandidatePlacement(piece.LineId, 0, piece.Length);
        }).ToArray();
        var candidate = CuttingPlanCandidate.FromProblem(
            problem,
            [new CandidateBar(placements)],
            "HeuristicA",
            "1.0.0",
            reason);
        var result = CuttingPlanValidator.Validate(problem, candidate);
        Assert.True(result.IsSuccess);
        return result.Value!;
    }

    private static string[] GetMethodNames(Type portType)
    {
        Assert.True(portType.IsInterface);
        return portType
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Select(static method => method.Name)
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();
    }
}
