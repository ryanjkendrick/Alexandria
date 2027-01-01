using System.Text.Json.Nodes;
using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// K-1, K-4, C-163 (decision 168): the report of an instance that the site, which holds the row of the peer's site, learns later to be an older one. It "goes on raising the alert as it stands, ... until
// the next report or answer that is kept replaces it", and "what the older one said there of the stream it writes under is kept beyond that as an older instance's". These tests run on the model alone,
// whichever implementation the run selects.
//
// B#0 is the instance that B starts with, B#1 one restored beside it, whose report A keeps, and B#2 one restored beside B#1. A#2 is A restored from a backup that holds B#1's report, and opened degraded while
// nobody answers. It learns from B#0, which A#1 has told of B#2, that B#1 is an older one. B#0's report is not kept (K-1), so B#1's is still the last that is.
public sealed class WordOfAnOlderInstanceModelTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // C-163: the alert "stands, while the site still needs what was pruned, until the peer's current incarnation next reports. What the older one has pruned of the stream it writes under raises it after
    // that report too, and from a registration again on, while the site still needs any of it." B#1 has pruned two projects that only it held. Its fence covers them, which B#2 and A#2 have both learned
    // by way of A#1. B#2's own report shows no gap: it has received nothing of them.
    [RuleTheory("K-1", "K-4", "I-7")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task K1_an_older_instances_word_on_its_own_stream_outlasts_the_next_report_and_a_registration_again(bool aAsks)
    {
        await using var w = await World();
        var h = await LearnsAtACallThatB1IsOlder(w, theNewerKnowsTheFence: true);
        await AssertPrunedHistory(w, h.A2, h.SiteB, true);

        await Reports(w, h.A2, h.B2, aAsks);
        await AssertPrunedHistory(w, h.A2, h.SiteB, true);

        await Reports(w, h.A2, h.B2, aAsks); // and no later one of its takes it out.
        await AssertPrunedHistory(w, h.A2, h.SiteB, true);
        await RegisterAgain(w, h.A2);
        await AssertPrunedHistory(w, h.A2, h.SiteB, true);
        await Reports(w, h.A2, h.B2, aAsks);
        await AssertPrunedHistory(w, h.A2, h.SiteB, true);
    }

    // K-4: "So does what an instance said of that stream in the report that the site has kept, where it was the peer's current one then and the site knows it by now as an older one." The registration
    // comes before any report of B#2, and the word stays beyond that report too, as an older instance's.
    [RuleTheory("K-4", "K-1")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task K4_a_registration_again_keeps_the_word_of_an_instance_that_is_known_by_then_as_an_older_one(bool aAsks)
    {
        await using var w = await World();
        var h = await LearnsAtACallThatB1IsOlder(w, theNewerKnowsTheFence: true);

        await RegisterAgain(w, h.A2);
        await AssertPrunedHistory(w, h.A2, h.SiteB, true);

        await Reports(w, h.A2, h.B2, aAsks);
        await AssertPrunedHistory(w, h.A2, h.SiteB, true);
    }

    // K-1: "Whether the site needs any of them is asked when the alert is judged, and not when the word is kept: the need may begin later, as a fence rises." B#2 answers A#2 before it has learned B#1's
    // fence, and learns it then from A#1, which still runs and pulls from it. At the replacement, or at the registration again, A#2 knows B#1 as retired at what A#2 has received, and needs nothing.
    [RuleTheory("K-1", "K-4", "I-7")]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task K1_an_older_instances_word_is_kept_by_what_the_site_has_received_and_raises_the_alert_as_the_fence_rises(bool registeredAgain, bool aAsks)
    {
        await using var w = await World();
        var h = await LearnsAtACallThatB1IsOlder(w, theNewerKnowsTheFence: false);
        await AssertPrunedHistory(w, h.A2, h.SiteB, false);
        if (registeredAgain)
        {
            await RegisterAgain(w, h.A2);
        }

        await Reports(w, h.A2, h.B2, aAsks);
        await AssertPrunedHistory(w, h.A2, h.SiteB, false);
        var before = await w.Replication(h.A2);
        AssertSetup(before.IncarnationOf(h.OfB1.Incarnation)!.Fence == before.Cursors[h.OfB1].Received, "A#2 to know B#1 as retired at what A#2 has received");

        await w.Heal(w.A, h.B2);
        (await w.Pull(w.A, h.B2)).AssertExchange(ExchangeResult.Completed);
        await Reports(w, h.A2, h.B2, aAsks);

        var after = await w.Replication(h.A2);
        AssertSetup(after.IncarnationOf(h.OfB1.Incarnation)!.Fence > after.Cursors[h.OfB1].Received, "the fence of B#1 to have come to A#2");
        await AssertPrunedHistory(w, h.A2, h.SiteB, true);
    }

    // K-1: "goes on raising the alert as it stands": whole, so also for what B#1 has pruned of a stream that it does not write under, "until the next report or answer that is kept replaces it: the newer
    // instance then shows itself what it cannot serve". Nothing of that stays at a registration again either: "the rest of that report goes". B#0 wrote a project that A lacks, and B#1, which has pruned all
    // of B#0's stream and nothing of its own, reports to A. B#2 is restored from before that and serves it.
    [RuleTheory("K-1", "K-4")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task K1_what_an_older_instance_reported_of_another_stream_stands_until_the_next_report_or_a_registration_again(bool registeredAgain, bool aAsks)
    {
        await using var w = await World();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var ofB0 = await w.CurrentStream(w.B);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "lacked", "Lacked by A"));
        await w.Elapse(PastTheAge);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "late", "Stores the running time"));
        var b1 = await RestoredBeside(w, w.B, await w.TakeBackup(w.B), unreachable: w.A);
        await w.StopInstance(w.B);
        var beforePruning = await w.TakeBackup(b1);
        await w.ActAssertCommitted(new ConfigurePeer(b1, w.Admin, w.A, PeerAction.Deregister));
        await w.RunJob(b1, SiteJob.ChangeLogPruning);
        var starts = (await w.Replication(b1)).LogStarts;
        AssertSetup(starts.ContainsKey(ofB0) && !starts.ContainsKey(await w.CurrentStream(b1)), "B#1 to have pruned of B#0's stream alone");
        await RegisterWithWhatItAsks(w, b1);
        await w.Heal(w.A, b1);
        (await w.Handshake(w.A, b1)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, w.A, siteB, true);
        var ofA = await w.TakeBackup(w.A);
        await w.Elapse(TimeSpan.FromSeconds(1));
        var b2 = await RestoredBeside(w, b1, beforePruning, unreachable: w.A);
        await w.StopInstance(b1);
        await w.Heal(w.A, b2);
        (await w.Handshake(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        await TellB0(w);

        var a2 = await LoadedAndOpened(w, ofA, b2);
        AssertSetup((await w.Replication(a2)).IncarnationOf((await w.CurrentStream(b2)).Incarnation)?.IsCurrent == true, "A#2 to know B#2 as B's current instance");
        await AssertPrunedHistory(w, a2, siteB, true);
        if (registeredAgain)
        {
            await RegisterAgain(w, a2);
            await AssertPrunedHistory(w, a2, siteB, false);
        }

        await Reports(w, a2, b2, aAsks);
        await AssertPrunedHistory(w, a2, siteB, false);
    }

    // K-1: of that report nothing but the word on the stream that its giver writes under is kept beyond the next one: "and of from where it serves any stream but the one it writes under" goes. B#1 has pruned
    // all that it held of B#0's stream and of its own, and A lacks some of both. Once B#1 serves its own stream again, nothing is left to raise the alert, since B#2 shows that it serves B#0's.
    [RuleTheory("K-1")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task K1_an_older_instances_word_on_another_stream_is_not_kept_beside_its_word_on_its_own(bool aAsks)
    {
        await using var w = await World();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var ofB0 = await w.CurrentStream(w.B);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "lacked", "Lacked by A"));
        var b1 = await RestoredBeside(w, w.B, await w.TakeBackup(w.B), unreachable: w.A);
        await w.StopInstance(w.B);
        await w.Elapse(TimeSpan.FromSeconds(1));
        var b2 = await RestoredBeside(w, b1, await w.TakeBackup(b1), unreachable: w.A);
        var beforePruning = await PrunesWhatALacks(w, b1);
        AssertSetup((await w.Replication(b1)).LogStarts.ContainsKey(ofB0), "B#1 to have pruned of B#0's stream too");
        await w.Heal(w.A, b1);
        (await w.Handshake(w.A, b1)).AssertExchange(ExchangeResult.Completed);
        await w.Heal(w.A, b2);

        await Reports(w, w.A, b2, aAsks);

        await AssertPrunedHistory(w, w.A, siteB, true);
        await w.PutBack(beforePruning);
        await w.ActAssertCommitted(new ConfigurePeer(b1, w.Admin, w.A, PeerAction.Register));
        (await w.Handshake(w.A, b1)).AssertExchange(ExchangeResult.Completed);
        var state = await w.Replication(w.A);
        AssertSetup(state.Cursors.All(c => c.Key != ofB0 || c.Value.Received < state.IncarnationOf(ofB0.Incarnation)!.Fence), "A to go on lacking the project of B#0");
        await AssertPrunedHistory(w, w.A, siteB, false);
    }

    // K-1: "asked when the alert is judged, and not when the word is kept", also for what it says as an older one. A#2 knows B#2 when B#1, which does not know yet that it is retired, tells it in a
    // request of its own what it has pruned (its answer to A#2's request would give its fence with that). A#2 knows B#1 as retired at what A#2 has received. B#1's fence comes to it by way of A#1 and B#2.
    [RuleTheory("K-1", "I-7")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task K1_what_an_instance_says_as_an_older_one_is_kept_by_what_the_site_has_received(bool aAsks)
    {
        await using var w = await World();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var ofB1 = await w.CurrentStream(w.B);
        var b2 = await RestoredBeside(w, w.B, await w.TakeBackup(w.B), unreachable: w.A);
        await w.Heal(w.A, b2);
        (await w.Handshake(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        await w.Cut(w.A, b2);
        await w.Elapse(TimeSpan.FromSeconds(1));
        var loaded = await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(loaded is { Step: RestoreStep.OpenDegraded, Refusal: null }, $"A#2 to open degraded ({loaded.Step})");
        var a2 = loaded.Instance;
        await PrunesWhatALacks(w, w.B);
        var unaware = await w.TakeBackup(w.B);
        await w.Heal(w.A, w.B);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await w.PutBack(unaware);
        await w.Heal(a2, w.B);

        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Completed);

        await w.Cut(a2, w.B);
        var state = await w.Replication(a2);
        AssertSetup(state.IncarnationOf(ofB1.Incarnation)!.Fence == state.Cursors[ofB1].Received, "A#2 to know B#1 as retired at what A#2 has received");
        await AssertPrunedHistory(w, a2, siteB, false);
        await w.Heal(w.A, b2);
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        await w.Heal(a2, b2);
        await Reports(w, a2, b2, aAsks);
        await AssertPrunedHistory(w, a2, siteB, true);
    }

    // C-163: "What the older one says later of that stream takes the place of what it said of it before". B#1 is put back to before it pruned, and says at an exchange, asked or asking, that it serves the
    // whole of its stream; the handshake brings none of the changes. It says so while its first word is still in the report that is kept, or once that stands beside B#2's; the alert ends with it, and
    // neither the replacement nor a registration again brings it back.
    [RuleTheory("K-1", "K-4")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task K1_what_an_older_instance_says_later_of_its_own_stream_takes_the_place_of_its_first_word(bool whileItsReportIsKept, bool aAsks)
    {
        await using var w = await World();
        var h = await LearnsAtACallThatB1IsOlder(w, theNewerKnowsTheFence: true);
        if (!whileItsReportIsKept)
        {
            await Reports(w, h.A2, h.B2, aAsks: true);
        }

        await AssertPrunedHistory(w, h.A2, h.SiteB, true);
        var received = (await w.Replication(h.A2)).Cursors[h.OfB1].Received;
        await ServesEverythingAgain(w, h);

        await Reports(w, h.A2, h.B1, aAsks);

        await AssertPrunedHistory(w, h.A2, h.SiteB, false);
        var state = await w.Replication(h.A2);
        AssertSetup(state.Cursors[h.OfB1].Received == received && state.IncarnationOf(h.OfB1.Incarnation)!.Fence > received, "A#2 to go on lacking the changes");
        await Reports(w, h.A2, h.B2, aAsks: true);
        await AssertPrunedHistory(w, h.A2, h.SiteB, false);
        await RegisterAgain(w, h.A2);
        await AssertPrunedHistory(w, h.A2, h.SiteB, false);
        await Reports(w, h.A2, h.B2, aAsks: true);
        await AssertPrunedHistory(w, h.A2, h.SiteB, false);
    }

    // And the other way about: B#1, put back so that it serves everything, has said so while its report was kept, which then held nothing of its stream. It is then put back to after it pruned and says
    // so, as an older one: that is its last word, which the next report does not replace.
    [RuleTheory("K-1")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task K1_the_last_word_of_an_older_instance_counts_also_where_it_lacks_the_changes_again(bool aAsks)
    {
        await using var w = await World();
        var h = await LearnsAtACallThatB1IsOlder(w, theNewerKnowsTheFence: true);
        await ServesEverythingAgain(w, h);
        await Reports(w, h.A2, h.B1, aAsks);
        await AssertPrunedHistory(w, h.A2, h.SiteB, false);

        await w.PutBack(h.B1Pruned);
        await Reports(w, h.A2, h.B1, aAsks);
        await AssertPrunedHistory(w, h.A2, h.SiteB, true);

        await Reports(w, h.A2, h.B2, aAsks);
        await AssertPrunedHistory(w, h.A2, h.SiteB, true);
    }

    // K-1: "A message that does not say from where it serves that stream is no later word on it, and replaces none." B#1 answers as a build would from before that was reported.
    [RuleTheory("K-1", "P-10")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task K1_an_older_instances_message_that_does_not_say_from_where_it_serves_its_stream_replaces_nothing(bool whileItsReportIsKept)
    {
        var answers = new ChunkFormModelTests.AlteredAnswers();
        await using var w = await World(new ChunkFormModelTests.AlteringProduct(answers));
        var h = await LearnsAtACallThatB1IsOlder(w, theNewerKnowsTheFence: true);
        if (!whileItsReportIsKept)
        {
            await Reports(w, h.A2, h.B2, aAsks: true);
        }

        await w.StartInstance(h.B1);
        await w.Heal(h.A2, h.B1);
        var b1 = h.OfB1.Incarnation.Value.ToString("D");
        answers.Alter = answer =>
        {
            if ((string?)answer["By"] != b1 || answer["Incs"] is not JsonArray said)
            {
                return false;
            }

            foreach (var entry in said)
            {
                ((JsonObject)entry!).Remove("Low");
            }

            return true;
        };
        await Reports(w, h.A2, h.B1, aAsks: true);
        AssertSetup(answers.Altered == 1, "B#1 to answer without a word on where it serves its streams from");
        answers.Alter = null;

        await AssertPrunedHistory(w, h.A2, h.SiteB, true);
        await Reports(w, h.A2, h.B2, aAsks: true);
        await AssertPrunedHistory(w, h.A2, h.SiteB, true);
    }

    // K-1: "So the older one's word on pruning in the report that the site keeps, or in the last answer of a peer that it has never registered"; "what the older one said there of the stream it writes under is
    // kept beyond that". B#1 writes a project before B#2 is restored from it, prunes that and one more, and answers A; the next answer is B#2's, which shows the one before for what it is and serves the first
    // project. The word stays until A holds that, and then raises nothing.
    [RuleTheory("K-1", "I-7")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task K1_the_word_stays_at_the_answer_that_shows_its_giver_to_be_older_at_a_site_with_and_without_a_registration(bool registered)
    {
        await using var w = await World(registerPeers: registered);
        var siteB = (await w.Replication(w.B)).Site;
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(w.A)).Incarnations.Any(i => i.Site == siteB) && (await w.Replication(w.A)).Peers.Count == (registered ? 1 : 0), "A to hold the row of B's site");
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "lacked", "Lacked by A"));
        var b2 = await RestoredBeside(w, w.B, await w.TakeBackup(w.B), unreachable: w.A);
        await PrunesWhatALacks(w, w.B);
        await w.Heal(w.A, w.B);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, w.A, siteB, true);
        await w.Cut(w.A, w.B);
        await w.Heal(w.A, b2);

        (await w.Handshake(w.A, b2)).AssertExchange(ExchangeResult.Completed);

        await AssertPrunedHistory(w, w.A, siteB, true);
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, w.A, siteB, false);
    }

    // ---- At a restore ---------------------------------------------------------------------------------------------------------------------------------

    // I-7 (decision 168): "What the site keeps of an earlier report, from before its backup or since its load, stops no restore: it raises the alert alone, in maintenance too". The backup holds the word of
    // B#1, B's current instance, and the row by which A knows B#0 as an older one. B#0 alone answers the load, or nobody: the restore replays, and opens degraded on the acknowledgement. B#1 then shows the
    // gap itself: "the check is made at every handshake", and stops a restore that still replays; one that has opened "keeps its alert and goes on".
    [RuleTheory("I-7", "K-1", "I-6")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task I7_the_kept_word_of_the_current_instance_stops_no_restore_that_an_older_one_or_nobody_answers(bool theOlderAnswers, bool acknowledged)
    {
        await using var w = await World();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var b1 = await RestoredBeside(w, w.B, await w.TakeBackup(w.B), unreachable: w.A);
        await w.Heal(w.A, b1);
        (await w.Pull(w.A, b1)).AssertExchange(ExchangeResult.Completed);
        await PrunesWhatALacks(w, b1);
        (await w.Handshake(w.A, b1)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, w.A, siteB, true);
        var ofA = await w.TakeBackup(w.A);
        await w.Cut(w.A, b1);
        if (theOlderAnswers)
        {
            await w.Heal(w.A, w.B);
        }

        var a2 = (await w.Restore(new RestoreBackup(ofA) { Rejoin = true, StopBeforeReplay = true, OpenDegradedIfUnreachable = acknowledged })).Instance;
        await AssertPrunedHistory(w, a2, siteB, true);
        if (theOlderAnswers)
        {
            (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        }

        Assert.Equal(acknowledged ? RestoreStep.OpenDegraded : RestoreStep.Replaying, (await w.Act(new CompleteRestore(a2))).Step);
        await AssertPrunedHistory(w, a2, siteB, true);

        await w.Heal(a2, b1);
        (await w.Handshake(a2, b1)).AssertExchange(ExchangeResult.Completed);

        Assert.Equal((acknowledged ? SiteMode.OpenDegraded : SiteMode.Maintenance, acknowledged ? RestoreStep.OpenDegraded : RestoreStep.PrunedHistory),
            ((await w.Replication(a2)).Mode, (await w.Replication(a2)).RestoreStep));
        await AssertPrunedHistory(w, a2, siteB, true);
    }

    // The same where B's current instance, which gave the word, has been put back since to before it pruned: it answers the load, gives the mark and serves everything. A completion that comes before the first
    // handshake of the replay, and asks nobody, finds its first word still kept, and does not stop; the restore opens at its mark.
    [RuleFact("I-7", "K-1")]
    public async Task I7_the_kept_word_of_the_current_instance_stops_no_restore_at_a_completion_that_asks_nobody()
    {
        await using var w = await World();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var beforePruning = await PrunesWhatALacks(w, w.B);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        var ofA = await w.TakeBackup(w.A);
        await w.PutBack(beforePruning);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        var loaded = await w.Restore(new RestoreBackup(ofA) { Rejoin = true, StopBeforeReplay = true });
        var ofB = await w.CurrentStream(w.B);
        var state = await w.Replication(loaded.Instance);
        AssertSetup(loaded.Step == RestoreStep.Adopted && state.HighWaterMark[ofB] > state.Cursors[ofB].Received, $"A#2 to adopt and to lack what lies below its mark ({loaded.Step})");
        await AssertPrunedHistory(w, loaded.Instance, siteB, true);

        Assert.Equal(RestoreStep.Replaying, (await w.Act(new CompleteRestore(loaded.Instance))).Step);

        (await w.Pull(loaded.Instance, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(loaded.Instance))).Step);
        await AssertPrunedHistory(w, loaded.Instance, siteB, false);
    }

    // ---- Helpers --------------------------------------------------------------------------------------------------------------------------------------

    /// <param name="A2">A restored from a backup that holds B#1's report, which was made while B#1 was B's current instance as far as A knew.</param>
    /// <param name="OfB1">The stream that B#1 writes under, of which A#2 lacks all that B#1 wrote while it had A deregistered.</param>
    /// <param name="B1BeforePruning">A backup of B#1 that holds those changes, with A deregistered.</param>
    /// <param name="B1Pruned">A backup of B#1 from after it had pruned them and registered A again.</param>
    private sealed record History(SiteRef A2, SiteRef B1, SiteRef B2, SiteId SiteB, OriginStream OfB1, BackupRef B1BeforePruning, BackupRef B1Pruned);

    /// <summary>
    /// A knows B#1 as B's current instance. B#1 deregisters A, writes, prunes that by age and registers A again; A shows the alert on B#1's report and is backed up. B#2 is restored from before those writes. B#1 learns from A that it is
    /// retired, and its fence comes to A#1, and, where so asked, to B#2. B#1 stops. A#2 is restored from the backup, beside A#1.
    /// </summary>
    private static async Task<History> LearnsAtACallThatB1IsOlder(SpecWorld w, bool theNewerKnowsTheFence)
    {
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var b1 = await RestoredBeside(w, w.B, await w.TakeBackup(w.B), unreachable: w.A);
        await w.StopInstance(w.B);
        await w.Heal(w.A, b1);
        (await w.Pull(w.A, b1)).AssertExchange(ExchangeResult.Completed);
        var ofB1 = await w.CurrentStream(b1);
        await w.Elapse(TimeSpan.FromSeconds(1));
        var before = await w.TakeBackup(b1);
        var beforePruning = await PrunesWhatALacks(w, b1);
        var pruned = await w.TakeBackup(b1);
        (await w.Handshake(w.A, b1)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, w.A, siteB, true);
        var ofA = await w.TakeBackup(w.A);
        var b2 = await RestoredBeside(w, b1, before, unreachable: w.A);
        await w.Heal(w.A, b2);
        (await w.Handshake(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        await TellB0(w);
        await w.Heal(w.A, b1);
        (await w.Handshake(w.A, b1)).AssertExchange(ExchangeResult.Completed);
        (await w.Handshake(w.A, b1)).AssertExchange(ExchangeResult.Completed);
        var state = await w.Replication(w.A);
        AssertSetup(state.IncarnationOf(ofB1.Incarnation)!.Fence > state.Cursors[ofB1].Received, "B#1 to have told A#1 its fence");
        if (theNewerKnowsTheFence)
        {
            (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
            await TellB0(w);
        }

        await w.StopInstance(b1);
        var a2 = await LoadedAndOpened(w, ofA, b2);
        var restored = await w.Replication(a2);
        AssertSetup(restored.IncarnationOf(ofB1.Incarnation) is { IsCurrent: false }, "A#2 to know B#1 as an older instance");
        AssertSetup((restored.IncarnationOf(ofB1.Incarnation)!.Fence > restored.Cursors[ofB1].Received) == theNewerKnowsTheFence, "A#2 to have learned the fence, or not");
        return new History(a2, b1, b2, siteB, ofB1, beforePruning, pruned);
    }

    /// <summary>A#1 asks B#0, which learns from its request all that A#1 knows of B's instances, and stops.</summary>
    private static async Task TellB0(SpecWorld w)
    {
        await w.StartInstance(w.B);
        await w.Heal(w.A, w.B);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await w.Cut(w.A, w.B);
        await w.StopInstance(w.B);
    }

    /// <summary>A#2, restored beside A#1 while nobody answers, and opened degraded. B#0 tells it in a handshake what A#1 had told B#0. From then on it is in reach of the newer instance of B.</summary>
    private static async Task<SiteRef> LoadedAndOpened(SpecWorld w, BackupRef ofA, SiteRef newer)
    {
        await w.Elapse(TimeSpan.FromSeconds(1));
        await w.Cut(w.A, newer);
        var loaded = await w.Restore(new RestoreBackup(ofA) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(loaded is { Step: RestoreStep.OpenDegraded, Refusal: null }, $"A#2 to open degraded ({loaded.Step})");
        var a2 = loaded.Instance;
        await w.StartInstance(w.B);
        await w.Heal(a2, w.B);
        (await w.Handshake(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        await w.StopInstance(w.B);
        await w.Heal(a2, newer);
        return a2;
    }

    /// <summary>An instance restored from the backup beside the one it was taken of, without a peer, which is out of reach of that one and of the new one.</summary>
    private static async Task<SiteRef> RestoredBeside(SpecWorld w, SiteRef instance, BackupRef backup, SiteRef unreachable)
    {
        await w.Cut(unreachable, instance);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"the new instance to open degraded ({restored.Step})");
        return restored.Instance;
    }

    /// <summary>The instance deregisters A, writes, prunes by age, and registers A again, acknowledging what that asks. Returns a backup of it from before it pruned.</summary>
    private static async Task<BackupRef> PrunesWhatALacks(SpecWorld w, SiteRef instance)
    {
        await w.ActAssertCommitted(new ConfigurePeer(instance, w.Admin, w.A, PeerAction.Deregister));
        await w.ActAssertCommitted(new CreateProject(instance, w.Admin, "alone", "Written alone"));
        await w.Elapse(PastTheAge);
        await w.Act(new StoreRunningTime(instance));
        var backup = await w.TakeBackup(instance);
        await w.RunJob(instance, SiteJob.ChangeLogPruning);
        AssertSetup((await w.Replication(instance)).LogStarts.ContainsKey(await w.CurrentStream(instance)), "the instance to have pruned the stream it writes under");
        await RegisterWithWhatItAsks(w, instance);
        return backup;
    }

    /// <summary>B#1 is put back to before it pruned, registers A again, which asks for nothing then, and is in reach of A#2. It does not know that it is retired.</summary>
    private static async Task ServesEverythingAgain(SpecWorld w, History h)
    {
        await w.PutBack(h.B1BeforePruning);
        await w.ActAssertCommitted(new ConfigurePeer(h.B1, w.Admin, w.A, PeerAction.Register));
        AssertSetup(!(await w.Replication(h.B1)).LogStarts.ContainsKey(h.OfB1), "B#1 to serve all of the stream it writes under");
        await w.Heal(h.A2, h.B1);
    }

    private static async Task RegisterWithWhatItAsks(SpecWorld w, SiteRef instance)
    {
        var asked = (await w.Act(new ConfigurePeer(instance, w.Admin, w.A, PeerAction.Register))).AssertRefused(RefusalKind.Unacknowledged).PrunedChanges;
        await w.ActAssertCommitted(new ConfigurePeer(instance, w.Admin, w.A, PeerAction.Register) { AcknowledgedPrunedChanges = asked });
    }

    private static async Task RegisterAgain(SpecWorld w, SiteRef site)
    {
        await w.ActAssertCommitted(new ConfigurePeer(site, w.Admin, w.B, PeerAction.Deregister));
        await w.ActAssertCommitted(new ConfigurePeer(site, w.Admin, w.B, PeerAction.Register));
    }

    /// <summary>The instance of B says from where it serves its streams: in the answer to A's handshake, or in a request of its own.</summary>
    private static async Task Reports(SpecWorld w, SiteRef a, SiteRef instance, bool aAsks) =>
        (await (aAsks ? w.Handshake(a, instance) : w.Pull(instance, a))).AssertExchange(ExchangeResult.Completed);

    private static async Task AssertPrunedHistory(SpecWorld w, SiteRef site, SiteId siteB, bool stands) =>
        Assert.Equal(stands, (await w.Report(site)).Alerts.Any(a => a.Kind == AlertKind.PrunedHistory && a.IsActive && a.Origin == siteB));

    private static async Task<SpecWorld> World(ISiteProduct? product = null, bool registerPeers = true) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(product ?? new ReferenceProduct(), new ReferenceDatabaseProvider())
            .CreateAsync(WorldSpec.TwoSites with { RegisterPeers = registerPeers }, TestContext.Current.CancellationToken));
}
