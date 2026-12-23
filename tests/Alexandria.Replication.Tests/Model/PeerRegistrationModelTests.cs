using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings of decision 95 on K-4: enabling replication after an isolated restore registers the peer, as a restore that rejoins does; and a restore that
// could not register its peer in its adoption registers it, row and audit event together, at the peer's first answer at which the site may write, and not before. These
// run on the model alone, whichever implementation the run selects.
public sealed class PeerRegistrationModelTests
{
    // K-4 (decision 95): "Enabling replication after an isolated restore is such a restore, and registers the peer at the answer to the enable's call." In the world
    // whose sites start unregistered A holds no row for B. A is restored alone from a backup (A#2) and replication is then enabled: B's answer shows no incarnation of A
    // above A#2's, so the enable adopts nothing afresh, and it registers B at that answer, with the audit event.
    [RuleFact("K-4", "I-6")]
    public async Task K4_enabling_after_an_isolated_restore_registers_the_peer_at_the_answer_to_its_call()
    {
        await using var w = await ModelWorld(registerPeers: false);
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = false, ReplaceInstance = true })).Instance;
        AssertSetup((await w.Replication(a2)).Peers.Count == 0, "A#2 to hold no peer row");
        var incarnation = (await w.Replication(a2)).CurrentIncarnation;

        var enabled = await w.Act(new EnableReplication(a2));

        AssertSetup(enabled.Refusal is null && (await w.Replication(a2)).CurrentIncarnation == incarnation, "the enable to adopt nothing afresh");
        Assert.Contains((await w.Replication(a2)).Peers, p => p.Peer == siteB && p.Status == PeerStatus.Enabled);
        Assert.Single(await RegistrationsOf(w, a2, siteB));
    }

    // The same where the enable adopts afresh: A#2 is restored alone beside A, and A#3 then beside both, rejoining, so B learns from A#3's replay an incarnation of A
    // adopted above A#2's. Enabling replication at A#2 adopts afresh (I-6), and that adoption registers B.
    [RuleFact("K-4", "I-6")]
    public async Task K4_an_enable_that_adopts_afresh_registers_the_peer_in_that_adoption()
    {
        await using var w = await ModelWorld(registerPeers: false);
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = false, ReplaceInstance = false })).Instance;
        await w.Elapse(TimeSpan.FromSeconds(1)); // A#3 adopts later than A#2.
        var a3 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false })).Instance;
        var third = (await w.Replication(a3)).CurrentIncarnation;
        AssertSetup((await w.Replication(w.B)).Incarnations.Any(i => i.Incarnation == third && i.IsCurrent), "B to hold A#3 as A's current incarnation");
        AssertSetup((await w.Replication(a2)).Peers.Count == 0, "A#2 to hold no peer row");
        var before = (await w.Replication(a2)).CurrentIncarnation;

        var enabled = await w.Act(new EnableReplication(a2));

        AssertSetup(enabled.Refusal is null && (await w.Replication(a2)).CurrentIncarnation != before, "the enable to adopt afresh");
        Assert.Contains((await w.Replication(a2)).Peers, p => p.Peer == siteB && p.Status == PeerStatus.Enabled);
        var registration = Assert.Single(await RegistrationsOf(w, a2, siteB));
        var adoption = (await w.Registers(a2)).AuditEvents.Values.Single(e => e.Action == AuditActions.IncarnationAdopted && e.Origin.Stream == registration.Origin.Stream);
        Assert.Equal(adoption.Hlc, registration.Hlc);
    }

    // K-4 (decision 95): the restore registers its peer "at the peer's first answer at which the site may write, the row and its audit event in one transaction". A is
    // restored rejoining with B out of reach (A#2), stopped before its replay, and reboots with its wall clock half a year ahead and the flag off: it is not a site with
    // no peer (T-5), so its time awaits corroboration, and B's clock does not corroborate it. B's answer to A#2's pull is the first, and A#2 may not write at it: nothing
    // is registered. A#2's clock is set back within the bound of its last HLC; at B's next answer A#2 may write, and registers B, row and event together.
    [RuleFact("K-4", "T-5")]
    public async Task K4_a_restore_registers_its_peer_at_the_first_answer_at_which_it_may_write()
    {
        await using var w = await ModelWorld(registerPeers: false);
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        await w.Heal(a2, w.B);
        await w.Clock(a2, new ClockStep.Reboot(TimeSpan.Zero, OperatingSystemSynchronised: false) { WallClockError = TimeSpan.FromDays(182) });
        AssertSetup((await w.Replication(a2)).Peers.Count == 0, "A#2 to hold no peer row");

        AssertSetup((await w.Pull(a2, w.B)).Result == ExchangeResult.Completed, "B to answer A#2's pull");
        Assert.Empty((await w.Replication(a2)).Peers);
        Assert.Empty(await RegistrationsOf(w, a2, siteB));

        var replication = await w.Replication(a2);
        var last = replication.Incarnations.Single(i => i.IsCurrent && i.Incarnation == replication.CurrentIncarnation).AdoptionHlc!.Value;
        await w.Clock(a2, new ClockStep.SetWallClock(DateTimeOffset.FromUnixTimeMilliseconds(last.PhysicalMilliseconds) + TimeSpan.FromMinutes(1)));
        AssertSetup((await w.Pull(a2, w.B)).Result == ExchangeResult.Completed, "B to answer A#2's next pull");

        Assert.Contains((await w.Replication(a2)).Peers, p => p.Peer == siteB && p.Status == PeerStatus.Enabled);
        Assert.Single(await RegistrationsOf(w, a2, siteB));
    }

    // K-4 (decision 95): an instance that can never write again never registers its peer, and purges nothing. A#2 is restored rejoining with B out of reach, and
    // opens degraded; A#3 is then restored beside it from the same backup and replays from B, which learns that A#2 is retired. A#2's next pull of B is answered, and
    // tells it so: it is fenced for good (I-8), and that answer registers nothing. 91 days on, its retention issues nothing.
    [RuleFact("K-4", "I-8", "X-3")]
    public async Task K4_an_instance_that_can_never_write_again_never_registers_its_peer_and_purges_nothing()
    {
        await using var w = await ModelWorld(registerPeers: false);
        var siteB = (await w.Replication(w.B)).Site;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "old", "Old"))).Value;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, project));
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = true, OpenDegradedIfUnreachable = true })).Instance;
        await w.Elapse(TimeSpan.FromSeconds(1)); // A#3 adopts later than A#2.
        var a3 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false })).Instance;
        await w.Heal(a2, w.B);
        await w.Heal(a3, w.B);
        AssertSetup((await w.Pull(a3, w.B)).Result == ExchangeResult.Completed, "B to learn A#3 from its replay");

        AssertSetup((await w.Pull(a2, w.B)).Result == ExchangeResult.Completed, "B to answer A#2's pull");

        AssertSetup((await w.Replication(a2)).ReadOnly == ReadOnlyReason.IncarnationRetired, "A#2 to be fenced for good");
        Assert.Empty((await w.Replication(a2)).Peers);
        Assert.Empty(await RegistrationsOf(w, a2, siteB));
        await w.Elapse(TimeSpan.FromDays(91));
        Assert.Empty((await w.RunJob(a2, SiteJob.Retention)).PurgesIssued);
    }

    // K-4: "Loading a seed registers the exporter at the seeded site as an enabled peer, in the adoption, with the audit event that any registration writes." A seed two
    // hours old is loaded at B with its exporter out of reach and the flag off, so the adoption is refused (T-5): nothing is registered. Where B#2 then starts in a new
    // boot, the time no better, the start attempts the adoption and is refused again (T-5), and there is still no peer row. Once the operating system reports its clock
    // synchronised, a completion adopts: the row and its audit event are there, and no event says that a site with no peer accepted a time, which B#2 never was.
    [RuleTheory("K-4", "T-5")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task K4_a_seed_load_whose_adoption_is_refused_registers_its_exporter_only_in_the_adoption_that_succeeds(bool restarts)
    {
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(
            WorldSpec.TwoSites with { Sites = new ValueList<SiteSpec>([new SiteSpec("A"), new SiteSpec("B") { OperatingSystemSynchronised = false }]) },
            TestContext.Current.CancellationToken));
        var siteA = (await w.Replication(w.A)).Site;
        var export = await w.ExportSeed(w.A);
        await w.Elapse(TimeSpan.FromHours(2));
        await w.Cut(w.A, w.B);

        var seeded = await w.Act(new SeedSite(export, w.B) { StopBeforeReplay = true });

        var b2 = seeded.Instance;
        AssertSetup(seeded.Refusal is { ReadOnlyReason: ReadOnlyReason.ClockUncorroborated } && seeded.Incarnation is null, "the adoption to be refused as uncorroborated");
        Assert.Empty((await w.Replication(b2)).Peers);
        if (restarts)
        {
            await w.Clock(b2, new ClockStep.Reboot(TimeSpan.Zero, OperatingSystemSynchronised: false));
            Assert.Empty((await w.Replication(b2)).Peers);
        }

        await w.Clock(b2, new ClockStep.SetOperatingSystemSynchronised(true));
        var completed = await w.Act(new CompleteRestore(b2));

        AssertSetup(completed.Step == RestoreStep.Open, $"B#2 to adopt and open: {completed.Step}");
        await w.ActAssertCommitted(new CreateProject(b2, w.Admin, "after", "After"));
        var peer = Assert.Single((await w.Replication(b2)).Peers);
        Assert.Equal((siteA, PeerStatus.Enabled), (peer.Peer, peer.Status));
        var registration = Assert.Single(await RegistrationsOf(w, b2, siteA));
        var own = (await w.Registers(b2)).AuditEvents.Values.Where(e => e.Origin.Stream == registration.Origin.Stream).ToList();
        Assert.Equal(own.Single(e => e.Action == AuditActions.IncarnationAdopted).Hlc, registration.Hlc);
        Assert.DoesNotContain(own, e => e.Action == AuditActions.ClockAcceptedWithoutPeer);
    }

    /// <summary>The audit events of a registration of <paramref name="peer"/> that <paramref name="instance"/> wrote under its current incarnation.</summary>
    private static async Task<List<AuditEventView>> RegistrationsOf(SpecWorld w, SiteRef instance, SiteId peer)
    {
        var stream = await w.CurrentStream(instance);
        var target = new EntityRef(EntityKind.Site, new EntityId(peer.Value));
        return [.. (await w.Registers(instance)).AuditEvents.Values.Where(e => e.Action == AuditActions.PeerChanged && e.Target == target && e.Origin.Stream == stream)];
    }

    private static async Task<SpecWorld> ModelWorld(bool registerPeers = true) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(
            WorldSpec.TwoSites with { RegisterPeers = registerPeers }, TestContext.Current.CancellationToken));
}
