using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.AnswerToTheCallTests;
using static Alexandria.Replication.Tests.Spec.P1A_1.WithoutThePeersRowTests;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// Decision 168, points 1 and 2: the word on pruning that a site keeps of its peer.
//
// K-1: the older one's word in the report that the site keeps "goes on raising the alert as it stands, while the site needs those changes
// (I-7), until the next report or answer that is kept replaces it [...]. What the older one said there of the stream it writes under is
// kept beyond that as an older instance's [...] and on the same condition", which is that the site "has not received every change below
// that". "Whether the site needs any of them is asked when the alert is judged." C-163 says the same of a registration again.
// I-7: "What the site keeps of an earlier report (K-1), from before its backup or since its load, stops no restore: it raises the alert
// alone, in maintenance too."
public sealed class KeptWordTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // ---- Point 2: an instance that the site learns later to be an older one ------------------------------

    // A is lost with the older instance of B, and restored from a backup that it made while it showed the alert on that instance's word
    // as the current one's. The newer instance holds the older one's stream to where its own backup did, knows from A the fence that the
    // older one reported, and has pruned nothing. So A lacks what lies between, and nobody will say it again.
    // Catches: the word dropped with the report that the newer instance's replaces; dropped at a registration again.
    [SubjectFact(Subjects.LearnedLaterToBeOlder, "K-1", "K-4", "I-7", "168")]
    public async Task What_it_pruned_of_its_own_stream_outlasts_the_newer_instances_report_and_a_registration_again()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await AlertOnAnInstanceSinceReplaced(w);
        await ToldOfTheFence(w, h);
        (await w.Handshake(h.Newer, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.StopInstance(h.Older);

        var restored = await w.Restore(new RestoreBackup(h.BackupOfA) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, $"A#2 to stop before its replay ({restored.Step})");
        var a2 = restored.Instance;
        AssertSetup((await w.Replication(a2)).IncarnationOf(h.Stream.Incarnation)?.Fence >= h.PrunedTo, "A#2 to know the fence from the answer to its call");
        await AssertPrunedHistory(w, a2, h.SiteB); // The report of the backup, whole: an answer to a call replaces nothing of it (I-5).

        (await w.Handshake(a2, h.Newer)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, a2, h.SiteB);
        (await w.Pull(a2, h.Newer)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
        await AssertPrunedHistory(w, a2, h.SiteB);

        await RegisteredAgain(w, a2);
        await AssertPrunedHistory(w, a2, h.SiteB);
        (await w.Handshake(a2, h.Newer)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, a2, h.SiteB);
    }

    // The newer instance answers A#2 before it has heard of the fence, and A#2 needs nothing then. The newer one learns it from A#1, which
    // still runs, and A#2 from the newer one. In two rows A#2 registers B again before that.
    // Catches: what is kept judged by what the site needs at the replacement, or at a registration again after it, so that nothing is left
    // to raise the alert when the fence rises.
    [SubjectTheory(Subjects.LearnedLaterToBeOlder, "K-1", "K-4", "I-7", "I-3", "168")]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task The_alert_returns_where_the_fence_rises_after_the_newer_instances_report(bool siteAsks, bool registeredAgain)
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await AlertOnAnInstanceSinceReplaced(w);
        await ToldOfTheFence(w, h);
        var restored = await w.Restore(new RestoreBackup(h.BackupOfA) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Open, $"A#2 to open ({restored.Step})");
        var a2 = restored.Instance;
        AssertSetup((await w.Replication(a2)).IncarnationOf(h.Stream.Incarnation)?.Fence < h.PrunedTo, "A#2 to know a lower fence");
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.PrunedHistory); // I-7: it needs nothing above the fence it knows.
        if (registeredAgain)
        {
            await RegisteredAgain(w, a2);
            (await w.Report(a2)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        }

        await w.Handshake(w.A, h.Newer);
        await Exchange(w, a2, h.Newer, siteAsks);

        AssertSetup((await w.Replication(a2)).IncarnationOf(h.Stream.Incarnation)?.Fence >= h.PrunedTo, "the fence to have risen at A#2");
        await AssertPrunedHistory(w, a2, h.SiteB);
    }

    // The older instance is put back to before its pruning and registers A again. A#2 has learned of the newer one from the answer to its
    // load's call, and keeps the older one's report still. The older one now says that it serves everything, and its fence, in a handshake
    // that brings none of the changes.
    // Catches: its later word not written into the report that is kept, so that the first one stands and is kept at the replacement too; a
    // word that lacks nothing passed over for being nothing to keep.
    [SubjectFact(Subjects.LearnedLaterToBeOlder, "K-1", "I-7", "168")]
    public async Task Its_last_word_counts_where_it_serves_everything_again_before_the_newer_one_reports()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await AlertOnAnInstanceSinceReplaced(w);
        var restored = await w.Restore(new RestoreBackup(h.BackupOfA) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, $"A#2 to stop before its replay ({restored.Step})");
        var a2 = restored.Instance;
        await ServesEverythingAgain(w, h);

        (await w.Handshake(a2, h.Older)).AssertExchange(ExchangeResult.Completed);
        await AssertFenceAboveWhatWasReceived(w, h, a2);
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.PrunedHistory);

        (await w.Handshake(a2, h.Newer)).AssertExchange(ExchangeResult.Completed);
        await AssertFenceAboveWhatWasReceived(w, h, a2);
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        (await w.Pull(a2, h.Newer)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
        await RegisteredAgain(w, a2);
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.PrunedHistory);
    }

    // Only the older instance, which knows that it is retired, answers A#2's load: A#2 opens degraded on the acknowledgement with the
    // older one's report still kept, which it gave while it was the current one, and knows by then that it is not.
    // Catches: the whole report cleared, as a current instance's is.
    [SubjectFact(Subjects.LearnedLaterToBeOlder, "K-4", "K-1", "168")]
    public async Task What_it_pruned_of_its_own_stream_outlasts_a_registration_again_before_the_newer_one_reports()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await AlertOnAnInstanceSinceReplaced(w);
        await ToldOfTheFence(w, h);
        var a2 = await RestoredWhereTheOlderOneAlone(w, h);
        await AssertPrunedHistory(w, a2, h.SiteB);

        await RegisteredAgain(w, a2);

        await AssertPrunedHistory(w, a2, h.SiteB);
        var view = (await w.Replication(a2)).PeerOf(h.SiteB);
        Assert.NotNull(view);
        Assert.Empty(view.AcknowledgedWatermarks);
        Assert.Empty(view.ReportedHeads);
        Assert.Null(view.LastSuccessAt);
        await w.Heal(a2, h.Newer);
        (await w.Handshake(a2, h.Newer)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, a2, h.SiteB);
    }

    // A is put back, without the restore tool, to its backup, and the newer instance knows the fence. In the second row A has never
    // registered B: "It is the same for the last answer of a peer that the site has never registered", and a registration moves it.
    // Catches: what is kept tied to the peer's row; lost at the registration, which is the first and clears nothing.
    [SubjectTheory(Subjects.LearnedLaterToBeOlder, "K-1", "K-4", "I-7", "168")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_same_holds_of_the_last_answer_of_a_peer_never_registered(bool registered)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = registered });
        var h = await AlertOnAnInstanceSinceReplaced(w, registered);
        await ToldOfTheFence(w, h);
        (await w.Handshake(w.A, h.Newer)).AssertExchange(ExchangeResult.Completed); // Its request tells the newer one the fence.
        await w.StopInstance(h.Older);
        await w.PutBack(h.BackupOfA);
        await AssertPrunedHistory(w, w.A, h.SiteB);

        (await w.Handshake(w.A, h.Newer)).AssertExchange(ExchangeResult.Completed);

        AssertSetup((await w.Replication(w.A)).IncarnationOf(h.Stream.Incarnation)?.Fence >= h.PrunedTo, "A to learn the fence from the newer instance");
        await AssertPrunedHistory(w, w.A, h.SiteB);
        if (registered)
        {
            await RegisteredAgain(w, w.A);
        }
        else
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        }

        await AssertPrunedHistory(w, w.A, h.SiteB);
    }

    // A registration again while the older instance's report is still the kept one, under a low fence. A still older
    // instance, B#0, answers A#2's load, tells it of B#2, the current one, and of the fence that B#2 knows of B#1's stream, and leaves
    // the peer out of reach (I-6). B#1 tells its own fence to A#1 only afterwards, and A#2 has it from B#2.
    // Catches: what a registration again keeps asked by what the site needs then.
    [SubjectFact(Subjects.LearnedLaterToBeOlder, "K-4", "K-1", "I-7", "I-3", "168")]
    public async Task A_registration_again_keeps_it_while_the_report_is_still_kept_and_the_fence_is_low()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var (b0, b1) = (w.B, await RestoredBesideAssertOpen(w, w.B));
        (await w.Pull(w.A, b1)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(b1, w.A)).AssertExchange(ExchangeResult.Completed);
        var stream = await w.CurrentStream(b1);
        var beforeWrites = await w.TakeBackup(b1);
        await PrunesAndRegistersAgain(w, b1);
        var prunedTo = (await LogStartTests.LogStartOf(w, b1, stream))!.Sequence;
        (await w.Handshake(w.A, b1)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, w.A, siteB);
        var backup = await w.TakeBackup(w.A);
        var newest = await w.Restore(new RestoreBackup(beforeWrites) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(newest.Step == RestoreStep.Open, $"B#2 to open ({newest.Step})");
        var b2 = newest.Instance;
        await w.Cut(w.A, b0);
        await w.Cut(w.A, b1);
        (await w.Handshake(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        await w.Heal(w.A, b0);
        (await w.Handshake(b0, w.A)).AssertExchange(ExchangeResult.Completed);
        (await w.Handshake(w.A, b0)).AssertExchange(ExchangeResult.Completed);
        await w.Cut(w.A, b2);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true, StopBeforeReplay = true, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Adopted, $"A#2 to stop before its replay ({restored.Step})");
        var a2 = restored.Instance;
        foreach (var instance in new[] { b0, b1, b2 })
        {
            await w.Cut(a2, instance);
        }

        AssertSetup((await Completed(w, a2)).Step == RestoreStep.OpenDegraded, "A#2 to open degraded");
        var state = await w.Replication(a2);
        AssertSetup(state.IncarnationOf((await w.Replication(b2)).CurrentIncarnation)?.IsCurrent == true, "A#2 to know B#2 as the current instance");
        AssertSetup(state.IncarnationOf(stream.Incarnation)?.Fence < prunedTo, "A#2 to know a low fence of B#1's stream");
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.PrunedHistory);

        await RegisteredAgain(w, a2);

        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        await w.Heal(w.A, b1);
        (await w.Handshake(w.A, b1)).AssertExchange(ExchangeResult.Completed);
        await w.Heal(w.A, b2);
        (await w.Handshake(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        await w.Heal(a2, b2);
        (await w.Handshake(a2, b2)).AssertExchange(ExchangeResult.Completed);
        state = await w.Replication(a2);
        AssertSetup(state.IncarnationOf(stream.Incarnation)?.Fence >= prunedTo && state.CursorOf(stream)?.Received < prunedTo, "A#2 to lack what B#1 pruned, below the fence");
        await AssertPrunedHistory(w, a2, siteB);
    }

    // The older instance, B#2, had pruned both the stream that it writes under and B's first. The newer one, from before either, serves the
    // first whole, and shows so. B#2 is then put back to where it had pruned the first alone: its word on its own stream is that it
    // serves it from the first change, and its word on the other counts for nothing beside the newer one's report.
    // Catches: both kept beside that report, so that the alert stands for changes that the newer instance serves.
    [SubjectFact(Subjects.LearnedLaterToBeOlder, "K-1", "I-7", "168")]
    public async Task Of_an_instance_that_had_pruned_two_streams_its_word_on_its_own_alone_outlasts_the_report()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var first = await w.CurrentStream(w.B);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "pruned", "Pruned"));
        await w.Elapse(PastTheAge);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "later", "Later")); // K-2: it stores the running time that the restore starts from.
        var second = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true });
        AssertSetup(second.Step == RestoreStep.Open, $"B#2 to open ({second.Step})");
        var older = second.Instance;
        var own = await w.CurrentStream(older);
        var beforeEither = await w.TakeBackup(older);
        await w.ActAssertCommitted(new CreateProject(older, w.Admin, "own", "Own"));
        await w.RunJob(older, SiteJob.ChangeLogPruning);
        var firstPrunedTo = (await LogStartTests.LogStartOf(w, older, first))!.Sequence;
        AssertSetup(await LogStartTests.LogStartOf(w, older, own) is null, "B#2 to have pruned nothing of its own stream yet");
        var ownWhole = await w.TakeBackup(older);
        await w.Elapse(PastTheAge);
        await w.RunJob(older, SiteJob.ChangeLogPruning);
        AssertSetup(await LogStartTests.LogStartOf(w, older, own) is not null, "B#2 to have pruned its own stream");
        await RegistersAgain(w, older);
        (await w.Handshake(w.A, older)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, w.A, siteB);
        var third = await w.Restore(new RestoreBackup(beforeEither) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(third.Step == RestoreStep.Open, $"B#3 to open ({third.Step})");
        await w.ActAssertCommitted(new ConfigurePeer(third.Instance, w.Admin, w.A, PeerAction.Register));

        (await w.Handshake(w.A, third.Instance)).AssertExchange(ExchangeResult.Completed);

        await AssertPrunedHistory(w, w.A, siteB); // On the older one's word on its own stream, of which A has received nothing.
        await w.PutBack(ownWhole);
        await RegistersAgain(w, older);
        (await w.Handshake(w.A, older)).AssertExchange(ExchangeResult.Completed);
        var state = await w.Replication(w.A);
        AssertSetup(state.IncarnationOf(first.Incarnation)?.Fence >= firstPrunedTo && (state.CursorOf(first)?.Received ?? Sequence.Zero) < firstPrunedTo, "A to lack what was pruned of B's first stream, below its fence");
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
    }

    // ---- What of it the product has --------------------------------------------------------------------

    // The older instance is known as one when it speaks. It does not know it, and tells no fence,
    // so that A needs nothing yet, and is backed up so. Then the fence rises, at A and at the newer instance, which alone is heard by A#2.
    // Catches: an older instance's word kept only where the site needs the changes as it is spoken; not kept over a load of the backup.
    [SubjectFact(Subjects.LearnedLaterToBeOlderHeld, "K-1", "I-7", "I-3", "168")]
    public async Task What_an_instance_known_as_an_older_one_says_is_kept_under_a_low_fence_and_over_a_load()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        var siteB = (await w.Replication(w.B)).Site;
        var stream = await w.CurrentStream(w.B);
        var newer = await RestoredBesideAssertOpen(w, w.B);
        (await w.Pull(w.A, newer)).AssertExchange(ExchangeResult.Completed);
        await w.Cut(w.A, w.B);
        await PrunesAndRegistersAgain(w, w.B);
        var prunedTo = (await LogStartTests.LogStartOf(w, w.B, stream))!.Sequence;
        await w.Heal(w.A, w.B);

        (await w.Handshake(w.B, w.A)).AssertExchange(ExchangeResult.Completed);

        AssertSetup((await w.Replication(w.A)).IncarnationOf(stream.Incarnation) is { IsCurrent: false } known && known.Fence < prunedTo, "A to know B#1 as an older instance, under a low fence");
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        var backup = await w.TakeBackup(w.A);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, w.A, siteB);
        (await w.Handshake(w.A, newer)).AssertExchange(ExchangeResult.Completed);
        (await w.Handshake(newer, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Adopted, $"A#2 to stop before its replay ({restored.Step})");
        var a2 = restored.Instance;

        (await w.Handshake(a2, newer)).AssertExchange(ExchangeResult.Completed);

        var state = await w.Replication(a2);
        AssertSetup(state.IncarnationOf(stream.Incarnation)?.Fence >= prunedTo && state.CursorOf(stream)?.Received < prunedTo, "A#2 to lack what B#1 pruned, below the fence");
        await AssertPrunedHistory(w, a2, siteB);
    }

    // The older instance has spoken as one, so that its word is kept beside the newer one's report. Put back, it serves everything.
    // Catches: a word that lacks nothing passed over, so that the earlier one stands for good.
    [SubjectTheory(Subjects.LearnedLaterToBeOlderHeld, "K-1", "I-7", "168")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_it_says_later_takes_the_place_of_what_is_kept_of_it_as_an_older_one(bool siteAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await AlertOnAnInstanceSinceReplaced(w);
        await ToldOfTheFence(w, h);
        await AssertPrunedHistory(w, w.A, h.SiteB);
        await ServesEverythingAgain(w, h);

        await Exchange(w, w.A, h.Older, siteAsks);

        await AssertFenceAboveWhatWasReceived(w, h, w.A);
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        (await w.Handshake(w.A, h.Newer)).AssertExchange(ExchangeResult.Completed);
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
    }

    // The older instance has pruned a stream of its site that it does not write under, and the newer one serves it. Only the older one
    // answers A#2's load, as above. Its report raises the alert though A#2 knows by then that it is the older one.
    // Catches: the report narrowed at the moment the site learns; the word on the other stream kept beyond the report, or beyond a
    // registration again, where it would ask for a seed that nobody needs.
    [SubjectTheory(Subjects.LearnedLaterToBeOlderHeld, "K-1", "K-4", "I-7", "168")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_it_pruned_of_another_stream_stands_until_the_newer_one_reports_or_the_peer_is_registered_again(bool registeredAgain)
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await AlertOnAnotherStreamOfAnInstanceSinceReplaced(w);
        await ToldOfTheFence(w, h);
        var a2 = await RestoredWhereTheOlderOneAlone(w, h);
        await AssertPrunedHistory(w, a2, h.SiteB);
        if (registeredAgain)
        {
            await RegisteredAgain(w, a2);
            (await w.Report(a2)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        }

        await w.Heal(a2, h.Newer);
        (await w.Handshake(a2, h.Newer)).AssertExchange(ExchangeResult.Completed);

        AssertSetup((await w.Replication(a2)).CursorOf(h.Stream)?.Received < h.PrunedTo, "A#2 to have received nothing of it");
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.PrunedHistory);
    }

    // As the one before, and the older instance speaks once more, as one, before the newer one reports: it has pruned nothing of the stream
    // it writes under, and says so. "What the instance says later of that stream [...] takes the place of what it said before".
    // Catches: its later word taken for one on everything that the kept report says, so that the alert on the other stream ends, or comes
    // to rest on what an older instance says of a stream that is not its own.
    [SubjectTheory(Subjects.LearnedLaterToBeOlderHeld, "K-1", "I-7", "168")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_it_says_later_of_its_own_stream_changes_nothing_of_what_it_had_said_of_another(bool siteAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await AlertOnAnotherStreamOfAnInstanceSinceReplaced(w);
        await ToldOfTheFence(w, h);
        var a2 = await RestoredWhereTheOlderOneAlone(w, h);
        await AssertPrunedHistory(w, a2, h.SiteB);
        await w.Heal(a2, h.Older);

        await Exchange(w, a2, h.Older, siteAsks);

        await AssertPrunedHistory(w, a2, h.SiteB);
        await w.Heal(a2, h.Newer);
        (await w.Handshake(a2, h.Newer)).AssertExchange(ExchangeResult.Completed);
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.PrunedHistory);
    }

    // ---- Point 1: a kept word stops no restore ---------------------------------------------------------

    /// <summary>Who answers the load.</summary>
    public enum Answers
    {
        Nobody,
        AnOlderInstance,
    }

    // A knows both instances of B before the newer one prunes what A lacks. A is backed up with the newer one's word, which is the current
    // instance's still.
    // Catches: a restore stopped for what its rows say of a peer that does not answer, which would refuse the operator the degraded opening
    // that I-6 gives; the alert left out while the site is in maintenance; the stop that the current instance's own answer makes left out.
    [SubjectTheory(Subjects.KeptWordStopsNoRestoreHeld, "I-7", "I-6", "168")]
    [InlineData(Answers.Nobody, false)]
    [InlineData(Answers.Nobody, true)]
    [InlineData(Answers.AnOlderInstance, false)]
    [InlineData(Answers.AnOlderInstance, true)]
    public async Task The_current_instances_word_in_the_backup_stops_nothing_until_that_instance_answers(Answers answers, bool acknowledged)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var current = await RestoredBesideAssertOpen(w, w.B);
        (await w.Handshake(w.A, current)).AssertExchange(ExchangeResult.Completed);
        await PrunesAndRegistersAgain(w, current);
        (await w.Handshake(w.A, current)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, w.A, siteB);
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, current);
        if (answers == Answers.Nobody)
        {
            await w.Cut(w.A, w.B);
        }

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = acknowledged });

        var a2 = restored.Instance;
        Assert.Equal((acknowledged ? RestoreStep.OpenDegraded : RestoreStep.Replaying, null), (restored.Step, restored.Refusal));
        await AssertPrunedHistory(w, a2, siteB);
        if (!acknowledged)
        {
            for (var i = 0; i < 2; i++)
            {
                Assert.Equal((RestoreStep.Replaying, null), await Completed(w, a2));
                Assert.Equal(SiteMode.Maintenance, (await w.Replication(a2)).Mode);
                await AssertPrunedHistory(w, a2, siteB);
            }
        }

        await w.Heal(a2, current);
        (await w.Handshake(a2, current)).AssertExchange(ExchangeResult.Completed);

        await AssertPrunedHistory(w, a2, siteB);
        if (acknowledged)
        {
            Assert.Equal(SiteMode.OpenDegraded, (await w.Replication(a2)).Mode);
            await w.ActAssertCommitted(new CreateProject(a2, w.Admin, "goes-on", "Goes on"));
        }
        else
        {
            Assert.Equal((RestoreStep.PrunedHistory, null), await Completed(w, a2));
        }
    }

    // B, the current instance, is put back to before its pruning. It answers A#2's load, and serves everything. The mark stands, above
    // what A#2 has received, when the completions come, before the first handshake of the replay replaces the word.
    // Catches: a completion that asks nobody and judges the mark that stands by what was said before the backup.
    [SubjectFact(Subjects.KeptWordStopsNoRestoreHeld, "I-7", "I-6", "168")]
    public async Task A_completion_does_not_stop_a_restore_on_a_word_that_the_peer_put_back_no_longer_gives()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var stream = await w.CurrentStream(w.B);
        var beforePruning = await PrunesAndRegistersAgain(w, w.B);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, w.A, siteB);
        var backup = await w.TakeBackup(w.A);
        await w.PutBack(beforePruning);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });

        Assert.Equal((RestoreStep.Adopted, null), (restored.Step, restored.Refusal));
        var a2 = restored.Instance;
        AssertSetup((await w.Replication(a2)).HighWaterMark[stream] > (await w.Replication(a2)).CursorOf(stream)?.Received, "the mark to ask for what B had pruned");
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal((RestoreStep.Replaying, null), await Completed(w, a2));
            await AssertPrunedHistory(w, a2, siteB);
        }

        (await w.Handshake(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal((RestoreStep.Open, null), await Completed(w, a2));
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.PrunedHistory);
    }

    // A holds no row of B's site, and has the word of B#2, the current instance, which has pruned the whole of B's stream, the row's
    // creation with it. B#1 alone answers A#2's load: it gives the mark, since without the row nobody is known to be older for that (K-1).
    // Catches: as the one before, where the word is kept without the peer's row.
    [SubjectFact(Subjects.KeptWordStopsNoRestoreHeld, "I-7", "K-1", "I-6", "168")]
    public async Task A_completion_does_not_stop_a_restore_without_the_row_on_the_current_instances_word_under_an_older_ones_mark()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteB = (await w.Replication(w.B)).Site;
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed); // B's backup holds the row of A's site, so that B#2 opens at its load.
        var current = await RestoredBesideAssertOpen(w, w.B);
        await PrunesAndRegistersAgain(w, current);
        (await w.Handshake(w.A, current)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, w.A, siteB);
        AssertSetup(!await HoldsTheRow(w, w.A, siteB), "A to hold no row of B's site");
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, current);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });

        Assert.Equal((RestoreStep.Adopted, null), (restored.Step, restored.Refusal));
        var a2 = restored.Instance;
        AssertSetup((await w.Replication(a2)).HighWaterMark.Count > 0, "B#1 to give the mark");
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal((RestoreStep.Replaying, null), await Completed(w, a2));
            await AssertPrunedHistory(w, a2, siteB);
        }

        await w.Cut(a2, w.B);
        await w.Heal(a2, current);
        (await w.Handshake(a2, current)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal((RestoreStep.PrunedHistory, null), await Completed(w, a2));
    }

    // ---- The histories ---------------------------------------------------------------------------------

    /// <summary>
    /// The instance whose word A has, and the one that is B's current instance since; the stream that the older one pruned, to where; A's
    /// backup, which shows the alert and knows nothing of the newer one; and the older one's, from before it pruned.
    /// </summary>
    internal sealed record History(SiteId SiteB, SiteRef Older, SiteRef Newer, OriginStream Stream, Sequence PrunedTo, BackupRef BackupOfA, BackupRef BeforePruning);

    /// <summary>B prunes what it wrote under itself and A lacks, and A shows the alert and is backed up. B#2 is restored beside B from before those writes.</summary>
    internal static async Task<History> AlertOnAnInstanceSinceReplaced(SpecWorld w, bool registered = true)
    {
        await w.Settle();
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        var siteB = (await w.Replication(w.B)).Site;
        var stream = await w.CurrentStream(w.B);
        var before = await w.TakeBackup(w.B);
        var beforePruning = await PrunesAndRegistersAgain(w, w.B);
        var prunedTo = (await LogStartTests.LogStartOf(w, w.B, stream))!.Sequence;
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, w.A, siteB);
        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(before) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = !registered });
        AssertSetup(restored.Step == (registered ? RestoreStep.Open : RestoreStep.OpenDegraded), $"B#2 to open ({restored.Step})");
        return new History(siteB, w.B, restored.Instance, stream, prunedTo, backup, beforePruning);
    }

    /// <summary>
    /// The same of a stream that the older instance does not write under: B writes under its first stream what A lacks, and is restored three
    /// months later. B#2 prunes that and nothing of its own. B#3 is restored beside it from before the pruning.
    /// </summary>
    private static async Task<History> AlertOnAnotherStreamOfAnInstanceSinceReplaced(SpecWorld w)
    {
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var stream = await w.CurrentStream(w.B);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "pruned", "Pruned"));
        await w.Elapse(PastTheAge);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "later", "Later")); // K-2: it stores the running time that the restore starts from.
        var second = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true });
        AssertSetup(second.Step == RestoreStep.Open, $"B#2 to open ({second.Step})");
        var older = second.Instance;
        var beforePruning = await w.TakeBackup(older);
        await w.RunJob(older, SiteJob.ChangeLogPruning);
        var prunedTo = (await LogStartTests.LogStartOf(w, older, stream))!.Sequence;
        AssertSetup(await LogStartTests.LogStartOf(w, older, await w.CurrentStream(older)) is null, "B#2 to have pruned nothing of its own stream");
        await RegistersAgain(w, older);
        (await w.Handshake(w.A, older)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, w.A, siteB);
        var backup = await w.TakeBackup(w.A);
        await w.Elapse(TimeSpan.FromMinutes(1)); // I-4: B#3, which asks nobody, adopts the later incarnation.
        var third = await w.Restore(new RestoreBackup(beforePruning) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(third.Step == RestoreStep.Open, $"B#3 to open ({third.Step})");
        await w.ActAssertCommitted(new ConfigurePeer(third.Instance, w.Admin, w.A, PeerAction.Register));
        return new History(siteB, older, third.Instance, stream, prunedTo, backup, beforePruning);
    }

    /// <summary>A hears the newer instance and then the older one, which learns from A that it is retired and tells its fence in the answer.</summary>
    internal static async Task ToldOfTheFence(SpecWorld w, History h)
    {
        (await w.Handshake(w.A, h.Newer)).AssertExchange(ExchangeResult.Completed);
        (await w.Handshake(w.A, h.Older)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(h.Older)).ReadOnly == ReadOnlyReason.IncarnationRetired, "the older instance to know that it is retired");
        AssertSetup((await w.Replication(w.A)).IncarnationOf(h.Stream.Incarnation)?.Fence >= h.PrunedTo, "A to know the fence of its stream");
    }

    /// <summary>
    /// A is replaced by a restore of its backup. The older instance alone answers the call of its load, which tells A#2 of the newer one
    /// and leaves the kept report (I-5), and nobody is in reach when A#2 opens degraded.
    /// </summary>
    private static async Task<SiteRef> RestoredWhereTheOlderOneAlone(SpecWorld w, History h)
    {
        await w.Cut(w.A, h.Newer);
        var restored = await w.Restore(new RestoreBackup(h.BackupOfA) { Rejoin = true, OpenDegradedIfUnreachable = true, StopBeforeReplay = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, $"A#2 to stop before its replay ({restored.Step})");
        await w.Cut(restored.Instance, h.Older); // So that the older one says nothing in an exchange: what it says there as an older one is kept today.
        AssertSetup((await Completed(w, restored.Instance)).Step == RestoreStep.OpenDegraded, "A#2 to open degraded");
        AssertSetup(
            (await w.Replication(restored.Instance)).IncarnationOf((await w.Replication(h.Newer)).CurrentIncarnation)?.IsCurrent == true,
            "A#2 to know B's current instance from the older one's answer");
        return restored.Instance;
    }

    /// <summary>The older instance is put back to before its pruning, without the restore tool, and registers A, which it has nothing to ask about.</summary>
    internal static async Task ServesEverythingAgain(SpecWorld w, History h)
    {
        await w.PutBack(h.BeforePruning);
        await w.ActAssertCommitted(new ConfigurePeer(h.Older, w.Admin, w.A, PeerAction.Register));
        AssertSetup(await LogStartTests.LogStartOf(w, h.Older, h.Stream) is null, "the older instance to serve its stream from the first change");
    }

    /// <summary>The site would take in what the older instance had pruned, and holds none of it.</summary>
    internal static async Task AssertFenceAboveWhatWasReceived(SpecWorld w, History h, SiteRef site)
    {
        var state = await w.Replication(site);
        AssertSetup(
            state.IncarnationOf(h.Stream.Incarnation)?.Fence >= h.PrunedTo && state.CursorOf(h.Stream)?.Received < h.PrunedTo,
            $"{site} to lack what had been pruned, below the fence");
    }

    /// <summary>
    /// The instance of B deregisters A, writes a project that A lacks, prunes it by age, and registers A again. Gives its backup from before
    /// the pruning, in which A is deregistered.
    /// </summary>
    internal static async Task<BackupRef> PrunesAndRegistersAgain(SpecWorld w, SiteRef instance)
    {
        await w.ActAssertCommitted(new ConfigurePeer(instance, w.Admin, w.A, PeerAction.Deregister));
        var lacked = (await w.ActAssertCommitted(new CreateProject(instance, w.Admin, "pruned", "Pruned"))).Last();
        var before = await w.TakeBackup(instance);
        await w.Elapse(PastTheAge);
        AssertSetup((await w.RunJob(instance, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == lacked.Id), $"{instance} to prune the project");
        await RegistersAgain(w, instance);
        return before;
    }

    /// <summary>The site deregisters its peer, which ends the alert, and registers it again.</summary>
    private static async Task RegisteredAgain(SpecWorld w, SiteRef site)
    {
        await w.ActAssertCommitted(new ConfigurePeer(site, w.Admin, w.B, PeerAction.Deregister));
        (await w.Report(site)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        await w.ActAssertCommitted(new ConfigurePeer(site, w.Admin, w.B, PeerAction.Register));
    }

    private static async Task Exchange(SpecWorld w, SiteRef site, SiteRef peer, bool siteAsks) =>
        (siteAsks ? await w.Handshake(site, peer) : await w.Handshake(peer, site)).AssertExchange(ExchangeResult.Completed);

    internal static async Task AssertPrunedHistory(SpecWorld w, SiteRef site, SiteId peer) =>
        Assert.Equal(peer, Assert.Single((await w.Report(site)).AssertAlertActive(AlertKind.PrunedHistory)).Origin);

    private static async Task<(RestoreStep Step, Refusal? Refusal)> Completed(SpecWorld w, SiteRef instance)
    {
        var report = await w.Act(new CompleteRestore(instance));
        return (report.Step, report.Refusal);
    }
}
