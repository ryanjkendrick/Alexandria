namespace Alexandria.Core;

// Principle 10: production code takes time, identifiers and chance only from what it is given.
//
// - Wall clock: System.TimeProvider (GetUtcNow), from the base class library. It is the clock
//   that T-4, T-5 and T-8 compare with HLCs and that K-2 measures wall-clock ages on.
// - Running time: ISuspendCountingClock below, not TimeProvider. TimeProvider.GetTimestamp is a
//   Stopwatch reading, which on Linux stops during suspend and carries no boot identity. T-5
//   needs a clock that counts suspend and that tells a service restart (same boot, evidence kept)
//   from a reboot (evidence gone), and K-2 needs a counter the harness can hold still while the
//   wall clock moves, and that does not advance while the site is switched off. The persisted
//   running-time counter (RunningTime) is kept by production code from this clock.
// - Operating-system synchronisation, the first corroboration of T-5: IClockSynchronisation.
// - Identifiers (N-1, change ids): IIdentifierSource.
// - Random numbers (incarnations, I-1): IRandomSource.

/// <summary>
/// The suspend-counting monotonic clock of T-5 and K-2 (<c>CLOCK_BOOTTIME</c> on Linux, biased
/// interrupt time on Windows), read together with the boot it belongs to.
/// </summary>
public interface ISuspendCountingClock
{
    /// <summary>The current boot. A different value from the one stored beside the last HLC means a reboot.</summary>
    BootId CurrentBoot { get; }

    /// <summary>Time since the current boot, including time spent suspended. Never decreases within a boot.</summary>
    TimeSpan SinceBoot { get; }
}

/// <summary>Whether the operating system reports its wall clock synchronised (T-5 corroboration).</summary>
public interface IClockSynchronisation
{
    bool IsSynchronised { get; }
}

/// <summary>New identifiers for rows created by a user action (N-1) and for changes.</summary>
public interface IIdentifierSource
{
    /// <summary>A new UUID version 7.</summary>
    Guid NewVersion7();
}

/// <summary>Random bytes, the only source of chance production code may use.</summary>
public interface IRandomSource
{
    void Fill(Span<byte> destination);
}

/// <summary>
/// UUID version 7 (RFC 9562) built from injected sources only: 48 bits of Unix milliseconds from
/// the wall clock, the version and variant bits, and 74 random bits.
/// </summary>
public sealed class Version7IdentifierSource : IIdentifierSource
{
    private readonly TimeProvider _wallClock;
    private readonly IRandomSource _random;

    public Version7IdentifierSource(TimeProvider wallClock, IRandomSource random)
    {
        ArgumentNullException.ThrowIfNull(wallClock);
        ArgumentNullException.ThrowIfNull(random);
        _wallClock = wallClock;
        _random = random;
    }

    public Guid NewVersion7()
    {
        var milliseconds = _wallClock.GetUtcNow().ToUnixTimeMilliseconds();
        if (milliseconds is < 0 or > Hlc.MaxPhysicalMilliseconds)
        {
            throw new InvalidOperationException("The wall clock is outside the range a UUID v7 can hold.");
        }

        Span<byte> bytes = stackalloc byte[16];
        _random.Fill(bytes[6..]);
        for (var i = 0; i < 6; i++)
        {
            bytes[i] = (byte)(milliseconds >> (8 * (5 - i)));
        }

        bytes[6] = (byte)(0x70 | (bytes[6] & 0x0F));
        bytes[8] = (byte)(0x80 | (bytes[8] & 0x3F));
        return new Guid(bytes, bigEndian: true);
    }
}
