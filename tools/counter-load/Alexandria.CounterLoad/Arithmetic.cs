using System.Globalization;

namespace Alexandria.CounterLoad;

// The tool's own arithmetic, kept apart from everything that touches a database so that it can be
// tested with none: when arrivals are due, what a percentile is, what a duration argument means, and
// whether a run meets the target.

/// <summary>When the arrivals of an open loop are scheduled.</summary>
public static class ArrivalSchedule
{
    /// <summary>
    /// The offset from the start of arrival number <paramref name="index"/> (from zero), in ticks of a
    /// clock that runs at <paramref name="ticksPerSecond"/>: arrivals are evenly spaced, the first at
    /// the start. Computed from the index, never by adding intervals, so that rounding does not
    /// accumulate over a long run.
    /// </summary>
    public static long OffsetTicks(long index, double ratePerSecond, long ticksPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ratePerSecond, 0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ticksPerSecond, 0);
        return (long)Math.Round(index * (double)ticksPerSecond / ratePerSecond, MidpointRounding.AwayFromZero);
    }

    /// <summary>How many arrivals, counting from the first, are due once <paramref name="elapsedTicks"/> have passed since the start.</summary>
    public static long DueBy(long elapsedTicks, double ratePerSecond, long ticksPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ratePerSecond, 0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ticksPerSecond, 0);
        if (elapsedTicks < 0)
        {
            return 0;
        }

        // The largest n with OffsetTicks(n - 1) <= elapsed.
        var due = (long)Math.Floor(elapsedTicks * ratePerSecond / ticksPerSecond) + 1;
        while (due > 0 && OffsetTicks(due - 1, ratePerSecond, ticksPerSecond) > elapsedTicks)
        {
            due--;
        }

        while (OffsetTicks(due, ratePerSecond, ticksPerSecond) <= elapsedTicks)
        {
            due++;
        }

        return due;
    }

    /// <summary>How many arrivals fall in a stretch of <paramref name="seconds"/> at the rate: the ones whose offset is before its end.</summary>
    public static long CountIn(double seconds, double ratePerSecond) =>
        (long)Math.Ceiling(seconds * ratePerSecond - 1e-9);
}

/// <summary>A summary of a set of durations, in milliseconds.</summary>
public sealed record Summary(long Count, double P50, double P99, double P999, double Max, double Mean)
{
    public static Summary Empty { get; } = new(0, 0, 0, 0, 0, 0);
}

/// <summary>Percentiles by the nearest-rank method: the smallest value with at least that share of the values at or below it.</summary>
public static class Percentiles
{
    /// <summary>The value of the given percentile (0 to 100) of values sorted ascending; zero for none.</summary>
    public static double NearestRank(IReadOnlyList<double> sortedAscending, decimal percentile)
    {
        ArgumentNullException.ThrowIfNull(sortedAscending);
        ArgumentOutOfRangeException.ThrowIfNegative(percentile);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percentile, 100m);
        var count = sortedAscending.Count;
        if (count == 0)
        {
            return 0;
        }

        var rank = (int)Math.Ceiling(percentile * count / 100m);
        return sortedAscending[Math.Clamp(rank, 1, count) - 1];
    }

    public static Summary Summarise(IEnumerable<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var sorted = values.Order().ToList();
        if (sorted.Count == 0)
        {
            return Summary.Empty;
        }

        return new Summary(
            sorted.Count,
            NearestRank(sorted, 50m),
            NearestRank(sorted, 99m),
            NearestRank(sorted, 99.9m),
            sorted[^1],
            sorted.Average());
    }
}

/// <summary>Reads a duration argument: a number with a unit (<c>500ms</c>, <c>5s</c>, <c>2m</c>, <c>1h</c>), or a bare number of seconds.</summary>
public static class Durations
{
    public static TimeSpan Parse(string text)
    {
        if (!TryParse(text, out var value))
        {
            throw new FormatException($"'{text}' is not a duration; write a number with ms, s, m or h, such as 500ms or 30s.");
        }

        return value;
    }

    public static bool TryParse(string? text, out TimeSpan value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim().ToLowerInvariant();
        var (number, unit) = trimmed.EndsWith("ms", StringComparison.Ordinal) ? (trimmed[..^2], 0.001)
            : trimmed.EndsWith('s') ? (trimmed[..^1], 1.0)
            : trimmed.EndsWith('m') ? (trimmed[..^1], 60.0)
            : trimmed.EndsWith('h') ? (trimmed[..^1], 3600.0)
            : (trimmed, 1.0);
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) || amount < 0 || double.IsInfinity(amount))
        {
            return false;
        }

        value = TimeSpan.FromSeconds(amount * unit);
        return true;
    }
}

/// <summary>What a run is judged against: the target of the design (multi-site-replication.md, "Sequence and HLC allocation").</summary>
/// <param name="Rate">Stamped commits a second to sustain.</param>
/// <param name="WaitP99Milliseconds">The 99th percentile of the wait for the counter must be under this.</param>
/// <param name="RateTolerance">A rate counts as sustained at this share of the target: the window is counted in whole completions.</param>
public sealed record TargetCriteria(double Rate = 200, double WaitP99Milliseconds = 50, double RateTolerance = 0.99);

public enum Verdict
{
    /// <summary>The run sustained the rate with the wait under its limit, with the server set as the target says.</summary>
    TargetMet,

    /// <summary>The run was a measurement of the target, and it missed it.</summary>
    TargetMissed,

    /// <summary>The run cannot say whether the target is met: the server was not set as the target says, or the run asked for less than the target.</summary>
    NotAMeasurement,

    /// <summary>Nothing committed.</summary>
    NoData,
}

public sealed record VerdictResult(Verdict Verdict, IReadOnlyList<string> Reasons);

public static class TargetVerdict
{
    /// <summary>
    /// Judges a run of the <c>rate</c> mode. It is not a measurement of the target when the run asked for
    /// a lower rate than the target, or when the server does not flush at commit
    /// (<c>synchronous_commit</c> off, or <c>fsync</c> off); otherwise it misses the target if the
    /// commits achieved a second fall short, the 99th percentile of the wait is at the limit or over,
    /// or any write failed.
    /// </summary>
    public static VerdictResult Evaluate(
        TargetCriteria target,
        double offeredRate,
        double achievedRate,
        double waitP99Milliseconds,
        long commits,
        long errors,
        string? synchronousCommit,
        string? fsync)
    {
        ArgumentNullException.ThrowIfNull(target);
        var notes = new List<string>();
        if (string.Equals(synchronousCommit, "off", StringComparison.OrdinalIgnoreCase))
        {
            notes.Add("synchronous_commit is off: a commit does not wait for its flush, which the target is about.");
        }

        if (string.Equals(fsync, "off", StringComparison.OrdinalIgnoreCase))
        {
            notes.Add("fsync is off: the server never flushes, which the target is about.");
        }

        if (offeredRate < target.Rate)
        {
            notes.Add($"The run offered {offeredRate:0.##} a second, less than the target of {target.Rate:0.##}.");
        }

        if (notes.Count != 0)
        {
            return new VerdictResult(Verdict.NotAMeasurement, notes);
        }

        if (commits == 0)
        {
            return new VerdictResult(Verdict.NoData, ["No write committed."]);
        }

        var misses = new List<string>();
        if (achievedRate < target.Rate * target.RateTolerance)
        {
            misses.Add($"Commits achieved a second were {achievedRate:0.##}, under the target of {target.Rate:0.##}.");
        }

        if (waitP99Milliseconds >= target.WaitP99Milliseconds)
        {
            misses.Add($"The 99th percentile of the wait for the counter was {waitP99Milliseconds:0.###} ms, not under {target.WaitP99Milliseconds:0.##} ms.");
        }

        if (errors > 0)
        {
            misses.Add($"{errors} write(s) failed.");
        }

        return misses.Count == 0
            ? new VerdictResult(Verdict.TargetMet, [$"{achievedRate:0.##} commits a second, 99th percentile of the wait {waitP99Milliseconds:0.###} ms."])
            : new VerdictResult(Verdict.TargetMissed, misses);
    }
}
