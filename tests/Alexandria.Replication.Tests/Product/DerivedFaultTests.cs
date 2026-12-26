using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Seeds;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// Faults of derived data that the shared contract has no words for (D-7, D-9, X-6; decisions 131, 136 and 140).
public sealed class DerivedFaultTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // D-9: "A null where a value must be, as an entry of a list too, is a payload that the build cannot read." The same
    // set with no null in it is read, and waits for its space, which B lacks.
    // Catches: a null vector met first by the rule that stores the set, where it fails the batch each time.
    [Theory]
    [InlineData(true, BufferReason.UnknownOperation)]
    [InlineData(false, BufferReason.MissingDependencies)]
    public async Task A_set_with_a_null_among_its_vectors_waits_as_unknown(bool withNull, BufferReason expected)
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        var project = (await a.Site.CreateProject(administrator, "project", "Project", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(administrator, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var configuration = (await a.Site.CreateChunkingConfiguration(administrator, new ChunkingSettingsRequest("words", 100, 120, 10), Cancel)).AssertCommitted();
        var published = await a.Site.PublishGeneration(administrator, revision, page, 1, 1, configuration.Id, ["one", "two"], Cancel);
        var generation = published.AssertCommitted();
        var space = new EntityRef(EntityKind.EmbeddingSpace, new EntityId(Guid.Parse("0c000000-0000-7000-8000-000000000001")));
        var vectors = new ValueList<EmbeddedChunk>([new EmbeddedChunk(0, [1]), withNull ? null! : new EmbeddedChunk(1, [2])]);
        var set = new EmbeddingSetPayload(revision, page, generation.Generation.Id, space.Id, 1, 1, configuration.Id, generation.OutputHash, vectors);
        var change = published.Changes[0].Id;
        var link = new AlteredChanges(new DirectLink(a.Site, DirectSite.SiteB), change, sent => sent with
        {
            EntityType = EntityKind.EmbeddingSet,
            EntityId = DerivedIds.EmbeddingSet(generation.Generation.Id, space.Id),
            Operation = OperationKind.PublishEmbeddings,
            Dependencies = new ValueSet<EntityRef>([revision, space]),
            Payload = CoreJson.Serialize(set),
        });

        await b.Site.Pull(DirectSite.SiteA, link, Cancel);

        Assert.Equal(1, link.Altered);
        var waiting = Assert.Single(await b.Read(r => r.Buffer(Cancel)));
        Assert.Equal((change, expected), (waiting.ChangeId, waiting.Reason));
    }

    // D-7 (decisions 136 and 140): a set is held to the page "its source has", for the site's own set as for a received one. A
    // seed's rows are loaded as they are, so a site can hold a generation row that gives another page.
    // Catches: the site's own set held to the row of its generation, so that it refuses the right page and publishes
    // under the wrong one, which every peer then rejects.
    [Fact]
    public async Task The_sites_own_embedding_set_is_held_to_the_page_of_its_source_and_not_to_the_one_its_generations_row_gives()
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        var project = (await a.Site.CreateProject(administrator, "project", "Project", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(administrator, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var (other, _) = (await a.Site.CreatePage(administrator, project.Id, "Other", "Text", null, null, Cancel)).AssertCommitted();
        var configuration = (await a.Site.CreateChunkingConfiguration(administrator, new ChunkingSettingsRequest("words", 100, 120, 10), Cancel)).AssertCommitted();
        var space = (await a.Site.CreateEmbeddingSpace(
            administrator, new EmbeddingSpaceRequest(ModelBackend.Builtin, "model", "pooling", 4), GenerationOutput.Of(["probes"]), Cancel)).AssertCommitted();
        var profile = (await a.Site.CreateModelProfile(
            administrator, new ProfileRequest("Embedding", ModelRole.Embedding, ModelBackend.Builtin, "model", space.Id, true), Cancel)).AssertCommitted();
        var generation = (await a.Site.PublishGeneration(administrator, revision, page, 1, 1, configuration.Id, ["one"], Cancel)).AssertCommitted().Generation;
        var seed = SeedDocument.FromBytes((await a.Site.ExportSeed(Cancel)).Seed!);
        var wrong = seed with { Rows = seed.Rows with { Generations = [.. seed.Rows.Generations.Select(g => g with { SourceRoot = other })] } };
        await using var seeded = await b.NewInstance();
        await seeded.Site.LoadSeed(wrong.ToBytes(), new DirectLink(a.Site, DirectSite.SiteB), Cancel);
        Assert.Equal(RestorePhase.Open, (await seeded.Site.CompleteRestore(Cancel)).Phase);
        Assert.Equal(other, (await seeded.Read(r => r.Find<DerivationGenerationRow>(generation.Id, Cancel)))!.SourceRoot);
        (await seeded.Site.SetEmbeddingRole(administrator, space.Id, profile.Id, EmbeddingSpaceRole.Active, Cancel)).AssertCommitted();

        var underTheWrongPage = await Publish(other);
        var underItsOwn = await Publish(page);

        Assert.Equal(WriteRefusalKind.Invalid, underTheWrongPage.Refusal?.Kind);
        underItsOwn.AssertCommitted();
        (await a.Site.SetEmbeddingRole(administrator, space.Id, profile.Id, EmbeddingSpaceRole.Active, Cancel)).AssertCommitted();
        var atThePeer = Assert.Single((await a.PullFrom(seeded)).Delivered, d => d.Id == underItsOwn.Changes[0].Id);
        Assert.Equal(ChangeDisposition.Applied, atThePeer.Disposition);

        Task<LocalWriteOutcome<bool>> Publish(EntityRef root) =>
            seeded.Site.PublishEmbeddings(administrator, revision, root, generation.Id, space.Id, null, _ => new byte[16], Cancel);
    }

    // N-2, N-3 (decisions 143 and 144): the probe vectors of a space follow the creation of it that wins, and one site makes
    // two creations under two incarnations. The shared contract gives the probe vectors of a site and not of an incarnation,
    // so C-189 sees the coordinates of a space alone. B holds the space from a seed, without the change, and then meets the
    // creation of a restored A.
    // Catches: probe vectors of one creation beside the coordinates of the other; a row whose creation is not in the log
    // taken for the earliest, or for none.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_probe_vectors_of_a_space_that_one_site_created_twice_are_those_of_the_creation_with_the_lower_HLC(bool secondIsLower)
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        var request = new EmbeddingSpaceRequest(ModelBackend.Builtin, "model", "pooling", 4);
        await using var restored = await a.Backup();
        a.Clock.Advance(TimeSpan.FromSeconds(50));
        var probes = (OfFirst: GenerationOutput.Of(["first"]), OfSecond: GenerationOutput.Of(["second"]));
        var created = await a.Site.CreateEmbeddingSpace(administrator, request, probes.OfFirst, Cancel);
        var space = created.AssertCommitted();
        await using var seeded = await b.NewInstance();
        await seeded.Site.LoadSeed((await a.Site.ExportSeed(Cancel)).Seed!, new DirectLink(a.Site, DirectSite.SiteB), Cancel);
        Assert.Equal(RestorePhase.Open, (await seeded.Site.CompleteRestore(Cancel)).Phase);
        Assert.Null(await seeded.Read(r => r.ChangeById(created.Changes[0].Id, Cancel)));
        a.Clock.JumpWall(TimeSpan.FromSeconds(secondIsLower ? -30 : 1));
        await restored.Site.RestoreBackup(new RestoreOptions(true, true, false), null, Cancel);
        Assert.Equal(ServiceMode.OpenDegraded, (await restored.Site.CompleteRestore(Cancel)).Mode);
        var again = await restored.Site.CreateEmbeddingSpace(administrator, request, probes.OfSecond, Cancel);
        Assert.Equal(space, again.AssertCommitted());
        Assert.Equal(secondIsLower, again.Changes[0].Hlc < created.Changes[0].Hlc);

        var received = Assert.Single((await seeded.PullFrom(restored)).Delivered, d => d.Id == again.Changes[0].Id);

        Assert.Equal(secondIsLower ? DispositionKind.Applied : DispositionKind.Superseded, received.Disposition?.Kind);
        var row = await seeded.Read(r => r.Find<EmbeddingSpaceRow>(space.Id, Cancel));
        var wins = secondIsLower ? again.Changes[0] : created.Changes[0];
        Assert.Equal(
            (wins.Coordinates, wins.Hlc, secondIsLower ? probes.OfSecond : probes.OfFirst, DirectSite.SiteA),
            (row!.Origin, row.OriginHlc, row.ProbeVectors, row.ProbeSiteId));
    }

    // G-8 (decision 144): "Where the site, when the answer comes, holds chunks under the hash its row records by then, because
    // [...] it derived them meanwhile, nothing of the answer is needed: none of it is stored, the chunks held keep their token
    // counts, and the generation is reported neither as obtained nor as one the peer has not supplied." The simulation runs
    // nothing between a request and its answer, and its race meets the moment only now and then.
    // Catches: the served chunks stored over the site's own, or beside them; the generation listed as obtained, or its alert
    // raised as if the peer had supplied nothing.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_served_chunk_set_that_is_no_longer_needed_when_it_comes_is_dropped(bool supplied)
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        var project = (await a.Site.CreateProject(administrator, "project", "Project", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(administrator, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var configuration = (await a.Site.CreateChunkingConfiguration(administrator, new ChunkingSettingsRequest("words", 100, 120, 10), Cancel)).AssertCommitted();
        var text = ChunkContent.OfText("one") with { TokenCount = 1 };
        var generation = (await a.Site.PublishGeneration(administrator, revision, page, 1, 1, configuration.Id, [text], Cancel)).AssertCommitted().Generation;
        var seed = SeedDocument.FromBytes((await a.Site.ExportSeed(Cancel)).Seed!);
        await using var seeded = await b.NewInstance();
        await seeded.Site.LoadSeed(
            (seed with { Rows = seed.Rows with { Chunks = [.. seed.Rows.Chunks.Select(c => c with { Text = "another" })] } }).ToBytes(),
            new DirectLink(a.Site, DirectSite.SiteB), Cancel);
        Assert.Equal(RestorePhase.Open, (await seeded.Site.CompleteRestore(Cancel)).Phase);
        Assert.False((await Held())!.ChunksPresent);

        // Its own derivation gives another text, so it asks its peer.
        Assert.False((await Derive(ChunkContent.OfText("other"))).ChunksStored);
        var link = new Meanwhile<ChunkSetsRequest>(new DirectLink(a.Site, DirectSite.SiteB), async answer =>
        {
            Assert.True((await Derive(text with { TokenCount = 7 })).ChunksStored);
            var given = Assert.IsType<ChunkSetsAnswer>(ReplicationMessage.FromBytes(answer!));
            Assert.Single(given.Served);
            return supplied ? answer : (given with { Served = [] }).ToBytes();
        });

        var pull = await seeded.Site.Pull(DirectSite.SiteA, link, Cancel);

        Assert.Equal((ExchangeOutcome.Completed, 1), (pull.Outcome, link.Met));
        Assert.Empty(pull.ChunkSetsObtained);
        Assert.Equal([7], (await seeded.Read(r => r.ChunksOf(generation.Id, Cancel))).Select(c => c.TokenCount));
        Assert.Equal((true, false), ((await Held())!.ChunksPresent, (await Held())!.PeerLacksChunks));

        Task<GenerationStoreRow?> Held() => seeded.Read(r => r.GenerationStore(generation.Id, Cancel));

        async Task<GenerationPublication> Derive(ChunkContent chunk) =>
            (await seeded.Site.PublishGeneration(administrator, revision, page, 1, 1, configuration.Id, [chunk], Cancel)).AssertCommitted();
    }

    // I-10: an instance that has gone back "applies nothing of one that was under way when it stopped", and what finds it so
    // may be another exchange, between the last batch of this one and its last step. The simulation runs nothing there.
    // Catches: chunks stored, a generation recorded as one the peer lacks, or the waiting sets judged, at an instance that has
    // stopped for good; a request for chunks sent by one.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_served_chunk_set_is_not_taken_by_an_instance_found_gone_back_while_it_was_asked_for(bool supplied)
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        var project = (await a.Site.CreateProject(administrator, "project", "Project", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(administrator, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var configuration = (await a.Site.CreateChunkingConfiguration(administrator, new ChunkingSettingsRequest("words", 100, 120, 10), Cancel)).AssertCommitted();
        var generation = (await a.Site.PublishGeneration(administrator, revision, page, 1, 1, configuration.Id, ["one"], Cancel)).AssertCommitted().Generation;
        var seed = SeedDocument.FromBytes((await a.Site.ExportSeed(Cancel)).Seed!);
        await using var seeded = await b.NewInstance();
        await seeded.Site.LoadSeed(
            (seed with { Rows = seed.Rows with { Chunks = [.. seed.Rows.Chunks.Select(c => c with { Text = "another" })] } }).ToBytes(),
            new DirectLink(a.Site, DirectSite.SiteB), Cancel);
        Assert.Equal(RestorePhase.Open, (await seeded.Site.CompleteRestore(Cancel)).Phase);
        (await seeded.Site.PublishGeneration(administrator, revision, page, 1, 1, configuration.Id, ["other"], Cancel)).AssertCommitted();
        var before = await Held();
        Assert.False(before!.ChunksPresent);
        var link = new Meanwhile<ChunkSetsRequest>(new DirectLink(a.Site, DirectSite.SiteB), answer =>
        {
            seeded.HasGoneBack();
            var given = Assert.IsType<ChunkSetsAnswer>(ReplicationMessage.FromBytes(answer!));
            Assert.Single(given.Served);
            return Task.FromResult(supplied ? answer : (given with { Served = [] }).ToBytes());
        });

        var pull = await seeded.Site.Pull(DirectSite.SiteA, link, Cancel);

        Assert.Equal((ExchangeOutcome.Unreachable, 1), (pull.Outcome, link.Met));
        Assert.Empty(pull.ChunkSetsObtained);
        Assert.Equal(before, await Held());
        Assert.Empty(await seeded.Read(r => r.ChunksOf(generation.Id, Cancel)));

        Assert.Equal(ExchangeOutcome.Unreachable, (await seeded.Site.PullChunkSets(DirectSite.SiteA, link, Cancel)).Outcome);
        Assert.Equal(1, link.Met);

        Task<GenerationStoreRow?> Held() => seeded.Read(r => r.GenerationStore(generation.Id, Cancel));
    }

    // G-8 (decision 144): "If they are equal and the site lacks the chunks, it stores them; chunks it already holds stay as
    // they are, with their token counts", and the answer says whether chunks were stored.
    // Catches: "stored" said of every derivation with the row's hash.
    [Fact]
    public async Task A_derivation_with_the_recorded_hash_says_that_it_stored_chunks_only_where_the_site_lacked_them()
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        var project = (await a.Site.CreateProject(administrator, "project", "Project", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(administrator, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var configuration = (await a.Site.CreateChunkingConfiguration(administrator, new ChunkingSettingsRequest("words", 100, 120, 10), Cancel)).AssertCommitted();

        var published = (await Derive(1)).AssertCommitted();
        var again = await Derive(7);

        Assert.True(published.ChunksStored);
        Assert.Equal(published with { ChunksStored = false }, again.AssertCommitted());
        Assert.Empty(again.Changes);
        Assert.Equal([1], (await a.Read(r => r.ChunksOf(published.Generation.Id, Cancel))).Select(c => c.TokenCount));

        Task<LocalWriteOutcome<GenerationPublication>> Derive(int tokens) => a.Site.PublishGeneration(
            administrator, revision, page, 1, 1, configuration.Id, [ChunkContent.OfText("one") with { TokenCount = tokens }], Cancel);
    }

    // X-6: the purge of an attachment whose row went with its page is built from the change that wrote it, or from the
    // record of its removal, and D-10 now recommends such an expunge to end the wait of a publication that gives a wrong
    // page. The wrong page is named by a change of the site whose identifier comes first.
    // Catches: the page taken from any change that names the attachment, so that its purge takes the wrong page as its
    // root and the publication's text stays.
    [Fact]
    public async Task An_attachment_whose_row_is_gone_is_expunged_under_its_own_page_and_not_the_one_a_faulty_publication_gives()
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        var project = (await a.Site.CreateProject(administrator, "project", "Project", Cancel)).AssertCommitted();
        var (page, _) = (await a.Site.CreatePage(administrator, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var (other, _) = (await a.Site.CreatePage(administrator, project.Id, "Other", "Text", null, null, Cancel)).AssertCommitted();
        var configuration = (await a.Site.CreateChunkingConfiguration(administrator, new ChunkingSettingsRequest("words", 100, 120, 10), Cancel)).AssertCommitted();
        await b.PullFrom(a);
        var attachment = (await b.Site.AddAttachment(administrator, page.Id, "a.txt", new FileUpload(GenerationOutput.Of(["file"]), 4), Cancel)).AssertCommitted();
        await a.PullFrom(b);
        var publication = (await a.Site.PublishGeneration(administrator, attachment, page, 1, 1, configuration.Id, ["one", "two"], Cancel)).Changes[0].Id;
        (await b.Site.Expunge(administrator, [page], "removed at once", Cancel)).AssertCommitted();
        var link = new AlteredChanges(new DirectLink(a.Site, DirectSite.SiteB), publication, sent => sent with
        {
            PurgeScope = new ValueSet<EntityRef>([attachment, other]),
            Payload = CoreJson.Serialize(CoreJson.Deserialize<GenerationPayload>(sent.Payload!) with { Root = other }),
        });
        await b.Site.Pull(DirectSite.SiteA, link, Cancel);
        Assert.Equal(1, link.Altered);
        Assert.Equal((publication, BufferReason.MissingDependencies), Assert.Single((await b.Read(r => r.Buffer(Cancel))).Select(w => (w.ChangeId, w.Reason))));

        var expunged = await b.Site.Expunge(administrator, [attachment], "removed too", Cancel);

        expunged.AssertCommitted();
        var purge = await b.Read(r => r.ChangeById(expunged.Changes[0].Id, Cancel));
        Assert.Equal((attachment.Id, (EntityRef?)page), (purge!.EntityId, purge.ToEnvelope().PurgeRoot));
        Assert.Empty(await b.Read(r => r.Buffer(Cancel)));
        Assert.True((await b.Read(r => r.ChangeById(publication, Cancel)))!.IsStub);
    }
}
