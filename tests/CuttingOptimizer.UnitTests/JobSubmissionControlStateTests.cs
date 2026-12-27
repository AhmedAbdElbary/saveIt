using CuttingOptimizer.Application.Jobs;

namespace CuttingOptimizer.UnitTests;

public sealed class JobSubmissionControlStateTests
{
    private static readonly DateTimeOffset BaseTimeUtc = new(2026, 12, 27, 0, 30, 0, TimeSpan.Zero);

    [Fact]
    public void First_submit_generates_valid_ascii_key_lazily_and_rejects_invalid_generator()
    {
        var clock = new ManualTimeProvider(BaseTimeUtc);
        using var state = new JobSubmissionControlState(clock);

        Assert.Null(state.Current.CurrentIdempotencyKey);
        Assert.Equal(SubmissionPhase.Idle, state.Current.SubmissionPhase);
        Assert.False(state.IsEditingLocked);

        var key = state.BeginSubmit();
        Assert.Equal(IdempotencyKeyValidationStatus.Valid, IdempotencyKeyRules.Validate(key, out _));
        Assert.Equal(SubmissionPhase.Submitting, state.Current.SubmissionPhase);
        Assert.True(state.IsEditingLocked);
        Assert.Equal(1, state.Current.SubmitAttemptCount);

        using var badGenerator = new JobSubmissionControlState(clock, static () => "bad key with space");
        Assert.Throws<InvalidOperationException>(delegate
        {
            _ = badGenerator.BeginSubmit();
        });
    }

    [Theory]
    [InlineData(null, "Network unreachable")]
    [InlineData(null, "Request timed out")]
    [InlineData(503, "Service unavailable")]
    public void Uncertain_submission_retains_same_key_locks_edits_and_blocks_silent_rotation(int? statusCode, string error)
    {
        var clock = new ManualTimeProvider(BaseTimeUtc);
        var keys = new Queue<string>(["key-1", "key-2"]);
        using var state = new JobSubmissionControlState(clock, keys.Dequeue);

        var firstKey = state.BeginSubmit(out var attempt1);
        state.RecordSubmitUncertain(attempt1, error, statusCode);

        Assert.Equal(SubmissionPhase.SubmissionOutcomeUncertain, state.Current.SubmissionPhase);
        Assert.Equal(firstKey, state.Current.CurrentIdempotencyKey);
        Assert.True(state.IsEditingLocked);
        Assert.False(state.NotifyInputEdited());
        Assert.Equal(firstKey, state.Current.CurrentIdempotencyKey);
        Assert.Throws<InvalidOperationException>(delegate
        {
            _ = state.StartNewSubmission();
        });

        var retryKey = state.BeginSubmit(out var attempt2);
        Assert.Equal(firstKey, retryKey);
        Assert.NotEqual(attempt1, attempt2);
        Assert.Equal(2, state.Current.SubmitAttemptCount);

        var replaySnapshot = CreateSnapshot(Guid.NewGuid(), JobStatus.Queued, clock.GetUtcNow().UtcDateTime);
        state.RecordSubmitAccepted(replaySnapshot, attempt2, isReplay: true);
        Assert.Equal(SubmissionPhase.Accepted, state.Current.SubmissionPhase);
        Assert.True(state.Current.LastSubmissionWasReplay);
        Assert.Equal(firstKey, state.Current.CurrentIdempotencyKey);
        Assert.Equal(PollingStatus.Active, state.Current.PollingStatus);
    }

    [Fact]
    public void Explicit_abandon_rotates_key_only_from_uncertain_phase()
    {
        var clock = new ManualTimeProvider(BaseTimeUtc);
        var keys = new Queue<string>(["key-1", "key-2"]);
        using var state = new JobSubmissionControlState(clock, keys.Dequeue);

        Assert.Throws<InvalidOperationException>(delegate
        {
            _ = state.AbandonUncertainAttemptAndResetKey();
        });

        var firstKey = state.BeginSubmit(out var attempt1);
        state.RecordSubmitUncertain(attempt1, "Timeout", 503);

        var resetKey = state.AbandonUncertainAttemptAndResetKey();
        Assert.NotEqual(firstKey, resetKey);
        Assert.Equal("key-2", resetKey);
        Assert.Equal(SubmissionPhase.Idle, state.Current.SubmissionPhase);
        Assert.False(state.IsEditingLocked);

        // Late acceptance/rejection/conflict from the abandoned attempt must be ignored even after a new submit begins.
        var lateJobId = Guid.NewGuid();
        var newJobId = Guid.NewGuid();
        var now = clock.GetUtcNow().UtcDateTime;
        var secondKey = state.BeginSubmit(out var attempt2);
        Assert.Equal("key-2", secondKey);
        Assert.NotEqual(attempt1, attempt2);

        state.RecordSubmitAccepted(CreateSnapshot(lateJobId, JobStatus.Queued, now), attempt1);
        state.RecordSubmitValidationRejected(attempt1, "Late 400");
        state.RecordSubmitConflict(attempt1, "Late 409");
        state.RecordSubmitUncertain(attempt1, "Late 503", 503);

        Assert.Equal(SubmissionPhase.Submitting, state.Current.SubmissionPhase);
        Assert.Null(state.Current.ActiveJobId);
        Assert.Equal("key-2", state.Current.CurrentIdempotencyKey);
        Assert.Null(state.Current.LastErrorMessage);

        state.RecordSubmitAccepted(CreateSnapshot(newJobId, JobStatus.Queued, now), attempt2);
        Assert.Equal(SubmissionPhase.Accepted, state.Current.SubmissionPhase);
        Assert.Equal(newJobId, state.Current.ActiveJobId);
        Assert.Equal("key-2", state.Current.CurrentIdempotencyKey);
    }

    [Fact]
    public void Validation_400_keeps_key_until_edited_then_rotates_and_returns_to_idle()
    {
        var clock = new ManualTimeProvider(BaseTimeUtc);
        var keys = new Queue<string>(["key-1", "key-2"]);
        using var state = new JobSubmissionControlState(clock, keys.Dequeue);

        var firstKey = state.BeginSubmit(out var attempt1);
        state.RecordSubmitValidationRejected(attempt1, "Invalid demand");

        Assert.Equal(SubmissionPhase.ValidationRejected, state.Current.SubmissionPhase);
        Assert.False(state.IsEditingLocked);
        Assert.Equal(firstKey, state.Current.CurrentIdempotencyKey);

        Assert.Equal(firstKey, state.BeginSubmit(out var attempt2));
        state.RecordSubmitValidationRejected(attempt2, "Still invalid");
        Assert.Equal(firstKey, state.Current.CurrentIdempotencyKey);

        Assert.True(state.NotifyInputEdited());
        Assert.Equal(SubmissionPhase.Idle, state.Current.SubmissionPhase);
        Assert.Equal("key-2", state.Current.CurrentIdempotencyKey);
    }

    [Fact]
    public void Conflict_409_and_accepted_202_rotate_key_only_on_explicit_start_new_submission()
    {
        var clock = new ManualTimeProvider(BaseTimeUtc);
        var keys = new Queue<string>(["key-1", "key-2", "key-3"]);
        using var state = new JobSubmissionControlState(clock, keys.Dequeue);

        var key1 = state.BeginSubmit(out var attempt1);
        state.RecordSubmitConflict(attempt1, "Key already used with a different request.");
        Assert.Equal(SubmissionPhase.Conflict, state.Current.SubmissionPhase);
        Assert.True(state.IsEditingLocked);
        Assert.False(state.NotifyInputEdited());
        Assert.Equal(key1, state.Current.CurrentIdempotencyKey);

        var key2 = state.StartNewSubmission();
        Assert.Equal("key-2", key2);
        Assert.Equal(SubmissionPhase.Idle, state.Current.SubmissionPhase);

        Assert.Equal(key2, state.BeginSubmit(out var attempt2));
        var terminalReplay = CreateSnapshot(
            Guid.NewGuid(),
            JobStatus.Succeeded,
            clock.GetUtcNow().UtcDateTime,
            JobTerminationReason.Completed);
        state.RecordSubmitAccepted(terminalReplay, attempt2, isReplay: true);
        Assert.Equal(PollingStatus.Stopped, state.Current.PollingStatus);
        Assert.Equal(PollingStopReason.TerminalState, state.Current.PollingStopReason);
        Assert.Equal(CancellationControlState.CompletedWithOtherTerminalState, state.Current.CancellationState);
        Assert.False(state.NotifyInputEdited());

        var key3 = state.StartNewSubmission();
        Assert.Equal("key-3", key3);
        Assert.Null(state.Current.ActiveJobId);
        Assert.Equal(PollingStatus.Idle, state.Current.PollingStatus);
    }

    [Fact]
    public void Stepped_polling_backoff_follows_1s_x10_2s_x15_5s_and_caps_at_60_polls()
    {
        var clock = new ManualTimeProvider(BaseTimeUtc);
        using var state = new JobSubmissionControlState(clock);
        var jobId = Guid.NewGuid();

        state.BeginSubmit(out var attempt);
        state.RecordSubmitAccepted(CreateSnapshot(jobId, JobStatus.Queued, clock.GetUtcNow().UtcDateTime), attempt);
        Assert.Equal(TimeSpan.FromSeconds(1), state.Current.NextPollDelay);

        for (var completedPolls = 1; completedPolls < 60; completedPolls++)
        {
            var delay = state.Current.NextPollDelay!.Value;
            clock.Advance(delay);
            Assert.True(state.TryBeginPollDispatch(out var pollToken));
            state.RecordPollSucceeded(
                CreateSnapshot(jobId, JobStatus.Running, clock.GetUtcNow().UtcDateTime),
                pollToken);

            var expectedNext = completedPolls < 10
                ? TimeSpan.FromSeconds(1)
                : completedPolls < 25
                    ? TimeSpan.FromSeconds(2)
                    : TimeSpan.FromSeconds(5);

            Assert.Equal(PollingStatus.Active, state.Current.PollingStatus);
            Assert.Equal(completedPolls, state.Current.PollCount);
            Assert.Equal(expectedNext, state.Current.NextPollDelay);
        }

        clock.Advance(state.Current.NextPollDelay!.Value);
        Assert.True(state.TryBeginPollDispatch(out var finalPollToken));
        state.RecordPollSucceeded(
            CreateSnapshot(jobId, JobStatus.Running, clock.GetUtcNow().UtcDateTime),
            finalPollToken);

        Assert.Equal(60, state.Current.PollCount);
        Assert.Equal(PollingStatus.PausedByCap, state.Current.PollingStatus);
        Assert.Equal(PollingStopReason.PollCountLimitReached, state.Current.PollingStopReason);
        Assert.Null(state.Current.NextPollDelay);

        Assert.False(state.TriggerManualRefresh());
        Assert.False(state.Current.IsManualRefreshPending);
        Assert.Equal(PollingStatus.PausedByCap, state.Current.PollingStatus);
        Assert.Equal(PollingStopReason.PollCountLimitReached, state.Current.PollingStopReason);
        Assert.Null(state.Current.NextPollDelay);
        Assert.False(state.TryBeginPollDispatch());
    }

    [Fact]
    public void Polling_pauses_at_five_minutes_elapsed_even_before_60_polls()
    {
        var clock = new ManualTimeProvider(BaseTimeUtc);
        using var state = new JobSubmissionControlState(clock);
        var jobId = Guid.NewGuid();

        state.BeginSubmit(out var attempt);
        state.RecordSubmitAccepted(CreateSnapshot(jobId, JobStatus.Running, clock.GetUtcNow().UtcDateTime), attempt);

        Assert.True(state.TryBeginPollDispatch(out var pollToken));
        clock.Advance(TimeSpan.FromMinutes(5));
        state.RecordPollSucceeded(
            CreateSnapshot(jobId, JobStatus.Running, clock.GetUtcNow().UtcDateTime),
            pollToken);

        Assert.Equal(1, state.Current.PollCount);
        Assert.Equal(PollingStatus.PausedByCap, state.Current.PollingStatus);
        Assert.Equal(PollingStopReason.ElapsedTimeLimitReached, state.Current.PollingStopReason);
        Assert.Null(state.Current.NextPollDelay);
        Assert.False(state.TriggerManualRefresh());
        Assert.False(state.Current.IsManualRefreshPending);
        Assert.False(state.TryBeginPollDispatch());
    }

    [Fact]
    public void Polling_does_not_schedule_delay_beyond_remaining_elapsed_budget_and_checks_live_dispatch()
    {
        var clock = new ManualTimeProvider(BaseTimeUtc);
        using var state = new JobSubmissionControlState(clock);
        var jobId = Guid.NewGuid();

        state.BeginSubmit(out var attempt);
        state.RecordSubmitAccepted(CreateSnapshot(jobId, JobStatus.Running, clock.GetUtcNow().UtcDateTime), attempt);

        for (var i = 1; i <= 25; i++)
        {
            Assert.True(state.TryBeginPollDispatch(out var loopPollToken));
            state.RecordPollSucceeded(
                CreateSnapshot(jobId, JobStatus.Running, clock.GetUtcNow().UtcDateTime),
                loopPollToken);
        }

        Assert.Equal(TimeSpan.FromSeconds(5), state.Current.NextPollDelay);

        // At 299s with a 5s next delay, scheduling would land at 304s (> 300s cap).
        Assert.True(state.TryBeginPollDispatch(out var boundaryPollToken));
        clock.Advance(TimeSpan.FromSeconds(299));
        state.RecordPollSucceeded(
            CreateSnapshot(jobId, JobStatus.Running, clock.GetUtcNow().UtcDateTime),
            boundaryPollToken);
        Assert.Equal(PollingStatus.PausedByCap, state.Current.PollingStatus);
        Assert.Equal(PollingStopReason.ElapsedTimeLimitReached, state.Current.PollingStopReason);
        Assert.Null(state.Current.NextPollDelay);
        Assert.False(state.TryBeginPollDispatch());
        Assert.False(state.TriggerManualRefresh());

        // Live pre-dispatch guard also blocks delayed execution after expiry.
        using var delayedState = new JobSubmissionControlState(clock);
        var delayedJobId = Guid.NewGuid();
        delayedState.BeginSubmit(out var delayedAttempt);
        delayedState.RecordSubmitAccepted(CreateSnapshot(delayedJobId, JobStatus.Queued, clock.GetUtcNow().UtcDateTime), delayedAttempt);
        Assert.True(delayedState.TryBeginPollDispatch(out var pollToken));
        delayedState.RecordPollSucceeded(
            CreateSnapshot(delayedJobId, JobStatus.Running, clock.GetUtcNow().UtcDateTime),
            pollToken);

        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.False(delayedState.TryBeginPollDispatch());
        Assert.Equal(PollingStatus.PausedByCap, delayedState.Current.PollingStatus);
        Assert.Equal(PollingStopReason.ElapsedTimeLimitReached, delayedState.Current.PollingStopReason);
        Assert.Null(delayedState.Current.NextPollDelay);
    }

    [Fact]
    public void Polling_pauses_after_three_consecutive_transient_failures_and_manual_refresh_resets_counter()
    {
        var clock = new ManualTimeProvider(BaseTimeUtc);
        using var state = new JobSubmissionControlState(clock);
        var jobId = Guid.NewGuid();

        state.BeginSubmit(out var attempt);
        state.RecordSubmitAccepted(CreateSnapshot(jobId, JobStatus.Running, clock.GetUtcNow().UtcDateTime), attempt);

        Assert.True(state.TryBeginPollDispatch(out var p1));
        state.RecordPollTransientFailure(p1, "503", 503);
        Assert.True(state.TryBeginPollDispatch(out var p2));
        state.RecordPollTransientFailure(p2, "Timeout", null);
        Assert.Equal(PollingStatus.Active, state.Current.PollingStatus);
        Assert.Equal(2, state.Current.ConsecutiveTransientFailures);

        Assert.True(state.TryBeginPollDispatch(out var p3));
        state.RecordPollSucceeded(CreateSnapshot(jobId, JobStatus.Running, clock.GetUtcNow().UtcDateTime), p3);
        Assert.Equal(0, state.Current.ConsecutiveTransientFailures);

        Assert.True(state.TryBeginPollDispatch(out var p4));
        state.RecordPollTransientFailure(p4, "502", 502);
        Assert.True(state.TryBeginPollDispatch(out var p5));
        state.RecordPollTransientFailure(p5, "503", 503);
        Assert.True(state.TryBeginPollDispatch(out var p6));
        state.RecordPollTransientFailure(p6, "504", 504);
        Assert.Equal(PollingStatus.PausedByCap, state.Current.PollingStatus);
        Assert.Equal(PollingStopReason.ConsecutiveTransientFailuresReached, state.Current.PollingStopReason);
        Assert.Null(state.Current.NextPollDelay);

        Assert.True(state.TriggerManualRefresh());
        Assert.Equal(0, state.Current.ConsecutiveTransientFailures);
        Assert.Equal(PollingStatus.Active, state.Current.PollingStatus);
        Assert.Equal(TimeSpan.Zero, state.Current.NextPollDelay);
        Assert.True(state.Current.IsManualRefreshPending);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(404)]
    public void Non_retryable_client_errors_and_disposal_stop_polling_permanently(int statusCode)
    {
        var clock = new ManualTimeProvider(BaseTimeUtc);
        using var state = new JobSubmissionControlState(clock);
        var jobId = Guid.NewGuid();

        state.BeginSubmit(out var attempt);
        state.RecordSubmitAccepted(CreateSnapshot(jobId, JobStatus.Queued, clock.GetUtcNow().UtcDateTime), attempt);
        Assert.True(state.TryBeginPollDispatch(out var pollToken));
        state.RecordPollNonRetryableError(statusCode, pollToken, "Client error");

        Assert.Equal(PollingStatus.Stopped, state.Current.PollingStatus);
        Assert.Equal(PollingStopReason.NonRetryableClientError, state.Current.PollingStopReason);
        Assert.Null(state.Current.NextPollDelay);
        Assert.False(state.TriggerManualRefresh());

        using var disposedState = new JobSubmissionControlState(clock);
        disposedState.BeginSubmit(out var disposedAttempt);
        disposedState.RecordSubmitAccepted(CreateSnapshot(Guid.NewGuid(), JobStatus.Running, clock.GetUtcNow().UtcDateTime), disposedAttempt);
        disposedState.Dispose();

        Assert.True(disposedState.Current.IsDisposed);
        Assert.Equal(PollingStatus.Stopped, disposedState.Current.PollingStatus);
        Assert.Equal(PollingStopReason.Disposed, disposedState.Current.PollingStopReason);
        Assert.False(disposedState.TriggerManualRefresh());
    }

    [Fact]
    public void Pending_cancellation_persists_until_terminal_and_never_overwrites_committed_outcome()
    {
        var clock = new ManualTimeProvider(BaseTimeUtc);
        using var state = new JobSubmissionControlState(clock);
        var jobId = Guid.NewGuid();

        state.BeginSubmit(out var attempt);
        state.RecordSubmitAccepted(CreateSnapshot(jobId, JobStatus.Running, clock.GetUtcNow().UtcDateTime), attempt);

        Assert.True(state.BeginCancelRequest(out var cancelToken1));
        Assert.Equal(CancellationControlState.RequestInFlight, state.Current.CancellationState);
        Assert.False(state.BeginCancelRequest());

        state.RecordCancelFailed(cancelToken1, "Temporary error");
        Assert.Equal(CancellationControlState.Idle, state.Current.CancellationState);

        Assert.True(state.BeginCancelRequest(out var cancelToken2));
        state.RecordCancelAccepted(cancelToken2);
        Assert.Equal(CancellationControlState.PendingCancellation, state.Current.CancellationState);

        Assert.True(state.TryBeginPollDispatch(out var poll1));
        state.RecordPollSucceeded(
            CreateSnapshot(jobId, JobStatus.Running, clock.GetUtcNow().UtcDateTime),
            poll1);
        Assert.Equal(CancellationControlState.PendingCancellation, state.Current.CancellationState);

        Assert.True(state.TryBeginPollDispatch(out var poll2));
        state.RecordPollSucceeded(
            CreateSnapshot(
                jobId,
                JobStatus.Succeeded,
                clock.GetUtcNow().UtcDateTime,
                JobTerminationReason.Completed),
            poll2);
        Assert.Equal(JobStatus.Succeeded, state.Current.CurrentJobStatus);
        Assert.Equal(JobTerminationReason.Completed, state.Current.CommittedTerminationReason);
        Assert.Equal(CancellationControlState.CompletedWithOtherTerminalState, state.Current.CancellationState);
        Assert.Equal(PollingStatus.Stopped, state.Current.PollingStatus);

        state.RecordCancelAccepted(
            cancelToken2,
            CreateSnapshot(
                jobId,
                JobStatus.Cancelled,
                clock.GetUtcNow().UtcDateTime,
                JobTerminationReason.Cancelled));
        Assert.Equal(JobStatus.Succeeded, state.Current.CurrentJobStatus);
        Assert.Equal(CancellationControlState.CompletedWithOtherTerminalState, state.Current.CancellationState);
        Assert.False(state.BeginCancelRequest());
    }

    [Fact]
    public void Cancellation_winning_race_transitions_to_completed_as_cancelled_and_rejects_mismatched_job()
    {
        var clock = new ManualTimeProvider(BaseTimeUtc);
        using var state = new JobSubmissionControlState(clock);
        var jobId = Guid.NewGuid();

        state.BeginSubmit(out var attempt1);
        state.RecordSubmitAccepted(CreateSnapshot(jobId, JobStatus.Queued, clock.GetUtcNow().UtcDateTime), attempt1);
        Assert.True(state.BeginCancelRequest(out var cancelToken));
        state.RecordCancelAccepted(
            cancelToken,
            CreateSnapshot(
                jobId,
                JobStatus.Cancelled,
                clock.GetUtcNow().UtcDateTime,
                JobTerminationReason.Cancelled));

        Assert.Equal(JobStatus.Cancelled, state.Current.CurrentJobStatus);
        Assert.Equal(CancellationControlState.CompletedAsCancelled, state.Current.CancellationState);
        Assert.Equal(PollingStatus.Stopped, state.Current.PollingStatus);

        var otherJobId = Guid.NewGuid();
        state.StartNewSubmission();
        state.BeginSubmit(out var attempt2);
        state.RecordSubmitAccepted(CreateSnapshot(otherJobId, JobStatus.Queued, clock.GetUtcNow().UtcDateTime), attempt2);
        Assert.True(state.TryBeginPollDispatch(out var badJobPollToken));
        Assert.Throws<InvalidOperationException>(delegate
        {
            _ = state.RecordPollSucceeded(
                CreateSnapshot(jobId, JobStatus.Running, clock.GetUtcNow().UtcDateTime),
                badJobPollToken);
        });
    }

    [Fact]
    public void Timeout_winning_pending_interruption_is_not_reported_as_pending_cancellation()
    {
        var clock = new ManualTimeProvider(BaseTimeUtc);
        using var state = new JobSubmissionControlState(clock);
        var jobId = Guid.NewGuid();
        var now = clock.GetUtcNow().UtcDateTime;
        var timeoutPending = CreateSnapshot(
            jobId,
            JobStatus.Running,
            now,
            pendingInterruption: new JobInterruption(JobInterruptionKind.Timeout, now));

        state.BeginSubmit(out var attempt);
        state.RecordSubmitAccepted(CreateSnapshot(jobId, JobStatus.Running, now), attempt);

        // Cancel response returns a still-running snapshot where Timeout won first.
        Assert.True(state.BeginCancelRequest(out var cancelToken1));
        state.RecordCancelAccepted(cancelToken1, timeoutPending);
        Assert.True(state.Current.HasPendingInterruption);
        Assert.Equal(CancellationControlState.Idle, state.Current.CancellationState);

        // If a running snapshot reports pending Timeout and cancel then fails, revert to Idle (not PendingCancellation).
        Assert.True(state.TryBeginPollDispatch(out var pollToken));
        state.RecordPollSucceeded(timeoutPending, pollToken);
        Assert.Equal(CancellationControlState.Idle, state.Current.CancellationState);
        Assert.True(state.BeginCancelRequest(out var cancelToken2));
        state.RecordCancelFailed(cancelToken2, "Network failure", timeoutPending);
        Assert.Equal(CancellationControlState.Idle, state.Current.CancellationState);
        Assert.True(state.BeginCancelRequest());
    }

    [Fact]
    public void Snapshot_free_cancel_accepted_and_timeout_poll_converge_to_idle_in_both_orders()
    {
        var clock = new ManualTimeProvider(BaseTimeUtc);
        var now = clock.GetUtcNow().UtcDateTime;

        // Ordering A: snapshot-free cancel accepted arrives first, then poll reports authoritative Timeout.
        using var cancelFirst = new JobSubmissionControlState(clock);
        var jobA = Guid.NewGuid();
        var timeoutA = CreateSnapshot(
            jobA,
            JobStatus.Running,
            now,
            pendingInterruption: new JobInterruption(JobInterruptionKind.Timeout, now));
        cancelFirst.BeginSubmit(out var attemptA);
        cancelFirst.RecordSubmitAccepted(CreateSnapshot(jobA, JobStatus.Running, now), attemptA);
        Assert.True(cancelFirst.BeginCancelRequest(out var cancelTokenA));
        cancelFirst.RecordCancelAccepted(cancelTokenA);
        Assert.Equal(CancellationControlState.PendingCancellation, cancelFirst.Current.CancellationState);

        Assert.True(cancelFirst.TryBeginPollDispatch(out var pollTokenA));
        cancelFirst.RecordPollSucceeded(timeoutA, pollTokenA);
        Assert.True(cancelFirst.Current.HasPendingInterruption);
        Assert.Equal(CancellationControlState.Idle, cancelFirst.Current.CancellationState);

        // Ordering B: poll reports authoritative Timeout first, then snapshot-free cancel accepted arrives.
        using var timeoutFirst = new JobSubmissionControlState(clock);
        var jobB = Guid.NewGuid();
        var timeoutB = CreateSnapshot(
            jobB,
            JobStatus.Running,
            now,
            pendingInterruption: new JobInterruption(JobInterruptionKind.Timeout, now));
        timeoutFirst.BeginSubmit(out var attemptB);
        timeoutFirst.RecordSubmitAccepted(CreateSnapshot(jobB, JobStatus.Running, now), attemptB);
        Assert.True(timeoutFirst.TryBeginPollDispatch(out var pollTokenB));
        timeoutFirst.RecordPollSucceeded(timeoutB, pollTokenB);
        Assert.Equal(CancellationControlState.Idle, timeoutFirst.Current.CancellationState);

        Assert.True(timeoutFirst.BeginCancelRequest(out var cancelTokenB));
        timeoutFirst.RecordCancelAccepted(cancelTokenB);
        Assert.True(timeoutFirst.Current.HasPendingInterruption);
        Assert.Equal(CancellationControlState.Idle, timeoutFirst.Current.CancellationState);
    }

    [Fact]
    public void Overlapping_automatic_and_manual_poll_dispatches_cannot_exceed_60_polls()
    {
        var clock = new ManualTimeProvider(BaseTimeUtc);
        using var state = new JobSubmissionControlState(clock);
        var jobId = Guid.NewGuid();

        state.BeginSubmit(out var attempt);
        state.RecordSubmitAccepted(CreateSnapshot(jobId, JobStatus.Running, clock.GetUtcNow().UtcDateTime), attempt);

        for (var i = 1; i <= 59; i++)
        {
            Assert.True(state.TryBeginPollDispatch(out var token));
            Assert.True(state.IsPollInFlight);
            Assert.False(state.TryBeginPollDispatch());
            Assert.False(state.TriggerManualRefresh());
            state.RecordPollSucceeded(CreateSnapshot(jobId, JobStatus.Running, clock.GetUtcNow().UtcDateTime), token);
            Assert.False(state.IsPollInFlight);
        }

        // Dispatch poll 60; overlapping manual/automatic dispatch must be rejected until it completes.
        Assert.True(state.TryBeginPollDispatch(out var finalToken));
        Assert.True(state.IsPollInFlight);
        Assert.False(state.TriggerManualRefresh());
        Assert.False(state.TryBeginPollDispatch());

        state.RecordPollSucceeded(CreateSnapshot(jobId, JobStatus.Running, clock.GetUtcNow().UtcDateTime), finalToken);
        Assert.False(state.IsPollInFlight);
        Assert.Equal(60, state.Current.PollCount);
        Assert.Equal(PollingStatus.PausedByCap, state.Current.PollingStatus);
        Assert.Equal(PollingStopReason.PollCountLimitReached, state.Current.PollingStopReason);
        Assert.False(state.TryBeginPollDispatch());
        Assert.False(state.TriggerManualRefresh());

        // Transient and non-retryable completion paths also release the in-flight reservation.
        using var releaseState = new JobSubmissionControlState(clock);
        var releaseJobId = Guid.NewGuid();
        releaseState.BeginSubmit(out var releaseAttempt);
        releaseState.RecordSubmitAccepted(CreateSnapshot(releaseJobId, JobStatus.Running, clock.GetUtcNow().UtcDateTime), releaseAttempt);
        Assert.True(releaseState.TryBeginPollDispatch(out var transientToken));
        releaseState.RecordPollTransientFailure(transientToken, "503", 503);
        Assert.False(releaseState.IsPollInFlight);
        Assert.True(releaseState.TryBeginPollDispatch(out var notFoundToken));
        releaseState.RecordPollNonRetryableError(404, notFoundToken, "Missing");
        Assert.False(releaseState.IsPollInFlight);
    }

    [Fact]
    public void Late_nonterminal_cancel_response_after_terminal_poll_does_not_overwrite_terminal_state()
    {
        var clock = new ManualTimeProvider(BaseTimeUtc);
        using var state = new JobSubmissionControlState(clock);
        var jobId = Guid.NewGuid();
        var now = clock.GetUtcNow().UtcDateTime;

        state.BeginSubmit(out var attempt);
        state.RecordSubmitAccepted(CreateSnapshot(jobId, JobStatus.Running, now), attempt);
        Assert.True(state.BeginCancelRequest(out var cancelToken));

        // Terminal poll wins before the in-flight cancel HTTP response returns.
        Assert.True(state.TryBeginPollDispatch(out var terminalPollToken));
        state.RecordPollSucceeded(
            CreateSnapshot(jobId, JobStatus.Succeeded, now, JobTerminationReason.Completed),
            terminalPollToken);
        Assert.Equal(CancellationControlState.CompletedWithOtherTerminalState, state.Current.CancellationState);
        Assert.False(state.Current.HasPendingInterruption);

        var lateCancelPending = CreateSnapshot(
            jobId,
            JobStatus.Running,
            now,
            pendingInterruption: new JobInterruption(JobInterruptionKind.Cancellation, now));
        state.RecordCancelAccepted(cancelToken, lateCancelPending);
        Assert.Equal(JobStatus.Succeeded, state.Current.CurrentJobStatus);
        Assert.Equal(CancellationControlState.CompletedWithOtherTerminalState, state.Current.CancellationState);
        Assert.False(state.Current.HasPendingInterruption);

        var lateTimeoutPending = CreateSnapshot(
            jobId,
            JobStatus.Running,
            now,
            pendingInterruption: new JobInterruption(JobInterruptionKind.Timeout, now));
        state.RecordCancelAccepted(cancelToken, lateTimeoutPending);
        Assert.Equal(JobStatus.Succeeded, state.Current.CurrentJobStatus);
        Assert.Equal(CancellationControlState.CompletedWithOtherTerminalState, state.Current.CancellationState);
        Assert.False(state.Current.HasPendingInterruption);
    }

    [Fact]
    public void Elapsed_polling_budget_uses_monotonic_timestamp_immune_to_utc_clock_jumps()
    {
        var clock = new ManualTimeProvider(BaseTimeUtc);
        using var state = new JobSubmissionControlState(clock);
        var jobId = Guid.NewGuid();

        state.BeginSubmit(out var attempt);
        state.RecordSubmitAccepted(CreateSnapshot(jobId, JobStatus.Running, clock.GetUtcNow().UtcDateTime), attempt);

        // Forward UTC jump alone (10 minutes) must not prematurely stop polling after only 10 real seconds.
        clock.Advance(TimeSpan.FromSeconds(10));
        clock.AdjustUtcOnly(TimeSpan.FromMinutes(10));
        Assert.True(state.TryBeginPollDispatch(out var pollToken));
        state.RecordPollSucceeded(CreateSnapshot(jobId, JobStatus.Running, clock.GetUtcNow().UtcDateTime), pollToken);
        Assert.Equal(PollingStatus.Active, state.Current.PollingStatus);

        // Backward UTC jump after 5 real minutes must not extend the elapsed polling budget.
        clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(10));
        clock.AdjustUtcOnly(-TimeSpan.FromMinutes(1));
        Assert.False(state.TryBeginPollDispatch());
        Assert.Equal(PollingStatus.PausedByCap, state.Current.PollingStatus);
        Assert.Equal(PollingStopReason.ElapsedTimeLimitReached, state.Current.PollingStopReason);
        Assert.False(state.TriggerManualRefresh());
    }

    [Fact]
    public void Stale_callbacks_from_previous_job_generation_cannot_affect_new_job()
    {
        var clock = new ManualTimeProvider(BaseTimeUtc);
        using var state = new JobSubmissionControlState(clock);
        var now = clock.GetUtcNow().UtcDateTime;
        var jobAId = Guid.NewGuid();
        var jobBId = Guid.NewGuid();

        state.BeginSubmit(out var attemptA);
        state.RecordSubmitAccepted(CreateSnapshot(jobAId, JobStatus.Running, now), attemptA);
        Assert.True(state.TryBeginPollDispatch(out var jobAPollToken));
        Assert.True(state.BeginCancelRequest(out var jobACancelToken));

        // User starts a new submission and job B is accepted with an in-flight poll of its own.
        state.StartNewSubmission();
        state.BeginSubmit(out var attemptB);
        state.RecordSubmitAccepted(CreateSnapshot(jobBId, JobStatus.Running, now), attemptB);
        Assert.True(state.TryBeginPollDispatch(out var jobBPollToken));
        Assert.NotEqual(jobAPollToken, jobBPollToken);
        Assert.True(state.IsPollInFlight);

        // Late 404, transient failure, success, and no-snapshot cancel callbacks from job A are all ignored.
        state.RecordPollNonRetryableError(404, jobAPollToken, "Job A missing");
        state.RecordPollTransientFailure(jobAPollToken, "Job A 503", 503);
        state.RecordPollSucceeded(CreateSnapshot(jobAId, JobStatus.Succeeded, now, JobTerminationReason.Completed), jobAPollToken);
        state.RecordCancelAccepted(jobACancelToken);
        state.RecordCancelFailed(jobACancelToken, "Job A cancel failed");

        Assert.Equal(jobBId, state.Current.ActiveJobId);
        Assert.Equal(JobStatus.Running, state.Current.CurrentJobStatus);
        Assert.Equal(PollingStatus.Active, state.Current.PollingStatus);
        Assert.Equal(PollingStopReason.None, state.Current.PollingStopReason);
        Assert.True(state.IsPollInFlight);
        Assert.Equal(0, state.Current.PollCount);
        Assert.Equal(0, state.Current.ConsecutiveTransientFailures);
        Assert.Equal(CancellationControlState.Idle, state.Current.CancellationState);
        Assert.False(state.Current.HasPendingInterruption);
        Assert.Null(state.Current.LastErrorMessage);
        Assert.Null(state.Current.LastCancelErrorMessage);

        // Overlapping dispatch for job B is still blocked because job A's stale failure did not clear B's reservation.
        Assert.False(state.TryBeginPollDispatch());
        Assert.False(state.TriggerManualRefresh());

        // Job B's own completion works normally.
        state.RecordPollSucceeded(CreateSnapshot(jobBId, JobStatus.Running, now), jobBPollToken);
        Assert.False(state.IsPollInFlight);
        Assert.Equal(1, state.Current.PollCount);
        Assert.Equal(PollingStatus.Active, state.Current.PollingStatus);
    }

    [Fact]
    public void Late_completion_from_previous_poll_attempt_on_same_job_is_ignored()
    {
        var clock = new ManualTimeProvider(BaseTimeUtc);
        using var state = new JobSubmissionControlState(clock);
        var now = clock.GetUtcNow().UtcDateTime;
        var jobId = Guid.NewGuid();

        state.BeginSubmit(out var attempt);
        state.RecordSubmitAccepted(CreateSnapshot(jobId, JobStatus.Running, now), attempt);

        Assert.True(state.TryBeginPollDispatch(out var pollToken1));
        state.RecordPollTransientFailure(pollToken1, "Poll 1 timed out", null);
        Assert.False(state.IsPollInFlight);
        Assert.Equal(1, state.Current.PollCount);
        Assert.Equal(1, state.Current.ConsecutiveTransientFailures);

        // Retry poll #2 is dispatched on the same job and receives a distinct token.
        Assert.True(state.TryBeginPollDispatch(out var pollToken2));
        Assert.NotEqual(pollToken1, pollToken2);
        Assert.True(state.IsPollInFlight);

        // Late success, transient failure, and 404 from poll #1 must all be ignored.
        state.RecordPollSucceeded(CreateSnapshot(jobId, JobStatus.Succeeded, now, JobTerminationReason.Completed), pollToken1);
        state.RecordPollTransientFailure(pollToken1, "Late 503", 503);
        state.RecordPollNonRetryableError(404, pollToken1, "Late 404");

        Assert.Equal(JobStatus.Running, state.Current.CurrentJobStatus);
        Assert.Equal(PollingStatus.Active, state.Current.PollingStatus);
        Assert.Equal(PollingStopReason.None, state.Current.PollingStopReason);
        Assert.True(state.IsPollInFlight);
        Assert.Equal(1, state.Current.PollCount);
        Assert.Equal(1, state.Current.ConsecutiveTransientFailures);
        Assert.False(state.TryBeginPollDispatch());

        // Poll #2's own response completes normally.
        state.RecordPollSucceeded(CreateSnapshot(jobId, JobStatus.Running, now), pollToken2);
        Assert.False(state.IsPollInFlight);
        Assert.Equal(2, state.Current.PollCount);
        Assert.Equal(0, state.Current.ConsecutiveTransientFailures);
    }

    [Fact]
    public void Late_cancel_callbacks_from_previous_attempt_on_same_job_are_ignored()
    {
        var clock = new ManualTimeProvider(BaseTimeUtc);
        using var state = new JobSubmissionControlState(clock);
        var now = clock.GetUtcNow().UtcDateTime;
        var jobId = Guid.NewGuid();

        state.BeginSubmit(out var attempt);
        state.RecordSubmitAccepted(CreateSnapshot(jobId, JobStatus.Running, now), attempt);

        Assert.True(state.BeginCancelRequest(out var cancelToken1));
        state.RecordCancelFailed(cancelToken1, "Cancel 1 timed out");
        Assert.Equal(CancellationControlState.Idle, state.Current.CancellationState);

        // Retry cancellation on the same job receives a distinct token.
        Assert.True(state.BeginCancelRequest(out var cancelToken2));
        Assert.NotEqual(cancelToken1, cancelToken2);
        Assert.Equal(CancellationControlState.RequestInFlight, state.Current.CancellationState);

        // Late failure and acceptance from attempt #1 must not affect attempt #2's in-flight state.
        state.RecordCancelFailed(cancelToken1, "Late fail 1");
        state.RecordCancelAccepted(cancelToken1);
        Assert.Equal(CancellationControlState.RequestInFlight, state.Current.CancellationState);
        Assert.False(state.Current.HasPendingInterruption);
        Assert.False(state.BeginCancelRequest());

        // Attempt #2 completes normally and consumes its token so replay is also ignored.
        state.RecordCancelAccepted(cancelToken2);
        Assert.Equal(CancellationControlState.PendingCancellation, state.Current.CancellationState);
        Assert.True(state.Current.HasPendingInterruption);

        state.RecordCancelFailed(cancelToken2, "Replayed failure");
        Assert.Equal(CancellationControlState.PendingCancellation, state.Current.CancellationState);
    }

    private static JobStatusSnapshot CreateSnapshot(
        Guid jobId,
        JobStatus status,
        DateTime utcNow,
        JobTerminationReason? terminationReason = null,
        JobInterruption? pendingInterruption = null)
    {
        return new JobStatusSnapshot(
            jobId,
            "internal-owner",
            status,
            pendingInterruption,
            terminationReason,
            null,
            null,
            IsUsageEligible: status != JobStatus.Queued,
            AttemptCount: status == JobStatus.Queued ? 0 : 1,
            HasRetainedPlan: status == JobStatus.Succeeded,
            utcNow,
            utcNow,
            terminationReason.HasValue ? utcNow : null);
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;
        private long _timestamp;

        public ManualTimeProvider(DateTimeOffset initialUtcNow)
        {
            _utcNow = initialUtcNow.ToUniversalTime();
            _timestamp = 0;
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
            return _utcNow;
        }

        public override long GetTimestamp()
        {
            return _timestamp;
        }

        public void Advance(TimeSpan delta)
        {
            _utcNow = _utcNow.Add(delta);
            _timestamp += delta.Ticks;
        }

        public void AdjustUtcOnly(TimeSpan delta)
        {
            _utcNow = _utcNow.Add(delta);
        }
    }
}
