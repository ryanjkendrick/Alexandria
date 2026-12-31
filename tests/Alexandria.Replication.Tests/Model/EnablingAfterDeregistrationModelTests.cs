using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// K-4 (decision 155): "An enabling that finds, when it comes to its transaction, that the site has deregistered the peer meanwhile goes on as one that began after the deregistration, at a site with
// no peer, whatever became of its call: refused, not answered, or answered by any instance of the peer. It takes nothing from an answer, no mark and no word on incarnations, but one that shows that
// the site has gone back stops it first (I-10)." A is the site, restored isolated, and B the peer; what B answers is held back on the model's own host until A has deregistered B. The two refusals are
// in RefusedAfterDeregistrationModelTests. These tests run on the model alone, whichever implementation the run selects.
public sealed class EnablingAfterDeregistrationModelTests
{
    /// <summary>What becomes of the enabling's call.</summary>
    public enum Call
    {
        /// <summary>It is not answered.</summary>
        NotAnswered,

        /// <summary>An instance of B answers that A knows to be an older one, and that holds a project A lacks.</summary>
        AnOlderInstance,

        /// <summary>B's current incarnation answers, one that A has not heard of, and holds a project A lacks.</summary>
        TheCurrentIncarnation,

        /// <summary>B's current incarnation answers, and has pruned a project that A lacks.</summary>
        TheCurrentIncarnationHasPruned,
    }

    // The site opens, writes, and registers the peer again. Nothing of the answer is there: no mark above what A holds, no word on incarnations, no stop at pruned history.
    [RuleTheory("K-4", "I-6", "I-5", "I-7")]
    [InlineData(Call.NotAnswered)]
    [InlineData(Call.AnOlderInstance)]
    [InlineData(Call.TheCurrentIncarnation)]
    [InlineData(Call.TheCurrentIncarnationHasPruned)]
    public async Task K4_an_enabling_that_finds_the_peer_deregistered_takes_nothing_from_its_call(Call call)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var b = await PeerAhead(w, call);
        var a2 = await Isolated(w);
        var before = default(ReplicationState);
        async Task Deregister()
        {
            await w.ActAssertCommitted(new ConfigurePeer(a2, w.Admin, b, PeerAction.Deregister));
            before = await w.Replication(a2);
        }

        IPeerChannel link = call == Call.NotAnswered ? new Silent(b, Deregister) : new JudgingInPartsModelTests.Channel(hosts.HostOf(b), siteA, b) { Meanwhile = Deregister };

        var enabled = await hosts.HostOf(a2).EnableReplication(new EnableReplication(a2), link);
        var after = await w.Replication(a2);
        var opened = await w.Act(new CompleteRestore(a2));

        Assert.Equal((RestoreStep.Adopted, null, null, before!.CurrentIncarnation), (enabled.Step, enabled.Refusal, enabled.PeerCall, enabled.Incarnation!.Value));
        Assert.Equal(before.Incarnations, after.Incarnations);
        Assert.Equal(before.Peers, after.Peers);
        Assert.All(after.HighWaterMark, m => Assert.Equal(after.CursorOf(m.Key)?.Received, m.Value));
        Assert.Equal((RestoreStep.Open, null), (opened.Step, opened.Refusal));
        Assert.Equal((SiteMode.Open, null), ((await w.Replication(a2)).Mode, (await w.Replication(a2)).ReadOnly));
        await w.ActAssertCommitted(new CreateProject(a2, w.Admin, "alone", "Written alone"));
        await w.ActAssertCommitted(new ConfigurePeer(a2, w.Admin, b, PeerAction.Register));
        Assert.DoesNotContain((await w.Report(a2)).Alerts, a => a.IsActive);
    }

    // "The answer set aside may name an incarnation of the site adopted above its own; the site learns that only when the peer is registered again, and fences itself then (I-8)."
    [RuleFact("K-4", "I-5", "I-8")]
    public async Task K4_a_later_incarnation_of_the_site_that_the_answer_names_is_learnt_once_the_peer_is_registered_again()
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var a2 = (await w.Restore(new RestoreBackup(backup))).Instance;
        await w.Elapse(TimeSpan.FromMinutes(1));
        var a3 = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        await w.Heal(a3.Instance, w.B);
        (await w.Pull(w.B, a3.Instance)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(w.B)).IncarnationOf(a3.Incarnation!.Value)?.IsCurrent == true, "B to know A#3 as A's current instance");
        var mine = (await w.Replication(a2)).CurrentIncarnation;
        var link = new JudgingInPartsModelTests.Channel(hosts.HostOf(w.B), siteA, w.B) { Meanwhile = async () => await w.ActAssertCommitted(new ConfigurePeer(a2, w.Admin, w.B, PeerAction.Deregister)) };

        await hosts.HostOf(a2).EnableReplication(new EnableReplication(a2), link);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);

        var opened = await w.Replication(a2);
        Assert.Equal((mine, null), (opened.CurrentIncarnation, opened.ReadOnly));
        Assert.Null(opened.IncarnationOf(a3.Incarnation!.Value));
        await w.ActAssertCommitted(new ConfigurePeer(a2, w.Admin, w.B, PeerAction.Register));
        await w.Heal(a2, w.B);
        await w.Pull(a2, w.B);
        Assert.Equal(ReadOnlyReason.IncarnationRetired, (await w.Replication(a2)).ReadOnly);
    }

    // "But one that shows that the site has gone back stops it first (I-10)", also an answer of the peer that the site has just deregistered. B received a project that A, put back, gave another change's
    // place to.
    [RuleFact("K-4", "I-10")]
    public async Task K4_an_answer_that_shows_a_going_back_stops_the_enabling_though_the_peer_is_deregistered()
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        await w.Settle();
        var (siteA, siteB) = ((await w.Replication(w.A)).Site, (await w.Replication(w.B)).Site);
        var backup = await w.TakeBackup(w.A);
        var seen = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "seen", "Received by B"))).Last();
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.PutBack(backup);
        var other = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "other", "In its place"))).Last();
        AssertSetup(other.Coordinates == seen.Coordinates, "A to give the sequence to another change");
        var a2 = await Isolated(w);
        var link = new JudgingInPartsModelTests.Channel(hosts.HostOf(w.B), siteA, w.B) { Meanwhile = async () => await w.ActAssertCommitted(new ConfigurePeer(a2, w.Admin, w.B, PeerAction.Deregister)) };

        var enabled = await hosts.HostOf(a2).EnableReplication(new EnableReplication(a2), link);

        Assert.Equal(RestoreStep.GoneBack, enabled.Step);
        var state = await w.Replication(a2);
        Assert.Equal((SiteMode.GoneBack, ReadOnlyReason.GoneBack), (state.Mode, state.ReadOnly));
        Assert.Contains((await w.Report(a2)).AssertAlertActive(AlertKind.GoneBack), a => a.Origin == siteB);
    }

    // "A site that holds no row for the peer is not meant: its enabling registers the peer at the answer, as before (K-4)", and takes the mark from it.
    [RuleFact("K-4", "I-6")]
    public async Task K4_an_enabling_at_a_site_that_holds_no_row_for_the_peer_registers_it_and_takes_the_mark()
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts, registered: false);
        var (siteA, siteB) = ((await w.Replication(w.A)).Site, (await w.Replication(w.B)).Site);
        var ahead = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ahead", "A lacks it"))).Last();
        var a2 = await Isolated(w);
        AssertSetup((await w.Replication(a2)).PeerOf(siteB) is null, "A#2 to hold no row for B");

        var enabled = await hosts.HostOf(a2).EnableReplication(new EnableReplication(a2), new JudgingInPartsModelTests.Channel(hosts.HostOf(w.B), siteA, w.B));

        Assert.Equal((RestoreStep.Adopted, null), (enabled.Step, enabled.Refusal));
        var state = await w.Replication(a2);
        Assert.Equal(PeerStatus.Enabled, state.PeerOf(siteB)?.Status);
        Assert.Equal(ahead.Coordinates.Sequence, state.HighWaterMark[ahead.Coordinates.Stream]);
        Assert.Equal(SiteMode.Maintenance, state.Mode);
    }

    // ---- Helpers --------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>The instance of B that is called, ahead of A as <paramref name="call"/> says, and A knowing what it says.</summary>
    private static async Task<SiteRef> PeerAhead(SpecWorld w, Call call)
    {
        switch (call)
        {
            case Call.AnOlderInstance:
                await OlderInstanceGivesNoMarkModelTests.TwoInstancesOfB(w, knownToA: true);
                await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ahead", "A lacks it"));
                return w.B;
            case Call.TheCurrentIncarnation:
                await w.Cut(w.A, w.B);
                var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, OpenDegradedIfUnreachable = true });
                AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"B#2 to open degraded ({restored.Step})");
                await w.ActAssertCommitted(new CreateProject(restored.Instance, w.Admin, "ahead", "A lacks it"));
                return restored.Instance;
            case Call.TheCurrentIncarnationHasPruned:
                await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
                var ahead = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ahead", "A lacks it"))).Last();
                await w.Elapse(TimeSpan.FromDays(91));
                AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Contains(ahead), "B to prune the project");
                await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register) { AcknowledgedPrunedChanges = 2 }); // K-4: the deregistration and the project.
                return w.B;
            default:
                return w.B;
        }
    }

    /// <summary>A restored from what it holds while no instance of B is in reach, and open isolated: its load has asked nobody.</summary>
    private static async Task<SiteRef> Isolated(SpecWorld w)
    {
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)));
        AssertSetup(restored.Step == RestoreStep.OpenIsolated, $"A#2 to open isolated ({restored.Step})");
        AssertSetup((await w.Replication(restored.Instance)).ReadOnly is null, "A#2 to write");
        return restored.Instance;
    }

    private static async Task<SpecWorld> World(JudgingInPartsModelTests.WatchedHosts hosts, bool registered = true) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider()).CreateAsync(
            WorldSpec.TwoSites with { RegisterPeers = registered }, TestContext.Current.CancellationToken));

    /// <summary>A link on which nothing is answered, once <paramref name="meanwhile"/> is done.</summary>
    private sealed class Silent(SiteRef peer, Func<Task> meanwhile) : IPeerChannel
    {
        public SiteRef Peer => peer;

        public async Task<ExchangeMessage?> Send(ExchangeMessage request)
        {
            await meanwhile();
            return null;
        }
    }
}
