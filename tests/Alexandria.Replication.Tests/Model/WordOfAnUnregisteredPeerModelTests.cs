using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// K-1 (decision 167): "A site keeps in the same way the last answer in an exchange of a peer that it has never registered, and judges the alert of pruned history from it as from a registered peer's
// report (I-7)", here at a site that holds the row of the peer's site. These tests run on the model alone, whichever implementation the run selects.
public sealed class WordOfAnUnregisteredPeerModelTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // C-162: "That alert does not rest on the lack of the row: where the first has never registered the other and holds its row from an earlier pull, and the other deregisters it, prunes changes that it
    // lacks and registers it again, acknowledging what that asks (C-165), all before the first pulls again, its next pull is answered and raises the alert, and it is under no fence, since no pull of it
    // was refused." It goes over to the peer's row, and with that it ends when the site deregisters the peer, as any registered peer's does (K-4).
    [RuleFact("K-1", "K-4", "I-7")]
    public async Task K1_the_alert_of_pruned_history_rests_on_the_answer_of_a_peer_that_was_never_registered_where_its_row_is_held()
    {
        await using var w = await World();
        var siteB = (await w.Replication(w.B)).Site;
        await RowHeld(w, siteB);
        await AssertPrunedHistory(w, siteB, false);
        await PrunesWhatALacks(w, w.B);

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);

        await AssertPrunedHistory(w, siteB, true);
        var state = await w.Replication(w.A);
        Assert.Empty(state.Peers);
        Assert.Null(state.ReadOnly);
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "not fenced"));

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await AssertPrunedHistory(w, siteB, true);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        await AssertPrunedHistory(w, siteB, false);
    }

    // "In the same way": "a report from any other instance is not kept and replaces nothing". B#2, B's current instance, has pruned what A lacks of the stream that B#1 wrote, and B#1 still serves all of it
    // and answers after B#2. The alert stands.
    [RuleFact("K-1", "I-7")]
    public async Task K1_the_answer_of_an_older_instance_of_an_unregistered_peer_takes_the_place_of_no_kept_one()
    {
        await using var w = await World();
        var siteB = (await w.Replication(w.B)).Site;
        await RowHeld(w, siteB);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "lacked", "Lacked by A"));
        await w.Elapse(PastTheAge);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "late", "Stores the running time"));
        var older = await w.CurrentStream(w.B);
        await w.Cut(w.A, w.B);
        var b2 = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
        await PrunesWhatALacks(w, b2);
        AssertSetup((await w.Replication(b2)).LogStarts.ContainsKey(older), "B#2 to have pruned of B#1's stream");
        await w.Heal(w.A, b2);
        (await w.Handshake(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, siteB, true);

        await w.Heal(w.A, w.B);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, siteB, true);
        Assert.Empty((await w.Replication(w.A)).Peers);
    }

    // And the other way about: what an older instance has pruned of the stream it writes under is kept beside the current one's answer, and no answer of that one takes its place.
    [RuleFact("K-1", "I-7")]
    public async Task K1_what_an_older_instance_of_an_unregistered_peer_has_pruned_of_its_own_stream_stays_beside_the_kept_answer()
    {
        await using var w = await World();
        var siteB = (await w.Replication(w.B)).Site;
        await RowHeld(w, siteB);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "lacked", "Lacked by A"));
        await w.Cut(w.A, w.B);
        var b2 = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
        await PrunesWhatALacks(w, w.B);
        await w.Heal(w.A, b2);
        (await w.Handshake(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, siteB, false);
        await w.Heal(w.A, w.B);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, siteB, true);

        (await w.Handshake(w.A, b2)).AssertExchange(ExchangeResult.Completed);

        await AssertPrunedHistory(w, siteB, true);
    }

    /// <summary>A, which B has registered from the start, pulls, and holds the row of B's site; it registers nobody.</summary>
    private static async Task RowHeld(SpecWorld w, SiteId siteB)
    {
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        var state = await w.Replication(w.A);
        AssertSetup(state.Incarnations.Any(i => i.Site == siteB) && state.Peers.Count == 0, "A to hold the row of B's site, and no registration");
    }

    /// <summary>The instance deregisters A, writes, prunes by age, and registers A again, acknowledging what that asks.</summary>
    private static async Task PrunesWhatALacks(SpecWorld w, SiteRef instance)
    {
        await w.ActAssertCommitted(new ConfigurePeer(instance, w.Admin, w.A, PeerAction.Deregister));
        await w.ActAssertCommitted(new CreateProject(instance, w.Admin, "alone", "Written alone"));
        await w.Elapse(PastTheAge);
        AssertSetup((await w.RunJob(instance, SiteJob.ChangeLogPruning)).ChangesPruned.Count > 0, "the instance to prune");
        var asked = (await w.Act(new ConfigurePeer(instance, w.Admin, w.A, PeerAction.Register))).AssertRefused(RefusalKind.Unacknowledged).PrunedChanges;
        await w.ActAssertCommitted(new ConfigurePeer(instance, w.Admin, w.A, PeerAction.Register) { AcknowledgedPrunedChanges = asked });
    }

    private static async Task AssertPrunedHistory(SpecWorld w, SiteId siteB, bool stands) =>
        Assert.Equal(stands, (await w.Report(w.A)).Alerts.Any(a => a.Kind == AlertKind.PrunedHistory && a.IsActive && a.Origin == siteB));

    private static async Task<SpecWorld> World() =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider())
            .CreateAsync(WorldSpec.TwoSites with { RegisterPeers = false }, TestContext.Current.CancellationToken));
}
