namespace CuttingOptimizer.Application.Jobs;

/// <summary>Submission lifecycle phase controlling idempotency-key retention and edit locking (TA-027).</summary>
public enum SubmissionPhase
{
    Idle,
    Submitting,
    SubmissionOutcomeUncertain,
    Accepted,
    ValidationRejected,
    Conflict
}

/// <summary>Bounded polling loop status for an accepted non-terminal job (TA-027).</summary>
public enum PollingStatus
{
    Idle,
    Active,
    PausedByCap,
    Stopped
}

/// <summary>Reason automatic polling paused or stopped.</summary>
public enum PollingStopReason
{
    None,
    TerminalState,
    ElapsedTimeLimitReached,
    PollCountLimitReached,
    ConsecutiveTransientFailuresReached,
    NonRetryableClientError,
    Disposed
}

/// <summary>Cancellation control status that never overwrites a committed terminal outcome.</summary>
public enum CancellationControlState
{
    Idle,
    RequestInFlight,
    PendingCancellation,
    CompletedAsCancelled,
    CompletedWithOtherTerminalState
}

/// <summary>Approved bounded browser polling schedule and caps for TA-027.</summary>
public static class JobPollingPolicy
{
    public const int FirstTierMaxPolls = 10;
    public const int SecondTierMaxPolls = 15;
    public const int MaxPolls = 60;
    public const int MaxConsecutiveTransientFailures = 3;

    public static TimeSpan FirstTierInterval { get; } = TimeSpan.FromSeconds(1);
    public static TimeSpan SecondTierInterval { get; } = TimeSpan.FromSeconds(2);
    public static TimeSpan ThirdTierInterval { get; } = TimeSpan.FromSeconds(5);
    public static TimeSpan MaxTotalElapsed { get; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Returns the stepped backoff delay before the next poll after <paramref name="completedPollCount"/>
    /// polls: <c>1s</c> x 10 polls, <c>2s</c> x 15 polls, then <c>5s</c> thereafter.
    /// </summary>
    public static TimeSpan GetDelay(int completedPollCount)
    {
        if (completedPollCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(completedPollCount), "Poll count cannot be negative.");
        }

        if (completedPollCount < FirstTierMaxPolls)
        {
            return FirstTierInterval;
        }

        if (completedPollCount < FirstTierMaxPolls + SecondTierMaxPolls)
        {
            return SecondTierInterval;
        }

        return ThirdTierInterval;
    }
}

/// <summary>Immutable snapshot of <see cref="JobSubmissionControlState"/>.</summary>
public sealed record JobSubmissionControlSnapshot(
    SubmissionPhase SubmissionPhase,
    string? CurrentIdempotencyKey,
    bool IsEditingLocked,
    int SubmitAttemptCount,
    bool LastSubmissionWasReplay,
    int? LastSubmitStatusCode,
    Guid? ActiveJobId,
    JobStatus? CurrentJobStatus,
    JobTerminationReason? CommittedTerminationReason,
    bool HasPendingInterruption,
    PollingStatus PollingStatus,
    PollingStopReason PollingStopReason,
    int PollCount,
    int ConsecutiveTransientFailures,
    TimeSpan? NextPollDelay,
    TimeSpan PollingElapsed,
    bool IsManualRefreshPending,
    int? LastPollStatusCode,
    CancellationControlState CancellationState,
    string? LastErrorMessage,
    string? LastCancelErrorMessage,
    bool IsDisposed);

/// <summary>
/// Pure, <see cref="TimeProvider"/>-driven state machine managing idempotency-key retention/rotation,
/// bounded stepped-backoff polling, manual refresh, and cancellation precedence for manual job submission (TA-027).
/// </summary>
public sealed class JobSubmissionControlState : IDisposable
{
    private readonly TimeProvider _timeProvider;
    private readonly Func<string> _keyGenerator;

    private SubmissionPhase _submissionPhase = SubmissionPhase.Idle;
    private string? _currentIdempotencyKey;
    private int _submitAttemptCount;
    private bool _lastSubmissionWasReplay;
    private int? _lastSubmitStatusCode;

    private Guid? _activeJobId;
    private JobStatus? _currentJobStatus;
    private JobTerminationReason? _committedTerminationReason;
    private bool _hasPendingInterruption;
    private JobInterruptionKind? _observedPendingInterruptionKind;

    private PollingStatus _pollingStatus = PollingStatus.Idle;
    private PollingStopReason _pollingStopReason = PollingStopReason.None;
    private long? _pollingStartTimestamp;
    private int _pollCount;
    private int _consecutiveTransientFailures;
    private TimeSpan? _nextPollDelay;
    private long _nextPollToken;
    private long _activePollToken;
    private bool _isPollInFlight;
    private bool _isManualRefreshPending;
    private int? _lastPollStatusCode;

    private CancellationControlState _cancellationState = CancellationControlState.Idle;
    private long _nextCancelToken;
    private long _activeCancelToken;
    private long _submitAttemptToken;
    private long _trackingGeneration;
    private string? _lastErrorMessage;
    private string? _lastCancelErrorMessage;
    private bool _disposed;
    private JobSubmissionControlSnapshot _current;

    /// <summary>Initializes a new state machine using the supplied clock and optional ASCII key generator.</summary>
    public JobSubmissionControlState(
        TimeProvider? timeProvider = null,
        Func<string>? keyGenerator = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _keyGenerator = keyGenerator ?? GenerateDefaultIdempotencyKey;
        _current = BuildSnapshot();
    }

    /// <summary>Raised whenever submission, polling, or cancellation state changes.</summary>
    public event Action<JobSubmissionControlSnapshot>? StateChanged;

    /// <summary>Latest immutable control-state snapshot.</summary>
    public JobSubmissionControlSnapshot Current
    {
        get
        {
            return _current;
        }
    }

    /// <summary>Monotonic fence token incremented on each submit attempt, abandonment, reset, or disposal.</summary>
    public long CurrentSubmitAttemptToken
    {
        get
        {
            return _submitAttemptToken;
        }
    }

    /// <summary>Monotonic fence token incremented whenever tracked job context changes or resets.</summary>
    public long CurrentTrackingGeneration
    {
        get
        {
            return _trackingGeneration;
        }
    }

    /// <summary>Whether a poll request has been reserved/dispatched and has not yet completed.</summary>
    public bool IsPollInFlight
    {
        get
        {
            return _isPollInFlight;
        }
    }

    /// <summary>Whether edits must remain locked to prevent silent idempotency-key mismatch.</summary>
    public bool IsEditingLocked
    {
        get
        {
            return _submissionPhase is SubmissionPhase.Submitting
                or SubmissionPhase.SubmissionOutcomeUncertain
                or SubmissionPhase.Accepted
                or SubmissionPhase.Conflict;
        }
    }

    /// <summary>
    /// Begins a submission attempt, generating a validated ASCII key lazily on the first attempt and
    /// retaining the exact same key across uncertain retries and unedited <c>400</c> retries.
    /// </summary>
    public string BeginSubmit()
    {
        return BeginSubmit(out _);
    }

    /// <summary>
    /// Begins a submission attempt and returns the <paramref name="submitAttemptToken"/> fence token
    /// that must be supplied when the submission request completes.
    /// </summary>
    public string BeginSubmit(out long submitAttemptToken)
    {
        ThrowIfDisposed();

        if (_submissionPhase is not (SubmissionPhase.Idle
            or SubmissionPhase.SubmissionOutcomeUncertain
            or SubmissionPhase.ValidationRejected))
        {
            throw new InvalidOperationException(
                $"Cannot begin submission while in phase '{_submissionPhase}'.");
        }

        if (_currentIdempotencyKey is null)
        {
            _currentIdempotencyKey = GenerateValidatedKey();
        }

        _submitAttemptToken++;
        submitAttemptToken = _submitAttemptToken;
        _submissionPhase = SubmissionPhase.Submitting;
        _submitAttemptCount++;
        _lastSubmissionWasReplay = false;
        _lastSubmitStatusCode = null;
        _lastErrorMessage = null;
        Commit();
        return _currentIdempotencyKey;
    }

    /// <summary>
    /// Records an HTTP <c>202</c> acceptance or idempotent replay for <paramref name="submitAttemptToken"/>
    /// and starts bounded polling if non-terminal. Obsolete attempts are ignored before phase checks.
    /// </summary>
    public JobSubmissionControlSnapshot RecordSubmitAccepted(
        JobStatusSnapshot snapshot,
        long submitAttemptToken,
        bool isReplay = false)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (_disposed || submitAttemptToken != _submitAttemptToken)
        {
            return _current;
        }

        EnsurePhase(SubmissionPhase.Submitting, nameof(RecordSubmitAccepted));

        _submissionPhase = SubmissionPhase.Accepted;
        _trackingGeneration++;
        _lastSubmissionWasReplay = isReplay;
        _lastSubmitStatusCode = 202;
        _lastErrorMessage = null;
        _lastCancelErrorMessage = null;
        _activeJobId = snapshot.JobId;
        _currentJobStatus = snapshot.Status;
        _committedTerminationReason = snapshot.CommittedTerminationReason;
        _hasPendingInterruption = snapshot.PendingInterruption is not null;
        _observedPendingInterruptionKind = snapshot.PendingInterruption?.Kind;
        _pollCount = 0;
        _consecutiveTransientFailures = 0;
        _lastPollStatusCode = null;
        _activePollToken = 0;
        _isPollInFlight = false;
        _isManualRefreshPending = false;
        _activeCancelToken = 0;

        if (IsTerminalStatus(snapshot.Status))
        {
            _pollingStatus = PollingStatus.Stopped;
            _pollingStopReason = PollingStopReason.TerminalState;
            _pollingStartTimestamp = null;
            _nextPollDelay = null;
            _cancellationState = MapTerminalCancellationState(snapshot.Status);
        }
        else
        {
            _pollingStatus = PollingStatus.Active;
            _pollingStopReason = PollingStopReason.None;
            _pollingStartTimestamp = _timeProvider.GetTimestamp();
            _nextPollDelay = JobPollingPolicy.GetDelay(0);
            _cancellationState = IsCancellationInterruption(snapshot.PendingInterruption)
                ? CancellationControlState.PendingCancellation
                : CancellationControlState.Idle;
        }

        return Commit();
    }

    /// <summary>
    /// Records a known HTTP <c>400</c> validation rejection (no job created) for
    /// <paramref name="submitAttemptToken"/>; retains key until input is edited.
    /// Obsolete attempts are ignored before phase checks.
    /// </summary>
    public JobSubmissionControlSnapshot RecordSubmitValidationRejected(
        long submitAttemptToken,
        string? errorMessage = null)
    {
        if (_disposed || submitAttemptToken != _submitAttemptToken)
        {
            return _current;
        }

        EnsurePhase(SubmissionPhase.Submitting, nameof(RecordSubmitValidationRejected));

        _submissionPhase = SubmissionPhase.ValidationRejected;
        _lastSubmissionWasReplay = false;
        _lastSubmitStatusCode = 400;
        _lastErrorMessage = errorMessage;
        return Commit();
    }

    /// <summary>
    /// Records an HTTP <c>409</c> idempotency conflict for <paramref name="submitAttemptToken"/>;
    /// keeps key and edit lock until <see cref="StartNewSubmission"/>.
    /// Obsolete attempts are ignored before phase checks.
    /// </summary>
    public JobSubmissionControlSnapshot RecordSubmitConflict(
        long submitAttemptToken,
        string? errorMessage = null)
    {
        if (_disposed || submitAttemptToken != _submitAttemptToken)
        {
            return _current;
        }

        EnsurePhase(SubmissionPhase.Submitting, nameof(RecordSubmitConflict));

        _submissionPhase = SubmissionPhase.Conflict;
        _lastSubmissionWasReplay = false;
        _lastSubmitStatusCode = 409;
        _lastErrorMessage = errorMessage;
        return Commit();
    }

    /// <summary>
    /// Records an uncertain outcome (network failure, timeout, or HTTP <c>503</c>) for
    /// <paramref name="submitAttemptToken"/>; retains the exact same idempotency key and locks edits
    /// until settled or explicitly abandoned. Obsolete attempts are ignored before phase checks.
    /// </summary>
    public JobSubmissionControlSnapshot RecordSubmitUncertain(
        long submitAttemptToken,
        string? errorMessage = null,
        int? statusCode = null)
    {
        if (_disposed || submitAttemptToken != _submitAttemptToken)
        {
            return _current;
        }

        EnsurePhase(SubmissionPhase.Submitting, nameof(RecordSubmitUncertain));

        _submissionPhase = SubmissionPhase.SubmissionOutcomeUncertain;
        _lastSubmissionWasReplay = false;
        _lastSubmitStatusCode = statusCode;
        _lastErrorMessage = errorMessage;
        return Commit();
    }

    /// <summary>
    /// Rotates the idempotency key and returns to <see cref="SubmissionPhase.Idle"/> solely after a
    /// settled <c>202</c> (<see cref="SubmissionPhase.Accepted"/>) or <c>409</c> (<see cref="SubmissionPhase.Conflict"/>).
    /// </summary>
    public string StartNewSubmission()
    {
        ThrowIfDisposed();
        if (_submissionPhase is not (SubmissionPhase.Accepted or SubmissionPhase.Conflict))
        {
            throw new InvalidOperationException(
                $"Cannot start a new submission from phase '{_submissionPhase}'. "
                + "Only Accepted (202) and Conflict (409) permit key rotation via StartNewSubmission.");
        }

        _currentIdempotencyKey = GenerateValidatedKey();
        ResetTrackingState();
        _submissionPhase = SubmissionPhase.Idle;
        Commit();
        return _currentIdempotencyKey;
    }

    /// <summary>
    /// Notifies the state machine that draft input changed. Rotates the key and returns to
    /// <see cref="SubmissionPhase.Idle"/> only after a known <c>400</c> rejection.
    /// Returns <c>false</c> without rotating when editing is locked.
    /// </summary>
    public bool NotifyInputEdited()
    {
        ThrowIfDisposed();
        if (_submissionPhase == SubmissionPhase.ValidationRejected)
        {
            _submitAttemptToken++;
            _currentIdempotencyKey = GenerateValidatedKey();
            _submissionPhase = SubmissionPhase.Idle;
            _submitAttemptCount = 0;
            _lastSubmitStatusCode = null;
            _lastErrorMessage = null;
            Commit();
            return true;
        }

        return _submissionPhase == SubmissionPhase.Idle;
    }

    /// <summary>Explicitly abandons an uncertain submission attempt and rotates to a fresh idempotency key.</summary>
    public string AbandonUncertainAttemptAndResetKey()
    {
        ThrowIfDisposed();
        EnsurePhase(SubmissionPhase.SubmissionOutcomeUncertain, nameof(AbandonUncertainAttemptAndResetKey));

        _currentIdempotencyKey = GenerateValidatedKey();
        ResetTrackingState();
        _submissionPhase = SubmissionPhase.Idle;
        Commit();
        return _currentIdempotencyKey;
    }

    /// <summary>
    /// Records a successful poll response for <paramref name="pollToken"/> and updates terminal
    /// state, cancellation precedence, or next backoff delay. Obsolete poll tokens are ignored.
    /// </summary>
    public JobSubmissionControlSnapshot RecordPollSucceeded(JobStatusSnapshot snapshot, long pollToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (_disposed
            || _pollingStatus == PollingStatus.Stopped
            || !_activeJobId.HasValue
            || pollToken <= 0
            || pollToken != _activePollToken)
        {
            return _current;
        }

        EnsureMatchingActiveJob(snapshot.JobId);

        _pollCount++;
        _consecutiveTransientFailures = 0;
        _lastPollStatusCode = 200;
        _lastErrorMessage = null;
        _activePollToken = 0;
        _isPollInFlight = false;
        _isManualRefreshPending = false;

        ApplyJobSnapshot(snapshot);
        if (IsTerminalStatus(snapshot.Status))
        {
            _pollingStatus = PollingStatus.Stopped;
            _pollingStopReason = PollingStopReason.TerminalState;
            _nextPollDelay = null;
            return Commit();
        }

        EvaluatePollingCaps();
        return Commit();
    }

    /// <summary>
    /// Records a transient poll failure (network error, timeout, or transient 5xx) for
    /// <paramref name="pollToken"/> and applies failure/poll/time caps. Obsolete poll tokens are ignored.
    /// </summary>
    public JobSubmissionControlSnapshot RecordPollTransientFailure(
        long pollToken,
        string? errorMessage = null,
        int? statusCode = null)
    {
        if (_disposed
            || _pollingStatus == PollingStatus.Stopped
            || !_activeJobId.HasValue
            || pollToken <= 0
            || pollToken != _activePollToken)
        {
            return _current;
        }

        _pollCount++;
        _consecutiveTransientFailures++;
        _lastPollStatusCode = statusCode;
        _lastErrorMessage = errorMessage;
        _activePollToken = 0;
        _isPollInFlight = false;
        _isManualRefreshPending = false;

        EvaluatePollingCaps();
        return Commit();
    }

    /// <summary>
    /// Stops polling permanently on a non-retryable HTTP <c>400</c> or <c>404</c> poll response for
    /// <paramref name="pollToken"/>. Obsolete poll tokens are ignored.
    /// </summary>
    public JobSubmissionControlSnapshot RecordPollNonRetryableError(
        int statusCode,
        long pollToken,
        string? errorMessage = null)
    {
        if (statusCode is not (400 or 404))
        {
            throw new ArgumentOutOfRangeException(
                nameof(statusCode),
                statusCode,
                "Only HTTP 400 and 404 are treated as non-retryable poll client errors.");
        }

        if (_disposed
            || _pollingStatus == PollingStatus.Stopped
            || !_activeJobId.HasValue
            || pollToken <= 0
            || pollToken != _activePollToken)
        {
            return _current;
        }

        _pollCount++;
        _lastPollStatusCode = statusCode;
        _lastErrorMessage = errorMessage;
        _activePollToken = 0;
        _isPollInFlight = false;
        _isManualRefreshPending = false;
        _pollingStatus = PollingStatus.Stopped;
        _pollingStopReason = PollingStopReason.NonRetryableClientError;
        _nextPollDelay = null;
        return Commit();
    }

    /// <summary>
    /// Resets the consecutive transient failure counter and schedules an immediate manual refresh
    /// while total poll-count and elapsed-time caps remain unexhausted.
    /// Rejects refreshes once either total cap is reached or polling is permanently stopped
    /// (terminal state, <c>400</c>/<c>404</c>, or disposed); only transient-failure pauses are resumable.
    /// </summary>
    public bool TriggerManualRefresh()
    {
        if (_disposed || _pollingStatus == PollingStatus.Stopped || !_activeJobId.HasValue || _isPollInFlight)
        {
            return false;
        }

        if (_pollCount >= JobPollingPolicy.MaxPolls)
        {
            TransitionToPausedCap(PollingStopReason.PollCountLimitReached);
            return false;
        }

        if (GetPollingElapsed() >= JobPollingPolicy.MaxTotalElapsed)
        {
            TransitionToPausedCap(PollingStopReason.ElapsedTimeLimitReached);
            return false;
        }

        if (_pollingStatus == PollingStatus.PausedByCap
            && _pollingStopReason != PollingStopReason.ConsecutiveTransientFailuresReached)
        {
            return false;
        }

        _consecutiveTransientFailures = 0;
        _lastErrorMessage = null;
        _isManualRefreshPending = true;
        _nextPollDelay = TimeSpan.Zero;
        _pollingStatus = PollingStatus.Active;
        _pollingStopReason = PollingStopReason.None;

        Commit();
        return true;
    }

    /// <summary>
    /// Evaluates live poll eligibility immediately before dispatching a scheduled or manual poll request.
    /// Returns <c>false</c> and pauses polling if a transient-failure, poll-count, or elapsed-time cap
    /// has expired since the delay was computed.
    /// </summary>
    public bool TryBeginPollDispatch()
    {
        return TryBeginPollDispatch(out _);
    }

    /// <summary>
    /// Evaluates live poll eligibility, reserves the single in-flight poll slot, and returns a unique
    /// per-dispatch <paramref name="pollToken"/> fence token that must be supplied when the poll completes.
    /// </summary>
    public bool TryBeginPollDispatch(out long pollToken)
    {
        pollToken = 0;
        if (_disposed || _pollingStatus != PollingStatus.Active || !_activeJobId.HasValue || _isPollInFlight)
        {
            return false;
        }

        if (_currentJobStatus.HasValue && IsTerminalStatus(_currentJobStatus.Value))
        {
            _pollingStatus = PollingStatus.Stopped;
            _pollingStopReason = PollingStopReason.TerminalState;
            _nextPollDelay = null;
            _isManualRefreshPending = false;
            Commit();
            return false;
        }

        if (_consecutiveTransientFailures >= JobPollingPolicy.MaxConsecutiveTransientFailures)
        {
            TransitionToPausedCap(PollingStopReason.ConsecutiveTransientFailuresReached);
            return false;
        }

        if (_pollCount >= JobPollingPolicy.MaxPolls)
        {
            TransitionToPausedCap(PollingStopReason.PollCountLimitReached);
            return false;
        }

        if (GetPollingElapsed() >= JobPollingPolicy.MaxTotalElapsed)
        {
            TransitionToPausedCap(PollingStopReason.ElapsedTimeLimitReached);
            return false;
        }

        _isPollInFlight = true;
        _isManualRefreshPending = false;
        _activePollToken = ++_nextPollToken;
        pollToken = _activePollToken;
        Commit();
        return true;
    }

    /// <summary>Begins a cancellation request for the active non-terminal job.</summary>
    public bool BeginCancelRequest()
    {
        return BeginCancelRequest(out _);
    }

    /// <summary>
    /// Begins a cancellation request for the active non-terminal job and returns a unique
    /// per-attempt <paramref name="cancelToken"/> fence token that must be supplied when the request completes.
    /// </summary>
    public bool BeginCancelRequest(out long cancelToken)
    {
        ThrowIfDisposed();
        cancelToken = 0;
        if (!_activeJobId.HasValue)
        {
            throw new InvalidOperationException("Cannot request cancellation without an active job.");
        }

        if (_currentJobStatus.HasValue && IsTerminalStatus(_currentJobStatus.Value))
        {
            return false;
        }

        if (_cancellationState is CancellationControlState.RequestInFlight
            or CancellationControlState.PendingCancellation)
        {
            return false;
        }

        _cancellationState = CancellationControlState.RequestInFlight;
        _lastCancelErrorMessage = null;
        _activeCancelToken = ++_nextCancelToken;
        cancelToken = _activeCancelToken;
        Commit();
        return true;
    }

    /// <summary>
    /// Records cancellation acceptance for <paramref name="cancelToken"/> without overwriting
    /// any already-committed terminal outcome. Obsolete or already-consumed tokens are ignored.
    /// </summary>
    public JobSubmissionControlSnapshot RecordCancelAccepted(
        long cancelToken,
        JobStatusSnapshot? snapshot = null)
    {
        if (_disposed
            || !_activeJobId.HasValue
            || cancelToken <= 0
            || cancelToken != _activeCancelToken)
        {
            return _current;
        }

        _activeCancelToken = 0;

        if (_currentJobStatus.HasValue && IsTerminalStatus(_currentJobStatus.Value))
        {
            return _current;
        }

        if (snapshot is not null)
        {
            EnsureMatchingActiveJob(snapshot.JobId);
            ApplyJobSnapshot(snapshot);
            if (IsTerminalStatus(snapshot.Status))
            {
                _pollingStatus = PollingStatus.Stopped;
                _pollingStopReason = PollingStopReason.TerminalState;
                _activePollToken = 0;
                _isPollInFlight = false;
                _nextPollDelay = null;
                return Commit();
            }

            if (snapshot.PendingInterruption is { } interruption)
            {
                _hasPendingInterruption = true;
                _observedPendingInterruptionKind = interruption.Kind;
                _cancellationState = interruption.Kind == JobInterruptionKind.Cancellation
                    ? CancellationControlState.PendingCancellation
                    : CancellationControlState.Idle;
                _lastCancelErrorMessage = null;
                return Commit();
            }
        }

        if (_observedPendingInterruptionKind == JobInterruptionKind.Timeout)
        {
            _cancellationState = CancellationControlState.Idle;
            _lastCancelErrorMessage = null;
            return Commit();
        }

        _hasPendingInterruption = true;
        _cancellationState = CancellationControlState.PendingCancellation;
        _lastCancelErrorMessage = null;
        return Commit();
    }

    /// <summary>
    /// Records a failed cancellation request for <paramref name="cancelToken"/> without overwriting
    /// any committed terminal outcome or downgrading an already-observed pending cancellation.
    /// Obsolete or already-consumed tokens are ignored.
    /// </summary>
    public JobSubmissionControlSnapshot RecordCancelFailed(
        long cancelToken,
        string? errorMessage = null,
        JobStatusSnapshot? authoritativeSnapshot = null)
    {
        if (_disposed
            || !_activeJobId.HasValue
            || cancelToken <= 0
            || cancelToken != _activeCancelToken)
        {
            return _current;
        }

        _activeCancelToken = 0;

        if (_currentJobStatus.HasValue && IsTerminalStatus(_currentJobStatus.Value))
        {
            return _current;
        }

        if (authoritativeSnapshot is not null)
        {
            EnsureMatchingActiveJob(authoritativeSnapshot.JobId);
            ApplyJobSnapshot(authoritativeSnapshot);
            if (IsTerminalStatus(authoritativeSnapshot.Status))
            {
                _pollingStatus = PollingStatus.Stopped;
                _pollingStopReason = PollingStopReason.TerminalState;
                _activePollToken = 0;
                _isPollInFlight = false;
                _nextPollDelay = null;
                return Commit();
            }
        }

        _lastCancelErrorMessage = errorMessage;
        if (_cancellationState == CancellationControlState.RequestInFlight)
        {
            _cancellationState = CancellationControlState.Idle;
        }

        return Commit();
    }

    /// <summary>Marks this control state disposed and stops polling immediately.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _submitAttemptToken++;
        _trackingGeneration++;
        _activePollToken = 0;
        _activeCancelToken = 0;
        _isPollInFlight = false;
        _isManualRefreshPending = false;
        _nextPollDelay = null;
        if (_pollingStatus != PollingStatus.Stopped)
        {
            _pollingStatus = PollingStatus.Stopped;
            _pollingStopReason = PollingStopReason.Disposed;
        }

        Commit();
    }

    private void EvaluatePollingCaps()
    {
        if (_consecutiveTransientFailures >= JobPollingPolicy.MaxConsecutiveTransientFailures)
        {
            _pollingStatus = PollingStatus.PausedByCap;
            _pollingStopReason = PollingStopReason.ConsecutiveTransientFailuresReached;
            _nextPollDelay = null;
            return;
        }

        if (_pollCount >= JobPollingPolicy.MaxPolls)
        {
            _pollingStatus = PollingStatus.PausedByCap;
            _pollingStopReason = PollingStopReason.PollCountLimitReached;
            _nextPollDelay = null;
            return;
        }

        var elapsed = GetPollingElapsed();
        if (elapsed >= JobPollingPolicy.MaxTotalElapsed)
        {
            _pollingStatus = PollingStatus.PausedByCap;
            _pollingStopReason = PollingStopReason.ElapsedTimeLimitReached;
            _nextPollDelay = null;
            return;
        }

        var remainingBudget = JobPollingPolicy.MaxTotalElapsed - elapsed;
        var nextDelay = JobPollingPolicy.GetDelay(_pollCount);
        if (nextDelay > remainingBudget)
        {
            _pollingStatus = PollingStatus.PausedByCap;
            _pollingStopReason = PollingStopReason.ElapsedTimeLimitReached;
            _nextPollDelay = null;
            return;
        }

        _pollingStatus = PollingStatus.Active;
        _pollingStopReason = PollingStopReason.None;
        _nextPollDelay = nextDelay;
    }

    private void TransitionToPausedCap(PollingStopReason reason)
    {
        _pollingStatus = PollingStatus.PausedByCap;
        _pollingStopReason = reason;
        _nextPollDelay = null;
        _isManualRefreshPending = false;
        Commit();
    }

    private void ApplyJobSnapshot(JobStatusSnapshot snapshot)
    {
        if (_currentJobStatus.HasValue && IsTerminalStatus(_currentJobStatus.Value))
        {
            return;
        }

        _currentJobStatus = snapshot.Status;
        _committedTerminationReason = snapshot.CommittedTerminationReason;

        if (snapshot.PendingInterruption is { } interruption)
        {
            _hasPendingInterruption = true;
            _observedPendingInterruptionKind = interruption.Kind;
        }

        if (IsTerminalStatus(snapshot.Status))
        {
            _activeCancelToken = 0;
            _cancellationState = MapTerminalCancellationState(snapshot.Status);
        }
        else if (snapshot.PendingInterruption is { } pending)
        {
            _cancellationState = pending.Kind == JobInterruptionKind.Cancellation
                ? CancellationControlState.PendingCancellation
                : CancellationControlState.Idle;
        }
    }

    private void ResetTrackingState()
    {
        _submitAttemptToken++;
        _trackingGeneration++;
        _submitAttemptCount = 0;
        _lastSubmissionWasReplay = false;
        _lastSubmitStatusCode = null;
        _activeJobId = null;
        _currentJobStatus = null;
        _committedTerminationReason = null;
        _hasPendingInterruption = false;
        _observedPendingInterruptionKind = null;
        _pollingStatus = PollingStatus.Idle;
        _pollingStopReason = PollingStopReason.None;
        _pollingStartTimestamp = null;
        _pollCount = 0;
        _consecutiveTransientFailures = 0;
        _nextPollDelay = null;
        _activePollToken = 0;
        _isPollInFlight = false;
        _isManualRefreshPending = false;
        _lastPollStatusCode = null;
        _activeCancelToken = 0;
        _cancellationState = CancellationControlState.Idle;
        _lastErrorMessage = null;
        _lastCancelErrorMessage = null;
    }

    private string GenerateValidatedKey()
    {
        var key = _keyGenerator();
        if (IdempotencyKeyRules.Validate(key, out var message) != IdempotencyKeyValidationStatus.Valid)
        {
            throw new InvalidOperationException($"Generated idempotency key is invalid: {message}");
        }

        return key;
    }

    private TimeSpan GetPollingElapsed()
    {
        if (!_pollingStartTimestamp.HasValue)
        {
            return TimeSpan.Zero;
        }

        var elapsed = _timeProvider.GetElapsedTime(_pollingStartTimestamp.Value);
        return elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(JobSubmissionControlState));
        }
    }

    private void EnsurePhase(SubmissionPhase expected, string operationName)
    {
        if (_submissionPhase != expected)
        {
            throw new InvalidOperationException(
                $"Operation '{operationName}' requires phase '{expected}', but current phase is '{_submissionPhase}'.");
        }
    }

    private void EnsureMatchingActiveJob(Guid jobId)
    {
        if (_activeJobId != jobId)
        {
            throw new InvalidOperationException(
                $"Snapshot job identifier '{jobId}' does not match active job '{_activeJobId}'.");
        }
    }

    private JobSubmissionControlSnapshot Commit()
    {
        _current = BuildSnapshot();
        StateChanged?.Invoke(_current);
        return _current;
    }

    private JobSubmissionControlSnapshot BuildSnapshot()
    {
        return new JobSubmissionControlSnapshot(
            _submissionPhase,
            _currentIdempotencyKey,
            IsEditingLocked,
            _submitAttemptCount,
            _lastSubmissionWasReplay,
            _lastSubmitStatusCode,
            _activeJobId,
            _currentJobStatus,
            _committedTerminationReason,
            _hasPendingInterruption,
            _pollingStatus,
            _pollingStopReason,
            _pollCount,
            _consecutiveTransientFailures,
            _nextPollDelay,
            GetPollingElapsed(),
            _isManualRefreshPending,
            _lastPollStatusCode,
            _cancellationState,
            _lastErrorMessage,
            _lastCancelErrorMessage,
            _disposed);
    }

    private static string GenerateDefaultIdempotencyKey()
    {
        return Guid.NewGuid().ToString("D");
    }

    private static bool IsTerminalStatus(JobStatus status)
    {
        return status is JobStatus.Succeeded or JobStatus.Failed or JobStatus.Cancelled or JobStatus.TimedOut;
    }

    private static bool IsCancellationInterruption(JobInterruption? interruption)
    {
        return interruption is not null && interruption.Kind == JobInterruptionKind.Cancellation;
    }

    private static CancellationControlState MapTerminalCancellationState(JobStatus status)
    {
        return status == JobStatus.Cancelled
            ? CancellationControlState.CompletedAsCancelled
            : CancellationControlState.CompletedWithOtherTerminalState;
    }
}
