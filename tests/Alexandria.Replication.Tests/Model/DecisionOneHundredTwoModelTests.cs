using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P1A_0.RetiredPrunedHistoryTests;

namespace Alexandria.Replication.Tests.Model;

// The model's tests of decision 102. (2), K-4, seed 101373: the answer that shows a site that it has gone back ends the alert of the peer's refusal; it runs against
// whichever implementation the run selects. (1), K-1: where the model keeps what an older instance of the peer says of the stream it
// writes under itself, which C-142's tests reach only in part: with the peer's row, so that a backup holds it and a restore keeps it, while a seed starts a new row that
// holds none. Those run on the model alone, whichever implementation the run selects.
public sealed class DecisionOneHundredTwoModelTests
{
    // K-4: "a later answer of another kind ends the alert and lifts nothing, the answer that shows the site that it has gone back (I-10) included". A writes a project
    // that B receives, B deregisters A, and A is put back to a backup taken before the project. A's pull is refused as deregistered: the alert stands. B registers A again
    // and answers A's next pull, which shows A that it has gone back (B has received more of A's stream than A has written): A stops, and the alert of the refusal ends.
    [RuleFact("K-4", "I-10")]
    public async Task S101373_the_answer_that_shows_a_site_it_has_gone_back_ends_the_alert_of_the_peers_refusal()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "lost", "Lost"));
        await w.Settle();
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.PutBack(backup);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedDeregistered);
        AssertSetup((await w.Report(w.A)).Alerts.Any(a => a.Kind == AlertKind.DeregisteredByPeer && a.IsActive), "the alert of the refusal to stand");
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.GoneBack);

        var report = await w.Report(w.A);
        report.AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        Assert.Contains(report.AssertAlertActive(AlertKind.GoneBack), a => a.Origin == siteB);
    }

    // The same of a restore whose loaded rows hold the refusal: "A restore that takes no answer from its peer keeps what its loaded rows hold of the peer's last answer,
    // the fence and the alert alike, until an answer changes them." A is put back to a backup taken before a project B received, writes another at the same sequence,
    // is refused as deregistered, and is backed up. B registers A again, and A is restored from that backup, rejoining: the answer to its incarnation call shows that the
    // loaded rows have gone back, and the restore stops before its adoption. That answer is one of another kind: the alert of the refusal does not stand.
    [RuleFact("K-4", "I-10")]
    public async Task S101373_a_restore_whose_loaded_rows_hold_the_refusal_and_have_gone_back_does_not_keep_its_alert()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var before = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "received", "Received"));
        await w.Settle();
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.PutBack(before);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "other", "Other"));
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedDeregistered);
        var refused = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));

        var restored = await w.Restore(new RestoreBackup(refused) { Rejoin = true });

        Assert.Equal(RestoreStep.GoneBack, restored.Step);
        var report = await w.Report(restored.Instance);
        report.AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        report.AssertAlertActive(AlertKind.GoneBack);
    }

    // K-1 (decision 102): "One thing that an older instance of the peer says is kept beside that report", and K-1 keeps "for each peer the last report made by the
    // incarnation it knows as that peer's current one": the model keeps both with the peer's row, which is site-local. A backup of A holds the row, so a restore of A
    // from a backup taken while the alert stands still needs those changes and raises it again, only B#3 answering. The alert is the site's own conclusion from what it
    // holds: nothing at the restore says the need has ended.
    [RuleFact("K-1", "I-7")]
    public async Task A_restore_from_a_backup_taken_while_the_alert_stands_keeps_it()
    {
        await using var w = await ModelWorld();
        var h = await RetiredInstancePrunedWhatItWrote(w);
        await TellRetired(w, h.Older, aPulls: true);
        AssertSetup((await w.Report(w.A)).Alerts.Any(a => a.Kind == AlertKind.PrunedHistory && a.IsActive), "A to raise the alert of pruned history");
        await w.Cut(w.A, h.Older);
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });

        Assert.Equal(RestoreStep.Open, restored.Step);
        Assert.Equal(h.SiteB, Assert.Single((await w.Report(restored.Instance)).AssertAlertActive(AlertKind.PrunedHistory)).Origin);
    }

    // K-4: "Loading a seed registers the exporter at the seeded site as an enabled peer ... of the seeded site's site-local tables nothing else is filled." The seeded
    // instance of A starts a new row for B, which holds nothing an older instance said, and raises no alert; decision 100 (3) is the same choice for a parted stream.
    // B#2 still runs, and tells the seeded instance again at their next exchange.
    [RuleFact("K-1", "K-4")]
    public async Task A_seed_starts_a_row_that_holds_nothing_an_older_instance_said()
    {
        await using var w = await ModelWorld();
        var h = await RetiredInstancePrunedWhatItWrote(w);
        await TellRetired(w, h.Older, aPulls: true);
        AssertSetup((await w.Report(w.A)).Alerts.Any(a => a.Kind == AlertKind.PrunedHistory && a.IsActive), "A to raise the alert of pruned history");

        var seeded = await w.SeedFrom(h.Current, w.A);

        Assert.Equal(RestoreStep.Open, seeded.Step);
        var a2 = seeded.Instance;
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        (await w.Pull(a2, h.Older)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(h.SiteB, Assert.Single((await w.Report(a2)).AssertAlertActive(AlertKind.PrunedHistory)).Origin);
    }

    // K-1 and decision 102 (2): "The fact kept under (1) stays with the peer's row when the peer is deregistered and registered again". A raises the alert of pruned
    // history for what B#2 pruned of its own stream, deregisters B, and registers it again: A still needs those changes, and nothing has served them, so the alert
    // stands again, naming B. Both sides of the exchange that told A are run.
    [RuleTheory("K-1", "K-4")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_alert_stands_again_once_the_peer_is_deregistered_and_registered_again(bool aPulls)
    {
        await using var w = await ModelWorld();
        var h = await RetiredInstancePrunedWhatItWrote(w);
        await TellRetired(w, h.Older, aPulls);
        AssertSetup((await w.Report(w.A)).Alerts.Any(a => a.Kind == AlertKind.PrunedHistory && a.IsActive), "A to raise the alert of pruned history");

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));

        Assert.Equal(h.SiteB, Assert.Single((await w.Report(w.A)).AssertAlertActive(AlertKind.PrunedHistory)).Origin);
    }

    private static async Task<SpecWorld> ModelWorld(WorldSpec? spec = null) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(
            spec ?? WorldSpec.TwoSites, TestContext.Current.CancellationToken));

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}.");
}
