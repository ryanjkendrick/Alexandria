namespace Alexandria.Core;

/// <summary>
/// A reading of a site's running-time counter (K-2, <c>SiteCounter.RunTime</c>,
/// <c>Change.StoredRunTime</c>): the time the service has run, persisted, advanced only from the
/// monotonic clock of awake time, which does not count suspend, while the service runs, and never
/// set from the wall clock: time switched off or suspended is not counted (K-2). An age
/// on this clock is the difference of two readings at the same site; readings from two sites are
/// never compared.
/// </summary>
public readonly record struct RunningTime(TimeSpan Elapsed) : IComparable<RunningTime>
{
    public TimeSpan Elapsed { get; } = Elapsed >= TimeSpan.Zero
        ? Elapsed
        : throw new ArgumentOutOfRangeException(nameof(Elapsed), Elapsed, "Running time is never negative.");

    public static RunningTime Zero { get; } = new(TimeSpan.Zero);

    public int CompareTo(RunningTime other) => Elapsed.CompareTo(other.Elapsed);

    /// <summary>The greater of two readings: what a transaction takes of its process's own and the counter it reads (K-2).</summary>
    public static RunningTime Greater(RunningTime one, RunningTime other) => one < other ? other : one;

    public static TimeSpan operator -(RunningTime later, RunningTime earlier) => later.Elapsed - earlier.Elapsed;

    public static bool operator <(RunningTime left, RunningTime right) => left.Elapsed < right.Elapsed;

    public static bool operator >(RunningTime left, RunningTime right) => left.Elapsed > right.Elapsed;

    public static bool operator <=(RunningTime left, RunningTime right) => left.Elapsed <= right.Elapsed;

    public static bool operator >=(RunningTime left, RunningTime right) => left.Elapsed >= right.Elapsed;

    public override string ToString() => Elapsed.ToString("c", System.Globalization.CultureInfo.InvariantCulture);
}
