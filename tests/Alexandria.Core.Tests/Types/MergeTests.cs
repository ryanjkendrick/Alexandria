using Alexandria.Core.Clocks;
using Alexandria.Core.Storage;
using static Alexandria.Core.Tests.Types.TestValues;

namespace Alexandria.Core.Tests.Types;

// The pure functions apply rests on (P0-9): the register merge of R-1 and R-2, the order between two
// creations of one row (N-2, N-3), the incarnation update of I-5, and a received HLC, which moves
// the site's clock and is no evidence for the guard (T-5).
public class MergeTests
{
    private static readonly BootId Boot = new(Guid.Parse("b0000000-0000-0000-0000-000000000001"));
    private static readonly BootId EarlierBoot = new(Guid.Parse("b0000000-0000-0000-0000-000000000002"));
    private static readonly DateTimeOffset Wall = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly long WallMs = Wall.ToUnixTimeMilliseconds();

    [Fact]
    public void A_write_takes_a_field_whose_clock_is_lower_or_absent_leaves_one_that_is_higher_and_knows_one_that_held_it()
    {
        var held = new ValueMap<string, Hlc>([KeyValuePair.Create("Low", Hlc(10)), KeyValuePair.Create("Same", Hlc(20)), KeyValuePair.Create("High", Hlc(30))]);
        var merge = new FieldMerge(held, Hlc(20));

        Assert.True(merge.Takes("Low"));
        Assert.False(merge.Takes("Same"));
        Assert.False(merge.Takes("High"));
        Assert.True(merge.Takes("Absent"));

        Assert.True(merge.HeldThisWrite);
        Assert.Equal(Hlc(20), merge.FieldHlcs["Low"]);
        Assert.Equal(Hlc(20), merge.FieldHlcs["Absent"]);
        Assert.Equal(Hlc(30), merge.FieldHlcs["High"]);
        Assert.Equal(Hlc(30), merge.Highest);
        Assert.Equal((true, false), FieldMerge.Single(Hlc(1), Hlc(2)));
        Assert.Equal((false, true), FieldMerge.Single(Hlc(2), Hlc(2)));
        Assert.Equal((false, false), FieldMerge.Single(Hlc(3), Hlc(2)));
    }

    [Fact]
    public void Between_two_creations_of_one_row_the_lowest_site_wins_and_between_two_of_one_site_the_lowest_hlc()
    {
        var lowSite = Coordinates(9, SiteLow);
        var highSite = Coordinates(1, SiteHigh);

        Assert.True(CreationOrder.Precedes(lowSite, Hlc(50, site: SiteLow), highSite, Hlc(10, site: SiteHigh)));
        Assert.False(CreationOrder.Precedes(highSite, Hlc(10, site: SiteHigh), lowSite, Hlc(50, site: SiteLow)));

        var earlierIncarnation = Coordinates(30, SiteLow, IncarnationHigh);
        var laterIncarnation = Coordinates(1, SiteLow, IncarnationLow);
        Assert.True(CreationOrder.Precedes(earlierIncarnation, Hlc(10, incarnation: IncarnationHigh), laterIncarnation, Hlc(20)));
        Assert.False(CreationOrder.Precedes(laterIncarnation, Hlc(20), earlierIncarnation, Hlc(10, incarnation: IncarnationHigh)));
    }

    [Fact]
    public void The_incarnation_update_removes_the_retired_first_then_keeps_the_highest_and_retires_the_rest_at_its_received_sequence()
    {
        var older = new IncarnationCandidate(IncarnationLow, Hlc(10));
        var newer = new IncarnationCandidate(IncarnationHigh, Hlc(20, incarnation: IncarnationHigh));
        var none = ValueMap<IncarnationId, Sequence>.Empty;

        var replaced = IncarnationUpdate.Evaluate(older, none, newer, none, _ => new Sequence(7));
        Assert.Equal(newer, replaced.Shown);
        Assert.True(replaced.ShownIsCurrent);
        Assert.Equal(new Sequence(7), replaced.Retired[IncarnationLow]);

        // A retired key leaves the candidates before the highest is chosen, whatever its HLC (I-4);
        // its fence is the higher of the one reported and this site's received sequence for it (I-3).
        Sequence Received(IncarnationId incarnation, long low, long high) => new(incarnation == IncarnationLow ? low : high);
        var retiredHigher = new ValueMap<IncarnationId, Sequence>([KeyValuePair.Create(IncarnationHigh, new Sequence(3))]);
        var kept = IncarnationUpdate.Evaluate(older, none, newer, retiredHigher, i => Received(i, 99, 1));
        Assert.Equal(older, kept.Shown);
        Assert.Equal(new Sequence(3), kept.Retired[IncarnationHigh]);
        Assert.False(kept.Retired.ContainsKey(IncarnationLow));
        var raised = IncarnationUpdate.Evaluate(older, none, newer, retiredHigher, i => Received(i, 99, 8));
        Assert.Equal(new Sequence(8), raised.Retired[IncarnationHigh]);

        // Fences merge by maximum with the received sequence (I-3); with no candidate left none is
        // current and the last shown stays.
        var both = new ValueMap<IncarnationId, Sequence>([KeyValuePair.Create(IncarnationLow, new Sequence(5)), KeyValuePair.Create(IncarnationHigh, new Sequence(2))]);
        var lower = new ValueMap<IncarnationId, Sequence>([KeyValuePair.Create(IncarnationLow, new Sequence(4))]);
        var empty = IncarnationUpdate.Evaluate(older, lower, newer, both, i => Received(i, 3, 6));
        Assert.Equal(older, empty.Shown);
        Assert.False(empty.ShownIsCurrent);
        Assert.Equal(new Sequence(5), empty.Retired[IncarnationLow]);
        Assert.Equal(new Sequence(6), empty.Retired[IncarnationHigh]);
        var received = IncarnationUpdate.Evaluate(older, lower, newer, both, i => Received(i, 12, 1));
        Assert.Equal(new Sequence(12), received.Retired[IncarnationLow]);
        Assert.Equal(new Sequence(2), received.Retired[IncarnationHigh]);
    }

    [Fact]
    public void An_update_that_brings_no_current_incarnation_merges_the_retired_map_and_judges_the_held_candidate_alone()
    {
        var held = new IncarnationCandidate(IncarnationLow, Hlc(10));
        var none = ValueMap<IncarnationId, Sequence>.Empty;
        var retiresHeld = new ValueMap<IncarnationId, Sequence>([KeyValuePair.Create(IncarnationLow, new Sequence(4))]);

        // An exchange whose other side holds no current incarnation of the site retires the held one
        // at the higher of the fence reported and this site's received sequence (I-3, I-5).
        var fenced = IncarnationUpdate.Evaluate(held, none, null, retiresHeld, _ => new Sequence(9));
        Assert.Equal((held, false), (fenced.Shown, fenced.ShownIsCurrent));
        Assert.Equal(new Sequence(9), fenced.Retired[IncarnationLow]);

        // A fence of zero is a fence: nothing of that incarnation was accepted (I-1).
        var zero = new ValueMap<IncarnationId, Sequence>([KeyValuePair.Create(IncarnationHigh, Sequence.Zero)]);
        var kept = IncarnationUpdate.Evaluate(held, none, null, zero, _ => Sequence.Zero);
        Assert.Equal((held, true), (kept.Shown, kept.ShownIsCurrent));
        Assert.Equal(Sequence.Zero, kept.Retired[IncarnationHigh]);

        Assert.Throws<ArgumentException>(() => IncarnationUpdate.Evaluate(null, none, null, none, _ => Sequence.Zero));
    }

    [Fact]
    public void A_received_hlc_moves_the_sites_clock_and_neither_the_guards_reference_nor_its_reading()
    {
        var stamped = Hlc(WallMs);
        var counter = new SiteCounter
        {
            Site = SiteLow,
            Incarnation = IncarnationLow,
            NextSequence = new Sequence(4),
            LastHlc = stamped,
            LastStampedHlc = stamped,
            LastHlcBoot = Boot,
            LastHlcBootClock = TimeSpan.FromSeconds(10),
            RunTime = RunningTime.Zero,
        };

        var observed = counter.Observed(Hlc(WallMs + 50_000, site: SiteHigh), Wall);

        Assert.Equal(Hlc(WallMs + 50_000, site: SiteHigh), observed.LastHlc);
        Assert.Equal(counter.Evidence, observed.Evidence);
        Assert.Same(observed, observed.Observed(Hlc(WallMs - 1), Wall));
    }

    [Fact]
    public void A_rebooted_time_that_awaits_corroboration_goes_on_awaiting_after_a_received_hlc_close_to_the_wall_clock()
    {
        var stamped = Hlc(WallMs);
        var counter = new SiteCounter
        {
            Site = SiteLow,
            Incarnation = IncarnationLow,
            NextSequence = new Sequence(4),
            LastHlc = stamped,
            LastStampedHlc = stamped,
            LastHlcBoot = EarlierBoot,
            LastHlcBootClock = TimeSpan.FromHours(5),
            RunTime = RunningTime.Zero,
        };
        var now = new ClockNow(Wall.AddHours(2), new MonotonicReading(Boot, TimeSpan.FromMinutes(1)));
        Assert.Equal(StampRefusal.ClockUncorroborated, Stamp.Decide(counter, now, TimeSpan.FromSeconds(60), () => false, hasPeer: true).Refusal);

        var received = counter.Observed(Hlc(Wall.AddHours(2).ToUnixTimeMilliseconds() - 1_000, site: SiteHigh), Wall.AddHours(2));

        Assert.Equal(StampRefusal.ClockUncorroborated, Stamp.Decide(received, now, TimeSpan.FromSeconds(60), () => false, hasPeer: true).Refusal);
        var accepted = Stamp.Decide(received, now, TimeSpan.FromSeconds(60), () => true, hasPeer: true).Stamp!;
        Assert.True(accepted.Hlc > received.LastHlc!.Value, "T-3: once a time is accepted, the next stamp is above every HLC received.");
    }
}
