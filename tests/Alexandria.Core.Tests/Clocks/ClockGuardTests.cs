using Alexandria.Core.Clocks;
using static Alexandria.Core.Tests.Types.TestValues;

namespace Alexandria.Core.Tests.Clocks;

// The clock-jump guard of T-5 as a pure function (P0-8). The specification tests show it through
// the simulation; these pin the edges and the reading of the operating system's flag.
public class ClockGuardTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(60);
    private static readonly BootId BootOne = new(Guid.Parse("b0000000-0000-0000-0000-000000000001"));
    private static readonly BootId BootTwo = new(Guid.Parse("b0000000-0000-0000-0000-000000000002"));
    private static readonly DateTimeOffset Wall = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(60_000, false)]
    [InlineData(60_001, true)]
    [InlineData(-3_600_000, false)]
    public void Within_a_boot_a_wall_clock_more_than_the_bound_ahead_of_the_last_hlc_plus_elapsed_time_is_a_jump(int aheadMs, bool refused)
    {
        var evidence = StampedAt(Wall, TimeSpan.FromMinutes(5));
        var now = new ClockNow(Wall + TimeSpan.FromHours(2) + TimeSpan.FromMilliseconds(aheadMs), new MonotonicReading(BootOne, TimeSpan.FromMinutes(5) + TimeSpan.FromHours(2)));

        var verdict = ClockGuard.Judge(evidence, now, Bound, Fails, hasPeer: true);

        Assert.Equal(refused ? ClockRefusal.Jumped : null, verdict.Refusal);
        Assert.Null(verdict.Corroborated);
    }

    [Fact]
    public void The_flag_is_not_read_while_the_boot_has_evidence_and_a_service_restart_keeps_it()
    {
        var reads = 0;
        var now = new ClockNow(Wall + TimeSpan.FromHours(2), new MonotonicReading(BootOne, TimeSpan.FromHours(2)));

        var verdict = ClockGuard.Judge(StampedAt(Wall, TimeSpan.Zero), now, Bound, () => ++reads > 0, hasPeer: true);

        Assert.Equal(ClockVerdict.Accepted, verdict);
        Assert.Equal(0, reads);
    }

    [Theory]
    [InlineData(60_000, true, true, null, null, CorroborationSource.WithinBound)]
    [InlineData(60_001, true, true, null, null, CorroborationSource.OperatingSystem)]
    [InlineData(60_001, false, true, true, null, CorroborationSource.PeerClock)]
    [InlineData(60_001, false, true, false, ClockRefusal.Uncorroborated, null)]
    [InlineData(60_001, false, false, null, null, CorroborationSource.NoPeer)]
    [InlineData(60_001, false, true, null, ClockRefusal.Uncorroborated, null)]
    public void After_a_reboot_a_time_beyond_the_bound_needs_the_flag_the_peers_clock_or_no_peer(
        int aheadMs, bool synchronised, bool hasPeer, bool? peerAgrees, ClockRefusal? refusal, CorroborationSource? source)
    {
        var now = new ClockNow(Wall + TimeSpan.FromMilliseconds(aheadMs), new MonotonicReading(BootTwo, TimeSpan.FromSeconds(1)));
        Func<bool>? peer = peerAgrees is { } agrees ? () => agrees : null;

        var verdict = ClockGuard.Judge(StampedAt(Wall, TimeSpan.FromHours(9)), now, Bound, () => synchronised, hasPeer, peer);

        Assert.Equal(refusal, verdict.Refusal);
        Assert.Equal(source, verdict.Corroborated);
    }

    [Fact]
    public void After_a_reboot_whose_time_was_accepted_the_guard_measures_from_the_time_accepted_when_the_boot_began()
    {
        var accepted = Wall + TimeSpan.FromHours(2);
        var evidence = new ClockEvidence(Hlc(Wall.ToUnixTimeMilliseconds()), new MonotonicReading(BootOne, TimeSpan.FromHours(1)),
            new Corroboration(accepted, new MonotonicReading(BootTwo, TimeSpan.FromSeconds(10))));

        var later = new ClockNow(accepted + TimeSpan.FromMinutes(3), new MonotonicReading(BootTwo, TimeSpan.FromSeconds(10) + TimeSpan.FromMinutes(3)));
        var jumped = later with { WallClock = later.WallClock + TimeSpan.FromMinutes(2) };

        Assert.Equal(ClockVerdict.Accepted, ClockGuard.Judge(evidence, later, Bound, Fails, hasPeer: true));
        Assert.Equal(ClockRefusal.Jumped, ClockGuard.Judge(evidence, jumped, Bound, Fails, hasPeer: true).Refusal);
    }

    [Fact]
    public void Within_a_boot_the_guard_measures_from_the_last_hlc_or_the_time_accepted_when_the_boot_began_whichever_puts_the_wall_clock_less_far_ahead()
    {
        // The last HLC was stamped a minute after the boot's time was accepted, from a wall clock set
        // back by 90 s: measured from the HLC the wall clock is 100 s ahead, from the accepted time 10 s.
        var acceptedWhenBootBegan = new Corroboration(Wall, new MonotonicReading(BootOne, TimeSpan.Zero));
        var evidence = new ClockEvidence(
            Hlc((Wall - TimeSpan.FromSeconds(30)).ToUnixTimeMilliseconds()), new MonotonicReading(BootOne, TimeSpan.FromSeconds(60)), acceptedWhenBootBegan);
        var now = new ClockNow(Wall + TimeSpan.FromSeconds(250), new MonotonicReading(BootOne, TimeSpan.FromSeconds(240)));

        Assert.Equal(ClockVerdict.Accepted, ClockGuard.Judge(evidence, now, Bound, Fails, hasPeer: true));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void A_jump_of_exactly_the_bound_is_accepted_whatever_fraction_of_a_millisecond_the_hlc_dropped(int extraMs, bool refused)
    {
        // Stamped at 0.7 ms past a millisecond, so the HLC holds the millisecond only; the monotonic
        // readings fall between milliseconds too. Then a jump of the bound, or the bound and 1 ms.
        var stampedAt = Wall + TimeSpan.FromTicks(7_000);
        var evidence = new ClockEvidence(Hlc(stampedAt.ToUnixTimeMilliseconds()), new MonotonicReading(BootOne, TimeSpan.FromTicks(3_000)), null);
        var elapsed = TimeSpan.FromHours(2) + TimeSpan.FromTicks(4_321);
        var now = new ClockNow(
            stampedAt + elapsed + Bound + TimeSpan.FromMilliseconds(extraMs),
            new MonotonicReading(BootOne, TimeSpan.FromTicks(3_000) + elapsed));

        Assert.Equal(refused ? ClockRefusal.Jumped : null, ClockGuard.Judge(evidence, now, Bound, Fails, hasPeer: true).Refusal);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void After_a_reboot_a_wall_clock_exactly_the_bound_ahead_of_the_last_hlc_is_accepted_at_any_fraction_of_a_millisecond(int extraMs, bool beyond)
    {
        var now = new ClockNow(
            Wall + Bound + TimeSpan.FromMilliseconds(extraMs) + TimeSpan.FromTicks(9_999),
            new MonotonicReading(BootTwo, TimeSpan.FromTicks(1)));

        var verdict = ClockGuard.Judge(StampedAt(Wall, TimeSpan.Zero), now, Bound, () => false, hasPeer: true);

        Assert.Equal(beyond ? ClockRefusal.Uncorroborated : null, verdict.Refusal);
    }

    [Fact]
    public void A_site_that_never_stamped_starts_for_the_first_time()
    {
        var verdict = ClockGuard.Judge(new ClockEvidence(null, null, null), new ClockNow(Wall, new MonotonicReading(BootOne, TimeSpan.Zero)), Bound, Fails, true);

        Assert.Equal(CorroborationSource.FirstStart, verdict.Corroborated);
    }

    [Theory]
    [InlineData(60_000, true)]
    [InlineData(-60_000, true)]
    [InlineData(60_001, false)]
    public void A_peer_clock_agrees_within_the_bound_the_bound_included(int differenceMs, bool agrees) =>
        Assert.Equal(agrees, ClockGuard.PeerClockAgrees(Wall, Wall + TimeSpan.FromMilliseconds(differenceMs), Bound));

    private static ClockEvidence StampedAt(DateTimeOffset wall, TimeSpan sinceBoot) =>
        new(Hlc(wall.ToUnixTimeMilliseconds()), new MonotonicReading(BootOne, sinceBoot), null);

    private static bool Fails() => throw new InvalidOperationException("The flag must not be read here.");
}
