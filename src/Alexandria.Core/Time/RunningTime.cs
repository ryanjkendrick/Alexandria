namespace Alexandria.Core;

/// <summary>
/// A reading of a site's running-time counter (K-2, <c>SiteCounter.RunTime</c>,
/// <c>Change.StoredRunTime</c>): the time the service has run, persisted, advanced only from the
/// suspend-counting monotonic clock while the service runs, never set from the wall clock. An age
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

    public static TimeSpan operator -(RunningTime later, RunningTime earlier) => later.Elapsed - earlier.Elapsed;

    public static bool operator <(RunningTime left, RunningTime right) => left.Elapsed < right.Elapsed;

    public static bool operator >(RunningTime left, RunningTime right) => left.Elapsed > right.Elapsed;

    public static bool operator <=(RunningTime left, RunningTime right) => left.Elapsed <= right.Elapsed;

    public static bool operator >=(RunningTime left, RunningTime right) => left.Elapsed >= right.Elapsed;

    public override string ToString() => Elapsed.ToString("c", System.Globalization.CultureInfo.InvariantCulture);
}
