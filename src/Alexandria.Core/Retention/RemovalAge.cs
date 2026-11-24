namespace Alexandria.Core.Retention;

/// <summary>
/// What a site knows of when a record it may remove came to be (K-2): the origin's wall-clock
/// creation time and the HLC of the change that carried it, where there is a change behind it; and
/// the deciding site's own wall clock and running-time counter when it stored the record. A
/// site-local event with no change behind it, such as a generation that stopped being active (G-6),
/// has neither of the first two: both clocks start at the site's own record of the event. A record
/// that arrived in a seed counts as stored at the import.
/// </summary>
public sealed record RecordTimes(DateTimeOffset StoredAt, RunningTime StoredRunTime)
{
    /// <summary>The origin's wall-clock creation time of the record; null for a site-local event.</summary>
    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>The HLC of the change that carried the record; null for a site-local event. Read only as a bound (T-7).</summary>
    public Hlc? Hlc { get; init; }

    /// <summary>A site-local event of this site: both clocks start at its own record of it (K-2).</summary>
    public static RecordTimes LocalEvent(DateTimeOffset at, RunningTime atRunTime) => new(at, atRunTime);

    /// <summary>
    /// The latest of the wall-clock readings K-2 names: the origin's creation time, this site's
    /// storing of the record, and the physical component of the record's HLC, read as Unix
    /// milliseconds. A wrong timestamp on any of them can only make it later, and so only delay.
    /// </summary>
    public DateTimeOffset LatestWallClock
    {
        get
        {
            var latest = StoredAt;
            if (CreatedAt is { } created && created > latest)
            {
                latest = created;
            }

            if (Hlc is { } hlc && PhysicalAsWallClock(hlc) is var physical && physical > latest)
            {
                latest = physical;
            }

            return latest;
        }
    }

    /// <summary>The physical component as a wall-clock reading, as a bound only (T-7); beyond the calendar, the end of it.</summary>
    private static DateTimeOffset PhysicalAsWallClock(Hlc hlc) =>
        hlc.PhysicalMilliseconds > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()
            ? DateTimeOffset.MaxValue
            : DateTimeOffset.FromUnixTimeMilliseconds(hlc.PhysicalMilliseconds);
}

/// <summary>
/// The one predicate every removal of data reads for its age (K-2): retention's purge (X-3), the
/// pruning of the change log (K-1), the retention of activity audit events (K-3) and the collection
/// of derived rows (G-6). An age has passed only when it has passed on both clocks: the deciding
/// site's wall clock less the latest of the record's wall-clock readings, and its running-time
/// counter less its reading when it stored the record. A wrong timestamp on the record can only
/// delay a removal, since the first clock takes the latest reading; a wrong wall clock at the
/// deciding site cannot hasten one, since the second clock does not read it; and time the site
/// spent switched off or suspended is not counted, since the counter does not advance then.
/// </summary>
public static class RemovalAge
{
    /// <summary>Whether <paramref name="age"/> has passed since <paramref name="record"/> on both clocks of K-2, the age itself included.</summary>
    public static bool HasPassed(TimeSpan age, RecordTimes record, DateTimeOffset wallClock, RunningTime runningTime)
    {
        ArgumentNullException.ThrowIfNull(record);
        return wallClock - record.LatestWallClock >= age && runningTime - record.StoredRunTime >= age;
    }
}
