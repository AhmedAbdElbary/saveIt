using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Application.Optimization;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.UnitTests;

public sealed class JobAttemptExecutorTests
{
    private static readonly DateTimeOffset InitialUtc = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task No_job_available_returns_idle_without_starting_or_invoking_optimizer()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var leasePort = new FakeLeasePort { ClaimResult = new ClaimAttemptResult(null) };
        var finalizationPort = new FakeFinalizationPort();
        var optimizer = new FakeOptimizer();
        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);

        var result = await executor.ExecuteNextAsync();

        Assert.Equal(JobExecutionCycleOutcome.NoJobAvailable, result.Outcome);
        Assert.Equal(0, leasePort.CommitStartCallCount);
        Assert.Equal(0, optimizer.CallCount);
        Assert.Equal(0, finalizationPort.FinalizeCallCount);
    }

    [Fact]
    public async Task Start_commit_executes_strictly_before_optimizer_invocation_and_forwards_effective_limits()
    {
        var events = new List<string>();
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var problem = CreateProblem();
        var limits = CreateLimits(evaluations: 123, executionTime: TimeSpan.FromMilliseconds(750));
        var lease = CreateLease(problem, limits);
        var validPlan = BuildSimplePlan(problem, SolverTerminationReason.Completed);

        var leasePort = new FakeLeasePort
        {
            ClaimResult = new ClaimAttemptResult(lease),
            OnCommitStart = cmd =>
            {
                events.Add($"start:{cmd.AlgorithmName}:{cmd.AlgorithmVersion}");
                return Task.FromResult(new CommitStartResult(CommitStartOutcome.Started, cmd.UtcNow, null));
            },
            OnRenewLease = cmd =>
            {
                events.Add("renew:immediate");
                return Task.FromResult(new LeaseRenewalResult(
                    LeaseRenewalOutcome.Renewed,
                    cmd.UtcNow.Add(JobExecutionPolicy.LeaseDuration),
                    null));
            }
        };
        var finalizationPort = new FakeFinalizationPort
        {
            OnFinalize = cmd =>
            {
                events.Add($"finalize:{cmd.RawSolverTerminationReason}");
                return Task.FromResult(new FinalizationResult(FinalizationOutcome.Finalized, BuildSnapshot(lease, JobStatus.Succeeded)));
            }
        };
        var optimizer = new FakeOptimizer
        {
            OnOptimize = (_, receivedLimits, _) =>
            {
                events.Add($"optimize:{receivedLimits.CandidateEvaluations}:{receivedLimits.ExecutionTime.TotalMilliseconds}");
                return CreateResult(validPlan, SolverTerminationReason.Completed, receivedLimits.CandidateEvaluations);
            }
        };

        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);
        var result = await executor.ExecuteNextAsync();

        Assert.Equal(JobExecutionCycleOutcome.CompletedTerminalCommit, result.Outcome);
        Assert.Equal(
            ["start:FakeOpt:1.0.0", "renew:immediate", "optimize:123:750", "finalize:Completed"],
            events);
        Assert.Equal(1, optimizer.CallCount);
        Assert.NotNull(finalizationPort.LastFinalizeCommand);
        Assert.NotNull(finalizationPort.LastFinalizeCommand!.ValidatedPlan);
        Assert.Equal(SolverTerminationReason.Completed, finalizationPort.LastFinalizeCommand.RawSolverTerminationReason);
    }

    [Fact]
    public async Task Failed_start_persistence_causes_zero_optimizer_invocations()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var lease = CreateLease();
        var leasePort = new FakeLeasePort
        {
            ClaimResult = new ClaimAttemptResult(lease),
            OnCommitStart = _ =>
            {
                return Task.FromException<CommitStartResult>(new InvalidOperationException("Simulated DB failure on start."));
            }
        };
        var finalizationPort = new FakeFinalizationPort();
        var optimizer = new FakeOptimizer();
        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);

        var result = await executor.ExecuteNextAsync();

        Assert.Equal(JobExecutionCycleOutcome.StartPersistenceFailed, result.Outcome);
        Assert.Equal(0, optimizer.CallCount);
        Assert.Equal(0, finalizationPort.FinalizeCallCount);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task Start_blocked_by_interruption_closes_unstarted_attempt_and_never_invokes_optimizer()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var lease = CreateLease();
        var leasePort = new FakeLeasePort
        {
            ClaimResult = new ClaimAttemptResult(lease),
            OnCommitStart = _ =>
            {
                return Task.FromResult(new CommitStartResult(
                    CommitStartOutcome.BlockedByInterruption,
                    null,
                    new JobInterruption(JobInterruptionKind.Cancellation, InitialUtc.UtcDateTime)));
            }
        };
        var finalizationPort = new FakeFinalizationPort
        {
            OnFinalize = _ =>
            {
                return Task.FromResult(new FinalizationResult(FinalizationOutcome.Finalized, BuildSnapshot(lease, JobStatus.Cancelled)));
            }
        };
        var optimizer = new FakeOptimizer();
        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);

        var result = await executor.ExecuteNextAsync();

        Assert.Equal(JobExecutionCycleOutcome.StartBlockedByInterruption, result.Outcome);
        Assert.Equal(0, optimizer.CallCount);
        Assert.Equal(1, finalizationPort.FinalizeCallCount);
        Assert.Null(finalizationPort.LastFinalizeCommand!.RawSolverTerminationReason);
        Assert.Null(finalizationPort.LastFinalizeCommand.ValidatedPlan);
        Assert.Null(finalizationPort.LastFinalizeCommand.ExecutionDuration);
    }

    [Theory]
    [InlineData(CommitStartOutcome.FenceOrLeaseInvalid)]
    [InlineData(CommitStartOutcome.AlreadyTerminal)]
    public async Task Start_rejected_causes_zero_optimizer_invocations(CommitStartOutcome outcome)
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var lease = CreateLease();
        var leasePort = new FakeLeasePort
        {
            ClaimResult = new ClaimAttemptResult(lease),
            OnCommitStart = _ =>
            {
                return Task.FromResult(new CommitStartResult(outcome, null, null));
            }
        };
        var finalizationPort = new FakeFinalizationPort();
        var optimizer = new FakeOptimizer();
        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);

        var result = await executor.ExecuteNextAsync();

        Assert.Equal(JobExecutionCycleOutcome.StartRejected, result.Outcome);
        Assert.Equal(0, optimizer.CallCount);
        Assert.Equal(0, finalizationPort.FinalizeCallCount);
    }

    [Fact]
    public async Task Lease_renewal_fires_every_five_seconds_and_surfaces_pending_cancellation_cooperatively()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var problem = CreateProblem();
        var lease = CreateLease(problem);
        var enteredOptimizer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var renewCount = 0;
        var cancelObservedInOptimizer = false;

        var leasePort = new FakeLeasePort
        {
            ClaimResult = new ClaimAttemptResult(lease),
            OnRenewLease = cmd =>
            {
                var current = Interlocked.Increment(ref renewCount);
                // Call 1: immediate post-start renewal; Call 2: first 5s periodic tick; Call 3: second 5s tick surfaces Cancellation.
                if (current <= 2)
                {
                    return Task.FromResult(new LeaseRenewalResult(
                        LeaseRenewalOutcome.Renewed,
                        cmd.UtcNow.Add(JobExecutionPolicy.LeaseDuration),
                        null));
                }

                return Task.FromResult(new LeaseRenewalResult(
                    LeaseRenewalOutcome.Renewed,
                    cmd.UtcNow.Add(JobExecutionPolicy.LeaseDuration),
                    new JobInterruption(JobInterruptionKind.Cancellation, cmd.UtcNow)));
            }
        };
        var finalizationPort = new FakeFinalizationPort
        {
            OnFinalize = _ =>
            {
                return Task.FromResult(new FinalizationResult(FinalizationOutcome.Finalized, BuildSnapshot(lease, JobStatus.Cancelled)));
            }
        };
        var optimizer = new FakeOptimizer
        {
            OnOptimize = (_, limits, token) =>
            {
                enteredOptimizer.TrySetResult();
                cancelObservedInOptimizer = token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                return CreateResult(null, SolverTerminationReason.Cancelled, limits.CandidateEvaluations);
            }
        };

        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);
        var executionTask = executor.ExecuteNextAsync();
        await enteredOptimizer.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // First 5s tick renews without interruption.
        clock.Advance(JobExecutionPolicy.LeaseRenewalInterval);
        await WaitUntilAsync(() => { return Volatile.Read(ref renewCount) >= 2; });

        // Second 5s tick surfaces pending Cancellation and triggers cooperative stop.
        clock.Advance(JobExecutionPolicy.LeaseRenewalInterval);

        var result = await executionTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(cancelObservedInOptimizer);
        Assert.Equal(3, renewCount);
        Assert.Equal(JobExecutionCycleOutcome.CompletedTerminalCommit, result.Outcome);
        Assert.Equal(0, finalizationPort.InfraInterruptionCallCount);
        Assert.Equal(1, finalizationPort.FinalizeCallCount);
        Assert.Equal(SolverTerminationReason.Cancelled, finalizationPort.LastFinalizeCommand!.RawSolverTerminationReason);
    }

    [Fact]
    public async Task Lost_lease_ownership_during_renewal_cancels_cooperatively_and_skips_terminal_commit()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var lease = CreateLease();
        var enteredOptimizer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var renewCount = 0;
        var leasePort = new FakeLeasePort
        {
            ClaimResult = new ClaimAttemptResult(lease),
            OnRenewLease = cmd =>
            {
                if (Interlocked.Increment(ref renewCount) == 1)
                {
                    return Task.FromResult(new LeaseRenewalResult(
                        LeaseRenewalOutcome.Renewed,
                        cmd.UtcNow.Add(JobExecutionPolicy.LeaseDuration),
                        null));
                }

                return Task.FromResult(new LeaseRenewalResult(LeaseRenewalOutcome.FenceMismatchOrNotFound, null, null));
            }
        };
        var finalizationPort = new FakeFinalizationPort();
        var optimizer = new FakeOptimizer
        {
            OnOptimize = (_, limits, token) =>
            {
                enteredOptimizer.TrySetResult();
                token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                return CreateResult(null, SolverTerminationReason.Cancelled, limits.CandidateEvaluations);
            }
        };

        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);
        var executionTask = executor.ExecuteNextAsync();
        await enteredOptimizer.Task.WaitAsync(TimeSpan.FromSeconds(5));

        clock.Advance(JobExecutionPolicy.LeaseRenewalInterval);
        var result = await executionTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(JobExecutionCycleOutcome.LeaseOwnershipLost, result.Outcome);
        Assert.Equal(0, finalizationPort.FinalizeCallCount);
        Assert.Equal(0, finalizationPort.InfraInterruptionCallCount);
    }

    [Fact]
    public async Task Transient_renewal_error_is_surfaced_without_aborting_healthy_completion()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var problem = CreateProblem();
        var lease = CreateLease(problem);
        var validPlan = BuildSimplePlan(problem, SolverTerminationReason.Completed);
        var enteredOptimizer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var renewalAttempted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishOptimizer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var renewCount = 0;
        var leasePort = new FakeLeasePort
        {
            ClaimResult = new ClaimAttemptResult(lease),
            OnRenewLease = cmd =>
            {
                if (Interlocked.Increment(ref renewCount) == 1)
                {
                    return Task.FromResult(new LeaseRenewalResult(
                        LeaseRenewalOutcome.Renewed,
                        cmd.UtcNow.Add(JobExecutionPolicy.LeaseDuration),
                        null));
                }

                renewalAttempted.TrySetResult();
                return Task.FromException<LeaseRenewalResult>(new IOException("Transient network blip."));
            }
        };
        var finalizationPort = new FakeFinalizationPort();
        var optimizer = new FakeOptimizer
        {
            OnOptimize = (_, limits, _) =>
            {
                enteredOptimizer.TrySetResult();
                finishOptimizer.Task.GetAwaiter().GetResult();
                return CreateResult(validPlan, SolverTerminationReason.Completed, limits.CandidateEvaluations);
            }
        };

        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);
        var executionTask = executor.ExecuteNextAsync();
        await enteredOptimizer.Task.WaitAsync(TimeSpan.FromSeconds(5));

        clock.Advance(JobExecutionPolicy.LeaseRenewalInterval);
        await renewalAttempted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        finishOptimizer.TrySetResult();

        var result = await executionTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(JobExecutionCycleOutcome.CompletedTerminalCommit, result.Outcome);
        Assert.IsType<IOException>(result.Error);
        Assert.Equal(1, finalizationPort.FinalizeCallCount);
    }

    [Fact]
    public async Task Host_shutdown_without_durable_interruption_records_infrastructure_interruption_not_user_cancellation()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var lease = CreateLease();
        var enteredOptimizer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stoppingCts = new CancellationTokenSource();

        var leasePort = new FakeLeasePort { ClaimResult = new ClaimAttemptResult(lease) };
        var finalizationPort = new FakeFinalizationPort();
        var optimizer = new FakeOptimizer
        {
            OnOptimize = (_, limits, token) =>
            {
                enteredOptimizer.TrySetResult();
                token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                return CreateResult(null, SolverTerminationReason.Cancelled, limits.CandidateEvaluations);
            }
        };

        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);
        var executionTask = executor.ExecuteNextAsync(stoppingCts.Token);
        await enteredOptimizer.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await stoppingCts.CancelAsync();
        var result = await executionTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(JobExecutionCycleOutcome.InfrastructureInterrupted, result.Outcome);
        Assert.Equal(1, finalizationPort.InfraInterruptionCallCount);
        Assert.Equal(0, finalizationPort.FinalizeCallCount);
        Assert.Equal(SolverExecutionEvidence.Executed, finalizationPort.LastInfraCommand!.ExecutionEvidence);
        Assert.NotNull(finalizationPort.LastInfraCommand.ExecutionDuration);
    }

    [Fact]
    public async Task Host_shutdown_with_observed_durable_cancellation_finalizes_as_user_cancelled()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var lease = CreateLease();
        var enteredOptimizer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stoppingCts = new CancellationTokenSource();

        var renewCount = 0;
        var leasePort = new FakeLeasePort
        {
            ClaimResult = new ClaimAttemptResult(lease),
            OnRenewLease = cmd =>
            {
                if (Interlocked.Increment(ref renewCount) == 1)
                {
                    return Task.FromResult(new LeaseRenewalResult(
                        LeaseRenewalOutcome.Renewed,
                        cmd.UtcNow.Add(JobExecutionPolicy.LeaseDuration),
                        null));
                }

                return Task.FromResult(new LeaseRenewalResult(
                    LeaseRenewalOutcome.Renewed,
                    cmd.UtcNow.Add(JobExecutionPolicy.LeaseDuration),
                    new JobInterruption(JobInterruptionKind.Cancellation, cmd.UtcNow)));
            }
        };
        var finalizationPort = new FakeFinalizationPort
        {
            OnFinalize = _ =>
            {
                return Task.FromResult(new FinalizationResult(FinalizationOutcome.Finalized, BuildSnapshot(lease, JobStatus.Cancelled)));
            }
        };
        var optimizer = new FakeOptimizer
        {
            OnOptimize = (_, limits, token) =>
            {
                enteredOptimizer.TrySetResult();
                token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                return CreateResult(null, SolverTerminationReason.Cancelled, limits.CandidateEvaluations);
            }
        };

        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);
        var executionTask = executor.ExecuteNextAsync(stoppingCts.Token);
        await enteredOptimizer.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Durable cancellation observed before host shutdown.
        clock.Advance(JobExecutionPolicy.LeaseRenewalInterval);
        await stoppingCts.CancelAsync();

        var result = await executionTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(JobExecutionCycleOutcome.CompletedTerminalCommit, result.Outcome);
        Assert.Equal(0, finalizationPort.InfraInterruptionCallCount);
        Assert.Equal(1, finalizationPort.FinalizeCallCount);
        Assert.Equal(SolverTerminationReason.Cancelled, finalizationPort.LastFinalizeCommand!.RawSolverTerminationReason);
    }

    [Fact]
    public async Task Host_shutdown_after_claim_before_start_commit_records_not_started_infrastructure_interruption()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var lease = CreateLease();
        using var stoppingCts = new CancellationTokenSource();

        var leasePort = new FakeLeasePort
        {
            ClaimResult = new ClaimAttemptResult(lease),
            OnClaim = () =>
            {
                stoppingCts.Cancel();
            }
        };
        var finalizationPort = new FakeFinalizationPort();
        var optimizer = new FakeOptimizer();
        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);

        var result = await executor.ExecuteNextAsync(stoppingCts.Token);

        Assert.Equal(JobExecutionCycleOutcome.StoppedBeforeStart, result.Outcome);
        Assert.Equal(0, leasePort.CommitStartCallCount);
        Assert.Equal(0, optimizer.CallCount);
        Assert.Equal(1, finalizationPort.InfraInterruptionCallCount);
        Assert.Equal(SolverExecutionEvidence.NotStarted, finalizationPort.LastInfraCommand!.ExecutionEvidence);
        Assert.Null(finalizationPort.LastInfraCommand.ExecutionDuration);
    }

    [Fact]
    public async Task Host_shutdown_after_non_cancelled_completed_result_still_finalizes_atomically()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var problem = CreateProblem();
        var lease = CreateLease(problem);
        var validPlan = BuildSimplePlan(problem, SolverTerminationReason.Completed);
        using var stoppingCts = new CancellationTokenSource();

        var leasePort = new FakeLeasePort { ClaimResult = new ClaimAttemptResult(lease) };
        var finalizationPort = new FakeFinalizationPort();
        var optimizer = new FakeOptimizer
        {
            OnOptimize = (_, limits, _) =>
            {
                stoppingCts.Cancel();
                return CreateResult(validPlan, SolverTerminationReason.Completed, limits.CandidateEvaluations);
            }
        };

        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);
        var result = await executor.ExecuteNextAsync(stoppingCts.Token);

        Assert.Equal(JobExecutionCycleOutcome.CompletedTerminalCommit, result.Outcome);
        Assert.Equal(0, finalizationPort.InfraInterruptionCallCount);
        Assert.Equal(1, finalizationPort.FinalizeCallCount);
        Assert.NotNull(finalizationPort.LastFinalizeCommand!.ValidatedPlan);
    }

    [Fact]
    public async Task Solver_timeout_records_timeout_interruption_before_atomic_finalization()
    {
        var events = new List<string>();
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var problem = CreateProblem();
        var lease = CreateLease(problem);
        var retainedPlan = BuildSimplePlan(problem, SolverTerminationReason.TimedOut);

        var leasePort = new FakeLeasePort { ClaimResult = new ClaimAttemptResult(lease) };
        var finalizationPort = new FakeFinalizationPort
        {
            OnRecordTimeout = _ =>
            {
                events.Add("record-timeout");
                return Task.FromResult(new InterruptionRecordResult(
                    InterruptionRecordOutcome.InterruptionRecordedPending,
                    BuildSnapshot(lease, JobStatus.Running)));
            },
            OnFinalize = cmd =>
            {
                events.Add($"finalize:{cmd.RawSolverTerminationReason}");
                return Task.FromResult(new FinalizationResult(FinalizationOutcome.Finalized, BuildSnapshot(lease, JobStatus.TimedOut)));
            }
        };
        var optimizer = new FakeOptimizer
        {
            OnOptimize = (_, limits, _) =>
            {
                return CreateResult(retainedPlan, SolverTerminationReason.TimedOut, limits.CandidateEvaluations);
            }
        };

        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);
        var result = await executor.ExecuteNextAsync();

        Assert.Equal(JobExecutionCycleOutcome.CompletedTerminalCommit, result.Outcome);
        Assert.Equal(["record-timeout", "finalize:TimedOut"], events);
    }

    [Fact]
    public async Task Pre_commit_validation_budget_expiry_commits_validation_budget_exhausted_without_plan()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var problem = CreateProblem();
        var lease = CreateLease(problem);
        var plan = BuildSimplePlan(problem, SolverTerminationReason.Completed);

        var leasePort = new FakeLeasePort { ClaimResult = new ClaimAttemptResult(lease) };
        var finalizationPort = new FakeFinalizationPort();
        var optimizer = new FakeOptimizer
        {
            OnOptimize = (_, limits, _) =>
            {
                return CreateResult(plan, SolverTerminationReason.Completed, limits.CandidateEvaluations);
            }
        };

        var executor = new JobAttemptExecutor(
            leasePort,
            finalizationPort,
            optimizer,
            clock,
            (p, c) =>
            {
                clock.Advance(JobExecutionPolicy.ValidationFinalizationBudget);
                return CuttingPlanValidator.Validate(p, c);
            });

        var result = await executor.ExecuteNextAsync();

        Assert.Equal(JobExecutionCycleOutcome.CompletedTerminalCommit, result.Outcome);
        Assert.Equal(1, finalizationPort.FinalizeCallCount);
        Assert.Null(finalizationPort.LastFinalizeCommand!.ValidatedPlan);
        Assert.Equal(SolverTerminationReason.Completed, finalizationPort.LastFinalizeCommand.RawSolverTerminationReason);
        Assert.Equal(JobFailureReason.ValidationBudgetExhausted, finalizationPort.LastFinalizeCommand.FailureReason);
    }

    [Fact]
    public async Task Invalid_candidate_plan_commits_invalid_candidate_plan_without_plan()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var problem = CreateProblem();
        var lease = CreateLease(problem);
        var plan = BuildSimplePlan(problem, SolverTerminationReason.Completed);

        var leasePort = new FakeLeasePort { ClaimResult = new ClaimAttemptResult(lease) };
        var finalizationPort = new FakeFinalizationPort();
        var optimizer = new FakeOptimizer
        {
            OnOptimize = (_, limits, _) =>
            {
                return CreateResult(plan, SolverTerminationReason.Completed, limits.CandidateEvaluations);
            }
        };

        var executor = new JobAttemptExecutor(
            leasePort,
            finalizationPort,
            optimizer,
            clock,
            (_, _) =>
            {
                return CreationResult<CuttingPlan>.Failure([new ValidationError("plan", "Simulated invariant failure.")]);
            });

        var result = await executor.ExecuteNextAsync();

        Assert.Equal(JobExecutionCycleOutcome.CompletedTerminalCommit, result.Outcome);
        Assert.Equal(1, finalizationPort.FinalizeCallCount);
        Assert.Null(finalizationPort.LastFinalizeCommand!.ValidatedPlan);
        Assert.Equal(SolverTerminationReason.Completed, finalizationPort.LastFinalizeCommand.RawSolverTerminationReason);
        Assert.Equal(JobFailureReason.InvalidCandidatePlan, finalizationPort.LastFinalizeCommand.FailureReason);
    }

    [Fact]
    public async Task Finalization_persistence_failure_does_not_emit_competing_validation_budget_exhausted_write()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var problem = CreateProblem();
        var lease = CreateLease(problem);
        var plan = BuildSimplePlan(problem, SolverTerminationReason.Completed);

        var leasePort = new FakeLeasePort { ClaimResult = new ClaimAttemptResult(lease) };
        var finalizationPort = new FakeFinalizationPort
        {
            OnFinalize = _ =>
            {
                return Task.FromException<FinalizationResult>(new TimeoutException("Simulated DB commit timeout."));
            }
        };
        var optimizer = new FakeOptimizer
        {
            OnOptimize = (_, limits, _) =>
            {
                return CreateResult(plan, SolverTerminationReason.Completed, limits.CandidateEvaluations);
            }
        };

        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);
        var result = await executor.ExecuteNextAsync();

        Assert.Equal(JobExecutionCycleOutcome.FinalizationPersistenceFailed, result.Outcome);
        Assert.Equal(1, finalizationPort.FinalizeCallCount);
        Assert.IsType<TimeoutException>(result.Error);
    }

    [Fact]
    public async Task Work_budget_exhausted_with_and_without_plan_and_solver_exception_map_correctly()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var problem = CreateProblem();
        var lease = CreateLease(problem);
        var exhaustedPlan = BuildSimplePlan(problem, SolverTerminationReason.WorkBudgetExhausted);

        // With plan -> passes WorkBudgetExhausted + validated plan (QD-041).
        var fp1 = new FakeFinalizationPort();
        var r1 = await new JobAttemptExecutor(
            new FakeLeasePort { ClaimResult = new ClaimAttemptResult(lease) },
            fp1,
            new FakeOptimizer
            {
                OnOptimize = (_, limits, _) =>
                {
                    return CreateResult(exhaustedPlan, SolverTerminationReason.WorkBudgetExhausted, limits.CandidateEvaluations);
                }
            },
            clock).ExecuteNextAsync();

        Assert.Equal(JobExecutionCycleOutcome.CompletedTerminalCommit, r1.Outcome);
        Assert.Equal(SolverTerminationReason.WorkBudgetExhausted, fp1.LastFinalizeCommand!.RawSolverTerminationReason);
        Assert.NotNull(fp1.LastFinalizeCommand.ValidatedPlan);

        // Without plan -> passes WorkBudgetExhausted + null plan (QD-041).
        var fp2 = new FakeFinalizationPort();
        var r2 = await new JobAttemptExecutor(
            new FakeLeasePort { ClaimResult = new ClaimAttemptResult(lease) },
            fp2,
            new FakeOptimizer
            {
                OnOptimize = (_, limits, _) =>
                {
                    return CreateResult(null, SolverTerminationReason.WorkBudgetExhausted, limits.CandidateEvaluations);
                }
            },
            clock).ExecuteNextAsync();

        Assert.Equal(JobExecutionCycleOutcome.CompletedTerminalCommit, r2.Outcome);
        Assert.Equal(SolverTerminationReason.WorkBudgetExhausted, fp2.LastFinalizeCommand!.RawSolverTerminationReason);
        Assert.Null(fp2.LastFinalizeCommand.ValidatedPlan);

        // Unhandled optimizer exception -> Failed(SolverFailed).
        var fp3 = new FakeFinalizationPort();
        var r3 = await new JobAttemptExecutor(
            new FakeLeasePort { ClaimResult = new ClaimAttemptResult(lease) },
            fp3,
            new FakeOptimizer
            {
                OnOptimize = (_, _, _) =>
                {
                    throw new InvalidOperationException("Deterministic solver boom.");
                }
            },
            clock).ExecuteNextAsync();

        Assert.Equal(JobExecutionCycleOutcome.CompletedTerminalCommit, r3.Outcome);
        Assert.Equal(JobFailureReason.SolverFailed, fp3.LastFinalizeCommand!.FailureReason);
        Assert.Null(fp3.LastFinalizeCommand.ValidatedPlan);

        // Solver-reported Failed -> preserves RawSolverTerminationReason.Failed.
        var fp4 = new FakeFinalizationPort();
        var r4 = await new JobAttemptExecutor(
            new FakeLeasePort { ClaimResult = new ClaimAttemptResult(lease) },
            fp4,
            new FakeOptimizer
            {
                OnOptimize = (_, limits, _) =>
                {
                    return CreateResult(null, SolverTerminationReason.Failed, limits.CandidateEvaluations);
                }
            },
            clock).ExecuteNextAsync();

        Assert.Equal(JobExecutionCycleOutcome.CompletedTerminalCommit, r4.Outcome);
        Assert.Equal(JobFailureReason.SolverFailed, fp4.LastFinalizeCommand!.FailureReason);
        Assert.Equal(SolverTerminationReason.Failed, fp4.LastFinalizeCommand.RawSolverTerminationReason);
        Assert.Null(fp4.LastFinalizeCommand.ValidatedPlan);
    }

    [Fact]
    public async Task Infrastructure_interruption_blocked_by_pending_interruption_honors_durable_interruption()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var lease = CreateLease();
        var enteredOptimizer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stoppingCts = new CancellationTokenSource();

        var leasePort = new FakeLeasePort { ClaimResult = new ClaimAttemptResult(lease) };
        var finalizationPort = new FakeFinalizationPort
        {
            OnInfraInterruption = _ =>
            {
                return Task.FromResult(new InfrastructureInterruptionResult(
                    InfrastructureInterruptionOutcome.BlockedByPendingInterruption,
                    null,
                    BuildSnapshot(lease, JobStatus.Running)));
            },
            OnFinalize = _ =>
            {
                return Task.FromResult(new FinalizationResult(FinalizationOutcome.Finalized, BuildSnapshot(lease, JobStatus.Cancelled)));
            }
        };
        var optimizer = new FakeOptimizer
        {
            OnOptimize = (_, limits, token) =>
            {
                enteredOptimizer.TrySetResult();
                token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                return CreateResult(null, SolverTerminationReason.Cancelled, limits.CandidateEvaluations);
            }
        };

        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);
        var executionTask = executor.ExecuteNextAsync(stoppingCts.Token);
        await enteredOptimizer.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await stoppingCts.CancelAsync();
        var result = await executionTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(JobExecutionCycleOutcome.CompletedTerminalCommit, result.Outcome);
        Assert.Equal(1, finalizationPort.InfraInterruptionCallCount);
        Assert.Equal(1, finalizationPort.FinalizeCallCount);
    }

    [Fact]
    public async Task Host_shutdown_before_start_blocked_by_pending_interruption_finalizes_unstarted_attempt()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var lease = CreateLease();
        using var stoppingCts = new CancellationTokenSource();

        var leasePort = new FakeLeasePort
        {
            ClaimResult = new ClaimAttemptResult(lease),
            OnClaim = () =>
            {
                stoppingCts.Cancel();
            }
        };
        var finalizationPort = new FakeFinalizationPort
        {
            OnInfraInterruption = _ =>
            {
                return Task.FromResult(new InfrastructureInterruptionResult(
                    InfrastructureInterruptionOutcome.BlockedByPendingInterruption,
                    null,
                    BuildSnapshot(lease, JobStatus.Queued)));
            },
            OnFinalize = _ =>
            {
                return Task.FromResult(new FinalizationResult(FinalizationOutcome.Finalized, BuildSnapshot(lease, JobStatus.Cancelled)));
            }
        };
        var optimizer = new FakeOptimizer();

        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);
        var result = await executor.ExecuteNextAsync(stoppingCts.Token);

        Assert.Equal(JobExecutionCycleOutcome.CompletedTerminalCommit, result.Outcome);
        Assert.Equal(0, leasePort.CommitStartCallCount);
        Assert.Equal(0, optimizer.CallCount);
        Assert.Equal(1, finalizationPort.InfraInterruptionCallCount);
        Assert.Equal(SolverExecutionEvidence.NotStarted, finalizationPort.LastInfraCommand!.ExecutionEvidence);
        Assert.Equal(1, finalizationPort.FinalizeCallCount);
        Assert.Null(finalizationPort.LastFinalizeCommand!.RawSolverTerminationReason);
        Assert.Null(finalizationPort.LastFinalizeCommand.ValidatedPlan);
        Assert.Null(finalizationPort.LastFinalizeCommand.ExecutionDuration);
    }

    [Theory]
    [InlineData(LeaseRenewalOutcome.FenceMismatchOrNotFound)]
    [InlineData(LeaseRenewalOutcome.AlreadyTerminal)]
    public async Task Immediate_post_start_renewal_runs_before_optimizer_and_aborts_on_lost_lease(LeaseRenewalOutcome outcome)
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var lease = CreateLease();
        var leasePort = new FakeLeasePort
        {
            ClaimResult = new ClaimAttemptResult(lease),
            OnRenewLease = _ =>
            {
                return Task.FromResult(new LeaseRenewalResult(outcome, null, null));
            }
        };
        var finalizationPort = new FakeFinalizationPort();
        var optimizer = new FakeOptimizer();

        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);
        var result = await executor.ExecuteNextAsync();

        Assert.Equal(JobExecutionCycleOutcome.LeaseOwnershipLost, result.Outcome);
        Assert.Equal(1, leasePort.CommitStartCallCount);
        Assert.Equal(0, optimizer.CallCount);
        Assert.Equal(0, finalizationPort.FinalizeCallCount);
        Assert.Equal(0, finalizationPort.InfraInterruptionCallCount);
    }

    [Fact]
    public async Task Immediate_post_start_renewal_honors_pending_interruption_with_zero_optimizer_invocations()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var lease = CreateLease();
        var leasePort = new FakeLeasePort
        {
            ClaimResult = new ClaimAttemptResult(lease),
            OnRenewLease = cmd =>
            {
                return Task.FromResult(new LeaseRenewalResult(
                    LeaseRenewalOutcome.Renewed,
                    cmd.UtcNow.Add(JobExecutionPolicy.LeaseDuration),
                    new JobInterruption(JobInterruptionKind.Cancellation, cmd.UtcNow)));
            }
        };
        var finalizationPort = new FakeFinalizationPort
        {
            OnFinalize = _ =>
            {
                return Task.FromResult(new FinalizationResult(FinalizationOutcome.Finalized, BuildSnapshot(lease, JobStatus.Cancelled)));
            }
        };
        var optimizer = new FakeOptimizer();

        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);
        var result = await executor.ExecuteNextAsync();

        Assert.Equal(JobExecutionCycleOutcome.CompletedTerminalCommit, result.Outcome);
        Assert.Equal(1, leasePort.CommitStartCallCount);
        Assert.Equal(0, optimizer.CallCount);
        Assert.Equal(1, finalizationPort.FinalizeCallCount);
        Assert.Null(finalizationPort.LastFinalizeCommand!.RawSolverTerminationReason);
        Assert.Null(finalizationPort.LastFinalizeCommand.ValidatedPlan);
        Assert.Null(finalizationPort.LastFinalizeCommand.ExecutionDuration);
    }

    [Fact]
    public async Task Host_shutdown_during_immediate_post_start_renewal_records_unknown_infrastructure_interruption()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var lease = CreateLease();
        using var stoppingCts = new CancellationTokenSource();

        var leasePort = new FakeLeasePort
        {
            ClaimResult = new ClaimAttemptResult(lease),
            OnRenewLease = _ =>
            {
                stoppingCts.Cancel();
                return Task.FromException<LeaseRenewalResult>(new OperationCanceledException(stoppingCts.Token));
            }
        };
        var finalizationPort = new FakeFinalizationPort();
        var optimizer = new FakeOptimizer();

        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);
        var result = await executor.ExecuteNextAsync(stoppingCts.Token);

        Assert.Equal(JobExecutionCycleOutcome.InfrastructureInterrupted, result.Outcome);
        Assert.Equal(1, leasePort.CommitStartCallCount);
        Assert.Equal(0, optimizer.CallCount);
        Assert.Equal(1, finalizationPort.InfraInterruptionCallCount);
        Assert.Equal(SolverExecutionEvidence.Unknown, finalizationPort.LastInfraCommand!.ExecutionEvidence);
        Assert.Null(finalizationPort.LastInfraCommand.ExecutionDuration);
    }

    [Fact]
    public async Task Timed_out_solver_whose_validation_exhausts_budget_records_timeout_before_finalizing()
    {
        var events = new List<string>();
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var problem = CreateProblem();
        var lease = CreateLease(problem);
        var retainedPlan = BuildSimplePlan(problem, SolverTerminationReason.TimedOut);

        var leasePort = new FakeLeasePort { ClaimResult = new ClaimAttemptResult(lease) };
        var finalizationPort = new FakeFinalizationPort
        {
            OnRecordTimeout = _ =>
            {
                events.Add("record-timeout");
                return Task.FromResult(new InterruptionRecordResult(
                    InterruptionRecordOutcome.InterruptionRecordedPending,
                    new JobStatusSnapshot(
                        lease.JobId, "internal-owner", JobStatus.Running,
                        new JobInterruption(JobInterruptionKind.Timeout, InitialUtc.UtcDateTime),
                        null, null, null, true, 1, false, InitialUtc.UtcDateTime, InitialUtc.UtcDateTime, null)));
            },
            OnFinalize = cmd =>
            {
                events.Add($"finalize:{cmd.FailureReason}");
                return Task.FromResult(new FinalizationResult(FinalizationOutcome.Finalized, BuildSnapshot(lease, JobStatus.TimedOut)));
            }
        };
        var optimizer = new FakeOptimizer
        {
            OnOptimize = (_, limits, _) =>
            {
                return CreateResult(retainedPlan, SolverTerminationReason.TimedOut, limits.CandidateEvaluations);
            }
        };

        var executor = new JobAttemptExecutor(
            leasePort,
            finalizationPort,
            optimizer,
            clock,
            (p, c) =>
            {
                events.Add("validate");
                clock.Advance(JobExecutionPolicy.ValidationFinalizationBudget);
                return CuttingPlanValidator.Validate(p, c);
            });

        var result = await executor.ExecuteNextAsync();

        Assert.Equal(JobExecutionCycleOutcome.CompletedTerminalCommit, result.Outcome);
        Assert.Equal(["validate", "record-timeout", "finalize:ValidationBudgetExhausted"], events);
        Assert.Null(finalizationPort.LastFinalizeCommand!.ValidatedPlan);
        Assert.Equal(SolverTerminationReason.TimedOut, finalizationPort.LastFinalizeCommand.RawSolverTerminationReason);
    }

    [Fact]
    public async Task Timed_out_solver_with_invalid_retained_plan_finalizes_failed_without_recording_timeout()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var problem = CreateProblem();
        var lease = CreateLease(problem);
        var retainedPlan = BuildSimplePlan(problem, SolverTerminationReason.TimedOut);
        var recordTimeoutCalled = false;

        var leasePort = new FakeLeasePort { ClaimResult = new ClaimAttemptResult(lease) };
        var finalizationPort = new FakeFinalizationPort
        {
            OnRecordTimeout = _ =>
            {
                recordTimeoutCalled = true;
                return Task.FromResult(new InterruptionRecordResult(
                    InterruptionRecordOutcome.InterruptionRecordedPending,
                    BuildSnapshot(lease, JobStatus.Running)));
            },
            OnFinalize = cmd =>
            {
                return Task.FromResult(new FinalizationResult(FinalizationOutcome.Finalized, BuildSnapshot(lease, JobStatus.Failed)));
            }
        };
        var optimizer = new FakeOptimizer
        {
            OnOptimize = (_, limits, _) =>
            {
                return CreateResult(retainedPlan, SolverTerminationReason.TimedOut, limits.CandidateEvaluations);
            }
        };

        var executor = new JobAttemptExecutor(
            leasePort,
            finalizationPort,
            optimizer,
            clock,
            (_, _) =>
            {
                return CreationResult<CuttingPlan>.Failure([new ValidationError("plan", "Simulated invalid timed-out plan.")]);
            });

        var result = await executor.ExecuteNextAsync();

        Assert.Equal(JobExecutionCycleOutcome.CompletedTerminalCommit, result.Outcome);
        Assert.False(recordTimeoutCalled);
        Assert.Equal(1, finalizationPort.FinalizeCallCount);
        Assert.Null(finalizationPort.LastFinalizeCommand!.ValidatedPlan);
        Assert.Equal(SolverTerminationReason.TimedOut, finalizationPort.LastFinalizeCommand.RawSolverTerminationReason);
        Assert.Equal(JobFailureReason.InvalidCandidatePlan, finalizationPort.LastFinalizeCommand.FailureReason);
    }

    [Fact]
    public async Task Start_blocked_by_interruption_finalization_failure_returns_persistence_failed_outcome()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var lease = CreateLease();
        var leasePort = new FakeLeasePort
        {
            ClaimResult = new ClaimAttemptResult(lease),
            OnCommitStart = _ =>
            {
                return Task.FromResult(new CommitStartResult(
                    CommitStartOutcome.BlockedByInterruption,
                    null,
                    new JobInterruption(JobInterruptionKind.Cancellation, InitialUtc.UtcDateTime)));
            }
        };
        var finalizationPort = new FakeFinalizationPort
        {
            OnFinalize = _ =>
            {
                return Task.FromException<FinalizationResult>(new TimeoutException("DB unavailable closing unstarted attempt."));
            }
        };
        var optimizer = new FakeOptimizer();

        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);
        var result = await executor.ExecuteNextAsync();

        Assert.Equal(JobExecutionCycleOutcome.FinalizationPersistenceFailed, result.Outcome);
        Assert.Equal(0, optimizer.CallCount);
        Assert.IsType<TimeoutException>(result.Error);
        Assert.Contains("Cancellation", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Renewal_cleanup_elapsed_time_counts_against_five_second_post_optimize_budget()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var problem = CreateProblem();
        var lease = CreateLease(problem);
        var validPlan = BuildSimplePlan(problem, SolverTerminationReason.Completed);
        var enteredOptimizer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var renewalInFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRenewal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var validatorCalled = false;
        var renewCount = 0;

        var leasePort = new FakeLeasePort
        {
            ClaimResult = new ClaimAttemptResult(lease),
            OnRenewLease = async cmd =>
            {
                if (Interlocked.Increment(ref renewCount) == 1)
                {
                    return new LeaseRenewalResult(
                        LeaseRenewalOutcome.Renewed,
                        cmd.UtcNow.Add(JobExecutionPolicy.LeaseDuration),
                        null);
                }

                // Simulate a slow in-flight renewal call that finishes only after the full 5s post-Optimize budget elapses.
                renewalInFlight.TrySetResult();
                await releaseRenewal.Task;
                return new LeaseRenewalResult(
                    LeaseRenewalOutcome.Renewed,
                    cmd.UtcNow.Add(JobExecutionPolicy.LeaseDuration),
                    null);
            }
        };
        var finalizationPort = new FakeFinalizationPort();
        var optimizer = new FakeOptimizer
        {
            OnOptimize = (_, limits, _) =>
            {
                enteredOptimizer.TrySetResult();
                renewalInFlight.Task.GetAwaiter().GetResult();
                return CreateResult(validPlan, SolverTerminationReason.Completed, limits.CandidateEvaluations);
            }
        };

        var executor = new JobAttemptExecutor(
            leasePort,
            finalizationPort,
            optimizer,
            clock,
            (p, c) =>
            {
                validatorCalled = true;
                // Only 1s remains out of the 5s budget because 4s elapsed during renewal cleanup.
                clock.Advance(TimeSpan.FromSeconds(1));
                return CuttingPlanValidator.Validate(p, c);
            });

        var executionTask = executor.ExecuteNextAsync();
        await enteredOptimizer.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Start the in-flight periodic renewal, let Optimize return, spend 4s during renewal cleanup, then drain.
        clock.Advance(JobExecutionPolicy.LeaseRenewalInterval);
        await renewalInFlight.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(25);
        clock.Advance(TimeSpan.FromSeconds(4));
        releaseRenewal.TrySetResult();

        var result = await executionTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(JobExecutionCycleOutcome.CompletedTerminalCommit, result.Outcome);
        Assert.True(validatorCalled);
        Assert.Equal(1, finalizationPort.FinalizeCallCount);
        Assert.Null(finalizationPort.LastFinalizeCommand!.ValidatedPlan);
        Assert.Equal(JobFailureReason.ValidationBudgetExhausted, finalizationPort.LastFinalizeCommand.FailureReason);
    }

    [Fact]
    public async Task Renewal_cleanup_that_ignores_cancellation_past_five_second_budget_aborts_finalization_and_leaves_attempt_recoverable()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var problem = CreateProblem();
        var lease = CreateLease(problem);
        var validPlan = BuildSimplePlan(problem, SolverTerminationReason.Completed);
        var enteredOptimizer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var renewalInFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var neverEndingRenewal = new TaskCompletionSource<LeaseRenewalResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var renewCount = 0;

        var leasePort = new FakeLeasePort
        {
            ClaimResult = new ClaimAttemptResult(lease),
            OnRenewLease = cmd =>
            {
                if (Interlocked.Increment(ref renewCount) == 1)
                {
                    return Task.FromResult(new LeaseRenewalResult(
                        LeaseRenewalOutcome.Renewed,
                        cmd.UtcNow.Add(JobExecutionPolicy.LeaseDuration),
                        null));
                }

                // Ignore cancellation and hang indefinitely past the 5s post-Optimize budget.
                renewalInFlight.TrySetResult();
                return neverEndingRenewal.Task;
            }
        };
        var finalizationPort = new FakeFinalizationPort();
        var optimizer = new FakeOptimizer
        {
            OnOptimize = (_, limits, _) =>
            {
                enteredOptimizer.TrySetResult();
                renewalInFlight.Task.GetAwaiter().GetResult();
                return CreateResult(validPlan, SolverTerminationReason.Completed, limits.CandidateEvaluations);
            }
        };

        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);
        var executionTask = executor.ExecuteNextAsync();
        await enteredOptimizer.Task.WaitAsync(TimeSpan.FromSeconds(5));

        clock.Advance(JobExecutionPolicy.LeaseRenewalInterval);
        await renewalInFlight.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(25);
        clock.Advance(JobExecutionPolicy.ValidationFinalizationBudget);

        var result = await executionTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(JobExecutionCycleOutcome.FinalizationPersistenceFailed, result.Outcome);
        Assert.IsType<TimeoutException>(result.Error);
        Assert.Equal(0, finalizationPort.FinalizeCallCount);
        Assert.Equal(0, finalizationPort.InfraInterruptionCallCount);
    }

    [Fact]
    public async Task Immediate_post_start_renewal_exception_skips_optimizer_and_records_unknown_infrastructure_interruption()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var lease = CreateLease();
        var leasePort = new FakeLeasePort
        {
            ClaimResult = new ClaimAttemptResult(lease),
            OnRenewLease = _ =>
            {
                return Task.FromException<LeaseRenewalResult>(new IOException("PostgreSQL unavailable during post-start renewal."));
            }
        };
        var finalizationPort = new FakeFinalizationPort();
        var optimizer = new FakeOptimizer();

        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);
        var result = await executor.ExecuteNextAsync();

        Assert.Equal(JobExecutionCycleOutcome.InfrastructureInterrupted, result.Outcome);
        Assert.Equal(1, leasePort.CommitStartCallCount);
        Assert.Equal(0, optimizer.CallCount);
        Assert.Equal(1, finalizationPort.InfraInterruptionCallCount);
        Assert.Equal(SolverExecutionEvidence.Unknown, finalizationPort.LastInfraCommand!.ExecutionEvidence);
        Assert.Null(finalizationPort.LastInfraCommand.ExecutionDuration);
        Assert.IsType<IOException>(result.Error);
    }

    [Fact]
    public async Task Transient_renewal_failures_past_confirmed_lease_expiry_cancel_optimizer_and_return_lease_lost()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var lease = CreateLease();
        var enteredOptimizer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var renewCount = 0;
        var cancelObserved = false;

        var leasePort = new FakeLeasePort
        {
            ClaimResult = new ClaimAttemptResult(lease),
            OnRenewLease = cmd =>
            {
                var current = Interlocked.Increment(ref renewCount);
                if (current == 1)
                {
                    return Task.FromResult(new LeaseRenewalResult(
                        LeaseRenewalOutcome.Renewed,
                        cmd.UtcNow.Add(JobExecutionPolicy.LeaseDuration),
                        null));
                }

                return Task.FromException<LeaseRenewalResult>(new IOException($"Transient error #{current}"));
            }
        };
        var finalizationPort = new FakeFinalizationPort();
        var optimizer = new FakeOptimizer
        {
            OnOptimize = (_, limits, token) =>
            {
                enteredOptimizer.TrySetResult();
                cancelObserved = token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                return CreateResult(null, SolverTerminationReason.Cancelled, limits.CandidateEvaluations);
            }
        };

        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);
        var executionTask = executor.ExecuteNextAsync();
        await enteredOptimizer.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // 5s..25s transient errors are tolerated while confirmedLeaseExpiresAtUtc (30s) has not elapsed.
        for (var i = 2; i <= 6; i++)
        {
            clock.Advance(JobExecutionPolicy.LeaseRenewalInterval);
            var expected = i;
            await WaitUntilAsync(() => { return Volatile.Read(ref renewCount) >= expected; });
            Assert.False(executionTask.IsCompleted);
        }

        // At 30s confirmed lease expiry elapses -> marks LeaseOwnershipLost and cancels optimizer cooperatively.
        clock.Advance(JobExecutionPolicy.LeaseRenewalInterval);
        var result = await executionTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(cancelObserved);
        Assert.Equal(JobExecutionCycleOutcome.LeaseOwnershipLost, result.Outcome);
        Assert.Equal(0, finalizationPort.FinalizeCallCount);
        Assert.Equal(0, finalizationPort.InfraInterruptionCallCount);
        Assert.IsType<IOException>(result.Error);
    }

    [Fact]
    public async Task Blocked_renewal_call_past_confirmed_lease_expiry_cancels_optimizer_and_return_lease_lost()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var lease = CreateLease();
        var enteredOptimizer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var renewalStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var neverEndingRenewal = new TaskCompletionSource<LeaseRenewalResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var renewCount = 0;
        var cancelObserved = false;

        var leasePort = new FakeLeasePort
        {
            ClaimResult = new ClaimAttemptResult(lease),
            OnRenewLease = cmd =>
            {
                if (Interlocked.Increment(ref renewCount) == 1)
                {
                    return Task.FromResult(new LeaseRenewalResult(
                        LeaseRenewalOutcome.Renewed,
                        cmd.UtcNow.Add(JobExecutionPolicy.LeaseDuration),
                        null));
                }

                renewalStarted.TrySetResult();
                return neverEndingRenewal.Task;
            }
        };
        var finalizationPort = new FakeFinalizationPort();
        var optimizer = new FakeOptimizer
        {
            OnOptimize = (_, limits, token) =>
            {
                enteredOptimizer.TrySetResult();
                cancelObserved = token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                return CreateResult(null, SolverTerminationReason.Cancelled, limits.CandidateEvaluations);
            }
        };

        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);
        var executionTask = executor.ExecuteNextAsync();
        await enteredOptimizer.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Start a blocked renewal call at T+5s, then advance past confirmed expiry (T+30s).
        clock.Advance(JobExecutionPolicy.LeaseRenewalInterval);
        await renewalStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromSeconds(25));

        var result = await executionTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(cancelObserved);
        Assert.Equal(JobExecutionCycleOutcome.LeaseOwnershipLost, result.Outcome);
        Assert.Equal(0, finalizationPort.FinalizeCallCount);
        Assert.Equal(0, finalizationPort.InfraInterruptionCallCount);
    }

    [Fact]
    public async Task Host_shutdown_during_ambiguous_start_commit_leaves_lease_recoverable_without_guessing_evidence()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var lease = CreateLease();
        using var stoppingCts = new CancellationTokenSource();

        var leasePort = new FakeLeasePort
        {
            ClaimResult = new ClaimAttemptResult(lease),
            OnCommitStart = _ =>
            {
                stoppingCts.Cancel();
                return Task.FromException<CommitStartResult>(new OperationCanceledException(stoppingCts.Token));
            }
        };
        var finalizationPort = new FakeFinalizationPort();
        var optimizer = new FakeOptimizer();

        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);
        var result = await executor.ExecuteNextAsync(stoppingCts.Token);

        Assert.Equal(JobExecutionCycleOutcome.StoppedBeforeStart, result.Outcome);
        Assert.Equal(1, leasePort.CommitStartCallCount);
        Assert.Equal(0, optimizer.CallCount);
        Assert.Equal(0, finalizationPort.InfraInterruptionCallCount);
        Assert.Equal(0, finalizationPort.FinalizeCallCount);
        Assert.IsType<OperationCanceledException>(result.Error);
    }

    [Fact]
    public async Task Blocked_initial_post_start_renewal_past_claim_lease_expiry_returns_lease_lost_without_invoking_optimizer()
    {
        var clock = new FakeTimerTimeProvider(InitialUtc);
        var lease = CreateLease();
        var renewalStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var neverEndingRenewal = new TaskCompletionSource<LeaseRenewalResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        var leasePort = new FakeLeasePort
        {
            ClaimResult = new ClaimAttemptResult(lease),
            OnRenewLease = _ =>
            {
                renewalStarted.TrySetResult();
                return neverEndingRenewal.Task;
            }
        };
        var finalizationPort = new FakeFinalizationPort();
        var optimizer = new FakeOptimizer();

        var executor = new JobAttemptExecutor(leasePort, finalizationPort, optimizer, clock);
        var executionTask = executor.ExecuteNextAsync();

        await renewalStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        clock.Advance(JobExecutionPolicy.LeaseDuration);

        var result = await executionTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(JobExecutionCycleOutcome.LeaseOwnershipLost, result.Outcome);
        Assert.Equal(1, leasePort.CommitStartCallCount);
        Assert.Equal(0, optimizer.CallCount);
        Assert.Equal(0, finalizationPort.FinalizeCallCount);
        Assert.Equal(0, finalizationPort.InfraInterruptionCallCount);
        Assert.IsAssignableFrom<OperationCanceledException>(result.Error);
    }

    private static CuttingProblem CreateProblem()
    {
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            LengthOperations.FromInternalUnits(160_000, LengthUnit.Millimeter, allowZero: false),
            LengthOperations.FromInternalUnits(4_800, LengthUnit.Millimeter, allowZero: true),
            KerfAccountingMode.ActualCut,
            LengthOperations.FromInternalUnits(16_000, LengthUnit.Millimeter, allowZero: true),
            LengthOperations.FromInternalUnits(0, LengthUnit.Millimeter, allowZero: true),
            LengthOperations.FromInternalUnits(0, LengthUnit.Millimeter, allowZero: true),
            ActualCutBoundaryPolicy.RequireFullKerf,
            OptimizationObjective.BarsThenWaste);

        var pieces = new[]
        {
            new RequiredPiece("L1", LengthOperations.FromInternalUnits(64_000, LengthUnit.Millimeter, allowZero: false), 2)
        };

        return CuttingProblemFactory.Create("Steel", "Box-40", settings, pieces).Value!;
    }

    private static EffectiveExecutionLimits CreateLimits(long evaluations = 1_000, TimeSpan? executionTime = null)
    {
        var duration = executionTime ?? TimeSpan.FromSeconds(5);
        return EffectiveExecutionLimits.Create(
            new RequestedExecutionLimits(evaluations, duration),
            ServerLimits.Default).Value!;
    }

    private static JobExecutionLease CreateLease(CuttingProblem? problem = null, EffectiveExecutionLimits? limits = null)
    {
        var effectiveProblem = problem ?? CreateProblem();
        var effectiveLimits = limits ?? CreateLimits();
        return new JobExecutionLease(
            Guid.NewGuid(),
            Guid.NewGuid(),
            1,
            2,
            InitialUtc.UtcDateTime.Add(JobExecutionPolicy.LeaseDuration),
            effectiveProblem,
            effectiveLimits,
            IsUsageEligible: false);
    }

    private static CuttingPlan BuildSimplePlan(CuttingProblem problem, SolverTerminationReason reason)
    {
        var bars = new List<CandidateBar>();
        foreach (var piece in problem.Pieces)
        {
            for (long i = 0; i < piece.Quantity; i++)
            {
                bars.Add(new CandidateBar([new CandidatePlacement(piece.LineId!, i, piece.Length)]));
            }
        }

        var candidate = new CuttingPlanCandidate(
            problem.Material,
            problem.Profile,
            problem.Settings,
            bars,
            "FakeOpt",
            "1.0.0",
            reason,
            isComplete: true,
            optimalityProven: false);

        return CuttingPlanValidator.Validate(problem, candidate).Value!;
    }

    private static CuttingOptimizationResult CreateResult(
        CuttingPlan? plan,
        SolverTerminationReason reason,
        long workBudget)
    {
        return new CuttingOptimizationResult(
            plan,
            reason,
            "FakeOpt",
            "1.0.0",
            evaluationsUsed: 1,
            workBudget: workBudget,
            lastCheckpoint: null,
            seeds: [],
            errors: []);
    }

    private static JobStatusSnapshot BuildSnapshot(JobExecutionLease lease, JobStatus status)
    {
        return new JobStatusSnapshot(
            lease.JobId,
            "internal-owner",
            status,
            PendingInterruption: null,
            CommittedTerminationReason: status == JobStatus.Succeeded ? JobTerminationReason.Completed : null,
            RawSolverTerminationReason: null,
            FailureReason: null,
            IsUsageEligible: true,
            AttemptCount: lease.AttemptNumber,
            HasRetainedPlan: status == JobStatus.Succeeded,
            InitialUtc.UtcDateTime,
            InitialUtc.UtcDateTime,
            status is JobStatus.Succeeded or JobStatus.Failed or JobStatus.Cancelled or JobStatus.TimedOut
                ? InitialUtc.UtcDateTime
                : null);
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!predicate())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Timed out waiting for condition.");
            }

            await Task.Delay(5);
        }
    }

    private sealed class FakeLeasePort : IJobExecutionLeasePort
    {
        public ClaimAttemptResult ClaimResult { get; set; } = new(null);
        public Action? OnClaim { get; set; }
        public Func<CommitStartCommand, Task<CommitStartResult>>? OnCommitStart { get; set; }
        public Func<RenewLeaseCommand, Task<LeaseRenewalResult>>? OnRenewLease { get; set; }
        public int CommitStartCallCount { get; private set; }

        public Task<ClaimAttemptResult> TryClaimNextAsync(ClaimAttemptCommand command, CancellationToken cancellationToken = default)
        {
            OnClaim?.Invoke();
            return Task.FromResult(ClaimResult);
        }

        public Task<LeaseRenewalResult> RenewLeaseAsync(RenewLeaseCommand command, CancellationToken cancellationToken = default)
        {
            if (OnRenewLease is not null)
            {
                return OnRenewLease(command);
            }

            return Task.FromResult(new LeaseRenewalResult(
                LeaseRenewalOutcome.Renewed,
                command.UtcNow.Add(JobExecutionPolicy.LeaseDuration),
                null));
        }

        public Task<CommitStartResult> CommitComputationStartAsync(CommitStartCommand command, CancellationToken cancellationToken = default)
        {
            CommitStartCallCount++;
            if (OnCommitStart is not null)
            {
                return OnCommitStart(command);
            }

            return Task.FromResult(new CommitStartResult(CommitStartOutcome.Started, command.UtcNow, null));
        }
    }

    private sealed class FakeFinalizationPort : IJobFinalizationPort
    {
        public Func<RecordTimeoutCommand, Task<InterruptionRecordResult>>? OnRecordTimeout { get; set; }
        public Func<FinalizeJobCommand, Task<FinalizationResult>>? OnFinalize { get; set; }
        public Func<InfrastructureInterruptionCommand, Task<InfrastructureInterruptionResult>>? OnInfraInterruption { get; set; }

        public int FinalizeCallCount { get; private set; }
        public int InfraInterruptionCallCount { get; private set; }
        public FinalizeJobCommand? LastFinalizeCommand { get; private set; }
        public InfrastructureInterruptionCommand? LastInfraCommand { get; private set; }

        public Task<InterruptionRecordResult> RecordTimeoutAsync(RecordTimeoutCommand command, CancellationToken cancellationToken = default)
        {
            if (OnRecordTimeout is not null)
            {
                return OnRecordTimeout(command);
            }

            return Task.FromResult(new InterruptionRecordResult(InterruptionRecordOutcome.InterruptionRecordedPending, null));
        }

        public Task<FinalizationResult> FinalizeTerminalOutcomeAsync(FinalizeJobCommand command, CancellationToken cancellationToken = default)
        {
            FinalizeCallCount++;
            LastFinalizeCommand = command;
            if (OnFinalize is not null)
            {
                return OnFinalize(command);
            }

            var status = command.FailureReason.HasValue ? JobStatus.Failed : JobStatus.Succeeded;
            var snapshot = new JobStatusSnapshot(
                command.JobId, "internal-owner", status, null,
                command.FailureReason.HasValue ? JobTerminationReason.Failed : JobTerminationReason.Completed,
                command.RawSolverTerminationReason, command.FailureReason, true, 1,
                command.ValidatedPlan is not null, command.UtcNow, command.UtcNow, command.UtcNow);
            return Task.FromResult(new FinalizationResult(FinalizationOutcome.Finalized, snapshot));
        }

        public Task<InfrastructureInterruptionResult> RecordInfrastructureInterruptionAsync(
            InfrastructureInterruptionCommand command,
            CancellationToken cancellationToken = default)
        {
            InfraInterruptionCallCount++;
            LastInfraCommand = command;
            if (OnInfraInterruption is not null)
            {
                return OnInfraInterruption(command);
            }

            return Task.FromResult(new InfrastructureInterruptionResult(
                InfrastructureInterruptionOutcome.RetryScheduled,
                command.UtcNow.Add(JobExecutionPolicy.FirstRetryDelay),
                null));
        }
    }

    private sealed class FakeOptimizer : ICuttingOptimizer
    {
        public string AlgorithmName
        {
            get
            {
                return "FakeOpt";
            }
        }

        public string AlgorithmVersion
        {
            get
            {
                return "1.0.0";
            }
        }

        public int CallCount { get; private set; }
        public Func<CuttingProblem, EffectiveExecutionLimits, CancellationToken, CuttingOptimizationResult>? OnOptimize { get; set; }

        public CuttingOptimizationResult Optimize(
            CuttingProblem problem,
            EffectiveExecutionLimits effectiveLimits,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            if (OnOptimize is not null)
            {
                return OnOptimize(problem, effectiveLimits, cancellationToken);
            }

            return CreateResult(null, SolverTerminationReason.Failed, effectiveLimits.CandidateEvaluations);
        }
    }

    private sealed class FakeTimerTimeProvider : TimeProvider
    {
        private readonly Lock _gate = new();
        private DateTimeOffset _utcNow;
        private readonly List<FakeTimer> _timers = [];

        public FakeTimerTimeProvider(DateTimeOffset initialUtc)
        {
            _utcNow = initialUtc.ToUniversalTime();
        }

        public override TimeZoneInfo LocalTimeZone
        {
            get
            {
                return TimeZoneInfo.Utc;
            }
        }

        public override long TimestampFrequency
        {
            get
            {
                return TimeSpan.TicksPerSecond;
            }
        }

        public override DateTimeOffset GetUtcNow()
        {
            lock (_gate)
            {
                return _utcNow;
            }
        }

        public override long GetTimestamp()
        {
            lock (_gate)
            {
                return _utcNow.UtcTicks;
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new FakeTimer(this, callback, state, dueTime, period);
            lock (_gate)
            {
                _timers.Add(timer);
            }

            return timer;
        }

        public void Advance(TimeSpan delta)
        {
            List<(TimerCallback Callback, object? State)> toFire = [];
            lock (_gate)
            {
                _utcNow = _utcNow.Add(delta);
                var nowTicks = _utcNow.UtcTicks;

                foreach (var timer in _timers.ToArray())
                {
                    if (timer.IsDue(nowTicks))
                    {
                        timer.Reschedule(nowTicks);
                        toFire.Add((timer.Callback, timer.State));
                    }
                }
            }

            foreach (var (callback, state) in toFire)
            {
                callback(state);
            }
        }

        private void Remove(FakeTimer timer)
        {
            lock (_gate)
            {
                _timers.Remove(timer);
            }
        }

        private sealed class FakeTimer : ITimer
        {
            private readonly FakeTimerTimeProvider _provider;
            private long? _dueTicks;
            private long? _periodTicks;

            public FakeTimer(FakeTimerTimeProvider provider, TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            {
                _provider = provider;
                Callback = callback;
                State = state;
                Schedule(dueTime, period);
            }

            public TimerCallback Callback { get; }
            public object? State { get; }

            public bool IsDue(long nowTicks)
            {
                return _dueTicks.HasValue && _dueTicks.Value <= nowTicks;
            }

            public void Reschedule(long nowTicks)
            {
                _dueTicks = _periodTicks.HasValue ? nowTicks + _periodTicks.Value : null;
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (_provider._gate)
                {
                    Schedule(dueTime, period);
                }

                return true;
            }

            public void Dispose()
            {
                _provider.Remove(this);
            }

            public ValueTask DisposeAsync()
            {
                _provider.Remove(this);
                return ValueTask.CompletedTask;
            }

            private void Schedule(TimeSpan dueTime, TimeSpan period)
            {
                _dueTicks = dueTime == Timeout.InfiniteTimeSpan ? null : _provider._utcNow.UtcTicks + dueTime.Ticks;
                _periodTicks = period == Timeout.InfiniteTimeSpan || period == TimeSpan.Zero ? null : period.Ticks;
            }
        }
    }
}
