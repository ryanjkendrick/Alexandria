using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.StoppedRestoreTests;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// C-194: what a pull answers whose own handshake stops the restore that makes it at pruned history (I-9, decision 147).
//
// The contract cannot stage the rest of what the rule says of such a pull: a stop, or a going back, that another exchange
// finds between a pull's requests, and a refusal that the peer gives after the handshake. Nothing can be done between two
// requests of one pull. Those are for each side's own tests.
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
