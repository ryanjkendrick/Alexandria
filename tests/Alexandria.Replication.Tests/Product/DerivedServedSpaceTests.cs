using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// A site keeps no vectors in a space that is neither active nor warming there (G-6; decision 44):
// such a space makes no generation semantically active, the reconciler removes its vectors, and
// the chunks they kept go by the usual ages.
public sealed class DerivedServedSpaceTests
{
    private static readonly TimeSpan PastMinimumAge = TimeSpan.FromDays(91);

    // Decision 44 (G-6): a space neither active nor warming at a site makes no generation
    // semantically active there. After a cut-over from s to s2, the vectors in s go at the
    // reconciler's next run, and g1, whose vectors in s alone kept it active, loses its chunks at
    // collection past the minimum age.
    [Fact]
    public async Task After_a_cut_over_the_vectors_in_the_retired_space_go_at_the_reconciler_and_the_chunks_they_kept_at_collection()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var (s2, profile2) = await CreateSpaceAssertCommitted(w, w.A, OtherSpaceSpec, "Other embedding");
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("old"))).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g1.Generation, d.Space);
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, s2, profile2, EmbeddingSpaceRole.Warming));
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g1.Generation, s2);
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, s2, profile2, EmbeddingSpaceRole.Active));
        var g2 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("new"), extractor: 2)).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g2.Generation, s2);

        var reconciled = await w.RunJob(w.A, SiteJob.EmbeddingReconciler);
        Assert.Contains(new SourceInSpace(d.Revision, d.Space), reconciled.VectorsRemoved);
        Assert.DoesNotContain((await w.Derived(w.A)).Embeddings.Values, v => v.Space == d.Space);
        Assert.DoesNotContain(new SourceInSpace(d.Revision, d.Space), (await w.Derived(w.A)).SemanticallyActive.Keys);

        await w.Elapse(PastMinimumAge);
        var collected = await w.RunJob(w.A, SiteJob.ChunkCollection);
        Assert.Contains(g1.Generation, collected.GenerationsCollected);
        await AssertChunksNotHeld(w, w.A, g1.Generation, "G-6: past the minimum age, a generation active by a space no longer served loses its chunks.");
        Assert.DoesNotContain(g2.Generation, collected.GenerationsCollected);
    }

    // Decision 44 (G-6): the minimum age of a generation that only a retired space kept active runs
    // from the change of role itself, which notes every source, not from the next job to look.
    [Fact]
    public async Task A_change_of_a_spaces_role_starts_the_minimum_age_of_the_generation_it_alone_kept_active()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var (s2, profile2) = await CreateSpaceAssertCommitted(w, w.A, OtherSpaceSpec, "Other embedding");
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("old"))).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g1.Generation, d.Space);
        var g2 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("new"), extractor: 2)).Value;
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, s2, profile2, EmbeddingSpaceRole.Warming));
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g2.Generation, s2);
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, s2, profile2, EmbeddingSpaceRole.Active));

        await w.Elapse(PastMinimumAge);
        var collected = await w.RunJob(w.A, SiteJob.ChunkCollection);
        Assert.Contains(g1.Generation, collected.GenerationsCollected);
        Assert.DoesNotContain(g2.Generation, collected.GenerationsCollected);
    }
}
