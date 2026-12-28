namespace CuttingOptimizer.IntegrationTests.Fixtures;

public sealed class ControlledTimeProvider : TimeProvider
{
    public static readonly DateTimeOffset DefaultInitialUtc =
        new(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);

    // Used when the caller suppressed flow, so callbacks do not see the advancing caller's context.
    private static readonly ExecutionContext EmptyExecutionContext = CaptureEmptyExecutionContext();

    private readonly Lock _gate = new();
    private DateTimeOffset _utcNow;
    private readonly List<ControlledTimer> _timers = [];
    private long _nextSequence;
    // Serializes Advance/AdvanceTo/Reset across threads while staying re-entrant on the same thread.
    // Zero-due CreateTimer/Change intentionally bypass _advanceLock so callbacks waiting on another
    // thread's zero-due timer do not deadlock. Callbacks must not block waiting for another thread's
    // Advance, AdvanceTo, or Reset.
    private readonly object _advanceLock = new();
    private long _resetEpoch;

    public ControlledTimeProvider()
        : this(DefaultInitialUtc)
    {
    }

    public ControlledTimeProvider(DateTimeOffset initialUtc)
    {
        _utcNow = initialUtc.ToUniversalTime();
    }

    public override TimeZoneInfo LocalTimeZone
    {
        get { return TimeZoneInfo.Utc; }
    }

    public override long TimestampFrequency
    {
        get { return TimeSpan.TicksPerSecond; }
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
        ArgumentNullException.ThrowIfNull(callback);
        ValidateDuration(dueTime, nameof(dueTime));
        ValidateDuration(period, nameof(period));

        ControlledTimer timer;
        long? flushTargetTicks = null;
        long flushResetEpoch = 0;
        long triggerScheduleVersion = 0;

        lock (_gate)
        {
            timer = new ControlledTimer(this, callback, state, ++_nextSequence);
            ScheduleTimer(timer, dueTime, period);
            _timers.Add(timer);

            if (dueTime == TimeSpan.Zero)
            {
                flushTargetTicks = _utcNow.UtcTicks;
                flushResetEpoch = _resetEpoch;
                triggerScheduleVersion = timer.ScheduleVersion;
            }
        }

        if (flushTargetTicks is long targetTicks)
        {
            FlushDueTimers(targetTicks, flushResetEpoch, timer, triggerScheduleVersion);
        }

        return timer;
    }

    public DateTimeOffset Advance(TimeSpan delta)
    {
        if (delta < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(delta), "Controlled clock advance delta cannot be negative.");
        }

        lock (_advanceLock)
        {
            long targetTicks;

            lock (_gate)
            {
                targetTicks = checked(_utcNow.UtcTicks + delta.Ticks);
            }

            return AdvanceToTarget(targetTicks);
        }
    }

    public DateTimeOffset AdvanceTo(DateTimeOffset targetUtc)
    {
        var normalized = targetUtc.ToUniversalTime();

        lock (_advanceLock)
        {
            long targetTicks;

            lock (_gate)
            {
                if (normalized < _utcNow)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(targetUtc),
                        $"Target UTC timestamp {normalized:O} precedes current controlled clock {_utcNow:O}.");
                }

                targetTicks = normalized.UtcTicks;
            }

            return AdvanceToTarget(targetTicks);
        }
    }

    public DateTimeOffset Reset(DateTimeOffset utcNow)
    {
        var normalized = utcNow.ToUniversalTime();

        lock (_advanceLock)
        {
            lock (_gate)
            {
                _utcNow = normalized;
                _resetEpoch++;
                return _utcNow;
            }
        }
    }

    private static ExecutionContext CaptureEmptyExecutionContext()
    {
        ExecutionContext? context = null;
        var thread = new Thread(() =>
        {
            context = ExecutionContext.Capture();
        });
        thread.UnsafeStart();
        thread.Join();

        return context ?? throw new InvalidOperationException("Could not capture an empty execution context.");
    }

    private static void ValidateDuration(TimeSpan value, string paramName)
    {
        if (value < TimeSpan.Zero && value != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(
                paramName,
                value,
                "Timer duration must be non-negative or Timeout.InfiniteTimeSpan.");
        }
    }

    private static long SaturatingAddTicks(long baseTicks, long deltaTicks)
    {
        var maxTicks = DateTimeOffset.MaxValue.UtcTicks;
        if (deltaTicks >= maxTicks - baseTicks)
        {
            return maxTicks;
        }

        return baseTicks + deltaTicks;
    }

    private static long? NextPeriodicDueTicks(long firedTicks, long? periodTicks)
    {
        if (periodTicks is not long period)
        {
            return null;
        }

        // At the maximum time the next due tick cannot increase, so the timer would stay due forever.
        var nextTicks = SaturatingAddTicks(firedTicks, period);
        return nextTicks > firedTicks ? nextTicks : null;
    }

    private DateTimeOffset AdvanceToTarget(long targetTicks)
    {
        long startResetEpoch;

        lock (_gate)
        {
            startResetEpoch = _resetEpoch;
        }

        while (true)
        {
            ControlledTimer? dueTimer;

            lock (_gate)
            {
                if (_resetEpoch != startResetEpoch)
                {
                    return _utcNow;
                }

                if (!TryDequeueNextDueTimerLocked(targetTicks, out dueTimer, out var fireTicks))
                {
                    if (targetTicks > _utcNow.UtcTicks)
                    {
                        _utcNow = new DateTimeOffset(targetTicks, TimeSpan.Zero);
                    }

                    return _utcNow;
                }

                if (fireTicks > _utcNow.UtcTicks)
                {
                    _utcNow = new DateTimeOffset(fireTicks, TimeSpan.Zero);
                }
            }

            dueTimer!.InvokeCallback();
        }
    }

    private void ScheduleTimer(ControlledTimer timer, TimeSpan dueTime, TimeSpan period)
    {
        timer.ScheduleVersion++;

        if (dueTime == Timeout.InfiniteTimeSpan)
        {
            timer.DueTicks = null;
        }
        else
        {
            timer.DueTicks = SaturatingAddTicks(_utcNow.UtcTicks, dueTime.Ticks);
        }

        if (period == Timeout.InfiniteTimeSpan || period == TimeSpan.Zero)
        {
            timer.PeriodTicks = null;
        }
        else
        {
            timer.PeriodTicks = period.Ticks;
        }
    }

    private void RemoveTimer(ControlledTimer timer)
    {
        lock (_gate)
        {
            if (timer.Disposed)
            {
                return;
            }

            timer.Disposed = true;
            timer.DueTicks = null;
            timer.PeriodTicks = null;
            _timers.Remove(timer);
        }
    }

    private void FlushDueTimers(
        long maxTicks,
        long startResetEpoch,
        ControlledTimer triggerTimer,
        long triggerScheduleVersion)
    {
        ControlledTimer? dueTimer;

        while (true)
        {
            lock (_gate)
            {
                if (_resetEpoch != startResetEpoch)
                {
                    if (triggerTimer.Disposed
                        || triggerTimer.ScheduleVersion != triggerScheduleVersion)
                    {
                        return;
                    }

                    // Reset stopped the flush before this zero-due timer was reached; fire it once now
                    // unless a callback already ran, changed, or disposed it.
                    triggerTimer.DueTicks = NextPeriodicDueTicks(_utcNow.UtcTicks, triggerTimer.PeriodTicks);
                    break;
                }

                if (!TryDequeueNextDueTimerLocked(maxTicks, out dueTimer, out _))
                {
                    return;
                }
            }

            dueTimer!.InvokeCallback();
        }

        triggerTimer.InvokeCallback();
    }

    private bool TryDequeueNextDueTimerLocked(
        long maxTicks,
        out ControlledTimer? nextTimer,
        out long fireTicks)
    {
        nextTimer = null;
        for (var i = 0; i < _timers.Count; i++)
        {
            var candidate = _timers[i];
            if (candidate.DueTicks is not long candidateDue || candidateDue > maxTicks)
            {
                continue;
            }

            if (nextTimer is null
                || candidateDue < nextTimer.DueTicks
                || (candidateDue == nextTimer.DueTicks && candidate.Sequence < nextTimer.Sequence))
            {
                nextTimer = candidate;
            }
        }

        if (nextTimer is null)
        {
            fireTicks = 0;
            return false;
        }

        fireTicks = nextTimer.DueTicks!.Value;
        nextTimer.ScheduleVersion++;

        // Reschedule before releasing _gate so re-entrant Change/Dispose inside the callback wins.
        nextTimer.DueTicks = NextPeriodicDueTicks(fireTicks, nextTimer.PeriodTicks);

        return true;
    }

    private sealed class ControlledTimer : ITimer
    {
        private readonly ControlledTimeProvider _provider;
        private readonly TimerCallback _callback;
        private readonly object? _state;
        private readonly ExecutionContext _executionContext;

        public ControlledTimer(
            ControlledTimeProvider provider,
            TimerCallback callback,
            object? state,
            long sequence)
        {
            _provider = provider;
            _callback = callback;
            _state = state;
            _executionContext = ExecutionContext.Capture() ?? EmptyExecutionContext;
            Sequence = sequence;
        }

        public long Sequence { get; }

        public long? DueTicks { get; set; }

        public long? PeriodTicks { get; set; }

        // Incremented whenever the timer is scheduled or fired.
        public long ScheduleVersion { get; set; }

        public bool Disposed { get; set; }

        public void InvokeCallback()
        {
            ExecutionContext.Run(
                _executionContext,
                _ =>
                {
                    _callback(_state);
                },
                state: null);
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            ValidateDuration(dueTime, nameof(dueTime));
            ValidateDuration(period, nameof(period));

            long? flushTargetTicks = null;
            long flushResetEpoch = 0;
            long triggerScheduleVersion = 0;

            lock (_provider._gate)
            {
                if (Disposed)
                {
                    return false;
                }

                _provider.ScheduleTimer(this, dueTime, period);

                if (dueTime == TimeSpan.Zero)
                {
                    flushTargetTicks = _provider._utcNow.UtcTicks;
                    flushResetEpoch = _provider._resetEpoch;
                    triggerScheduleVersion = ScheduleVersion;
                }
            }

            if (flushTargetTicks is long targetTicks)
            {
                _provider.FlushDueTimers(targetTicks, flushResetEpoch, this, triggerScheduleVersion);
            }

            return true;
        }

        public void Dispose()
        {
            _provider.RemoveTimer(this);
        }

        public ValueTask DisposeAsync()
        {
            _provider.RemoveTimer(this);
            return ValueTask.CompletedTask;
        }
    }
}
