using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// A publication whose chunks do not give the hash it carries (D-7, G-3): rejected, reported, and in nobody's
// way. It once waited as a change of an unknown form, which no later build would have let go, so it held its
// stream's applied watermark for good.
public sealed class PublicationHashTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_publication_whose_chunks_do_not_give_its_hash_is_rejected_and_reported_and_the_stream_goes_on()
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        var project = (await a.Site.CreateProject(administrator, "project", "Project", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(administrator, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var configuration = (await a.Site.CreateChunkingConfiguration(administrator, new ChunkingSettingsRequest("words", 100, 120, 10), Cancel)).AssertCommitted();
        await b.PullFrom(a);
        var outcome = await a.Site.PublishGeneration(administrator, revision, page, 1, 1, configuration.Id, ["one", "two"], Cancel);
        var generation = outcome.AssertCommitted().Generation;
        var published = Assert.Single(outcome.Changes);
        var after = (await a.Site.CreateLabel(administrator, "After", Cancel)).AssertCommitted();
        var link = new Altering(new DirectLink(a.Site, DirectSite.SiteB), published.Id, p => p.Replace("\"two\"", "\"six\"", StringComparison.Ordinal));

        var pull = await b.Site.Pull(DirectSite.SiteA, link, Cancel);

        Assert.Equal(1, link.Altered);
        var delivered = pull.Delivered.Single(d => d.Id == published.Id);
        Assert.Equal(ChangeDisposition.Rejected(RejectionReason.WrongOutputHash), delivered.Disposition);
        Assert.Null(delivered.Buffered);
        Assert.Empty(await b.Read(r => r.Buffer(Cancel)));
        Assert.Null(await b.Read(r => r.Find<DerivationGenerationRow>(generation.Id, Cancel)));
        Assert.Empty(await b.Read(r => r.ChunksOf(generation.Id, Cancel)));
        Assert.NotNull(await b.Read(r => r.Find<LabelRow>(after.Id, Cancel)));
        Assert.Equal(published.Id, Assert.Single(await b.Read(r => r.Rejections(Cancel))).ChangeId);
        var cursor = await b.Read(r => r.Cursor(published.Coordinates.Stream, Cancel));
        Assert.Equal(cursor!.ReceivedSequence, cursor.AppliedWatermark);
    }

    // D-7: the hash of each of these is the hash of its chunks, so the form alone tells it from a publication of
    // a site's own. The hash writes 0 for no page, and does not cover the count of tokens.
    [Theory]
    [InlineData("page 0")]
    [InlineData("offset below 0")]
    [InlineData("token count below 0")]
    [InlineData("scheme version below 0")]
    public async Task A_publication_with_a_chunk_of_a_form_no_site_publishes_is_rejected_and_nothing_of_it_is_stored(string fault)
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        var project = (await a.Site.CreateProject(administrator, "project", "Project", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(administrator, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var configuration = (await a.Site.CreateChunkingConfiguration(administrator, new ChunkingSettingsRequest("words", 100, 120, 10), Cancel)).AssertCommitted();
        await b.PullFrom(a);
        var outcome = await a.Site.PublishGeneration(administrator, revision, page, 1, 1, configuration.Id, ["one", "two"], Cancel);
        var generation = outcome.AssertCommitted().Generation;
        var published = Assert.Single(outcome.Changes);
        var link = new Altering(new DirectLink(a.Site, DirectSite.SiteB), published.Id, payload =>
        {
            var read = CoreJson.Deserialize<GenerationPayload>(payload);
            ChunkContent[] chunks = [read.Chunks[0], Broken(read.Chunks[1], fault)!];
            return CoreJson.Serialize(read with { Chunks = new ValueList<ChunkContent>(chunks), OutputHash = GenerationOutput.OfChunks(chunks) });
        });

        var pull = await b.Site.Pull(DirectSite.SiteA, link, Cancel);

        Assert.Equal(1, link.Altered);
        Assert.Equal(ChangeDisposition.Rejected(RejectionReason.MalformedChunk), pull.Delivered.Single(d => d.Id == published.Id).Disposition);
        Assert.Null(await b.Read(r => r.Find<DerivationGenerationRow>(generation.Id, Cancel)));
        Assert.Empty(await b.Read(r => r.ChunksOf(generation.Id, Cancel)));
        Assert.Equal(published.Id, Assert.Single(await b.Read(r => r.Rejections(Cancel))).ChangeId);
        var cursor = await b.Read(r => r.Cursor(published.Coordinates.Stream, Cancel));
        Assert.Equal(cursor!.ReceivedSequence, cursor.AppliedWatermark);
    }

    // R-9, R-5: a publication rejected for its text is kept as it came, "so that every site that is served it judges the same
    // text": U+0000 as the escape it came as, and the identifier in the spelling it came in.
    // Catches: the text replaced, or the payload written again, in the log of the site that rejected it.
    [Fact]
    public async Task A_publication_rejected_for_its_text_is_kept_as_it_came()
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        var project = (await a.Site.CreateProject(administrator, "project", "Project", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(administrator, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var configuration = (await a.Site.CreateChunkingConfiguration(administrator, new ChunkingSettingsRequest("words", 100, 120, 10), Cancel)).AssertCommitted();
        await b.PullFrom(a);
        var outcome = await a.Site.PublishGeneration(administrator, revision, page, 1, 1, configuration.Id, ["first chunk", "two"], Cancel);
        var generation = outcome.AssertCommitted().Generation;
        var published = Assert.Single(outcome.Changes);
        var id = revision.Id.Value.ToString("D");
        var sent = string.Empty;
        var link = new Altering(new DirectLink(a.Site, DirectSite.SiteB), published.Id, payload =>
            sent = payload.Replace("first chunk", "first\\u0000chunk", StringComparison.Ordinal).Replace(id, id.ToUpperInvariant(), StringComparison.Ordinal));

        var pull = await b.Site.Pull(DirectSite.SiteA, link, Cancel);

        Assert.Equal((1, true, true), (link.Altered, sent.Contains("\\u0000", StringComparison.Ordinal), sent.Contains(id.ToUpperInvariant(), StringComparison.Ordinal)));
        Assert.Equal(ChangeDisposition.Rejected(RejectionReason.Fault), pull.Delivered.Single(d => d.Id == published.Id).Disposition);
        Assert.Null(await b.Read(r => r.Find<DerivationGenerationRow>(generation.Id, Cancel)));
        Assert.Equal(sent, (await b.Read(r => r.ChangeById(published.Id, Cancel)))!.Payload);
    }

    // G-8: a chunk set that cannot be stored is one the peer does not supply, whatever is wrong with it, and the
    // next exchange asks again. The peer's own answer is stored at the end, so nothing else kept it out.
    [Theory]
    [InlineData("page 0")]
    [InlineData("offset below 0")]
    [InlineData("token count below 0")]
    [InlineData("scheme version below 0")]
    [InlineData("no chunk")]
    [InlineData("no text")]
    [InlineData("no heading")]
    [InlineData("no heading's text")]
    [InlineData("no location")]
    [InlineData("no start")]
    [InlineData("no block")]
    [InlineData("no chunks")]
    [InlineData("no set")]
    [InlineData("no sets")]
    public async Task A_served_chunk_set_that_is_not_whole_is_one_the_peer_does_not_supply(string fault)
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        var project = (await a.Site.CreateProject(administrator, "project", "Project", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(administrator, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var configuration = (await a.Site.CreateChunkingConfiguration(administrator, new ChunkingSettingsRequest("words", 100, 120, 10), Cancel)).AssertCommitted();
        (await a.Site.SetGlobalSetting(administrator, "ActiveChunkingConfigurationId", configuration.Id.ToString(), Cancel)).AssertCommitted();
        var generation = (await a.Site.PublishGeneration(administrator, revision, page, 1, 1, configuration.Id, ["one", "two"], Cancel)).AssertCommitted().Generation;
        (await a.Site.AddRevision(administrator, page, revision.Id, ValueSet<EntityId>.Empty, "Later", null, Cancel)).AssertCommitted();
        await b.PullFrom(a);
        a.Clock.Advance(TimeSpan.FromDays(400));
        b.Clock.Advance(TimeSpan.FromDays(400));
        await b.Site.CollectChunks(Cancel);
        (await b.Site.PublishGeneration(administrator, revision, page, 1, 1, configuration.Id, ["other"], Cancel)).AssertCommitted();
        Assert.False((await b.Read(r => r.GenerationStore(generation.Id, Cancel)))!.ChunksPresent, "Setup: B still holds the chunks.");
        var link = new Serving(new DirectLink(a.Site, DirectSite.SiteB), fault);

        for (var cycle = 1; cycle <= 2; cycle++)
        {
            var pull = await b.Site.PullChunkSets(DirectSite.SiteA, link, Cancel);

            Assert.Equal((cycle, ExchangeOutcome.Completed, 0), (link.Altered, pull.Outcome, pull.ChunkSetsObtained.Count));
            var record = await b.Read(r => r.GenerationStore(generation.Id, Cancel));
            Assert.Equal((false, true), (record!.ChunksPresent, record.PeerLacksChunks));
            Assert.Empty(await b.Read(r => r.ChunksOf(generation.Id, Cancel)));
        }

        Assert.Equal(generation, Assert.Single((await b.Site.PullChunkSets(DirectSite.SiteA, new DirectLink(a.Site, DirectSite.SiteB), Cancel)).ChunkSetsObtained));
    }

    /// <summary>A chunk with one thing wrong; null for a chunk that is not there.</summary>
    private static ChunkContent? Broken(ChunkContent chunk, string fault)
    {
        var (location, start) = (chunk.Location, chunk.Location.Start);
        return fault switch
        {
            "page 0" => chunk with { Location = location with { Start = start with { Page = 0 } } },
            "offset below 0" => chunk with { Location = location with { End = location.End with { Offset = -1 } } },
            "token count below 0" => chunk with { TokenCount = -1 },
            "scheme version below 0" => chunk with { Location = location with { LocationSchemeVersion = -1 } },
            "no chunk" => null,
            "no text" => chunk with { Text = null! },
            "no heading" => chunk with { Heading = null! },
            "no heading's text" => chunk with { Heading = new ValueList<string>([null!]) },
            "no location" => chunk with { Location = null! },
            "no start" => chunk with { Location = location with { Start = null! } },
            "no block" => chunk with { Location = location with { Start = start with { Block = null! } } },
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, null),
        };
    }

    /// <summary>A link on which the one chunk set served has one thing wrong.</summary>
    private sealed class Serving(IPeerLink inner, string fault) : IPeerLink
    {
        public int Altered { get; private set; }

        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken)
        {
            var answer = (ChunkSetsAnswer)ReplicationMessage.FromBytes((await inner.Send(request, cancellationToken))!);
            var set = Assert.Single(answer.Served);
            Altered++;
            return (answer with
            {
                Served = fault switch
                {
                    "no sets" => null!,
                    "no set" => [null!],
                    "no chunks" => [set with { Chunks = null! }],
                    _ => [set with { Chunks = [Broken(set.Chunks[0], fault)!, .. set.Chunks.Skip(1)] }],
                },
            }).ToBytes();
        }
    }

    /// <summary>A link on which the payload of one publication is another than was sent.</summary>
    private sealed class Altering(IPeerLink inner, ChangeId publication, Func<string, string> alter) : IPeerLink
    {
        public int Altered { get; private set; }

        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) =>
            await inner.Send(request, cancellationToken) is not { } answer ? null
                : ReplicationMessage.FromBytes(answer) is ChangesAnswer changes ? (changes with { Changes = [.. changes.Changes.Select(Alter)] }).ToBytes()
                : answer;

        private WireChange Alter(WireChange change)
        {
            if (change.Id != publication)
            {
                return change;
            }

            Altered++;
            return change with { Payload = alter(change.Payload!) };
        }
    }
}
