using Alexandria.Core.Clocks;

namespace Alexandria.Core.Storage;

// Site-local rows (data model, "Replicated versus site-local tables"): never in a seed, never
// replicated, and two sites are not expected to agree on them.

/// <summary>
/// <c>SiteCounter</c>: the single row from which a transaction takes its sequences and its HLC
/// under one exclusion (T-1, T-2), with the elapsed-time evidence of the clock guard (T-5): the last
/// HLC with its monotonic reading, and the time accepted when the current boot began; the readings
/// of the last corroboration (T-5, T-8); and the running-time counter (K-2).
/// <see cref="Incarnation"/> is null between loading a seed or a backup and adopting a new
/// incarnation, when nothing may be written (I-9).
/// </summary>
public sealed record SiteCounter
{
    public required SiteId Site { get; init; }

    /// <summary>The incarnation this instance stamps with; null while it has none adopted (I-9).</summary>
    public IncarnationId? Incarnation { get; init; }

    /// <summary>The sequence the next change of the current incarnation takes; 1 for the first (I-1).</summary>
    public required Sequence NextSequence { get; init; }

    /// <summary>The site's HLC: the last it stamped or observed (T-3).</summary>
    public Hlc? LastHlc { get; init; }

    /// <summary>The boot during which <see cref="LastHlc"/> was stamped or moved.</summary>
    public BootId? LastHlcBoot { get; init; }

    /// <summary>The suspend-counting monotonic reading at that moment.</summary>
    public TimeSpan? LastHlcBootClock { get; init; }

    /// <summary>The wall clock at the last corroboration.</summary>
    public DateTimeOffset? CorroboratedWallClock { get; init; }

    /// <summary>The boot of the last corroboration, without which its monotonic reading means nothing.</summary>
    public BootId? CorroboratedBoot { get; init; }

    /// <summary>The suspend-counting monotonic reading at the last corroboration.</summary>
    public TimeSpan? CorroboratedBootClock { get; init; }

    /// <summary>
    /// The wall clock accepted when the current boot began: at a first start, at an acceptance
    /// after a reboot, or at an adoption. The guard measures from it within that boot (T-5); a
    /// corroboration by an exchange later in the boot does not move it.
    /// </summary>
    public DateTimeOffset? AcceptedWallClock { get; init; }

    /// <summary>The boot that time was accepted in.</summary>
    public BootId? AcceptedBoot { get; init; }

    /// <summary>The suspend-counting monotonic reading when that time was accepted.</summary>
    public TimeSpan? AcceptedBootClock { get; init; }

    /// <summary>The persisted running-time counter of K-2, as at the last write or stop.</summary>
    public required RunningTime RunTime { get; init; }

    /// <summary>The stream this instance writes, once it has adopted an incarnation.</summary>
    public OriginStream? Stream => Incarnation is { } incarnation ? new OriginStream(Site, incarnation) : null;

    /// <summary>The highest sequence the current incarnation has taken; zero for none.</summary>
    public Sequence Head => new(NextSequence.Value - 1);

    public MonotonicReading? LastHlcAt =>
        LastHlcBoot is { } boot && LastHlcBootClock is { } clock ? new MonotonicReading(boot, clock) : null;

    public Corroboration? LastCorroboration =>
        CorroboratedWallClock is { } wall && CorroboratedBoot is { } boot && CorroboratedBootClock is { } clock
            ? new Corroboration(wall, new MonotonicReading(boot, clock))
            : null;

    /// <summary>The time accepted when the current boot began, with its readings.</summary>
    public Corroboration? AcceptedWhenBootBegan =>
        AcceptedWallClock is { } wall && AcceptedBoot is { } boot && AcceptedBootClock is { } clock
            ? new Corroboration(wall, new MonotonicReading(boot, clock))
            : null;

    public ClockEvidence Evidence => new(LastHlc, LastHlcAt, AcceptedWhenBootBegan);

    /// <summary>
    /// The counter after the time a boot begins with is accepted now (T-5): it is the guard's
    /// reference for the rest of the boot, and its acceptance is a corroboration whose readings T-8
    /// measures from.
    /// </summary>
    public SiteCounter Accepted(ClockNow now)
    {
        ArgumentNullException.ThrowIfNull(now);
        return Corroborated(now) with
        {
            AcceptedWallClock = now.WallClock,
            AcceptedBoot = now.Monotonic.Boot,
            AcceptedBootClock = now.Monotonic.SinceBoot,
        };
    }

    /// <summary>
    /// The counter after a corroboration now, such as an exchange showing the peer's clock agreeing:
    /// the readings T-8 measures from are taken, and nothing else changes, the guard's reference
    /// included.
    /// </summary>
    public SiteCounter Corroborated(ClockNow now)
    {
        ArgumentNullException.ThrowIfNull(now);
        return this with
        {
            CorroboratedWallClock = now.WallClock,
            CorroboratedBoot = now.Monotonic.Boot,
            CorroboratedBootClock = now.Monotonic.SinceBoot,
        };
    }

    /// <summary>
    /// The counter after its clock observed an HLC (T-3, I-6). The clock moves only when the observed
    /// HLC is higher; the monotonic reading is then taken as the evidence beside it, unless
    /// <paramref name="now"/> is null, which leaves the evidence as it is.
    /// </summary>
    public SiteCounter Observed(Hlc observed, MonotonicReading? now)
    {
        if (LastHlc is { } last && observed <= last)
        {
            return this;
        }

        return now is { } reading
            ? this with { LastHlc = observed, LastHlcBoot = reading.Boot, LastHlcBootClock = reading.SinceBoot }
            : this with { LastHlc = observed };
    }

    /// <summary>
    /// The counter of a restored or seeded instance, which T-5 judges as after a reboot: the
    /// elapsed-time evidence, the accepted time and the corroboration readings of the database it was
    /// loaded from are set aside (T-5).
    /// </summary>
    public SiteCounter AsAfterReboot() => this with
    {
        LastHlcBoot = null,
        LastHlcBootClock = null,
        AcceptedWallClock = null,
        AcceptedBoot = null,
        AcceptedBootClock = null,
        CorroboratedWallClock = null,
        CorroboratedBoot = null,
        CorroboratedBootClock = null,
    };
}

/// <summary>What an instance is doing, as its own procedures set it.</summary>
public enum ServiceMode
{
    Open,

    /// <summary>Between loading a seed or backup and the open check (restore steps 1 to 4).</summary>
    Maintenance,

    OpenIsolated,
    OpenDegraded,
}

/// <summary>The step a restore or seed has reached (backup document, "Restore state machine").</summary>
public enum RestorePhase
{
    /// <summary>The rows are loaded; no incarnation is adopted yet (I-9).</summary>
    Loaded,

    /// <summary>A new incarnation is adopted and the high-water mark captured; the replay is next.</summary>
    Adopted,

    /// <summary>The high-water mark is not reached yet, or something below it is buffered.</summary>
    Replaying,

    Open,
}

/// <summary>
/// The instance's own state: its mode, and while a restore or seed runs, its step and the
/// high-water mark its replay drains to. One row.
/// </summary>
public sealed record SiteStateRow
{
    public required SiteId Site { get; init; }

    public required ServiceMode Mode { get; init; }

    public RestorePhase? RestorePhase { get; init; }

    public ValueMap<OriginStream, Sequence> HighWaterMark { get; init; } = ValueMap<OriginStream, Sequence>.Empty;

    /// <summary>Why the adoption that follows a load was refused, while the site stays loaded and not adopted.</summary>
    public StampRefusal? AdoptionRefusal { get; init; }
}

/// <summary><c>ReplicationPeer</c>: a site this one registered (K-4).</summary>
public sealed record ReplicationPeerRow
{
    public required SiteId Site { get; init; }

    public required bool IsEnabled { get; init; }

    public required DateTimeOffset RegisteredAt { get; init; }

    /// <summary>Set when the peer was deregistered; a deregistered site is no longer a peer (K-4).</summary>
    public DateTimeOffset? DeregisteredAt { get; init; }

    public bool IsPeer => DeregisteredAt is null;
}

/// <summary>
/// <c>ReplicationCursor</c>: per origin incarnation, current or retired, the received cursor and the
/// applied watermark (D-5, I-7), both zero for none (I-1), and the creation time of the change at
/// the applied watermark, from which lag is read (T-7).
/// </summary>
public sealed record ReplicationCursorRow
{
    public required SiteId OriginSite { get; init; }

    public required IncarnationId OriginIncarnation { get; init; }

    public required Sequence ReceivedSequence { get; init; }

    public required Sequence AppliedWatermark { get; init; }

    public DateTimeOffset? AppliedCreatedAt { get; init; }

    public OriginStream Stream => new(OriginSite, OriginIncarnation);
}
