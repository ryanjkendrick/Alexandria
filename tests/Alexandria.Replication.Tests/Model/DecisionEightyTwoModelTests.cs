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

    // K-4, decision 82: "The alert ends at an answer credited to the peer's current incarnation (K-1), and at a refusal of another kind, as deregistered or for a rule
    // version, whichever instance of the peer gives it ... A completed exchange answered by an old instance of the peer does not end it". In each case below the alert
    // stands at B as in seed c42: A's current instance has not registered B and refused B's pull, while A#1, an old instance, has. Here A#1 deregisters B and B pulls
    // it: the refusal as deregistered ends the alert. The model kept its record of the refusal as not registered.
    [RuleFact("K-4", "K-1")]
    public async Task M84_a_refusal_as_deregistered_by_an_old_instance_ends_the_alert_at_a_running_site()
    {
        await using var w = await ModelWorld();
        await AlertStandsAtB(w);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));

        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedDeregistered);

        AssertNoAlert(await w.Report(w.B));
    }

    // The same at an instance in maintenance, as in seed 4296: B is backed up while the alert stands and restored in place, stopped before its replay; A#1 then
    // deregisters B and B#2 pulls it. The refusal as deregistered ends the alert the backup brought.
    [RuleFact("K-4", "K-1", "I-6")]
    public async Task M84_a_refusal_as_deregistered_ends_the_alert_at_an_instance_in_maintenance()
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

    // A refusal for the rule version that the responder sends ends the alert, whichever instance sends it: A#1 runs a build whose minimum rule version is above B's,
    // and refuses B's pull.
    [RuleFact("K-4", "P-9")]
    public async Task M84_a_refusal_for_the_rule_version_by_an_old_instance_ends_the_alert()
    {
        await using var w = await ModelWorld();
        await AlertStandsAtB(w);
        await w.SetBuild(w.A, Builds.Rules(2, 2));

        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        AssertNoAlert(await w.Report(w.B));
    }

    // The control: a completed exchange answered by the old instance leaves the alert (decision 58, kept by decision 82). This passed before the change too.
    [RuleFact("K-4", "K-1")]
    public async Task M84_a_completed_exchange_answered_by_an_old_instance_leaves_the_alert()
    {
        await using var w = await ModelWorld();
        await AlertStandsAtB(w);

        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);

        (await w.Report(w.B)).AssertAlertActive(AlertKind.PeerNotRegistered);
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Seed c42's start: in the unregistered world, A is backed up and then registers B; A is restored beside from the backup (A#2), so its current instance has not
    /// registered B; B pulls A#2 and is refused as not registered, and the alert stands at B. A#1 is an old instance that has registered B.
    /// </summary>
    private static async Task<SiteRef> AlertStandsAtB(SpecWorld w)
    {
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false })).Instance;
        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.NotRegistered);
        AssertSetup((await w.Report(w.B)).Alerts.Any(a => a.Kind == AlertKind.PeerNotRegistered && a.IsActive), "the alert to stand at B");
        return a2;
    }

    private static void AssertNoAlert(SiteReport report) =>
        Assert.DoesNotContain(report.Alerts, a => a.Kind == AlertKind.PeerNotRegistered && a.IsActive);

    private static async Task<SpecWorld> ModelWorld() =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(
            WorldSpec.TwoSites with { RegisterPeers = false }, TestContext.Current.CancellationToken));
}
