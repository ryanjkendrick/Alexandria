using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Model;

// Tests of the readings the reference model took in P0-17, through the contract only, so that they
// can run against either implementation (a disagreement is settled by the rules). These are rule
// tests: none is attached to a case.
//
// Rule T-6 (the override passes only changes deferred for skew, and an instance that is replaying
// may take it) and rule X-3 (a peer is current only when a pull has completed within the freshness
// window on both clocks of K-2, and not when that pull is stamped later than the deciding site's
// wall clock).
public sealed class ClockModelTests
{
    private static readonly TimeSpan PastTheWindow = TimeSpan.FromMinutes(6);

    // ---- T-6 -------------------------------------------------------------------------------------

    // Nothing of A is deferred at B, so the override has nothing to pass: it is refused as invalid
    // and writes nothing.
    [RuleFact("T-6")]
    public async Task T6_the_override_is_refused_where_the_named_origin_has_no_change_deferred_for_skew()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var before = (await w.Log(w.B)).Changes.Count;

        (await w.Act(new AcceptSkew(w.B, w.Admin, w.A))).AssertRefused(RefusalKind.Invalid);

        Assert.Equal(before, (await w.Log(w.B)).Changes.Count);
    }

    // B is restored and stopped before its replay, in maintenance. A change of A an hour ahead is
    // deferred there, and the override is taken by the instance that is replaying: it commits, and
    // the deferred change is applied.
    [RuleFact("T-6", "I-9")]
    public async Task T6_the_override_runs_on_an_instance_that_has_adopted_its_incarnation_and_is_replaying()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        await w.Skew(w.A, TimeSpan.FromHours(1));
        var a = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "ahead" })).Last();
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, "the restore to stop before its replay");
        var b2 = restored.Instance;
        (await w.Pull(b2, w.A)).Got(a).AssertBuffered(BufferReason.ClockSkew, "A's write an hour ahead, at the replaying instance");

        var outcome = await w.Act(new AcceptSkew(b2, w.Admin, w.A));

        outcome.AssertCommitted();
        (await w.Disposition(b2, a)).AssertDisposition(ChangeDisposition.Applied, "A's deferred change at the replaying instance");
        Assert.Equal(new Register<string>("ahead", a.Hlc), (await w.Registers(b2)).Pages[page.Id].Title);
    }

    // ---- X-3, K-2 --------------------------------------------------------------------------------

    // The pull is six minutes old on the wall clock, which the suspend moved, and fresh on the
    // running-time counter, which it did not: one clock alone must not make a stale pull look fresh.
    [RuleFact("X-3", "K-2")]
    public async Task X3_a_pull_that_is_stale_on_the_wall_clock_alone_does_not_make_the_peer_current()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        AssertSetup((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent, "B to be current at A after a settle");

        await w.Clock(w.A, new ClockStep.Suspend(PastTheWindow));

        Assert.False((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent, "X-3: the freshness window is measured on the wall clock too.");
    }

    // The pull is fresh on the wall clock, put back after the time passed, and six minutes old on
    // the running-time counter.
    [RuleFact("X-3", "K-2")]
    public async Task X3_a_pull_that_is_stale_on_the_running_time_counter_alone_does_not_make_the_peer_current()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        AssertSetup((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent, "B to be current at A after a settle");

        await w.Elapse(w.A, PastTheWindow);
        await w.Clock(w.A, new ClockStep.JumpWallClock(-PastTheWindow));

        Assert.False((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent, "X-3: the freshness window is measured on the running-time counter too.");
    }

    // The wall clock is put back a minute, so the pull is stamped later than the site's wall clock.
    [RuleFact("X-3")]
    public async Task X3_a_pull_stamped_later_than_the_deciding_sites_wall_clock_is_not_fresh()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        AssertSetup((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent, "B to be current at A after a settle");

        await w.Clock(w.A, new ClockStep.JumpWallClock(-TimeSpan.FromMinutes(1)));

        Assert.False((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent, "X-3: a pull stamped later than the wall clock is not fresh.");
    }

    // ---- K-2 -------------------------------------------------------------------------------------

    // The service has run for three hours when A writes, and A is backed up straight after: the
    // counter a backup holds is at least every reading it stores, because a transaction that stores a
    // reading stores the counter at that reading. Restored on the same machine, no row of the log
    // carries a reading beyond the restored site's counter.
    [RuleFact("K-2")]
    public async Task K2_a_backup_never_holds_a_running_time_reading_beyond_the_counter_it_holds()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.Elapse(TimeSpan.FromHours(3));
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "late", "Late"));
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup));

        var counter = (await w.Replication(restored.Instance)).Clocks.RunningTime;
        var log = await w.Log(restored.Instance);
        AssertSetup(log.Changes.Count > 0, "the restored log to hold rows");
        Assert.All(log.Changes, row => Assert.True(counter - row.StoredRunTime >= TimeSpan.Zero, "K-2: no reading a site stores exceeds the counter it stores."));
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the world did not reach the state the test arranged.");
}
