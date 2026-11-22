namespace Alexandria.Core.Clocks;

/// <summary>A reading of the suspend-counting monotonic clock, with the boot it belongs to (T-5, T-8).</summary>
public readonly record struct MonotonicReading(BootId Boot, TimeSpan SinceBoot);

/// <summary>
/// The readings taken at a corroboration, which is an event and not a state (T-5): the wall clock
/// and the suspend-counting monotonic clock at that moment. The drift alert of T-8 measures from
/// them, and after a reboot whose time is accepted the guard measures from them.
/// </summary>
public sealed record Corroboration(DateTimeOffset WallClock, MonotonicReading Monotonic);

/// <summary>The clocks as the guard reads them now.</summary>
public sealed record ClockNow(DateTimeOffset WallClock, MonotonicReading Monotonic);

/// <summary>
/// What a site stores beside its clock for the guard: the last HLC, the monotonic reading at which
/// it was stamped or last moved, and the readings of the last corroboration (<c>SiteCounter</c>).
/// </summary>
public sealed record ClockEvidence(Hlc? LastHlc, MonotonicReading? LastHlcAt, Corroboration? LastCorroboration);

/// <summary>How a time came to be corroborated (T-5).</summary>
public enum CorroborationSource
{
    /// <summary>The site starts for the first time: no HLC was ever stamped or observed.</summary>
    FirstStart,

    /// <summary>After a reboot, the wall clock is no further ahead of the last HLC than the skew bound.</summary>
    WithinBound,

    /// <summary>After a reboot, the operating system reports its clock synchronised.</summary>
    OperatingSystem,

    /// <summary>After a reboot, the site has no peer and accepts the time with an audit event.</summary>
    NoPeer,

    /// <summary>An exchange showed the peer's clock agreeing within the bound.</summary>
    PeerClock,
}

/// <summary>Why the guard refuses a write (T-5).</summary>
public enum ClockRefusal
{
    /// <summary>The wall clock is ahead of the last HLC plus the time elapsed since by more than the bound.</summary>
    Jumped,

    /// <summary>After a reboot, the time is beyond the bound and nothing has corroborated it.</summary>
    Uncorroborated,

    /// <summary>A stamp now would overflow the logical counter.</summary>
    LogicalCounterExhausted,
}

/// <summary>
/// The guard's judgement: refused, accepted on the evidence of this boot, or accepted by a
/// corroboration whose readings the site keeps.
/// </summary>
public sealed record ClockVerdict
{
    private ClockVerdict(ClockRefusal? refusal, CorroborationSource? corroborated)
    {
        Refusal = refusal;
        Corroborated = corroborated;
    }

    public ClockRefusal? Refusal { get; }

    /// <summary>Set when the judgement is a corroboration: the site keeps the readings taken now.</summary>
    public CorroborationSource? Corroborated { get; }

    public bool IsRefused => Refusal is not null;

    public static ClockVerdict Accepted { get; } = new(null, null);

    public static ClockVerdict Refuse(ClockRefusal refusal) => new(refusal, null);

    public static ClockVerdict Corroborate(CorroborationSource source) => new(null, source);

    public override string ToString() =>
        Refusal is { } r ? $"refused ({r})" : Corroborated is { } c ? $"corroborated ({c})" : "accepted";
}

/// <summary>
/// The clock-jump guard of T-5, as a function of the injected clocks and the stored evidence only.
/// It is judged at each write and is not latched.
/// </summary>
public static class ClockGuard
{
    /// <summary>
    /// Judges a write now. Within one boot the reference is the last HLC plus the time elapsed since
    /// on the suspend-counting clock, and the readings of a corroboration in this boot plus the time
    /// elapsed since that (after a reboot whose time was accepted the guard measures from the
    /// accepted time); the most lenient reference is used, and a wall clock more than the bound
    /// ahead of it is refused as a jump, exactly the bound being accepted. With no evidence of this
    /// boot (after a reboot, or a restored or seeded instance), a wall clock no further ahead of the
    /// last HLC than the bound is accepted; beyond it the operating system's flag is looked at, a
    /// site with no peer accepts with an audit event, and otherwise the time awaits corroboration.
    /// A backward jump is never refused. <paramref name="operatingSystemSynchronised"/> is read only
    /// while a time awaits corroboration.
    /// </summary>
    public static ClockVerdict Judge(
        ClockEvidence evidence,
        ClockNow now,
        TimeSpan skewBound,
        Func<bool> operatingSystemSynchronised,
        bool hasPeer)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(operatingSystemSynchronised);

        var nowPhysical = HlcClock.PhysicalOf(now.WallClock);
        TimeSpan? ahead = null;
        if (evidence.LastHlc is { } last && evidence.LastHlcAt is { } stamped && stamped.Boot == now.Monotonic.Boot)
        {
            var elapsed = now.Monotonic.SinceBoot - stamped.SinceBoot;
            ahead = TimeSpan.FromMilliseconds(nowPhysical - last.PhysicalMilliseconds) - elapsed;
        }

        if (evidence.LastCorroboration is { } corroboration && corroboration.Monotonic.Boot == now.Monotonic.Boot)
        {
            var elapsed = now.Monotonic.SinceBoot - corroboration.Monotonic.SinceBoot;
            var fromCorroboration = now.WallClock - corroboration.WallClock - elapsed;
            ahead = ahead is { } fromHlc && fromHlc < fromCorroboration ? fromHlc : fromCorroboration;
        }

        if (ahead is { } measured)
        {
            return measured > skewBound ? ClockVerdict.Refuse(ClockRefusal.Jumped) : ClockVerdict.Accepted;
        }

        // No HLC was ever stamped or observed: the site starts for the first time.
        if (evidence.LastHlc is not { } lastHlc)
        {
            return ClockVerdict.Corroborate(CorroborationSource.FirstStart);
        }

        // The elapsed-time evidence is gone: judged as after a reboot.
        if (TimeSpan.FromMilliseconds(nowPhysical - lastHlc.PhysicalMilliseconds) <= skewBound)
        {
            return ClockVerdict.Corroborate(CorroborationSource.WithinBound);
        }

        if (operatingSystemSynchronised())
        {
            return ClockVerdict.Corroborate(CorroborationSource.OperatingSystem);
        }

        return hasPeer
            ? ClockVerdict.Refuse(ClockRefusal.Uncorroborated)
            : ClockVerdict.Corroborate(CorroborationSource.NoPeer);
    }

    /// <summary>
    /// Whether the peer's wall clock, carried by an exchange, agrees with this site's within the
    /// bound, the bound included (T-5). An agreeing peer's clock is a corroboration; the exchange of
    /// package P0-9 supplies it.
    /// </summary>
    public static bool PeerClockAgrees(DateTimeOffset ownWallClock, DateTimeOffset peerWallClock, TimeSpan skewBound) =>
        (ownWallClock - peerWallClock).Duration() <= skewBound;
}
