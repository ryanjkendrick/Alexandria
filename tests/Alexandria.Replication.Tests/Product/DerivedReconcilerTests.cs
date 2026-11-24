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
}
