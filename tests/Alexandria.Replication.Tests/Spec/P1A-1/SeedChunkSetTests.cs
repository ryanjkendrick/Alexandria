using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.Forging;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// C-170 (G-8, decisions 129, 142 and 143): the load of a seed judges each chunk set it carries. The row of a generation whose
// set is at fault is loaded, its chunks and the vectors on them are not, and the load names it. The restore of a
// backup judges nothing of the kind. The clause on a text that R-9 refuses waits for the package of that rule: its
// test is here, under a subject of its own.
public sealed class SeedChunkSetTests
{
    private static readonly ChunkFault[] s_faults =
    [
        ChunkFault.PageZero, ChunkFault.NegativeTokenCount, ChunkFault.NullText,
        ChunkFault.NullBlock, ChunkFault.NullChunk, ChunkFault.AnotherText,
    ];

    /// <summary>A page, and a generation of its first revision with the chunks A published for it, all embedded.</summary>
    private sealed record Source(EntityRef Page, EntityRef Revision, GenerationPublished Published, ValueList<ChunkContent> Chunks);

    // One seed with a generation for each fault, a sound one, one of a superseded source and one whose output is
    // empty. It is loaded, and stops before it catches up, so that what the load did is seen alone.
    // Catches: a faulty set stored, or its vectors; the row left out with it; a sound set given up with the others;
    // the load that names no generation, or names every generation it holds no chunks of (the superseded one, the
    // empty one); a load that fails on a null.
    [CaseFact("C-170", "G-8", "G-3", "G-6", Phase = "1A")]
    public async Task C170_the_load_of_a_seed_stores_no_chunk_set_at_fault_and_no_vector_on_it_names_each_and_no_other_and_the_site_gets_them_back()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var faulty = new List<Source>();
        foreach (var fault in s_faults)
        {
            faulty.Add(await Embedded(w, d, $"with {fault}"));
        }

        var sound = await Embedded(w, d, "sound");
        var superseded = await Embedded(w, d, "superseded");
        var current = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, superseded.Page, superseded.Revision, "newer text"))).Value;
        var replacing = await Forging.PublishAssertCommitted(w, w.A, current, superseded.Page, d.Configuration, ChunksOf("replacing"));
        var empty = await Embedded(w, d, "empty", ValueList<ChunkContent>.Empty);
        var seed = await w.ExportSeed(w.A);
        foreach (var (source, fault) in faulty.Zip(s_faults))
        {
            seed = await w.Act(new ForgeSeed(seed, source.Published.Generation, source.Chunks.With(fault)));
        }

        var load = await w.SeedFrom(seed, w.B, stop: true);

        var named = new ValueSet<EntityRef>(faulty.Select(s => s.Published.Generation));
        Assert.Equal((RestoreStep.Adopted, named), (load.Step, load.ChunkSetsAtFault));
        var seeded = load.Instance;
        Assert.Equal((await w.Registers(w.A)).Generations, (await w.Registers(seeded)).Generations);
        foreach (var source in faulty)
        {
            await AssertChunksNotHeld(w, seeded, source.Published.Generation, "G-8: the load stores no chunk of a set at fault.");
            Assert.Empty(await VectorsOf(w, seeded, d.Space, source.Published.OutputHash));
        }

        await AssertHolds(w, seeded, sound.Published.Generation, sound.Chunks);
        Assert.Equal(sound.Chunks.Count, (await VectorsOf(w, seeded, d.Space, sound.Published.OutputHash)).Count);
        await AssertHolds(w, seeded, replacing.Value.Generation, ChunksOf("replacing"));
        await AssertHolds(w, seeded, empty.Published.Generation, ValueList<ChunkContent>.Empty);

        // As any generation whose chunks the site lacks: it derives the source, and where that gives another hash than
        // the row's it asks its peer. A site may have asked before.
        await w.CompleteAssertOpen(seeded, w.A);
        foreach (var source in faulty)
        {
            Assert.Empty((await Forging.PublishAssertCommitted(w, seeded, source.Revision, source.Page, d.Configuration, ChunksOf("another derivation"))).Changes);
        }

        await w.Pull(seeded, w.A);

        foreach (var source in faulty)
        {
            await AssertHolds(w, seeded, source.Published.Generation, source.Chunks);
        }
    }

    // The exporter's own copy is served at fault too, so the seeded site, whose first derivation gives another hash,
    // cannot obtain the chunks from it. A second derivation gives the hash the row records. The seed is loaded and
    // catches up in one, and the report still names the generation.
    // Catches: a served set stored without being judged (a null, a form, a hash); a site that does not open for it; a
    // derivation refused or published anew where it gives the hash the row records.
    [CaseTheory("C-170", "G-8", "G-3", Phase = "1A")]
    [InlineData(ChunkFault.PageZero)]
    [InlineData(ChunkFault.NegativeTokenCount)]
    [InlineData(ChunkFault.NullText)]
    [InlineData(ChunkFault.NullBlock)]
    [InlineData(ChunkFault.NullChunk)]
    [InlineData(ChunkFault.AnotherText)]
    public async Task C170_chunks_the_load_did_not_take_and_the_peer_serves_at_fault_are_derived_at_the_site(ChunkFault fault)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var source = await Embedded(w, d, "text");
        var generation = source.Published.Generation;
        var seed = await w.Act(new ForgeSeed(await w.ExportSeed(w.A), generation, source.Chunks.With(fault)));
        await w.Act(new ForgeServedChunks(w.A, generation, source.Chunks.With(fault)));

        var load = await w.SeedFrom(seed, w.B);

        Assert.Equal((RestoreStep.Open, new ValueSet<EntityRef>([generation])), (load.Step, load.ChunkSetsAtFault));
        await AssertChunksNotHeld(w, load.Instance, generation, "G-8: the seed's set is not stored.");
        await Forging.PublishAssertCommitted(w, load.Instance, source.Revision, source.Page, d.Configuration, ChunksOf("another derivation"));
        Assert.DoesNotContain(generation, (await w.Pull(load.Instance, w.A)).ChunkSetsObtained);
        await AssertChunksNotHeld(w, load.Instance, generation, "G-8: a served set at fault counts as one the peer has not supplied.");

        var derived = await Forging.PublishAssertCommitted(w, load.Instance, source.Revision, source.Page, d.Configuration, source.Chunks);

        Assert.Empty(derived.Changes);
        Assert.True(derived.Value.ChunksStored, "G-8: a derivation that gives the recorded hash stores its chunks.");
        await AssertHolds(w, load.Instance, generation, source.Chunks);
    }

    // A page's first revision is current again by an expunge, after both sites have collected its generation's
    // chunks: the generation is the active one of a current source, and the exporter holds none of its chunks. Beside
    // it stands one whose set is at fault.
    // Catches: a load that names every active generation it is given no chunks of.
    [CaseFact("C-170", "G-8", "G-6", Phase = "1A")]
    public async Task C170_a_generation_whose_chunks_the_exporter_did_not_hold_is_not_named()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var collected = await Embedded(w, d, "collected");
        var second = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, collected.Page, collected.Revision, "newer text"))).Value;
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(91));
        await w.RunJob(w.A, SiteJob.ChunkCollection);
        await w.RunJob(w.B, SiteJob.ChunkCollection);
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(second), "removed"));
        var faulty = await Embedded(w, d, "faulty");
        AssertSetup(
            (await w.Projections(w.A)).Sources[collected.Revision.Id].LexicallyActiveGeneration == collected.Published.Generation,
            "the first revision's generation to be active again");
        await AssertChunksNotHeld(w, w.A, collected.Published.Generation, "Setup: its chunks were collected.");
        var seed = await w.Act(new ForgeSeed(
            await w.ExportSeed(w.A), faulty.Published.Generation, faulty.Chunks.With(ChunkFault.PageZero)));

        var load = await w.SeedFrom(seed, w.B, stop: true);

        Assert.Equal(new ValueSet<EntityRef>([faulty.Published.Generation]), load.ChunkSetsAtFault);
        Assert.True((await w.Registers(load.Instance)).Generations.ContainsKey(collected.Published.Generation.Id));
    }

    // Every chunk that the seed carries of a generation is null as a whole. Such rows name no generation, so the load finds
    // none of its chunks, as where the exporter held none (decision 142). Beside it stands one whose set is at fault.
    // Catches: a load that fails on a set of nulls, or names it; vectors stored on chunks that are not there; the generation
    // taken for one whose output is empty, whose chunks the site would hold and never ask for.
    [CaseFact("C-170", "G-8", "G-6", Phase = "1A")]
    public async Task C170_a_generation_of_which_every_chunk_is_null_is_not_named_and_is_held_as_one_whose_chunks_the_site_lacks()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var nulls = await Embedded(w, d, "nulls");
        var faulty = await Embedded(w, d, "faulty");
        var generation = nulls.Published.Generation;
        var seed = await w.Act(new ForgeSeed(await w.ExportSeed(w.A), generation, new ValueList<ChunkContent>(nulls.Chunks.Select(_ => (ChunkContent)null!))));
        seed = await w.Act(new ForgeSeed(seed, faulty.Published.Generation, faulty.Chunks.With(ChunkFault.NullChunk)));

        var load = await w.SeedFrom(seed, w.B, stop: true);

        Assert.Equal((RestoreStep.Adopted, new ValueSet<EntityRef>([faulty.Published.Generation])), (load.Step, load.ChunkSetsAtFault));
        var seeded = load.Instance;
        Assert.Equal((await w.Registers(w.A)).Generations[generation.Id], (await w.Registers(seeded)).Generations[generation.Id]);
        await AssertChunksNotHeld(w, seeded, generation, "G-8: the seed carried none.");
        Assert.Empty(await VectorsOf(w, seeded, d.Space, nulls.Published.OutputHash));

        await w.CompleteAssertOpen(seeded, w.A);
        await Forging.PublishAssertCommitted(w, seeded, nulls.Revision, nulls.Page, d.Configuration, ChunksOf("another derivation"));
        await w.Pull(seeded, w.A);
        await AssertHolds(w, seeded, generation, nulls.Chunks);
    }

    // Two generations whose rows record an empty output in the seed, which carries for the one two chunks that are there and
    // for the other two that are null as a whole.
    // Catches: either held as a generation whose chunks the site lacks, which it would then derive or ask its peer for; the
    // first not named, though no chunk gives the hash of an empty output; the second named; a chunk stored under that hash.
    [CaseFact("C-170", "G-8", "G-6", Phase = "1A")]
    public async Task C170_a_generation_whose_recorded_output_is_empty_is_held_as_empty_whatever_chunks_the_seed_carries_for_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var chunks = await Embedded(w, d, "chunks");
        var nulls = await Embedded(w, d, "nulls");
        var ofNothing = GenerationOutput.OfChunks(ValueList<ChunkContent>.Empty);
        var seed = await w.Act(new ForgeSeed(await w.ExportSeed(w.A), chunks.Published.Generation, chunks.Chunks) { RecordedHash = ofNothing });
        seed = await w.Act(new ForgeSeed(
            seed, nulls.Published.Generation, new ValueList<ChunkContent>(nulls.Chunks.Select(_ => (ChunkContent)null!)))
        { RecordedHash = ofNothing });

        var load = await w.SeedFrom(seed, w.B, stop: true);

        Assert.Equal((RestoreStep.Adopted, new ValueSet<EntityRef>([chunks.Published.Generation])), (load.Step, load.ChunkSetsAtFault));
        var seeded = load.Instance;
        await AssertHeldAsEmpty();
        Assert.Empty((await w.Derived(seeded)).Embeddings);

        await w.CompleteAssertOpen(seeded, w.A);
        var pull = await w.Pull(seeded, w.A);

        Assert.Empty(pull.ChunkSetsObtained);
        await AssertHeldAsEmpty();
        (await w.Report(seeded)).AssertNoActiveAlert(AlertKind.NoChunksWithRecordedHash);

        async Task AssertHeldAsEmpty()
        {
            foreach (var source in new[] { chunks, nulls })
            {
                Assert.Equal(ofNothing, (await w.Registers(seeded)).Generations[source.Published.Generation.Id].OutputHash);
                await AssertHolds(w, seeded, source.Published.Generation, ValueList<ChunkContent>.Empty);
            }
        }
    }

    // The same faults in the rows a site holds when it is backed up, as far as a store can hold them: a null in a
    // location, which is kept as JSON, but no other.
    // Catches: the judgement made at a restore as well, which would take from a site chunks and vectors of its own.
    [CaseTheory("C-170", "G-8", "I-9", Phase = "1A")]
    [InlineData(ChunkFault.PageZero)]
    [InlineData(ChunkFault.NegativeTokenCount)]
    [InlineData(ChunkFault.NegativeOffset)]
    [InlineData(ChunkFault.NegativeSchemeVersion)]
    [InlineData(ChunkFault.NullBlock)]
    [InlineData(ChunkFault.AnotherText)]
    public async Task C170_a_backup_with_the_same_rows_is_restored_as_it_is_and_names_none(ChunkFault fault)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var source = await Embedded(w, d, "text");
        var generation = source.Published.Generation;
        await w.Settle();
        var row = (await w.Registers(w.A)).Generations[generation.Id];
        var vectors = await VectorsOf(w, w.A, d.Space, source.Published.OutputHash);
        await w.Act(new ForgeHeldChunks(w.A, generation, source.Chunks.With(fault)));
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });

        Assert.Equal((RestoreStep.Adopted, ValueSet<EntityRef>.Empty), (restored.Step, restored.ChunkSetsAtFault));
        Assert.Equal(row, (await w.Registers(restored.Instance)).Generations[generation.Id]);
        await AssertHolds(w, restored.Instance, generation, source.Chunks.With(fault));
        Assert.Equal(vectors, await VectorsOf(w, restored.Instance, d.Space, source.Published.OutputHash));
    }

    // A fault that the output hash covers, in a set whose row records the very hash its chunks give.
    // Catches: a load that compares the hashes and does not look at the chunks.
    [CaseTheory("C-170", "G-8", "G-3", Phase = "1A")]
    [InlineData(ChunkFault.NegativeOffset)]
    [InlineData(ChunkFault.NegativeSchemeVersion)]
    public Task C170_a_chunk_set_without_its_form_is_at_fault_though_it_gives_the_hash_its_row_records(ChunkFault fault) =>
        AtFaultUnderItsOwnHash(fault);

    [SubjectFact(Subjects.RefusedText, "R-9", "G-8", "G-3", "129")]
    public Task A_chunk_set_with_a_refused_text_in_a_seed_is_at_fault_though_it_gives_the_hash_its_row_records() =>
        AtFaultUnderItsOwnHash(ChunkFault.RefusedText);

    private static async Task AtFaultUnderItsOwnHash(ChunkFault fault)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var source = await Embedded(w, d, "text");
        var generation = source.Published.Generation;
        var chunks = source.Chunks.With(fault);
        var hash = GenerationOutput.OfChunks(chunks);
        var seed = await w.Act(new ForgeSeed(await w.ExportSeed(w.A), generation, chunks) { RecordedHash = hash });

        var load = await w.SeedFrom(seed, w.B, stop: true);

        Assert.Equal(new ValueSet<EntityRef>([generation]), load.ChunkSetsAtFault);
        Assert.Equal(hash, (await w.Registers(load.Instance)).Generations[generation.Id].OutputHash);
        await AssertChunksNotHeld(w, load.Instance, generation, "G-8: the load stores no chunk of a set at fault.");
        Assert.Empty((await w.Derived(load.Instance)).Embeddings);
    }

    private static Task<Source> Embedded(SpecWorld w, DerivedWorld d, string text) => Embedded(w, d, text, ChunksOf(text));

    private static async Task<Source> Embedded(SpecWorld w, DerivedWorld d, string title, ValueList<ChunkContent> chunks)
    {
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, d.Project, title, title))).Value;
        var published = (await Forging.PublishAssertCommitted(w, w.A, page.Revision, page.Page, d.Configuration, chunks)).Value;
        if (chunks.Count > 0)
        {
            await EmbedAssertCommitted(w, w.A, page.Revision, page.Page, published.Generation, d.Space);
        }

        return new Source(page.Page, page.Revision, published, chunks);
    }
}
