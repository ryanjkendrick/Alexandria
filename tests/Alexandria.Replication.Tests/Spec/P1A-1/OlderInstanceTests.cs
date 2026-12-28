using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.AnswerToTheCallTests;
using static Alexandria.Replication.Tests.Spec.P1A_1.RefusedCompletionTests;
using static Alexandria.Replication.Tests.Spec.P1A_1.StoppedRestoreTests;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// What an instance that a site knows to be an older one of its peer does for a restore, an enabling and a seed (I-6, I-7,
// I-10, K-4; decision 146). A is the site restored. B goes on running beside the instance restored from its backup, which
// is the peer's current one and is called so here; B is the older one.
//
// What decision 146 says of an answer that arrives after another step at the same instance has taken its mark, opened it
// or stopped it is not asked here: only two steps that run beside each other show it, and a test cannot say which instance
// of the peer answers which of them, nor when.
public sealed class OlderInstanceTests
{
    private static readonly TimeSpan TenMinutes = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // ---- C-193 -----------------------------------------------------------------------------------------

    /// <summary>The three histories of the case, by what the peer's current instance and the older one answer.</summary>
    public enum History
    {
        /// <summary>The current one answers a handshake alone, and the older one the pull and the completion.</summary>
        HandshakeThenCompletion,

        /// <summary>The current one answers a completion whose fresh adoption is refused, and the older one the pull and the next completion.</summary>
        RefusedAdoptionThenCompletion,

        /// <summary>The older one answers a completion and the pull, and the current one then a handshake alone.</summary>
        CompletionThenHandshake,
    }

    // Catches: the restore opened whole on the older instance's mark and the current one's report, neither of which says
    // that it holds what the current one wrote; a mark kept from before the site knew who gave it.
    [CaseTheory("C-193", "I-6", "I-5", "I-7", "I-10", Phase = "1A")]
    [InlineData(History.HandshakeThenCompletion, false)]
    [InlineData(History.HandshakeThenCompletion, true)]
    [InlineData(History.RefusedAdoptionThenCompletion, false)]
    [InlineData(History.RefusedAdoptionThenCompletion, true)]
    [InlineData(History.CompletionThenHandshake, false)]
    [InlineData(History.CompletionThenHandshake, true)]
    public async Task C193_a_restore_that_has_all_the_older_instance_holds_and_a_report_of_the_current_one_does_not_open_without_what_that_one_wrote(
        History history, bool acknowledged)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var ofBoth = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "both", "Both hold it"))).Last();
        var (current, written) = await RestoredAndWriting(w);
        await w.Cut(w.A, w.B);
        await w.Cut(w.A, current);
        var a2 = await RestoredAssertAdopted(w, backup, acknowledged);

        switch (history)
        {
            case History.HandshakeThenCompletion:
                await HandshakeAlone(w, a2, current);
                await w.Heal(a2, w.B);
                break;

            case History.RefusedAdoptionThenCompletion:
                await w.Elapse(TimeSpan.FromMinutes(1));
                await InstanceBesideHeardOfBy(w, backup, current);
                await w.Clock(a2, new ClockStep.JumpWallClock(TenMinutes));
                await w.Heal(a2, current);
                var refused = await w.Act(new CompleteRestore(a2));
                Assert.Equal((RestoreStep.Replaying, ReadOnlyReason.ClockJumped), (refused.Step, refused.Refusal?.ReadOnlyReason));
                await w.Clock(a2, new ClockStep.JumpWallClock(-TenMinutes));
                await w.Cut(a2, current);
                await w.Heal(a2, w.B);
                break;

            default:
                await HeardOf(w, a2, w.B);
                Assert.Equal((RestoreStep.Replaying, null), await Completed(w, a2));
                Assert.Equal(ofBoth.Coordinates.Sequence, (await w.Replication(a2)).HighWaterMark[ofBoth.Coordinates.Stream]);
                break;
        }

        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.NotNull(await w.StoredChange(a2, ofBoth));
        if (history == History.CompletionThenHandshake)
        {
            await HandshakeAlone(w, a2, current);
            Assert.Empty((await w.Replication(a2)).HighWaterMark);
        }

        await CompleteAssertNotOpened(w, a2, written, acknowledged);

        if (!acknowledged && history != History.RefusedAdoptionThenCompletion)
        {
            await OpensOnceTheCurrentInstanceHasServedIt(w, a2, current, written);
        }
    }

    // A holds no row of B's site when it is backed up, so it cannot tell which instance is the older one until the older one
    // brings the row; the handshake of the current one before that is kept.
    // Catches: the mark left standing by the transaction that merges what was kept; a mark judged only when it is given.
    [CaseTheory("C-193", "I-6", "K-1", "I-5", "I-10", Phase = "1A")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C193_a_mark_that_the_older_instance_gave_is_pending_again_once_the_row_that_shows_it_is_applied(bool acknowledged)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var ofB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "both", "Both hold it"));
        var (current, written) = await RestoredAndWriting(w);
        await w.Cut(w.A, w.B);
        await w.Cut(w.A, current);
        var a2 = await RestoredAssertAdopted(w, backup, acknowledged);
        await HeardOf(w, a2, w.B);
        Assert.Equal((RestoreStep.Replaying, null), await Completed(w, a2));
        await HandshakeAlone(w, a2, current);
        AssertSetup((await w.Replication(a2)).Incarnations.All(i => i.Site != ofB), "A to hold no row of B's site yet");
        Assert.NotEmpty((await w.Replication(a2)).HighWaterMark);

        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);

        AssertSetup((await w.Replication(a2)).Incarnations.Any(i => i.Site == ofB), "the older instance to bring the row");
        Assert.Empty((await w.Replication(a2)).HighWaterMark);
        await HandshakeAlone(w, a2, current);
        await CompleteAssertNotOpened(w, a2, written, acknowledged);
    }

    // Catches: the mark taken in the adoption, where a completion would take none.
    [CaseTheory("C-193", "I-6", "I-7", "I-10", Phase = "1A")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C193_the_older_instance_gives_no_mark_to_a_load_whose_rows_know_the_current_one(bool acknowledged)
    {
        await using var w = await SpecWorld.TwoSites();
        var (backup, current) = await BackedUpKnowingTheCurrentInstance(w);
        var written = (await w.ActAssertCommitted(new CreateProject(current, w.Admin, "since", "Since the backup"))).Last();

        var a2 = await RestoredAssertAdopted(w, backup, acknowledged);

        Assert.Empty((await w.Replication(a2)).HighWaterMark);
        await HandshakeAlone(w, a2, current);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        await CompleteAssertNotOpened(w, a2, written, acknowledged);
    }

    // Catches: a site that serves its users put into maintenance by an answer that cannot open it; the counter stored, or
    // anything of the answer taken in.
    [CaseFact("C-193", "I-6", "I-5", "I-10", Phase = "1A")]
    public async Task C193_an_isolated_restore_stays_as_it_is_at_an_enabling_that_the_older_instance_alone_answers()
    {
        await using var w = await SpecWorld.TwoSites();
        var (backup, _) = await BackedUpKnowingTheCurrentInstance(w);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "older", "Of the older instance"));
        var a2 = await IsolatedAssertOpen(w, backup);

        await EnableAssertAnsweredByAnOlderInstanceAlone(w, a2);

        await AssertWritesAgain(w, a2);
    }

    // The third history, with the backup restored isolated: neither it nor the older instance knows of the current one, so the
    // older one's answer is one to the enabling. In the second row it names a later incarnation of A, and the mark is taken in
    // the fresh adoption.
    // Catches: the mark of an enabling left out of what is pending again, so that the restore opens whole on the older
    // instance's mark and the current one's report, without what that one wrote.
    [CaseTheory("C-193", "I-6", "I-5", "I-7", Phase = "1A")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C193_a_mark_that_an_enabling_took_from_the_older_instance_is_pending_again_once_the_current_one_is_known(bool adoptsAfresh)
    {
        await using var w = await SpecWorld.TwoSites();
        var (a2, current, written) = await MarkOfTheOlderPendingAgain(w, new Load(Rejoins: false, Acknowledged: false), adoptsAfresh);

        await CompleteAssertNotOpened(w, a2, written, acknowledged: false);
        await OpensOnceTheCurrentInstanceHasServedIt(w, a2, current, written);
    }

    // As that history, with the older instance answering the call of a load that rejoins. The peer is out of reach at the
    // completion, whether nobody answers it or the older instance alone, and the operator has acknowledged that. It is what the
    // tests of a load that does not rejoin are to be read against.
    // Catches: a completion that asked taken for one that asked nobody, because the mark is pending by its end.
    [CaseTheory("C-193", "I-6", "I-5", "I-7", Phase = "1A")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C193_a_load_that_rejoins_with_the_acknowledgement_opens_degraded_once_the_mark_the_older_instance_gave_it_is_pending(bool olderAnswers)
    {
        await using var w = await SpecWorld.TwoSites();
        var (a2, _, written) = await MarkOfTheOlderPendingAgain(w, new Load(Rejoins: true, Acknowledged: true));
        if (olderAnswers)
        {
            await HeardOf(w, a2, w.B);
        }

        await CompleteAssertNotOpened(w, a2, written, acknowledged: true);
    }

    // ---- The acknowledgement of a load -----------------------------------------------------------------

    // The acknowledgement is given with a load that opens isolated, and the site is enabled later. Then nobody answers the
    // completion, or the older instance alone does; a load that rejoins opens degraded there, as the test above has it.
    // Catches: the acknowledgement kept from the load and read once an enabling has made the restore one that rejoins: the
    // site opens to its users, on a word given before it was enabled, without what the current instance holds.
    [SubjectTheory(Subjects.AcknowledgementOfALoad, "I-6", "148")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task An_acknowledgement_given_with_an_isolated_load_opens_nothing_once_the_site_is_enabled(bool olderAnswers, bool adoptsAfresh)
    {
        await using var w = await SpecWorld.TwoSites();
        var (a2, current, written) = await MarkOfTheOlderPendingAgain(w, new Load(Rejoins: false, Acknowledged: true), adoptsAfresh);
        if (olderAnswers)
        {
            await HeardOf(w, a2, w.B);
        }

        await CompleteAssertNotOpened(w, a2, written, acknowledged: false);
        await OpensOnceTheCurrentInstanceHasServedIt(w, a2, current, written);
    }

    // As the test above, at a mark that stands and is reached. A's backup holds no row of B's site. The current instance gives the
    // mark, and is not heard again; the older one, which holds all that the mark asks for by way of the lost A, serves it, and the
    // row of B's site with it, so that the site knows from then on which is which; it answers once more after that. A completion
    // finds the mark standing and asks nobody. The current instance has not reported since the row arrived (I-10), so the peer is
    // out of reach: a load that rejoins opens degraded there, and one that does not waits.
    // Catches: the acknowledgement of an isolated load left out at a mark that is pending, and counted at one that stands.
    [SubjectTheory(Subjects.AcknowledgementOfALoad, "I-6", "I-10", "148")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_acknowledgement_given_with_an_isolated_load_opens_nothing_at_a_mark_that_stands_and_is_reached_either(bool rejoins)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var ofB = (await w.Replication(w.B)).Site;
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        var backup = await w.TakeBackup(w.A);
        var (current, written) = await RestoredAndWriting(w);
        (await w.Pull(w.A, current)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        AssertSetup(await w.StoredChange(w.B, written) is not null, "the older instance to hold what the current one wrote");
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = rejoins, StopBeforeReplay = rejoins, OpenDegradedIfUnreachable = true });
        var a2 = restored.Instance;
        AssertSetup(restored.Step == (rejoins ? RestoreStep.Adopted : RestoreStep.OpenIsolated), $"the restore to adopt, and to open isolated without rejoin ({restored.Step})");
        if (!rejoins)
        {
            Assert.Null((await w.Act(new EnableReplication(a2) { StopBeforeReplay = true })).Refusal);
        }

        var mark = (await w.Replication(a2)).HighWaterMark;
        Assert.Equal(written.Coordinates.Sequence, mark[written.Coordinates.Stream]);
        AssertSetup((await w.Replication(a2)).Incarnations.All(i => i.Site != ofB), "A to hold no row of B's site yet");
        await w.Cut(a2, current);
        await w.Heal(a2, w.B);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        await HeardOf(w, a2, w.B);
        var pulled = await w.Replication(a2);
        AssertSetup(pulled.Incarnations.Any(i => i.Site == ofB), "the older instance to bring the row");
        Assert.Equal(mark, pulled.HighWaterMark);
        AssertSetup(mark.All(m => m.Value.Value == 0 || pulled.CursorOf(m.Key)?.Received >= m.Value), "the restore to have received everything up to its mark");

        Assert.Equal((rejoins ? RestoreStep.OpenDegraded : RestoreStep.Replaying, null), await Completed(w, a2));

        var after = await w.Replication(a2);
        Assert.Equal(rejoins ? SiteMode.OpenDegraded : SiteMode.Maintenance, after.Mode);
        Assert.Equal(mark, after.HighWaterMark);
        if (!rejoins)
        {
            await HandshakeAlone(w, a2, current);
            Assert.Equal((RestoreStep.Open, null), await Completed(w, a2));
        }
    }

    // B, which has one instance here, answers the load or the enabling, gives the mark, and is out of reach before anything is
    // pulled. I-6: "Where the current one has reported as I-10 asks and the mark stands, the restore opens at its mark or waits
    // for that one, also with the acknowledgement". A restore that holds no row of B's site counts no such report, "there the last
    // answer decides", and that was no older instance's.
    // Catches: a peer out of reach at the completion taken for one that never answered.
    [SubjectTheory(Subjects.AcknowledgementOfALoadHeld, "I-6", "I-10", "148")]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task A_restore_waits_for_the_instance_that_gave_its_mark_though_the_operator_has_acknowledged_that_it_is_out_of_reach(bool rejoins, bool holdsItsRow)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = holdsItsRow });
        var ofB = (await w.Replication(w.B)).Site;
        if (holdsItsRow)
        {
            await w.Settle();
        }

        var backup = await w.TakeBackup(w.A);
        var since = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "since", "Since the backup"))).Last();
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = rejoins, StopBeforeReplay = rejoins, OpenDegradedIfUnreachable = true });
        var a2 = restored.Instance;
        if (!rejoins)
        {
            AssertSetup(restored.Step == RestoreStep.OpenIsolated, $"the restore to open isolated ({restored.Step})");
            Assert.Null((await w.Act(new EnableReplication(a2) { StopBeforeReplay = true })).Refusal);
        }

        var mark = (await w.Replication(a2)).HighWaterMark;
        Assert.Equal(since.Coordinates.Sequence, mark[since.Coordinates.Stream]);
        AssertSetup((await w.Replication(a2)).Incarnations.Any(i => i.Site == ofB) == holdsItsRow, "the restore to hold B's row as asked");
        await w.Cut(a2, w.B);

        Assert.Equal((RestoreStep.Replaying, null), await Completed(w, a2));

        var after = await w.Replication(a2);
        Assert.Equal(SiteMode.Maintenance, after.Mode);
        Assert.Equal(mark, after.HighWaterMark);
        await w.Heal(a2, w.B);
        if (!holdsItsRow)
        {
            await w.Pull(a2, w.B); // I-10: it opens only after one exchange more once the row has arrived.
        }

        await w.CompleteAssertOpen(a2, w.B);
    }

    // ---- The mark, beyond the case ---------------------------------------------------------------------

    // The restore adopts, out of reach of everybody, before B is restored. The lost A, which still runs, then hears of B's
    // new instance and tells B of it, so B's own answer names the current instance, of which the restore knows nothing.
    // Catches: the instance that answers judged by what the site knew before it asked.
    [SubjectFact(Subjects.MarkOfAnOlderInstance, "I-6", "I-5", "146")]
    public async Task An_instance_whose_own_answer_shows_that_it_is_the_older_one_gives_a_completion_no_mark()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Adopted, $"the restore to adopt and stop ({restored.Step})");
        var a2 = restored.Instance;
        await w.Heal(w.A, w.B);
        var instance = await RestoredBesideAssertOpen(w, w.B);
        var current = (await w.Replication(instance)).CurrentIncarnation;
        await HandshakeAlone(w, w.A, instance);
        await TellsItThatItIsRetired(w, w.B);
        await w.Heal(a2, w.B);
        AssertSetup((await w.Replication(a2)).IncarnationOf(current) is null, "the restore to know nothing of the current instance");

        Assert.Equal((RestoreStep.Replaying, null), await Completed(w, a2));

        var after = await w.Replication(a2);
        Assert.Empty(after.HighWaterMark);
        Assert.True(after.IncarnationOf(current)?.IsCurrent, "I-5: a completion merges what the answer says of the peer's incarnations.");
    }

    // A knows the current instance. B deregisters A, refuses the restore's pull, and registers A again; then it hears of an
    // instance of A's that is later than the restore.
    // Catches: the answer of an older instance dropped as a whole at a completion, as at an enabling; the mark taken in
    // the fresh adoption that the answer leads to.
    [SubjectFact(Subjects.MarkOfAnOlderInstance, "I-6", "K-4", "146")]
    public async Task The_older_instances_answer_to_a_completion_gives_no_mark_and_does_all_else_that_an_answer_does()
    {
        await using var w = await SpecWorld.TwoSites();
        var (backup, _) = await BackedUpKnowingTheCurrentInstance(w);
        await w.Cut(w.A, w.B);
        var a2 = await RestoredAssertAdopted(w, backup, acknowledged: false);
        var first = (await w.Replication(a2)).CurrentIncarnation;
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.Heal(a2, w.B);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.RefusedDeregistered);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        await w.Cut(a2, w.B);
        await w.Elapse(TimeSpan.FromMinutes(1));
        await InstanceBesideHeardOfBy(w, backup, w.B);
        await w.Heal(a2, w.B);
        Assert.Equal((true, true), await HeldOfTheLastAnswer(w, a2, w.B));

        Assert.Equal((RestoreStep.Replaying, null), await Completed(w, a2));

        var after = await w.Replication(a2);
        Assert.NotEqual(first, after.CurrentIncarnation);
        Assert.Empty(after.HighWaterMark);
        Assert.Equal((true, false), await HeldOfTheLastAnswer(w, a2, w.B));
    }

    // The restore has all that the older instance's mark asks for, and the mark says nothing of the stream that the current
    // one writes. That one has pruned what it wrote, which the lost A had acknowledged. Its handshake shows both that the mark
    // is an older instance's and what it has pruned: what it says of incarnations is merged first, so the mark is pending when
    // the restore asks what it needs, and it then needs any stream.
    // Catches: the check made on the mark as it was given; a restore left to replay for good for what nobody can serve it.
    [SubjectFact(Subjects.MarkOfAnOlderInstance, "I-7", "I-6", "I-5", "146")]
    public async Task The_handshake_that_makes_the_mark_pending_again_stops_the_restore_for_what_the_current_instance_has_pruned_of_its_own_stream()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var ofBoth = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "both", "Both hold it"))).Last();
        var (current, written) = await RestoredAndPruned(w);
        var a2 = await RestoredAssertAdopted(w, backup, acknowledged: false);
        await HeardOf(w, a2, w.B);
        Assert.Equal((RestoreStep.Replaying, null), await Completed(w, a2));
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        var replayed = await w.Replication(a2);
        Assert.Equal(ofBoth.Coordinates.Sequence, replayed.HighWaterMark[ofBoth.Coordinates.Stream]);
        AssertSetup(
            replayed.HighWaterMark.All(m => m.Value.Value == 0 || replayed.CursorOf(m.Key)?.Received >= m.Value), "the restore to have received everything up to its mark");
        AssertSetup(!replayed.HighWaterMark.ContainsKey(written.Coordinates.Stream), "the mark to say nothing of the current instance's stream");

        await HandshakeAlone(w, a2, current);

        var stopped = await w.Replication(a2);
        Assert.Equal((RestoreStep.PrunedHistory, SiteMode.Maintenance), (stopped.RestoreStep, stopped.Mode));
        Assert.Empty(stopped.HighWaterMark);
        (await w.Report(a2)).AssertAlertActive(AlertKind.PrunedHistory);
        Assert.Equal((RestoreStep.PrunedHistory, null), await Completed(w, a2));
    }

    /// <summary>How the seed stands to the instance that exported it, and what the peer's current one can serve.</summary>
    public enum SeedOfAnOlderInstance
    {
        /// <summary>The site learns by the current instance's handshake that its exporter is the older one.</summary>
        LearnedLater,

        /// <summary>The exporter knows that it is retired, and says so in its answer to the load's call.</summary>
        KnownAtTheLoad,

        /// <summary>As <see cref="LearnedLater"/>, and the current instance has pruned what it wrote.</summary>
        LearnedLaterWithHistoryPruned,
    }

    // The exporter wrote a project after the seed, so the mark is above what the seed holds. The current instance has written
    // since, and is in reach of the completion: a mark that were pending would be taken from it, and would keep the seed closed.
    // Catches: the rule of a restore read as one of a seed: the mark shown no more, asked for again at the completion, or
    // taken as pending where the check asks what the replay needs, which stops the seed for a stream its mark says nothing of.
    [SubjectTheory(Subjects.MarkOfAnOlderInstance, "I-6", "I-7", "146")]
    [InlineData(SeedOfAnOlderInstance.LearnedLater)]
    [InlineData(SeedOfAnOlderInstance.KnownAtTheLoad)]
    [InlineData(SeedOfAnOlderInstance.LearnedLaterWithHistoryPruned)]
    public async Task A_seed_keeps_the_mark_of_the_older_instance_that_exported_it_and_opens_on_it(SeedOfAnOlderInstance history)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var seed = await w.ExportSeed(w.B);
        var ofBoth = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "both", "Both hold it"))).Last();
        var (current, written) = history == SeedOfAnOlderInstance.LearnedLaterWithHistoryPruned ? await RestoredAndPruned(w) : await RestoredAndWriting(w);
        if (history == SeedOfAnOlderInstance.KnownAtTheLoad)
        {
            await HandshakeAlone(w, w.A, current);
            await TellsItThatItIsRetired(w, w.B);
        }

        await w.Cut(w.A, current);
        await w.Heal(w.A, w.B);
        var seeded = await w.SeedFrom(seed, w.A, stop: true);
        var a2 = seeded.Instance;
        AssertSetup(seeded.Step == RestoreStep.Adopted, $"the seed to stop before its replay ({seeded.Step})");
        var ofTheCurrent = (await w.Replication(current)).CurrentIncarnation;
        AssertSetup(
            (await w.Replication(a2)).IncarnationOf(ofTheCurrent) is { IsCurrent: true } == (history == SeedOfAnOlderInstance.KnownAtTheLoad),
            "the seeded site to know of the current instance only where the exporter told it");
        var mark = (await w.Replication(a2)).HighWaterMark;
        Assert.Equal(ofBoth.Coordinates.Sequence, mark[ofBoth.Coordinates.Stream]);
        Assert.DoesNotContain(mark, m => m.Key == written.Coordinates.Stream && m.Value.Value > 0);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);

        await HeardOf(w, a2, current);

        var after = await w.Replication(a2);
        Assert.True(after.IncarnationOf(ofTheCurrent)?.IsCurrent);
        Assert.NotEqual(RestoreStep.PrunedHistory, after.RestoreStep);
        Assert.Equal(mark, after.HighWaterMark);
        Assert.Equal((RestoreStep.Open, null), await Completed(w, a2));
        Assert.Null(await w.StoredChange(a2, written));
        Assert.Equal((SiteMode.Open, mark), ((await w.Replication(a2)).Mode, (await w.Replication(a2)).HighWaterMark));
    }

    // ---- An enabling -----------------------------------------------------------------------------------

    // Catches: an enabling that the older instance's word lets go ahead; one that stays refused once the current instance
    // is there.
    [SubjectFact(Subjects.EnablingByAnOlderInstance, "I-6", "I-5", "146")]
    public async Task An_enabling_whose_answer_shows_that_it_is_an_older_instances_does_nothing_and_the_current_one_enables_the_site()
    {
        await using var w = await SpecWorld.TwoSites();
        var (backup, current) = await BackedUpBeforeTheOlderInstanceLearnedOfTheCurrentOne(w);
        var a2 = await IsolatedAssertOpen(w, backup);
        await w.Heal(a2, w.B);

        await EnableAssertAnsweredByAnOlderInstanceAlone(w, a2);

        Assert.Null((await w.Replication(a2)).IncarnationOf(current));
        await w.Cut(a2, w.B);
        await w.Heal(a2, new SiteRef(w.B.Name, 2));
        Assert.Null((await w.Act(new EnableReplication(a2))).Refusal);
        await w.CompleteAssertOpen(a2, new SiteRef(w.B.Name, 2));
    }

    // Catches: the alert of the refusal ended by an instance that says nothing of whether the current one takes the site
    // back.
    [SubjectFact(Subjects.EnablingByAnOlderInstance, "K-4", "I-6", "146")]
    public async Task An_enabling_that_the_older_instance_alone_answers_leaves_the_alert_and_the_fence_of_the_current_ones_refusal()
    {
        await using var w = await SpecWorld.TwoSites();
        var backup = await BackedUpRefusedByTheCurrentInstance(w);
        await w.Cut(w.A, w.B);
        var a2 = await IsolatedAssertOpen(w, backup);
        await w.Heal(a2, w.B);
        (await w.Report(a2)).AssertAlertActive(AlertKind.DeregisteredByPeer);

        await EnableAssertAnsweredByAnOlderInstanceAlone(w, a2);

        (await w.Report(a2)).AssertAlertActive(AlertKind.DeregisteredByPeer);
        await AssertFenced(w, a2);
    }

    // A has pulled from both instances of B and never registered B.
    // Catches: the peer registered at the answer to the call, whoever gave it.
    [SubjectFact(Subjects.EnablingByAnOlderInstance, "K-4", "I-6", "146")]
    public async Task An_enabling_that_the_older_instance_alone_answers_registers_no_peer()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var ofB = (await w.Replication(w.B)).Site;
        await w.Pull(w.A, w.B);
        var ofTheOlder = await w.TakeBackup(w.B);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(ofTheOlder) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"the restored B to open degraded ({restored.Step})");
        await HandshakeAlone(w, w.A, restored.Instance);
        var known = await w.Replication(w.A);
        AssertSetup(
            known.PeerOf(ofB) is null && known.IncarnationOf((await w.Replication(restored.Instance)).CurrentIncarnation)?.IsCurrent == true,
            "A to know the current instance and to have registered nobody");
        var a2 = await IsolatedAssertOpen(w, await w.TakeBackup(w.A));
        await w.Heal(a2, w.B);

        await EnableAssertAnsweredByAnOlderInstanceAlone(w, a2);

        Assert.Null((await w.Replication(a2)).PeerOf(ofB));
    }

    // The isolated A is enabled by the current instance, writes, and is put back to what it was before it was enabled. B,
    // which has received what it wrote, answers its next enabling.
    // Catches: the exception left out: an instance that has gone back goes on serving its users, though its peer has shown it.
    [SubjectFact(Subjects.OlderInstanceHeld, "I-6", "I-10", "146")]
    public async Task An_enabling_that_the_older_instance_shows_that_the_site_has_gone_back_stops_the_site()
    {
        await using var w = await SpecWorld.TwoSites();
        var (backup, current) = await BackedUpKnowingTheCurrentInstance(w);
        var a2 = await IsolatedAssertOpen(w, backup);
        var isolated = await w.TakeBackup(a2);
        await w.Cut(a2, w.B);
        await w.Heal(a2, current);
        AssertSetup((await w.Act(new EnableReplication(a2))).Refusal is null, "the current instance to enable the site");
        await w.CompleteAssertOpen(a2, current);
        await w.ActAssertCommitted(new CreateProject(a2, w.Admin, "since", "Since it was enabled"));
        await w.Heal(a2, w.B);
        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Completed);
        await w.Cut(a2, current);
        await w.PutBack(isolated);
        AssertSetup((await w.Replication(a2)).Mode == SiteMode.OpenIsolated, "the site to be open isolated again");

        Assert.Equal(RestoreStep.GoneBack, (await w.Act(new EnableReplication(a2))).Step);

        Assert.Equal(SiteMode.GoneBack, (await w.Replication(a2)).Mode);
        (await w.Report(a2)).AssertAlertActive(AlertKind.GoneBack);
    }

    // ---- What an older instance has pruned -------------------------------------------------------------

    /// <summary>What the older instance answers that has pruned its own project.</summary>
    public enum Asked
    {
        ByTheLoad,
        ByACompletion,
        ByAPull,
        ByAnEnabling,
    }

    // The project is of the stream that the older instance writes under itself, which the restore does ask it for. A's
    // backup lacks it; the current instance has it from the lost A and still serves it.
    // Catches: a restore stopped for good, and to be seeded, by what an instance has pruned that is not the peer's any
    // more.
    [SubjectTheory(Subjects.PrunedByAnOlderInstance, "I-7", "I-6", "146")]
    [InlineData(Asked.ByTheLoad)]
    [InlineData(Asked.ByACompletion)]
    [InlineData(Asked.ByAPull)]
    [InlineData(Asked.ByAnEnabling)]
    public async Task What_the_older_instance_has_pruned_of_its_own_stream_stops_no_restore(Asked asked)
    {
        await using var w = await SpecWorld.TwoSites();
        var (backup, current) = await BackedUpKnowingTheCurrentInstance(w);
        var pruned = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "pruned", "Pruned by the older instance"))).Last();
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await w.Heal(w.A, current);
        (await w.Pull(current, w.A)).AssertExchange(ExchangeResult.Completed);
        AssertSetup(await w.StoredChange(current, pruned) is not null, "the current instance to hold the project");
        await w.Cut(w.A, current);
        await w.Elapse(PastTheAge);
        var beforePruning = await w.TakeBackup(w.B);
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == pruned.Id), "the older instance to prune the project");
        var afterPruning = await w.TakeBackup(w.B);
        if (asked is Asked.ByACompletion or Asked.ByAPull)
        {
            await w.Cut(w.A, w.B);
        }

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = asked != Asked.ByAnEnabling });
        var a2 = restored.Instance;
        if (asked == Asked.ByACompletion)
        {
            // It is the one that the completion asks, and has pruned only by then.
            await w.PutBack(beforePruning);
            await HeardOf(w, a2, w.B);
            await w.PutBack(afterPruning);
        }

        await w.Heal(a2, w.B);
        switch (asked)
        {
            case Asked.ByTheLoad:
                Assert.Equal((RestoreStep.Replaying, null), (restored.Step, restored.Refusal));
                Assert.NotNull(restored.Incarnation);
                break;
            case Asked.ByACompletion:
                Assert.Equal((RestoreStep.Replaying, null), await Completed(w, a2));
                break;
            case Asked.ByAPull:
                (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
                break;
            default:
                await EnableAssertAnsweredByAnOlderInstanceAlone(w, a2);
                break;
        }

        Assert.NotEqual(RestoreStep.PrunedHistory, (await w.Replication(a2)).RestoreStep);
        await w.Cut(a2, w.B);
        await w.Heal(a2, current);
        if (asked == Asked.ByAnEnabling)
        {
            Assert.Null((await w.Act(new EnableReplication(a2))).Refusal);
        }

        await OpensOnceTheCurrentInstanceHasServedIt(w, a2, current, pruned);
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.PrunedHistory);
    }

    // The exporter has pruned a project that it wrote after the seed, and knows that it is retired, so its answer to the load's
    // call says both. The current instance still serves it. I-7 stops the seed all the same: "the site has written nothing since
    // that would be lost, and another seed is the remedy", where a restore is spared for what its site had not yet sent.
    // Catches: the exemption of a restore read as one of a seed too.
    [SubjectFact(Subjects.PrunedByAnOlderInstance, "I-7", "I-6", "146")]
    public async Task What_the_older_instance_has_pruned_of_its_own_stream_stops_the_seed_that_it_exported()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var seed = await w.ExportSeed(w.B);
        var pruned = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "pruned", "Pruned by the older instance"))).Last();
        await w.Settle();
        var current = await RestoredBesideAssertOpen(w, w.B);
        await w.Elapse(PastTheAge);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == pruned.Id), "the older instance to prune the project");
        await HandshakeAlone(w, w.A, current);
        await TellsItThatItIsRetired(w, w.B);

        var seeded = await w.SeedFrom(seed, w.A);

        Assert.Equal(RestoreStep.PrunedHistory, seeded.Step);
        Assert.Equal(RestoreStep.PrunedHistory, (await w.Replication(seeded.Instance)).RestoreStep);
        (await w.Report(seeded.Instance)).AssertAlertActive(AlertKind.PrunedHistory);
    }

    // ---- What stays as it was --------------------------------------------------------------------------

    // B knows that it is retired when it exports the seed, so the seed's own rows say which instance is the older one.
    // Catches: the rule of a restore read as one of a seed too.
    [SubjectFact(Subjects.OlderInstanceHeld, "I-6", "146")]
    public async Task A_seed_takes_its_mark_from_the_older_instance_that_exported_it_and_keeps_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, current) = await BackedUpBeforeTheOlderInstanceLearnedOfTheCurrentOne(w);
        var instance = new SiteRef(w.B.Name, 2);
        await w.Heal(w.A, w.B);

        var seeded = await w.SeedFrom(w.B, w.A, stop: true);

        AssertSetup(seeded.Step == RestoreStep.Adopted, $"the seed to stop before its replay ({seeded.Step})");
        AssertSetup((await w.Replication(seeded.Instance)).IncarnationOf(current)?.IsCurrent == true, "the seeded site to know the current instance");
        Assert.NotEmpty((await w.Replication(seeded.Instance)).HighWaterMark);
        await HandshakeAlone(w, seeded.Instance, instance);
        Assert.NotEmpty((await w.Replication(seeded.Instance)).HighWaterMark);
    }

    // Catches: an open site put back into its replay, or shown as waiting, because it learns who had answered it.
    [SubjectFact(Subjects.OlderInstanceHeld, "I-6", "K-2", "146")]
    public async Task A_restore_that_has_opened_stays_open_when_it_learns_that_an_older_instance_gave_its_mark()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "both", "Both hold it"));
        var (current, _) = await RestoredAndWriting(w);
        await w.Cut(w.A, current);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, $"the restore to open on the older instance's word ({restored.Step})");
        var mark = (await w.Replication(restored.Instance)).HighWaterMark;

        await HandshakeAlone(w, restored.Instance, current);

        var after = await w.Replication(restored.Instance);
        Assert.Equal((SiteMode.Open, null), (after.Mode, after.ReadOnly));
        Assert.Equal(mark, after.HighWaterMark);
        Assert.Equal((RestoreStep.Open, null), await Completed(w, restored.Instance));
        await AssertWritesAgain(w, restored.Instance);
    }

    // ---- The setup -------------------------------------------------------------------------------------

    /// <summary>How A's backup is loaded: with rejoin, or isolated and enabled later; and whether the operator acknowledged a degraded opening.</summary>
    private sealed record Load(bool Rejoins, bool Acknowledged);

    /// <summary>
    /// The older instance gives the restore its mark, at the load that rejoins or at the enabling, and the restore pulls all that
    /// it holds. The current one, which has written since, then answers a handshake alone, and the mark is pending again.
    /// The older one stays in reach, and is not the one that the next completion asks.
    /// </summary>
    private static async Task<(SiteRef Instance, SiteRef Current, ChangeRef Written)> MarkOfTheOlderPendingAgain(SpecWorld w, Load load, bool adoptsAfresh = false)
    {
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var ofBoth = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "both", "Both hold it"))).Last();
        var (current, written) = await RestoredAndWriting(w);
        await w.Cut(w.A, current);
        if (!load.Rejoins)
        {
            await w.Cut(w.A, w.B);
        }

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = load.Rejoins, StopBeforeReplay = load.Rejoins, OpenDegradedIfUnreachable = load.Acknowledged });
        var a2 = restored.Instance;
        AssertSetup(restored.Step == (load.Rejoins ? RestoreStep.Adopted : RestoreStep.OpenIsolated), $"the restore to adopt, and to open isolated without rejoin ({restored.Step})");
        if (!load.Rejoins)
        {
            var first = (await w.Replication(a2)).CurrentIncarnation;
            if (adoptsAfresh)
            {
                await w.Elapse(TimeSpan.FromMinutes(1));
                await InstanceBesideHeardOfBy(w, backup, w.B);
            }

            await w.Heal(a2, w.B);
            Assert.Null((await w.Act(new EnableReplication(a2) { StopBeforeReplay = true })).Refusal);
            Assert.Equal(adoptsAfresh, (await w.Replication(a2)).CurrentIncarnation != first);
        }

        Assert.Equal(ofBoth.Coordinates.Sequence, (await w.Replication(a2)).HighWaterMark[ofBoth.Coordinates.Stream]);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.NotNull(await w.StoredChange(a2, ofBoth));

        await HandshakeAlone(w, a2, current);

        Assert.Empty((await w.Replication(a2)).HighWaterMark);
        return (a2, current, written);
    }

    /// <summary>B restored beside itself, with A in reach, and what the restored instance then wrote.</summary>
    private static async Task<(SiteRef Current, ChangeRef Written)> RestoredAndWriting(SpecWorld w)
    {
        var current = await RestoredBesideAssertOpen(w, w.B);
        return (current, (await w.ActAssertCommitted(new CreateProject(current, w.Admin, "since", "Since the backup"))).Last());
    }

    /// <summary>
    /// As <see cref="RestoredAndWriting"/>. A, which goes on running, has acknowledged what the restored instance wrote, which has
    /// then pruned it. B hears nothing of that one. A reaches neither of them from then on.
    /// </summary>
    private static async Task<(SiteRef Current, ChangeRef Written)> RestoredAndPruned(SpecWorld w)
    {
        var (current, written) = await RestoredAndWriting(w);
        await w.Cut(w.A, w.B);
        for (var i = 0; i < 2; i++)
        {
            (await w.Pull(w.A, current)).AssertExchange(ExchangeResult.Completed);
        }

        await w.Elapse(PastTheAge);
        AssertSetup((await w.RunJob(current, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == written.Id), "the current instance to prune what it wrote");
        await w.Cut(w.A, current);
        return (current, written);
    }

    /// <summary>A backup of A that knows the current instance of B, which is out of reach of A from then on. The older one is in reach.</summary>
    private static async Task<(BackupRef Backup, SiteRef Current)> BackedUpKnowingTheCurrentInstance(SpecWorld w)
    {
        await w.Settle();
        var current = await RestoredBesideAssertOpen(w, w.B);
        await HandshakeAlone(w, w.A, current);
        AssertSetup((await w.Replication(w.A)).IncarnationOf((await w.Replication(current)).CurrentIncarnation)?.IsCurrent == true, "A to know the current instance");
        return (await w.TakeBackup(w.A), current);
    }

    /// <summary>
    /// A backup of A from before it heard of the current instance of B; A has since told B of that one, so B knows that it is
    /// retired. A reaches neither. Gives the current incarnation, whose instance is the second of B's.
    /// </summary>
    private static async Task<(BackupRef Backup, IncarnationId Current)> BackedUpBeforeTheOlderInstanceLearnedOfTheCurrentOne(SpecWorld w)
    {
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "both", "Both hold it"));
        var (current, _) = await RestoredAndWriting(w);
        AssertSetup(current == new SiteRef(w.B.Name, 2), $"the restored B to be its second instance ({current})");
        await HandshakeAlone(w, w.A, current);
        await TellsItThatItIsRetired(w, w.B);
        await w.Cut(w.A, w.B);
        return (backup, (await w.Replication(current)).CurrentIncarnation);
    }

    /// <summary>A backup of A that holds the current instance's refusal as deregistered. The older one, in reach, has A registered still.</summary>
    private static async Task<BackupRef> BackedUpRefusedByTheCurrentInstance(SpecWorld w)
    {
        await w.Settle();
        var current = await RestoredBesideAssertOpen(w, w.B);
        (await w.Pull(w.A, current)).AssertExchange(ExchangeResult.Completed);
        await w.ActAssertCommitted(new ConfigurePeer(current, w.Admin, w.A, PeerAction.Deregister));
        (await w.Pull(w.A, current)).AssertExchange(ExchangeResult.RefusedDeregistered);
        await w.Cut(w.A, current);
        return await w.TakeBackup(w.A);
    }

    /// <summary>A restored with rejoin and stopped before its replay, whether or not anybody answered its call.</summary>
    private static async Task<SiteRef> RestoredAssertAdopted(SpecWorld w, BackupRef backup, bool acknowledged)
    {
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, OpenDegradedIfUnreachable = acknowledged });
        AssertSetup(restored.Step == RestoreStep.Adopted && restored.Incarnation is not null, $"the restore to adopt and stop ({restored.Step})");
        return restored.Instance;
    }

    /// <summary>The instance of B hears from A, which knows the current one, that it is retired.</summary>
    private static async Task TellsItThatItIsRetired(SpecWorld w, SiteRef older)
    {
        await w.Handshake(older, w.A);
        AssertSetup((await w.Replication(older)).ReadOnly == ReadOnlyReason.IncarnationRetired, "B to know that it is retired");
    }

    /// <summary>The peer is in reach from now on, and is the one that the next completion asks, which is the one that answered a pull last.</summary>
    private static async Task HeardOf(SpecWorld w, SiteRef instance, SiteRef peer)
    {
        await w.Heal(instance, peer);
        (await w.Handshake(instance, peer)).AssertExchange(ExchangeResult.Completed);
    }

    /// <summary>The peer comes in reach for one handshake and is out of reach again.</summary>
    private static async Task HandshakeAlone(SpecWorld w, SiteRef instance, SiteRef peer)
    {
        await w.Heal(instance, peer);
        (await w.Handshake(instance, peer)).AssertExchange(ExchangeResult.Completed);
        await w.Cut(instance, peer);
    }

    private static async Task<(RestoreStep Step, Refusal? Refusal)> Completed(SpecWorld w, SiteRef instance)
    {
        var report = await w.Act(new CompleteRestore(instance));
        return (report.Step, report.Refusal);
    }

    /// <summary>The next completion takes no mark and opens the restore at most degraded, which goes on lacking what the current instance wrote.</summary>
    private static async Task CompleteAssertNotOpened(SpecWorld w, SiteRef instance, ChangeRef written, bool acknowledged)
    {
        Assert.Equal((acknowledged ? RestoreStep.OpenDegraded : RestoreStep.Replaying, null), await Completed(w, instance));

        var after = await w.Replication(instance);
        Assert.Equal(acknowledged ? SiteMode.OpenDegraded : SiteMode.Maintenance, after.Mode);
        Assert.Empty(after.HighWaterMark);
        Assert.Null(await w.StoredChange(instance, written));
    }

    /// <summary>The current instance alone is in reach; it serves the change, and answers the completion that opens the restore.</summary>
    private static async Task OpensOnceTheCurrentInstanceHasServedIt(SpecWorld w, SiteRef instance, SiteRef current, ChangeRef written)
    {
        await w.Cut(instance, w.B);
        await w.Heal(instance, current);
        (await w.Pull(instance, current)).AssertExchange(ExchangeResult.Completed);

        Assert.Equal((RestoreStep.Open, null), await Completed(w, instance));

        Assert.NotNull(await w.StoredChange(instance, written));
    }

    /// <summary>
    /// An enabling leaves the isolated site as it was, stores nothing though five minutes have passed, and says that only an
    /// older instance of the peer answered.
    /// </summary>
    internal static async Task EnableAssertAnsweredByAnOlderInstanceAlone(SpecWorld w, SiteRef instance)
    {
        var stored = await Stored(w, instance);
        await w.Elapse(TimeSpan.FromMinutes(5));
        var before = await w.Replication(instance);
        var log = (await w.Log(instance)).Changes;

        var report = await w.Act(new EnableReplication(instance));

        Assert.Equal((RestoreStep.OpenIsolated, null), (report.Step, report.Refusal));
        Assert.Equal(ExchangeResult.OlderInstanceAlone, report.PeerCall);
        var after = await w.Replication(instance);
        Assert.Equal(SiteMode.OpenIsolated, after.Mode);
        Assert.Equal(before.Incarnations, after.Incarnations);
        Assert.Equal(before.Peers, after.Peers);
        Assert.Equal(before.Clocks.LastCorroboratedWallClock, after.Clocks.LastCorroboratedWallClock);
        Assert.Equal(log, (await w.Log(instance)).Changes);
        Assert.Equal(stored, await Stored(w, instance));
    }
}
