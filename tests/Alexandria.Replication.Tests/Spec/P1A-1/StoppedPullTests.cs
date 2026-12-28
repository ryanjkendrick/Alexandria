using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.AnswerToTheCallTests;
using static Alexandria.Replication.Tests.Spec.P1A_1.RefusedCompletionTests;
using static Alexandria.Replication.Tests.Spec.P1A_1.StoppedRestoreTests;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// C-194: what a pull answers whose own handshake stops the restore that makes it at pruned history (I-9, decision 147).
//
// A going back that another exchange finds beside a pull is staged as a race, and what the pull met is read from what the
// instance has recorded. The contract cannot stage the rest of what the rule says of such a pull: a refusal that the peer
// gives after the handshake, which asks for a third to act between two requests of one pull. That is for each side's own
// tests.
public sealed class StoppedPullTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    /// <summary>What the restore could still take of its peer when it stops.</summary>
    public enum Left
    {
        AChange,
        AChunkSet,
        Both,
    }

    // A project that A writes after its backup is pruned at B, where a later project of B's own waits for the restore, or
    // the chunks of the page's generation, which A derived otherwise before the backup and so has to ask for, or both. The
    // restore adopts with B out of reach. The end of each run asks the same pull of the same restore with B as it was before
    // it pruned: there it brings all of it, so that nothing but the stop has kept it away.
    // Catches: the pull reported out of reach for what was not asked for, by the loop that takes a pull whole or by the one
    // that takes it batch by batch; the change or the chunks taken by a restore that has stopped; a later pull answered.
    [CaseTheory("C-194", "I-9", "I-7", "G-8", Phase = "1A")]
    [InlineData(Left.AChange, false)]
    [InlineData(Left.AChange, true)]
    [InlineData(Left.AChunkSet, false)]
    [InlineData(Left.AChunkSet, true)]
    [InlineData(Left.Both, false)]
    [InlineData(Left.Both, true)]
    public async Task C194_the_pull_whose_handshake_stops_a_restore_at_pruned_history_is_completed_and_brings_nothing_more(Left left, bool batchByBatch)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var wanted = left == Left.AChange ? null : await WantedByAAssertHeldAtB(w);
        var backup = await w.TakeBackup(w.A);
        var needed = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "needed", "Needed"))).Last();
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        ChangeRef? later = left == Left.AChunkSet ? null : (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "later", "Later"))).Last();
        var beforePruning = await w.TakeBackup(w.B);
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == needed.Id), "B to prune the project");
        var a2 = await PendingAssertReplaying(w, backup);
        AssertSetup((await w.Replication(a2)).HighWaterMark.Count == 0, "the mark to be pending");
        await w.Heal(a2, w.B);

        var stopping = await Pull(w, a2, batchByBatch);

        stopping.AssertExchange(ExchangeResult.Completed);
        Assert.Equal(RestoreStep.PrunedHistory, (await w.Replication(a2)).RestoreStep);
        await AssertBroughtNothing(stopping);
        (await w.Report(a2)).AssertAlertActive(AlertKind.PrunedHistory);

        var next = await Pull(w, a2, batchByBatch);

        next.AssertExchange(ExchangeResult.Unreachable);
        await AssertBroughtNothing(next);

        await w.PutBack(beforePruning);
        var again = await RestoreAssertStoppedBeforeReplay(w, backup);
        var served = await Pull(w, again, batchByBatch);
        AssertSetup(served.Result == ExchangeResult.Completed, $"the same pull to complete where B has not pruned ({served.Result})");
        AssertSetup(later is not { } waiting || served.Delivered.Any(d => d.Change.Id == waiting.Id), "it to bring the later project there");
        AssertSetup(wanted is null || served.ChunkSetsObtained.Contains(wanted.Generation), "it to bring the chunk set there");

        async Task AssertBroughtNothing(DeliveryReport report)
        {
            Assert.Empty(report.Delivered);
            Assert.Empty(report.ChunkSetsObtained);
            if (later is { } waiting)
            {
                Assert.Null(await w.StoredChange(a2, waiting));
            }

            if (wanted is not null)
            {
                await AssertChunksNotHeld(w, a2, wanted.Generation, "I-9: a restore that has stopped at pruned history takes no chunk set.");
            }
        }
    }

    /// <summary>Who refuses the handshake, and for what.</summary>
    public enum Refuses
    {
        /// <summary>The peer has deregistered the site.</summary>
        ThePeer,

        /// <summary>The site itself, which takes no rule version as low as the peer's (P-9).</summary>
        ThePuller,
    }

    /// <summary>How much a pull takes. One that names the size of its batches is conducted by the simulator, as a handshake alone is.</summary>
    public enum Taken
    {
        All,
        AllInBatches,
        AHandshake,
    }

    private const int Schedules = 16;

    // The database of A was put back, and B has received what A wrote since: a handshake with B finds that A has gone back. A
    // pull from another instance of B, which refuses it, runs beside that handshake. What A holds afterwards says whether it
    // took or made the refusal before it stopped: a refusal by the peer fences the site (K-4), which a copy restored isolated
    // shows, and one that A makes records the peer's rule versions. The answer has to agree with that, in every schedule.
    // Catches: the refused pull judged by how its instance stands at its end, as one whose handshake was completed is.
    [SubjectTheory(Subjects.RefusedHandshake, "I-9", "I-10", "149")]
    [InlineData(Refuses.ThePeer, Taken.All)]
    [InlineData(Refuses.ThePeer, Taken.AllInBatches)]
    [InlineData(Refuses.ThePuller, Taken.All)]
    [InlineData(Refuses.ThePuller, Taken.AHandshake)]
    public async Task A_pull_whose_handshake_is_refused_answers_so_unless_its_instance_had_gone_back_before(Refuses refuses, Taken taken)
    {
        await using var w = await SpecWorld.TwoSites();
        var (backup, other, _) = await PutBackAndShownByB(w, refuses);
        var ofB = (await w.Replication(w.B)).Site;
        if (refuses == Refuses.ThePeer)
        {
            await w.ActAssertCommitted(new ConfigurePeer(other, w.Admin, w.A, PeerAction.Deregister));
        }

        var refusal = refuses == Refuses.ThePeer ? ExchangeResult.RefusedDeregistered : ExchangeResult.RefusedRuleVersion;
        var recordedOnes = 0;
        for (var seed = 1UL; seed <= Schedules; seed++)
        {
            var run = Assert.Single((await RaceOfAPullAndTheHandshakeThatFindsIt(w, backup, other, taken, repetitions: 1, seed)).Runs);

            Assert.Equal(ExchangeResult.GoneBack, run.Second.Result);
            Assert.Equal(SiteMode.GoneBack, (await w.Replication(w.A)).Mode);
            var recorded = refuses == Refuses.ThePeer
                ? (await HeldOfTheLastAnswer(w, w.A, other)).Fence
                : (await w.Replication(w.A)).PeerOf(ofB)!.ReportedRules == Low.Rules;
            recordedOnes += recorded ? 1 : 0;
            Assert.Equal((recorded ? refusal : ExchangeResult.Unreachable, run.Schedule), (run.First.Result, run.Schedule));
            Assert.Empty(run.First.Delivered);
        }

        AssertSetup(recordedOnes is > 0 and < Schedules, $"the refusal to come before the stop in some schedules and after it in others ({recordedOnes})");
    }

    // As above, and the other instance answers. What A knows of that one says whether the handshake was completed before A
    // stopped. The turns of the race say more: a pull that has one still to take has not ended, so where the handshake with B
    // was over before the pull's last turn, A had gone back by the pull's end, and the peer is out of reach (I-9). Where the
    // pull took its last turn sooner, nothing says which of the two came first, and either answer is right.
    // Catches: a pull answered by what it completed, though its instance has stopped by its end; one that says it found that
    // itself.
    [SubjectTheory(Subjects.PullBesideAnotherHeld, "I-9", "I-10", "147", "149")]
    [InlineData(Taken.All)]
    [InlineData(Taken.AllInBatches)]
    [InlineData(Taken.AHandshake)]
    public async Task A_pull_whose_handshake_was_completed_answers_as_its_instance_stands_at_its_end(Taken taken)
    {
        await using var w = await SpecWorld.TwoSites();
        var (backup, other, written) = await PutBackAndShownByB(w, refuses: null);
        var incarnation = (await w.Replication(other)).CurrentIncarnation;
        var (completed, stoppedBetween) = (0, 0);

        await RaceOfAPullAndTheHandshakeThatFindsIt(w, backup, other, taken, repetitions: 40, seed: 1, async (world, run) =>
        {
            Assert.Equal(ExchangeResult.GoneBack, run.Second.Result);
            var after = await world.Replication(world.A);
            Assert.Equal(SiteMode.GoneBack, after.Mode);
            var known = after.IncarnationOf(incarnation) is not null;
            var stoppedByItsEnd = SecondWasOverBeforeTheLastTurnOfTheFirst(run.Schedule);
            stoppedBetween += known && stoppedByItsEnd ? 1 : 0;
            if (run.First.Result == ExchangeResult.Completed)
            {
                completed++;
                Assert.True(known, run.Schedule);
                Assert.False(stoppedByItsEnd, $"I-9: A had gone back by the end of its pull ({run.Schedule}).");
                Assert.Equal(taken != Taken.AHandshake, await world.StoredChange(world.A, written) is not null);
                return;
            }

            Assert.Equal((ExchangeResult.Unreachable, run.Schedule), (run.First.Result, run.Schedule));
        });

        AssertSetup(
            completed > 0 && stoppedBetween > 0,
            $"the pull to end before the stop, and the stop to come between its handshake and its end ({completed}, {stoppedBetween})");
    }

    /// <summary>
    /// Whether the race's second action had ended when the first took its last turn. A second one whose last turn was
    /// overlapped, which only two threads give, may have ended after that began, and is not said to have.
    /// </summary>
    private static bool SecondWasOverBeforeTheLastTurnOfTheFirst(string schedule)
    {
        var turns = schedule.Split(' ').ToList();
        var last = turns.FindLastIndex(t => t.StartsWith('S'));
        return turns[last] == "S" && last < turns.FindLastIndex(t => t.StartsWith('F'));
    }

    private static readonly SiteBuild High = Builds.Rules(2, 2);

    private static readonly SiteBuild Low = Builds.Rules(1, 1);

    /// <summary>
    /// A backup of A from before a project that B has received, and another instance of B, restored beside it, with a project
    /// of its own. Where A is to refuse that one, A and B take nothing below the rule version they run, and it runs a lower one.
    /// </summary>
    private static async Task<(BackupRef Backup, SiteRef Other, ChangeRef Written)> PutBackAndShownByB(SpecWorld w, Refuses? refuses)
    {
        if (refuses == Refuses.ThePuller)
        {
            await w.SetBuild(w.A, High);
            await w.SetBuild(w.B, High);
        }

        await w.Settle();
        var other = await RestoredBesideAssertOpen(w, w.B);
        var written = (await w.ActAssertCommitted(new CreateProject(other, w.Admin, "other", "Of the other instance"))).Last();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "since", "Since the backup"));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        if (refuses == Refuses.ThePuller)
        {
            await w.SetBuild(other, Low);
        }

        await w.Heal(w.A, other);
        return (backup, other, written);
    }

    /// <summary>A is put back before each repetition, and then pulls from the other instance beside a handshake with B.</summary>
    private static Task<RaceReport<DeliveryReport, DeliveryReport>> RaceOfAPullAndTheHandshakeThatFindsIt(
        SpecWorld w,
        BackupRef backup,
        SiteRef other,
        Taken taken,
        int repetitions,
        ulong seed,
        Func<SpecWorld, RaceRun<DeliveryReport, DeliveryReport>, Task>? verify = null)
    {
        PullSelection selection = taken == Taken.AHandshake ? new PullSelection.HandshakeOnly() : new PullSelection.Everything();
        return w.Race<DeliveryReport, DeliveryReport>(
            "a pull against the handshake that finds its instance gone back",
            async (world, _) =>
            {
                await world.PutBack(backup);
                AssertSetup((await world.Replication(world.A)).Mode == SiteMode.Open, "A to be open again");
                return new RacePair<DeliveryReport, DeliveryReport>(
                    new Pull(world.A, other, selection) { BatchSize = taken == Taken.AllInBatches ? 100 : null },
                    new Pull(world.A, world.B, new PullSelection.HandshakeOnly()));
            },
            verify,
            repetitions,
            seed);
    }

    private static Task<DeliveryReport> Pull(SpecWorld w, SiteRef puller, bool batchByBatch) =>
        batchByBatch ? w.Pull(puller, w.B, new PullSelection.Everything(), p => p with { BatchSize = 1 }) : w.Pull(puller, w.B);

    /// <summary>
    /// The history of C-072, as far as the pull that brings the set: both sites have collected the chunks of a page's first
    /// generation, which is the active one again; B has derived it anew, and A's derivation has given another text.
    /// </summary>
    private static async Task<GenerationPublished> WantedByAAssertHeldAtB(SpecWorld w)
    {
        var d = await CreateAssertCommitted(w);
        var generation = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"))).Value;
        var second = await ChunkRecoveryTests.CollectAfterSupersedingAssertCommitted(w, d, generation.Generation);
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(second), "removed"));
        await w.Settle();
        await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("X"));
        await AssertChunksHeld(w, w.B, generation.Generation, generation.OutputHash);
        await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("Y"));
        await AssertChunksNotHeld(w, w.A, generation.Generation, "Setup: A's derivation gives another text.");
        return generation;
    }
}
