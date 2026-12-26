using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.Forging;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// C-191 (G-3, G-8, N-3, D-7; decision 144): the output hash does not cover the count of tokens a chunk records, so two
// publications of one generation can have one hash and differ in their counts. The chunks of the one that wins replace
// those held, and a derivation that wins nothing replaces none. A is the origin site of the source.
public sealed class TokenCountTests
{
    private static readonly ValueList<ChunkContent> CountedByA = Counted(4, 7);

    private static readonly ValueList<ChunkContent> CountedByB = Counted(5, 9);

    private static readonly ValueList<ChunkContent> CountedAgain = Counted(6, 11);

    // The two publish apart, and B alone embeds. Each site has its own publication first and then the other's.
    // Catches: chunks kept because the hash is the same, so that the counts are those of the site one asks; vectors thrown
    // away with the chunks that are replaced; an alert of two outputs where there is one.
    [CaseTheory("C-191", "G-3", "N-3", "D-7", Phase = "1A")]
    [InlineData("A", "A")]
    [InlineData("A", "B")]
    [InlineData("B", "A")]
    [InlineData("B", "B")]
    public async Task C191_two_publications_that_differ_in_their_token_counts_alone_leave_both_sites_with_those_of_the_origins(string publishesFirst, string pullsFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        await w.Cut(w.A, w.B);
        var (ofA, ofB) = await BothAssertPublished(w, d, publishesFirst);
        await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, ofB.Value.Generation, d.Space, vectorSeed: 3);
        var vectors = await VectorsOf(w, w.B, d.Space, ofB.Value.OutputHash);
        AssertSetup(vectors.Count == 2, "a vector for each of the two chunks");
        await AssertHolds(w, w.A, ofA.Value.Generation, CountedByA);
        await AssertHolds(w, w.B, ofB.Value.Generation, CountedByB);
        await w.Heal(w.A, w.B);

        var (first, other) = pullsFirst == "A" ? (w.A, w.B) : (w.B, w.A);
        await w.Pull(first, other);
        await w.Pull(other, first);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            await AssertTheOrigins(w, site, ofA);
            Assert.Equal(vectors, await VectorsOf(w, site, d.Space, ofA.Value.OutputHash));
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // The restored A has derived nothing, and is given the two in either order.
    // Catches: the counts of whichever publication came first, or of whichever came last.
    [CaseTheory("C-191", "G-3", "N-3", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C191_a_site_that_receives_both_publications_ends_with_the_token_counts_of_the_origins_in_either_order(bool theOriginsFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var (ofA, ofB) = await BothAssertPublished(w, d, "A");
        await w.Heal(w.A, w.B);
        await w.Pull(w.B, w.A);
        var a2 = await RestoreAssertStoppedBeforeReplay(w, backup);
        var (first, second) = theOriginsFirst ? (ofA, ofB) : (ofB, ofA);
        await w.PullThrough(a2, w.B, first.Last());
        await AssertHolds(w, a2, ofA.Value.Generation, theOriginsFirst ? CountedByA : CountedByB);
        AssertSetup(await w.StoredChange(a2, second.Last()) is null, "the second publication not to have come with the first");

        await w.PullThrough(a2, w.B, second.Last());

        await AssertTheOrigins(w, a2, ofA);
        await w.CompleteAssertOpen(a2, w.B);
        await AssertTheOrigins(w, a2, ofA);
        await w.AssertFreshOk(a2, w.B);
    }

    // A publishes, is put back to a backup from before that, and publishes again with other counts. The first has the lower
    // HLC and wins, and reaches the restored A after its own.
    // Catches: the chunks kept because the publication that wins is of the same site.
    [CaseFact("C-191", "G-3", "N-3", Phase = "1A")]
    public async Task C191_of_two_publications_of_the_origin_the_token_counts_of_the_first_are_kept()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w);
        var backup = await w.TakeBackup(w.A);
        var first = await Publish(w, w.A, d, CountedByA);
        await w.Settle();
        await w.Elapse(TimeSpan.FromMinutes(1));
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"A to open degraded ({restored.Step})");
        var a2 = restored.Instance;
        var second = await Publish(w, a2, d, CountedAgain);
        AssertSetup(second.Last().Hlc > first.Last().Hlc && second.Value == first.Value with { ChunksStored = second.Value.ChunksStored }, "a later publication with the same output");
        await AssertHolds(w, a2, first.Value.Generation, CountedAgain);

        await w.Heal(a2, w.B);
        await w.Settle();

        await AssertTheOrigins(w, a2, first);
        await AssertTheOrigins(w, w.B, first);
        await w.AssertFreshOk(a2, w.B);
    }

    // Catches: the counts of a site's own derivation put in the place of those it was given, which the other site keeps; a
    // derivation that publishes them.
    [CaseTheory("C-191", "G-8", "G-3", Phase = "1A")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task C191_a_site_that_derives_the_generation_once_more_keeps_the_token_counts_it_holds(string derivesAgain)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.B);
        var ofA = await Publish(w, w.A, d, CountedByA);
        await w.Settle();
        await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, ofA.Value.Generation, d.Space, vectorSeed: 3);
        var vectors = await VectorsOf(w, w.B, d.Space, ofA.Value.OutputHash);
        var site = derivesAgain == "A" ? w.A : w.B;

        var again = await Publish(w, site, d, CountedAgain);

        Assert.Equal((ofA.Value.Generation, ofA.Value.OutputHash), (again.Value.Generation, again.Value.OutputHash));
        await AssertTheOrigins(w, site, ofA);
        await w.Settle();
        await AssertTheOrigins(w, w.A, ofA);
        await AssertTheOrigins(w, w.B, ofA);
        Assert.Equal(vectors, await VectorsOf(w, w.B, d.Space, ofA.Value.OutputHash));
        await w.AssertFreshOk(w.A, w.B);
    }

    // The case's own order: the two publish apart, exchange, and one of them derives once more.
    [CaseTheory("C-191", "G-8", "G-3", Phase = "1A")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task C191_a_site_that_derives_once_more_after_both_have_published_keeps_the_token_counts_of_the_origins(string derivesAgain)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w);
        await w.Cut(w.A, w.B);
        var (ofA, _) = await BothAssertPublished(w, d, "B");
        await w.Heal(w.A, w.B);
        await w.Settle();
        var site = derivesAgain == "A" ? w.A : w.B;

        await Publish(w, site, d, CountedAgain);

        await AssertTheOrigins(w, site, ofA);
        await w.Settle();
        await AssertTheOrigins(w, w.A, ofA);
        await AssertTheOrigins(w, w.B, ofA);
    }

    // ---- Helpers ---------------------------------------------------------------------------------------

    private static ValueList<ChunkContent> Counted(int first, int second)
    {
        var chunks = ChunksOf("counted");
        return new ValueList<ChunkContent>([chunks[0] with { TokenCount = first }, chunks[1] with { TokenCount = second }]);
    }

    private static Task<WriteOutcome<GenerationPublished>> Publish(SpecWorld w, SiteRef site, DerivedWorld d, ValueList<ChunkContent> chunks) =>
        Forging.PublishAssertCommitted(w, site, d.Revision, d.Page, d.Configuration, chunks);

    /// <summary>Each site's publication of the generation, a second apart, with counts of its own and one output hash.</summary>
    private static async Task<(WriteOutcome<GenerationPublished> OfA, WriteOutcome<GenerationPublished> OfB)> BothAssertPublished(
        SpecWorld w, DerivedWorld d, string first)
    {
        var early = first == "A" ? await Publish(w, w.A, d, CountedByA) : await Publish(w, w.B, d, CountedByB);
        await w.Elapse(TimeSpan.FromSeconds(1));
        var late = first == "A" ? await Publish(w, w.B, d, CountedByB) : await Publish(w, w.A, d, CountedByA);
        AssertSetup(early.Changes.Count == 1 && late.Changes.Count == 1, "each site to publish");
        AssertSetup((early.Value.Generation, early.Value.OutputHash) == (late.Value.Generation, late.Value.OutputHash), "one generation with one output hash");
        return first == "A" ? (early, late) : (late, early);
    }

    /// <summary>The generation at a site is as the origin published it: publisher, coordinates, hash and every field of its chunks; and no alert.</summary>
    private static async Task AssertTheOrigins(SpecWorld w, SiteRef site, WriteOutcome<GenerationPublished> published)
    {
        var row = (await w.Registers(site)).Generations[published.Value.Generation.Id];
        var change = published.Last();
        Assert.Equal((change.Coordinates.Origin, change.Coordinates, published.Value.OutputHash), (row.PublishedBySiteId, row.Origin, row.OutputHash));
        Assert.Equal(CountedByA.Select(c => c.TokenCount), (await HeldOf(w, site, published.Value.Generation))?.Chunks?.Select(c => c.TokenCount));
        await AssertHolds(w, site, published.Value.Generation, CountedByA);
        (await w.Report(site)).AssertNoActiveAlert(AlertKind.GenerationOutputDiffers);
    }
}
