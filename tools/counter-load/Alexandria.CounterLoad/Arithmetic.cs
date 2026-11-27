using System.Globalization;
using Alexandria.Core;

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
    /// any write failed, or any write scheduled in the window had no answer when the run ended: a write
    /// left waiting is the slowest there is, and a tail cannot be judged without it.
    /// </summary>
    public static VerdictResult Evaluate(
        TargetCriteria target,
        double offeredRate,
        double achievedRate,
        double waitP99Milliseconds,
        long commits,
        long errors,
        long unanswered,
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

        if (unanswered > 0)
        {
            misses.Add($"{unanswered} write(s) scheduled in the window had no answer when the run ended.");
        }

        return misses.Count == 0
            ? new VerdictResult(Verdict.TargetMet, [$"{achievedRate:0.##} commits a second, 99th percentile of the wait {waitP99Milliseconds:0.###} ms."])
            : new VerdictResult(Verdict.TargetMissed, misses);
    }
}

/// <summary>What the check of the change log found.</summary>
public sealed class OrderCheckResult
{
    /// <summary>True if the sequences are 1, 2, 3 and so on, the HLCs rise with them, and the number of changes is what the run's writes account for.</summary>
    public bool Ok { get; set; }

    /// <summary>The changes in the log when the run began, and when it was checked.</summary>
    public long ChangesBefore { get; set; }

    public long ChangesAfter { get; set; }

    /// <summary>How many of the run's own writes were looked for in the log by what they carried: each told committed must be there, each refused must not.</summary>
    public long WritesChecked { get; set; }

    /// <summary>The writes the run was told had committed, had failed, and had no answer yet when the log was read.</summary>
    public long Committed { get; set; }

    public long Failed { get; set; }

    public long Unanswered { get; set; }

    /// <summary>Whether the number of changes written had to equal the number of commits exactly: it does when no write failed or is unanswered.</summary>
    public bool Exact { get; set; }

    public List<string> Problems { get; set; } = [];
}

/// <summary>
/// The order that T-1 and T-2 demand of a log, and the count the run's own answers allow: sequences with
/// no gap and no repeat, and an HLC that never falls as the sequence rises (the changes of one write share
/// its HLC; those the run's setup wrote may, and every write the tool issues makes one change, so between
/// the changes of the run's own writes the HLC must rise strictly). A run that is told a write committed
/// counts one change; one that failed may have committed or not (a commit whose outcome is unknown), and
/// so may one still unanswered, which bounds the count and does not fix it.
/// </summary>
public static class ChangeLogOrder
{
    public static OrderCheckResult Check(
        IReadOnlyList<(long Sequence, Hlc Hlc)> changes, long changesBefore, long committed, long failed, long unanswered)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var result = new OrderCheckResult
        {
            ChangesBefore = changesBefore,
            ChangesAfter = changes.Count,
            Committed = committed,
            Failed = failed,
            Unanswered = unanswered,
            Exact = failed == 0 && unanswered == 0,
        };
        for (var i = 0; i < changes.Count && result.Problems.Count < 5; i++)
        {
            if (changes[i].Sequence != i + 1)
            {
                result.Problems.Add($"The change at position {i + 1} has sequence {changes[i].Sequence}: the log has a gap or a repeat.");
            }
            else if (i > 0 && changes[i - 1].Hlc > changes[i].Hlc)
            {
                // Several changes of one write share the write's HLC, so what must never happen is a fall.
                result.Problems.Add($"Sequence {i + 1} is stamped below sequence {i}: the HLC fell.");
            }
            else if (i > 0 && i >= changesBefore && changes[i - 1].Hlc == changes[i].Hlc)
            {
                // From the run's first write on, every write makes exactly one change: two of them with
                // one HLC are two writes stamped alike, which T-2 forbids.
                result.Problems.Add($"Sequence {i + 1} has the HLC of sequence {i}, a different write's: two writes were stamped alike.");
            }
        }

        var written = changes.Count - changesBefore;
        if (result.Exact && written != committed)
        {
            result.Problems.Add($"The run was told {committed} write(s) committed and the log gained {written} change(s).");
        }
        else if (!result.Exact && (written < committed || written > committed + failed + unanswered))
        {
            result.Problems.Add($"The run was told {committed} write(s) committed, {failed} failed and {unanswered} unanswered, and the log gained {written} change(s): more or fewer than those allow.");
        }

        result.Ok = result.Problems.Count == 0;
        return result;
    }
}

/// <summary>
/// What the server allows in connections, and what the tool may therefore open. The product keeps one
/// pool of connections for writers and one for readers (the two connection strings differ, and Npgsql
/// keeps a pool for each string), each bounded by the same maximum, so a run may open twice the bound;
/// and the tool itself holds a few more (its own administration, the monitor, a holder, a read of the
/// server's settings).
/// </summary>
/// <param name="MaxConnections">The server's <c>max_connections</c>.</param>
/// <param name="Reserved">The connections it keeps back for superusers and reserved roles.</param>
public sealed record ServerLimits(int MaxConnections, int Reserved)
{
    /// <summary>Connections the tool holds besides the two pools.</summary>
    public const int ToolOwn = 6;

    /// <summary>The pool bound used when none is asked for.</summary>
    public const int DefaultPool = 64;

    /// <summary>The most each of the two pools may be bounded at.</summary>
    public int LargestPool => (MaxConnections - Reserved - ToolOwn) / 2;

    /// <summary>
    /// The bound for each pool: the one asked for if the server can have it, the default (or the largest
    /// the server can have, if smaller) if none was, and a refusal if the server cannot have the one asked for.
    /// </summary>
    public int PoolFor(int? requested, out string? note)
    {
        var largest = LargestPool;
        if (largest < 2)
        {
            throw new UsageException(
                $"The server allows {MaxConnections} connections and keeps {Reserved} in reserve: too few for the two pools of the product and the tool's own. Raise max_connections.");
        }

        if (requested is { } asked)
        {
            if (asked > largest)
            {
                throw new UsageException(
                    $"--connections {asked} bounds each of two pools, so up to {2 * asked} connections, and the tool opens {ToolOwn} more; the server allows {MaxConnections} and keeps {Reserved} in reserve. At most --connections {largest} fits.");
            }

            note = null;
            return asked;
        }

        var pool = Math.Min(DefaultPool, largest);
        note = $"The server allows {MaxConnections} connections ({Reserved} in reserve): each of the product's two pools, writers and readers, is bounded at {pool} (--connections), so up to {2 * pool} are open, with the tool's own {ToolOwn} more.";
        return pool;
    }
}

/// <summary>
/// What the tool knows of one of its own writes once it was answered: the identifier its change carries
/// (a committed write's result) and a marker it put in the write (the audit event's target), and whether
/// the log must hold it (told committed) or must not (refused).
/// </summary>
public sealed record WriteClaim(EntityId? Entity, string? Marker, bool Present);

public static class WriteClaims
{
    /// <summary>
    /// Holds the log to the writes the run was told the fate of, whatever the count: each told committed
    /// is in it (by its identifier, and its marker where it has one) and each refused is not (by its
    /// marker). A write that failed, or had no answer, is not claimed either way.
    /// </summary>
    public static (long Checked, List<string> Problems) Check(
        IReadOnlySet<EntityId> entities, IReadOnlySet<string> markers, IEnumerable<WriteClaim> claims)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(markers);
        ArgumentNullException.ThrowIfNull(claims);
        var problems = new List<string>();
        long count = 0;
        long missing = 0;
        long unexpected = 0;
        foreach (var claim in claims)
        {
            count++;
            if (claim.Present)
            {
                if ((claim.Entity is { } entity && !entities.Contains(entity)) || (claim.Marker is { } marker && !markers.Contains(marker)))
                {
                    missing++;
                }
            }
            else if (claim.Marker is { } refused && markers.Contains(refused))
            {
                unexpected++;
            }
        }

        if (missing > 0)
        {
            problems.Add($"{missing} write(s) told committed are not in the log.");
        }

        if (unexpected > 0)
        {
            problems.Add($"{unexpected} write(s) the product refused have a change in the log.");
        }

        return (count, problems);
    }
}
