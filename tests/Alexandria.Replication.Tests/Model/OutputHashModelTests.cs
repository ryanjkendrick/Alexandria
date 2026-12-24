using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Model;

// The output hash in the model, which writes the bytes itself from the words of data-model.md at DerivationGeneration (G-3; decisions 109 and 120). These run on the model
// alone, whichever implementation the run selects.
public sealed class OutputHashModelTests
{
    // For each chunk in ordinal order: "the ordinal; the text; the number of headings, then each heading; the location scheme version; and the page (0 where there is none),
    // the block id and the offset, of the start and then of the end". The literal is the hash of these bytes, written out by hand, for a text of two characters, the second
    // outside the basic plane (five bytes, three UTF-16 code units), and an empty one:
    //   00000000 00000005 61F09F9880 00000000 00000000 | 00000000 00000000 00000000 | 00000000 00000000 00000003
    //   00000001 00000000            00000000 00000000 | 00000000 00000000 00000000 | 00000000 00000000 00000000
    [RuleFact("G-3", "G-5")]
    public async Task The_hash_of_an_output_is_that_of_the_bytes_the_data_model_describes()
    {
        await using var w = await ModelWorld();

        Assert.Equal("69ab15d1ca64a5ba304de114227e9b2b715d47a3d98a5eccd16701ab098e6874", await HashOf(w, "a\U0001F600", string.Empty));
        Assert.Equal("6c014e93993f092f366bb53e2c0ca9b52e80bc9f1633e8396d19f89fb54eae95", await HashOf(w, "a\U0001F600"));
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", await HashOf(w));
    }

    private static async Task<string> HashOf(SpecWorld w, params string[] texts)
    {
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)))).Value;
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A, $"key{texts.Length}");
        return (await w.ActAssertCommitted(new PublishGeneration(w.A, w.Jobs, revision, page, 1, 1, configuration, new ValueList<string>(texts)))).Value!.OutputHash.ToString();
    }

    private static async Task<SpecWorld> ModelWorld(WorldSpec? spec = null) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(spec ?? WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
