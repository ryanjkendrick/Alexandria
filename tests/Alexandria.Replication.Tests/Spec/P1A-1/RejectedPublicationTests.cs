using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.Forging;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// C-169 (G-3, decision 128): a site that rejected the origin's publication has of the source what it had before,
// and may publish that generation itself. Its row then stands beside the origin's, and nothing is claimed of the
// two until the origin publishes a newer generation. No test here compares the two rows, or what the two sites
// select while the rejected generation is the active one, but with what each site published itself; the shared
// assertion of convergence leaves both out, and nothing else.
public sealed class RejectedPublicationTests
{
    // A is the origin of two sources. Both sites hold an older generation of the first and none of the second. A
    // publishes a generation of each, and its publications reach B under a hash that their chunks do not give.
    // Catches: the rejected generation's row stored without chunks, so that B selects a generation it cannot search
    // and the older one stops answering; a source without one "found" by nothing; an alert that names the change and
    // not the generation.
    [CaseFact("C-169", "G-3", "G-6", Phase = "1A")]
    public async Task C169_an_older_generation_goes_on_answering_where_the_origins_newer_one_is_rejected_and_a_source_without_one_is_not_found()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var older = await Forging.PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, ChunksOf("older"));
        var other = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, d.Project, "Another", "Text"))).Value;
        await w.Settle();

        var newer = await PublishDamaged(w, d.Revision, d.Page, d.Configuration, extractor: 2);
        var first = await PublishDamaged(w, other.Revision, other.Page, d.Configuration, extractor: 1);
        var pulled = await w.Pull(w.B, w.A);

        foreach (var published in new[] { newer, first })
        {
            pulled.Got(published.Last()).AssertDisposition(ChangeDisposition.Rejected(RejectionReason.WrongOutputHash), "the origin's publication at B");
            Assert.False((await w.Registers(w.B)).Generations.ContainsKey(published.Value.Generation.Id), "G-3: no row of a rejected publication is stored.");
        }

        await AssertAnswers(w, w.B, d.Revision, older.Value.Generation, ChunksOf("older"));
        var sources = (await w.Projections(w.B)).Sources;
        Assert.Null(sources[other.Revision.Id].LexicallyActiveGeneration);
        await AssertAlertNames(w, newer);
        await AssertAlertNames(w, first);
    }

    // The rejected generation, published by B itself: after the rejection, and before the origin's publication
    // arrives. B's chunks are those A derived, or others.
    // Catches: B refused, or answered with nothing published, because its log or its alert says the generation was
    // rejected; the origin's vectors kept waiting at B although B's own row has the hash they were made of; B's row not
    // found, or replaced by the origin's when that arrives at fault; A's row given up to B's;
    // the alert ended by B's own publication; two sites that go on differing after the newer generation.
    [CaseTheory("C-169", "G-3", "G-8", "N-3", Phase = "1A")]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task C169_the_site_that_rejected_a_generation_publishes_it_itself_and_both_agree_once_the_origin_publishes_a_newer_one(bool before, bool sameChunks)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var chunksOfB = ChunksOf(sameChunks ? "right" : "B's own");
        var atA = await PublishDamaged(w, d.Revision, d.Page, d.Configuration, extractor: 1);
        var generation = atA.Value.Generation;
        var rowOfA = (await w.Registers(w.A)).Generations[generation.Id];
        if (!before)
        {
            await w.Pull(w.B, w.A);
        }

        var atB = await Forging.PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, chunksOfB);

        await AssertLoggedPublication(w, w.B, atB, "B's own derivation of the generation");
        Assert.Equal(generation, atB.Value.Generation);
        if (before)
        {
            await w.Pull(w.B, w.A);
        }

        (await w.Disposition(w.B, atA.Last())).AssertDisposition(ChangeDisposition.Rejected(RejectionReason.WrongOutputHash), "the origin's publication at B");
        await w.Settle();
        var rowOfB = (await w.Registers(w.B)).Generations[generation.Id];
        Assert.Equal((atB.Last().Coordinates, GenerationOutput.OfChunks(chunksOfB)), (rowOfB.Origin, rowOfB.OutputHash));
        await AssertAnswers(w, w.B, d.Revision, generation, chunksOfB);
        Assert.Equal(rowOfA, (await w.Registers(w.A)).Generations[generation.Id]);
        await AssertAnswers(w, w.A, d.Revision, generation, ChunksOf("right"));
        await AssertAlertNames(w, atA);
        Assert.NotEqual(await w.State(w.A), await w.State(w.B));
        await w.AssertConverged(w.A, w.B);
        if (sameChunks)
        {
            // Step 6 of D-4: B's row holds the hash that A's has, and B holds the chunks.
            var set = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, generation, d.Space)).Last();
            (await w.Pull(w.B, w.A)).Got(set).AssertDisposition(ChangeDisposition.Applied, "the origin's vectors for the text both sites derived");
            Assert.Equal(chunksOfB.Count, (await VectorsOf(w, w.B, d.Space, rowOfB.OutputHash)).Count);
        }

        var newer = await Forging.PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, ChunksOf("newer"), extractor: 2);
        await Assert.ThrowsAnyAsync<Exception>(() => w.AssertConverged(w.A, w.B)); // B has not received the newer one.
        await w.Settle();
        await w.AssertConverged(w.A, w.B);

        foreach (var site in new[] { w.A, w.B })
        {
            await AssertAnswers(w, site, d.Revision, newer.Value.Generation, ChunksOf("newer"));
            Assert.Equal(newer.Value.OutputHash, (await w.Registers(site)).Generations[newer.Value.Generation.Id].OutputHash);
        }
    }

    // B's own row holds another hash than A's, and A embeds its generation: the set waits at B under step 9 of D-4,
    // because B's row is not the origin's and has another text. It is judged again when A's newer generation is
    // embedded, and ends.
    // Catches: the set applied to chunks of another text; the set given up at step 7, which is for a row the origin
    // published; a wait that nothing ends, or that holds the watermark.
    [CaseFact("C-169", "G-3", "G-6", "G-8", Phase = "1A")]
    public async Task C169_the_origins_vectors_for_a_generation_the_site_published_with_another_text_wait_until_a_newer_one_is_embedded()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var atA = await PublishDamaged(w, d.Revision, d.Page, d.Configuration, extractor: 1);
        await w.Pull(w.B, w.A);
        await Forging.PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, ChunksOf("B's own"));
        var set = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, atA.Value.Generation, d.Space)).Last();

        (await w.Pull(w.B, w.A)).Got(set).AssertBuffered(BufferReason.AwaitingGeneration, "the origin's set for the generation B published itself");
        await AssertPassed(w, w.B, set);
        Assert.Empty((await w.Derived(w.B)).Embeddings);

        var newer = await Forging.PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, ChunksOf("newer"), extractor: 2);
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, newer.Value.Generation, d.Space);
        await w.Settle();

        (await w.Replication(w.B)).AssertBufferEmpty();
        Assert.Equal(DispositionKind.Discarded, (await w.Disposition(w.B, set))?.Kind);
        Assert.Equal(ChunksOf("newer").Count, (await VectorsOf(w, w.B, d.Space, newer.Value.OutputHash)).Count);
    }

    /// <summary>A's publication of the chunks "right", which A's log then holds with another text under the same hash.</summary>
    internal static async Task<WriteOutcome<GenerationPublished>> PublishDamaged(SpecWorld w, EntityRef source, EntityRef root, EntityRef configuration, int extractor)
    {
        var published = await Forging.PublishAssertCommitted(w, w.A, source, root, configuration, ChunksOf("right"), extractor);
        await w.Act(new ForgeInLog(w.A, published.Last(), published.Last(), PublicationWith(ChunksOf("right"), ChunkFault.AnotherText)));
        return published;
    }

    /// <summary>The source is found by the generation: it is the one selected, its chunks are held and full-text search reads them (G-6).</summary>
    private static async Task AssertAnswers(SpecWorld w, SiteRef site, EntityRef source, EntityRef generation, ValueList<Core.Storage.ChunkContent> chunks)
    {
        Assert.Equal(generation, (await w.Projections(site)).Sources[source.Id].LexicallyActiveGeneration);
        await AssertHolds(w, site, generation, chunks);
        Assert.True((await HeldOf(w, site, generation))!.FullTextIndexed, $"G-6: {site} has no full-text entries of the generation it selects.");
    }

    private static async Task AssertAlertNames(SpecWorld w, WriteOutcome<GenerationPublished> rejected) =>
        Assert.Contains(
            (await w.Report(w.B)).AssertAlertActive(AlertKind.ChangeRejected),
            a => a.Changes.Contains(rejected.Last()) && a.Subjects.Contains(rejected.Value.Generation));
}
