using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the thirteenth round of the fuzzer of P0-17 showed wrong, one test for each, through the contract. The histories are the fuzzer's own (reduced), step
// for step where the contract can express them, or the shapes it built; the seed and the set (c the current generator, l the gate's long run) are named at each test. Most run
// against whichever implementation the run selects. Those marked "the model only" build their world on the reference model whatever the run selects: they show the model where
// the product on this branch does not yet do what the round ruled (the product's changes of the round are on a branch of their own), or where the contract cannot reach the state.
public sealed class FuzzRoundThirteenModelTests
{
    // ---- M3, c19: T-5, R-7 ---------------------------------------------------------------------------------------------

    // Seed c19, as C-119 builds it: A, a site with no peer, reboots with its clock two hours ahead and accepts the time with an audit event (T-5). The event names the site and
    // carries no actor: the site accepts by rule, and no principal acts (decision 61).
    [RuleFact("T-5", "R-7")]
    public async Task Fc19_the_audit_event_of_a_time_accepted_without_a_peer_carries_no_actor()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        await w.Clock(w.A, new ClockStep.Reboot(TimeSpan.FromHours(2), OperatingSystemSynchronised: false));
        (await w.Act(new CreateProject(w.A, w.Admin, "after", "After the reboot"))).AssertCommitted();
        var siteA = (await w.Replication(w.A)).Site;
        var audit = (await w.Registers(w.A)).AuditEvents.Values.Single(e => e.Action == AuditActions.ClockAcceptedWithoutPeer);

        var change = (await w.Log(w.A)).Changes.Single(c => c.Envelope.EntityId == audit.AuditEvent.Id);

        Assert.Equal(siteA, audit.Site);
        Assert.Equal<EntityRef?>(new EntityRef(EntityKind.Site, new EntityId(siteA.Value)), audit.Target);
        Assert.Null(change.Envelope.ActorId);
    }
}
