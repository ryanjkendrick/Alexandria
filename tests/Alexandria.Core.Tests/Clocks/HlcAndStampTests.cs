using Alexandria.Core.Clocks;
using Alexandria.Core.Storage;
using static Alexandria.Core.Tests.Types.TestValues;

namespace Alexandria.Core.Tests.Clocks;

// The HLC's advance, its stored form, and the stamp that takes a transaction's sequences and HLC
// (P0-8): pure functions, tested directly.
public class HlcAndStampTests
{
    private static readonly BootId Boot = new(Guid.Parse("b0000000-0000-0000-0000-000000000001"));
    private static readonly DateTimeOffset Wall = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly long WallMs = Wall.ToUnixTimeMilliseconds();

    [Fact]
    public void The_hlc_follows_the_wall_clock_and_otherwise_continues_on_the_logical_counter()
    {
        var last = Hlc(WallMs, 7, SiteHigh, IncarnationHigh);

        Assert.Equal(Hlc(WallMs + 1, 0), HlcClock.Next(last, Wall.AddMilliseconds(1), SiteLow, IncarnationLow));
        Assert.Equal(Hlc(WallMs, 8), HlcClock.Next(last, Wall, SiteLow, IncarnationLow));
        Assert.Equal(Hlc(WallMs, 8), HlcClock.Next(last, Wall.AddHours(-1), SiteLow, IncarnationLow));
        Assert.Equal(Hlc(WallMs, 0), HlcClock.Next(null, Wall.AddTicks(9999), SiteLow, IncarnationLow));
        Assert.True(HlcClock.Next(last, Wall, SiteLow, IncarnationLow) > last);
    }

    [Fact]
    public void A_logical_counter_that_would_overflow_stops_the_stamp_until_the_wall_clock_passes_it()
    {
        var full = Hlc(WallMs, uint.MaxValue);

        Assert.Null(HlcClock.Next(full, Wall, SiteLow, IncarnationLow));
        Assert.True(HlcClock.IsExhausted(full, Wall));
        Assert.Equal(Hlc(WallMs + 1, 0), HlcClock.Next(full, Wall.AddMilliseconds(1), SiteLow, IncarnationLow));
        Assert.False(HlcClock.IsExhausted(full, Wall.AddMilliseconds(1)));
        Assert.True(HlcClock.Next(Hlc(WallMs, uint.MaxValue - 1), Wall, SiteLow, IncarnationLow)!.Value.IsLogicalCounterExhausted);
    }

    [Fact]
    public void Observing_an_hlc_keeps_the_higher_and_never_alters_it()
    {
        var low = Hlc(WallMs, 1);
        var high = Hlc(WallMs, 2, SiteHigh);

        Assert.Equal(high, HlcClock.Observe(low, high));
        Assert.Equal(high, HlcClock.Observe(high, low));
        Assert.Equal(low, HlcClock.Observe(null, low));
    }

    [Fact]
    public void The_stored_form_of_an_hlc_orders_as_the_hlc_does_and_round_trips()
    {
        var random = new Random(8);
        var sites = new[] { SiteLow, SiteHigh, new SiteId(Guid.Parse("7fffffff-ffff-ffff-ffff-ffffffffffff")) };
        var incarnations = new[] { IncarnationLow, IncarnationHigh };
        var hlcs = Enumerable.Range(0, 300)
            .Select(_ => new Hlc(
                random.NextInt64(0, Hlc.MaxPhysicalMilliseconds) >> random.Next(0, 40),
                (uint)random.NextInt64(0, (long)uint.MaxValue + 1) >> random.Next(0, 31),
                sites[random.Next(sites.Length)],
                incarnations[random.Next(incarnations.Length)]))
            .ToList();

        foreach (var a in hlcs)
        {
            Assert.Equal(a, HlcEncoding.FromBytes(HlcEncoding.ToBytes(a)));
            Assert.Equal(a, HlcEncoding.FromText(HlcEncoding.ToText(a)));
            foreach (var b in hlcs.Take(30))
            {
                Assert.Equal(Math.Sign(a.CompareTo(b)), Math.Sign(HlcEncoding.ToBytes(a).AsSpan().SequenceCompareTo(HlcEncoding.ToBytes(b))));
            }
        }
    }

    [Fact]
    public void A_stamp_takes_gap_free_sequences_from_the_counter_and_stores_its_hlc_with_the_reading_beside_it()
    {
        var counter = Counter(next: 5, last: Hlc(WallMs, 3));
        var now = Now(Wall, TimeSpan.FromSeconds(10));

        var stamp = Stamp.Decide(counter, now, TimeSpan.FromSeconds(60), Never, hasPeer: true).Stamp!;
        var taken = new[] { stamp.Take(), stamp.Take(), stamp.Take() };
        var stored = stamp.Complete(new RunningTime(TimeSpan.FromSeconds(42)));

        Assert.Equal([5L, 6L, 7L], taken.Select(c => c.Sequence.Value));
        Assert.All(taken, c => Assert.Equal(new OriginStream(SiteLow, IncarnationLow), c.Stream));
        Assert.Equal(Hlc(WallMs, 4), stamp.Hlc);
        Assert.Equal(new Sequence(8), stored.NextSequence);
        Assert.Equal(stamp.Hlc, stored.LastHlc);
        Assert.Equal(new MonotonicReading(Boot, TimeSpan.FromSeconds(10)), stored.LastHlcAt);
        Assert.Null(stored.LastCorroboration);
        Assert.Equal(new RunningTime(TimeSpan.FromSeconds(42)), stored.RunTime);
    }

    [Fact]
    public void A_stamp_that_takes_no_sequence_and_hands_out_no_hlc_moves_neither_but_keeps_the_time_accepted_when_the_boot_began()
    {
        // Evidence of an earlier boot only: judged as after a reboot, within the bound.
        var counter = Counter(next: 5, last: Hlc(WallMs, 3)) with { LastHlcBoot = new BootId(Guid.Parse("b0000000-0000-0000-0000-000000000009")) };
        var now = Now(Wall.AddSeconds(30), TimeSpan.FromSeconds(1));

        var stamp = Stamp.Decide(counter, now, TimeSpan.FromSeconds(60), Never, hasPeer: true).Stamp!;
        var stored = stamp.Complete(RunningTime.Zero);

        Assert.Equal(CorroborationSource.WithinBound, stamp.Corroborated);
        Assert.Equal(counter.NextSequence, stored.NextSequence);
        Assert.Equal(counter.LastHlc, stored.LastHlc);
        Assert.Equal(new Corroboration(now.WallClock, now.Monotonic), stored.LastCorroboration);
        Assert.Equal(new Corroboration(now.WallClock, now.Monotonic), stored.AcceptedWhenBootBegan);
    }

    [Fact]
    public void A_stamp_whose_hlc_was_handed_out_stores_it_even_when_no_change_was_logged()
    {
        var counter = Counter(next: 5, last: Hlc(WallMs, 3));
        var stamp = Stamp.Decide(counter, Now(Wall, TimeSpan.FromSeconds(10)), TimeSpan.FromSeconds(60), Never, hasPeer: true).Stamp!;

        var handedOut = stamp.Hlc;
        var stored = stamp.Complete(RunningTime.Zero);

        Assert.Equal(handedOut, stored.LastHlc);
        Assert.Equal(counter.NextSequence, stored.NextSequence);
        var next = Stamp.Decide(stored, Now(Wall, TimeSpan.FromSeconds(10)), TimeSpan.FromSeconds(60), Never, hasPeer: true).Stamp!;
        Assert.True(next.Hlc > handedOut, "T-3: no two transactions share an HLC.");
    }

    [Fact]
    public void A_corroboration_later_in_the_boot_does_not_move_the_time_accepted_when_it_began()
    {
        var accepted = Counter(next: 1, last: null).Accepted(Now(Wall, TimeSpan.Zero));

        var corroborated = accepted.Corroborated(Now(Wall.AddMinutes(5), TimeSpan.FromMinutes(5)));

        Assert.Equal(accepted.AcceptedWhenBootBegan, corroborated.AcceptedWhenBootBegan);
        Assert.Equal(new Corroboration(Wall.AddMinutes(5), new MonotonicReading(Boot, TimeSpan.FromMinutes(5))), corroborated.LastCorroboration);
    }

    [Fact]
    public void A_stamp_is_refused_before_adoption_on_a_jump_and_when_the_logical_counter_would_overflow()
    {
        var bound = TimeSpan.FromSeconds(60);
        var now = Now(Wall, TimeSpan.FromSeconds(10));

        Assert.Equal(StampRefusal.NotAdopted, Stamp.Decide(Counter(1, null) with { Incarnation = null }, now, bound, Never, true).Refusal);
        Assert.Equal(StampRefusal.ClockJumped, Stamp.Decide(Counter(1, Hlc(WallMs)), now with { WallClock = Wall.AddMinutes(2) }, bound, Never, true).Refusal);
        Assert.Equal(StampRefusal.LogicalCounterExhausted, Stamp.Decide(Counter(1, Hlc(WallMs, uint.MaxValue)), now, bound, Never, true).Refusal);
    }

    private static SiteCounter Counter(long next, Hlc? last) => new()
    {
        Site = SiteLow,
        Incarnation = IncarnationLow,
        NextSequence = new Sequence(next),
        LastHlc = last,
        LastHlcBoot = last is null ? null : Boot,
        LastHlcBootClock = last is null ? null : TimeSpan.FromSeconds(10),
        RunTime = RunningTime.Zero,
    };

    private static ClockNow Now(DateTimeOffset wall, TimeSpan sinceBoot) => new(wall, new MonotonicReading(Boot, sinceBoot));

    private static bool Never() => throw new InvalidOperationException("The flag must not be read here.");
}
