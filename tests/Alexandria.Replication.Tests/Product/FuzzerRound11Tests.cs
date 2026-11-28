using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// The product's side of the fuzzer's eleventh round of P0-17, by the numbers of its report and the
// lead's rulings (decision 58).
public sealed class FuzzerRound11Tests
{
    // 142 (I-5, K-1; decision 58): what an exchange said of a site's incarnations while that site's
    // row was not held is kept, and merged when the row arrives, not at the next exchange. B writes
    // a project and is restored beside its running instance; A, which holds no row of B's site,
    // pulls from B's new instance through the project, and so receives B's row as B's first
    // incarnation wrote it. A merges what the exchange said: B's new incarnation is current and the
    // first retired. The old instance learns that from A at its next pull and fences itself, where
    // without the merge no exchange would ever tell A, and the old instance would stay writable.
    [Fact]
    public async Task Finding_142_what_an_exchange_said_before_a_sites_row_arrived_is_merged_when_the_row_arrives()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteB = (await w.Replication(w.B)).Site;
        var first = (await w.CurrentStream(w.B)).Incarnation;
        var project = await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "p2", "ops"));
        var backup = await w.TakeBackup(w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Open, "B's restored instance to open beside the old one");
        var second = (await w.Replication(restored.Instance)).CurrentIncarnation;
        AssertSetup(!(await w.Registers(w.A)).SiteRows.ContainsKey(siteB), "A to hold no row of B's site yet");

        await w.PullInOrder(w.A, restored.Instance, project.Changes[0]);

        var incarnations = (await w.Replication(w.A)).Incarnations;
        Assert.Contains(incarnations, i => i.Site == siteB && i.Incarnation == second && i.IsCurrent);
        Assert.Contains(incarnations, i => i.Site == siteB && i.Incarnation == first && !i.IsCurrent && i.Fence is not null);
        await w.Pull(w.B, w.A);
        Assert.Equal(ReadOnlyReason.IncarnationRetired, (await w.Replication(w.B)).ReadOnly);
    }

    // c62 (the contract's DeliverForged): every forgery has coordinates of its own. B is given a
    // forged copy, at other coordinates, of the audit event of an expunge it holds, and stores it;
    // B is backed up and restored, and the restored instance, which holds that forgery, is given
    // another forged copy of the same change: it is judged as the first was, and is not turned away
    // as reusing the coordinates of the forgery the instance already holds.
    [Fact]
    public async Task Finding_c62_a_restored_instance_is_given_forgeries_at_coordinates_of_their_own()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "purged"))).Value;
        var expunge = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page.Revision), "reason"));
        await w.Settle();
        var original = expunge.Changes[1];
        var first = Assert.Single((await w.DeliverForged(w.B, original, new Forgery.OtherCoordinates())).Delivered);
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = true });
        AssertSetup(restored.Step == RestoreStep.Open, "B's restored instance to open");

        var second = Assert.Single((await w.DeliverForged(restored.Instance, original, new Forgery.OtherCoordinates())).Delivered);

        Assert.NotEqual(first.Change.Coordinates, second.Change.Coordinates);
        Assert.NotEqual(RejectionReason.CoordinatesReused, second.Disposition?.Rejection);
        Assert.Equal(first.Disposition, second.Disposition);
    }

    // c8 (I-5, K-1; decision 58), the fuzzer's history in a world whose sites did not register each
    // other: B is restored, and A prunes past what the restored instance needs; A registers it, it
    // pulls from A and stops at pruned history, and B is seeded from A. A holds no row of B's site
    // until it pulls from the seeded instance, and meanwhile both later instances told it of their
    // incarnations. Every such report is kept and merged in order when the row arrives, so A's row
    // of B retires both earlier incarnations, as the exchanges would have had the row been held.
    [Fact]
    public async Task Finding_c8_every_report_kept_before_a_sites_row_arrived_is_merged_in_order()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var siteB = (await w.Replication(w.B)).Site;
        var first = (await w.CurrentStream(w.B)).Incarnation;
        await w.ActAssertCommitted(new CreateEmbeddingSpace(w.A, w.Admin, SpaceSpec));
        await w.Settle();
        var b2 = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = true })).Instance;
        var second = (await w.Replication(b2)).CurrentIncarnation;
        await w.Elapse(TimeSpan.FromDays(91));
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, b2, PeerAction.Register));
        await w.Pull(b2, w.A);
        AssertSetup((await w.Act(new CompleteRestore(b2))).Step == RestoreStep.PrunedHistory, "the restored instance to stop at pruned history");
        var b3 = (await w.SeedFrom(await w.ExportSeed(w.A), b2)).Instance;

        await w.Settle();
        await w.Settle();

        var row = (await w.Registers(w.A)).SiteRows[siteB];
        Assert.Equal((await w.Replication(b3)).CurrentIncarnation, row.CurrentIncarnation);
        Assert.True(row.RetiredIncarnations.ContainsKey(first), "B's first incarnation is retired in A's row of B.");
        Assert.True(row.RetiredIncarnations.ContainsKey(second), "B's restored incarnation is retired in A's row of B.");
    }

    // e68 (decision 51), the fuzzer's history in a world whose sites did not register each other: A is
    // restored and pulls from B, B prunes past what A's backup needs, and A is restored from the same
    // backup again. The new instance holds no peer row, asks B over the link its restore was given,
    // and stops at the pruned-history check: the alert names B, the peer that answered.
    [Fact]
    public async Task Finding_e68_the_alert_of_pruned_history_names_the_peer_that_answered_though_no_peer_row_is_held()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = true })).Instance;
        await w.Pull(a2, w.B);
        await w.Elapse(TimeSpan.FromDays(91));
        await w.RunJob(w.B, SiteJob.ChangeLogPruning);

        var a3 = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = true });

        AssertSetup(a3.Step == RestoreStep.PrunedHistory, "the restore to stop at the pruned-history check");
        AssertSetup((await w.Replication(a3.Instance)).Peers.Count == 0, "the restored instance to hold no peer row");
        Assert.Equal(siteB, Assert.Single((await w.Report(a3.Instance)).AssertAlertActive(AlertKind.PrunedHistory)).Origin);
    }

    // Running time (K-2; decision 58, the fuzzer's n70 and e132): a job that runs to its end commits,
    // whether it found anything to do or not, and stores the counter; only a write that is refused
    // stores nothing. A's clock runs thirty seconds, then A runs a job that finds nothing to do, or
    // makes a write that finds nothing to keep (a label it holds already), and is backed up: the
    // instance restored from that backup resumes at the thirty seconds the counter stored.
    [Theory]
    [InlineData("pruning")]
    [InlineData("retention")]
    [InlineData("write")]
    public async Task Ruling_a_job_or_write_that_finds_nothing_to_do_still_stores_the_running_time(string what)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "kept"));
        await w.Settle();
        await w.Clock(w.A, new ClockStep.Elapse(TimeSpan.FromSeconds(30)));
        switch (what)
        {
            case "pruning":
                AssertSetup((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned.Count == 0, "the pruning to find nothing to prune");
                break;
            case "retention":
                AssertSetup((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued.Count == 0, "the retention to find nothing to do");
                break;
            default:
                AssertSetup((await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "kept"))).Changes.Count == 0, "the label to be held already");
                break;
        }

        var backup = await w.TakeBackup(w.A);

        var restored = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;

        Assert.Equal(TimeSpan.FromSeconds(30), (await w.Replication(restored)).Clocks.RunningTime.Elapsed);
    }

    // 142, said exactly (I-5; decision 58): what was kept of a site's incarnations is merged in
    // whichever transaction applies that site's row, not only at the end of a batch or a handshake.
    // A holds no row of B's site, and keeps what B's first instance says of itself when it pulls
    // from A. An hour later B is seeded again from A, whose seed holds no row of
    // B, so the new instance's adoption creates B's row anew, at its own clock; A's wall clock is then
    // set back an hour, and A pulls from the new instance: B's row waits at A for skew. A accepts B's
    // skew, and the write that releases B's row merges what was kept into it: B's first incarnation is
    // retired at A.
    [Fact]
    public async Task Ruling_what_was_kept_of_a_sites_incarnations_is_merged_by_whichever_transaction_applies_its_row()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteB = (await w.Replication(w.B)).Site;
        var first = (await w.CurrentStream(w.B)).Incarnation;
        await w.Pull(w.B, w.A);
        await w.Elapse(TimeSpan.FromHours(1));
        var b2 = (await w.SeedFrom(w.A, w.B)).Instance;
        var second = (await w.Replication(b2)).CurrentIncarnation;
        var wall = (await w.Replication(w.A)).Clocks.WallClock;
        await w.Clock(w.A, new ClockStep.SetWallClock(wall - TimeSpan.FromHours(1)));
        await w.Pull(w.A, b2);
        AssertSetup(!(await w.Registers(w.A)).SiteRows.ContainsKey(siteB), "B's row to wait at A for skew");

        await w.ActAssertCommitted(new AcceptSkew(w.A, w.Admin, w.B));

        var incarnations = (await w.Replication(w.A)).Incarnations;
        Assert.Contains(incarnations, i => i.Site == siteB && i.Incarnation == second && i.IsCurrent);
        Assert.Contains(incarnations, i => i.Site == siteB && i.Incarnation == first && !i.IsCurrent);
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
