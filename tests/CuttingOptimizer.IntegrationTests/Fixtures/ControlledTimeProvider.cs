namespace CuttingOptimizer.IntegrationTests.Fixtures;

public sealed class ControlledTimeProvider : TimeProvider
{
    public static readonly DateTimeOffset DefaultInitialUtc =
        new(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);

    private readonly Lock _gate = new();
    private DateTimeOffset _utcNow;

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

    public DateTimeOffset Advance(TimeSpan delta)
    {
        if (delta < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(delta), "Controlled clock advance delta cannot be negative.");
        }

        lock (_gate)
        {
            var nextTicks = checked(_utcNow.UtcTicks + delta.Ticks);
            _utcNow = new DateTimeOffset(nextTicks, TimeSpan.Zero);
            return _utcNow;
        }
    }

    public DateTimeOffset AdvanceTo(DateTimeOffset targetUtc)
    {
        var normalized = targetUtc.ToUniversalTime();

        lock (_gate)
        {
            if (normalized < _utcNow)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(targetUtc),
                    $"Target UTC timestamp {normalized:O} precedes current controlled clock {_utcNow:O}.");
            }

            _utcNow = normalized;
            return _utcNow;
        }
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
}
