using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// A set buffered under step 9 of D-4 waits for derived data, which converges by selection: it stays
// buffered and is judged again as any waiting set is, and it does not hold its stream's applied
// watermark (D-4, D-5; decision 44). So a restore whose replay meets one opens, and a wait gone
// stale after a local write holds nothing until the next handshake discards it.
public sealed class DerivedWaitTests
{
    private static readonly TimeSpan PastMinimumAge = TimeSpan.FromDays(91);

    // Decision 44 (D-4, D-5): a rejoining restore whose replay meets a set waiting for chunks no
    // instance holds opens without the peer's help, and its own derivation then applies the set.
    [Fact]
    public async Task A_restore_meeting_a_set_that_waits_for_chunks_no_instance_holds_opens_and_its_own_derivation_then_applies_the_set()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await CollectedAtBothSites(w);
        var backup = await w.TakeBackup(w.A);
        await w.Heal(w.A, w.B);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        var a2 = restored.Instance;
        Assert.True(
            restored.Step == RestoreStep.Open,
            $"D-5: the restore opens though B's set e waits at {a2} under step 9, which holds no watermark; it reported {restored.Step}.");
        await AssertWaitingWithoutHoldingTheWatermark(w, a2, h.Set);
        await AssertChunksNotHeld(w, w.B, h.Generation.Generation, "Setup: the peer supplies nothing.");

        var derived = await w.ActAssertCommitted(new PublishGeneration(a2, w.Jobs, h.D.Revision, h.D.Page, 1, 1, h.D.Configuration, Chunks("X")));
        Assert.True(derived.Value.ChunksStored, "G-8: the derivation of the recorded text stores the chunks at the restored instance.");
        Assert.Equal(ChangeDisposition.Applied, await w.Disposition(a2, h.Set));
        Assert.DoesNotContain((await w.Replication(a2)).Buffer, b => b.Change == h.Set);
        Assert.Single(await VectorsOf(w, a2, h.D.Space, h.Generation.OutputHash));
    }

    // Decision 44 (D-4, G-8): the same restore, the peer re-deriving the recorded text: the restored
    // instance obtains the chunk set at its next pull and the set is applied.
    [Fact]
    public async Task A_restore_meeting_such_a_set_applies_it_once_the_peer_re_derives_the_recorded_text()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await CollectedAtBothSites(w);
        var backup = await w.TakeBackup(w.A);
        await w.Heal(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        var a2 = restored.Instance;
        Assert.Equal(RestoreStep.Open, restored.Step);

        var atB = await w.ActAssertCommitted(new PublishGeneration(w.B, w.Jobs, h.D.Revision, h.D.Page, 1, 1, h.D.Configuration, Chunks("X")));
        AssertSetup(atB.Value.ChunksStored, "B to store the recorded text's chunks");
        var pull = await w.Pull(a2, w.B);
        Assert.Contains(h.Generation.Generation, pull.ChunkSetsObtained);
        Assert.Equal(ChangeDisposition.Applied, await w.Disposition(a2, h.Set));
        await w.AssertFreshOk(a2, w.B);
    }

    // Decision 44 (D-4, D-5): a set waiting at A goes stale when a local write supersedes its source,
    // which raises no generation event; it holds no watermark meanwhile, and the next handshake
    // discards it at step 4.
    [Fact]
    public async Task A_wait_gone_stale_after_a_local_write_holds_no_watermark_and_is_discarded_at_the_next_handshake()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await CollectedAtBothSites(w);
        await w.Heal(w.A, w.B);
        (await w.PullThrough(w.A, w.B, h.Set)).Got(h.Set).AssertBuffered(BufferReason.AwaitingGeneration, "B's set of g at A, which lacks g's chunks");
        await AssertWaitingWithoutHoldingTheWatermark(w, w.A, h.Set);

        await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, h.D.Page, h.D.Revision, "supersedes r1 at A"));
        await AssertWaitingWithoutHoldingTheWatermark(w, w.A, h.Set);

        await w.Handshake(w.A, w.B);
        Assert.Equal(ChangeDisposition.Discarded(4), await w.Disposition(w.A, h.Set));
        Assert.DoesNotContain((await w.Replication(w.A)).Buffer, b => b.Change == h.Set);
    }

    private sealed record History(DerivedWorld D, GenerationPublished Generation, ChangeRef Set);

    /// <summary>
    /// The history of C-106: g = "X" of r1 at A (A is r1's origin), settled; B embeds g (the set);
    /// cut. r2 at A and r3 at B supersede r1; B's reconciler drops r1's vectors; past the minimum age
    /// both collect g's chunks; each expunges its own new revision, so r1 is current again at both,
    /// g lexically active at both, and neither holds its chunks. Left cut.
    /// </summary>
    private static async Task<History> CollectedAtBothSites(SpecWorld w)
    {
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"))).Value;
        await w.Settle();
        var set = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g.Generation, d.Space)).Last();
        await w.Cut(w.A, w.B);
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "at A"))).Value;
        var r3 = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, d.Page, d.Revision, "at B"))).Value;
        await w.RunJob(w.B, SiteJob.EmbeddingReconciler);
        await w.Elapse(PastMinimumAge);
        foreach (var site in new[] { w.A, w.B })
        {
            await w.RunJob(site, SiteJob.ChunkCollection);
            await AssertChunksNotHeld(w, site, g.Generation, "Setup: g's chunks are collected at both sites.");
        }

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r2), "removed at A"));
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(r3), "removed at B"));
        return new History(d, g, set);
    }

    /// <summary>The set waits at the instance under step 9, and the applied watermark of its stream has passed it (D-5).</summary>
    private static async Task AssertWaitingWithoutHoldingTheWatermark(SpecWorld w, SiteRef instance, ChangeRef set)
    {
        var replication = await w.Replication(instance);
        Assert.Contains(replication.Buffer, b => b.Change == set && b.Reason == BufferReason.AwaitingGeneration);
        var cursor = replication.CursorOf(set.Coordinates.Stream);
        Assert.True(
            cursor is not null && cursor.Applied >= set.Coordinates.Sequence,
            $"D-5: the set at {set.Coordinates} waits at {instance} under step 9 and holds no watermark, but the applied watermark is {cursor?.Applied}.");
    }
}
