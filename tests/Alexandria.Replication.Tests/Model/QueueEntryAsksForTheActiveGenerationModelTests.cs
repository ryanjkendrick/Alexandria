using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// G-7 (decision 158): "An entry names a source and a space and no generation: it asks for the vectors, in that space, of the generation that is the source's lexically active one (P-8) when they
// are published. Where another generation becomes that between two passes the entry stays; the site's own vectors of the new one take it off, and those of the one before take nothing off." In each
// history B's reconciler has queued A's source in two spaces, and the entry of the second stays whatever B publishes in the first. These tests run on the model alone.
public sealed class QueueEntryAsksForTheActiveGenerationModelTests
{
    // Decision 158 (a): "The second of two generations is lexically active when the pass queues the source, and the site publishes vectors of the first: the entry stays."
    [RuleTheory("G-7", "P-8")]
    [InlineData(Newer.HigherVersion)]
    [InlineData(Newer.ActiveConfiguration)]
    public async Task G7_vectors_of_a_generation_that_was_not_active_at_the_pass_leave_the_entry(Newer newer)
    {
        await using var w = await ModelWorld();
        var h = await FirstGenerationHeldAtB(w, newer);
        var second = await SecondBecomesActive(w, h, newer);
        await QueuedInBothSpaces(w, h);

        await EmbedAssertCommitted(w, w.B, h.Source, h.Root, h.First, h.Space);

        Assert.Equal(h.BothEntries, (await w.Derived(w.B)).DueForLocalEmbedding);
        await EmbedAssertCommitted(w, w.B, h.Source, h.Root, second, h.Space);
        Assert.Equal(h.OtherEntry, (await w.Derived(w.B)).DueForLocalEmbedding);
    }

    // (b): "The first is active at the pass, the second becomes so, and the site publishes vectors of the first: the entry stays." (c): "The same start, and the site publishes vectors of the
    // second: the entry leaves." Vectors of the first come before the second is fully embedded or not at all (D-4, step 5), so that (b) stands before (c), or is left out. The next pass "decides
    // anew": the first space has what it lacked, and the second is queued again.
    [RuleTheory("G-7", "P-8", "D-4")]
    [InlineData(Newer.HigherVersion, true)]
    [InlineData(Newer.HigherVersion, false)]
    [InlineData(Newer.ActiveConfiguration, true)]
    [InlineData(Newer.ActiveConfiguration, false)]
    public async Task G7_where_another_generation_becomes_active_after_the_pass_only_its_vectors_take_the_entry_off(Newer newer, bool theFirstToo)
    {
        await using var w = await ModelWorld();
        var h = await FirstGenerationHeldAtB(w, newer);
        await QueuedInBothSpaces(w, h);
        var second = await SecondBecomesActive(w, h, newer);
        Assert.Equal(h.BothEntries, (await w.Derived(w.B)).DueForLocalEmbedding);
        if (theFirstToo)
        {
            await EmbedAssertCommitted(w, w.B, h.Source, h.Root, h.First, h.Space);
            Assert.Equal(h.BothEntries, (await w.Derived(w.B)).DueForLocalEmbedding);
        }

        await EmbedAssertCommitted(w, w.B, h.Source, h.Root, second, h.Space);

        Assert.Equal(h.OtherEntry, (await w.Derived(w.B)).DueForLocalEmbedding);
        (await w.Act(new PublishEmbeddings(w.B, w.Jobs, h.Source, h.Root, h.First, h.Space) { VectorSeed = 1 })).AssertRefused(RefusalKind.Invalid);
        Assert.Equal(h.OtherEntry, new ValueSet<SourceInSpace>((await w.RunJob(w.B, SiteJob.EmbeddingReconciler)).QueuedForLocalEmbedding));
    }

    // G-7 (decision 78): "Vectors received from another site meanwhile leave the entry to the next pass, which finds them", those of the active generation too, whichever was active at the pass.
    [RuleTheory("G-7")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task G7_vectors_received_from_the_other_site_leave_the_entry_to_the_next_pass(bool ofANewerGeneration)
    {
        await using var w = await ModelWorld();
        var h = await FirstGenerationHeldAtB(w);
        await QueuedInBothSpaces(w, h);
        var active = ofANewerGeneration ? await SecondBecomesActive(w, h, Newer.HigherVersion) : h.First;
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, h.Space, h.Profile, EmbeddingSpaceRole.Active));
        await EmbedAssertCommitted(w, w.A, h.Source, h.Root, active, h.Space);

        await w.Settle();

        var derived = await w.Derived(w.B);
        AssertSetup(derived.SemanticallyActive.TryGetValue(new SourceInSpace(h.Source, h.Space), out var embedded) && embedded == active, "B to hold A's vectors of the active generation");
        Assert.Equal(h.BothEntries, derived.DueForLocalEmbedding);
        await w.RunJob(w.B, SiteJob.EmbeddingReconciler);
        Assert.Equal(h.OtherEntry, (await w.Derived(w.B)).DueForLocalEmbedding);
    }

    // G-7 (decision 78): "the purge of its source, after which there is nothing to embed", takes an entry off at once, in every space: B's own purge, and one that it receives.
    [RuleTheory("G-7", "X-5")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task G7_the_purge_of_the_source_takes_its_entries_off_in_every_space(bool atB)
    {
        await using var w = await ModelWorld();
        var h = await FirstGenerationHeldAtB(w);
        await QueuedInBothSpaces(w, h);

        await w.ActAssertCommitted(new Expunge(atB ? w.B : w.A, w.Admin, ExpungeTarget.Of(h.Root), "purged"));
        if (!atB)
        {
            Assert.Equal(h.BothEntries, (await w.Derived(w.B)).DueForLocalEmbedding);
            (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        }

        Assert.Empty((await w.Derived(w.B)).DueForLocalEmbedding);
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>What makes the second generation the lexically active one (P-8): its publication, at a higher version under the same configuration; or the setting alone, where its configuration becomes the active one again.</summary>
    public enum Newer
    {
        HigherVersion,
        ActiveConfiguration,
    }

    /// <summary>
    /// B serves two spaces, the second as warming (one is active at a time), and A none, so that B waits for nobody. A has written a page and published a generation of it, which is the active one at both sites. Where the second is to become
    /// active by the setting alone, B has published it already, while its configuration was the active one for a time.
    /// </summary>
    private static async Task<History> FirstGenerationHeldAtB(SpecWorld w, Newer newer = Newer.HigherVersion)
    {
        var world = await CreateAssertCommitted(w, w.B);
        var (other, otherProfile) = await CreateSpaceAssertCommitted(w, w.A, OtherSpaceSpec, "Other");
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, other, otherProfile, EmbeddingSpaceRole.Warming));
        var first = (await PublishAssertCommitted(w, w.A, world.Revision, world.Page, world.Configuration, Chunks("first one", "first two"))).Value.Generation;
        await w.Settle();
        var (configuration, second) = (default(EntityRef), default(EntityRef));
        if (newer == Newer.ActiveConfiguration)
        {
            configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.B, w.Admin, Settings with { Overlap = 40 }))).Value;
            await Activate(w, configuration);
            second = (await PublishAssertCommitted(w, w.B, world.Revision, world.Page, configuration, Chunks("second one", "second two"))).Value.Generation;
            await Activate(w, world.Configuration);
            await w.Settle();
        }

        await AssertActiveAtB(w, world.Revision, first);
        return new History(world, first, other, configuration, second);
    }

    private sealed record History(DerivedWorld World, EntityRef First, EntityRef Other, EntityRef OtherConfiguration, EntityRef PublishedBefore)
    {
        public EntityRef Source => World.Revision;

        public EntityRef Root => World.Page;

        public EntityRef Space => World.Space;

        public EntityRef Profile => World.Profile;

        public ValueSet<SourceInSpace> OtherEntry => new([new SourceInSpace(Source, Other)]);

        public ValueSet<SourceInSpace> BothEntries => new([new SourceInSpace(Source, Space), new SourceInSpace(Source, Other)]);
    }

    private static async Task QueuedInBothSpaces(SpecWorld w, History h)
    {
        await w.RunJob(w.B, SiteJob.EmbeddingReconciler);
        AssertSetup((await w.Derived(w.B)).DueForLocalEmbedding.Equals(h.BothEntries), "B's reconciler to queue the source in both spaces");
    }

    private static async Task<EntityRef> SecondBecomesActive(SpecWorld w, History h, Newer newer)
    {
        var second = h.PublishedBefore;
        if (newer == Newer.HigherVersion)
        {
            second = (await PublishAssertCommitted(w, w.B, h.Source, h.Root, h.World.Configuration, Chunks("second one", "second two"), chunker: 2)).Value.Generation;
        }
        else
        {
            await Activate(w, h.OtherConfiguration);
        }

        await AssertActiveAtB(w, h.Source, second);
        await w.Settle();
        return second;
    }

    private static Task Activate(SpecWorld w, EntityRef configuration) =>
        w.ActAssertCommitted(new SetGlobalSetting(w.B, w.Admin, SettingKeys.ActiveChunkingConfigurationId, configuration.Id.ToString()));

    private static async Task AssertActiveAtB(SpecWorld w, EntityRef source, EntityRef generation) =>
        AssertSetup((await w.Projections(w.B)).Sources[source.Id].LexicallyActiveGeneration == generation, $"{generation} to be the lexically active generation at B");

    private static async Task<SpecWorld> ModelWorld() =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
