using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Hosting;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// C-196 (K-4, K-2; decision 153): a refusal that comes back after the site has itself deregistered the peer records nothing.
//
// Each race is one repetition from a seed of its own, in a fresh world, and is read afterwards: the tests expect no order.
public sealed class DeregisteredMeanwhileTests
{
    // On the model and on SQLite a seed draws the same turns each time, and the seeds 1 to 8 draw the second of the orders below;
    // on SQLite they draw all three. On PostgreSQL the race may never draw the second (decision 153), and is not asked whether it did.
    private const ulong Seeds = 8;

    // The site pulls from its peer, which has deregistered it, and deregisters the peer meanwhile. The two outcomes tell the
    // orders apart. The deregistration refused: the refusal of the pull was recorded first. Accepted, and the pull refused:
    // it came between that refusal and its record. Accepted, and the pull out of reach: it came before the pull began.
    // Catches: the refusal recorded without a look at the peer's row, on the row or on the site's state, which leaves the
    // site read-only and unable to register the peer again; a fence kept with the row, which acts from the registration on;
    // the fence not taken where the refusal is recorded first, or not taken again at the next pull.
    [CaseFact("C-196", "K-4", "K-2", Phase = "1A")]
    public async Task C196_a_refusal_as_deregistered_beside_the_deregistration_of_the_peer_fences_the_site_only_where_that_deregistration_was_refused()
    {
        var drawnBetween = 0;
        for (ulong seed = 1; seed <= Seeds; seed++)
        {
            await using var w = await SpecWorld.TwoSites();
            await w.Settle();
            var siteB = (await w.Replication(w.B)).Site;
            await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));

            var run = await PullBesideTheDeregistration(w, w.A, w.B, seed);

            if (run.Second.IsCommitted)
            {
                Assert.Contains(run.First.Result, new[] { ExchangeResult.RefusedDeregistered, ExchangeResult.Unreachable });
                drawnBetween += run.First.Result == ExchangeResult.RefusedDeregistered ? 1 : 0;
                Assert.Equal(PeerStatus.Deregistered, (await w.Replication(w.A)).PeerOf(siteB)?.Status);
                await AssertWritesWithNoAlert(w, w.A, "alone");

                await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
                await AssertWritesWithNoAlert(w, w.A, "again");

                (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedDeregistered);
            }
            else
            {
                run.Second.AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.DeregisteredByPeer);
                run.First.AssertExchange(ExchangeResult.RefusedDeregistered);
                Assert.Equal(PeerStatus.Enabled, (await w.Replication(w.A)).PeerOf(siteB)?.Status);
            }

            Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(w.A)).ReadOnly);
            (await w.Report(w.A)).AssertAlertActive(AlertKind.DeregisteredByPeer);
            (await w.Act(new CreateProject(w.A, w.Admin, "refused", "Refused"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.DeregisteredByPeer);

            await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
            (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
            await AssertWritesWithNoAlert(w, w.A, "lifted");
        }

        Assert.True(drawnBetween > 0 || TestDatabases.OnPostgreSql, $"Setup: expected one at least of the seeds 1 to {Seeds} to draw the deregistration between the refusal and its record.");
    }

    // The same with a peer that has never registered the site. Its refusal fences nothing, so the deregistration is accepted in
    // every order: where the refusal is recorded first, the alert it raised ends with the deregistration. The site is B, which
    // the load of its seed gave A as a peer.
    // Catches: an alert of that refusal shown at a site whose peer is deregistered, whichever came first, or shown again from the
    // registration on. It cannot tell a refusal that is recorded on the row of the deregistered peer, where nothing shows it, from
    // one that is not recorded: the tests of each side's own host look there.
    [CaseFact("C-196", "K-4", "K-2", Phase = "1A")]
    public async Task C196_a_refusal_as_not_registered_beside_the_deregistration_of_the_peer_leaves_no_alert_in_any_order()
    {
        for (ulong seed = 1; seed <= Seeds; seed++)
        {
            await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });

            var run = await PullBesideTheDeregistration(w, w.B, w.A, seed);

            run.Second.AssertCommitted();
            Assert.Contains(run.First.Result, new[] { ExchangeResult.NotRegistered, ExchangeResult.Unreachable });
            await AssertWritesWithNoAlert(w, w.B, "alone");
            await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
            await AssertWritesWithNoAlert(w, w.B, "again");
        }
    }

    // K-4: "It ends as well when the site deregisters the peer", of the alert of a refusal as not registered.
    // Catches: the alert left standing at a site with no peer, or standing again from the registration on.
    [CaseFact("C-196", "K-4", Phase = "1A")]
    public async Task C196_a_standing_alert_of_a_refusal_as_not_registered_ends_with_the_deregistration_and_returns_only_with_the_next_refusal()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.NotRegistered);
        (await w.Report(w.B)).AssertAlertActive(AlertKind.PeerNotRegistered);

        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await AssertWritesWithNoAlert(w, w.B, "alone");
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        await AssertWritesWithNoAlert(w, w.B, "again");

        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.NotRegistered);
        (await w.Report(w.B)).AssertAlertActive(AlertKind.PeerNotRegistered);
    }

    private static async Task<RaceRun<DeliveryReport, WriteOutcome<PeerResult>>> PullBesideTheDeregistration(SpecWorld w, SiteRef site, SiteRef peer, ulong seed) =>
        Assert.Single((await w.Race(
            "a pull that the peer refuses, beside the peer's deregistration",
            (_, _) => Task.FromResult(new RacePair<DeliveryReport, WriteOutcome<PeerResult>>(
                Pull.Everything(site, peer), new ConfigurePeer(site, w.Admin, peer, PeerAction.Deregister))),
            repetitions: 1,
            seed: seed)).Runs);

    /// <summary>The site is not read-only, takes a write, and shows no alert of either refusal.</summary>
    private static async Task AssertWritesWithNoAlert(SpecWorld w, SiteRef site, string key)
    {
        Assert.Null((await w.Replication(site)).ReadOnly);
        await w.ActAssertCommitted(new CreateProject(site, w.Admin, key, key));
        var report = await w.Report(site);
        report.AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        report.AssertNoActiveAlert(AlertKind.PeerNotRegistered);
    }
}
