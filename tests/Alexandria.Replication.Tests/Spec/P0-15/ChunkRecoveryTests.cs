using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Spec.P0_15;

// Rule G-8 (chunks are stored only under the hash their generation records: a site that derives
// a generation whose row exists stores the chunks if the hashes are equal, and otherwise stores
// nothing and asks its peer, which serves the chunk set only under the recorded hash; if no site
// can, an alert names the source; G-3 is not overridden, so the origin site publishes over
// another site's row), with G-3, G-6 and the steps 5, 8 and 9 of D-4 for the embedding sets of
// generations that are left behind.
// - C-072 (G-8, G-3): a collected generation made current again by an expunge, re-derived with
//   another text at one site, which obtains the recorded chunks from its peer. Rule tests: a site
//   that is not the origin derives a generation the origin published; the origin re-derives a
//   collected generation that its peer had published.
// - C-106 (D-4, G-6, G-8): a set for a generation that a tool-chain upgrade left behind (step 5),
//   that a seed left behind (step 8), and one for a generation whose chunks no site can supply,
//   which waits (step 9) until a newer generation replaces it (step 8).
// Serving a chunk set over the real protocol is phase 3 (C-072); here the pull calls the
// product's procedure directly.
public sealed class ChunkRecoveryTests
{
    private static readonly TimeSpan PastMinimumAge = TimeSpan.FromDays(91);

    // ---- C-072 ---------------------------------------------------------------------------------

    // g1 = "X" of r1 at A, then r2 with g2; settled. Past the minimum age both sites collect g1's
    // chunks. A expunges r2, so r1 is current again at both. A's ingestion derives "X" again: the
    // hash equals the row's, so A stores the chunks and publishes nothing. B's derives "Y": it
    // stores nothing and publishes nothing, and at its next pull it obtains the chunk set from A,
    // which holds it under the recorded hash.
    [CaseFact("C-072", "G-8", "G-3")]
    public async Task C072_a_site_whose_re_derivation_of_a_collected_generation_differs_stores_nothing_and_obtains_the_recorded_chunks_from_its_peer()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"))).Value;
        var r2 = await CollectAfterSupersedingAssertCommitted(w, d, g1.Generation);
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r2), "removed"));
        await w.Settle();
        var rowBefore = (await w.Registers(w.A)).Generations[g1.Generation.Id];
        foreach (var site in new[] { w.A, w.B })
        {
            var source = (await w.Projections(site)).Sources[d.Revision.Id];
            AssertSetup(source.IsCurrent && source.LexicallyActiveGeneration == g1.Generation, $"r1 to be current again at {site}, selecting g1");
        }

        var atA = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"));
        Assert.Empty(atA.Changes);
        Assert.True(atA.Value.ChunksStored, "G-8: a re-derivation whose hash equals the row's stores the chunks.");
        await AssertChunksHeld(w, w.A, g1.Generation, g1.OutputHash);

        var atB = await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("Y"));
        Assert.Empty(atB.Changes);
        Assert.False(atB.Value.ChunksStored, "G-8: a re-derivation whose hash differs from the row's stores nothing.");
        Assert.Equal(g1.Generation, atB.Value.Generation);
        await AssertChunksNotHeld(w, w.B, g1.Generation, "G-8: nothing is stored under the generation when the re-derivation differs.");

        var report = await w.Pull(w.B, w.A);

        Assert.Contains(g1.Generation, report.ChunkSetsObtained);
        await AssertChunksHeld(w, w.B, g1.Generation, g1.OutputHash);
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(rowBefore, (await w.Registers(site)).Generations[g1.Generation.Id]);
            await AssertChunksOnlyUnderRecordedHash(w, site);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-072: rule tests of G-8 and G-3 ------------------------------------------------------

    // A, the origin of r, publishes "X" and B takes it. B's ingestion then derives the same
    // generation, with the same text or another: B is not the origin and the row exists, so it
    // publishes nothing and the row stays the origin's. With another text it stores nothing, and
    // keeps the chunks under the recorded hash.
    [CaseTheory("C-072", "G-8", "G-3")]
    [InlineData("X")]
    [InlineData("Y")]
    public async Task C072_a_site_that_is_not_the_origin_deriving_a_generation_the_origin_published_publishes_nothing_and_keeps_only_the_recorded_chunks(string text)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w);
        var published = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"))).Value;
        await w.Settle();
        var rowBefore = (await w.Registers(w.B)).Generations[published.Generation.Id];

        var atB = await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks(text));

        Assert.Equal(published.Generation, atB.Value.Generation);
        Assert.Empty(atB.Changes);
        if (text != "X")
        {
            Assert.False(atB.Value.ChunksStored, "G-8: a derivation whose hash differs from the row's stores nothing.");
        }

        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(rowBefore, (await w.Registers(site)).Generations[published.Generation.Id]);
            await AssertChunksHeld(w, site, published.Generation, published.OutputHash);
            await AssertChunksOnlyUnderRecordedHash(w, site);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // B, which has the lower identifier and is not r1's origin, publishes g1 = "Y" first; A takes
    // B's row and never derives r1 itself. r2 supersedes r1, both sites collect g1's chunks past
    // the minimum age, and A expunges r2. A's ingestion now derives "X": the row was published by
    // another site and A is the origin, so A publishes over it (G-3, ruling R2) and stores its
    // chunks under the hash its publication records; B applies the origin's publication.
    [CaseFact("C-072", "G-8", "G-3")]
    public async Task C072_the_origins_derivation_of_a_collected_generation_its_peer_published_publishes_over_the_peers_row_and_stores_the_chunks_under_its_own_hash()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("B");
        var d = await CreateAssertCommitted(w);
        var siteA = (await w.Replication(w.A)).Site;
        var byB = (await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("Y"))).Value;
        await w.Settle();
        var r2 = await CollectAfterSupersedingAssertCommitted(w, d, byB.Generation);
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r2), "removed"));
        await w.Settle();

        var atA = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"));

        await AssertLoggedPublication(w, w.A, atA, "the origin's derivation over its peer's row");
        Assert.True(atA.Value.ChunksStored, "G-8: the origin stores its chunks under the hash the row then records.");
        AssertSetup(atA.Value.OutputHash != byB.OutputHash, "the origin's text to differ from B's");
        (await w.Pull(w.B, w.A)).Got(atA.Last()).AssertDisposition(ChangeDisposition.Applied, "the origin's publication at B");
        foreach (var site in new[] { w.A, w.B })
        {
            var row = (await w.Registers(site)).Generations[byB.Generation.Id];
            Assert.Equal(atA.Value.OutputHash, row.OutputHash);
            Assert.Equal(siteA, row.PublishedBySiteId);
            Assert.Equal(atA.Last().Coordinates, row.Origin);
            await AssertChunksHeld(w, site, byB.Generation, atA.Value.OutputHash);
            await AssertChunksOnlyUnderRecordedHash(w, site);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-106 ---------------------------------------------------------------------------------

    // g1 (extractor 1) of r is settled. Cut off, A embeds g1 (e1); B publishes g2 (extractor 2) and
    // embeds it. When e1 reaches B, B already holds g2, ranked higher, fully embedded in the space:
    // step 5 discards e1, nothing is buffered, and B's applied watermark of A's stream passes it.
    [CaseFact("C-106", "D-4", "G-6")]
    public async Task C106_a_set_for_a_generation_a_tool_chain_upgrade_left_behind_is_discarded_at_step_5_and_the_applied_watermark_passes_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("old text"), extractor: 1)).Value;
        await w.Settle();
        var streamA = await w.CurrentStream(w.A);
        await w.Cut(w.A, w.B);
        var e1 = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g1.Generation, d.Space)).Last();
        var g2 = (await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("new text"), extractor: 2)).Value;
        await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g2.Generation, d.Space);
        await w.Heal(w.A, w.B);

        (await w.Pull(w.B, w.A)).Got(e1).AssertDisposition(ChangeDisposition.Discarded(5), "A's set of g1 at B, which holds g2 fully embedded");

        var atB = await w.Replication(w.B);
        atB.AssertBufferEmpty();
        Assert.Equal(e1.Coordinates.Sequence, atB.CursorOf(streamA)!.Applied);
        Assert.True((await VectorsOf(w, w.B, d.Space, g1.OutputHash)).Count == 0, "D-4: a discarded set stores no vector.");
        Assert.Equal(g2.Generation, (await w.Derived(w.B)).SemanticallyActive[new SourceInSpace(d.Revision, d.Space)]);
        await w.AssertFreshOk(w.A, w.B);
    }

    // g1 and g2 (extractor 2) of r are published at A, which serves the space, and settled; past
    // the minimum age A collects g1's chunks, so a seed exported now cannot carry them. A's
    // ingestion then derives g1 again (equal hash: chunks stored, nothing published) and B is
    // rebuilt from the seed and told to serve the space. A embeds g1. At B#2 the row of g1 holds
    // the set's hash, B#2 does not hold its chunks, and g1 is not lexically active: step 8
    // discards it, nothing is buffered, and the applied watermark passes it.
    [CaseFact("C-106", "D-4", "G-6")]
    public async Task C106_a_set_for_a_generation_a_seed_left_behind_is_discarded_at_step_8_and_the_applied_watermark_passes_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("old text"), extractor: 1)).Value;
        var g2 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("new text"), extractor: 2)).Value;
        await w.Settle();
        await w.Elapse(PastMinimumAge);
        await w.RunJob(w.A, SiteJob.ChunkCollection);
        await AssertChunksNotHeld(w, w.A, g1.Generation, "Setup: A collects g1's chunks before the seed is exported.");
        var seed = await w.ExportSeed(w.A);

        var again = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("old text"), extractor: 1);
        AssertSetup(again.Changes.Count == 0 && again.Value.ChunksStored, "A's re-derivation of g1 to store its chunks and publish nothing");
        var seeded = await w.SeedFrom(seed, w.B);
        AssertSetup(seeded.Step == RestoreStep.Open, "the seeded instance to catch up and open");
        var b2 = seeded.Instance;
        await w.ActAssertCommitted(new SetEmbeddingRole(b2, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Active));
        await AssertChunksNotHeld(w, b2, g1.Generation, "Setup: the seed carried none of g1's chunks.");
        var streamA = await w.CurrentStream(w.A);

        var e = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g1.Generation, d.Space)).Last();
        (await w.Pull(b2, w.A)).Got(e).AssertDisposition(ChangeDisposition.Discarded(8), "A's set of g1 at the seeded instance");

        var atB2 = await w.Replication(b2);
        atB2.AssertBufferEmpty();
        Assert.Equal(e.Coordinates.Sequence, atB2.CursorOf(streamA)!.Applied);
        Assert.Equal(g2.Generation, (await w.Projections(b2)).Sources[d.Revision.Id].LexicallyActiveGeneration);
        await w.AssertFreshOk(w.A, b2);
    }

    // g = "X" of r1 at A, settled; B embeds g (e) and the link is cut before A receives e. r2 at A
    // and r3 at B supersede r1; B's reconciler drops r1's vectors, which are no longer embeddable
    // there; past the minimum age both sites collect g's chunks. Each site expunges its own new
    // revision, then the link heals and A pulls B's stream through e alone: r1 is current at A
    // (r3 has not arrived), g is its lexically active generation, A does not hold its chunks and B
    // cannot serve them: step 9, buffered. Settled, both re-derive r1 with a text that differs
    // ("Z" at A, "W" at B): neither stores anything, and after an exchange each reports that no
    // site can supply the chunks of the recorded hash. Then A raises the tool chain and publishes
    // g3: that publication judges e again, now at step 8 (g is no longer lexically active). e is
    // discarded and B's stream is applied to its head.
    [CaseFact("C-106", "D-4", "G-8")]
    public async Task C106_a_set_for_a_generation_whose_chunks_no_site_can_supply_waits_and_is_discarded_once_a_newer_generation_replaces_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"))).Value;
        await w.Settle();
        var e = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g.Generation, d.Space)).Last();
        await w.Cut(w.A, w.B);
        var streamB = await w.CurrentStream(w.B);

        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "at A"))).Value;
        var r3 = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, d.Page, d.Revision, "at B"))).Value;
        await w.RunJob(w.B, SiteJob.EmbeddingReconciler);
        AssertSetup((await VectorsOf(w, w.B, d.Space, g.OutputHash)).Count == 0, "B's reconciler to drop the vectors of r1, superseded there (G-5)");
        await w.Elapse(PastMinimumAge);
        foreach (var site in new[] { w.A, w.B })
        {
            await w.RunJob(site, SiteJob.ChunkCollection);
            await AssertChunksNotHeld(w, site, g.Generation, "Setup: g's chunks are collected at both sites.");
        }

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r2), "removed at A"));
        var lastAtB = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(r3), "removed at B"))).Last();
        await w.Heal(w.A, w.B);

        (await w.PullThrough(w.A, w.B, e)).Got(e).AssertBuffered(BufferReason.AwaitingGeneration, "B's set of g at A, which cannot hold g's chunks");
        var source = (await w.Projections(w.A)).Sources[d.Revision.Id];
        AssertSetup(source.IsCurrent && source.LexicallyActiveGeneration == g.Generation, "r1 to be current at A, selecting g");

        await w.Settle();
        var atA = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("Z"));
        var atB = await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("W"));
        Assert.True(atA.Changes.Count == 0 && !atA.Value.ChunksStored, "G-8: A's differing re-derivation stores and publishes nothing.");
        Assert.True(atB.Changes.Count == 0 && !atB.Value.ChunksStored, "G-8: B's differing re-derivation stores and publishes nothing.");
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var alerts = (await w.Report(site)).AssertAlertActive(AlertKind.NoChunksWithRecordedHash);
            Assert.Contains(alerts, a => a.Subjects.Contains(d.Revision));
            await AssertChunksNotHeld(w, site, g.Generation, "G-8: no site can supply chunks with the recorded hash.");
        }

        (await w.Replication(w.A)).AssertBufferHolds(e, BufferReason.AwaitingGeneration);

        var g3 = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("Z"), extractor: 2);
        await AssertLoggedPublication(w, w.A, g3, "the generation of the raised tool chain");

        (await w.Disposition(w.A, e)).AssertDisposition(ChangeDisposition.Discarded(8), "B's set of g, judged again when A published g3");
        var replication = await w.Replication(w.A);
        replication.AssertBufferEmpty();
        Assert.Equal(lastAtB.Coordinates.Sequence, replication.CursorOf(streamB)!.Applied);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- Helpers -------------------------------------------------------------------------------

    /// <summary>
    /// r2 on r1 at A with a generation of its own, settled; past the minimum age both sites collect
    /// the chunks of <paramref name="superseded"/>, r1's generation. Returns r2.
    /// </summary>
    internal static async Task<EntityRef> CollectAfterSupersedingAssertCommitted(SpecWorld w, DerivedWorld d, EntityRef superseded)
    {
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "second text"))).Value;
        await PublishAssertCommitted(w, w.A, r2, d.Page, d.Configuration, Chunks("second text"));
        await w.Settle();
        await w.Elapse(PastMinimumAge);
        foreach (var site in new[] { w.A, w.B })
        {
            await w.RunJob(site, SiteJob.ChunkCollection);
            await AssertChunksNotHeld(w, site, superseded, "Setup: the superseded generation's chunks are collected at both sites past the minimum age.");
        }

        return r2;
    }
}
