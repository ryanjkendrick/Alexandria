namespace Alexandria.Core.Clocks;

/// <summary>A reading of the suspend-counting monotonic clock, with the boot it belongs to (T-5, T-8).</summary>
public readonly record struct MonotonicReading(BootId Boot, TimeSpan SinceBoot);

/// <summary>
/// The wall-clock and suspend-counting readings taken at a moment the site keeps: a corroboration,
/// which is an event and not a state (T-5) and from which the drift alert of T-8 measures, or the
/// time accepted when a boot began, from which the guard measures.
/// </summary>
public sealed record Corroboration(DateTimeOffset WallClock, MonotonicReading Monotonic);

/// <summary>The clocks as the guard reads them now.</summary>
public sealed record ClockNow(DateTimeOffset WallClock, MonotonicReading Monotonic);

/// <summary>
/// What a site stores beside its clock for the guard (<c>SiteCounter</c>): the last HLC with the
/// monotonic reading at which it was stamped or last moved, and the time accepted when the current
/// boot began (a first start, an acceptance after a reboot, an adoption) with its readings. A
/// corroboration by an exchange later in the boot does not move the accepted time; it serves T-8.
/// </summary>
public sealed record ClockEvidence(Hlc? LastHlc, MonotonicReading? LastHlcAt, Corroboration? AcceptedWhenBootBegan);

/// <summary>How a time came to be accepted with corroboration (T-5).</summary>
public enum CorroborationSource
{
    /// <summary>The site starts for the first time: no HLC was ever stamped or observed.</summary>
    FirstStart,

    /// <summary>After a reboot, the wall clock is no further ahead of the last HLC than the skew bound.</summary>
    WithinBound,

    /// <summary>After a reboot, the operating system reports its clock synchronised.</summary>
    OperatingSystem,

    /// <summary>After a reboot, the peer's clock, carried by an exchange or a call, agrees within the bound.</summary>
    PeerClock,

    /// <summary>After a reboot, the site has no peer and accepts the time with an audit event.</summary>
    NoPeer,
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
/// The guard's judgement: refused, accepted on the evidence of this boot, or accepted at the start of
/// a boot, whose readings the site keeps.
/// </summary>
public sealed record ClockVerdict
{
    private ClockVerdict(ClockRefusal? refusal, CorroborationSource? corroborated)
    {
        Refusal = refusal;
        Corroborated = corroborated;
    }

    public ClockRefusal? Refusal { get; }

    /// <summary>Set when the judgement accepts the time a boot begins with: the site keeps the readings taken now.</summary>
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
    /// Judges a write now. Within one boot the guard measures from the last HLC, or from the time
    /// accepted when the boot began, each plus the suspend-counting time elapsed since, whichever puts
    /// the wall clock less far ahead; a wall clock more than the bound ahead is refused as a jump,
    /// exactly the bound being accepted. With no evidence of this boot (after a reboot, or a restored
    /// or seeded instance), a wall clock no further ahead of the last HLC than the bound is accepted;
    /// beyond it the operating system's flag is looked at, then the peer's clock where an exchange or
    /// call carried it, a site with no peer accepts with an audit event, and otherwise the time awaits
    /// corroboration. A backward jump is never refused. The flag and the peer's clock are read only
    /// while a time awaits corroboration. How far ahead the wall clock is, is measured in ticks from
    /// the untruncated wall clock and then truncated to whole milliseconds, the unit of an HLC, so the
    /// sub-millisecond part an HLC drops never makes a jump of exactly the bound a refusal.
    /// </summary>
    public static ClockVerdict Judge(
        ClockEvidence evidence,
        ClockNow now,
        TimeSpan skewBound,
        Func<bool> operatingSystemSynchronised,
        bool hasPeer,
        Func<bool>? peerClockAgrees = null)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(operatingSystemSynchronised);

        TimeSpan? ahead = null;
        if (evidence.LastHlc is { } last && evidence.LastHlcAt is { } stamped && stamped.Boot == now.Monotonic.Boot)
        {
            ahead = AheadOf(now.WallClock, last) - (now.Monotonic.SinceBoot - stamped.SinceBoot);
        }

        if (evidence.AcceptedWhenBootBegan is { } accepted && accepted.Monotonic.Boot == now.Monotonic.Boot)
        {
            var fromAccepted = now.WallClock - accepted.WallClock - (now.Monotonic.SinceBoot - accepted.Monotonic.SinceBoot);
            ahead = ahead is { } fromHlc && fromHlc < fromAccepted ? fromHlc : fromAccepted;
        }

        if (ahead is { } measured)
        {
            return WholeMilliseconds(measured) > skewBound ? ClockVerdict.Refuse(ClockRefusal.Jumped) : ClockVerdict.Accepted;
        }

        // No HLC was ever stamped or observed: the site starts for the first time.
        if (evidence.LastHlc is not { } lastHlc)
        {
            return ClockVerdict.Corroborate(CorroborationSource.FirstStart);
        }

        // The elapsed-time evidence is gone: judged as after a reboot.
        if (WholeMilliseconds(AheadOf(now.WallClock, lastHlc)) <= skewBound)
        {
            return ClockVerdict.Corroborate(CorroborationSource.WithinBound);
        }

        if (operatingSystemSynchronised())
        {
            return ClockVerdict.Corroborate(CorroborationSource.OperatingSystem);
        }

        if (peerClockAgrees?.Invoke() == true)
        {
            return ClockVerdict.Corroborate(CorroborationSource.PeerClock);
        }

        return hasPeer
            ? ClockVerdict.Refuse(ClockRefusal.Uncorroborated)
            : ClockVerdict.Corroborate(CorroborationSource.NoPeer);
    }

    /// <summary>
    /// Whether the peer's wall clock, carried by an exchange or a call, agrees with this site's within
    /// the bound, the bound included (T-5). <paramref name="ownWallClock"/> is this site's wall clock
    /// when the peer's arrived.
    /// </summary>
    public static bool PeerClockAgrees(DateTimeOffset ownWallClock, DateTimeOffset peerWallClock, TimeSpan skewBound) =>
        (ownWallClock - peerWallClock).Duration() <= skewBound;

    /// <summary>How far the wall clock is ahead of an HLC's physical component, in ticks.</summary>
    private static TimeSpan AheadOf(DateTimeOffset wallClock, Hlc hlc) =>
        TimeSpan.FromTicks(wallClock.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks - (hlc.PhysicalMilliseconds * TimeSpan.TicksPerMillisecond));

    /// <summary>A duration truncated towards negative infinity to whole milliseconds.</summary>
    private static TimeSpan WholeMilliseconds(TimeSpan duration)
    {
        var milliseconds = Math.DivRem(duration.Ticks, TimeSpan.TicksPerMillisecond, out var remainder);
        return TimeSpan.FromTicks((remainder < 0 ? milliseconds - 1 : milliseconds) * TimeSpan.TicksPerMillisecond);
    }
}
