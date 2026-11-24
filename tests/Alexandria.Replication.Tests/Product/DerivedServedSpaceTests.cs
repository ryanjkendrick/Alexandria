using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// A site keeps no vectors in a space that is neither active nor warming there (G-6; decision 44):
// such a space makes no generation semantically active, the reconciler removes its vectors, and
// the chunks they kept go by the usual ages. A site that has never been given a role for any
// space, as a seeded site before its roles are set, has not yet been told what it serves: it
// removes nothing on that ground, and the vectors its seed carried wait for the role. A site that
// retires its only space has been told, and keeps nothing in it.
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

    // Decision 44 (G-6): a seeded site serves no space until told, and has not yet been told what it
    // serves: its reconciler, run before the roles are set, removes none of the vectors the seed
    // carried; once the space is made active there, they are the semantically active generation's,
    // and nothing is queued for their source.
    [Fact]
    public async Task A_seeded_site_keeps_the_vectors_its_seed_carried_until_it_is_told_what_it_serves()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("one", "two"))).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g.Generation, d.Space);
        var b2 = await SeededFromA(w);
        AssertSetup((await w.Derived(b2)).Spaces.Values.All(s => s.Role == EmbeddingSpaceRole.Retired), "the seeded site to serve no space");

        var untold = await w.RunJob(b2, SiteJob.EmbeddingReconciler);
        Assert.Empty(untold.VectorsRemoved);
        Assert.Empty(untold.QueuedForLocalEmbedding);
        Assert.Equal(2, (await VectorsOf(w, b2, d.Space, g.OutputHash)).Count);

        await w.ActAssertCommitted(new SetEmbeddingRole(b2, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Active));
        Assert.True(
            (await w.Derived(b2)).SemanticallyActive.TryGetValue(new SourceInSpace(d.Revision, d.Space), out var active) && active == g.Generation,
            "G-6: the vectors the seed carried make its generation the semantically active one once the space is active.");
        var told = await w.RunJob(b2, SiteJob.EmbeddingReconciler);
        Assert.Empty(told.VectorsRemoved);
        Assert.DoesNotContain(told.QueuedForLocalEmbedding, q => q.Source == d.Revision);
        Assert.Equal(2, (await VectorsOf(w, b2, d.Space, g.OutputHash)).Count);
    }

    // Decision 44 (G-6): a seeded site holding the vectors its seed carried in two spaces keeps both
    // until it is told what it serves; made active for one, it loses the other's at the
    // reconciler's next run.
    [Fact]
    public async Task A_seeded_site_given_a_role_for_one_space_loses_the_vectors_of_the_other_at_the_next_reconciler_run()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var (s2, profile2) = await CreateSpaceAssertCommitted(w, w.A, OtherSpaceSpec, "Other embedding");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, s2, profile2, EmbeddingSpaceRole.Warming));
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("one", "two"))).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g.Generation, d.Space);
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g.Generation, s2);
        var b2 = await SeededFromA(w);

        var untold = await w.RunJob(b2, SiteJob.EmbeddingReconciler);
        Assert.Empty(untold.VectorsRemoved);
        Assert.Equal(2, (await VectorsOf(w, b2, d.Space, g.OutputHash)).Count);
        Assert.Equal(2, (await VectorsOf(w, b2, s2, g.OutputHash)).Count);

        await w.ActAssertCommitted(new SetEmbeddingRole(b2, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Active));
        var told = await w.RunJob(b2, SiteJob.EmbeddingReconciler);
        Assert.Equal([new SourceInSpace(d.Revision, s2)], told.VectorsRemoved);
        Assert.Empty(await VectorsOf(w, b2, s2, g.OutputHash));
        Assert.Equal(2, (await VectorsOf(w, b2, d.Space, g.OutputHash)).Count);
    }

    // Decision 44 (G-6): the first role a seeded site is given is a change of role like any other, and
    // starts the minimum age of a generation that only the vectors of another space kept active. B,
    // seeded with g1's vectors in s2, publishes g2 above it; made active for s only, B collects g1
    // past the minimum age with no job run in between.
    [Fact]
    public async Task The_first_role_a_seeded_site_is_given_starts_the_minimum_age_of_a_generation_only_another_space_kept_active()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var (s2, profile2) = await CreateSpaceAssertCommitted(w, w.A, OtherSpaceSpec, "Other embedding");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, s2, profile2, EmbeddingSpaceRole.Warming));
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("old"))).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g1.Generation, s2);
        var b2 = await SeededFromA(w);
        var g2 = (await PublishAssertCommitted(w, b2, d.Revision, d.Page, d.Configuration, Chunks("new"), extractor: 2)).Value;

        await w.ActAssertCommitted(new SetEmbeddingRole(b2, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Active));
        await w.Elapse(PastMinimumAge);
        var collected = await w.RunJob(b2, SiteJob.ChunkCollection);
        Assert.Contains(g1.Generation, collected.GenerationsCollected);
        Assert.DoesNotContain(g2.Generation, collected.GenerationsCollected);
    }

    // Decision 44 (G-6; pins a warming space as served): the vectors in a space warming here are kept
    // by the reconciler, and make their generation semantically active there.
    [Fact]
    public async Task A_warming_spaces_vectors_are_kept_and_make_their_generation_semantically_active()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var (s2, profile2) = await CreateSpaceAssertCommitted(w, w.A, OtherSpaceSpec, "Other embedding");
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("text"))).Value;
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, s2, profile2, EmbeddingSpaceRole.Warming));
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g.Generation, s2);
        var reconciled = await w.RunJob(w.A, SiteJob.EmbeddingReconciler);
        Assert.DoesNotContain(new SourceInSpace(d.Revision, s2), reconciled.VectorsRemoved);
        Assert.NotEmpty(await VectorsOf(w, w.A, s2, g.OutputHash));
        Assert.Contains(new SourceInSpace(d.Revision, s2), (await w.Derived(w.A)).SemanticallyActive.Keys);
    }

    // Decision 44 (G-6): told is holding any role row, a retired one included. A site that retires
    // its only space loses that space's vectors at the reconciler's next run, and the chunks they
    // alone kept active go at collection past the minimum age.
    [Fact]
    public async Task A_site_that_retires_its_only_space_loses_its_vectors_at_the_next_reconciler_run_and_their_chunks_by_the_usual_ages()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("old"))).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g1.Generation, d.Space);
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Retired));
        var g2 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("new"), extractor: 2)).Value;

        var reconciled = await w.RunJob(w.A, SiteJob.EmbeddingReconciler);
        Assert.Contains(new SourceInSpace(d.Revision, d.Space), reconciled.VectorsRemoved);
        Assert.DoesNotContain((await w.Derived(w.A)).Embeddings.Values, v => v.Space == d.Space);
        Assert.DoesNotContain(new SourceInSpace(d.Revision, d.Space), (await w.Derived(w.A)).SemanticallyActive.Keys);

        await w.Elapse(PastMinimumAge);
        var collected = await w.RunJob(w.A, SiteJob.ChunkCollection);
        Assert.Contains(g1.Generation, collected.GenerationsCollected);
        Assert.DoesNotContain(g2.Generation, collected.GenerationsCollected);
    }

    // Decision 44 (G-6): retiring the only space is a change of role like any other, and starts the
    // minimum age of the generation its vectors alone kept active: g1, embedded there and ranked
    // below g2, is collected past the minimum age with no job run in between.
    [Fact]
    public async Task Retiring_the_only_space_starts_the_minimum_age_of_the_generation_it_alone_kept_active()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("old"))).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g1.Generation, d.Space);
        var g2 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("new"), extractor: 2)).Value;
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Retired));

        await w.Elapse(PastMinimumAge);
        var collected = await w.RunJob(w.A, SiteJob.ChunkCollection);
        Assert.Contains(g1.Generation, collected.GenerationsCollected);
        Assert.DoesNotContain(g2.Generation, collected.GenerationsCollected);
    }

    /// <summary>B rebuilt from a seed of A, opened; it serves no space until told.</summary>
    private static async Task<SiteRef> SeededFromA(SpecWorld w)
    {
        var seeded = await w.SeedFrom(w.A, w.B);
        if (seeded.Step != RestoreStep.Open)
        {
            await w.CompleteAssertOpen(seeded.Instance, w.A);
        }

        return seeded.Instance;
    }
}
