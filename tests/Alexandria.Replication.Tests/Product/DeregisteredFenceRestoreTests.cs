using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// K-4 at a restore of a site fenced by a peer's deregistered refusal: "only a completed exchange
// answered by the peer's current incarnation lifts the fence ... It lifts when the peer has
// registered the site again and an exchange with that peer completes", and "a later answer of
// another kind ends the alert". The fuzzer's seed 102163, and its neighbours.
public sealed class DeregisteredFenceRestoreTests
{
    // Seed 102163: A holds no row for B. B deregisters A, and A's pull is refused: A is fenced, with
    // the alert, on what it holds of a peer it has no row for. B registers A again; A is backed up
    // and restored with a rejoin that replaces it, stopped before its replay. Its restore registers B
    // and completes; exchanges both ways, answered by B's current incarnation, end the alert and lift
    // the fence.
    [Fact]
    public async Task A_restore_of_a_site_fenced_with_no_row_for_its_peer_is_lifted_by_a_completed_exchange()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        await FencedThenRegisteredAgain(w);
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        var a2 = restored.Instance;
        await CompleteAssertOpen(w, a2, w.B);

        await ExchangeBothWays(w, a2);
        AssertLifted(await w.Replication(a2), await w.Report(a2));
        (await w.Act(new CreateProject(a2, w.Admin, "after", "After"))).AssertCommitted("a write at A#2 once the fence is lifted");
    }

    // Neighbour: the same history where A held a row for B all along.
    [Fact]
    public async Task A_restore_of_a_site_fenced_on_its_peers_row_is_lifted_by_a_completed_exchange()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await FencedThenRegisteredAgain(w);
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        await CompleteAssertOpen(w, restored.Instance, w.B);

        await ExchangeBothWays(w, restored.Instance);
        AssertLifted(await w.Replication(restored.Instance), await w.Report(restored.Instance));
    }

    // Neighbour: a restore of A, holding no row for B, whose incarnation call meets B's refusal is
    // fenced from the moment it opens, with the alert, until B registers it again and an exchange
    // with B completes.
    [Fact]
    public async Task A_restore_with_no_row_for_its_peer_whose_call_meets_the_refusal_is_fenced_until_registered_again()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        var a2 = restored.Instance;
        if (restored.Step == RestoreStep.Replaying)
        {
            restored = await w.Act(new CompleteRestore(a2));
        }

        Assert.Equal(RestoreStep.OpenDegraded, restored.Step);
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(a2)).ReadOnly);
        (await w.Report(a2)).AssertAlertActive(AlertKind.DeregisteredByPeer);

        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        AssertLifted(await w.Replication(a2), await w.Report(a2));
    }

    // Neighbour: an old instance's answer lifts nothing. B is restored beside its running instance,
    // and A, holding no row for B, learns of B#2. B#2 deregisters A, A's pull from it is refused, and
    // B#2 registers A again. A is restored as in seed 102163 while its link to B#2 is down, so only
    // B, the old instance, answers it, and it opens degraded: a completed exchange with B ends the
    // alert and leaves the fence; once the link is healed, one with B#2 lifts it.
    [Fact]
    public async Task At_a_restore_of_a_site_fenced_with_no_row_for_its_peer_an_old_instances_answer_lifts_nothing()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var backupB = await w.TakeBackup(w.B);
        var restoredB = await w.Restore(new RestoreBackup(backupB) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        var b2 = restoredB.Instance;
        if (restoredB.Step == RestoreStep.Replaying)
        {
            restoredB = await w.Act(new CompleteRestore(b2));
        }

        Assert.True(restoredB.Step is RestoreStep.Open or RestoreStep.OpenDegraded, $"Setup: expected B#2 to open ({restoredB.Step}).");

        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Deregister));
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.RefusedDeregistered);
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(w.A)).ReadOnly);
        await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Register));
        var backupA = await w.TakeBackup(w.A);
        await w.Cut(w.A, b2);

        var restoredA = await w.Restore(new RestoreBackup(backupA) { Rejoin = true, StopBeforeReplay = true, OpenDegradedIfUnreachable = true });
        var a2 = restoredA.Instance;
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        restoredA = await w.Act(new CompleteRestore(a2));
        Assert.True(restoredA.Step is RestoreStep.Open or RestoreStep.OpenDegraded, $"Setup: expected A#2 to open ({restoredA.Step}).");
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(a2)).ReadOnly);

        await w.Heal(a2, b2);
        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        AssertLifted(await w.Replication(a2), await w.Report(a2));
    }

    /// <summary>
    /// B deregisters A, and A's pull from B is refused: A is fenced, with the alert. Then B registers
    /// A again; A has pulled nothing since.
    /// </summary>
    private static async Task FencedThenRegisteredAgain(SpecWorld w)
    {
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedDeregistered);
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(w.A)).ReadOnly);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.DeregisteredByPeer);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
    }

    private static async Task ExchangeBothWays(SpecWorld w, SiteRef a)
    {
        for (var round = 0; round < 3; round++)
        {
            (await w.Pull(a, w.B)).AssertExchange(ExchangeResult.Completed);
            (await w.Pull(w.B, a)).AssertExchange(ExchangeResult.Completed);
        }
    }

    /// <summary>
    /// What an operator does to bring a restore stopped before its replay to open: pulls from
    /// <paramref name="from"/>, lets it pull back, and completes, until it opens; the first completion
    /// may find the peer has yet to hear of the new incarnation.
    /// </summary>
    private static async Task CompleteAssertOpen(SpecWorld w, SiteRef instance, SiteRef from)
    {
        var steps = new List<RestoreStep>();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await w.Pull(instance, from);
            await w.Pull(from, instance);
            var report = await w.Act(new CompleteRestore(instance));
            steps.Add(report.Step);
            if (report.Step == RestoreStep.Open)
            {
                return;
            }
        }

        Assert.Fail($"Setup: expected {instance} to open; its completions reported {string.Join(", ", steps)}.");
    }

    private static void AssertLifted(ReplicationState replication, SiteReport report)
    {
        Assert.Null(replication.ReadOnly);
        report.AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
    }
}
