using Alexandria.Core;
using Alexandria.Core.Storage;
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
        var link = new Altering(new DirectLink(a.Site, DirectSite.SiteB), published.Id);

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

    /// <summary>A link on which one chunk's text of one publication is another than was hashed.</summary>
    private sealed class Altering(IPeerLink inner, ChangeId publication) : IPeerLink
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
            return change with { Payload = change.Payload!.Replace("\"two\"", "\"six\"", StringComparison.Ordinal) };
        }
    }
}
