using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// What a source is embeddable in (G-5) and which of its generations is lexically active (P-8), as
// the projection, step 4 of D-4 and the reconciler read them.
public sealed class DerivedEmbeddabilityTests
{
    // P-8 (pins the chunker version's rank): with the configuration and the extractor version
    // equal, the higher chunker version ranks higher, whatever the order of publication.
    [Fact]
    public async Task The_chunker_version_ranks_whatever_the_order_of_publication()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        foreach (var (low, high, highFirst) in new[] { (1, 2, true), (1, 2, false), (2, 3, true), (1, 3, false) })
        {
            var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, d.Project, $"Page {low}{high}{highFirst}", "Text"))).Value;
            GenerationPublished? expected = null;
            foreach (var chunker in highFirst ? new[] { high, low } : [low, high])
            {
                var published = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, d.Configuration, Chunks($"text {chunker}"), extractor: 1, chunker: chunker)).Value;
                if (chunker == high)
                {
                    expected = published;
                }
            }

            Assert.Equal(expected!.Generation, (await w.Projections(w.A)).Sources[page.Revision.Id].LexicallyActiveGeneration);
        }
    }

    // G-5 and P-6 (pins a deleted project's sources as not live, at step 4, in the projection and at
    // the reconciler): A deletes the project of a page with an attachment and of a document; B's sets
    // of their generations arrive at A and are discarded at step 4; no source is live or embeddable;
    // the reconciler removes the vectors A held of them.
    [Fact]
    public async Task A_deleted_projects_sources_are_not_live_and_not_embeddable_and_lose_their_vectors()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, d.Page, "notes.txt", "notes"))).Value;
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, d.Project, "Doc", "doc.txt", "doc"))).Value;
        var sources = new[] { (Source: d.Revision, Root: d.Page), (Source: attachment, Root: d.Page), (Source: document.Version, Root: document.Document) };
        var generations = new List<GenerationPublished>();
        foreach (var (source, root) in sources)
        {
            generations.Add((await PublishAssertCommitted(w, w.A, source, root, d.Configuration, Chunks($"text of {source.Id}"))).Value);
        }

        await w.Settle();
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, generations[0].Generation, d.Space);
        await w.Cut(w.A, w.B);
        var sets = new List<ChangeRef>();
        for (var i = 0; i < sources.Length; i++)
        {
            sets.Add((await EmbedAssertCommitted(w, w.B, sources[i].Source, sources[i].Root, generations[i].Generation, d.Space)).Last());
        }

        await w.ActAssertCommitted(new Delete(w.A, w.Admin, d.Project));
        await w.Heal(w.A, w.B);
        var report = await w.Pull(w.A, w.B);
        foreach (var set in sets)
        {
            report.Got(set).AssertDisposition(ChangeDisposition.Discarded(4), "B's set of a source whose project A deleted");
        }

        foreach (var (source, _) in sources)
        {
            var projection = (await w.Projections(w.A)).Sources[source.Id];
            Assert.False(projection.IsLive, $"P-6: {source} is not live once its project is deleted");
            Assert.Empty(projection.EmbeddableIn);
        }

        var job = await w.RunJob(w.A, SiteJob.EmbeddingReconciler);
        Assert.Contains(job.VectorsRemoved, r => r.Source == d.Revision);
        Assert.Empty(await VectorsOf(w, w.A, d.Space, generations[0].OutputHash));
    }

    // G-5 (pins the reconciler's reading of liveness): the reconciler removes the vectors of a
    // source whose page is deleted.
    [Fact]
    public async Task The_reconciler_removes_the_vectors_of_a_deleted_pages_revision()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("text"))).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g.Generation, d.Space);
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, d.Page));
        var job = await w.RunJob(w.A, SiteJob.EmbeddingReconciler);
        Assert.Contains(job.VectorsRemoved, r => r.Source == d.Revision);
        Assert.Empty(await VectorsOf(w, w.A, d.Space, g.OutputHash));
    }

    // Finding 153 (seed 2896; G-5, decision 80): a source is embeddable only where "its lexically
    // active generation (P-8) has at least one chunk", whichever generation a set is of. A, which
    // serves the space, publishes g1 of r with chunks; B publishes g2 of r with none under a higher
    // extractor version, so g2 is lexically active once settled. A's publication of vectors of g1,
    // whose chunks it holds, is refused as invalid and writes nothing. Without g2 it commits.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_local_publication_is_refused_while_the_lexically_active_generation_is_empty(bool emptyAbove)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("chunk one", "chunk two"))).Value;
        if (emptyAbove)
        {
            await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks(), extractor: 2, chunker: 2);
        }

        await w.Settle();
        AssertSetup((await w.Projections(w.A)).Sources[d.Revision.Id] is { IsCurrent: true, IsLive: true }, "r current and live at A");
        await AssertChunksHeld(w, w.A, g1.Generation, g1.OutputHash);

        var published = await w.Act(new PublishEmbeddings(w.A, w.Jobs, d.Revision, d.Page, g1.Generation, d.Space));

        if (emptyAbove)
        {
            Assert.Empty((await w.Projections(w.A)).Sources[d.Revision.Id].EmbeddableIn);
            published.AssertRefused(RefusalKind.Invalid);
            Assert.Empty(await VectorsOf(w, w.A, d.Space, g1.OutputHash));
        }
        else
        {
            published.AssertCommitted();
            Assert.NotEmpty(await VectorsOf(w, w.A, d.Space, g1.OutputHash));
        }
    }

    // The other door (D-4 step 4, decision 80): a received set is judged at step 4 on the source's
    // currency, liveness and policy only, so the empty generation above it does not discard it there.
    // B, serving the space, holds g1's chunks, then publishes the empty g2 while cut off; A, which
    // has not seen g2, embeds g1. Healed, B applies A's set at step 6 on the chunks it holds, and its
    // reconciler then removes the vectors of a source that is not embeddable (G-7).
    [Fact]
    public async Task A_received_set_is_applied_on_the_chunks_held_and_the_reconciler_removes_it_while_the_lexically_active_generation_is_empty()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("chunk one", "chunk two"))).Value;
        await w.Settle();
        await AssertChunksHeld(w, w.B, g1.Generation, g1.OutputHash);
        await w.Cut(w.A, w.B);
        await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks(), extractor: 2, chunker: 2);
        var set = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g1.Generation, d.Space)).Last();
        await w.Heal(w.A, w.B);
        await w.Pull(w.B, w.A);

        Assert.Empty((await w.Projections(w.B)).Sources[d.Revision.Id].EmbeddableIn);
        Assert.Equal(ChangeDisposition.Applied, await w.Disposition(w.B, set));
        Assert.Contains((await w.RunJob(w.B, SiteJob.EmbeddingReconciler)).VectorsRemoved, r => r.Source == d.Revision);
        Assert.Empty(await VectorsOf(w, w.B, d.Space, g1.OutputHash));
    }
}
