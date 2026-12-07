using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the eighteenth round of the fuzzer of P0-17 showed wrong, one test for each. These run on the model alone, whichever implementation the run
// selects. The trace each stands for is named at each test.
public sealed class FuzzRoundEighteenModelTests
{
    private static readonly TimeSpan NinetyOneDays = TimeSpan.FromSeconds(7862400);

    // ---- M36: G-6 (decision 70) ---------------------------------------------------------------------------------------------------------

    // The fuzzer's first long run, reduced: a project and a chunking configuration created at A reach B; B creates a page and adds a revision to it, so the first is
    // superseded; B publishes a generation of the first revision with no chunks, committed with the empty output's hash; 91 days pass and a site runs the chunk collection,
    // at the origin B, or at A once the generation has replicated there. "A generation whose output is empty is never collected: it has no chunk to remove, and a site that
    // holds its empty chunk set goes on holding it" (G-6, decision 70): the outcome names no generation, and the empty set stays held as it was, under the empty output's
    // hash, with no removal recorded. With one chunk in place of none the generation is collected at either site, its chunks no longer held. The model collected the empty
    // generation as any other, and showed its chunk set absent.
    [RuleTheory("G-6", "K-2", "K-3")]
    [InlineData("at the origin", 0)]
    [InlineData("at the origin", 1)]
    [InlineData("at the other site", 0)]
    [InlineData("at the other site", 1)]
    public async Task M36_a_generation_whose_output_is_empty_is_never_collected(string at, int chunks)
    {
        await using var w = await ModelWorld();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value!;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("cl100k", 200, 400, 20)))).Value;
        await w.Settle();
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page r73", "revision 73"))).Value;
        await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page.Page, page.Revision, "revision 75"));
        var published = (await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, chunks == 0 ? Chunks() : Chunks("chunk one"))).Value;
        AssertSetup(published.ChunksStored && (chunks == 0) == (published.OutputHash == GenerationOutput.EmptyOutputHash), "the generation committed with its chunks stored, under the empty output's hash where it has none");
        var site = at == "at the origin" ? w.B : w.A;
        await w.Settle();
        await AssertChunksHeld(w, site, published.Generation, published.OutputHash);
        await w.Elapse(NinetyOneDays);
        var before = (await w.Derived(site)).Generations[published.Generation.Id];
        var removed = (await w.Removals(site)).Count;

        var collected = await w.RunJob(site, SiteJob.ChunkCollection);

        if (chunks == 0)
        {
            Assert.DoesNotContain(published.Generation, collected.GenerationsCollected);
            Assert.Equal(before, (await w.Derived(site)).Generations[published.Generation.Id]);
            await AssertChunksHeld(w, site, published.Generation, GenerationOutput.EmptyOutputHash);
            Assert.Equal(removed, (await w.Removals(site)).Count);
        }
        else
        {
            Assert.Contains(published.Generation, collected.GenerationsCollected);
            await AssertChunksNotHeld(w, site, published.Generation, "its revision is superseded and the minimum age has passed");
            Assert.Equal(removed + 1, (await w.Removals(site)).Count);
        }
    }

    // One collection at B finds two generations of superseded revisions of B's page: one of the first revision with no chunks, and one of the second with two chunks, which
    // B embedded in the space it serves while that revision was current. Only the second is named and goes, with its two vectors, each removal recorded (decision 55); the
    // empty one stays held as it was. Decision 70 changes nothing else of a collection.
    [RuleFact("G-6", "K-3")]
    public async Task M36_a_collection_names_the_generation_with_chunks_beside_an_empty_one_and_not_the_empty_one()
    {
        await using var w = await ModelWorld();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value!;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("cl100k", 200, 400, 20)))).Value;
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "embedder");
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page r73", "revision 73"))).Value;
        var empty = (await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks())).Value;
        var second = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page.Page, page.Revision, "revision 75"))).Value;
        var withChunks = (await PublishAssertCommitted(w, w.B, second, page.Page, configuration, Chunks("chunk one", "chunk two"))).Value;
        await EmbedAssertCommitted(w, w.B, second, page.Page, withChunks.Generation, space, 2);
        await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page.Page, second, "revision 77"));
        AssertSetup((await VectorsOf(w, w.B, space, withChunks.OutputHash)).Count == 2, "B to hold the second generation's two vectors");
        await w.Elapse(NinetyOneDays);
        var before = (await w.Derived(w.B)).Generations[empty.Generation.Id];
        var removed = (await w.Removals(w.B)).Count(r => r.Cause == RemovalKind.DerivedRows);

        var collected = await w.RunJob(w.B, SiteJob.ChunkCollection);

        Assert.Equal(withChunks.Generation, Assert.Single(collected.GenerationsCollected));
        await AssertChunksNotHeld(w, w.B, withChunks.Generation, "its revision is superseded and the minimum age has passed");
        Assert.Empty(await VectorsOf(w, w.B, space, withChunks.OutputHash));
        Assert.Equal(removed + 4, (await w.Removals(w.B)).Count(r => r.Cause == RemovalKind.DerivedRows));
        Assert.Equal(before, (await w.Derived(w.B)).Generations[empty.Generation.Id]);
        await AssertChunksHeld(w, w.B, empty.Generation, GenerationOutput.EmptyOutputHash);
    }

    // ---- M37: G-6 (decision 71), G-8, X-6 ---------------------------------------------------------------------------------------------------

    // A holds two pages, each with a superseded first revision: one generation of the first page's first revision with no chunks, and one of the second page's with a
    // chunk. B is seeded from A. "A seeded site holds the empty chunk set of every generation its seed gives it whose output is empty, whether or not that generation is
    // lexically active: a seed has no chunk to carry for one" (G-6, decision 71); the generation with a chunk, of a superseded revision, is not carried (decision 55). 91 days
    // later a chunk collection at the seeded site names neither: the first is never collected (decision 70), the second is not held. An expunge there of the first page's
    // current revision makes the older one current again (X-6): its empty generation is held and lexically active, nothing is asked of a peer for it, and no alert of G-8
    // stands. The model held at the import only what the seed carried.
    [RuleFact("G-6", "G-8", "X-6")]
    public async Task M37_a_seeded_site_holds_every_empty_chunk_set_its_seed_gives_it()
    {
        await using var w = await ModelWorld();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value!;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("cl100k", 200, 400, 20)))).Value;
        var emptyPage = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page e1", "empty one"))).Value;
        var empty = (await PublishAssertCommitted(w, w.A, emptyPage.Revision, emptyPage.Page, configuration, Chunks())).Value;
        var newer = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, emptyPage.Page, emptyPage.Revision, "empty two"))).Value;
        var chunkedPage = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page c1", "chunked one"))).Value;
        var chunked = (await PublishAssertCommitted(w, w.A, chunkedPage.Revision, chunkedPage.Page, configuration, Chunks("chunk one"))).Value;
        await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, chunkedPage.Page, chunkedPage.Revision, "chunked two"));
        await w.Settle();
        AssertSetup(empty.OutputHash == GenerationOutput.EmptyOutputHash, "the first generation committed with the empty output's hash");

        var seeded = (await w.SeedFrom(await w.ExportSeed(w.A), w.B)).Instance;

        await AssertChunksHeld(w, seeded, empty.Generation, GenerationOutput.EmptyOutputHash);
        await AssertChunksNotHeld(w, seeded, chunked.Generation, "a seed carries nothing of a superseded revision's generation with chunks");
        await AssertChunksOnlyUnderRecordedHash(w, seeded);

        await w.Elapse(NinetyOneDays);
        Assert.Empty((await w.RunJob(seeded, SiteJob.ChunkCollection)).GenerationsCollected);
        await AssertChunksHeld(w, seeded, empty.Generation, GenerationOutput.EmptyOutputHash);

        await w.ActAssertCommitted(new Expunge(seeded, w.Admin, ExpungeTarget.Of(newer), "reason 37"));

        var held = (await w.Derived(seeded)).Generations[empty.Generation.Id];
        Assert.True(held.ChunksPresent && held.FullTextIndexed, "the older revision's empty generation is held and lexically active");
        Assert.Equal(GenerationOutput.EmptyOutputHash, held.ChunksHash);
        (await w.Report(seeded)).AssertNoActiveAlert(AlertKind.NoChunksWithRecordedHash);
        Assert.Empty((await w.Pull(seeded, w.A)).ChunkSetsObtained);
        (await w.Report(seeded)).AssertNoActiveAlert(AlertKind.NoChunksWithRecordedHash);
    }

    /// <summary>Two sites on the model alone.</summary>
    private static async Task<SpecWorld> ModelWorld() =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
