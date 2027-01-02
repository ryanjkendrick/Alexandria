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

    // ---- What it keeps without the row of the peer's site (decision 165) ----------------------------------------------------------------------------------

    // C-163: "At one that holds none it stands again from the registration on, until another report replaces that one". "It acknowledges nothing, and nothing that waits for a report is met by it"; "all
    // else of the report goes". B has pruned the change that created its row, and A can never hold it; B has acknowledged what A has written.
    [RuleTheory("K-4", "K-1", "I-7")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task K4_without_the_row_an_alert_of_what_the_instance_that_reported_last_has_pruned_of_its_own_stream_stands_again_from_the_registration_on(bool aAsked)
    {
        await using var w = await World();
        var siteB = (await w.Replication(w.B)).Site;
        await DeregisterAndPrune(w, w.B, w.A, 2);
        await RegisterWithWhatItAsks(w, w.B, w.A);
        await (aAsked ? w.Handshake(w.A, w.B) : w.Pull(w.B, w.A));
        await w.Pull(w.B, w.A);
        await w.Handshake(w.A, w.B);
        AssertSetup((await w.Replication(w.A)).Incarnations.All(i => i.Site != siteB), "A to hold no row of B's site");
        AssertSetup((await w.Replication(w.A)).PeerOf(siteB) is { AcknowledgedWatermarks.Count: > 0, LastSuccessAt: not null, ReportedHeads.Count: > 0 }, "A to hold a report of B");
        await AssertPrunedHistory(w, w.A, siteB, true);

        for (var times = 0; times < 2; times++)
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
            await AssertPrunedHistory(w, w.A, siteB, false);
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
            await AssertPrunedHistory(w, w.A, siteB, true);
            var row = (await w.Replication(w.A)).PeerOf(siteB)!;
            Assert.Empty(row.AcknowledgedWatermarks);
            Assert.Empty(row.ReportedHeads);
            Assert.Null(row.LastSuccessAt);
        }

        // "A stream for which no acknowledgement of the peer counts is counted from its first change": A prunes nothing of its own on it.
        await w.Elapse(PastTheAge);
        Assert.Empty((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned);
        await AssertPrunedHistory(w, w.A, siteB, true);
    }

    // "The next report that the site keeps replaces it, whichever instance gives it (K-1)." B#1 has pruned its stream and B#2, restored beside it from before, has not. Neither is known for what it is. The
    // word of the one that is kept goes with the report of the other, whether A asks it or it asks A.
    [RuleTheory("K-4", "K-1")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task K4_without_the_row_what_is_kept_goes_with_the_next_report_whichever_instance_gives_it(bool aAsks)
    {
        await using var w = await World();
        var siteB = (await w.Replication(w.B)).Site;
        var b2 = await RestoredBeside(w);
        await DeregisterAndPrune(w, w.B, w.A, 2);
        await RegisterWithWhatItAsks(w, w.B, w.A);
        await w.Handshake(w.A, w.B);
        await RegisterAgain(w, w.A, w.B);
        await AssertPrunedHistory(w, w.A, siteB, true);

        await w.Heal(w.A, b2);
        (await (aAsks ? w.Handshake(w.A, b2) : w.Pull(b2, w.A))).AssertExchange(ExchangeResult.Completed);

        await AssertPrunedHistory(w, w.A, siteB, false);
        AssertSetup((await w.Replication(w.A)).Incarnations.All(i => i.Site != siteB), "A to hold no row of B's site");
    }

    // "Where it rested on what that one has pruned of another stream, it returns at the next exchange that shows it." B#2, restored beside B#1, has pruned all of B#1's stream by age and nothing of its own.
    [RuleTheory("K-4", "K-1")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task K4_without_the_row_what_the_instance_that_reported_last_has_pruned_of_another_stream_is_not_kept(bool aAsks)
    {
        await using var w = await World();
        var siteB = (await w.Replication(w.B)).Site;
        await w.Elapse(PastTheAge);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "late", "Stores the running time"));
        var b2 = await RestoredBeside(w);
        var (older, own) = (await w.CurrentStream(w.B), await w.CurrentStream(b2));
        await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Deregister));
        await w.RunJob(b2, SiteJob.ChangeLogPruning);
        var starts = (await w.Replication(b2)).LogStarts;
        AssertSetup(starts.ContainsKey(older) && !starts.ContainsKey(own), "B#2 to have pruned of B#1's stream alone");
        await RegisterWithWhatItAsks(w, b2, w.A);
        await w.Heal(w.A, b2);
        await w.Handshake(w.A, b2);
        await AssertPrunedHistory(w, w.A, siteB, true);

        await RegisterAgain(w, w.A, w.B);
        await AssertPrunedHistory(w, w.A, siteB, false);

        await (aAsks ? w.Handshake(w.A, b2) : w.Pull(b2, w.A));
        await AssertPrunedHistory(w, w.A, siteB, true);
    }

    // "Where the row arrives before that, it stands as an older instance's word if the row shows that instance to be one, and otherwise until the current one reports." The override brings the row, in no
    // exchange: the row waits at A for clock skew until then. Where B#2 has reported before, the row shows B#1 to be older, and what B#2 reports later ends nothing. Where nobody has, the word is B#1's as B's
    // current instance, and ends once that is put back to before it pruned and reports again.
    [RuleTheory("K-4", "K-1", "T-6")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task K4_what_was_kept_without_the_row_is_judged_by_the_row_where_that_comes_first(bool shownToBeAnOlderOne)
    {
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(
            WorldSpec.TwoSites with { Sites = new ValueList<SiteSpec>([new SiteSpec("A"), new SiteSpec("B") { WallClockOffset = TimeSpan.FromDays(300) }]) }, TestContext.Current.CancellationToken));
        var siteB = (await w.Replication(w.B)).Site;
        await w.Pull(w.A, w.B);
        AssertSetup((await w.Replication(w.A)).Buffer.Any() && (await w.Replication(w.A)).Incarnations.All(i => i.Site != siteB), "the row of B's site to wait at A for clock skew");
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "lacked", "Written before B#2 was restored")); // below the fence of B#1's stream, so that A goes on needing it.
        var beforePruning = await w.TakeBackup(w.B);
        var b2 = shownToBeAnOlderOne ? await RestoredBeside(w) : w.B;
        await DeregisterAndPrune(w, w.B, w.A, 2);
        await RegisterWithWhatItAsks(w, w.B, w.A);
        if (shownToBeAnOlderOne)
        {
            await w.Heal(w.A, b2);
            (await w.Handshake(w.A, b2)).AssertExchange(ExchangeResult.Completed); // what it says of incarnations is kept in its order.
        }

        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await RegisterAgain(w, w.A, w.B);
        await AssertPrunedHistory(w, w.A, siteB, true);

        await w.ActAssertCommitted(new AcceptSkew(w.A, w.Admin, w.B));

        AssertSetup((await w.Replication(w.A)).Incarnations.Any(i => i.Site == siteB), "the override to apply the row");
        await AssertPrunedHistory(w, w.A, siteB, true);
        if (shownToBeAnOlderOne)
        {
            (await w.Handshake(w.A, b2)).AssertExchange(ExchangeResult.Completed);
            await AssertPrunedHistory(w, w.A, siteB, true);
            return;
        }

        await w.PutBack(beforePruning);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, w.A, siteB, false);
    }

    // And where B#1 wrote nothing between A's last pull and the backup that B#2 is restored from. What A has received of B#1's stream: all up to what the backup held, since its pull completed then; the
    // rows that wait for skew count as received (D-5). What fence it knows once the row is there: B#2 said that B#1 is retired at what the backup held, kept until the row came and merged with it as the
    // higher of that and what A has received (I-5, I-3), which are the same. What A needs: "of a retired incarnation's stream it needs nothing above the fence it knows when it is asked" (I-7), and
    // below the fence it lacks nothing. The change that B#1 wrote alone lies above it. So the word is kept as an older instance's (K-4, K-1), and raises nothing "while the site still needs any of it"
    // (C-163): neither as the row comes nor after B#2's next answer. "The need begins when that fence rises" (I-7): B#1 learns from A that it is retired, fences itself at the last that it wrote (I-8),
    // and says so at the next exchange. From then on A lacks a change that nobody serves, and the alert stands, whatever B#2 answers.
    [RuleFact("K-4", "K-1", "I-7", "T-6")]
    public async Task K4_what_was_kept_without_the_row_raises_nothing_where_the_fence_that_comes_with_the_row_is_what_the_site_has_received()
    {
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(
            WorldSpec.TwoSites with { Sites = new ValueList<SiteSpec>([new SiteSpec("A"), new SiteSpec("B") { WallClockOffset = TimeSpan.FromDays(300) }]) }, TestContext.Current.CancellationToken));
        var siteB = (await w.Replication(w.B)).Site;
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(w.A)).Incarnations.All(i => i.Site != siteB), "the row of B's site to wait at A for clock skew");
        var older = await w.CurrentStream(w.B);
        var b2 = await RestoredBeside(w);
        await w.Cut(w.A, w.B);
        await w.Heal(w.A, b2);
        (await w.Handshake(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        await w.Cut(w.A, b2);
        await DeregisterAndPrune(w, w.B, w.A, 1);
        await RegisterWithWhatItAsks(w, w.B, w.A);
        await w.Heal(w.A, w.B);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, w.A, siteB, true);
        await RegisterAgain(w, w.A, w.B);
        await AssertPrunedHistory(w, w.A, siteB, true);

        await w.ActAssertCommitted(new AcceptSkew(w.A, w.Admin, w.B));

        var state = await w.Replication(w.A);
        var received = state.Cursors[older].Received;
        Assert.Equal(new KnownIncarnation(siteB, older.Incarnation, false) { Fence = received }, state.IncarnationOf(older.Incarnation));
        Assert.Equal((await w.CurrentStream(b2)).Incarnation, state.Incarnations.Single(i => i.Site == siteB && i.IsCurrent).Incarnation);
        await AssertPrunedHistory(w, w.A, siteB, false);

        await w.Heal(w.A, b2);
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, w.A, siteB, false);

        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        state = await w.Replication(w.A);
        Assert.Equal(received, state.Cursors[older].Received);
        Assert.True(state.IncarnationOf(older.Incarnation)!.Fence > received, "B#1's fence is above what A has received.");
        await AssertPrunedHistory(w, w.A, siteB, true);
        (await w.Handshake(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, w.A, siteB, true);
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

    /// <summary>The site registers the peer, acknowledging how many pruned changes it is asked about.</summary>
    private static async Task RegisterWithWhatItAsks(SpecWorld w, SiteRef site, SiteRef peer)
    {
        var asked = (await Register(w, site, peer, null)).AssertRefused(RefusalKind.Unacknowledged).PrunedChanges;
        Assert.Null((await Register(w, site, peer, asked)).Refusal);
    }

    /// <summary>The site deregisters the peer and registers it again, having pruned nothing.</summary>
    private static async Task RegisterAgain(SpecWorld w, SiteRef site, SiteRef peer)
    {
        await w.ActAssertCommitted(new ConfigurePeer(site, w.Admin, peer, PeerAction.Deregister));
        await w.ActAssertCommitted(new ConfigurePeer(site, w.Admin, peer, PeerAction.Register));
    }

    /// <summary>B#2, restored beside B#1 from its state of now while A is out of reach of both. A is in reach of B#1 again.</summary>
    private static async Task<SiteRef> RestoredBeside(SpecWorld w)
    {
        var backup = await w.TakeBackup(w.B);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"B#2 to open degraded ({restored.Step})");
        await w.Heal(w.A, w.B);
        return restored.Instance;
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
