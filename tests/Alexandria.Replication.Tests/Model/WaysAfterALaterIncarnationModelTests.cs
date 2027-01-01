using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// I-6 (decision 159): "the new incarnation adopts above every other incarnation of its site that those rows or an answer name. One that neither names may have been adopted above it." A is the site and B
// its peer. A#2 was restored while its clock stood two hours ahead, and B knows it; it is lost since, and A's clock is right again. These are the ways that the backup document sends an operator then.
// They run on the model alone, whichever implementation the run selects.
public sealed class WaysAfterALaterIncarnationModelTests
{
    private static readonly TimeSpan Ahead = TimeSpan.FromHours(2);

    /// <summary>How long A#2 wrote after its adoption with nothing between: longer than the skew bound.</summary>
    private static readonly TimeSpan Gap = TimeSpan.FromMinutes(10);

    // ---- The backup that holds the peer deregistered ----------------------------------------------------------------------------------------------------

    // I-6: "One that is left with no peer (K-4) asks nobody and opens, and it is retired (I-8) when it meets a peer, registered again, that knows of such a one." The backup document: "The same restore
    // made again ends in the same way until the site's clock has passed that adoption."
    [RuleTheory("I-6", "I-8", "K-4", "I-5")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I6_a_restore_that_asks_nobody_is_retired_at_its_first_exchange_until_the_clock_has_passed_the_later_adoption(bool theSiteAsks)
    {
        await using var w = await World();
        var h = await LaterIncarnationKnownToB(w);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var again = await OpenedWithNoPeer(w, h);
            await w.ActAssertCommitted(new ConfigurePeer(again, w.Admin, w.B, PeerAction.Register));

            await Exchange(w, again, theSiteAsks);

            await AssertRetired(w, again, h.Later);
            Assert.Equal(h.Later, await CurrentAtB(w, h.SiteA));
            await w.Elapse(TimeSpan.FromMinutes(30));
        }

        await w.Elapse(Ahead);
        var stands = await OpenedWithNoPeer(w, h);
        await w.ActAssertCommitted(new ConfigurePeer(stands, w.Admin, w.B, PeerAction.Register));

        await Exchange(w, stands, theSiteAsks);

        await AssertStands(w, stands, h);
    }

    // The backup document: "Restored without --rejoin, the site opens isolated; the peer is registered at the site, and the site at the peer, before alexandria replication enable, which then asks the peer
    // and adopts above what it names." Then: "the peer defers the site's changes, and shows the alert of skew that names the site (rule T-4)", until its operator accepts them (T-6).
    [RuleFact("I-6", "K-4", "T-4", "T-6")]
    public async Task I6_the_same_backup_restored_isolated_adopts_above_the_later_incarnation_at_its_enabling()
    {
        await using var w = await World();
        var h = await LaterIncarnationKnownToB(w);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        var a3 = (await w.Restore(new RestoreBackup(h.Earlier) { WallClockOffset = TimeSpan.Zero })).Instance;
        var isolated = await w.Replication(a3);
        Assert.Equal(SiteMode.OpenIsolated, isolated.Mode);
        AssertSetup(AdoptionOf(isolated, isolated.CurrentIncarnation) < h.LaterAdoption, "the load to adopt below the later incarnation");
        await w.ActAssertCommitted(new ConfigurePeer(a3, w.Admin, w.B, PeerAction.Register));
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));

        var enabled = await w.Act(new EnableReplication(a3) { StopBeforeReplay = true });

        Assert.Equal((RestoreStep.Adopted, null), (enabled.Step, enabled.Refusal));
        var state = await w.Replication(a3);
        Assert.NotEqual(isolated.CurrentIncarnation, state.CurrentIncarnation);
        Assert.True(AdoptionOf(state, state.CurrentIncarnation) > h.LaterAdoption);
        await w.CompleteAssertOpen(a3, w.B);
        await Exchange(w, a3, siteAsks: false);
        await AssertStands(w, a3, h);

        var written = await WriteProject(w, a3, "new");
        (await w.Pull(w.B, a3)).AssertExchange(ExchangeResult.Completed);
        (await w.Replication(w.B)).AssertBufferHolds(written.Last, BufferReason.ClockSkew);
        Assert.Contains((await w.Report(w.B)).AssertAlertActive(AlertKind.ClockSkewDeferred), a => a.Origin == h.SiteA);
        await w.ActAssertCommitted(new AcceptSkew(w.B, w.Admin, a3));
        Assert.True(await Holds(w, w.B, written.Entity));
    }

    // ---- A backup of the retired instance itself --------------------------------------------------------------------------------------------------------

    // Decision 159: its rows "name the later incarnation too, since the exchange that retired it told it (I-5, row 160), and a restore of it then adopts above it also where nobody answers". I-6: "the new
    // instance retires that incarnation at what it had written, and serves its stream to the peer as any retired one (I-7)". A#3 was retired after it had registered B again, or before it had registered
    // it: then "the restore asks the peer it is pointed at" and "registers it in its adoption" (K-4).
    [RuleTheory("I-6", "I-5", "I-7", "I-3", "K-4")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task I6_a_backup_of_the_retired_instance_is_restored_above_the_later_one_and_brings_the_peer_what_that_instance_wrote(bool heldTheRowOfItsPeer, bool peerAnswers)
    {
        await using var w = await World(registered: heldTheRowOfItsPeer);
        var h = heldTheRowOfItsPeer ? await LaterIncarnationKnownToB(w) : await LaterIncarnationOfASiteWithNoRowOfItsPeer(w);
        var retired = await RetiredAfterWriting(w, h);
        if (!heldTheRowOfItsPeer)
        {
            AssertSetup((await w.Replication(retired.Instance)).Peers.Count == 0, "A#3 to hold no row of its peer");
            (await w.Pull(w.B, retired.Instance)).AssertExchange(ExchangeResult.NotRegistered);
        }

        AssertSetup(!await Holds(w, w.B, retired.Written.Entity), "B to lack what A#3 wrote");
        var backup = await w.TakeBackup(retired.Instance);
        var heads = (await w.Replication(w.B)).Cursors;
        if (!peerAnswers)
        {
            await w.Cut(retired.Instance, w.B);
        }

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, WallClockOffset = TimeSpan.Zero });

        var a4 = restored.Instance;
        var adopted = await w.Replication(a4);
        Assert.Equal(restored.Incarnation, adopted.CurrentIncarnation);
        Assert.True(AdoptionOf(adopted, adopted.CurrentIncarnation) > h.LaterAdoption);
        Assert.Equal((false, false), (adopted.IncarnationOf(h.Later)?.IsCurrent, adopted.IncarnationOf(retired.Incarnation)?.IsCurrent));
        Assert.Equal(retired.Written.Last.Coordinates.Sequence, adopted.IncarnationOf(retired.Incarnation)?.Fence);
        Assert.Equal(heldTheRowOfItsPeer || peerAnswers, adopted.Peers.Count != 0);
        if (peerAnswers)
        {
            Assert.Equal(heads[new OriginStream(h.SiteA, h.Later)].Received, adopted.HighWaterMark[new OriginStream(h.SiteA, h.Later)]);
        }
        else
        {
            Assert.Empty(adopted.HighWaterMark);
            await w.Heal(a4, w.B);
        }

        await PullTwice(w, a4);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a4))).Step);
        Assert.Equal(adopted.CurrentIncarnation, (await w.Replication(a4)).CurrentIncarnation);
        (await w.Pull(w.B, a4)).AssertExchange(ExchangeResult.Completed);
        await AssertStands(w, a4, h);
        Assert.Equal(retired.Written.Last.Coordinates.Sequence, (await w.Replication(w.B)).IncarnationOf(retired.Incarnation)?.Fence);
        Assert.True(await Holds(w, w.B, retired.Written.Entity));
    }

    // ---- The new instance defers in its replay --------------------------------------------------------------------------------------------------------------

    // Decision 159 (4): "What was written under that incarnation more than the bound later is deferred where no change between carries the clock on, also where the peer has accepted it; and so is what the
    // peer stamped after it had accepted it." The restore does not open over it (I-7). T-6: the override "may name the site itself where the deferred changes belong to an incarnation of the site that is
    // retired", "suffices, since it raises the site's clock to where the peer's was raised by the same changes, and the next exchange then passes the peer's".
    [RuleTheory("T-6", "T-4", "I-7", "I-6")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T6_a_restore_that_defers_what_its_own_site_wrote_later_opens_once_the_override_has_named_the_site_itself(bool acceptedByThePeer)
    {
        await using var w = await World();
        var h = await LaterIncarnationKnownToB(w, writesLate: true);
        await ReceivedByB(w, h, acceptedByThePeer);
        var ofB = acceptedByThePeer ? await WriteProject(w, w.B, "ofb") : null;
        var a4 = await RestoredFromTheRetired(w, h);

        await PullTwice(w, a4);

        await AssertWaitsForSkew(w, a4, [h.SiteA, .. acceptedByThePeer ? [h.SiteB] : Array.Empty<SiteId>()], [h.Late!.Value, .. ofB is null ? Array.Empty<ChangeRef>() : [ofB.Last]]);
        await w.ActAssertCommitted(new AcceptSkew(a4, w.Admin, a4));
        Assert.True(await Holds(w, a4, h.LatePage));
        await OpensAfterTheNextExchange(w, a4);
        Assert.True(ofB is null || await Holds(w, a4, ofB.Entity));
    }

    // "Where it does not, as where those changes have become stubs, which move no clock, the peer is named in a second run." T-6: the override "is refused as invalid when the named origin has none".
    [RuleFact("T-6", "T-3", "T-4", "I-7")]
    public async Task T6_where_only_the_peers_changes_are_deferred_the_override_names_the_peer()
    {
        await using var w = await World();
        var h = await LaterIncarnationKnownToB(w, writesLate: true);
        await ReceivedByB(w, h, accepted: true);
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(h.LatePage), "purged"));
        var a4 = await RestoredFromTheRetired(w, h);

        await PullTwice(w, a4);

        await AssertWaitsForSkew(w, a4, [h.SiteB]);
        (await w.Act(new AcceptSkew(a4, w.Admin, a4))).AssertRefused(RefusalKind.Invalid);
        Assert.Equal(RestoreStep.Replaying, (await w.Act(new CompleteRestore(a4))).Step);
        await w.ActAssertCommitted(new AcceptSkew(a4, w.Admin, w.B));
        await OpensAfterTheNextExchange(w, a4);
    }

    // Decision 159 (4): "A seed taken after the peer has accepted the changes does not wait: its adoption is stamped above the last HLC of the exporter (T-5), which is past them, and its cursors stand above
    // them. One taken before waits as a restore does, since a seed opens over nothing that waits for clock skew (I-7), and the same override ends it."
    [RuleTheory("T-5", "T-6", "I-7")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task T5_a_seed_waits_for_what_its_site_wrote_later_where_it_was_taken_before_the_peer_accepted_it(bool takenAfter, bool acceptedByThePeer)
    {
        await using var w = await World();
        var h = await LaterIncarnationKnownToB(w, writesLate: true);
        await ReceivedByB(w, h, accepted: takenAfter);
        var seed = await w.ExportSeed(w.B);
        if (acceptedByThePeer && !takenAfter)
        {
            await w.ActAssertCommitted(new AcceptSkew(w.B, w.Admin, h.A2));
        }

        var ofB = acceptedByThePeer ? await WriteProject(w, w.B, "ofb") : null;
        var seeded = await w.Act(new SeedSite(seed, h.A2) { StopBeforeReplay = true, WallClockOffset = TimeSpan.Zero });
        var a3 = seeded.Instance;
        Assert.True(AdoptionOf(await w.Replication(a3), seeded.Incarnation!.Value) > h.LaterAdoption);

        await PullTwice(w, a3);

        if (!takenAfter)
        {
            await AssertWaitsForSkew(w, a3, [h.SiteA, .. acceptedByThePeer ? [h.SiteB] : Array.Empty<SiteId>()], [h.Late!.Value]);
            await w.ActAssertCommitted(new AcceptSkew(a3, w.Admin, a3));
        }

        await OpensAfterTheNextExchange(w, a3, exchange: !takenAfter);
        Assert.True(await Holds(w, a3, h.LatePage));
        Assert.True(ofB is null || await Holds(w, a3, ofB.Entity));
        await AssertStands(w, a3, h);
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------------------------------------------------

    /// <param name="Earlier">The backup of A#1 to restore: it holds B deregistered; or, where A never registered B, it holds no row of it.</param>
    /// <param name="Later">The incarnation that A#2 adopted two hours ahead, and that B knows as A's current one.</param>
    /// <param name="Late">What A#2 wrote last, ten minutes after all else it wrote: the last change of the creation of <paramref name="LatePage"/>.</param>
    private sealed record History(BackupRef Earlier, SiteRef A2, IncarnationId Later, Hlc LaterAdoption, SiteId SiteA, SiteId SiteB, ChangeRef? Late, EntityRef LatePage);

    private sealed record Retired(SiteRef Instance, IncarnationId Incarnation, Project Written);

    private sealed record Project(EntityRef Entity, ChangeRef Last);

    /// <summary>A#1 is backed up, deregisters B and is backed up again. A#2 is restored from the first with its clock two hours ahead, opens, and B pulls from it; it is then stopped for good.</summary>
    private static async Task<History> LaterIncarnationKnownToB(SpecWorld w, bool writesLate = false)
    {
        await w.Settle();
        var registered = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        var deregistered = await w.TakeBackup(w.A);
        var a2 = await w.Restore(new RestoreBackup(registered) { Rejoin = true, WallClockOffset = Ahead });
        AssertSetup(a2.Step == RestoreStep.Open, $"A#2 to open ({a2.Step})");
        return await HeardOfByB(w, deregistered, a2.Instance, writesLate);
    }

    /// <summary>The same where A had never registered B, though B has registered A: A#2 registers it in its adoption, and the backup holds no row of it.</summary>
    private static async Task<History> LaterIncarnationOfASiteWithNoRowOfItsPeer(SpecWorld w)
    {
        var rowless = await w.TakeBackup(w.A);
        AssertSetup((await w.Replication(w.A)).Peers.Count == 0, "A to hold no row of its peer");
        var a2 = (await w.Restore(new RestoreBackup(rowless) { Rejoin = true, StopBeforeReplay = true, WallClockOffset = Ahead })).Instance;
        await PullTwice(w, a2);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
        return await HeardOfByB(w, rowless, a2, writesLate: false);
    }

    private static async Task<History> HeardOfByB(SpecWorld w, BackupRef earlier, SiteRef a2, bool writesLate)
    {
        var (late, page) = (default(ChangeRef?), default(EntityRef));
        if (writesLate)
        {
            var project = (await w.ActAssertCommitted(new CreateProject(a2, w.Admin, "early", "Early"))).Value;
            await w.Elapse(Gap);
            var created = await w.ActAssertCommitted(new CreatePage(a2, w.Admin, project, "Late", "Late"));
            (late, page) = (created.Changes[^1], created.Value.Page);
        }

        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Completed);
        var state = await w.Replication(a2);
        var siteB = (await w.Replication(w.B)).Site;
        AssertSetup(await CurrentAtB(w, state.Site) == state.CurrentIncarnation, "B to know A#2 as A's current instance");
        var history = new History(earlier, a2, state.CurrentIncarnation, AdoptionOf(state, state.CurrentIncarnation), state.Site, siteB, late, page);
        if (!writesLate)
        {
            await w.StopInstance(a2);
        }

        return history;
    }

    /// <summary>B has received what A#2 wrote, all of it deferred for skew, and its operator accepts it or not; A#2 is then stopped for good.</summary>
    private static async Task ReceivedByB(SpecWorld w, History h, bool accepted)
    {
        (await w.Replication(w.B)).AssertBufferHolds(h.Late!.Value, BufferReason.ClockSkew);
        if (accepted)
        {
            await w.ActAssertCommitted(new AcceptSkew(w.B, w.Admin, h.A2));
            AssertSetup(await Holds(w, w.B, h.LatePage), "B to have applied what A#2 wrote last");
        }

        await w.StopInstance(h.A2);
    }

    /// <summary>The backup that holds B deregistered, restored with rejoin and the clock right: it asks nobody, though B is in reach, and opens below the later incarnation.</summary>
    private static async Task<SiteRef> OpenedWithNoPeer(SpecWorld w, History h)
    {
        var restored = await w.Restore(new RestoreBackup(h.Earlier) { Rejoin = true, WallClockOffset = TimeSpan.Zero });
        Assert.Equal((RestoreStep.Open, null), (restored.Step, restored.Refusal));
        Assert.Null((await w.Replication(restored.Instance)).IncarnationOf(h.Later));
        return restored.Instance;
    }

    /// <summary>
    /// A#3, restored from the earlier backup, writes a project and learns in its first exchange that it is retired. It had registered B before it asked; or, restored from a backup with no row of B while
    /// B was out of reach, it had not. B has pulled nothing from it.
    /// </summary>
    private static async Task<Retired> RetiredAfterWriting(SpecWorld w, History h)
    {
        await w.Cut(h.A2, w.B);
        var restored = await w.Restore(new RestoreBackup(h.Earlier) { Rejoin = true, OpenDegradedIfUnreachable = true, WallClockOffset = TimeSpan.Zero });
        var a3 = restored.Instance;
        AssertSetup(restored.Step is RestoreStep.Open or RestoreStep.OpenDegraded, $"A#3 to open ({restored.Step})");
        await w.Heal(a3, w.B);
        if (restored.Step == RestoreStep.Open)
        {
            await w.ActAssertCommitted(new ConfigurePeer(a3, w.Admin, w.B, PeerAction.Register));
        }

        var written = await WriteProject(w, a3, "ofa3");
        var incarnation = (await w.Replication(a3)).CurrentIncarnation;
        await w.Handshake(a3, w.B);
        await AssertRetired(w, a3, h.Later);
        return new Retired(a3, incarnation, written);
    }

    /// <summary>A backup of the retired instance itself, restored with rejoin and stopped before its replay: the plainest way (decision 159).</summary>
    private static async Task<SiteRef> RestoredFromTheRetired(SpecWorld w, History h)
    {
        var retired = await RetiredAfterWriting(w, h);
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(retired.Instance)) { Rejoin = true, StopBeforeReplay = true, WallClockOffset = TimeSpan.Zero });
        Assert.Equal((RestoreStep.Adopted, null), (restored.Step, restored.Refusal));
        return restored.Instance;
    }

    private static async Task<Project> WriteProject(SpecWorld w, SiteRef instance, string key)
    {
        var created = await w.ActAssertCommitted(new CreateProject(instance, w.Admin, key, key));
        return new Project(created.Value, created.Last());
    }

    private static async Task Exchange(SpecWorld w, SiteRef instance, bool siteAsks) =>
        await (siteAsks ? w.Pull(instance, w.B) : w.Pull(w.B, instance));

    /// <summary>Everything B holds, and once more, since a first exchange may bring only B's row (I-10).</summary>
    private static async Task PullTwice(SpecWorld w, SiteRef instance)
    {
        (await w.Pull(instance, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(instance, w.B)).AssertExchange(ExchangeResult.Completed);
    }

    private static async Task OpensAfterTheNextExchange(SpecWorld w, SiteRef instance, bool exchange = true)
    {
        if (exchange)
        {
            (await w.Pull(instance, w.B)).AssertExchange(ExchangeResult.Completed);
        }

        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(instance))).Step);
        (await w.Replication(instance)).AssertBufferEmpty();
    }

    /// <summary>The instance holds changes deferred for skew, those given among them, of exactly the origins given, which its alerts name, and a completion answers that it replays.</summary>
    private static async Task AssertWaitsForSkew(SpecWorld w, SiteRef instance, IEnumerable<SiteId> origins, params IEnumerable<ChangeRef> changes)
    {
        var state = await w.Replication(instance);
        foreach (var change in changes)
        {
            state.AssertBufferHolds(change, BufferReason.ClockSkew);
        }

        Assert.All(state.Buffer, e => Assert.Equal(BufferReason.ClockSkew, e.Reason));
        Assert.Equal(origins.ToHashSet(), state.Buffer.Select(e => e.Change.Coordinates.Stream.Site).ToHashSet());
        Assert.Equal(origins.ToHashSet(), (await w.Report(instance)).AssertAlertActive(AlertKind.ClockSkewDeferred).Select(a => a.Origin!.Value).ToHashSet());
        Assert.Equal((RestoreStep.Replaying, null), (await w.Act(new CompleteRestore(instance)) is var report ? (report.Step, report.Refusal) : default));
    }

    private static async Task AssertRetired(SpecWorld w, SiteRef instance, IncarnationId by)
    {
        var state = await w.Replication(instance);
        Assert.Equal(ReadOnlyReason.IncarnationRetired, state.ReadOnly);
        Assert.Equal((false, true), (state.IncarnationOf(state.CurrentIncarnation)?.IsCurrent, state.IncarnationOf(by)?.IsCurrent));
        (await w.Report(instance)).AssertAlertActive(AlertKind.SelfFenced);
    }

    /// <summary>The instance is open and writes, B knows it as A's current one, and the later incarnation is retired at both.</summary>
    private static async Task AssertStands(SpecWorld w, SiteRef instance, History h)
    {
        await w.Handshake(w.B, instance);
        var (own, atB) = (await w.Replication(instance), await w.Replication(w.B));
        Assert.Equal((SiteMode.Open, null), (own.Mode, own.ReadOnly));
        Assert.Equal((true, true), (own.IncarnationOf(own.CurrentIncarnation)?.IsCurrent, atB.IncarnationOf(own.CurrentIncarnation)?.IsCurrent));
        Assert.Equal((false, false), (own.IncarnationOf(h.Later)?.IsCurrent, atB.IncarnationOf(h.Later)?.IsCurrent));
    }

    private static async Task<IncarnationId> CurrentAtB(SpecWorld w, SiteId site) =>
        (await w.Replication(w.B)).Incarnations.Single(i => i.Site == site && i.IsCurrent).Incarnation;

    private static Hlc AdoptionOf(ReplicationState state, IncarnationId incarnation) => state.IncarnationOf(incarnation)!.AdoptionHlc!.Value;

    /// <summary>The instance shows the project or the page: it has applied the change that created it.</summary>
    private static async Task<bool> Holds(SpecWorld w, SiteRef instance, EntityRef entity) =>
        await w.Registers(instance) is var rows && (rows.Projects.ContainsKey(entity.Id) || rows.Pages.ContainsKey(entity.Id));

    private static async Task<SpecWorld> World(bool registered = true) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider())
            .CreateAsync(WorldSpec.TwoSites with { RegisterPeers = registered }, TestContext.Current.CancellationToken));
}
