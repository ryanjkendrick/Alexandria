using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.Forging;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// What decision 140 says of a restore that has stopped, and no case does (I-7, I-9, K-2): its completion asks the peer
// nothing and stores nothing; the pruned-history check asks what was received; and which completion and which enabling
// store the running-time counter.
//
// The peer serves its history again by being put back to the state it had before it pruned. It wrote nothing since, so
// it has not gone back (I-10).
public sealed class StoppedRestoreTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    // A project that A writes after its backup is pruned at B. The restored A stops for it: before it adopts, where it can
    // reach B at its load, and otherwise at its first exchange, with its mark pending. B can then serve the project again.
    // That a completion asks nothing shows in the clock, which an answer of the peer corroborates, and in the mark.
    // Catches: the peer asked again, by which the mark is taken, the stop cleared, or the adoption that the check stopped
    // attempted once more; the counter stored by an answer that records nothing.
    [SubjectTheory(Subjects.StoppedRestore, "I-7", "I-9", "K-2", "140")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_completion_of_a_restore_that_had_stopped_at_pruned_history_asks_nothing_and_clears_nothing_though_the_peer_can_serve_again(bool adopted)
    {
        await using var w = await SpecWorld.TwoSites();
        var pruned = await PrunedAtB(w);
        var a2 = await StoppedAssertPrunedHistory(w, pruned.Backup, adopted);
        await w.PutBack(pruned.BeforePruning);
        var before = await w.Replication(a2);
        var log = (await w.Log(a2)).Changes;
        AssertSetup(before.CurrentIncarnation != default == adopted, adopted ? "the restore to have adopted" : "the restore to have stopped before it adopted");
        AssertSetup(before.HighWaterMark.Count == 0, "the mark to be pending");
        var stored = await Stored(w, a2);
        await w.Elapse(Hour);

        for (var i = 0; i < 2; i++)
        {
            var report = await w.Act(new CompleteRestore(a2));

            Assert.Equal(RestoreStep.PrunedHistory, report.Step);
            var after = await w.Replication(a2);
            Assert.Equal((RestoreStep.PrunedHistory, SiteMode.Maintenance), (after.RestoreStep, after.Mode));
            Assert.Equal(before.CurrentIncarnation, after.CurrentIncarnation);
            Assert.Empty(after.HighWaterMark);
            Assert.Equal(before.Clocks.LastCorroboratedWallClock, after.Clocks.LastCorroboratedWallClock);
            Assert.Equal(log, (await w.Log(a2)).Changes);
            (await w.Report(a2)).AssertAlertActive(AlertKind.PrunedHistory);
        }

        Assert.Equal(stored, await Stored(w, a2));
        AssertSetup((await w.Restore(new RestoreBackup(pruned.Backup) { Rejoin = true })).Step == RestoreStep.Open, "B to serve again all that the backup lacks");
    }

    // B prunes a project that A wrote after its backup, and writes one whose stamp is two hours ahead. The restored A holds
    // that one deferred when it stops: B serves it before it is seen to have pruned, which being put back arranges.
    // Catches: the permission to run while a restore replays read as one for every restore that has adopted: the clock is
    // raised, and nothing will judge what the override leaves.
    [SubjectFact(Subjects.StoppedAtPrunedHistory, "T-6", "I-9", "146")]
    public async Task A_restore_that_has_stopped_at_pruned_history_refuses_the_override_as_in_maintenance()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var needed = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "needed", "Needed"))).Last();
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        await w.Skew(w.B, TimeSpan.FromHours(2));
        var ahead = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ahead", "Ahead"))).Last();
        var beforePruning = await w.TakeBackup(w.B);
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == needed.Id), "B to prune the project");
        var afterPruning = await w.TakeBackup(w.B);
        await w.PutBack(beforePruning);
        var a2 = await PendingAssertReplaying(w, backup);
        await w.Heal(a2, w.B);
        await w.PullThrough(a2, w.B, ahead);
        (await w.Replication(a2)).AssertBufferHolds(ahead, BufferReason.ClockSkew);
        await w.PutBack(afterPruning);
        await w.Handshake(a2, w.B);
        var stopped = await w.Replication(a2);
        AssertSetup(stopped.RestoreStep == RestoreStep.PrunedHistory, $"the restore to stop at pruned history ({stopped.RestoreStep})");
        stopped.AssertBufferHolds(ahead, BufferReason.ClockSkew);
        var log = (await w.Log(a2)).Changes;

        (await w.Act(new AcceptSkew(a2, w.Admin, w.B))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.Maintenance);

        Assert.Equal(log, (await w.Log(a2)).Changes);
        (await w.Replication(a2)).AssertBufferHolds(ahead, BufferReason.ClockSkew);
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.SkewAccepted);
    }

    // B purges a page after A's backup. The restored A's build does not know the purge, so its replay brings everything up
    // to the mark and the purge waits, below it. B then prunes the purge.
    // Catches: "needs" judged by the applied watermark, at the handshake or at the completion, so that a restore that holds
    // all of it is stopped for good; the restore opened with the purge still waiting.
    [SubjectTheory(Subjects.StoppedRestoreHeld, "I-7", "140")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_restore_that_has_received_everything_up_to_its_mark_is_not_stopped_while_a_purge_below_it_waits(bool completedFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var expunged = await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), "removed at once"));
        var purge = await ChangeAbout(w, w.B, expunged.Changes, page);
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        var beforePruning = await w.TakeBackup(w.B);
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == purge.Id), "B to prune the purge");
        var afterPruning = await w.TakeBackup(w.B);
        await w.PutBack(beforePruning);
        await w.SetBuild(w.A, Builds.Unknown(EntityKind.Page, OperationKind.Purge));
        var a2 = await RestoreAssertStoppedBeforeReplay(w, backup);
        await w.Pull(a2, w.B);
        var replayed = await w.Replication(a2);
        replayed.AssertBufferHolds(purge, BufferReason.UnknownOperation);
        AssertSetup(replayed.HighWaterMark[purge.Coordinates.Stream] >= purge.Coordinates.Sequence, "the purge to be at or below the mark");
        AssertSetup(
            replayed.HighWaterMark.All(m => m.Value.Value == 0 || replayed.CursorOf(m.Key)?.Received >= m.Value), "the restore to have received everything up to its mark");
        await w.PutBack(afterPruning);

        if (completedFirst)
        {
            Assert.Equal(RestoreStep.Replaying, (await w.Act(new CompleteRestore(a2))).Step);
        }

        (await w.Handshake(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(RestoreStep.Replaying, (await w.Act(new CompleteRestore(a2))).Step);
        Assert.NotEqual(RestoreStep.PrunedHistory, (await w.Replication(a2)).RestoreStep);
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.PrunedHistory);

        await w.SetBuild(a2, SiteBuild.Current);
        (await w.Handshake(a2, w.B)).FromBufferOf(purge).AssertDisposition(ChangeDisposition.Applied, "the purge, which the build now knows");
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
    }

    // The restore has all that its mark asks for when B writes a project. The lost A, which still runs, acknowledges it, and B,
    // which has heard nothing of the restore, prunes it once it is old enough. No case says what I-7 does of this: "what the peer
    // has pruned above the mark stops nothing". The restore opens and lacks the project, and its alert says so.
    // Catches: the check asking for all that the restore has not received, whatever its mark is, as it does while the mark is
    // pending: a restore that has what it was to replay is then stopped for good, and has to be seeded.
    [SubjectFact(Subjects.StoppedRestoreHeld, "I-7", "140")]
    public async Task A_restore_that_has_everything_up_to_its_mark_is_not_stopped_by_what_its_peer_has_pruned_above_it()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Adopted, $"the restore to adopt and stop ({restored.Step})");
        var a2 = restored.Instance;
        var above = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "above", "Above the mark"))).Last();
        for (var i = 0; i < 2; i++)
        {
            (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        }

        await w.Elapse(PastTheAge);
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == above.Id), "B to prune the project");
        var before = await w.Replication(a2);
        AssertSetup(
            before.HighWaterMark.TryGetValue(above.Coordinates.Stream, out var mark) && mark.Value > 0 && mark < above.Coordinates.Sequence,
            "the mark to be taken, and the project to be above it");
        AssertSetup(before.CursorOf(above.Coordinates.Stream)?.Received >= mark, "the restore to have received the stream up to its mark");

        (await w.Handshake(a2, w.B)).AssertExchange(ExchangeResult.Completed);

        Assert.NotEqual(RestoreStep.PrunedHistory, (await w.Replication(a2)).RestoreStep);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
        Assert.Equal(SiteMode.Open, (await w.Replication(a2)).Mode);
        Assert.Null(await w.StoredChange(a2, above));
        (await w.Report(a2)).AssertAlertActive(AlertKind.PrunedHistory);
    }

    /// <summary>An answer to a completion or an enabling. Those before <see cref="CompletionAfterGoneBack"/> store the counter.</summary>
    public enum Answer
    {
        CompletionThatStopsAtPrunedHistory,
        CompletionThatCannotReachItsPeer,
        CompletionOfARetiredInstance,
        EnablingRefusedAtPrunedHistory,
        EnablingRefusedAtPrunedHistoryAgain,
        EnablingThatFindsItGoneBack,
        CompletionAfterGoneBack,
        EnablingAfterGoneBack,
        EnablingThatCannotReachItsPeer,
    }

    // That a completion after a stop at pruned history stores nothing is asked by the first test above. Here an hour passes between the last thing the instance stored and the answer, and a backup shows whether it was stored.
    // Catches: a stop recorded without the counter, so that an hour of running is lost; an answer that only repeats what
    // was found, or finds no peer, taken for a transaction.
    [SubjectTheory(Subjects.StoppedRestoreHeld, "K-2", "I-6", "140")]
    [InlineData(Answer.CompletionThatStopsAtPrunedHistory)]
    [InlineData(Answer.CompletionThatCannotReachItsPeer)]
    [InlineData(Answer.CompletionOfARetiredInstance)]
    [InlineData(Answer.EnablingRefusedAtPrunedHistory)]
    [InlineData(Answer.EnablingRefusedAtPrunedHistoryAgain)]
    [InlineData(Answer.EnablingThatFindsItGoneBack)]
    [InlineData(Answer.CompletionAfterGoneBack)]
    [InlineData(Answer.EnablingAfterGoneBack)]
    [InlineData(Answer.EnablingThatCannotReachItsPeer)]
    public async Task The_counter_is_stored_by_an_answer_that_records_a_stop_and_by_no_other_but_that_of_a_restore_in_progress(Answer answer)
    {
        await using var w = await SpecWorld.TwoSites();
        var (instance, step) = await Arranged(w, answer);
        var stored = await Stored(w, instance);
        await w.Elapse(Hour);
        var reading = await Reading(w, instance);
        AssertSetup(reading == stored + Hour, $"nothing to have been stored for the hour ({stored}, {reading})");

        var report = answer is Answer.EnablingRefusedAtPrunedHistory or Answer.EnablingRefusedAtPrunedHistoryAgain or Answer.EnablingThatFindsItGoneBack
            or Answer.EnablingAfterGoneBack or Answer.EnablingThatCannotReachItsPeer
            ? await w.Act(new EnableReplication(instance))
            : await w.Act(new CompleteRestore(instance));

        Assert.Equal(step, report.Step);
        Assert.Equal(answer < Answer.CompletionAfterGoneBack ? reading : stored, await Stored(w, instance));
    }

    /// <summary>The instance that is to give the answer, and the step it then reports.</summary>
    private static async Task<(SiteRef Instance, RestoreStep Step)> Arranged(SpecWorld w, Answer answer)
    {
        switch (answer)
        {
            case Answer.CompletionThatStopsAtPrunedHistory:
            case Answer.CompletionThatCannotReachItsPeer:
                {
                    var pending = await PendingAssertReplaying(w, (await PrunedAtB(w)).Backup);
                    if (answer == Answer.CompletionThatCannotReachItsPeer)
                    {
                        return (pending, RestoreStep.Replaying);
                    }

                    await w.Heal(pending, w.B);
                    return (pending, RestoreStep.PrunedHistory);
                }

            case Answer.CompletionOfARetiredInstance:
                {
                    await w.Settle();
                    var backup = await w.TakeBackup(w.A);
                    var retired = await RestoreAssertStoppedBeforeReplay(w, backup);
                    await w.Elapse(TimeSpan.FromMinutes(1));
                    var later = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false });
                    AssertSetup(later.Step == RestoreStep.Open, "the later restore to open");
                    await w.Handshake(w.B, later.Instance);
                    (await w.Handshake(retired, w.B)).AssertPullerFenced();
                    return (retired, RestoreStep.Replaying);
                }

            case Answer.EnablingRefusedAtPrunedHistory:
            case Answer.EnablingRefusedAtPrunedHistoryAgain:
            case Answer.EnablingThatCannotReachItsPeer:
                {
                    var isolated = await IsolatedAssertOpen(w, (await PrunedAtB(w)).Backup);
                    if (answer == Answer.EnablingThatCannotReachItsPeer)
                    {
                        await w.Cut(isolated, w.B);
                        return (isolated, RestoreStep.OpenIsolated);
                    }

                    if (answer == Answer.EnablingRefusedAtPrunedHistoryAgain)
                    {
                        AssertSetup((await w.Act(new EnableReplication(isolated))).Step == RestoreStep.PrunedHistory, "the first enabling to be refused at pruned history");
                    }

                    return (isolated, RestoreStep.PrunedHistory);
                }

            default:
                {
                    // A is put back and gives another project the sequence of one that B has; the restore is of A as it then is.
                    await w.Settle();
                    var earlier = await w.TakeBackup(w.A);
                    await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "lost", "Lost"));
                    await w.Settle();
                    await w.PutBack(earlier);
                    await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "since", "Since"));
                    var wentBack = await w.TakeBackup(w.A);
                    await w.Cut(w.A, w.B);
                    var restored = answer == Answer.CompletionAfterGoneBack ? await PendingAssertReplaying(w, wentBack) : await IsolatedAssertOpen(w, wentBack);
                    await w.Heal(restored, w.B);
                    var found = answer switch
                    {
                        Answer.CompletionAfterGoneBack => (await w.Act(new CompleteRestore(restored))).Step,
                        Answer.EnablingAfterGoneBack => (await w.Act(new EnableReplication(restored))).Step,
                        _ => RestoreStep.GoneBack,
                    };
                    AssertSetup(found == RestoreStep.GoneBack, "the instance to be found gone back");
                    return (restored, RestoreStep.GoneBack);
                }
        }
    }

    /// <summary>Why a completion of a restore that was interrupted before its replay leaves it at its replay.</summary>
    public enum Waits
    {
        ForItsPeer,
        ForItsMark,
        ForItsClock,
    }

    // The contract has a completion that does not open the restore report that it replays, with or without a refusal, and
    // has the restore show where it stands. The last history is that of C-186: B's answer names a later instance of A's, and
    // the restore's wall clock has jumped.
    // Catches: the step of the interruption shown still, after a completion that has reported another.
    [SubjectTheory(Subjects.StoppedRestoreHeld, "I-6", "145")]
    [InlineData(Waits.ForItsPeer)]
    [InlineData(Waits.ForItsMark)]
    [InlineData(Waits.ForItsClock)]
    public async Task A_restore_interrupted_before_its_replay_shows_the_step_that_its_completion_reports(Waits waits)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "since", "Since the backup"));
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        var a2 = restored.Instance;
        AssertSetup((restored.Step, (await w.Replication(a2)).RestoreStep) == (RestoreStep.Adopted, RestoreStep.Adopted), "the restore to have adopted and be interrupted");
        if (waits == Waits.ForItsClock)
        {
            await w.Elapse(TimeSpan.FromMinutes(1));
            await AnswerToTheCallTests.InstanceBesideHeardOfBy(w, backup, w.B);
            await w.Clock(a2, new ClockStep.JumpWallClock(TimeSpan.FromMinutes(10)));
        }

        if (waits != Waits.ForItsPeer)
        {
            await w.Heal(a2, w.B);
        }

        var report = await w.Act(new CompleteRestore(a2));

        Assert.Equal((RestoreStep.Replaying, waits == Waits.ForItsClock ? ReadOnlyReason.ClockJumped : null), (report.Step, report.Refusal?.ReadOnlyReason));
        Assert.Equal(RestoreStep.Replaying, (await w.Replication(a2)).RestoreStep);
    }

    /// <summary>A backup of A, a project A wrote after it that B has pruned, and B as it was before it pruned.</summary>
    internal static async Task<(BackupRef Backup, BackupRef BeforePruning)> PrunedAtB(SpecWorld w)
    {
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var needed = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "needed", "Needed"))).Last();
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        var beforePruning = await w.TakeBackup(w.B);
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == needed.Id), "B to prune the project");
        return (backup, beforePruning);
    }

    /// <summary>The backup restored with rejoin, and stopped at pruned history: at its load, or after it adopted, at its first exchange.</summary>
    internal static async Task<SiteRef> StoppedAssertPrunedHistory(SpecWorld w, BackupRef backup, bool adopted)
    {
        if (!adopted)
        {
            var refused = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
            AssertSetup(refused.Step == RestoreStep.PrunedHistory, $"the restore to stop at its load ({refused.Step})");
            return refused.Instance;
        }

        var pending = await PendingAssertReplaying(w, backup);
        await w.Heal(pending, w.B);
        await w.Handshake(pending, w.B);
        AssertSetup((await w.Replication(pending)).RestoreStep == RestoreStep.PrunedHistory, "the restore to stop at its first exchange");
        return pending;
    }

    /// <summary>The backup restored with rejoin while B is out of reach, and so with its mark pending. B stays out of reach.</summary>
    internal static async Task<SiteRef> PendingAssertReplaying(SpecWorld w, BackupRef backup)
    {
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Replaying && restored.Incarnation is not null, $"the restore to have adopted and wait ({restored.Step})");
        return restored.Instance;
    }

    internal static async Task<SiteRef> IsolatedAssertOpen(SpecWorld w, BackupRef backup)
    {
        var restored = await w.Restore(new RestoreBackup(backup));
        AssertSetup(restored.Step == RestoreStep.OpenIsolated, $"the restore to open isolated ({restored.Step})");
        return restored.Instance;
    }

    internal static async Task<TimeSpan> Reading(SpecWorld w, SiteRef instance) => (await w.Replication(instance)).Clocks.RunningTime.Elapsed;

    /// <summary>The counter as the instance last stored it, which a restore of its backup starts from. The instance goes on running.</summary>
    internal static async Task<TimeSpan> Stored(SpecWorld w, SiteRef instance)
    {
        var copy = await w.Restore(new RestoreBackup(await w.TakeBackup(instance)) { StopBeforeReplay = true, ReplaceInstance = false });
        var stored = await Reading(w, copy.Instance);
        await w.StopInstance(copy.Instance);
        return stored;
    }
}
