using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.Forging;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// G-8 (decision 144): a chunk set that arrives when the site holds the chunks by then, under the hash its row records, is
// dropped. Only a write between a site's request and the answer to it can show that, so this is a race, and no case.
public sealed class ServedSetRaceTests
{
    private const int Repetitions = 100;

    private static readonly ValueList<ChunkContent> CountedByA = Counted(4, 7);

    private static readonly ValueList<ChunkContent> CountedByB = Counted(5, 9);

    // B has published a generation of each of A's pages, and both sites have collected the chunks since. In each
    // repetition B derives the chunks of one again and embeds them, so that A, which lacks them, asks B for them in the
    // pull that brings the vectors; and A, the origin of the source, publishes the same text with counts of its own
    // meanwhile. Whichever is first, A ends with its own chunks: where the answer was stored, the publication that wins
    // replaces them (G-3), and where the publication was, nothing of the answer is stored. So the test asks nothing of the
    // order. Whether it meets the moment it is about hangs on the schedules that the seed gives: at the model six or seven
    // in a hundred did, with each of four seeds.
    // Catches: an answer stored over the chunks that the site has published itself since it asked.
    [SubjectFact(Subjects.ServedSetNotNeeded, "G-8", "G-3", "144")]
    public async Task A_served_chunk_set_never_replaces_the_chunks_of_a_publication_that_the_site_made_since_it_asked()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var pages = await CollectedAssertPublishedByB(w, d);
        var published = new Dictionary<int, ChangeRef>();

        var report = await w.Race<WriteOutcome<GenerationPublished>, DeliveryReport>(
            "A's publication of a generation against the chunk set that A has asked B for",
            async (world, repetition) =>
            {
                var (page, revision, generation) = pages[repetition];
                var again = await Forging.PublishAssertCommitted(world, world.B, revision, page, d.Configuration, CountedByB);
                AssertSetup(again.Changes.Count == 0 && again.Value.ChunksStored, "B to derive the chunks again");
                await EmbedAssertCommitted(world, world.B, revision, page, generation, d.Space);
                await AssertChunksNotHeld(world, world.A, generation, "Setup: A has not asked for them.");
                return new RacePair<WriteOutcome<GenerationPublished>, DeliveryReport>(
                    new PublishChunks(world.A, world.Jobs, revision, page, 1, 1, d.Configuration, CountedByA),
                    new Pull(world.A, world.B, new PullSelection.Everything()));
            },
            async (world, run) =>
            {
                run.Second.AssertExchange(ExchangeResult.Completed);
                run.First.AssertCommitted("the publication by the source's origin, over a row of B's (G-3)");
                published[run.Repetition] = Assert.Single(run.First.Changes);
                await AssertAsAPublishedIt(world, world.A, pages[run.Repetition].Generation, published[run.Repetition], run.Schedule);
            },
            Repetitions);

        Assert.Equal(Repetitions, report.Runs.Count);
        await w.Settle();
        foreach (var (repetition, change) in published)
        {
            await AssertAsAPublishedIt(w, w.A, pages[repetition].Generation, change, "after the race");
            await AssertAsAPublishedIt(w, w.B, pages[repetition].Generation, change, "after the race");
        }
    }

    /// <summary>
    /// Pages of A's, each with a generation published by B, whose chunks both sites have collected while a newer revision
    /// stood in the way, and whose source is current again.
    /// </summary>
    private static async Task<List<(EntityRef Page, EntityRef Revision, EntityRef Generation)>> CollectedAssertPublishedByB(SpecWorld w, DerivedWorld d)
    {
        var created = new List<PageCreated>();
        for (var i = 0; i < Repetitions; i++)
        {
            created.Add((await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, d.Project, $"Page {i}", "Text"))).Value);
        }

        await w.Settle();
        var pages = new List<(EntityRef Page, EntityRef Revision, EntityRef Generation)>();
        var newer = new List<EntityRef>();
        foreach (var page in created)
        {
            var ofB = await Forging.PublishAssertCommitted(w, w.B, page.Revision, page.Page, d.Configuration, CountedByB);
            pages.Add((page.Page, page.Revision, ofB.Value.Generation));
            newer.Add((await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page.Page, page.Revision, "Newer text"))).Value);
        }

        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(91));
        await w.RunJob(w.A, SiteJob.ChunkCollection);
        await w.RunJob(w.B, SiteJob.ChunkCollection);
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, new ExpungeTarget.Entities(new ValueList<EntityRef>(newer)), "removed"));
        await w.Settle();
        return pages;
    }

    private static async Task AssertAsAPublishedIt(SpecWorld w, SiteRef site, EntityRef generation, ChangeRef published, string when)
    {
        Assert.Equal(published.Coordinates, (await w.Registers(site)).Generations[generation.Id].Origin);
        var counts = (await HeldOf(w, site, generation))?.Chunks?.Select(c => c.TokenCount).ToList();
        Assert.True(
            counts is not null && counts.SequenceEqual(CountedByA.Select(c => c.TokenCount)),
            $"G-8, G-3: {site} records A's publication and holds chunks with the token counts [{string.Join(", ", counts ?? [])}] ({when}).");
    }

    private static ValueList<ChunkContent> Counted(int first, int second)
    {
        var chunks = ChunksOf("counted");
        return new ValueList<ChunkContent>([chunks[0] with { TokenCount = first }, chunks[1] with { TokenCount = second }]);
    }
}
