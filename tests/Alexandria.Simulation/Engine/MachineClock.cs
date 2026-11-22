namespace Alexandria.Simulation.Engine;

/// <summary>
/// The clocks of the machine one instance runs on: the wall clock, the boot, the two monotonic
/// readings of that boot and the operating system's synchronised flag. They move only when the
/// engine performs a clock step; nothing reads the real time. Running time (K-2) is the product's:
/// it advances it from the awake reading while its service runs.
/// </summary>
internal sealed class MachineClock : IMonotonicClock, IClockSynchronisation
{
    private readonly Lock _gate = new();
    private DateTimeOffset _wall;
    private BootId _boot;
    private TimeSpan _sinceBootIncludingSuspend;
    private TimeSpan _sinceBootAwake;
    private bool _synchronised;

    public MachineClock(DateTimeOffset wall, BootId boot, bool synchronised)
    {
        _wall = wall;
        _boot = boot;
        _synchronised = synchronised;
        WallClock = new WallClockProvider(this);
    }

    /// <summary>The wall clock as the product reads it.</summary>
    public TimeProvider WallClock { get; }

    public DateTimeOffset Wall
    {
        get
        {
            lock (_gate)
            {
                return _wall;
            }
        }
    }

    public BootId CurrentBoot
    {
        get
        {
            lock (_gate)
            {
                return _boot;
            }
        }
    }

    public TimeSpan SinceBootIncludingSuspend
    {
        get
        {
            lock (_gate)
            {
                return _sinceBootIncludingSuspend;
            }
        }
    }

    public TimeSpan SinceBootAwake
    {
        get
        {
            lock (_gate)
            {
                return _sinceBootAwake;
            }
        }
    }

    public bool IsSynchronised
    {
        get
        {
            lock (_gate)
            {
                return _synchronised;
            }
        }
    }

    /// <summary>Time passes awake: the wall clock and both readings.</summary>
    public void Elapse(TimeSpan duration)
    {
        RequireNotNegative(duration);
        lock (_gate)
        {
            _wall += duration;
            _sinceBootIncludingSuspend += duration;
            _sinceBootAwake += duration;
        }
    }

    /// <summary>The machine is suspended: the wall clock and the suspend-counting reading.</summary>
    public void Suspend(TimeSpan duration)
    {
        RequireNotNegative(duration);
        lock (_gate)
        {
            _wall += duration;
            _sinceBootIncludingSuspend += duration;
        }
    }

    public void JumpWall(TimeSpan offset)
    {
        lock (_gate)
        {
            _wall += offset;
        }
    }

    public void SetWall(DateTimeOffset value)
    {
        lock (_gate)
        {
            _wall = value;
        }
    }

    /// <summary>A new boot: the wall clock moves by <paramref name="wallMove"/> and the readings start at zero.</summary>
    public void Reboot(TimeSpan wallMove, BootId boot, bool synchronised)
    {
        lock (_gate)
        {
            _wall += wallMove;
            _boot = boot;
            _sinceBootIncludingSuspend = TimeSpan.Zero;
            _sinceBootAwake = TimeSpan.Zero;
            _synchronised = synchronised;
        }
    }

    public void SetSynchronised(bool synchronised)
    {
        lock (_gate)
        {
            _synchronised = synchronised;
        }
    }

    public override string ToString()
    {
        lock (_gate)
        {
            return string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"wall {_wall:O}, boot {_boot}, {_sinceBootIncludingSuspend.Ticks}/{_sinceBootAwake.Ticks} ticks, synchronised {_synchronised}");
        }
    }

    internal static void RequireNotNegative(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(duration), duration, "A duration of time passing is never negative.");
        }
    }

    /// <summary>
    /// The wall clock as a <see cref="TimeProvider"/>. Its timestamps are the awake reading, so that
    /// nothing derived from it reads the real time, and it creates no timers: nothing happens on its
    /// own in the simulation.
    /// </summary>
    private sealed class WallClockProvider(MachineClock clock) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => clock.Wall;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => clock.SinceBootAwake.Ticks;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            throw new NotSupportedException("Nothing happens on its own in the simulation: a test runs jobs and pulls itself.");
    }
}
