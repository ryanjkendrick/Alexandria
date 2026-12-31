using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// What takes an entry off the reconciler's queue for local embedding between two passes (G-7;
// decisions 78 and 158): "An entry names a source and a space and no generation: it asks for the
// vectors, in that space, of the generation that is the source's lexically active one (P-8) when
// they are published." Each history has the same source queued in a second space as well, which no
// publication in the first touches.
public sealed class DerivedQueueTests
{
    // Decision 158 (a), G-7: "the site's own publication of the vectors the entry asked for". Two
    // generations of r are held at A, the second lexically active when the pass queues r. A publishes
    // vectors of the first, which D-4 applies while the second has none: nothing the entry asked for,
    // so it stays. A's vectors of the second then take it off.
    [Fact]
    public async Task Vectors_of_a_generation_that_was_not_active_at_the_pass_leave_the_entry()
    {
        await using var w = await SpecWorld.TwoSites();
        var q = await Create(w);
        var second = await Second(w, q, "version");
        await QueuedInBoth(w, q);

        await EmbedAssertCommitted(w, w.A, q.World.Revision, q.World.Page, q.First.Generation, q.World.Space);
        AssertSetup((await VectorsOf(w, w.A, q.World.Space, q.First.OutputHash)).Count != 0, "the first generation's vectors to be stored");
        Assert.Equal([q.InSpace, q.InOther], await Due(w, w.A, q));

        await EmbedAssertCommitted(w, w.A, q.World.Revision, q.World.Page, second.Generation, q.World.Space);
        Assert.Equal([q.InOther], await Due(w, w.A, q));
    }

    // Decision 158 (b) and (c), G-7: "Where another generation becomes that between two passes the
    // entry stays; the site's own vectors of the new one take it off, and those of the one before take
    // nothing off." The first is lexically active at the pass, and the second becomes so after it, by
    // its higher version or by the active configuration (P-8): that alone takes nothing off, nor do
    // A's vectors of the first; A's vectors of the second do, in their own space. D-4 (step 5) allows
    // the two publications in this order alone. The last two rows publish the second's alone.
    [Theory]
    [InlineData("version", true)]
    [InlineData("configuration", true)]
    [InlineData("version", false)]
    [InlineData("configuration", false)]
    public async Task Vectors_of_the_generation_active_at_their_publication_take_the_entry_off(string by, bool firstBefore)
    {
        await using var w = await SpecWorld.TwoSites();
        var q = await Create(w);
        await QueuedInBoth(w, q);
        var second = await Second(w, q, by);
        Assert.Equal([q.InSpace, q.InOther], await Due(w, w.A, q));

        if (firstBefore)
        {
            await EmbedAssertCommitted(w, w.A, q.World.Revision, q.World.Page, q.First.Generation, q.World.Space);
            AssertSetup((await VectorsOf(w, w.A, q.World.Space, q.First.OutputHash)).Count != 0, "the first generation's vectors to be stored");
            Assert.Equal([q.InSpace, q.InOther], await Due(w, w.A, q));
        }

        await EmbedAssertCommitted(w, w.A, q.World.Revision, q.World.Page, second.Generation, q.World.Space);
        Assert.Equal([q.InOther], await Due(w, w.A, q));
    }

    // Decision 78, G-7: "Vectors received from another site meanwhile leave the entry to the next
    // pass, which finds them." B queues r, whose origin A it has not reached within the timeout, and
    // then receives A's vectors of the generation that is lexically active at B.
    [Fact]
    public async Task Vectors_received_from_the_other_site_leave_the_entry_to_the_next_pass()
    {
        await using var w = await SpecWorld.TwoSites();
        var q = await Create(w);
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.Elapse(TimeSpan.FromHours(2));
        await w.RunJob(w.B, SiteJob.EmbeddingReconciler);
        AssertSetup((await Due(w, w.B, q)).SequenceEqual([q.InSpace, q.InOther]), "B to queue r in both spaces");
        await w.Heal(w.A, w.B);
        await EmbedAssertCommitted(w, w.A, q.World.Revision, q.World.Page, q.First.Generation, q.World.Space);

        await w.Settle();

        AssertSetup((await VectorsOf(w, w.B, q.World.Space, q.First.OutputHash)).Count != 0, "B to hold A's vectors");
        Assert.Equal([q.InSpace, q.InOther], await Due(w, w.B, q));
        await w.RunJob(w.B, SiteJob.EmbeddingReconciler);
        Assert.DoesNotContain(q.InSpace, await Due(w, w.B, q));
    }

    // Decision 78, G-7: "the purge of its source, after which there is nothing to embed": it takes the
    // source's entries off in every space, and no other source's.
    [Fact]
    public async Task The_purge_of_its_source_takes_the_entry_off_in_every_space()
    {
        await using var w = await SpecWorld.TwoSites();
        var q = await Create(w);
        var other = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, q.World.Project, "Other", "Text"))).Value;
        await PublishAssertCommitted(w, w.A, other.Revision, other.Page, q.World.Configuration, Chunks("other"));
        await QueuedInBoth(w, q);

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(q.World.Page), "removed"));

        Assert.Empty(await Due(w, w.A, q));
        var left = (await w.Derived(w.A)).DueForLocalEmbedding;
        Assert.Contains(new SourceInSpace(other.Revision, q.World.Space), left);
        Assert.Contains(new SourceInSpace(other.Revision, q.Other), left);
    }

    /// <summary>A source r of A's with one generation, and two spaces both sites serve, one active and one warming.</summary>
    private static async Task<Queued> Create(SpecWorld w)
    {
        var world = await CreateAssertCommitted(w, w.A, w.B);
        var (other, profile) = await CreateSpaceAssertCommitted(w, w.A, OtherSpaceSpec, "Other embedding");
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            await w.ActAssertCommitted(new SetEmbeddingRole(site, w.Admin, other, profile, EmbeddingSpaceRole.Warming));
        }

        var first = (await PublishAssertCommitted(w, w.A, world.Revision, world.Page, world.Configuration, Chunks("first text"))).Value;
        await w.Settle();
        return new Queued(world, other, first);
    }

    /// <summary>
    /// A second generation of r at A that is lexically active once this returns: of a higher version,
    /// or of a second configuration that is made the active one afterwards.
    /// </summary>
    private static async Task<GenerationPublished> Second(SpecWorld w, Queued q, string by)
    {
        GenerationPublished second;
        if (by == "version")
        {
            second = (await PublishAssertCommitted(w, w.A, q.World.Revision, q.World.Page, q.World.Configuration, Chunks("second text"), extractor: 2)).Value;
        }
        else
        {
            var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings with { TargetTokens = 100 }))).Value;
            second = (await PublishAssertCommitted(w, w.A, q.World.Revision, q.World.Page, configuration, Chunks("second text"))).Value;
            await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, SettingKeys.ActiveChunkingConfigurationId, configuration.Id.ToString()));
        }

        AssertSetup(second.Generation != q.First.Generation, "a generation of its own");
        AssertSetup((await w.Projections(w.A)).Sources[q.World.Revision.Id].LexicallyActiveGeneration == second.Generation, "the second generation to be lexically active");
        return second;
    }

    private static async Task QueuedInBoth(SpecWorld w, Queued q)
    {
        await w.RunJob(w.A, SiteJob.EmbeddingReconciler);
        AssertSetup((await Due(w, w.A, q)).SequenceEqual([q.InSpace, q.InOther]), "A to queue r in both spaces");
    }

    /// <summary>The entries of r, that of the first space before that of the second.</summary>
    private static async Task<IReadOnlyList<SourceInSpace>> Due(SpecWorld w, SiteRef site, Queued q)
    {
        var due = (await w.Derived(site)).DueForLocalEmbedding.Where(d => d.Source == q.World.Revision).ToList();
        return [.. due.Where(d => d == q.InSpace), .. due.Where(d => d != q.InSpace)];
    }

    private sealed record Queued(
        Alexandria.Replication.Tests.Spec.P0_15.DerivedWorld World, EntityRef Other, GenerationPublished First)
    {
        public SourceInSpace InSpace => new(World.Revision, World.Space);

        public SourceInSpace InOther => new(World.Revision, Other);
    }
}
