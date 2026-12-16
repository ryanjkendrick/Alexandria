using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's reading that seed 4296 of a hosted survey showed and decision 82 settles (item M84): the alert of a refusal as not registered ends at a refusal of
// another kind, whichever instance of the peer gives it. These run on the model alone, whichever implementation the run selects.
public sealed class DecisionEightyTwoModelTests
{
    // ---- M84: K-4 (decision 82) ------------------------------------------------------------------------------------------------------------------

    // K-4, decision 82: "The alert ends at an answer credited to the peer's current incarnation (K-1), and at an exchange refused in another way, as deregistered or for
    // a rule version, whichever instance of the peer answers it ... A completed exchange answered by an old instance of the peer does not end it". In each case below the
    // alert stands at B as in seed c42: A#2, A's current instance, has not registered B and refused B's pull, while A#1, an old instance, has registered B. The model kept
    // its record of the refusal as not registered at every refusal of another kind.

    // Shape 1: a running site, refused as deregistered by the peer's current instance. A#2 registers B and deregisters it; B pulls A#2. The alert ends.
    [RuleFact("K-4", "K-1")]
    public async Task M84_shape1_a_refusal_as_deregistered_ends_the_alert_at_a_running_site()
    {
        await using var w = await ModelWorld();
        var a2 = await AlertStandsAtB(w);
        await w.ActAssertCommitted(new ConfigurePeer(a2, w.Admin, w.B, PeerAction.Register));
        await w.ActAssertCommitted(new ConfigurePeer(a2, w.Admin, w.B, PeerAction.Deregister));

        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.RefusedDeregistered);

        AssertNoAlert(await w.Report(w.B));
    }

    // Shape 5: an old instance of the peer refuses as deregistered. A#1 deregisters B and B pulls it: the alert ends there and B is fenced (K-4). B then pulls A#2, the
    // current instance, which refuses as not registered: the alert is back, and B still holds the fence.
    [RuleFact("K-4", "K-1")]
    public async Task M84_shape5_a_refusal_as_deregistered_by_an_old_instance_ends_the_alert_until_the_current_one_refuses_again()
    {
        await using var w = await ModelWorld();
        var a2 = await AlertStandsAtB(w);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));

        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedDeregistered);

        AssertNoAlert(await w.Report(w.B));
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(w.B)).ReadOnly);
        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.NotRegistered);
        (await w.Report(w.B)).AssertAlertActive(AlertKind.PeerNotRegistered);
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(w.B)).ReadOnly);
    }

    // Shape 2: an instance in maintenance, as in seed 4296. B is backed up while the alert stands and restored in place, stopped before its replay; A#1 then
    // deregisters B and B#2 pulls it. The refusal as deregistered ends the alert the backup brought.
    [RuleFact("K-4", "K-1", "I-6")]
    public async Task M84_shape2_a_refusal_as_deregistered_ends_the_alert_at_an_instance_in_maintenance()
    {
        await using var w = await ModelWorld();
        await AlertStandsAtB(w);
        var backup = await w.TakeBackup(w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true });
        AssertSetup(restored.Refusal is null && (await w.Replication(restored.Instance)).Mode == SiteMode.Maintenance, "B#2 to adopt and stay in maintenance");
        AssertSetup((await w.Report(restored.Instance)).Alerts.Any(a => a.Kind == AlertKind.PeerNotRegistered && a.IsActive), "the backup to bring the alert");
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));

        (await w.Pull(restored.Instance, w.A)).AssertExchange(ExchangeResult.RefusedDeregistered);

        AssertNoAlert(await w.Report(restored.Instance));
    }

    // At a restore's read-only call: B is backed up while the alert stands; A#2, A's current instance, registers B and then deregisters it; B is restored in place from
    // the backup, and its incarnation call to A#2 is refused as deregistered. That refusal ends the alert the backup brought.
    [RuleFact("K-4", "I-6")]
    public async Task M84_a_restores_read_only_call_refused_as_deregistered_ends_the_alert()
    {
        await using var w = await ModelWorld();
        var a2 = await AlertStandsAtB(w);
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new ConfigurePeer(a2, w.Admin, w.B, PeerAction.Register));
        await w.ActAssertCommitted(new ConfigurePeer(a2, w.Admin, w.B, PeerAction.Deregister));

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true });

        AssertNoAlert(await w.Report(restored.Instance));
    }

    // Shape 3: the peer's build refuses the site's request for its rule version, and the instance that refuses is an old one: A#1 runs a build whose minimum rule
    // version is above B's. The alert ends.
    [RuleFact("K-4", "P-9")]
    public async Task M84_shape3_a_refusal_for_the_rule_version_by_the_peers_build_ends_the_alert()
    {
        await using var w = await ModelWorld();
        await AlertStandsAtB(w);
        await w.SetBuild(w.A, Builds.Rules(2, 2));

        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        AssertNoAlert(await w.Report(w.B));
    }

    // Shape 4b: the site's own build is the one too new: B runs a build whose minimum rule version is above A's, holds A#2 as A's current incarnation, and pulls A#1, an
    // old instance. The exchange is refused for the rule version and the alert ends: no crediting applies to a refusal.
    [RuleFact("K-4", "P-9")]
    public async Task M84_shape4b_a_refusal_for_the_rule_version_of_the_sites_own_build_ends_the_alert_whichever_instance_answers()
    {
        await using var w = await ModelWorld();
        var a2 = await AlertStandsAtB(w);
        await BLearnsTheCurrentInstance(w, a2);
        var current = (await w.Replication(a2)).CurrentIncarnation;
        AssertSetup((await w.Replication(w.B)).Incarnations.Any(i => i.Incarnation == current && i.IsCurrent), "B to hold A#2 as A's current incarnation");
        await w.SetBuild(w.B, Builds.Rules(2, 2));

        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        AssertNoAlert(await w.Report(w.B));
    }

    // Shape 6, the control: a completed exchange answered by the old instance leaves the alert (decision 58, kept by decision 82). This passed before the change too.
    [RuleFact("K-4", "K-1")]
    public async Task M84_shape6_a_completed_exchange_answered_by_an_old_instance_leaves_the_alert()
    {
        await using var w = await ModelWorld();
        await BLearnsTheCurrentInstance(w, await AlertStandsAtB(w));

        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);

        (await w.Report(w.B)).AssertAlertActive(AlertKind.PeerNotRegistered);
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Seed c42's start: in the unregistered world, A is backed up and then registers B; A is restored beside from the backup (A#2), so its current instance has not
    /// registered B; B pulls A#2 and is refused as not registered, and the alert stands at B. A#1 is an old instance that has registered B. K-4 (decision 91): a restore
    /// that rejoins registers the peer it was pointed at when that peer answers, so B is out of reach while A#2 is restored, and A#2 opens degraded; B's pull of A#2 is
    /// not B answering A#2, and A#2 still holds no row for B.
    /// </summary>
    private static async Task<SiteRef> AlertStandsAtB(SpecWorld w)
    {
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await w.Cut(w.A, w.B);
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
        await w.Heal(w.A, w.B);
        await w.Heal(a2, w.B); // a new instance takes the links its site had, down here.
        AssertSetup((await w.Replication(a2)).Peers.Count == 0, "A#2 to hold no peer row");
        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.NotRegistered);
        AssertSetup((await w.Report(w.B)).Alerts.Any(a => a.Kind == AlertKind.PeerNotRegistered && a.IsActive), "the alert to stand at B");
        return a2;
    }

    /// <summary>
    /// B learns that A#2 is A's current instance from A#2's pull, which B answers; K-4 (decision 91): A#2 registers B then, as the peer its restore was pointed at. B
    /// has pulled nothing since, and the alert still stands.
    /// </summary>
    private static async Task BLearnsTheCurrentInstance(SpecWorld w, SiteRef a2)
    {
        AssertSetup((await w.Pull(a2, w.B)).Result == ExchangeResult.Completed, "B to answer A#2's pull");
        AssertSetup((await w.Report(w.B)).Alerts.Any(a => a.Kind == AlertKind.PeerNotRegistered && a.IsActive), "the alert to stand at B still");
    }

    private static void AssertNoAlert(SiteReport report) =>
        Assert.DoesNotContain(report.Alerts, a => a.Kind == AlertKind.PeerNotRegistered && a.IsActive);

    private static async Task<SpecWorld> ModelWorld() =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(
            WorldSpec.TwoSites with { RegisterPeers = false }, TestContext.Current.CancellationToken));
}
