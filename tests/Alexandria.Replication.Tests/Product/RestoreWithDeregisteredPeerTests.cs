using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// K-4 and I-6 at a load (decision 48, the fuzzer's shared defect of P0-17 round two): a restore or a
// seed load asks nothing of a peer that its loaded rows hold deregistered and takes no mark from it,
// so that it is never left replaying toward a peer it will never pull from; a site so left with no
// peer restores as a site with no peer does. And the neighbouring cases: the peer deregistered only
// after the backup, the peer holding this site deregistered, and both.
public sealed class RestoreWithDeregisteredPeerTests
{
    // The fuzzer's reduced history: A deregisters B and is backed up; the backup is restored with a
    // rejoin, stopped before its replay or not. A#2 asks B nothing, takes no mark from B's stream,
    // and opens once completed, as a site with no peer does; B has heard nothing of A#2.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_restore_whose_rows_hold_its_peer_deregistered_asks_it_nothing_and_opens(bool stopBeforeReplay)
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = stopBeforeReplay });
        var a2 = restored.Instance;
        var opened = restored.Step is RestoreStep.Open ? restored : await w.Act(new CompleteRestore(a2));

        Assert.Equal(RestoreStep.Open, opened.Step);
        var a2Incarnation = (await w.Replication(a2)).CurrentIncarnation;
        Assert.DoesNotContain((await w.Replication(w.B)).Incarnations, i => i.Site == siteA && i.Incarnation == a2Incarnation);
        (await w.Act(new CreateProject(a2, w.Admin, "after", "After"))).AssertCommitted("a write at the opened A#2");
    }

    // The same with an isolated restore enabled later: enabling asks B nothing, has nothing to
    // replay, and opens.
    [Fact]
    public async Task An_isolated_restore_whose_rows_hold_its_peer_deregistered_enables_replication_and_opens()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        var backup = await w.TakeBackup(w.A);
        var isolated = await w.Restore(new RestoreBackup(backup));
        AssertSetup(isolated.Step == RestoreStep.OpenIsolated, $"A#2 to open isolated ({isolated.Step})");

        var enabled = await w.Act(new EnableReplication(isolated.Instance));
        var opened = enabled.Step is RestoreStep.Open ? enabled : await w.Act(new CompleteRestore(isolated.Instance));
        Assert.Equal(RestoreStep.Open, opened.Step);
    }

    // Neighbour: A deregisters B only after the backup was taken. The loaded rows hold B registered,
    // and B still holds A registered: A#2 asks B, replays from it, opens, and B learns of A#2.
    [Fact]
    public async Task A_restore_from_before_the_deregistration_rejoins_the_peer()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        Assert.Equal(RestoreStep.Open, restored.Step);
        var a2Incarnation = (await w.Replication(restored.Instance)).CurrentIncarnation;
        Assert.Contains((await w.Replication(w.B)).Incarnations, i => i.Site == siteA && i.Incarnation == a2Incarnation && i.IsCurrent);
    }

    // Neighbour: both sides hold each other deregistered. A#2 asks B nothing, so it meets no refusal
    // and is not fenced: it opens as a site with no peer does, and writes.
    [Fact]
    public async Task A_restore_when_both_sides_hold_each_other_deregistered_opens_unfenced()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        var opened = restored.Step is RestoreStep.Open ? restored : await w.Act(new CompleteRestore(restored.Instance));
        Assert.Equal(RestoreStep.Open, opened.Step);
        Assert.Null((await w.Replication(restored.Instance)).ReadOnly);
        (await w.Act(new CreateProject(restored.Instance, w.Admin, "after", "After"))).AssertCommitted("a write at A#2");
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
