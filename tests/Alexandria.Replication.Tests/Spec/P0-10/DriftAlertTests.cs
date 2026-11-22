using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_10;

// Rule T-8, case C-071, and the rule tests of T-8 beyond it, attached to C-071 (the only case that
// lists T-8). Two conditions with different triggers: an HLC, the site's own or a received one, ahead
// of the site's wall clock by more than the bound (raised where the HLC runs ahead, naming the stream
// that is ahead), and the wall clock parted from the suspend-counting monotonic clock by more than the
// bound since the last corroboration (T-5), whatever the operating system's flag says meanwhile. The
// tests cover the slowly gaining clock of the case, each condition exactly at the bound and one
// millisecond past it, which site raises which, parting in both directions and from the readings of
// the first start, when each clears (it stands only while it holds: wall time catching up, a clock
// that comes back, a corroboration by a reboot or by the peer's agreeing clock), a suspend, the
// accepted skew after an override, that nothing is refused, and the stated blind spot of two clocks
// moving together.
public sealed class DriftAlertTests
{
    private static readonly TimeSpan Bound = new ReplicationSettings().SkewBound;
    private static readonly TimeSpan Step = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Gain = TimeSpan.FromSeconds(50);
    private const int WritesBetweenGains = 60;
    private const int Gains = 4;

    [CaseFact("C-071", "T-8")]
    public async Task C071_a_clock_gaining_fifty_seconds_every_three_minutes_is_accepted_at_every_step_and_the_drift_alert_fires_at_both_sites()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var writes = 0;
        DateTimeOffset? readingsAtLastAgreement = null;

        for (var gain = 1; gain <= Gains; gain++)
        {
            for (var i = 0; i < WritesBetweenGains; i++)
            {
                await w.Elapse(Step);
                await WriteAtAAndSettleAssertNothingDeferred(w, page, ++writes);
            }

            if (gain == 2)
            {
                readingsAtLastAgreement = (await w.Replication(w.A)).Clocks.LastCorroboratedWallClock;
            }

            await w.Clock(w.A, new ClockStep.JumpWallClock(Gain));
            await WriteAtAAndSettleAssertNothingDeferred(w, page, ++writes);

            var drift = Gain * gain;
            var atA = await w.Replication(w.A);
            var reportA = await w.Report(w.A);
            var reportB = await w.Report(w.B);
            reportA.AssertNoActiveAlert(AlertKind.HlcAheadOfWallClock);
            reportB.AssertNoActiveAlert(AlertKind.WallClockParted);

            if (gain == 1)
            {
                // Drift 50 s: B's HLC is not more than the bound ahead, and B's clock still agrees
                // with A's within the bound, so every exchange re-takes A's readings (T-5).
                reportB.AssertNoActiveAlert(AlertKind.HlcAheadOfWallClock);
                reportA.AssertNoActiveAlert(AlertKind.WallClockParted);
                Assert.Equal(atA.Clocks.WallClock, atA.Clocks.LastCorroboratedWallClock);
                continue;
            }

            // Drift 100 s and more: B's HLC, carried by A's changes, is ahead of B's wall clock.
            var aheadAtB = reportB.AssertAlertActive(AlertKind.HlcAheadOfWallClock);
            Assert.Contains(aheadAtB, alert => alert.Origin == siteA && alert.Figure > Bound);
            Assert.Equal(drift, reportB.HlcAheadOfWallClock);

            // B's clock no longer agrees with A's, so A is corroborated no more.
            Assert.Equal(readingsAtLastAgreement, atA.Clocks.LastCorroboratedWallClock);
            if (gain == 2)
            {
                // Parted by 50 s since the readings taken at a drift of 50 s: not yet past the bound.
                reportA.AssertNoActiveAlert(AlertKind.WallClockParted);
            }
            else
            {
                var parted = reportA.AssertAlertActive(AlertKind.WallClockParted);
                Assert.Contains(parted, alert => alert.Figure > Bound);
            }
        }

        (await w.Report(w.A)).AssertAlertActive(AlertKind.WallClockParted);
        (await w.Report(w.B)).AssertAlertActive(AlertKind.HlcAheadOfWallClock);
    }

    [CaseFact("C-071", "T-8")]
    public async Task C071_a_receivers_hlc_exactly_the_bound_ahead_of_its_wall_clock_raises_nothing_and_one_millisecond_more_raises_the_alert_naming_the_stream()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;

        await w.Skew(w.A, Bound);
        var a1 = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "1" })).Last();
        (await w.Pull(w.B, w.A)).Got(a1).AssertDisposition(ChangeDisposition.Applied, "setup: a write exactly the bound ahead at B");
        AssertSetup(await HlcAheadOfWallClock(w, w.B) == Bound, "B's HLC exactly the bound ahead of its wall clock");
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.HlcAheadOfWallClock);

        await w.Elapse(w.A, TimeSpan.FromMilliseconds(1));
        var a2 = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "2" })).Last();
        (await w.Pull(w.B, w.A)).Got(a2).AssertDisposition(ChangeDisposition.Applied, "setup: a write 1 ms past B's last HLC");
        AssertSetup(await HlcAheadOfWallClock(w, w.B) == Bound + TimeSpan.FromMilliseconds(1), "B's HLC 1 ms more than the bound ahead");

        var reportB = await w.Report(w.B);
        Assert.Contains(reportB.AssertAlertActive(AlertKind.HlcAheadOfWallClock), alert => alert.Origin == siteA);
        Assert.Equal(Bound + TimeSpan.FromMilliseconds(1), reportB.HlcAheadOfWallClock);
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.HlcAheadOfWallClock);
    }

    [CaseFact("C-071", "T-8")]
    public async Task C071_the_alert_for_an_hlc_ahead_clears_once_the_wall_clock_has_caught_up_to_exactly_the_bound()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();

        await w.Skew(w.A, Bound);
        var a1 = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "1" })).Last();
        (await w.Pull(w.B, w.A)).Got(a1).AssertDisposition(ChangeDisposition.Applied, "setup: a write exactly the bound ahead at B");
        await w.Elapse(w.A, TimeSpan.FromSeconds(30));
        var a2 = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "2" })).Last();
        (await w.Pull(w.B, w.A)).Got(a2).AssertDisposition(ChangeDisposition.Applied, "setup: a write 30 s past B's last HLC");
        (await w.Report(w.B)).AssertAlertActive(AlertKind.HlcAheadOfWallClock);

        // A writes no more; time passes at both, and the sites exchange.
        await w.Elapse(TimeSpan.FromMilliseconds(29_999));
        await w.Settle();
        AssertSetup(await HlcAheadOfWallClock(w, w.B) == Bound + TimeSpan.FromMilliseconds(1), "B's HLC 1 ms more than the bound ahead");
        (await w.Report(w.B)).AssertAlertActive(AlertKind.HlcAheadOfWallClock);

        await w.Elapse(TimeSpan.FromMilliseconds(1));
        await w.Settle();
        AssertSetup(await HlcAheadOfWallClock(w, w.B) == Bound, "B's HLC exactly the bound ahead");
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.HlcAheadOfWallClock);
    }

    [CaseFact("C-071", "T-8")]
    public async Task C071_a_sites_own_hlc_ahead_of_its_wall_clock_after_a_backward_jump_raises_the_alert_there_and_not_at_the_peer()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;

        await w.Clock(w.A, new ClockStep.JumpWallClock(-TimeSpan.FromMinutes(2)));
        var a = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "after the jump back" })).Last();

        var reportA = await w.Report(w.A);
        Assert.Contains(reportA.AssertAlertActive(AlertKind.HlcAheadOfWallClock), alert => alert.Origin == siteA);
        Assert.Equal(TimeSpan.FromMinutes(2), reportA.HlcAheadOfWallClock);

        // The settle took A's readings; the wall clock then went back: parting counts in both directions.
        Assert.Contains(reportA.AssertAlertActive(AlertKind.WallClockParted), alert => alert.Figure > Bound);

        (await w.Pull(w.B, w.A)).Got(a).AssertDisposition(ChangeDisposition.Applied, "A's write at B, not ahead of B's wall clock");
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.HlcAheadOfWallClock);
    }

    [CaseFact("C-071", "T-8")]
    public async Task C071_a_wall_clock_parted_exactly_the_bound_raises_nothing_one_millisecond_more_raises_the_alert_and_the_operating_systems_flag_does_not_clear_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Cut(w.A, w.B);

        // Small jumps, each accepted by T-5, with a write after each; no exchange corroborates.
        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromSeconds(30)));
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "1" });
        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromSeconds(30)));
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "2" });
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.WallClockParted);

        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromMilliseconds(1)));
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "3" });
        var reportA = await w.Report(w.A);
        Assert.Contains(reportA.AssertAlertActive(AlertKind.WallClockParted), alert => alert.Figure > Bound);
        reportA.AssertNoActiveAlert(AlertKind.HlcAheadOfWallClock);

        // The flag is read at a reboot and at first start only; changing it clears nothing.
        await w.Clock(w.A, new ClockStep.SetOperatingSystemSynchronised(false));
        await w.Clock(w.A, new ClockStep.SetOperatingSystemSynchronised(true));
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "4: nothing is refused on this alert" });
        (await w.Report(w.A)).AssertAlertActive(AlertKind.WallClockParted);
    }

    [CaseFact("C-071", "T-8")]
    public async Task C071_the_alert_for_a_parted_wall_clock_clears_when_the_wall_clock_comes_back_without_a_corroboration()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        await w.Cut(w.A, w.B);
        var readings = (await w.Replication(w.A)).Clocks.LastCorroboratedWallClock;

        await PartByTwoAcceptedJumpsAssertCommitted(w, w.A, page);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.WallClockParted);

        await w.Clock(w.A, new ClockStep.JumpWallClock(-TimeSpan.FromSeconds(70)));
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "after the clock came back" });

        Assert.Equal(readings, (await w.Replication(w.A)).Clocks.LastCorroboratedWallClock);
        var reportA = await w.Report(w.A);
        reportA.AssertNoActiveAlert(AlertKind.WallClockParted);

        // A's own HLC, stamped before its clock came back, is now ahead of it: the first condition, naming A.
        Assert.Contains(reportA.AssertAlertActive(AlertKind.HlcAheadOfWallClock), alert => alert.Origin == siteA);
        Assert.Equal(TimeSpan.FromSeconds(70), reportA.HlcAheadOfWallClock);
    }

    [CaseFact("C-071", "T-8")]
    public async Task C071_a_site_measures_the_parting_of_its_wall_clock_from_the_readings_of_its_first_start_before_any_exchange()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Cut(w.A, w.B);
        var clocks = (await w.Replication(w.A)).Clocks;
        Assert.Equal(clocks.WallClock, clocks.LastCorroboratedWallClock);
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;

        await PartByTwoAcceptedJumpsAssertCommitted(w, w.A, page);

        Assert.Contains((await w.Report(w.A)).AssertAlertActive(AlertKind.WallClockParted), alert => alert.Figure > Bound);
    }

    [CaseFact("C-071", "T-8")]
    public async Task C071_a_suspend_longer_than_the_bound_does_not_part_the_wall_clock_from_the_clock_that_counts_suspend()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Cut(w.A, w.B);

        await w.Clock(w.A, new ClockStep.Suspend(TimeSpan.FromMinutes(10)));
        await w.Elapse(w.B, TimeSpan.FromMinutes(10));
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "after the suspend" });

        var reportA = await w.Report(w.A);
        reportA.AssertNoActiveAlert(AlertKind.WallClockParted);
        reportA.AssertNoActiveAlert(AlertKind.HlcAheadOfWallClock);
    }

    [CaseTheory("C-071", "T-8")]
    [InlineData("reboot")]
    [InlineData("peer agrees")]
    public async Task C071_the_alert_for_a_parted_wall_clock_clears_at_the_next_corroboration(string corroboration)
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Cut(w.A, w.B);
        var sites = corroboration == "peer agrees" ? new[] { w.A, w.B } : new[] { w.A };
        foreach (var site in sites)
        {
            await PartByTwoAcceptedJumpsAssertCommitted(w, site, page);
            (await w.Report(site)).AssertAlertActive(AlertKind.WallClockParted);
        }

        if (corroboration == "reboot")
        {
            // A time no further ahead of the last HLC than the bound is accepted after a reboot
            // without any source (T-5), and that acceptance is a corroboration.
            await w.Clock(w.A, new ClockStep.Reboot(TimeSpan.Zero, OperatingSystemSynchronised: false));
            await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "after the reboot" });
            (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.WallClockParted);
        }
        else
        {
            // Both clocks moved together: each exchange shows the peer agreeing, so both are corroborated.
            await w.Heal(w.A, w.B);
            var reports = await w.Settle();
            Assert.All(reports.SelectMany(r => r.Delivered), d => Assert.Null(d.Buffered));
            (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.WallClockParted);
            (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.WallClockParted);
        }
    }

    [CaseFact("C-071", "T-8")]
    public async Task C071_two_sites_whose_wall_clocks_move_together_raise_neither_condition()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();

        // Both follow one faulty source: 250 s gained, 50 s at a time, with traffic between.
        for (var i = 1; i <= 5; i++)
        {
            await w.ClockEverywhere(new ClockStep.JumpWallClock(Gain));
            await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = $"A {i}" });
            await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Position = $"B {i}" });
            var reports = await w.Settle();
            Assert.All(reports.SelectMany(r => r.Delivered), d => Assert.Null(d.Buffered));
        }

        foreach (var site in new[] { w.A, w.B })
        {
            var report = await w.Report(site);
            report.AssertNoActiveAlert(AlertKind.HlcAheadOfWallClock);
            report.AssertNoActiveAlert(AlertKind.WallClockParted);
        }

        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    [CaseFact("C-071", "T-8")]
    public async Task C071_skew_accepted_by_the_override_is_still_reported_at_the_receiver_naming_the_origin()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;

        await w.Skew(w.A, TimeSpan.FromHours(1));
        var a = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "an hour ahead" })).Last();
        (await w.Pull(w.B, w.A)).Got(a).AssertBuffered(BufferReason.ClockSkew, "setup: A's write at B");
        await w.ActAssertCommitted(new AcceptSkew(w.B, w.Admin, w.A));
        await w.Settle();

        var reportB = await w.Report(w.B);
        Assert.Contains(reportB.AssertAlertActive(AlertKind.HlcAheadOfWallClock), alert => alert.Origin == siteA);
        Assert.Equal(TimeSpan.FromHours(1), reportB.HlcAheadOfWallClock);
        Assert.True(
            (await w.Act(new UpdatePage(w.B, w.Admin, page) { Title = "nothing is refused on this alert" })).IsCommitted,
            "T-8: nothing is refused on the drift alert.");

        // A's time was accepted after its reboot, a corroboration, and its HLC is not ahead of its
        // own wall clock: the site with the fast clock raises neither condition.
        var reportA = await w.Report(w.A);
        reportA.AssertNoActiveAlert(AlertKind.HlcAheadOfWallClock);
        reportA.AssertNoActiveAlert(AlertKind.WallClockParted);
    }

    private static async Task WriteAtAAndSettleAssertNothingDeferred(SpecWorld w, EntityRef page, int number)
    {
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = $"step {number}" });
        var reports = await w.Settle();
        foreach (var delivered in reports.SelectMany(r => r.Delivered))
        {
            Assert.True(
                delivered.Buffered is null,
                $"T-8 rationale, C-071: each step of a slowly gaining clock is accepted while traffic is frequent, but write {number} was buffered for {delivered.Buffered}.");
        }
    }

    private static async Task PartByTwoAcceptedJumpsAssertCommitted(SpecWorld w, SiteRef site, EntityRef page)
    {
        await w.Clock(site, new ClockStep.JumpWallClock(TimeSpan.FromSeconds(35)));
        await w.ActAssertCommitted(new UpdatePage(site, w.Admin, page) { Title = $"{site} after 35 s" });
        await w.Clock(site, new ClockStep.JumpWallClock(TimeSpan.FromSeconds(35)));
        await w.ActAssertCommitted(new UpdatePage(site, w.Admin, page) { Title = $"{site} after 70 s" });
    }

    private static async Task<TimeSpan?> HlcAheadOfWallClock(SpecWorld w, SiteRef site)
    {
        var replication = await w.Replication(site);
        return replication.LastHlc is { } last
            ? TimeSpan.FromMilliseconds(last.PhysicalMilliseconds - replication.Clocks.WallClock.ToUnixTimeMilliseconds())
            : null;
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the clocks did not move as the test arranged.");
}
