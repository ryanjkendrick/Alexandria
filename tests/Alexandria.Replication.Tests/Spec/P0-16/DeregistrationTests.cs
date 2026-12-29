using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_16;

// Rule K-4 (deregistering a peer is an explicit, audited operation that releases its holds on K-1
// and X-3 and reports how many of its changes this site has not received; the deregistering site
// then refuses the peer with a distinct refusal and pulls nothing more from it; the refused site
// fences itself read-only as under I-8 and alerts; the peer returns only by a seed, after it is
// registered again at the surviving site), with K-1 and I-8.
// Cases: C-049 (K-4, K-1), C-077 (K-4, I-8).
// The example test of C-077 (Spec/Support/Examples) shows the refusal, the fence and the alert;
// the rule test here on C-077 adds what the deregistering site reports, that a write the peer made
// before it learned reaches nobody, that the deregistering site pulls nothing more, and that the
// fence and the alert stand; and a second, that the fence lifts once the peer is registered again
// and an exchange completes, the site writing on under the same incarnation, never retired. Rule
// tests of K-4 on C-049: deregistration releases retention (X-3) as well as pruning; and a site
// seeded from a peer that deregistered it opens fenced, and writes once registered again. Both of
// the last two follow the lead's rulings on K-4 after the review of this group.
//
// K-4 also says the deregistering site "asks for confirmation": the contract's ConfigurePeer
// performs the operation and has no confirmation step, so that clause is not asserted.
public sealed class DeregistrationTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // ---- C-049 -----------------------------------------------------------------------------------

    // B writes three changes and A learns B's head in a handshake without taking them. During a
    // partition A writes two more, and 91 days pass. A's two changes are not pruned: B has not
    // acknowledged them. A deregisters B: it reports the three changes of B it has not received, and
    // writes its audit event. Pruning resumes and removes A's two changes. B, back in reach, is
    // refused as deregistered and fences itself; A pulls nothing more from it, so B's three changes
    // are lost. B returns only by a seed, after A registers it again, acknowledging the number of the
    // changes that A pruned and B never acknowledged, which are its two (C-165); the seeded site opens,
    // replicates with A in both directions, and agrees with it.
    [CaseFact("C-049", "K-4", "K-1")]
    public async Task C049_a_peer_deregistered_with_unacknowledged_changes_releases_pruning_and_returns_only_by_a_seed_after_it_is_registered_again()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var siteB = (await w.Replication(w.B)).Site;
        var streamB = await w.CurrentStream(w.B);
        var fromB = new List<EntityRef>();
        ChangeRef lastOfB = default;
        foreach (var key in new[] { "b1", "b2", "b3" })
        {
            var written = await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, key, key));
            fromB.Add(written.Value);
            lastOfB = written.Last();
        }

        await w.Handshake(w.A, w.B);
        AssertSetup((await w.Replication(w.A)).PeerOf(siteB)!.ReportedHeads[streamB] == lastOfB.Coordinates.Sequence, "A to have learned B's head");

        await w.Cut(w.A, w.B);
        var a1 = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "a1", "A1"))).Last();
        var a2 = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "a2", "A2"))).Last();
        await w.Elapse(PastTheAge);

        var pruned = (await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned;
        Assert.DoesNotContain(pruned, c => c.Id == a1.Id || c.Id == a2.Id);

        var deregistered = await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        Assert.Equal(3, deregistered.Value.UnreceivedChanges);
        Assert.Equal(PeerStatus.Deregistered, (await w.Replication(w.A)).PeerOf(siteB)?.Status);
        Assert.Contains(
            (await w.Registers(w.A)).AuditEvents.Values,
            e => e.Action == AuditActions.PeerChanged && e.Site == siteA && e.Class == AuditClass.Administrative && e.Hlc == deregistered.Hlc);

        var prunedNow = (await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned;
        Assert.Contains(prunedNow, c => c.Id == a1.Id);
        Assert.Contains(prunedNow, c => c.Id == a2.Id);

        await w.Heal(w.A, w.B);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedDeregistered);
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(w.B)).ReadOnly);
        (await w.Report(w.B)).AssertAlertActive(AlertKind.DeregisteredByPeer);

        var settled = await w.Settle();
        Assert.DoesNotContain(settled, r => r.Puller == w.A && r.Responder == w.B);
        Assert.All(settled.Where(r => r.Puller == w.B), r => r.AssertExchange(ExchangeResult.RefusedDeregistered));
        foreach (var project in fromB)
        {
            Assert.False((await w.Registers(w.A)).Projects.ContainsKey(project.Id), "K-4: B's unreceived changes are lost to A.");
        }

        var registered = await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register) { AcknowledgedPrunedChanges = 2 });
        Assert.Contains(
            (await w.Registers(w.A)).AuditEvents.Values,
            e => e.Action == AuditActions.PeerChanged && e.Site == siteA && e.Class == AuditClass.Administrative && e.Hlc == registered.Hlc);
        var seeded = await w.SeedFrom(w.A, w.B, stop: true);
        Assert.Equal(RestoreStep.Adopted, seeded.Step);
        var b2 = seeded.Instance;
        await w.CompleteAssertOpen(b2, w.A);

        var afterSeed = await w.Settle();
        Assert.NotEmpty(afterSeed);
        Assert.All(afterSeed, r => r.AssertExchange(ExchangeResult.Completed));
        Assert.Contains(afterSeed, r => r.Puller == w.A && r.Responder == b2);
        Assert.Equal(PeerStatus.Enabled, (await w.Replication(w.A)).PeerOf(siteB)?.Status);
        foreach (var project in fromB)
        {
            Assert.False((await w.Registers(b2)).Projects.ContainsKey(project.Id), "K-4: what B never served returns by no seed.");
        }

        await w.AssertFreshOk(w.A, b2);
    }

    // ---- C-049: rule test of K-4 -----------------------------------------------------------------

    // During a partition A deletes p and 91 days pass: B is not current and has not acknowledged the
    // delete, so retention at A purges nothing. Deregistering B releases that hold too: A is then a
    // site with no peer, and only the age conditions apply.
    [CaseFact("C-049", "K-4")]
    public async Task C049_deregistering_a_peer_releases_its_hold_on_retention()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Elapse(PastTheAge);

        Assert.Empty((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        Assert.Equal(new[] { page }, (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
    }

    // A seed whose read-only incarnation call meets the deregistered refusal treats the exporter,
    // for the load, as a peer it cannot reach: it adopts and opens, not degraded. From the moment
    // it opens it is fenced by that refusal: read-only, with the alert. Once A registers B again and
    // an exchange completes, the seeded instance writes, and the two converge (lead's ruling on K-4).
    // The engine registers nothing before a seed (Engine/SimulatedWorld.cs registers only while the
    // world is built), so this state is reached through the contract's SeedSite as it stands.
    [CaseFact("C-049", "K-4")]
    public async Task C049_a_site_seeded_from_a_peer_that_deregistered_it_opens_fenced_and_writes_once_registered_again_and_an_exchange_completes()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));

        var seeded = await w.SeedFrom(w.A, w.B);
        Assert.Equal(RestoreStep.Open, seeded.Step);
        var b2 = seeded.Instance;
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(b2)).ReadOnly);
        (await w.Report(b2)).AssertAlertActive(AlertKind.DeregisteredByPeer);
        (await w.Act(new CreateProject(b2, w.Admin, "early", "Early"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.DeregisteredByPeer);

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        Assert.Equal(PeerStatus.Enabled, (await w.Replication(w.A)).PeerOf(siteB)?.Status);
        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.Completed);
        Assert.Null((await w.Replication(b2)).ReadOnly);
        (await w.Report(b2)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        var written = (await w.ActAssertCommitted(new CreateProject(b2, w.Admin, "late", "Late"))).Value;

        await w.Settle();
        Assert.True((await w.Registers(w.A)).Projects.ContainsKey(written.Id), "The seeded site's write reaches the peer once it is registered again.");
        await w.AssertFreshOk(w.A, b2);
    }

    // ---- C-077: rule tests of K-4 ----------------------------------------------------------------

    // B writes e, which A has not pulled, and A deregisters B. B's pull is refused: it fences itself
    // read-only. A registers B again, which makes it an enabled peer, and B's next pull completes:
    // the fence lifts, the alert clears, and B writes again under the same incarnation, which was
    // never retired. What it wrote before, e, reaches A, since nothing has been pruned (lead's
    // ruling on K-4: that fence is not the retirement of I-8).
    [CaseFact("C-077", "K-4")]
    public async Task C077_a_running_deregistered_peer_registered_again_writes_again_under_its_incarnation_after_an_exchange_and_its_earlier_writes_reach_the_peer()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var streamB = await w.CurrentStream(w.B);
        var earlier = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "earlier", "Earlier"))).Value;

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedDeregistered);
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(w.B)).ReadOnly);

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        Assert.Equal(PeerStatus.Enabled, (await w.Replication(w.A)).PeerOf(siteB)?.Status);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        var atB = await w.Replication(w.B);
        Assert.Null(atB.ReadOnly);
        Assert.Equal(streamB.Incarnation, atB.CurrentIncarnation);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);

        var after = await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "after", "After"));
        Assert.Equal(streamB, after.Last().Coordinates.Stream);

        await w.Settle();
        var atA = await w.Registers(w.A);
        Assert.True(atA.Projects.ContainsKey(earlier.Id), "K-4: what B wrote before it was deregistered reaches A once B is registered again.");
        Assert.True(atA.Projects.ContainsKey(after.Value.Id));
        Assert.True((await w.Replication(w.A)).IncarnationOf(streamB.Incarnation)?.IsCurrent, "B's incarnation was never retired.");
        await w.AssertFreshOk(w.A, w.B);
    }

    // After a settle A deregisters B, which has nothing A has not received. B, not knowing, writes
    // y. B's next pull is refused as deregistered: it fences itself, alerts and refuses writes. A
    // settle takes no exchange from A to B, and B's pulls go on being refused, so y reaches nobody.
    // The fence and its alert stand; A goes on writing.
    [CaseFact("C-077", "K-4", "I-8")]
    public async Task C077_the_deregistered_peer_is_pulled_from_no_more_so_what_it_wrote_reaches_nobody_and_its_fence_and_alert_stand()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();

        var deregistered = await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        Assert.Equal(0, deregistered.Value.UnreceivedChanges);
        var late = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "late", "Late"))).Value;

        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedDeregistered);
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(w.B)).ReadOnly);
        (await w.Report(w.B)).AssertAlertActive(AlertKind.DeregisteredByPeer);
        (await w.Act(new CreateProject(w.B, w.Admin, "later", "Later"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.DeregisteredByPeer);

        var settled = await w.Settle();
        Assert.DoesNotContain(settled, r => r.Puller == w.A && r.Responder == w.B);
        Assert.All(settled.Where(r => r.Puller == w.B), r => r.AssertExchange(ExchangeResult.RefusedDeregistered));
        Assert.False((await w.Registers(w.A)).Projects.ContainsKey(late.Id), "K-4: what the deregistered site wrote reaches nobody.");

        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(w.B)).ReadOnly);
        (await w.Report(w.B)).AssertAlertActive(AlertKind.DeregisteredByPeer);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "survivor", "Survivor"));
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the world did not reach the state the test arranged.");
}
