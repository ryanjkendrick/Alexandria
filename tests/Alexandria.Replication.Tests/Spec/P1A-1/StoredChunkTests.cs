using System.Text;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Product;
using Alexandria.Simulation.Product;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// Everything a chunk holds (decision 109; data-model.md, Chunk), wherever chunks go: into the row at the origin,
// with the change to the peer, from a peer that still has them (G-8), and with a seed. The hash moves when a
// heading or a location does, so a way that dropped one would leave a set nobody could store.
//
// The product alone: a chunk of the contract is a text (decision 120), so it can publish none of this.
public sealed class StoredChunkTests
{
    // Letters and digits only, so that they stand as they are in the bytes of any encoding of a text, and as long
    // as each other, so that a length written before them stays true.
    private const string Heading = "zqheadingthatispublished";
    private const string OtherHeading = "zqheadingthatisnotinhash";
    private const int Offset = 1_734_501;
    private const int OtherOffset = 1_734_502;

    private static readonly DerivedChunk[] Chunks =
    [
        new("first", new ValueList<string>([Heading, "Überblick"]), 1, new ChunkPlace(3, "2.1/4", 12), new ChunkPlace(4, "2.1/5", Offset), 9),
        new("second", ValueList<string>.Empty, 1, new ChunkPlace(null, "2.1/6", 0), new ChunkPlace(null, "2.1/6", 6), 0),
    ];

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [SubjectFact(Subjects.OutputHash, "G-3", "R-2", "109", ProductOnly = true)]
    public async Task A_publication_stores_every_field_of_its_chunks_at_the_origin_and_at_the_peer()
    {
        await using var w = await SliceWorld.Create();
        var published = await Publish(w, w.Site, Chunks);
        Assert.True(published.ChunksStored);

        await w.Peer.PullFrom(w.Direct);

        await AssertHolds(Chunks, w.Direct, published);
        await AssertHolds(Chunks, w.Peer, published);
    }

    // The peer collects the chunks of a revision that was superseded there; the revision becomes current again, and
    // the peer's own derivation differs in one heading. So it stores nothing and asks this site, which still has them.
    [SubjectFact(Subjects.OutputHash, "G-6", "G-8", "109", ProductOnly = true)]
    public async Task Chunks_got_back_from_the_peer_have_every_field()
    {
        await using var w = await SliceWorld.Create();
        var published = await Publish(w, w.Site, Chunks);
        await w.Peer.PullFrom(w.Direct);
        var second = (await ProductSlice.AddPageRevision(w.Peer.Site, w.Administrator, w.Page.Id, w.Revision, "second", null, Cancel)).AssertCommitted();
        w.Direct.Clock.Advance(TimeSpan.FromDays(91));
        w.Peer.Clock.Advance(TimeSpan.FromDays(91));
        await w.Peer.Site.CollectChunks(Cancel);
        Assert.Empty(await ProductSlice.StoredChunks(w.Peer.Store, published.Generation.Id, Cancel));
        (await w.Peer.Site.Expunge(w.Administrator, [second], "asked for", Cancel)).AssertCommitted();

        var derived = await Publish(w, w.Peer.Site, [Chunks[0] with { Heading = new ValueList<string>([OtherHeading, "Überblick"]) }, Chunks[1]]);
        Assert.False(derived.ChunksStored, "A derivation with another heading has another hash, and its chunks were stored.");
        var pull = await w.Peer.PullFrom(w.Direct);

        Assert.Contains(published.Generation, pull.ChunkSetsObtained);
        await AssertHolds(Chunks, w.Peer, published);
    }

    [SubjectFact(Subjects.OutputHash, "I-9", "G-6", "109", ProductOnly = true)]
    public async Task A_seeded_site_holds_every_field_of_the_chunks()
    {
        await using var w = await SliceWorld.Create();
        var published = await Publish(w, w.Site, Chunks);
        await using var seeded = await w.Peer.NewInstance();

        await seeded.Site.LoadSeed((await w.Site.ExportSeed(Cancel)).Seed!, new DirectLink(w.Site, DirectSite.SiteB), Cancel);

        await AssertHolds(Chunks, seeded, published);
    }

    // "A site never holds chunks of one text under a row that records another" (G-8), and the hash is of the headings
    // and the places as of the text. What the receiver makes of such a change, that is whether it waits as unreadable
    // or is recorded as refused, the documents do not say, so only what it must not do is asked.
    [SubjectTheory(Subjects.OutputHash, "G-3", "G-8", "109", ProductOnly = true)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_publication_whose_heading_or_place_is_not_that_of_its_hash_is_not_applied(bool heading)
    {
        await using var w = await SliceWorld.Create();
        await w.Peer.PullFrom(w.Direct);
        var published = await Publish(w, w.Site, Chunks);
        var (from, to) = heading ? (Heading, OtherHeading) : ($"{Offset}", $"{OtherOffset}");
        var link = new AlteringLink(new DirectLink(w.Site, DirectSite.SiteB), Encoding.ASCII.GetBytes(from), Encoding.ASCII.GetBytes(to));

        PullResult? pull = null;
        try
        {
            pull = await w.Peer.Site.Pull(DirectSite.SiteA, link, Cancel);
        }
        catch (InvalidOperationException)
        {
            // An exchange that ends on it applies nothing of it either.
        }

        Assert.True(link.Altered > 0, "Setup: the publication was expected to go over the link with the marker in it.");
        Assert.DoesNotContain(pull?.Delivered ?? [], d => d.Id == published.Change && d.Disposition == ChangeDisposition.Applied);
        Assert.Empty(await ProductSlice.StoredChunks(w.Peer.Store, published.Generation.Id, Cancel));
    }

    private static async Task<(EntityRef Generation, ContentHash OutputHash, bool ChunksStored, ChangeId? Change)> Publish(SliceWorld w, SiteService site, IReadOnlyList<DerivedChunk> chunks)
    {
        var outcome = await ProductSlice.PublishChunks(
            site, w.Administrator, new EntityRef(EntityKind.PageRevision, w.Revision), w.Page, w.Configuration, chunks, Cancel);
        var publication = outcome.AssertCommitted();
        return (publication.Generation, publication.OutputHash, publication.ChunksStored, outcome.Changes.Count == 0 ? null : outcome.Changes[0].Id);
    }

    private static async Task AssertHolds(
        IReadOnlyList<DerivedChunk> chunks, DirectSite site, (EntityRef Generation, ContentHash OutputHash, bool ChunksStored, ChangeId? Change) published)
    {
        Assert.Equal(chunks, await ProductSlice.StoredChunks(site.Store, published.Generation.Id, Cancel));
        Assert.Equal(published.OutputHash, (await site.Read(r => r.Find<DerivationGenerationRow>(published.Generation.Id, Cancel)))!.OutputHash);
    }

    /// <summary>A link that puts one run of bytes in the place of another, as long, in what the peer answers.</summary>
    private sealed class AlteringLink(IPeerLink inner, byte[] from, byte[] to) : IPeerLink
    {
        public int Altered { get; private set; }

        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken)
        {
            Assert.Equal(from.Length, to.Length);
            if (await inner.Send(request, cancellationToken) is not { } answer)
            {
                return null;
            }

            answer = [.. answer];
            for (var at = answer.AsSpan().IndexOf(from); at >= 0; at = answer.AsSpan().IndexOf(from))
            {
                to.CopyTo(answer, at);
                Altered++;
            }

            return answer;
        }
    }
}
