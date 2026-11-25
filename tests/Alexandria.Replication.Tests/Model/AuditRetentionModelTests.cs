using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Model;

// Rule K-3 (b): activity audit events are removed at each site on its own schedule after the
// configured period (two years by default, taken as 730 days) and the peer's acknowledgement,
// with K-2 (the period must have passed on both clocks), K-4 (every registered peer) and
// decision 46 (a site in maintenance removes nothing). The retention job does it, after its purges.
// Administrative events are never removed. Nothing replicates the removal: the other site keeps its
// copy until its own job removes it.
public sealed class AuditRetentionModelTests
{
    private static readonly TimeSpan OneDayShort = TimeSpan.FromDays(729);
    private static readonly TimeSpan OneDayPast = TimeSpan.FromDays(731);

    // The event is written at A and acknowledged by B. 729 days later neither site's job removes it;
    // 731 days later A's job removes it at A and B still holds its copy, until B's own job removes it.
    [RuleFact("K-3", "K-2")]
    public async Task K3_an_activity_event_stays_a_day_short_of_the_period_and_goes_a_day_past_it_at_each_site_by_its_own_job()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var activity = (await w.ActAssertCommitted(new WriteAuditEvent(w.A, w.Admin, AuditClass.Activity, "Login"))).Value;
        await w.Settle();
        AssertSetup(await Holds(w, w.B, activity), "B to hold A's event");

        await w.Elapse(OneDayShort);
        await w.Settle();
        await w.RunJob(w.A, SiteJob.Retention);
        await w.RunJob(w.B, SiteJob.Retention);
        Assert.True(await Holds(w, w.A, activity), "K-3: a day short of the period, A keeps it.");
        Assert.True(await Holds(w, w.B, activity), "K-3: a day short of the period, B keeps it.");

        await w.Elapse(OneDayPast - OneDayShort);
        await w.Settle();
        await w.RunJob(w.A, SiteJob.Retention);
        Assert.False(await Holds(w, w.A, activity), "K-3: a day past the period, A's job removes it at A.");
        Assert.True(await Holds(w, w.B, activity), "K-3: nothing replicates the removal; B keeps its copy.");
        Assert.Contains(await w.Removals(w.A), r => r.Table == "AuditEvent" && r.Cause == RemovalKind.ActivityAuditRetention && r.Row == activity);

        await w.RunJob(w.B, SiteJob.Retention);
        Assert.False(await Holds(w, w.B, activity), "K-3: B's own job removes its copy.");
        await w.Settle();
        Assert.False(await Holds(w, w.A, activity), "K-3: the event does not come back by replication.");
    }

    [RuleFact("K-3")]
    public async Task K3_an_administrative_event_is_never_removed()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var administrative = (await w.ActAssertCommitted(new WriteAuditEvent(w.A, w.Admin, AuditClass.Administrative, "RoleChanged"))).Value;
        await w.Settle();

        await w.Elapse(OneDayPast);
        await w.Settle();
        await w.RunJob(w.A, SiteJob.Retention);
        await w.RunJob(w.B, SiteJob.Retention);

        Assert.True(await Holds(w, w.A, administrative));
        Assert.True(await Holds(w, w.B, administrative));
    }

    // B has not pulled the event: it has not acknowledged it, so A keeps it past the period, and
    // removes it once B has.
    [RuleFact("K-3", "K-4")]
    public async Task K3_an_event_the_peer_has_not_acknowledged_stays_past_the_period()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var activity = (await w.ActAssertCommitted(new WriteAuditEvent(w.A, w.Admin, AuditClass.Activity, "Login"))).Value;
        await w.Elapse(OneDayPast);

        await w.RunJob(w.A, SiteJob.Retention);
        Assert.True(await Holds(w, w.A, activity), "K-3: B has not acknowledged the event.");

        await w.Settle();
        await w.RunJob(w.A, SiteJob.Retention);
        Assert.False(await Holds(w, w.A, activity), "K-3: B has acknowledged it, and the period has passed.");
    }

    // The wall clock alone, or the running-time counter alone, has passed the period: the event stays.
    [RuleTheory("K-3", "K-2")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task K3_one_clock_alone_does_not_hasten_the_removal(bool wallClockAlone)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var activity = (await w.ActAssertCommitted(new WriteAuditEvent(w.A, w.Admin, AuditClass.Activity, "Login"))).Value;
        await w.Settle();

        if (wallClockAlone)
        {
            await w.Clock(w.A, new ClockStep.Suspend(OneDayPast));
        }
        else
        {
            await w.Elapse(w.A, OneDayPast);
            await w.Clock(w.A, new ClockStep.JumpWallClock(-OneDayPast));
        }

        await w.RunJob(w.A, SiteJob.Retention);

        Assert.True(await Holds(w, w.A, activity), "K-3, K-2: the period must have passed on both clocks.");
    }

    // A restored site in maintenance removes nothing; once it has opened and B has reported to it,
    // its job removes the event.
    [RuleFact("K-3", "K-1")]
    public async Task K3_a_site_in_maintenance_removes_no_audit_event_until_it_has_opened()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var activity = (await w.ActAssertCommitted(new WriteAuditEvent(w.A, w.Admin, AuditClass.Activity, "Login"))).Value;
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, "the restore to stop before its replay");
        var a2 = restored.Instance;
        await w.Elapse(OneDayPast);

        await w.RunJob(a2, SiteJob.Retention);
        Assert.True(await Holds(w, a2, activity), "decision 46: a site in maintenance removes nothing.");

        await w.CompleteAssertOpen(a2, w.B);
        await w.Pull(w.B, a2);
        await w.RunJob(a2, SiteJob.Retention);
        Assert.False(await Holds(w, a2, activity), "K-3: once open, and acknowledged under its new incarnation, the event goes.");
    }

    private static async Task<bool> Holds(SpecWorld w, SiteRef site, EntityRef audit) =>
        (await w.Registers(site)).AuditEvents.ContainsKey(audit.Id);

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the world did not reach the state the test arranged.");
}
