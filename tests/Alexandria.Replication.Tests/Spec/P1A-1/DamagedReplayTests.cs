using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.Forging;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// C-168 (D-7, decision 127): whether a publication is at fault depends on the change alone and is judged before
// the site asks whether it holds the row. So a replay whose copy is damaged is rejected and reported, not skipped,
// and every site gives the same answer. The clause of the case on a text that R-9 refuses waits for the package of
// that rule: its tests are here, under a subject of their own.
public sealed class DamagedReplayTests
{
    [CaseTheory("C-168", "D-7", "G-3", Phase = "1A")]
    [InlineData(ChunkFault.AnotherText)]
    [InlineData(ChunkFault.PageZero)]
    [InlineData(ChunkFault.NegativeTokenCount)]
    [InlineData(ChunkFault.NegativeOffset)]
    [InlineData(ChunkFault.NegativeSchemeVersion)]
    public Task C168_a_publication_that_catch_up_replays_with_a_damaged_copy_is_rejected_and_the_seeded_row_stays_as_it_was(ChunkFault fault) =>
        ReplayedAtASeededSite(fault);

    [CaseTheory("C-168", "D-7", "G-3", Phase = "1A")]
    [InlineData(ChunkFault.AnotherText, false)]
    [InlineData(ChunkFault.AnotherText, true)]
    [InlineData(ChunkFault.PageZero, false)]
    [InlineData(ChunkFault.PageZero, true)]
    [InlineData(ChunkFault.NegativeTokenCount, false)]
    [InlineData(ChunkFault.NegativeTokenCount, true)]
    [InlineData(ChunkFault.NegativeOffset, false)]
    [InlineData(ChunkFault.NegativeOffset, true)]
    [InlineData(ChunkFault.NegativeSchemeVersion, false)]
    [InlineData(ChunkFault.NegativeSchemeVersion, true)]
    public Task C168_the_same_copy_is_rejected_at_a_site_with_no_row_of_the_generation_and_at_one_with_its_own(ChunkFault fault, bool ownRow) =>
        ReceivedInTheOrdinaryCourse(fault, ownRow);

    // B is the origin of the source, and both sites publish the generation while apart, from chunks of their own. A's
    // publication would lose the contest of G-3 whatever became of its copy, and B holds the row that wins it.
    // Catches: the contest settled first, and the form and the hash asked of a winner alone: the copy is then superseded
    // and nobody is told; or an alert that the two outputs differ, raised by a publication that is at fault.
    [CaseTheory("C-168", "D-7", "G-3", Phase = "1A")]
    [InlineData(ChunkFault.PageZero)]
    [InlineData(ChunkFault.AnotherText)]
    public async Task C168_a_damaged_copy_that_would_lose_to_the_row_the_site_holds_is_rejected_and_reported_all_the_same(ChunkFault fault)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var source = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, d.Project, "Of B", "Text"))).Value;
        await w.Settle();
        var atA = await Forging.PublishAssertCommitted(w, w.A, source.Revision, source.Page, d.Configuration, ChunksOf("text"));
        await w.Act(new ForgeInLog(w.A, atA.Last(), atA.Last(), PublicationWith(ChunksOf("text"), fault)));
        var atB = await Forging.PublishAssertCommitted(w, w.B, source.Revision, source.Page, d.Configuration, ChunksOf("B's own"));
        var generation = atB.Value.Generation;
        Assert.Equal(atA.Value.Generation, generation);
        await EmbedAssertCommitted(w, w.B, source.Revision, source.Page, generation, d.Space);
        var rows = (await w.Registers(w.B)).Generations;
        AssertSetup(rows[generation.Id].Origin == atB.Last().Coordinates, "B's row to be of its own publishing");
        var derived = await w.Derived(w.B);

        var pulled = await w.Pull(w.B, w.A);

        await AssertRejected(w, w.B, pulled, atA.Last(), fault);
        Assert.Equal(rows, (await w.Registers(w.B)).Generations);
        Assert.Equal(derived, await w.Derived(w.B));
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.GenerationOutputDiffers);
        await AssertPassed(w, w.B, atA.Last());
    }

    [SubjectFact(Subjects.RefusedText, "R-9", "D-7", "G-3", "127")]
    public Task A_publication_that_catch_up_replays_with_a_refused_text_is_rejected_and_the_seeded_row_stays_as_it_was() =>
        ReplayedAtASeededSite(ChunkFault.RefusedText);

    [SubjectTheory(Subjects.RefusedText, "R-9", "D-7", "G-3", "127")]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_publication_with_a_refused_text_is_rejected_at_a_site_with_no_row_of_the_generation_and_at_one_with_its_own(bool ownRow) =>
        ReceivedInTheOrdinaryCourse(ChunkFault.RefusedText, ownRow);

    // B publishes a generation and embeds it, after a label that A's build does not know. A takes the publication and
    // the vectors and buffers the label, so a seed of A's holds the row while its cursor stands before the label. B is
    // rebuilt from that seed, and its catch-up brings the publication again, from A, whose copy is damaged.
    // Catches: the copy recorded as replayed because the row is present with the same coordinates (the reading of D-7
    // that asks the three cases first); the row, its chunks or its vectors replaced, or removed, by the rejection; a
    // rejection that holds the watermark and keeps the site from opening.
    private static async Task ReplayedAtASeededSite(ChunkFault fault)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        await w.SetBuild(w.A, Builds.Unknown(EntityKind.Label, OperationKind.Create));
        var label = await LabelAssertCommitted(w, w.B, "unknown at A");
        var published = await Forging.PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, ChunksOf("text"));
        var publication = Assert.Single(published.Changes);
        var generation = published.Value.Generation;
        await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, generation, d.Space);
        var atA = await w.Pull(w.A, w.B);
        atA.Got(label).AssertBuffered(BufferReason.UnknownOperation, "the label at A");
        atA.Got(publication).AssertDisposition(ChangeDisposition.Applied, "the publication at A");
        var seed = await w.ExportSeed(w.A);
        await w.Act(new ForgeInLog(w.A, publication, publication, PublicationWith(ChunksOf("text"), fault)));

        var seeded = (await w.SeedFrom(seed, w.B, stop: true)).Instance;
        var row = (await w.Registers(seeded)).Generations[generation.Id];
        var vectors = await VectorsOf(w, seeded, d.Space, published.Value.OutputHash);
        AssertSetup(row.Origin == publication.Coordinates, "the seed to give the row the coordinates of the publication");
        AssertSetup(vectors.Count == ChunksOf("text").Count, "the seed to carry a vector for each chunk");
        await AssertHolds(w, seeded, generation, ChunksOf("text"));

        var catchUp = await w.Pull(seeded, w.A);

        catchUp.Got(label).AssertDisposition(ChangeDisposition.Applied, "the label, from which the catch-up starts");
        await AssertRejected(w, seeded, catchUp, publication, fault);
        Assert.Equal(row, (await w.Registers(seeded)).Generations[generation.Id]);
        await AssertHolds(w, seeded, generation, ChunksOf("text"));
        Assert.Equal(vectors, await VectorsOf(w, seeded, d.Space, published.Value.OutputHash));
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(seeded))).Step);
    }

    // The same damaged copy of A's publication, arriving at B as any change does: where B holds nothing of the
    // generation, and where it has published the generation itself. A is the origin of the source, so its publication
    // would win over B's; one that would lose is the test above.
    // Catches: an answer that depends on what the site holds, as "a replay" for the one that has a row; a row or a chunk
    // stored of a rejected publication; B's own row replaced by the publication of the source's origin although that is
    // at fault; the changes after it held up.
    private static async Task ReceivedInTheOrdinaryCourse(ChunkFault fault, bool ownRow)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var published = await Forging.PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, ChunksOf("text"));
        var publication = Assert.Single(published.Changes);
        var generation = published.Value.Generation;
        await w.Act(new ForgeInLog(w.A, publication, publication, PublicationWith(ChunksOf("text"), fault)));
        var after = await LabelAssertCommitted(w, w.A, "after");
        if (ownRow)
        {
            Assert.Single((await Forging.PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, ChunksOf("B's own"))).Changes);
            await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, generation, d.Space);
        }

        var rows = (await w.Registers(w.B)).Generations;
        var derived = await w.Derived(w.B);

        var pulled = await w.Pull(w.B, w.A, new PullSelection.Everything());

        await AssertRejected(w, w.B, pulled, publication, fault);
        Assert.Equal(ownRow, rows.ContainsKey(generation.Id));
        Assert.Equal(rows, (await w.Registers(w.B)).Generations);
        Assert.Equal(derived, await w.Derived(w.B));
        pulled.Got(after).AssertDisposition(ChangeDisposition.Applied, "the change after it");
        await AssertPassed(w, w.B, after);
    }

    // The rules name no reason for a text that R-9 refuses, so of that one only the rejection is asked.
    private static async Task AssertRejected(SpecWorld w, SiteRef site, DeliveryReport pulled, ChangeRef publication, ChunkFault fault)
    {
        var expected = fault == ChunkFault.RefusedText && pulled.Got(publication)?.Disposition is { Kind: DispositionKind.Rejected } some
            ? some
            : RejectionOf(fault);
        pulled.Got(publication).AssertDisposition(expected, $"a publication with {fault}");
        await AssertRejectedAndReported(w, site, publication, expected, $"a publication with {fault}");
    }
}
