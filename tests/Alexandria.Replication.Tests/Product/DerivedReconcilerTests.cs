using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// What the embedding reconciler queues for local embedding (G-7), and when it waits for the origin
// of a source instead.
public sealed class DerivedReconcilerTests
{
    // G-7 (pins the timeout for an origin out of reach): an origin out of reach for longer than the
    // timeout is not waited for, even within the grace period. A, r's origin, serves the space; cut
    // off for two hours, B derives r itself, so it has held the generation only now; B's reconciler
    // queues r at once.
    [Fact]
    public async Task An_origin_out_of_reach_past_the_timeout_is_not_waited_for()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        await w.Cut(w.A, w.B);
        await w.Elapse(TimeSpan.FromHours(2));
        await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("text"));
        var job = await w.RunJob(w.B, SiteJob.EmbeddingReconciler);
        Assert.Contains(job.QueuedForLocalEmbedding, q => q.Source == d.Revision);
    }

    // G-7 (pins the origin's hint of the spaces it serves): a site does not wait for an origin that
    // does not serve the space, even within the grace period and with the origin in reach.
    [Fact]
    public async Task No_site_waits_for_an_origin_that_does_not_serve_the_space()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.B);
        await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("text"));
        await w.Settle();
        Assert.Contains((await w.RunJob(w.B, SiteJob.EmbeddingReconciler)).QueuedForLocalEmbedding, q => q.Source == d.Revision);
    }

    // G-7 (pins the reconciler's two conditions to queue): it queues neither a source already fully
    // embedded in the space nor one that is not embeddable, its page deleted.
    [Fact]
    public async Task The_reconciler_queues_only_embeddable_sources_not_yet_fully_embedded()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("text"))).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g.Generation, d.Space);
        Assert.DoesNotContain((await w.RunJob(w.A, SiteJob.EmbeddingReconciler)).QueuedForLocalEmbedding, q => q.Source == d.Revision);
        var other = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, d.Project, "Other", "Text"))).Value;
        await PublishAssertCommitted(w, w.A, other.Revision, other.Page, d.Configuration, Chunks("other"));
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, other.Page));
        Assert.DoesNotContain((await w.RunJob(w.A, SiteJob.EmbeddingReconciler)).QueuedForLocalEmbedding, q => q.Source == other.Revision);
    }

    // Finding 152 (seed 1530; G-7, decision 79): "The reconciler queues a source only where the site
    // holds the chunks of its lexically active generation." g of r1, A's, is settled; B, which serves
    // the space (A does not, so B waits for no one), supersedes r1 with r2 and collects g's chunks past
    // the minimum age; an expunge of r2 makes r1 current again, with g its lexically active generation
    // and no chunks of it at B. B's reconciler queues nothing for r1, and nothing is left in the queue,
    // with or without an entry from a pass made before the collection.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_reconciler_queues_nothing_for_a_source_whose_lexically_active_chunks_the_site_does_not_hold(bool queuedBefore)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.B);
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("chunk ex"))).Value;
        await w.Settle();
        if (queuedBefore)
        {
            AssertSetup((await w.RunJob(w.B, SiteJob.EmbeddingReconciler)).QueuedForLocalEmbedding.Contains(new SourceInSpace(d.Revision, d.Space)), "B to queue r1 while it holds g's chunks");
        }

        var r2 = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, d.Page, d.Revision, "at B"))).Value;
        await w.Elapse(TimeSpan.FromDays(91));
        AssertSetup((await w.RunJob(w.B, SiteJob.ChunkCollection)).GenerationsCollected.Contains(g.Generation), "B to collect g's chunks");
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(r2), "removed"));

        var job = await w.RunJob(w.B, SiteJob.EmbeddingReconciler);

        Assert.DoesNotContain(new SourceInSpace(d.Revision, d.Space), job.QueuedForLocalEmbedding);
        Assert.DoesNotContain((await w.Derived(w.B)).DueForLocalEmbedding, q => q.Source == d.Revision);
    }

    // The same history without the collection: B holds g's chunks, and its reconciler queues r1.
    [Fact]
    public async Task The_reconciler_queues_a_source_current_again_whose_lexically_active_chunks_the_site_holds()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.B);
        await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("chunk ex"));
        await w.Settle();
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, d.Page, d.Revision, "at B"))).Value;
        await w.Elapse(TimeSpan.FromDays(91));
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(r2), "removed"));

        var job = await w.RunJob(w.B, SiteJob.EmbeddingReconciler);

        Assert.Contains(new SourceInSpace(d.Revision, d.Space), job.QueuedForLocalEmbedding);
    }
}
