using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P1A_1;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using ChunkContent = Alexandria.Core.Storage.ChunkContent;

namespace Alexandria.Replication.Tests.Model;

// G-3, G-8 (C-191): the output hash leaves the count of tokens out, so chunks with one hash can differ in it. Which chunks a site then holds: the winner's of two publications, and
// otherwise those it held, whatever it derives once more or is served. These tests run on the model alone.
public sealed class HeldChunksModelTests
{
    // G-8: "Where the site, when the answer comes, holds chunks under the hash its row records by then, because a publication brought them or it derived them meanwhile, nothing of the
    // answer is needed: none of it is stored, the chunks held keep their token counts, and the generation is reported neither as obtained nor as one the peer has not supplied." B#2
    // holds the generation's row without its chunks; what gives it them stands between its request and the answer. The peer serves the recorded text, or another.
    [RuleTheory("G-8", "G-3")]
    [InlineData("derived", true)]
    [InlineData("derived", false)]
    [InlineData("published", true)]
    [InlineData("published", false)]
    public async Task G8_a_served_set_is_passed_over_where_the_site_has_come_to_hold_the_chunks_since_it_asked(string meanwhile, bool servesTheRecordedText)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var d = await CreateAssertCommitted(w, w.A, w.B);

        // Where B#2 publishes meanwhile, it is the origin's site and the row it holds is the other's (G-3).
        var origin = meanwhile == "published" ? w.B : w.A;
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(origin, "origin");
        await w.Settle();
        var generation = (await Forging.PublishAssertCommitted(w, w.A, revision, page, d.Configuration, Counted(4))).Value.Generation;
        var set = (await EmbedAssertCommitted(w, w.A, revision, page, generation, d.Space)).Changes[0];
        var seed = await w.Act(new ForgeSeed(await w.ExportSeed(w.A), generation, Counted(4).With(ChunkFault.AnotherText)));
        var b2 = (await w.SeedFrom(seed, w.B)).Instance;
        await w.ActAssertCommitted(new SetEmbeddingRole(b2, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Active));
        Assert.Single((await w.DeliverForged(b2, set, new Forgery.OtherCoordinates())).Delivered).AssertBuffered(BufferReason.AwaitingGeneration, "the set, for which the site asks for the chunks");
        if (!servesTheRecordedText)
        {
            await w.Act(new ForgeServedChunks(w.A, generation, Forging.ChunksOf("another text")));
        }

        var published = 0;
        var asked = false;
        var obtained = await hosts.HostOf(b2).PullChunkSets(new JudgingInPartsModelTests.Channel(hosts.HostOf(w.A), (await w.Replication(b2)).Site, w.A)
        {
            Meanwhile = async () =>
            {
                asked = true;
                published = (await Forging.PublishAssertCommitted(w, b2, revision, page, d.Configuration, Counted(6))).Changes.Count;
            },
        });

        AssertSetup(asked && published == (meanwhile == "published" ? 1 : 0), "the chunks to have come between the request and the answer, in the way asked for");
        Assert.Empty(obtained.Obtained);
        await Forging.AssertHolds(w, b2, generation, Counted(6));
        (await w.Report(b2)).AssertNoActiveAlert(AlertKind.NoChunksWithRecordedHash);
    }

    // G-3: "The winner's chunks then take the place of those the site holds, with their token counts and coordinates, and the vectors on them stay". Nothing has left the site, so no
    // removal is recorded. B holds its own publication and vectors, and receives the origin's; or A holds the origin's, and receives B's, which replaces nothing.
    [RuleTheory("G-3", "D-7", "K-3")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task G3_the_chunks_of_the_publication_that_wins_take_the_place_of_those_held_and_the_vectors_stay(bool winnerReceived)
    {
        await using var w = await World(new JudgingInPartsModelTests.WatchedHosts());
        var d = await CreateAssertCommitted(w, w.A, w.B);
        await w.Cut(w.A, w.B);
        var ofA = await Forging.PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Counted(4));
        var ofB = await Forging.PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Counted(6));
        var (generation, hash) = (ofA.Value.Generation, ofA.Value.OutputHash);
        AssertSetup((ofB.Value.Generation, ofB.Value.OutputHash) == (generation, hash), "two publications of one generation with one hash");
        var (at, from, received) = winnerReceived ? (w.B, w.A, ofA.Changes[0]) : (w.A, w.B, ofB.Changes[0]);
        await EmbedAssertCommitted(w, at, d.Revision, d.Page, generation, d.Space, vectorSeed: 3);
        var vectors = await VectorsOf(w, at, d.Space, hash);
        await w.Heal(w.A, w.B);

        var report = await w.Pull(at, from);

        report.Got(received).AssertDisposition(winnerReceived ? ChangeDisposition.Applied : ChangeDisposition.Superseded, "the other's publication");
        await Forging.AssertHolds(w, at, generation, Counted(4));
        Assert.NotEmpty(vectors);
        Assert.Equal(vectors, await VectorsOf(w, at, d.Space, hash));
        Assert.Empty(await w.Removals(at));
    }

    // G-8: "If they are equal and the site lacks the chunks, it stores them; chunks it already holds stay as they are, with their token counts." The contract on GenerationPublished:
    // "whether chunks were stored". The origin derives again, or the other site.
    [RuleTheory("G-8")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task G8_a_derivation_stores_the_chunks_the_site_lacks_and_leaves_those_it_holds(bool atTheOrigin)
    {
        await using var w = await World(new JudgingInPartsModelTests.WatchedHosts());
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var generation = (await Forging.PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Counted(4))).Value.Generation;
        await w.Settle();
        var site = atTheOrigin ? w.A : w.B;

        var held = await Forging.PublishAssertCommitted(w, site, d.Revision, d.Page, d.Configuration, Counted(6));

        Assert.Equal((0, false), (held.Changes.Count, held.Value.ChunksStored));
        await Forging.AssertHolds(w, site, generation, Counted(4));

        var newer = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "newer text"))).Value;
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(91));
        await w.RunJob(site, SiteJob.ChunkCollection);
        var current = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(newer), "removed"))).Last();
        if (!atTheOrigin)
        {
            await w.PullThrough(w.B, w.A, current);
        }

        var lacked = await Forging.PublishAssertCommitted(w, site, d.Revision, d.Page, d.Configuration, Counted(6));

        Assert.Equal((0, true), (lacked.Changes.Count, lacked.Value.ChunksStored));
        await Forging.AssertHolds(w, site, generation, Counted(6));
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------------------------------

    private static async Task<SpecWorld> World(JudgingInPartsModelTests.WatchedHosts hosts) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));

    /// <summary>One text, with the count of tokens that a derivation gives its first chunk.</summary>
    private static ValueList<ChunkContent> Counted(int tokens)
    {
        var chunks = Forging.ChunksOf("counted");
        return new ValueList<ChunkContent>([chunks[0] with { TokenCount = tokens }, .. chunks.Skip(1)]);
    }
}
