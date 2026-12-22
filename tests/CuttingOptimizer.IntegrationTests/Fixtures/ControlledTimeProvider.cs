namespace CuttingOptimizer.IntegrationTests.Fixtures;

public sealed class ControlledTimeProvider : TimeProvider
{
    public static readonly DateTimeOffset DefaultInitialUtc =
        new(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);

    private readonly Lock _gate = new();
    private DateTimeOffset _utcNow;
    private readonly List<ControlledTimer> _timers = [];
    private long _nextSequence;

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

        lock (_gate)
        {
            timer = new ControlledTimer(this, callback, state, ++_nextSequence);
            ScheduleTimer(timer, dueTime, period);
            _timers.Add(timer);

            if (dueTime == TimeSpan.Zero)
            {
                flushTargetTicks = _utcNow.UtcTicks;
            }
        }

        if (flushTargetTicks is long targetTicks)
        {
            AdvanceToTarget(targetTicks);
        }

        return timer;
    }

    public DateTimeOffset Advance(TimeSpan delta)
    {
        if (delta < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(delta), "Controlled clock advance delta cannot be negative.");
        }

        long targetTicks;

        lock (_gate)
        {
            targetTicks = checked(_utcNow.UtcTicks + delta.Ticks);
        }

        return AdvanceToTarget(targetTicks);
    }

    public DateTimeOffset AdvanceTo(DateTimeOffset targetUtc)
    {
        var normalized = targetUtc.ToUniversalTime();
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

    public DateTimeOffset Reset(DateTimeOffset utcNow)
    {
        var normalized = utcNow.ToUniversalTime();

        lock (_gate)
        {
            _utcNow = normalized;
            return _utcNow;
        }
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

    private DateTimeOffset AdvanceToTarget(long targetTicks)
    {
        while (true)
        {
            TimerCallback? callback = null;
            object? state = null;

            lock (_gate)
            {
                ControlledTimer? nextTimer = null;
                for (var i = 0; i < _timers.Count; i++)
                {
                    var candidate = _timers[i];
                    if (candidate.DueTicks is not long candidateDue || candidateDue > targetTicks)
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
                    if (targetTicks > _utcNow.UtcTicks)
                    {
                        _utcNow = new DateTimeOffset(targetTicks, TimeSpan.Zero);
                    }

                    return _utcNow;
                }

                var fireTicks = nextTimer.DueTicks!.Value;
                if (fireTicks > _utcNow.UtcTicks)
                {
                    _utcNow = new DateTimeOffset(fireTicks, TimeSpan.Zero);
                }

                // Reschedule before releasing _gate so re-entrant Change/Dispose inside the callback wins.
                if (nextTimer.PeriodTicks is long periodTicks)
                {
                    nextTimer.DueTicks = SaturatingAddTicks(fireTicks, periodTicks);
                }
                else
                {
                    nextTimer.DueTicks = null;
                }

                callback = nextTimer.Callback;
                state = nextTimer.State;
            }

            callback(state);
        }
    }

    private void ScheduleTimer(ControlledTimer timer, TimeSpan dueTime, TimeSpan period)
    {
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

    private sealed class ControlledTimer : ITimer
    {
        private readonly ControlledTimeProvider _provider;

        public ControlledTimer(
            ControlledTimeProvider provider,
            TimerCallback callback,
            object? state,
            long sequence)
        {
            _provider = provider;
            Callback = callback;
            State = state;
            Sequence = sequence;
        }

        public TimerCallback Callback { get; }

        public object? State { get; }

        public long Sequence { get; }

        public long? DueTicks { get; set; }

        public long? PeriodTicks { get; set; }

        public bool Disposed { get; set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            ValidateDuration(dueTime, nameof(dueTime));
            ValidateDuration(period, nameof(period));

            long? flushTargetTicks = null;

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
                }
            }

            if (flushTargetTicks is long targetTicks)
            {
                _provider.AdvanceToTarget(targetTicks);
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
