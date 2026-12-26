using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;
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
