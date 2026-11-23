namespace Alexandria.Core.Clocks;

/// <summary>
/// The two conditions of the drift alert (T-8), each computed when asked from the clocks read now
/// and what the site stores, and never latched: each stands while its condition holds. Nothing is
/// refused on either. Both measure in whole milliseconds, the unit of an HLC, and a figure of
/// exactly the bound raises nothing.
/// </summary>
public static class Drift
{
    /// <summary>
    /// The figure of the first condition: the physical component of the site's HLC less its wall
    /// clock, negative when the wall clock is ahead; null before the site has an HLC. The dashboard
    /// shows it whatever its size.
    /// </summary>
    public static TimeSpan? HlcAheadOfWallClock(Hlc? hlc, DateTimeOffset wallClock) =>
        hlc is { } last ? TimeSpan.FromMilliseconds(last.PhysicalMilliseconds - HlcClock.PhysicalOf(wallClock)) : null;

    /// <summary>
    /// The figure of the second condition: how far the wall clock has parted from the suspend-counting
    /// monotonic clock since the last corroboration, in either direction, as a magnitude. Null when
    /// no corroboration was taken in the current boot: the monotonic readings of another boot say
    /// nothing, and every boot's time is accepted, a corroboration, before it writes (T-5).
    /// </summary>
    public static TimeSpan? WallClockParting(Corroboration? last, ClockNow now)
    {
        ArgumentNullException.ThrowIfNull(now);
        if (last is null || last.Monotonic.Boot != now.Monotonic.Boot)
        {
            return null;
        }

        var parted = (now.WallClock - last.WallClock) - (now.Monotonic.SinceBoot - last.Monotonic.SinceBoot);
        return TimeSpan.FromMilliseconds(Math.Abs(parted.Ticks) / TimeSpan.TicksPerMillisecond);
    }

    /// <summary>Whether a figure stands as an alert: more than the bound, the bound itself raising nothing.</summary>
    public static bool Raises(TimeSpan? figure, TimeSpan skewBound) => figure is { } measured && measured > skewBound;
}
