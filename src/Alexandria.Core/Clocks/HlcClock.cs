namespace Alexandria.Core.Clocks;

/// <summary>
/// How a site's HLC advances (T-3, T-5): with its wall clock when a transaction is stamped, and to
/// every HLC it observes. Pure: the caller supplies the last HLC and the wall clock, and keeps the
/// result. The physical component is compared with the wall clock in milliseconds and never read
/// as a date (T-7).
/// </summary>
public static class HlcClock
{
    /// <summary>
    /// The HLC of a transaction stamped now by <paramref name="site"/> in <paramref name="incarnation"/>:
    /// the wall clock when it is ahead of the last HLC, otherwise the last HLC's physical component
    /// with the logical counter one higher, so that a backward jump continues on the logical counter
    /// (T-5). Null when the logical counter would overflow: T-5 stops writes rather than wrapping.
    /// The result is above <paramref name="last"/> whatever site or incarnation stamped it.
    /// </summary>
    public static Hlc? Next(Hlc? last, DateTimeOffset wallClock, SiteId site, IncarnationId incarnation)
    {
        var wall = PhysicalOf(wallClock);
        if (last is not { } previous || wall > previous.PhysicalMilliseconds)
        {
            return new Hlc(wall, 0, site, incarnation);
        }

        return previous.IsLogicalCounterExhausted
            ? null
            : new Hlc(previous.PhysicalMilliseconds, previous.Logical + 1, site, incarnation);
    }

    /// <summary>True when a transaction stamped now would overflow the logical counter (T-5).</summary>
    public static bool IsExhausted(Hlc? last, DateTimeOffset wallClock) =>
        last is { IsLogicalCounterExhausted: true } previous && PhysicalOf(wallClock) <= previous.PhysicalMilliseconds;

    /// <summary>
    /// The clock after observing another HLC, received or reported (T-3, I-6): the higher of the two.
    /// The observed HLC itself is never altered.
    /// </summary>
    public static Hlc Observe(Hlc? last, Hlc observed) => last is { } previous ? Hlc.Max(previous, observed) : observed;

    /// <summary>The wall clock as the physical component of an HLC: Unix milliseconds, truncated.</summary>
    public static long PhysicalOf(DateTimeOffset wallClock)
    {
        var milliseconds = wallClock.ToUnixTimeMilliseconds();
        return milliseconds is >= 0 and <= Hlc.MaxPhysicalMilliseconds
            ? milliseconds
            : throw new InvalidOperationException("The wall clock is outside the range an HLC can hold.");
    }
}
