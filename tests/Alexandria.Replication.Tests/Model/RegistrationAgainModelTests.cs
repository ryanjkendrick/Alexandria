using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_0.ConcludesNothingTests;

namespace Alexandria.Replication.Tests.Model;

// K-4 (decisions 122 and 152): what registering a peer again asks, "the number of changes of this site's own streams that lie at or below their log starts (K-1) and above what the peer last
// acknowledged", and what it clears. These tests run on the model alone, whichever implementation the run selects.
public sealed class RegistrationAgainModelTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // ---- The number --------------------------------------------------------------------------------------------------------------------------------

    // "Refused ... until the request acknowledges that number and no other, as it stands then", and "a refused registration changes nothing, the peer's row included". A has pruned three changes that B
    // never acknowledged, the deregistration and two projects; one more makes it four, also with the first three.
    [RuleTheory("K-4", "K-1")]
    [InlineData(null)]
    [InlineData(0L)]
    [InlineData(2L)]
    [InlineData(4L)]
    [InlineData(1000L)]
    public async Task K4_the_number_is_acknowledged_exactly_and_as_it_stands_when_the_request_is_judged(long? given)
    {
        await using var w = await World();
        await w.Settle();
        await DeregisterAndPrune(w, w.A, w.B, 2);
        var before = (State: await w.Replication(w.A), Log: await w.Log(w.A), Registers: await w.Registers(w.A));

        AssertAsks(await Register(w, w.A, w.B, given), 3);

        Assert.Equal(before.State, await w.Replication(w.A));
        Assert.Equal(before.Log.Changes, (await w.Log(w.A)).Changes);
        Assert.Equal(before.Registers.Projects, (await w.Registers(w.A)).Projects);
        Assert.Equal(PeerStatus.Deregistered, Assert.Single((await w.Replication(w.A)).Peers).Status);

        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "later", "Pruned as well"));
        await w.Elapse(PastTheAge);
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        AssertAsks(await Register(w, w.A, w.B, 3), 4);
        Assert.Null((await Register(w, w.A, w.B, 4)).Refusal);
        Assert.Equal(PeerStatus.Enabled, Assert.Single((await w.Replication(w.A)).Peers).Status);
    }

    // "Each number is acknowledged by itself, in one request": retention has purged one page, and two changes are pruned. The refusal gives both, also where one of them was right.
    [RuleTheory("K-4", "X-3")]
    [InlineData(null, null)]
    [InlineData(1L, null)]
    [InlineData(null, 2L)]
    [InlineData(2L, 1L)]
    [InlineData(1L, 3L)]
    [InlineData(3L, 2L)]
    public async Task K4_both_numbers_are_asked_for_and_given_each_by_itself(long? purges, long? pruned)
    {
        await using var w = await World();
        var (_, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "alone", "Written alone"));
        await w.Elapse(PastTheAge);
        AssertSetup((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued.Count == 1, "retention to purge the page");
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);

        AssertAsks(await Register(w, w.A, w.B, pruned, purges), 2, purged: 1);

        Assert.Null((await Register(w, w.A, w.B, 2, 1)).Refusal);
    }

    // "It is not refused for this where nothing was pruned above what the peer acknowledged": A prunes all that B acknowledged, and deregisters B; its event is still held.
    [RuleFact("K-4", "K-1")]
    public async Task K4_nothing_is_asked_where_the_peer_acknowledged_all_that_was_pruned()
    {
        await using var w = await World();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "seen", "Acknowledged"));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        AssertSetup((await w.Replication(w.A)).LogStarts.ContainsKey(await w.CurrentStream(w.A)), "A to have pruned its own stream");
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));

        Assert.Null((await Register(w, w.A, w.B, null)).Refusal);
    }

    // C-165: "the stream is retired and its log start is 1000, the peer's row still gives 900, and the number is 100, not 1000". The acknowledgement was recorded by the incarnation before the restore,
    // and K-1 would count none of it. What the new incarnation has pruned of its own stream, which the peer never acknowledged, is counted from its first change: the two of its adoption.
    [RuleTheory("K-4", "K-1")]
    [InlineData(false, 3)]
    [InlineData(true, 5)]
    public async Task K4_a_restored_site_counts_its_retired_stream_above_what_the_peer_acknowledged_to_the_instance_before(bool prunesItsOwn, long asked)
    {
        await using var w = await World();
        await w.Settle();
        await DeregisterAndPrune(w, w.A, w.B, 2);
        var retired = await w.CurrentStream(w.A);
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, $"A#2 to open without a peer ({restored.Step})");
        if (prunesItsOwn)
        {
            await w.Elapse(PastTheAge);
            await w.RunJob(restored.Instance, SiteJob.ChangeLogPruning);
        }

        var state = await w.Replication(restored.Instance);
        AssertSetup(state.LogStarts[retired].Sequence.Value - Assert.Single(state.Peers).AcknowledgedWatermarks[retired].Value == 3, "B's row to give what it acknowledged to A#1");
        AssertSetup(state.LogStarts.ContainsKey(await w.CurrentStream(restored.Instance)) == prunesItsOwn, "A#2 to have pruned its own stream, or not");

        AssertAsks(await Register(w, restored.Instance, w.B, state.LogStarts[retired].Sequence.Value), asked);
        Assert.Null((await Register(w, restored.Instance, w.B, asked)).Refusal);
    }

    // C-165: "At a site that holds no row of the peer's site, though the peer has acknowledged some of what was pruned, the number counts every change of its own streams up to their log starts." A has
    // never pulled from B, which has pulled from A.
    [RuleFact("K-4", "K-1")]
    public async Task K4_without_the_row_of_the_peers_site_no_acknowledgement_counts()
    {
        await using var w = await World();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "seen", "Acknowledged"));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed); // K-1: this request reports what the first brought.
        var ofA = await w.CurrentStream(w.A);
        await DeregisterAndPrune(w, w.A, w.B, 2);
        var state = await w.Replication(w.A);
        AssertSetup(Assert.Single(state.Peers).AcknowledgedWatermarks[ofA].Value == state.LogStarts[ofA].Sequence.Value - 3, "B's row to give what it acknowledged");
        AssertSetup(state.Incarnations.All(i => i.Site == ofA.Site), "A to hold no row of B's site");

        // The seven changes of the first start and the registration of B, the project, and the three.
        AssertAsks(await Register(w, w.A, w.B, 3), 11);
        Assert.Null((await Register(w, w.A, w.B, 11)).Refusal);
    }

    // It counts "unless the instance of the peer that gave it is no longer the peer's current one as this site knows it": B#1 acknowledged all, and A has then asked B#2, restored beside it, and
    // knows it as B's current instance. B#2 has asked A for nothing yet, or has and acknowledged the same and one project more.
    [RuleTheory("K-4", "K-1")]
    [InlineData(true, 3)]
    [InlineData(false, 11)]
    public async Task K4_what_an_instance_of_the_peer_that_is_no_longer_current_acknowledged_does_not_count(bool theNewerAsks, long asked)
    {
        await using var w = await World();
        await w.Settle();
        var h = await OlderInstanceGivesNoMarkModelTests.TwoInstancesOfB(w, knownToA: true);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "seen", "Acknowledged"));
        if (theNewerAsks)
        {
            await w.Heal(w.A, h.Newer);
            (await w.Pull(h.Newer, w.A)).AssertExchange(ExchangeResult.Completed);
            (await w.Pull(h.Newer, w.A)).AssertExchange(ExchangeResult.Completed);
        }

        var ofA = await w.CurrentStream(w.A);
        await DeregisterAndPrune(w, w.A, w.B, 2);
        var state = await w.Replication(w.A);
        AssertSetup(Assert.Single(state.Peers).AcknowledgedWatermarks[ofA].Value == state.LogStarts[ofA].Sequence.Value - (theNewerAsks ? 3 : 4), "B's row to give what its last request acknowledged");

        AssertAsks(await Register(w, w.A, w.B, null), asked);
        Assert.Null((await Register(w, w.A, w.B, asked)).Refusal);
    }

    // ---- What it clears -----------------------------------------------------------------------------------------------------------------------------

    // C-163, the first half: "Where the alert rested on the report of the peer's current incarnation, it returns at the next exchange, whichever side asks, and not before." B has pruned a project that A
    // lacks, and A has pruned nothing.
    [RuleTheory("K-4", "I-7")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task K4_an_alert_of_pruned_history_from_the_peers_current_incarnation_returns_at_the_next_exchange_and_not_before(bool aAsks)
    {
        await using var w = await World();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        await DeregisterAndPrune(w, w.B, w.A, 2);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register) { AcknowledgedPrunedChanges = 3 });
        await w.Pull(w.A, w.B);
        await AssertPrunedHistory(w, w.A, siteB, true);

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        await AssertPrunedHistory(w, w.A, siteB, false);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await AssertPrunedHistory(w, w.A, siteB, false);

        await (aAsks ? w.Pull(w.A, w.B) : w.Pull(w.B, w.A));
        await AssertPrunedHistory(w, w.A, siteB, true);
    }

    // C-163, the second half: "where it rested on what an older instance of the peer has pruned of the stream it writes under, it stands again from the registration on".
    [RuleFact("K-4", "K-1", "I-7")]
    public async Task K4_an_alert_of_what_an_older_instance_of_the_peer_has_pruned_stands_again_from_the_registration_on()
    {
        await using var w = await World();
        await w.Settle();
        var h = await OlderInstanceGivesNoMarkModelTests.TwoInstancesOfB(w, knownToA: true);
        await DeregisterAndPrune(w, w.B, w.A, 2);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register) { AcknowledgedPrunedChanges = 3 });
        await AssertPrunedHistory(w, w.A, h.SiteB, false);
        await w.Heal(w.A, w.B);
        await w.Pull(w.A, w.B);
        await AssertPrunedHistory(w, w.A, h.SiteB, true);

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        await AssertPrunedHistory(w, w.A, h.SiteB, false);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));

        await AssertPrunedHistory(w, w.A, h.SiteB, true);
    }

    // C-164: the site "admits nothing of it and raises no alert of a parted stream until the peer's current incarnation has reported again and the older one has shown the same once more".
    [RuleTheory("K-4", "I-10")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task K4_a_site_that_registers_the_peer_again_waits_for_a_new_report_of_its_current_incarnation(bool restoredAsks)
    {
        await using var w = await World();
        var h = await OnlyAnOlderInstanceReceivedWhatWasWrittenAfterABackup(w);
        await ReportAndRegisterAgain(w, h);
        await w.Heal(h.OlderA, h.RestoredB);

        await ExchangeWithOlder(w, h, restoredAsks);
        await ExchangeWithOlder(w, h, restoredAsks);
        (await w.Report(h.RestoredB)).AssertNoActiveAlert(AlertKind.StreamParted);
        await AssertTookNone(w, h);

        await w.Heal(h.CurrentA, h.RestoredB);
        (await w.Handshake(h.RestoredB, h.CurrentA)).AssertExchange(ExchangeResult.Completed);
        (await w.Report(h.RestoredB)).AssertNoActiveAlert(AlertKind.StreamParted);
        await ExchangeWithOlder(w, h, restoredAsks);
        await AssertParted(w, h, new Sequence(h.Received.Value + 1));
        await AssertTookNone(w, h);
    }

    // C-164: "Where the older instance shows another change at one sequence, the alert is raised at once." A#1 has received a page of B#3's that B#3, put back, does not hold: it has written another in its
    // place, and B#4 is restored from that.
    [RuleTheory("K-4", "I-10")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task K4_another_change_at_one_sequence_at_an_older_instance_needs_no_report(bool restoredAsks)
    {
        await using var w = await World();
        var h = await OnlyAnOlderInstanceReceivedWhatWasWrittenAfterABackup(w);
        var backup = await w.TakeBackup(h.RestoredB);
        var seen = (await w.ActAssertCommitted(new CreateProject(h.RestoredB, w.Admin, "seen", "Received by A#1"))).Last();
        await w.Heal(h.OlderA, h.RestoredB);
        (await w.Pull(h.OlderA, h.RestoredB)).Got(seen);
        await w.Cut(h.OlderA, h.RestoredB);
        await w.PutBack(backup);
        var other = (await w.ActAssertCommitted(new CreateProject(h.RestoredB, w.Admin, "other", "In its place"))).Last();
        AssertSetup(other.Coordinates == seen.Coordinates, "B#3 to write another change there");
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(h.RestoredB)) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"B#4 to open degraded ({restored.Step})");
        var b4 = h with { RestoredB = restored.Instance };
        await ReportAndRegisterAgain(w, b4);
        (await w.Report(b4.RestoredB)).AssertNoActiveAlert(AlertKind.StreamParted);
        await w.Heal(h.OlderA, b4.RestoredB);

        await (restoredAsks ? w.Pull(b4.RestoredB, h.OlderA) : w.Pull(h.OlderA, b4.RestoredB));

        Assert.Contains((await w.Report(b4.RestoredB)).AssertAlertActive(AlertKind.StreamParted), a => a.Origin == h.SiteA && a.Position == seen.Coordinates);
    }

    // ---- Helpers --------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>The peer's current incarnation reports to the restored site, which deregisters the peer and registers it again. No instance of the peer reaches it afterwards.</summary>
    private static async Task ReportAndRegisterAgain(SpecWorld w, OlderSurplusHistory h)
    {
        await w.Heal(h.CurrentA, h.RestoredB);
        (await w.Handshake(h.RestoredB, h.CurrentA)).AssertExchange(ExchangeResult.Completed);
        await w.Cut(h.CurrentA, h.RestoredB);
        await w.ActAssertCommitted(new ConfigurePeer(h.RestoredB, w.Admin, h.CurrentA, PeerAction.Deregister));
        await w.ActAssertCommitted(new ConfigurePeer(h.RestoredB, w.Admin, h.CurrentA, PeerAction.Register)); // what B has pruned A#2 acknowledged.
    }

    /// <summary>The site deregisters the peer, writes that many projects, and prunes its log by age 91 days on.</summary>
    private static async Task DeregisterAndPrune(SpecWorld w, SiteRef site, SiteRef peer, int projects)
    {
        await w.ActAssertCommitted(new ConfigurePeer(site, w.Admin, peer, PeerAction.Deregister));
        var last = default(ChangeRef);
        for (var i = 0; i < projects; i++)
        {
            last = (await w.ActAssertCommitted(new CreateProject(site, w.Admin, $"alone{i}", "Written alone"))).Last();
        }

        await w.Elapse(PastTheAge);
        await w.RunJob(site, SiteJob.ChangeLogPruning);
        AssertSetup((await w.Replication(site)).LogStarts[last.Coordinates.Stream] == new LogStart(last.Coordinates.Sequence, last.Id), "the site to have pruned all that it wrote");
    }

    private static async Task<WriteOutcome<PeerResult>> Register(SpecWorld w, SiteRef site, SiteRef peer, long? pruned, long? purges = null) =>
        await w.Act(new ConfigurePeer(site, w.Admin, peer, PeerAction.Register) { AcknowledgedPrunedChanges = pruned, AcknowledgedPurges = purges });

    private static void AssertAsks(WriteOutcome<PeerResult> outcome, long pruned, long? purged = null)
    {
        var refusal = outcome.AssertRefused(RefusalKind.Unacknowledged);
        Assert.Equal((pruned, purged), (refusal.PrunedChanges, refusal.PurgedEntities));
    }

    private static async Task AssertPrunedHistory(SpecWorld w, SiteRef site, SiteId peer, bool stands) =>
        Assert.Equal(stands, (await w.Report(site)).Alerts.Any(a => a.Kind == AlertKind.PrunedHistory && a.IsActive && a.Origin == peer));

    private static async Task<SpecWorld> World() =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
