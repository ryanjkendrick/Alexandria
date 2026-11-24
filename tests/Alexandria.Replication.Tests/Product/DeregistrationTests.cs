using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// Deregistration (K-4) beyond the specification tests: a restore whose read-only call meets the
// deregistered refusal; what may be deregistered; and what the count of changes not received holds.
public sealed class DeregistrationTests
{
    // K-4 (pins the deregistered refusal at a restore's load): B is backed up, then A deregisters
    // it. The restore of B, rejoining with the operator's acknowledgement, treats A as a peer it
    // cannot reach, opens degraded, and is fenced by the refusal from the moment it opens, with the
    // alert. Once A registers B again and an exchange completes, it writes, and the sites converge.
    [Fact]
    public async Task A_restore_whose_call_meets_the_deregistered_refusal_opens_degraded_and_fenced_until_registered_again()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        if (restored.Step == RestoreStep.Replaying)
        {
            restored = await w.Act(new CompleteRestore(restored.Instance));
        }

        Assert.Equal(RestoreStep.OpenDegraded, restored.Step);
        var b2 = restored.Instance;
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(b2)).ReadOnly);
        (await w.Report(b2)).AssertAlertActive(AlertKind.DeregisteredByPeer);
        (await w.Act(new CreateProject(b2, w.Admin, "early", "Early"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.DeregisteredByPeer);

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.Completed);
        Assert.Null((await w.Replication(b2)).ReadOnly);
        var late = (await w.ActAssertCommitted(new CreateProject(b2, w.Admin, "late", "Late"))).Value;
        await w.Settle();
        Assert.True((await w.Registers(w.A)).Projects.ContainsKey(late.Id));
        await w.AssertFreshOk(w.A, b2);
    }

    // K-4 (pins what may be deregistered): a site that is no peer here, this site itself, and a peer
    // already deregistered are refused as invalid, and nothing is written.
    [Fact]
    public async Task Only_a_registered_peer_may_be_deregistered()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        (await w.Act(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister))).AssertRefused(RefusalKind.Invalid);
        (await w.Act(new ConfigurePeer(w.B, w.Admin, w.B, PeerAction.Deregister))).AssertRefused(RefusalKind.Invalid);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        (await w.Act(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister))).AssertRefused(RefusalKind.Invalid);
    }

    // K-4 (pins the count): it counts the peer's own changes this site has heard of and not received,
    // from the heads the peer last reported, and nothing of this site's own streams.
    [Fact]
    public async Task Deregistering_counts_the_peers_own_changes_reported_and_not_received()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        foreach (var key in new[] { "b1", "b2" })
        {
            await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, key, key));
        }

        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "a1", "A1"));
        await w.Handshake(w.A, w.B);
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "b3", "B3"));

        var deregistered = await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        Assert.Equal(2, deregistered.Value.UnreceivedChanges);
    }

    // K-4 (pins the fence from the moment a seed opens whose call met the deregistered refusal; the
    // review's G7): A deregisters B; B is seeded again from A without being registered again,
    // stopped before catching up, and completed with no exchange at all. It is fenced from the
    // moment it opens: its first write is refused as read-only for that reason.
    [Fact]
    public async Task A_seed_whose_call_met_the_deregistered_refusal_is_fenced_from_the_moment_it_opens()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));

        var seeded = await w.SeedFrom(w.A, w.B, stop: true);
        var opened = seeded.Step is RestoreStep.Open or RestoreStep.OpenDegraded ? seeded : await w.Act(new CompleteRestore(seeded.Instance));
        Assert.True(opened.Step is RestoreStep.Open or RestoreStep.OpenDegraded, $"Setup: expected the seed to open ({opened.Step}).");
        (await w.Act(new CreatePage(seeded.Instance, w.Admin, project, "after", "Text")))
            .AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.DeregisteredByPeer);
    }
}
