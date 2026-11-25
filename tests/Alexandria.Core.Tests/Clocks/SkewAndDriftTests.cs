using Alexandria.Core.Clocks;
using Alexandria.Core.Storage;
using static Alexandria.Core.Tests.Types.TestValues;

namespace Alexandria.Core.Tests.Clocks;

// The receiver's side of the clock (P0-10), as pure functions: T-4's reference time and bound, the
// origin the counter remembers for T-8, and the two figures of the drift alert. The specification
// tests reach them only through whole worlds, whose clocks move in whole milliseconds and whose
// sites never stamp a received HLC's physical component exactly.
public class SkewAndDriftTests
{
    private static readonly BootId Boot = new(Guid.Parse("b0000000-0000-0000-0000-000000000001"));
    private static readonly BootId OtherBoot = new(Guid.Parse("b0000000-0000-0000-0000-000000000002"));
    private static readonly DateTimeOffset Wall = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly long WallMs = Wall.ToUnixTimeMilliseconds();
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(60);

    [Fact]
    public void The_reference_time_is_the_later_of_the_wall_clock_and_the_sites_hlc_and_not_its_own_last_stamp()
    {
        var counter = Counter(Hlc(WallMs + 30_000, site: SiteHigh)) with { LastStampedHlc = Hlc(WallMs - 5_000) };

        Assert.Equal(WallMs + 30_000, counter.SkewReference(Wall));
        Assert.Equal(WallMs + 40_000, counter.SkewReference(Wall.AddSeconds(40)));
        Assert.Equal(WallMs, Counter(null).SkewReference(Wall));
    }

    [Fact]
    public void A_change_exactly_the_bound_ahead_is_accepted_whatever_part_of_a_millisecond_the_wall_clock_has_reached()
    {
        var counter = Counter(Hlc(WallMs - 1_000));
        var wall = Wall.AddTicks(9_999);

        Assert.False(counter.IsBeyondSkewBound(Hlc(WallMs + 60_000, site: SiteHigh), wall, Bound));
        Assert.True(counter.IsBeyondSkewBound(Hlc(WallMs + 60_001, site: SiteHigh), wall, Bound));
        Assert.False(counter.IsBeyondSkewBound(Hlc(WallMs + 60_001, site: SiteHigh), wall.AddTicks(1), Bound));
    }

    [Fact]
    public void A_received_hlc_ahead_of_the_wall_clock_is_remembered_as_what_carried_the_clock_and_a_logical_step_keeps_it()
    {
        var counter = Counter(Hlc(WallMs));

        var carried = counter.Observed(Hlc(WallMs + 90_000, site: SiteHigh), Wall);
        Assert.Equal(SiteHigh, carried.ClockAheadOrigin);

        // The same physical component again, from this site's own stamp or a received change, carries nothing further.
        Assert.Equal(SiteHigh, carried.Observed(Hlc(WallMs + 90_000, 3, SiteLow), Wall).ClockAheadOrigin);
        Assert.Equal(SiteHigh, carried.OriginAfter(Hlc(WallMs + 90_000, 1, SiteLow), Wall));

        // A received HLC that moves the clock without passing the wall clock leaves this site to answer for it.
        Assert.Equal(SiteLow, counter.Observed(Hlc(WallMs + 10, site: SiteHigh), Wall.AddSeconds(1)).ClockAheadOrigin);

        // Observing changes nothing the guard measures from (T-5).
        Assert.Equal(counter.Evidence, carried.Evidence);
    }

    // T-8 (decision 48, the fuzzer's 13): the origin named is that of the event that last carried the
    // clock ahead in time. This site's own stamp, made while its wall clock was ahead, put its clock
    // where it is, and its wall clock is now behind; a received change at that same physical time,
    // one logical step higher, moves the clock and leaves this site named.
    [Fact]
    public void A_received_change_that_raises_only_the_logical_counter_leaves_this_site_named_when_its_own_stamp_carried_the_clock()
    {
        var ownStamp = Counter(Hlc(WallMs + 90_000, site: SiteLow)) with { ClockAheadOrigin = SiteLow };

        var received = ownStamp.Observed(Hlc(WallMs + 90_000, 1, SiteHigh), Wall);

        Assert.Equal(Hlc(WallMs + 90_000, 1, SiteHigh), received.LastHlc);
        Assert.Equal(SiteLow, received.ClockAheadOrigin);
    }

    [Fact]
    public void A_stamp_from_the_wall_clock_makes_this_site_the_origin_and_a_stamp_on_the_logical_counter_does_not()
    {
        var carried = Counter(Hlc(WallMs)).Observed(Hlc(WallMs + 90_000, site: SiteHigh), Wall);
        var now = new ClockNow(Wall, new MonotonicReading(Boot, TimeSpan.FromMinutes(1)));

        var onLogical = Stamp.Decide(carried, now, Bound, () => true, hasPeer: true).Stamp!;
        _ = onLogical.Take();
        var afterLogical = onLogical.Complete(RunningTime.Zero);
        Assert.Equal(SiteHigh, afterLogical.ClockAheadOrigin);

        var later = now with { WallClock = Wall.AddMinutes(2) };
        var fromWall = Stamp.Decide(afterLogical, later with { Monotonic = new MonotonicReading(Boot, TimeSpan.FromMinutes(3)) }, Bound, () => true, hasPeer: true).Stamp!;
        _ = fromWall.Take();
        Assert.Equal(SiteLow, fromWall.Complete(RunningTime.Zero).ClockAheadOrigin);
    }

    [Fact]
    public void The_hlc_ahead_figure_is_signed_and_raises_only_beyond_the_bound()
    {
        Assert.Null(Drift.HlcAheadOfWallClock(null, Wall));
        Assert.Equal(TimeSpan.FromSeconds(-5), Drift.HlcAheadOfWallClock(Hlc(WallMs - 5_000), Wall));
        Assert.False(Drift.Raises(Drift.HlcAheadOfWallClock(Hlc(WallMs + 60_000), Wall.AddTicks(9_999)), Bound));
        Assert.True(Drift.Raises(Drift.HlcAheadOfWallClock(Hlc(WallMs + 60_001), Wall), Bound));
    }

    [Fact]
    public void The_parting_is_a_magnitude_in_either_direction_and_says_nothing_across_a_boot()
    {
        var corroborated = new Corroboration(Wall, new MonotonicReading(Boot, TimeSpan.FromMinutes(10)));

        Assert.Equal(TimeSpan.Zero, Drift.WallClockParting(corroborated, new ClockNow(Wall.AddMinutes(5), new MonotonicReading(Boot, TimeSpan.FromMinutes(15)))));
        Assert.Equal(TimeSpan.FromSeconds(61), Drift.WallClockParting(corroborated, new ClockNow(Wall.AddSeconds(61), new MonotonicReading(Boot, TimeSpan.FromMinutes(10)))));
        Assert.Equal(TimeSpan.FromSeconds(70), Drift.WallClockParting(corroborated, new ClockNow(Wall.AddSeconds(-10), new MonotonicReading(Boot, TimeSpan.FromMinutes(11)))));
        Assert.Null(Drift.WallClockParting(corroborated, new ClockNow(Wall.AddHours(1), new MonotonicReading(OtherBoot, TimeSpan.Zero))));
        Assert.Null(Drift.WallClockParting(null, new ClockNow(Wall, new MonotonicReading(Boot, TimeSpan.Zero))));
        Assert.False(Drift.Raises(Drift.WallClockParting(corroborated, new ClockNow(Wall.AddSeconds(60), new MonotonicReading(Boot, TimeSpan.FromMinutes(10)))), Bound));
    }

    private static SiteCounter Counter(Hlc? last) => new()
    {
        Site = SiteLow,
        Incarnation = IncarnationLow,
        NextSequence = new Sequence(4),
        LastHlc = last,
        LastStampedHlc = last,
        LastHlcBoot = Boot,
        LastHlcBootClock = TimeSpan.FromSeconds(10),
        RunTime = RunningTime.Zero,
    };
}
