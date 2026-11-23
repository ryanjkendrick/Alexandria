using Alexandria.Core;
using Alexandria.Core.Clocks;

namespace Alexandria.Replication.Sites;

/// <summary>
/// What one instance of a site is given by its composition root: who it is, the injected sources of
/// its machine (principle 10), and the configured bounds the rules name.
/// </summary>
public sealed record SiteEnvironment(
    SiteId Site,
    string Name,
    TimeProvider WallClock,
    IMonotonicClock Monotonic,
    IClockSynchronisation Synchronisation,
    IIdentifierSource Identifiers,
    IRandomSource Random)
{
    /// <summary>T-4, T-5, T-8 (60 seconds by default).</summary>
    public TimeSpan SkewBound { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>The iterations of PBKDF2 with SHA-256 a local password is hashed with.</summary>
    public int PasswordIterations { get; init; } = 600_000;

    /// <summary>The clocks as the guard reads them now.</summary>
    public ClockNow Now() => new(WallClock.GetUtcNow(), new MonotonicReading(Monotonic.CurrentBoot, Monotonic.SinceBootIncludingSuspend));

    public EntityId NewId() => new(Identifiers.NewVersion7());

    public ChangeId NewChangeId() => new(Identifiers.NewVersion7());
}
