namespace Alexandria.Core;

// Principle 10: production code takes time, identifiers and chance only from what it is given.
//
// - Wall clock: System.TimeProvider (GetUtcNow), from the base class library. It is the clock
//   that T-4, T-5 and T-8 compare with HLCs and that K-2 measures wall-clock ages on.
// - Monotonic clocks: IMonotonicClock below, not TimeProvider, whose timestamp is a Stopwatch
//   reading that on Linux stops during suspend and carries no boot identity. It gives two
//   readings of the current boot:
//   - including suspend, for T-5 and T-8: the wall clock rightly moves while a machine is
//     suspended, so the evidence that a jump is genuine must move with it;
//   - excluding suspend (awake time), from which the persisted running-time counter of K-2
//     advances while the service runs. Running time counts neither time switched off nor time
//     suspended (ruling Q6): a resumed virtual machine takes its suspended time from what is in
//     the end a wall clock, which K-2's second clock must not read.
//   The boot identifier tells a service restart (same boot, evidence kept) from a reboot.
// - Operating-system synchronisation, read when T-5 corroborates a time: IClockSynchronisation.
//   Corroboration is an event (after a reboot, and at first start), not a standing state.
// - Identifiers (N-1, change ids): IIdentifierSource. Derived identifiers (N-2) are not drawn
//   from a source; they are formed by DerivedIdentifier from the row's inputs.
// - Random numbers (incarnations, I-1): IRandomSource.

/// <summary>The monotonic clocks of the current boot (T-5, T-8, K-2), read together with the boot.</summary>
public interface IMonotonicClock
{
    /// <summary>The current boot. A different value from the one stored beside the last HLC means a reboot.</summary>
    BootId CurrentBoot { get; }

    /// <summary>Time since the current boot, including time suspended. Never decreases within a boot.</summary>
    TimeSpan SinceBootIncludingSuspend { get; }

    /// <summary>Time since the current boot while awake, excluding time suspended. Never decreases within a boot.</summary>
    TimeSpan SinceBootAwake { get; }
}

/// <summary>Whether the operating system reports its wall clock synchronised, read when T-5 corroborates a time.</summary>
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
