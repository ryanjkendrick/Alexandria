using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_8;

// Rule T-5 (an origin does not stamp a write from a jumped clock), cases C-003 (a jump while
// running) and C-005 (reboots, with and without corroboration, and a service restart). Both pass
// at P0-8: these tests create only projects, read only the log, the replication state and the
// alerts, and none makes an exchange. A corroboration by the peer's clock needs an exchange and is
// case C-119 (CorroborationTests). The worked example of C-003 is in Spec/Support/Examples.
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
        await CreateProject(w, w.A, "setup");
        var before = await Snapshot(w, w.A);

        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromMilliseconds(jumpMilliseconds)));
        var outcome = await w.Act(new CreateProject(w.A, w.Admin, "after", "After the jump"));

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
        await CreateProject(w, w.A, "setup");

        await w.Clock(w.A, passage == "Suspend" ? new ClockStep.Suspend(TwoHours) : new ClockStep.Elapse(TwoHours));
        var before = await Snapshot(w, w.A);
        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromSeconds(jumpSeconds)));
        var outcome = await w.Act(new CreateProject(w.A, w.Admin, "after", "After the passage"));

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
    public async Task C003_the_guard_is_not_latched_and_the_site_writes_again_once_its_clock_is_put_right()
    {
        await using var w = await SpecWorld.TwoSites();
        await CreateProject(w, w.A, "setup");
        var before = await Snapshot(w, w.A);

        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromMinutes(2)));
        var refused = await w.Act(new CreateProject(w.A, w.Admin, "jumped", "Jumped"));
        await AssertRefusedKeepingNothing(w, w.A, refused, ReadOnlyReason.ClockJumped, AlertKind.ClockJumped, before);

        await w.Clock(w.A, new ClockStep.JumpWallClock(-TimeSpan.FromMinutes(2)));
        (await w.Act(new CreateProject(w.A, w.Admin, "put-right", "Put right"))).AssertCommitted("a write once the clock is put right");
        Assert.Null((await w.Replication(w.A)).ReadOnly);
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.ClockJumped);
    }

    [CaseFact("C-003", "T-5")]
    public async Task C003_a_backward_jump_needs_no_guard_and_the_hlc_continues_from_its_last_value_on_the_logical_counter()
    {
        await using var w = await SpecWorld.TwoSites();
        var first = await CreateProject(w, w.A, "before");

        await w.Clock(w.A, new ClockStep.JumpWallClock(-TimeSpan.FromHours(1)));
        var second = await CreateProject(w, w.A, "after");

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
        await CreateProject(w, w.A, "setup");
        await w.Cut(w.A, w.B);

        await w.RebootWhileOtherRuns(w.A, w.B, TwoHours, operatingSystemSynchronised: true);

        // No write comes between the acceptance and this one, so it also shows that after a reboot
        // whose time is accepted the guard measures from the accepted time: measured from the last
        // HLC, two hours behind, the write would be refused as a jump.
        await AssertCorroboratedNow(w, w.A);
        (await w.Act(new CreateProject(w.A, w.Admin, "after", "After the reboot"))).AssertCommitted();
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.ClockUncorroborated);
    }

    [CaseTheory("C-005", "T-5")]
    [InlineData(30_000, false)]
    [InlineData(60_000, false)]
    [InlineData(60_001, true)]
    public async Task C005_after_a_reboot_a_wall_clock_no_further_ahead_of_the_last_hlc_than_the_bound_is_accepted_without_corroboration(
        int downtimeMilliseconds, bool refused)
    {
        await using var w = await SpecWorld.TwoSites();
        await CreateProject(w, w.A, "setup");
        await w.Cut(w.A, w.B);

        await w.RebootWhileOtherRuns(w.A, w.B, TimeSpan.FromMilliseconds(downtimeMilliseconds), operatingSystemSynchronised: false);
        var before = await Snapshot(w, w.A);
        var outcome = await w.Act(new CreateProject(w.A, w.Admin, "after", "After the reboot"));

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
        await CreateProject(w, w.A, "setup");
        await w.Cut(w.A, w.B);

        // Idle for ten minutes, then a reboot of thirty seconds: the wall clock is 10.5 minutes ahead of
        // the last HLC, though only thirty seconds ahead of where it stood before the reboot.
        await w.Elapse(TimeSpan.FromMinutes(10));
        await w.RebootWhileOtherRuns(w.A, w.B, TimeSpan.FromSeconds(30), operatingSystemSynchronised: false);
        var before = await Snapshot(w, w.A);
        var outcome = await w.Act(new CreateProject(w.A, w.Admin, "after", "After the reboot"));

        await AssertRefusedKeepingNothing(w, w.A, outcome, ReadOnlyReason.ClockUncorroborated, AlertKind.ClockUncorroborated, before);
    }

    [CaseFact("C-005", "T-5")]
    public async Task C005_a_rebooted_time_that_awaits_corroboration_is_accepted_once_the_wall_clock_is_set_back_within_the_bound()
    {
        await using var w = await SpecWorld.TwoSites();
        await CreateProject(w, w.A, "setup");
        await w.Cut(w.A, w.B);

        await w.RebootWhileOtherRuns(w.A, w.B, TwoHours, operatingSystemSynchronised: false);
        (await w.Act(new CreateProject(w.A, w.Admin, "uncorroborated", "Uncorroborated")))
            .AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated);

        // Back to thirty seconds ahead of the last HLC.
        await w.Clock(w.A, new ClockStep.JumpWallClock(-(TwoHours - TimeSpan.FromSeconds(30))));
        (await w.Act(new CreateProject(w.A, w.Admin, "put-right", "Put right"))).AssertCommitted("a write once the clock is within the bound");
    }

    [CaseFact("C-005", "T-5")]
    public async Task C005_a_site_with_no_peer_accepts_a_rebooted_time_beyond_the_bound_and_logs_an_audit_event()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        await CreateProject(w, w.A, "setup");
        var before = (await w.Log(w.A)).Changes.Select(c => c.Ref.Id).ToHashSet();

        await w.Clock(w.A, new ClockStep.Reboot(TwoHours, OperatingSystemSynchronised: false));
        var write = await w.Act(new CreateProject(w.A, w.Admin, "after", "After the reboot"));

        write.AssertCommitted("a write at a site with no peer, after a reboot beyond the bound");
        var logged = (await w.Log(w.A)).Changes.Where(c => !before.Contains(c.Ref.Id)).ToList();
        Assert.Contains(logged, c => c.Envelope.Type == new ChangeType(EntityKind.AuditEvent, OperationKind.Create));
        await AssertCorroboratedNow(w, w.A);
    }

    [CaseFact("C-005", "T-5")]
    public async Task C005_while_a_time_awaits_corroboration_the_flag_is_read_at_each_write_and_once_a_time_is_accepted_a_change_of_it_does_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        await CreateProject(w, w.A, "setup");
        await w.Cut(w.A, w.B);
        await w.RebootWhileOtherRuns(w.A, w.B, TwoHours, operatingSystemSynchronised: false);
        (await w.Act(new CreateProject(w.A, w.Admin, "uncorroborated", "Uncorroborated")))
            .AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated);

        await w.Clock(w.A, new ClockStep.SetOperatingSystemSynchronised(true));
        (await w.Act(new CreateProject(w.A, w.Admin, "flag-on", "Flag on"))).AssertCommitted("a write once the flag reports the clock synchronised");
        await AssertCorroboratedNow(w, w.A);
        var accepted = (await w.Replication(w.A)).Clocks;

        // Once a time is accepted the flag is not read again until the next reboot: with it off, the
        // next write still commits.
        await w.Clock(w.A, new ClockStep.SetOperatingSystemSynchronised(false));
        await w.Elapse(w.A, TimeSpan.FromMinutes(1));
        (await w.Act(new CreateProject(w.A, w.Admin, "later", "Later"))).AssertCommitted("a write with the flag off after a time was accepted");
        var now = (await w.Replication(w.A)).Clocks;
        Assert.Equal(accepted.LastCorroboratedWallClock, now.LastCorroboratedWallClock);
        Assert.Equal(accepted.LastCorroboratedSinceBoot, now.LastCorroboratedSinceBoot);
    }

    [CaseFact("C-005", "T-5")]
    public async Task C005_once_a_rebooted_time_is_accepted_the_flag_is_not_read_again_and_a_later_jump_is_refused_as_a_jump()
    {
        await using var w = await SpecWorld.TwoSites();
        await CreateProject(w, w.A, "setup");
        await w.Cut(w.A, w.B);
        await w.RebootWhileOtherRuns(w.A, w.B, TwoHours, operatingSystemSynchronised: true);
        (await w.Act(new CreateProject(w.A, w.Admin, "accepted", "Accepted"))).AssertCommitted();
        var before = await Snapshot(w, w.A);

        // The flag is still on, and is not read again: the jump is judged as a jump.
        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromMinutes(2)));
        var outcome = await w.Act(new CreateProject(w.A, w.Admin, "jumped", "Jumped"));

        await AssertRefusedKeepingNothing(w, w.A, outcome, ReadOnlyReason.ClockJumped, AlertKind.ClockJumped, before);
    }

    [CaseFact("C-005", "T-5")]
    public async Task C005_a_service_restart_within_one_boot_keeps_the_elapsed_time_evidence_and_needs_no_corroboration()
    {
        await using var w = await SpecWorld.TwoSites();
        await CreateProject(w, w.A, "setup");
        await w.Cut(w.A, w.B);
        await w.Clock(w.A, new ClockStep.SetOperatingSystemSynchronised(false));

        await w.RestartServiceWhileOtherRuns(w.A, w.B, TwoHours);

        (await w.Act(new CreateProject(w.A, w.Admin, "after", "After the restart"))).AssertCommitted();
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.ClockUncorroborated);
    }

    [CaseFact("C-005", "T-5")]
    public async Task C005_a_service_restart_is_no_corroboration_and_leaves_the_readings_taken_at_the_last_one()
    {
        await using var w = await SpecWorld.TwoSites();
        await CreateProject(w, w.A, "setup");
        await w.Cut(w.A, w.B);
        var before = (await w.Replication(w.A)).Clocks;

        await w.RestartServiceWhileOtherRuns(w.A, w.B, TwoHours);

        var after = (await w.Replication(w.A)).Clocks;
        Assert.Equal(before.LastCorroboratedWallClock, after.LastCorroboratedWallClock);
        Assert.Equal(before.LastCorroboratedSinceBoot, after.LastCorroboratedSinceBoot);
    }

    [CaseFact("C-005", "T-5")]
    public async Task C005_a_jump_after_a_service_restart_is_refused_as_a_jump()
    {
        await using var w = await SpecWorld.TwoSites();
        await CreateProject(w, w.A, "setup");

        await w.RestartServiceWhileOtherRuns(w.A, w.B, TwoHours);
        var before = await Snapshot(w, w.A);
        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromHours(1)));
        var outcome = await w.Act(new CreateProject(w.A, w.Admin, "after", "After the jump"));

        await AssertRefusedKeepingNothing(w, w.A, outcome, ReadOnlyReason.ClockJumped, AlertKind.ClockJumped, before);
    }

    // ---- Helpers ---------------------------------------------------------------------------

    internal sealed record Before(ChangeLogState Log, Hlc? LastHlc);

    private static Task<WriteOutcome<EntityRef>> CreateProject(SpecWorld w, SiteRef site, string key) =>
        w.ActAssertCommitted(new CreateProject(site, w.Admin, key, key));

    internal static async Task<Before> Snapshot(SpecWorld w, SiteRef site) =>
        new(await w.Log(site), (await w.Replication(site)).LastHlc);

    // T-5: the site refuses the write and raises an alert; the refused write keeps nothing and
    // stamps nothing.
    internal static async Task AssertRefusedKeepingNothing<T>(
        SpecWorld w, SiteRef site, WriteOutcome<T> outcome, ReadOnlyReason reason, AlertKind alert, Before before)
    {
        outcome.AssertRefused(RefusalKind.ReadOnly, reason);
        var replication = await w.Replication(site);
        Assert.Equal(reason, replication.ReadOnly);
        (await w.Report(site)).AssertAlertActive(alert);
        Assert.Equal(before.Log, await w.Log(site));
        Assert.Equal(before.LastHlc, replication.LastHlc);
    }

    // T-5: corroboration is an event that keeps the wall-clock and suspend-counting readings taken then.
    internal static async Task AssertCorroboratedNow(SpecWorld w, SiteRef site)
    {
        var clocks = (await w.Replication(site)).Clocks;
        Assert.Equal(clocks.WallClock, clocks.LastCorroboratedWallClock);
        Assert.Equal(clocks.SinceBootIncludingSuspend, clocks.LastCorroboratedSinceBoot);
    }
}
