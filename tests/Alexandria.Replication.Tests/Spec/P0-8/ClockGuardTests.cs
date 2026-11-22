using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_8;

// Rule T-5 (an origin does not stamp a write from a jumped clock), cases C-003 (a jump while
// running) and C-005 (reboots, with and without corroboration, and a service restart). The worked
// example of C-003 is in Spec/Support/Examples; these tests stand beside it.
public sealed class ClockGuardTests
{
    private static readonly TimeSpan TwoHours = TimeSpan.FromHours(2);

    // ---- C-003: a jump while running -------------------------------------------------------

    [CaseTheory("C-003", "T-5")]
    [InlineData(60_000, false)]
    [InlineData(60_001, true)]
    public async Task C003_a_wall_clock_exactly_the_skew_bound_ahead_is_accepted_and_one_millisecond_more_is_refused(int jumpMilliseconds, bool refused)
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var before = await Snapshot(w, w.A);

        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromMilliseconds(jumpMilliseconds)));
        var outcome = await w.Act(new UpdatePage(w.A, w.Admin, page) { Title = "after the jump" });

        if (refused)
        {
            await AssertRefusedKeepingNothing(w, w.A, outcome, ReadOnlyReason.ClockJumped, AlertKind.ClockJumped, before);
        }
        else
        {
            outcome.AssertCommitted("a write from a clock no more than the bound ahead");
            (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.ClockJumped);
        }
    }

    [CaseTheory("C-003", "T-5")]
    [InlineData("Elapse", 30, false)]
    [InlineData("Suspend", 30, false)]
    [InlineData("Elapse", 120, true)]
    [InlineData("Suspend", 120, true)]
    public async Task C003_the_jump_is_measured_from_the_last_hlc_plus_the_time_elapsed_on_a_clock_that_counts_suspend(
        string passage, int jumpSeconds, bool refused)
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;

        await w.Clock(w.A, passage == "Suspend" ? new ClockStep.Suspend(TwoHours) : new ClockStep.Elapse(TwoHours));
        var before = await Snapshot(w, w.A);
        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromSeconds(jumpSeconds)));
        var outcome = await w.Act(new UpdatePage(w.A, w.Admin, page) { Title = "after the passage" });

        if (refused)
        {
            await AssertRefusedKeepingNothing(w, w.A, outcome, ReadOnlyReason.ClockJumped, AlertKind.ClockJumped, before);
        }
        else
        {
            outcome.AssertCommitted($"a write after {passage} of two hours and a jump within the bound");
        }
    }

    [CaseFact("C-003", "T-5")]
    public async Task C003_a_backward_jump_needs_no_guard_and_the_hlc_continues_from_its_last_value_on_the_logical_counter()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var first = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "before" });

        await w.Clock(w.A, new ClockStep.JumpWallClock(-TimeSpan.FromHours(1)));
        var second = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "after" });

        var a = first.Hlc!.Value;
        var b = second.Hlc!.Value;
        Assert.True(b > a, "T-5: after a backward jump the HLC still follows commit order.");
        Assert.Equal(a.PhysicalMilliseconds, b.PhysicalMilliseconds);
        Assert.True(b.Logical > a.Logical, "T-5: the HLC continues from its last value on the logical counter.");
        Assert.Null((await w.Replication(w.A)).ReadOnly);
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.ClockJumped);
    }

    // ---- C-005: reboots and a service restart ----------------------------------------------

    [CaseFact("C-005", "T-5")]
    public async Task C005_a_reboot_beyond_the_bound_is_accepted_when_the_operating_system_reports_its_clock_synchronised()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Cut(w.A, w.B);

        await w.RebootWhileOtherRuns(w.A, w.B, TwoHours, operatingSystemSynchronised: true);

        await AssertCorroboratedNow(w, w.A);
        (await w.Act(new UpdatePage(w.A, w.Admin, page) { Title = "after the reboot" })).AssertCommitted();
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.ClockUncorroborated);
    }

    [CaseFact("C-005", "T-5")]
    public async Task C005_a_reboot_beyond_the_bound_that_nothing_corroborates_refuses_writes_until_the_peers_clock_agrees()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Cut(w.A, w.B);

        await w.RebootWhileOtherRuns(w.A, w.B, TwoHours, operatingSystemSynchronised: false);
        var before = await Snapshot(w, w.A);
        var refused = await w.Act(new UpdatePage(w.A, w.Admin, page) { Title = "uncorroborated" });
        await AssertRefusedKeepingNothing(w, w.A, refused, ReadOnlyReason.ClockUncorroborated, AlertKind.ClockUncorroborated, before);

        await w.Heal(w.A, w.B);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);

        await AssertCorroboratedNow(w, w.A);
        (await w.Act(new UpdatePage(w.A, w.Admin, page) { Title = "corroborated by the peer" })).AssertCommitted();
        await w.AssertFreshOk(w.A, w.B);
    }

    [CaseFact("C-005", "T-5")]
    public async Task C005_a_peer_whose_clock_disagrees_by_more_than_the_bound_does_not_corroborate_a_rebooted_time()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Cut(w.A, w.B);

        // A is down for two hours while B's clock stands still, so B's clock is two hours behind A's.
        await w.Clock(w.A, new ClockStep.Reboot(TwoHours, OperatingSystemSynchronised: false));
        await w.Heal(w.A, w.B);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Act(new UpdatePage(w.A, w.Admin, page) { Title = "the peer disagrees" }))
            .AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated);

        await w.Elapse(w.B, TwoHours);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await AssertCorroboratedNow(w, w.A);
        (await w.Act(new UpdatePage(w.A, w.Admin, page) { Title = "the peer agrees" })).AssertCommitted();
    }

    [CaseTheory("C-005", "T-5")]
    [InlineData(30_000, false)]
    [InlineData(60_000, false)]
    [InlineData(60_001, true)]
    public async Task C005_after_a_reboot_a_wall_clock_no_further_ahead_of_the_last_hlc_than_the_bound_is_accepted_without_corroboration(
        int downtimeMilliseconds, bool refused)
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Cut(w.A, w.B);

        await w.RebootWhileOtherRuns(w.A, w.B, TimeSpan.FromMilliseconds(downtimeMilliseconds), operatingSystemSynchronised: false);
        var before = await Snapshot(w, w.A);
        var outcome = await w.Act(new UpdatePage(w.A, w.Admin, page) { Title = "after the reboot" });

        if (refused)
        {
            await AssertRefusedKeepingNothing(w, w.A, outcome, ReadOnlyReason.ClockUncorroborated, AlertKind.ClockUncorroborated, before);
        }
        else
        {
            outcome.AssertCommitted("a write after a reboot within the bound");
            await AssertCorroboratedNow(w, w.A);
        }
    }

    [CaseFact("C-005", "T-5")]
    public async Task C005_after_a_reboot_the_time_is_judged_against_the_last_hlc_not_against_the_wall_clock_before_the_reboot()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Cut(w.A, w.B);

        // Idle for ten minutes, then a reboot of thirty seconds: the wall clock is 10.5 minutes ahead of
        // the last HLC, though only thirty seconds ahead of where it stood before the reboot.
        await w.Elapse(TimeSpan.FromMinutes(10));
        await w.RebootWhileOtherRuns(w.A, w.B, TimeSpan.FromSeconds(30), operatingSystemSynchronised: false);
        var before = await Snapshot(w, w.A);
        var outcome = await w.Act(new UpdatePage(w.A, w.Admin, page) { Title = "after the reboot" });

        await AssertRefusedKeepingNothing(w, w.A, outcome, ReadOnlyReason.ClockUncorroborated, AlertKind.ClockUncorroborated, before);
    }

    [CaseFact("C-005", "T-5")]
    public async Task C005_a_site_with_no_peer_accepts_a_rebooted_time_beyond_the_bound_with_an_audit_event()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;

        await w.Clock(w.A, new ClockStep.Reboot(TwoHours, OperatingSystemSynchronised: false));

        (await w.Act(new UpdatePage(w.A, w.Admin, page) { Title = "after the reboot" })).AssertCommitted();
        var siteA = (await w.Replication(w.A)).Site;
        Assert.Contains((await w.Registers(w.A)).AuditEvents.Values, e => e.Action == AuditActions.ClockAcceptedWithoutPeer && e.Site == siteA);
        await AssertCorroboratedNow(w, w.A);
    }

    [CaseFact("C-005", "T-5")]
    public async Task C005_a_service_restart_within_one_boot_keeps_the_elapsed_time_evidence_and_needs_no_corroboration()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Cut(w.A, w.B);
        await w.Clock(w.A, new ClockStep.SetOperatingSystemSynchronised(false));

        await w.RestartServiceWhileOtherRuns(w.A, w.B, TwoHours);

        (await w.Act(new UpdatePage(w.A, w.Admin, page) { Title = "after the restart" })).AssertCommitted();
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.ClockUncorroborated);
    }

    [CaseFact("C-005", "T-5")]
    public async Task C005_a_jump_after_a_service_restart_is_refused_as_a_jump()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;

        await w.RestartServiceWhileOtherRuns(w.A, w.B, TwoHours);
        var before = await Snapshot(w, w.A);
        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromHours(1)));
        var outcome = await w.Act(new UpdatePage(w.A, w.Admin, page) { Title = "after the jump" });

        await AssertRefusedKeepingNothing(w, w.A, outcome, ReadOnlyReason.ClockJumped, AlertKind.ClockJumped, before);
    }

    [CaseFact("C-005", "T-5")]
    public async Task C005_the_operating_systems_flag_is_read_at_a_reboot_and_never_continuously()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Cut(w.A, w.B);
        await w.RebootWhileOtherRuns(w.A, w.B, TwoHours, operatingSystemSynchronised: false);
        (await w.Act(new UpdatePage(w.A, w.Admin, page) { Title = "uncorroborated" }))
            .AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated);

        await w.Clock(w.A, new ClockStep.SetOperatingSystemSynchronised(true));
        (await w.Act(new UpdatePage(w.A, w.Admin, page) { Title = "flag changed while running" }))
            .AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated);

        await w.Clock(w.A, new ClockStep.Reboot(TimeSpan.Zero, OperatingSystemSynchronised: true));
        await AssertCorroboratedNow(w, w.A);
        (await w.Act(new UpdatePage(w.A, w.Admin, page) { Title = "flag read at the next reboot" })).AssertCommitted();
    }

    // ---- Helpers ---------------------------------------------------------------------------

    private sealed record Before(ChangeLogState Log, Hlc? LastHlc);

    private static async Task<Before> Snapshot(SpecWorld w, SiteRef site) =>
        new(await w.Log(site), (await w.Replication(site)).LastHlc);

    // T-5: the site refuses to write, goes read-only and raises an alert; the refused write keeps
    // nothing and stamps nothing.
    private static async Task AssertRefusedKeepingNothing(
        SpecWorld w, SiteRef site, WriteOutcome<Done> outcome, ReadOnlyReason reason, AlertKind alert, Before before)
    {
        outcome.AssertRefused(RefusalKind.ReadOnly, reason);
        var replication = await w.Replication(site);
        Assert.Equal(reason, replication.ReadOnly);
        (await w.Report(site)).AssertAlertActive(alert);
        Assert.Equal(before.Log, await w.Log(site));
        Assert.Equal(before.LastHlc, replication.LastHlc);
    }

    // T-5: corroboration is an event that keeps the wall-clock and suspend-counting readings taken then.
    private static async Task AssertCorroboratedNow(SpecWorld w, SiteRef site)
    {
        var clocks = (await w.Replication(site)).Clocks;
        Assert.Equal(clocks.WallClock, clocks.LastCorroboratedWallClock);
        Assert.Equal(clocks.SinceBootIncludingSuspend, clocks.LastCorroboratedSinceBoot);
    }
}
