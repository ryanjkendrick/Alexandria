using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// The triggers and releases of derived data (P0-15), each in a history built so that nothing else
// does what it must, so that each test fails when its one line is removed.
//
// Releases (D-4): an embedding set waiting at step 9 is judged again whenever a generation of its
// source is published, embedded or collected at the site, in the transaction that does it, and not
// only at the next exchange's handshake. Each test below ends before any further handshake, so the
// release it shows can come only from that event: a generation's creation by a received publication;
// the origin's publication replacing another site's row; a set applied; a collection; a derivation
// that stores the chunks; a chunk set obtained from the peer.
//
// Triggers (G-6): since when a generation has been neither lexically nor semantically active for a
// current source is recorded when it happens, from what the transaction wrote: a revision or version
// that supersedes its source, a page's deletion that deletes its attachments (P-7), an attachment's
// own deletion, a newer generation published, the active configuration changed, a newer generation
// embedded (locally, and received), and the reconciler's removal of vectors. Chunk collection
// refreshes every record before it decides, so a missed trigger records the stop only at the
// collection's own pass, and the minimum age then has not passed: each test collects at that pass.
public sealed class DerivedTriggerTests
{
    private static readonly TimeSpan PastMinimumAge = TimeSpan.FromDays(91);

    // ---- Releases (D-4) ----------------------------------------------------------------------

    // A#2, restored from before g, receives B's set of g before g itself: it waits for the row. The
    // pull that brings g from A's old stream judges it again in the batch that applies g.
    [Fact]
    public async Task A_set_waiting_for_its_generations_row_is_applied_in_the_batch_that_brings_the_row()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var backup = await w.TakeBackup(w.A);
        var g = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("one", "two"));
        await w.Settle();
        var e = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g.Value.Generation, d.Space)).Last();
        await w.Settle();
        var a2 = await RestoreAssertStoppedBeforeReplay(w, backup);

        (await w.PullThrough(a2, w.B, e)).Got(e).AssertBuffered(BufferReason.AwaitingGeneration, "B's set at A#2, before its generation");
        var report = await w.PullThrough(a2, w.B, g.Last());

        report.FromBufferOf(e).AssertDisposition(ChangeDisposition.Applied, "B's set, judged again by the publication");
        (await w.Replication(a2)).AssertBufferEmpty();
    }

    // A#2 holds B's row of g ("Y", not the origin's) when B's set of the origin's text arrives: it
    // waits (step 9). The origin's publication replacing B's row judges it again.
    [Fact]
    public async Task A_set_waiting_on_another_sites_row_is_applied_when_the_origins_publication_replaces_the_row()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("B");
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var gB = await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("Y"));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var gA = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"));
        await w.Heal(w.A, w.B);
        await w.Settle();
        var e = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, gA.Value.Generation, d.Space)).Last();
        await w.Settle();
        var a2 = await RestoreAssertStoppedBeforeReplay(w, backup);

        var first = await w.PullThrough(a2, w.B, e);
        first.Got(gB.Last()).AssertDisposition(ChangeDisposition.Applied, "B's row, the first to arrive");
        first.Got(e).AssertBuffered(BufferReason.AwaitingGeneration, "B's set of the origin's text, on B's row of another");
        var report = await w.PullThrough(a2, w.B, gA.Last());

        report.FromBufferOf(e).AssertDisposition(ChangeDisposition.Applied, "B's set, judged again by the origin's replacement");
        (await w.Replication(a2)).AssertBufferEmpty();
    }

    // B holds its own row of g1 ("Y"). Forged copies of A's changes reach B out of their stream:
    // A's set of g1 ("X") waits on B's row; g2 (extractor 2) applies and the set still waits, g2
    // being unembedded; A's set of g2 applies, which judges the first set again: step 5.
    [Fact]
    public async Task A_set_waiting_for_its_generation_is_discarded_when_a_higher_ranked_generation_is_embedded()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        await w.Cut(w.A, w.B);
        await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("Y"));
        var g1 = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"));
        var e1 = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g1.Value.Generation, d.Space)).Last();
        var g2 = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X2"), extractor: 2);
        var e2 = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g2.Value.Generation, d.Space)).Last();

        var waiting = Assert.Single((await w.DeliverForged(w.B, e1, new Forgery.OtherCoordinates())).Delivered);
        waiting.AssertBuffered(BufferReason.AwaitingGeneration, "A's set of X at B, on B's row of Y");
        Assert.Single((await w.DeliverForged(w.B, g2.Last(), new Forgery.OtherCoordinates())).Delivered)
            .AssertDisposition(ChangeDisposition.Applied, "g2 at B");
        (await w.Replication(w.B)).AssertBufferHolds(waiting.Change, BufferReason.AwaitingGeneration);
        var report = await w.DeliverForged(w.B, e2, new Forgery.OtherCoordinates());

        Assert.Single(report.Delivered).AssertDisposition(ChangeDisposition.Applied, "A's set of g2 at B");
        report.FromBufferOf(waiting.Change).AssertDisposition(ChangeDisposition.Discarded(5), "the set of g1, judged again by the embedding of g2");
        (await w.Replication(w.B)).AssertBufferEmpty();
    }

    // At A, g (extractor 2) is r1's lexically active generation and its chunks are collected; a
    // forged copy of B's set of g waits for them. A makes another configuration active (a local
    // write, which judges nothing again), and then collects gx, an older generation of r1 it derived
    // again: the collection judges the set again, now at step 8.
    [Fact]
    public async Task A_set_waiting_for_its_generation_is_judged_again_when_a_generation_of_its_source_is_collected()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var other = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 300, 500, 30)))).Value;
        var gx = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("x"));
        var g = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("g"), extractor: 2);
        var gc = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, other, Chunks("c"));
        await w.Settle();
        var e = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g.Value.Generation, d.Space)).Last();
        await w.Cut(w.A, w.B);
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "second"))).Value;
        await w.Elapse(PastMinimumAge);
        AssertSetup((await w.RunJob(w.A, SiteJob.ChunkCollection)).GenerationsCollected.Count == 3, "A to collect r1's three generations");
        var again = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("x"));
        AssertSetup(again.Changes.Count == 0 && again.Value.ChunksStored, "A's derivation of gx to store its chunks");
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r2), "removed"));
        var waiting = Assert.Single((await w.DeliverForged(w.A, e, new Forgery.OtherCoordinates())).Delivered);
        waiting.AssertBuffered(BufferReason.AwaitingGeneration, "B's set of g at A, which lacks g's chunks");
        await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, SettingKeys.ActiveChunkingConfigurationId, other.Id.ToString()));
        (await w.Replication(w.A)).AssertBufferHolds(waiting.Change, BufferReason.AwaitingGeneration);

        var collected = await w.RunJob(w.A, SiteJob.ChunkCollection);

        Assert.Equal(new ValueList<EntityRef>([gx.Value.Generation]), collected.GenerationsCollected);
        Assert.DoesNotContain(gc.Value.Generation, collected.GenerationsCollected);
        (await w.Disposition(w.A, waiting.Change)).AssertDisposition(ChangeDisposition.Discarded(8), "B's set, judged again by the collection");
        (await w.Replication(w.A)).AssertBufferEmpty();
    }

    // As in C-106: g's chunks are collected at both sites and B's set of g waits at A. A derives g
    // again with the recorded text: the chunks it stores judge the set again, in the same write.
    [Fact]
    public async Task A_set_waiting_for_the_chunks_of_its_generation_is_applied_when_a_derivation_stores_them()
    {
        await using var w = await SpecWorld.TwoSites();
        var (d, g, e) = await WaitingForCollectedChunksAtA(w, collectAtB: true);

        var again = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"));

        Assert.True(again.Changes.Count == 0 && again.Value.ChunksStored, "G-8: a derivation with the recorded hash stores the chunks.");
        await AssertChunksHeld(w, w.A, g.Generation, g.OutputHash);
        (await w.Disposition(w.A, e)).AssertDisposition(ChangeDisposition.Applied, "B's set, judged again by the chunks stored");
        (await w.Replication(w.A)).AssertBufferEmpty();
    }

    // The same, but B still holds g's chunks: the pull that brings B's set to A asks B for g's chunk
    // set, after its handshake, and the chunks obtained judge the set again in that exchange.
    [Fact]
    public async Task A_set_waiting_for_the_chunks_of_its_generation_is_applied_when_the_chunk_set_is_obtained_from_the_peer()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, g, e) = await WaitingForCollectedChunksAtA(w, collectAtB: false, pullTheSet: false);

        var report = await w.PullThrough(w.A, w.B, e);

        Assert.Contains(g.Generation, report.ChunkSetsObtained);
        report.Got(e).AssertBuffered(BufferReason.AwaitingGeneration, "B's set of g at A, which lacks g's chunks when it arrives");
        report.FromBufferOf(e).AssertDisposition(ChangeDisposition.Applied, "B's set, judged again once the chunk set is obtained");
        (await w.Disposition(w.A, e)).AssertDisposition(ChangeDisposition.Applied, "B's set, judged again by the chunk set obtained");
        (await w.Replication(w.A)).AssertBufferEmpty();
    }

    // ---- Triggers (G-6) ----------------------------------------------------------------------

    [Fact]
    public async Task A_revision_that_supersedes_its_source_starts_the_minimum_age_of_its_generations()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w);
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first"))).Value;
        await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "second"));

        await AssertCollectedPastTheMinimumAge(w, [w.A], g.Generation);
    }

    [Fact]
    public async Task A_version_that_supersedes_its_source_starts_the_minimum_age_of_its_generations()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w);
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, d.Project, "Document", "file.txt", "v1"))).Value;
        var g = (await PublishAssertCommitted(w, w.A, document.Version, document.Document, d.Configuration, Chunks("first"))).Value;
        await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, document.Document, document.Version, "v2") { FileName = "file.txt" });

        await AssertCollectedPastTheMinimumAge(w, [w.A], g.Generation);
    }

    // Deleting a page deletes its attachments (P-7), which stop being their own current sources; the
    // page's revision stays current.
    [Fact]
    public async Task A_pages_deletion_starts_the_minimum_age_of_its_attachments_generations()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w);
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, d.Page, "notes.txt", "bytes"))).Value;
        var g = (await PublishAssertCommitted(w, w.A, attachment, d.Page, d.Configuration, Chunks("attached"))).Value;
        var kept = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("page"))).Value;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, d.Page));

        var collected = await AssertCollectedPastTheMinimumAge(w, [w.A], g.Generation);
        Assert.DoesNotContain(kept.Generation, collected);
    }

    [Fact]
    public async Task An_attachments_deletion_starts_the_minimum_age_of_its_generations()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w);
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, d.Page, "notes.txt", "bytes"))).Value;
        var g = (await PublishAssertCommitted(w, w.A, attachment, d.Page, d.Configuration, Chunks("attached"))).Value;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, attachment));

        await AssertCollectedPastTheMinimumAge(w, [w.A], g.Generation);
    }

    [Fact]
    public async Task A_higher_ranked_generation_published_starts_the_minimum_age_of_the_one_it_replaces()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("old"))).Value;
        var g2 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("new"), extractor: 2)).Value;
        await w.Settle();

        var collected = await AssertCollectedPastTheMinimumAge(w, [w.A, w.B], g1.Generation);
        Assert.DoesNotContain(g2.Generation, collected);
    }

    [Fact]
    public async Task A_change_of_the_active_configuration_starts_the_minimum_age_of_the_generation_it_deselects()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w);
        var other = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 300, 500, 30)))).Value;
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("active"))).Value;
        var g2 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, other, Chunks("other"))).Value;
        await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, SettingKeys.ActiveChunkingConfigurationId, other.Id.ToString()));

        var collected = await AssertCollectedPastTheMinimumAge(w, [w.A], g1.Generation);
        Assert.DoesNotContain(g2.Generation, collected);
    }

    // g1 is embedded and stays semantically active while g2, ranked higher, is not; once A embeds g2,
    // locally, and B receives that set, g1 stops being active at each.
    [Fact]
    public async Task A_higher_ranked_generation_embedded_starts_the_minimum_age_of_the_one_it_replaces_where_embedded_and_where_received()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("old"))).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g1.Generation, d.Space);
        var g2 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("new"), extractor: 2)).Value;
        await w.Settle();
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g2.Generation, d.Space);
        await w.Settle();

        await AssertCollectedPastTheMinimumAge(w, [w.A, w.B], g1.Generation);
    }

    // g1 stays semantically active by its vectors until the reconciler removes them, the project now
    // allowing no profile; it stops being active then.
    [Fact]
    public async Task The_reconcilers_removal_of_a_generations_vectors_starts_its_minimum_age()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("old"))).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g1.Generation, d.Space);
        await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("new"), extractor: 2);
        await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(d.Project) { IsRestricted = true }));
        var reconciled = await w.RunJob(w.A, SiteJob.EmbeddingReconciler);
        AssertSetup(reconciled.VectorsRemoved.Contains(new SourceInSpace(d.Revision, d.Space)), "the reconciler to remove g1's vectors");

        await AssertCollectedPastTheMinimumAge(w, [w.A], g1.Generation);
    }

    // ---- Helpers -------------------------------------------------------------------------------

    /// <summary>
    /// The minimum age passes on every clock and collection runs at each of the instances: the
    /// generation's chunks go there. Returns what the first collected.
    /// </summary>
    private static async Task<ValueList<EntityRef>> AssertCollectedPastTheMinimumAge(SpecWorld w, SiteRef[] at, EntityRef generation)
    {
        await w.Elapse(PastMinimumAge);
        ValueList<EntityRef>? first = null;
        foreach (var site in at)
        {
            var collected = (await w.RunJob(site, SiteJob.ChunkCollection)).GenerationsCollected;
            first ??= collected;
            Assert.True(
                collected.Contains(generation),
                $"G-6: {site} collects {generation}, inactive since the trigger, once the minimum age has passed since then.");
            await AssertChunksNotHeld(w, site, generation, "G-6: collected past the minimum age.");
        }

        return first!;
    }

    /// <summary>
    /// g = "X" of r1 at A, settled; B embeds g (e); cut. r2 at A supersedes r1, and A collects g's
    /// chunks past the minimum age; with <paramref name="collectAtB"/>, r3 at B does the same there.
    /// Each expunges its new revision, so r1 is current again and g its lexically active generation.
    /// Healed, A pulls B's stream through e, which waits for g's chunks, unless
    /// <paramref name="pullTheSet"/> is false.
    /// </summary>
    private static async Task<(DerivedWorld World, GenerationPublished Generation, ChangeRef Set)> WaitingForCollectedChunksAtA(
        SpecWorld w, bool collectAtB, bool pullTheSet = true)
    {
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"))).Value;
        await w.Settle();
        var e = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g.Generation, d.Space)).Last();
        await w.Cut(w.A, w.B);
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "at A"))).Value;
        EntityRef? r3 = collectAtB ? (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, d.Page, d.Revision, "at B"))).Value : null;
        await w.Elapse(PastMinimumAge);
        await w.RunJob(w.A, SiteJob.ChunkCollection);
        if (collectAtB)
        {
            await w.RunJob(w.B, SiteJob.EmbeddingReconciler);
            await w.RunJob(w.B, SiteJob.ChunkCollection);
            await AssertChunksNotHeld(w, w.B, g.Generation, "Setup: B collects g's chunks.");
        }

        await AssertChunksNotHeld(w, w.A, g.Generation, "Setup: A collects g's chunks.");
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r2), "removed at A"));
        if (r3 is { } atB)
        {
            await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(atB), "removed at B"));
        }

        await w.Heal(w.A, w.B);
        if (pullTheSet)
        {
            (await w.PullThrough(w.A, w.B, e)).Got(e).AssertBuffered(BufferReason.AwaitingGeneration, "B's set of g at A, which lacks g's chunks");
        }

        return (d, g, e);
    }
}
