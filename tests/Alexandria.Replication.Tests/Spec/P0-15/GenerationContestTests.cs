using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Spec.P0_15;

// Rules G-1 (a generation is identified by everything that determines its output, and is
// immutable once published), G-3 (one text per generation, chosen by the origin site of the
// source), D-7 (an independent creation of a derived-identifier row is decided by the row's rule,
// never rejected; a replay of a creation is skipped) and N-3 (the coordinates follow the winner),
// with D-4 for the embedding sets of a losing text.
// - C-034 (G-3, D-4): different texts at the two sites, with a set of the losing text, in both
//   orders at the site that wins.
// - C-062 (G-1, D-7): the same text at both sites; only the publisher and the coordinates follow
//   the winner. Rule tests of G-1: the identifier's inputs, immutability at the origin, and chunk
//   identifiers.
// - C-112 (D-7, G-3, N-3, N-1): both publications received by one restored instance in either
//   order, and the origin's publication reaching a site seeded with the peer's row. Rule test of
//   D-7: a seeded site's catch-up replays a generation its seed holds. The test of N-1 and N-3 for
//   the rows of derived data is in Spec/P0-8/CoordinateTests.cs.
// The source always originates at A. Each test that turns on which publication wins runs with A
// and with B as the site with the lower identifier, so that "the origin site of the source",
// "the lowest site id" and "the first to arrive" cannot be confused.
public sealed class GenerationContestTests
{
    // ---- C-034 ---------------------------------------------------------------------------------

    // With two sites each receives only the other's stream, so each site sees one order; the two
    // variants give the winning site, A, both orders of B's losing set against its own text.
    // - "partition": cut; A publishes "X"; a second later B publishes "Y" and embeds it (eB);
    //   heal; settle. A sees its own "X", then B's "Y" (the losing creation: superseded) and eB
    //   (D-4 step 7: the row holds another hash and was published by the origin). B sees its own
    //   "Y" and eB, then A's "X" (applied: B's chunks are replaced and eB's vectors discarded).
    //   B publishes later, so "the latest HLC" is told apart from the origin too.
    // - "peer first": B publishes "Y" and embeds it; A pulls both (no row yet: B's row applies,
    //   and eB at step 6); A, the origin, then derives "X" and publishes over B's row (G-3, ruling
    //   R2), which drops eB's vectors; B pulls A's publication (applied).
    [CaseTheory("C-034", "G-3", "D-4")]
    [InlineData("A", "partition")]
    [InlineData("B", "partition")]
    [InlineData("A", "peer first")]
    [InlineData("B", "peer first")]
    public async Task C034_the_origins_text_wins_at_both_sites_and_no_vector_of_the_losing_text_is_kept_whichever_order_they_arrive_in(
        string lowerSite, string order)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier(lowerSite);
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var siteA = (await w.Replication(w.A)).Site;
        WriteOutcome<GenerationPublished> gA;
        WriteOutcome<GenerationPublished> gB;
        ChangeRef eB;

        if (order == "partition")
        {
            await w.Cut(w.A, w.B);
            gA = await PublishTextAssertCommitted(w, w.A, d, "X");
            await w.Elapse(TimeSpan.FromSeconds(1));
            gB = await PublishTextAssertCommitted(w, w.B, d, "Y");
            eB = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, gB.Value.Generation, d.Space, vectorSeed: 2)).Last();
            await w.Heal(w.A, w.B);
            await w.Settle();

            (await w.Disposition(w.A, gB.Last())).AssertDisposition(ChangeDisposition.Superseded, "B's losing publication at A");
            (await w.Disposition(w.A, eB)).AssertDisposition(
                ChangeDisposition.Discarded(7), "B's set of the losing text at A, whose row holds the origin's other hash");
            (await w.Disposition(w.B, gA.Last())).AssertDisposition(ChangeDisposition.Applied, "the origin's publication at B");
        }
        else
        {
            gB = await PublishTextAssertCommitted(w, w.B, d, "Y");
            eB = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, gB.Value.Generation, d.Space, vectorSeed: 2)).Last();
            var atA = await w.Pull(w.A, w.B);
            atA.Got(gB.Last()).AssertDisposition(ChangeDisposition.Applied, "B's publication at A, where no row existed");
            atA.Got(eB).AssertDisposition(ChangeDisposition.Applied, "B's set at A, which holds B's row and chunks (D-4 step 6)");
            AssertSetup((await VectorsOf(w, w.A, d.Space, gB.Value.OutputHash)).Count > 0, "A to hold B's vectors before it derives the text itself");

            gA = await PublishTextAssertCommitted(w, w.A, d, "X");
            await AssertLoggedPublication(w, w.A, gA, "A's derivation, though B's row existed (G-3, ruling R2)");
            Assert.True(gA.Value.ChunksStored, "G-8: the origin stores its chunks under the hash its own publication records.");
            (await w.Pull(w.B, w.A)).Got(gA.Last()).AssertDisposition(ChangeDisposition.Applied, "the origin's publication at B");
        }

        var g = gA.Value.Generation;
        Assert.Equal(g, gB.Value.Generation);
        AssertSetup(gA.Value.OutputHash != gB.Value.OutputHash, "the two texts to give two output hashes");
        foreach (var site in new[] { w.A, w.B })
        {
            var row = (await w.Registers(site)).Generations[g.Id];
            Assert.Equal(gA.Value.OutputHash, row.OutputHash);
            Assert.Equal(siteA, row.PublishedBySiteId);
            Assert.Equal(gA.Last().Coordinates, row.Origin);
            await AssertChunksHeld(w, site, g, gA.Value.OutputHash);
            await AssertChunksOnlyUnderRecordedHash(w, site);
            Assert.True(
                (await VectorsOf(w, site, d.Space, gB.Value.OutputHash)).Count == 0,
                $"G-3, D-4: no vector of the losing text is kept at {site}.");
        }

        var alerts = (await w.Report(w.B)).AssertAlertActive(AlertKind.GenerationOutputDiffers);
        Assert.Contains(alerts, a => a.Subjects.Contains(d.Revision));
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-062 ---------------------------------------------------------------------------------

    // The same text "X" at both sites. "partition": each site publishes before it hears of the
    // other; at A the losing creation (B's) arrives second and alters nothing; at B the winning one
    // (A's) arrives second and alters the publisher and the coordinates only. "peer first": B
    // publishes; A receives B's row, then A, the origin, derives the same text and publishes over it
    // (ruling R2); B receives A's publication.
    [CaseTheory("C-062", "G-1", "D-7")]
    [InlineData("A", "partition")]
    [InlineData("B", "partition")]
    [InlineData("A", "peer first")]
    [InlineData("B", "peer first")]
    public async Task C062_the_same_output_published_at_both_sites_ends_with_the_origins_publisher_and_coordinates_and_nothing_else_changes(
        string lowerSite, string order)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier(lowerSite);
        var d = await CreateAssertCommitted(w);
        var siteA = (await w.Replication(w.A)).Site;
        var siteB = (await w.Replication(w.B)).Site;
        WriteOutcome<GenerationPublished> gA;
        WriteOutcome<GenerationPublished> gB;
        GenerationView rowAsBWroteIt;

        if (order == "partition")
        {
            await w.Cut(w.A, w.B);
            gA = await PublishTextAssertCommitted(w, w.A, d, "X");
            var rowAsAWroteIt = (await w.Registers(w.A)).Generations[gA.Value.Generation.Id];
            await w.Elapse(TimeSpan.FromSeconds(1));
            gB = await PublishTextAssertCommitted(w, w.B, d, "X");
            rowAsBWroteIt = (await w.Registers(w.B)).Generations[gB.Value.Generation.Id];
            await w.Heal(w.A, w.B);
            await w.Settle();

            (await w.Disposition(w.A, gB.Last())).AssertDisposition(ChangeDisposition.Superseded, "B's identical publication at A, the losing creation");
            (await w.Disposition(w.B, gA.Last())).AssertDisposition(ChangeDisposition.Applied, "A's identical publication at B, the winning creation");
            Assert.Equal(rowAsAWroteIt, (await w.Registers(w.A)).Generations[gA.Value.Generation.Id]);
        }
        else
        {
            gB = await PublishTextAssertCommitted(w, w.B, d, "X");
            rowAsBWroteIt = (await w.Registers(w.B)).Generations[gB.Value.Generation.Id];
            (await w.Pull(w.A, w.B)).Got(gB.Last()).AssertDisposition(ChangeDisposition.Applied, "B's publication at A, where no row existed");
            Assert.Equal(rowAsBWroteIt, (await w.Registers(w.A)).Generations[gB.Value.Generation.Id]);

            gA = await PublishTextAssertCommitted(w, w.A, d, "X");
            await AssertLoggedPublication(w, w.A, gA, "A's derivation, though B's row existed (G-3, ruling R2)");
            (await w.Pull(w.B, w.A)).Got(gA.Last()).AssertDisposition(ChangeDisposition.Applied, "A's identical publication at B, the winning creation");
        }

        var g = gA.Value.Generation;
        Assert.Equal(g, gB.Value.Generation);
        Assert.Equal(gA.Value.OutputHash, gB.Value.OutputHash);
        AssertSetup(rowAsBWroteIt.PublishedBySiteId == siteB && rowAsBWroteIt.Origin == gB.Last().Coordinates, "B's row to record B's publication");
        var expected = rowAsBWroteIt with { PublishedBySiteId = siteA, Origin = gA.Last().Coordinates };
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(expected, (await w.Registers(site)).Generations[g.Id]);
            await AssertChunksHeld(w, site, g, gA.Value.OutputHash);
            (await w.Report(site)).AssertNoActiveAlert(AlertKind.GenerationOutputDiffers);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-062: rule tests of G-1 --------------------------------------------------------------

    // Generations of one revision r at A that differ in one input each: the extractor version, the
    // chunker version, the configuration, the source (another page's revision, an attachment), and
    // two pairs of versions that give the same digits if the integers are joined without their
    // lengths ((1, 12) and (11, 2)). Every identifier is a version-8 UUID and they are all
    // different. B, cut off, derives r with the first inputs and another text: it gets the same
    // identifier, because the output is not an input.
    [CaseFact("C-062", "G-1")]
    public async Task C062_a_generations_identifier_is_derived_from_its_source_versions_and_configuration_alone_and_differs_whenever_one_of_them_does()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w);
        var other = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 300, 500, 30)))).Value;
        var second = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, d.Project, "Second", "Second text"))).Value;
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, d.Page, "notes.txt", "attached bytes"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        var text = Chunks("one", "two");
        async Task<EntityRef> At(EntityRef source, EntityRef root, EntityRef configuration, int extractor, int chunker) =>
            (await PublishAssertCommitted(w, w.A, source, root, configuration, text, extractor, chunker)).Value.Generation;

        var baseline = await At(d.Revision, d.Page, d.Configuration, 1, 1);
        var ids = new List<EntityRef>
        {
            baseline,
            await At(d.Revision, d.Page, d.Configuration, 2, 1),
            await At(d.Revision, d.Page, d.Configuration, 1, 2),
            await At(d.Revision, d.Page, other, 1, 1),
            await At(second.Revision, second.Page, d.Configuration, 1, 1),
            await At(attachment, d.Page, d.Configuration, 1, 1),
            await At(d.Revision, d.Page, d.Configuration, 1, 12),
            await At(d.Revision, d.Page, d.Configuration, 11, 2),
        };

        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.All(ids, id => Assert.True(IsVersion8(id.Id), $"N-2, G-1: {id} is not a version-8 UUID."));
        Assert.All(ids, id => Assert.Equal(EntityKind.DerivationGeneration, id.Kind));

        var atB = await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("another", "text"));
        Assert.Equal(baseline, atB.Value.Generation);

        await w.Heal(w.A, w.B);
        await w.AssertFreshOk(w.A, w.B);
    }

    // A, the origin, publishes "X", then its ingestion derives the same generation again and gets
    // "Y". The row was A's own, so this is no new publication: nothing is logged, nothing is
    // stored under the generation, and the row and the chunks stay as published, at A and at B.
    [CaseFact("C-062", "G-1")]
    public async Task C062_a_published_generation_is_immutable_and_a_second_derivation_at_its_origin_publishes_nothing_and_replaces_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w);
        var first = await PublishTextAssertCommitted(w, w.A, d, "X");
        await w.Settle();
        var g = first.Value.Generation;
        var rowBefore = (await w.Registers(w.A)).Generations[g.Id];

        var again = await PublishTextAssertCommitted(w, w.A, d, "Y");

        Assert.Equal(g, again.Value.Generation);
        Assert.Empty(again.Changes);
        Assert.False(again.Value.ChunksStored, "G-8: chunks of another text are not stored under the generation.");
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(rowBefore, (await w.Registers(site)).Generations[g.Id]);
            await AssertChunksHeld(w, site, g, first.Value.OutputHash);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // G-1: a chunk's identifier is the hash of its generation and its ordinal. B embeds its text
    // "Y0", "Y1" of generation g and A its text "X0", "X1" of the same generation, while cut off:
    // the two sets are keyed by the same two chunk identifiers, version-8 UUIDs. After the heal B
    // holds A's vectors (the origin's text wins, G-3) under those same identifiers. Last, a
    // generation of the same revision under a newer extractor, with A's text, is embedded at A: its
    // chunks have other identifiers. It is embedded last because once it is, g stops being
    // semantically active and its vectors may go (G-6).
    [CaseFact("C-062", "G-1")]
    public async Task C062_a_chunks_identifier_is_derived_from_its_generation_and_ordinal_and_not_from_its_text()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        await w.Cut(w.A, w.B);

        var gA = await PublishTextAssertCommitted(w, w.A, d, "X0", "X1");
        var eA = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, gA.Value.Generation, d.Space, vectorSeed: 1)).Last();
        var gB = await PublishTextAssertCommitted(w, w.B, d, "Y0", "Y1");
        var eB = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, gB.Value.Generation, d.Space, vectorSeed: 2)).Last();
        AssertSetup(gA.Value.Generation == gB.Value.Generation && gA.Value.OutputHash != gB.Value.OutputHash, "one generation with two texts");

        var chunksAtA = await ChunksOfSet(w, w.A, d.Space, eA);
        var chunksAtB = await ChunksOfSet(w, w.B, d.Space, eB);
        Assert.Equal(2, chunksAtA.Count);
        Assert.Equal(chunksAtA, chunksAtB);
        Assert.All(chunksAtA, c => Assert.True(IsVersion8(c), $"N-2, G-1: the chunk identifier {c} is not a version-8 UUID."));

        await w.Heal(w.A, w.B);
        await w.Settle();
        Assert.Equal(chunksAtA, await ChunksOfSet(w, w.B, d.Space, eA));

        var upgraded = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X0", "X1"), extractor: 2);
        var eUpgraded = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, upgraded.Value.Generation, d.Space, vectorSeed: 1)).Last();
        var chunksOfUpgraded = await ChunksOfSet(w, w.A, d.Space, eUpgraded);
        Assert.Equal(2, chunksOfUpgraded.Count);
        Assert.Empty(chunksOfUpgraded.Intersect(chunksAtA));
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-112 ---------------------------------------------------------------------------------

    // One receiver in both orders: A is backed up before either publication. Cut off, A publishes
    // "X" and, a second later, B publishes "X" or "Y"; heal and settle. A is then restored from the
    // backup as A#2, which holds neither publication, and replays the two streams in the chosen
    // order: B's stream through gB and A's old stream (held by B, I-7) through gA, or the reverse.
    // The first to arrive creates the row. The second is the other site's creation of the same
    // derived row: never rejected (D-7 case 2), applied when it is the origin's, superseded when
    // it is not. A#2 and B end with the origin's output, publisher and coordinates.
    [CaseTheory("C-112", "D-7", "G-3", "N-3")]
    [InlineData("A", "identical", "origin first")]
    [InlineData("A", "identical", "peer first")]
    [InlineData("A", "differing", "origin first")]
    [InlineData("A", "differing", "peer first")]
    [InlineData("B", "identical", "origin first")]
    [InlineData("B", "identical", "peer first")]
    [InlineData("B", "differing", "origin first")]
    [InlineData("B", "differing", "peer first")]
    public async Task C112_a_restored_site_receiving_both_publications_in_either_order_rejects_neither_and_ends_with_the_origins_output_publisher_and_coordinates(
        string lowerSite, string output, string order)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier(lowerSite);
        var d = await CreateAssertCommitted(w);
        var siteA = (await w.Replication(w.A)).Site;
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var gA = await PublishTextAssertCommitted(w, w.A, d, "X");
        await w.Elapse(TimeSpan.FromSeconds(1));
        var gB = await PublishTextAssertCommitted(w, w.B, d, output == "identical" ? "X" : "Y");
        await w.Heal(w.A, w.B);
        await w.Settle();
        var g = gA.Value.Generation;
        AssertSetup(gB.Value.Generation == g, "both sites to derive one generation");

        var a2 = await RestoreAssertStoppedBeforeReplay(w, backup);
        var (first, second) = order == "origin first" ? (gA.Last(), gB.Last()) : (gB.Last(), gA.Last());
        var report = await w.PullInOrder(a2, w.B, first, second);

        report.Got(first).AssertDisposition(ChangeDisposition.Applied, "the first publication at A#2, which creates the row");
        report.Got(second).AssertDisposition(
            second == gA.Last() ? ChangeDisposition.Applied : ChangeDisposition.Superseded,
            second == gA.Last() ? "the origin's publication, arriving second" : "the peer's publication, arriving after the origin's");
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.ChangeRejected);
        await AssertOriginsRow(w, a2, g, gA, siteA);

        await w.CompleteAssertOpen(a2, w.B);
        foreach (var site in new[] { a2, w.B })
        {
            await AssertOriginsRow(w, site, g, gA, siteA);
            await AssertChunksHeld(w, site, g, gA.Value.OutputHash);
        }

        await w.AssertFreshOk(a2, w.B);
    }

    // After a seed: B publishes first and A takes B's row; a seed is exported at A, holding B's row
    // and no log; A, the origin, then publishes over B's row (ruling R2); B is rebuilt from the
    // seed and catches up from A. The origin's publication reaches a row it did not create and
    // whose creation the seeded site has no change for: applied, not rejected.
    [CaseTheory("C-112", "D-7", "G-3", "N-3")]
    [InlineData("A", "identical")]
    [InlineData("A", "differing")]
    [InlineData("B", "identical")]
    [InlineData("B", "differing")]
    public async Task C112_the_origins_publication_reaching_a_site_seeded_with_the_peers_row_is_applied_and_both_sites_end_with_the_origins(
        string lowerSite, string output)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier(lowerSite);
        var d = await CreateAssertCommitted(w);
        var siteA = (await w.Replication(w.A)).Site;
        var siteB = (await w.Replication(w.B)).Site;
        var gB = await PublishTextAssertCommitted(w, w.B, d, output == "identical" ? "X" : "Y");
        await w.Settle();
        var g = gB.Value.Generation;
        AssertSetup((await w.Registers(w.A)).Generations[g.Id].PublishedBySiteId == siteB, "A to hold B's row before the seed");
        var seed = await w.ExportSeed(w.A);

        var gA = await PublishTextAssertCommitted(w, w.A, d, "X");
        await AssertLoggedPublication(w, w.A, gA, "A's derivation over B's row (ruling R2)");
        var seeded = await w.SeedFrom(seed, w.B);
        AssertSetup(seeded.Step == RestoreStep.Open, "the seeded instance to catch up and open");
        var b2 = seeded.Instance;

        (await w.Disposition(b2, gA.Last())).AssertDisposition(ChangeDisposition.Applied, "the origin's publication at the seeded instance");
        (await w.Report(b2)).AssertNoActiveAlert(AlertKind.ChangeRejected);
        foreach (var site in new[] { w.A, b2 })
        {
            await AssertOriginsRow(w, site, g, gA, siteA);
            await AssertChunksOnlyUnderRecordedHash(w, site);
        }

        await w.AssertFreshOk(w.A, b2);
    }

    // ---- C-112: rule test of D-7 ---------------------------------------------------------------

    // A's build does not know Label.Create. B creates a label x, then publishes generation g (B is
    // not r's origin, but no row exists, so it publishes). A pulls: x waits as unknown, g applies
    // above A's applied watermark. B is rebuilt from a seed taken at A now: its cursor for B's old
    // stream starts at A's applied watermark, below x, so catch-up replays x and then g, whose row
    // the seed holds with g's own coordinates: D-7 case 1, skipped as replayed. A judged by content
    // or as a fault would apply or reject it.
    [CaseFact("C-112", "D-7")]
    public async Task C112_a_seeded_sites_catch_up_skips_as_replayed_a_generation_whose_row_its_seed_holds_with_the_same_coordinates()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w);
        await w.SetBuild(w.A, Builds.Unknown(EntityKind.Label, OperationKind.Create));
        var label = (await w.ActAssertCommitted(new CreateLabel(w.B, w.Admin, "reviewed"))).Last();
        var gB = await PublishTextAssertCommitted(w, w.B, d, "Y");
        var pulled = await w.Pull(w.A, w.B);
        pulled.Got(label).AssertBuffered(BufferReason.UnknownOperation, "B's label at A, whose build does not know it");
        pulled.Got(gB.Last()).AssertDisposition(ChangeDisposition.Applied, "B's publication at A");

        var seeded = await w.SeedFrom(w.A, w.B);
        AssertSetup(seeded.Step == RestoreStep.Open, "the seeded instance to catch up and open");
        var b2 = seeded.Instance;

        (await w.Disposition(b2, label)).AssertDisposition(ChangeDisposition.Applied, "the label, replayed from below the seed's cursor");
        (await w.Disposition(b2, gB.Last())).AssertDisposition(ChangeDisposition.Replayed, "the publication whose row the seed holds with its coordinates");
        var row = (await w.Registers(b2)).Generations[gB.Value.Generation.Id];
        Assert.Equal(gB.Last().Coordinates, row.Origin);
        Assert.Equal(gB.Value.OutputHash, row.OutputHash);
        (await w.Report(b2)).AssertNoActiveAlert(AlertKind.ChangeRejected);

        await w.SetBuild(w.A, SiteBuild.Current);
        await w.AssertFreshOk(w.A, b2);
    }

    // ---- Helpers -------------------------------------------------------------------------------

    private static Task<WriteOutcome<GenerationPublished>> PublishTextAssertCommitted(SpecWorld w, SiteRef site, DerivedWorld d, params string[] chunks) =>
        PublishAssertCommitted(w, site, d.Revision, d.Page, d.Configuration, Chunks(chunks));

    /// <summary>The origin's publication won at the instance: its output hash, publisher and coordinates (G-3, N-3).</summary>
    private static async Task AssertOriginsRow(SpecWorld w, SiteRef site, EntityRef generation, WriteOutcome<GenerationPublished> origins, SiteId originSite)
    {
        var row = (await w.Registers(site)).Generations[generation.Id];
        Assert.Equal(origins.Value.OutputHash, row.OutputHash);
        Assert.Equal(originSite, row.PublishedBySiteId);
        Assert.Equal(origins.Last().Coordinates, row.Origin);
    }

    /// <summary>The chunk identifiers of the vectors a set stored at an instance, which share the set's coordinates (N-3).</summary>
    private static async Task<ValueSet<EntityId>> ChunksOfSet(SpecWorld w, SiteRef site, EntityRef space, ChangeRef set) =>
        new((await w.Derived(site)).Embeddings.Values.Where(e => e.Space == space && e.Origin == set.Coordinates).Select(e => e.Chunk));

    private static bool IsVersion8(EntityId id)
    {
        var bytes = id.Value.ToByteArray(bigEndian: true);
        return bytes[6] >> 4 == 8 && (bytes[8] & 0xC0) == 0x80;
    }
}
