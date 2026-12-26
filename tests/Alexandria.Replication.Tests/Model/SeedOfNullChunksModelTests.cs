using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.P1A_1;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// What the load of a seed makes of chunks that are null as a whole (G-8, decision 142). They run on the model alone, whichever implementation the run selects.
public sealed class SeedOfNullChunksModelTests
{
    // G-8: "A chunk that is null as a whole names no generation. Where the seed carries no other chunk of its generation, the load treats the generation as one whose exporter did not
    // hold the chunks ...: it is not named, no vector on it is stored, and it is held as one whose chunks the site lacks." With one other chunk the set is at fault, and named. A generation
    // whose recorded output is empty has no chunk to carry, and is held as G-6 says whatever nulls stand there.
    [RuleTheory("G-8", "G-6")]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public async Task G8_a_generation_is_named_for_a_null_chunk_only_where_the_seed_carries_another_of_it(int nulls, bool recordedAsEmpty)
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var chunks = Forging.ChunksOf("text");
        var published = (await Forging.PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, chunks)).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, published.Generation, d.Space);
        var none = ValueList<ChunkContent>.Empty;
        var seed = await w.Act(new ForgeSeed(await w.ExportSeed(w.A), published.Generation, new ValueList<ChunkContent>(chunks.Select((c, i) => i < nulls ? null! : c)))
        {
            RecordedHash = recordedAsEmpty ? GenerationOutput.OfChunks(none) : null,
        });

        var load = await w.SeedFrom(seed, w.B, stop: true);

        Assert.Equal(nulls == chunks.Count ? ValueSet<EntityRef>.Empty : new ValueSet<EntityRef>([published.Generation]), load.ChunkSetsAtFault);
        Assert.Empty((await w.Derived(load.Instance)).Embeddings);
        if (recordedAsEmpty)
        {
            await Forging.AssertHolds(w, load.Instance, published.Generation, none);
            return;
        }

        await AssertChunksNotHeld(w, load.Instance, published.Generation, "G-8: the load stores none of them.");
        await w.CompleteAssertOpen(load.Instance, w.A);
        var derived = await Forging.PublishAssertCommitted(w, load.Instance, d.Revision, d.Page, d.Configuration, chunks);
        Assert.Equal((0, true), (derived.Changes.Count, derived.Value.ChunksStored));
        await Forging.AssertHolds(w, load.Instance, published.Generation, chunks);
    }

    private static async Task<SpecWorld> ModelWorld() =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
