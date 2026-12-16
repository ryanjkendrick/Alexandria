using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// I-10 and I-3 driven directly on two site services, for what the specification tests cannot reach:
// the two sentences decision 92 added to I-3; a change buffered or rejected at the position a report
// names; a row pruned there; a local write that commits between the peer's report and the comparison;
// a pull of a stream asked with no handshake before it; and a received cursor that keeps no identifier,
// as one written before identifiers were kept.
public sealed class GoneBackDirectTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // I-3, first sentence: the received sequence a fence is set from counts what the transaction in
    // hand has admitted of that stream, without a gap above the cursor, before the cursor moves.
    [Fact]
    public async Task A_fence_set_in_a_transaction_counts_what_it_has_admitted_of_the_stream()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await b.PullFrom(a);
        var stream = (await a.Read(r => r.Counter(default)))!.Stream!.Value;
        var held = (await b.Read(r => r.Cursor(stream, default)))!.ReceivedSequence;
        var last = (await a.Read(r => r.Changes(default))).Last(c => c.Coordinates.Stream == stream).ToEnvelope();

        var seen = await b.Store.Transactions.Run(new Admitting(stream, Next(last, held.Value + 1), Next(last, held.Value + 3)), Cancel);

        Assert.Equal((held, new Sequence(held.Value + 1), new Sequence(held.Value + 1)), seen);
    }

    // I-3, second sentence: a transaction that would commit a fence below the received cursor beside
    // it is refused at its commit, and keeps nothing.
    [Fact]
    public async Task No_transaction_commits_a_fence_below_the_received_cursor_beside_it()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await b.PullFrom(a);
        var stream = (await a.Read(r => r.Counter(default)))!.Stream!.Value;
        var held = (await b.Read(r => r.Cursor(stream, default)))!.ReceivedSequence;
        AssertSetup(held.Value > 1, "B to have received A's stream");

        var below = new Sequence(held.Value - 1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => b.Store.Transactions.Run(new Retiring(stream, below), Cancel));

        var row = Assert.Single(await b.Read(r => r.Sites(default)), s => s.Id == DirectSite.SiteA);
        Assert.False(row.RetiredIncarnations.ContainsKey(stream.Incarnation));
    }

    // I-10: a change buffered, or rejected, at the position the peer's cursor reached is the change the
    // origin holds there, and the cursor keeps its identifier: neither side stops in either direction.
    // Once the origin is put back and writes another change there, the same report stops it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_change_buffered_or_rejected_at_the_reported_position_is_named_by_its_identifier(bool buffered)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        var earlierWrite = (await a.Site.CreateProject(admin, "p0", "P", Cancel)).Changes;
        await b.PullFrom(a);
        await using var backup = await a.Backup();
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        var stream = (await a.Read(r => r.Counter(default)))!.Stream!.Value;
        var head = (await a.Read(r => r.Counter(default)))!.Head;
        var atHead = (await a.Read(r => r.ChangeAt(new Coordinates(stream.Site, stream.Incarnation, head), default)))!;
        var earlier = earlierWrite.First(c => c.EntityType == atHead.EntityType);

        // Buffered: the change waits for an entity that never comes. Rejected: it creates, under its
        // own coordinates, a row B holds already from an earlier change (D-7 case 3).
        var spoilt = new RewritingLink(new DirectLink(a.Site, DirectSite.SiteB), c => c.Id == atHead.Id
            ? buffered
                ? c with { Dependencies = c.Dependencies.Add(new EntityRef(EntityKind.Project, new EntityId(Guid.Parse("01900000-0000-7000-8000-0000000f00aa")))) }
                : c with { EntityId = earlier.EntityId, Payload = earlier.Payload, Dependencies = earlier.Dependencies }
            : c);
        var pulled = await b.Site.Pull(DirectSite.SiteA, spoilt, Cancel);
        var judged = Assert.Single(pulled.Delivered, d => d.Id == atHead.Id);
        AssertSetup(buffered ? judged.Buffered is not null : judged.Disposition?.Kind == DispositionKind.Rejected, $"the change at A's head to be {(buffered ? "buffered" : "rejected")} at B ({judged.Disposition})");
        var cursor = (await b.Read(r => r.Cursor(stream, default)))!;
        Assert.Equal((head, atHead.Id), (cursor.ReceivedSequence, cursor.ReceivedChangeId));

        Assert.Equal(ExchangeOutcome.Completed, (await a.PullFrom(b)).Outcome);
        Assert.Equal(ExchangeOutcome.Completed, (await b.PullFrom(a)).Outcome);
        Assert.False(await GoneBack(a));
        Assert.False(await GoneBack(b));

        // A put back, writing another change at the same position, is shown by the same report.
        await backup.Site.Start(Cancel);
        (await backup.Site.CreateProject(admin, "p2", "Q", Cancel)).AssertCommitted();
        AssertSetup((await backup.Read(r => r.Counter(default)))!.Head == head, "the put-back instance to write at the same position");
        Assert.Equal(ExchangeOutcome.GoneBack, (await backup.PullFrom(b)).Outcome);
        Assert.True(await GoneBack(backup));
        Assert.False(await GoneBack(b));
    }

    // I-10: where the instance no longer holds a row at the position a report names, nothing is
    // concluded: the origin pruned the change at its head that its peer reports.
    [Fact]
    public async Task A_row_pruned_at_the_reported_position_stops_neither_side()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await Settle(a, b);
        Advance(TimeSpan.FromDays(91), a, b);
        await Settle(a, b);
        await a.Site.PruneChangeLog(Cancel);
        var counter = (await a.Read(r => r.Counter(default)))!;
        AssertSetup(
            await a.Read(r => r.ChangeAt(new Coordinates(counter.Stream!.Value.Site, counter.Stream!.Value.Incarnation, counter.Head), default)) is null,
            "A to have pruned the change at its head");
        AssertSetup((await b.Read(r => r.Cursor(counter.Stream!.Value, default)))!.ReceivedSequence == counter.Head, "B to have received A's stream to its head");

        Assert.Equal(ExchangeOutcome.Completed, (await a.PullFrom(b)).Outcome);
        Assert.Equal(ExchangeOutcome.Completed, (await b.PullFrom(a)).Outcome);
        Assert.False(await GoneBack(a));
        Assert.False(await GoneBack(b));
    }

    // I-10: the head the comparison reads is the one under the exclusion after the report arrived. A
    // local write of the puller commits while its request is with the peer, and the peer, pulling
    // meanwhile, receives it and reports it: the report is beyond the head the puller had when it asked,
    // and still no evidence that it went back.
    [Fact]
    public async Task A_local_write_committed_between_the_peers_report_and_the_comparison_stops_no_one()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        var meanwhile = new BeforeAnswerLink(new DirectLink(b.Site, DirectSite.SiteA), async () =>
        {
            (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
            await b.PullFrom(a);
        });

        var pulled = await a.Site.OpenPull(DirectSite.SiteB, meanwhile, Cancel);

        var head = (await a.Read(r => r.Counter(default)))!;
        AssertSetup((await b.Read(r => r.Cursor(head.Stream!.Value, default)))!.ReceivedSequence == head.Head, "B to have received the write made meanwhile");
        Assert.Equal(ExchangeOutcome.Completed, pulled.Outcome);
        Assert.False(await GoneBack(a));
    }

    // I-10 and I-9: a pull of a stream asked with no handshake before it judges for itself whether the
    // site takes part. One that has gone back asks nothing. One put back, asked with no handshake by
    // its peer from beyond what it has written, stops and serves nothing.
    [Fact]
    public async Task A_pull_of_a_stream_with_no_handshake_before_it_is_safe_on_either_side()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await using var backup = await a.Backup();
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        var stream = (await a.Read(r => r.Counter(default)))!.Stream!.Value;
        var through = new Sequence(long.MaxValue);

        // A pull of a stream alone, with no handshake: it names the change received, and nothing stops.
        var single = await b.Site.PullChanges(DirectSite.SiteA, new DirectLink(a.Site, DirectSite.SiteB), stream, through, null, null, Cancel);
        Assert.Equal(ExchangeOutcome.Completed, single.Outcome);
        Assert.NotEmpty(single.Delivered);
        Assert.False(await GoneBack(a));

        // The instance put back is asked by B, with no handshake, from beyond what it has written.
        await backup.Site.Start(Cancel);
        var counted = new BeforeAnswerLink(new DirectLink(backup.Site, DirectSite.SiteB), () => Task.CompletedTask);
        var asked = await b.Site.PullChanges(DirectSite.SiteA, counted, stream, through, null, null, Cancel);
        Assert.NotEqual(ExchangeOutcome.Completed, asked.Outcome);
        Assert.Empty(asked.Delivered);
        Assert.True(await GoneBack(backup));
        Assert.False(await GoneBack(b));

        // Having gone back, it asks nothing, with no handshake either.
        var bStream = (await b.Read(r => r.Counter(default)))!.Stream!.Value;
        var none = new BeforeAnswerLink(new DirectLink(b.Site, DirectSite.SiteA), () => Task.CompletedTask);
        var refused = await backup.Site.PullChanges(DirectSite.SiteB, none, bStream, through, null, null, Cancel);
        Assert.Equal(ExchangeOutcome.Unreachable, refused.Outcome);
        Assert.Equal(0, none.Asked);
    }

    // I-10: a received cursor that keeps no identifier, as one written before identifiers were kept,
    // is no evidence: an instance put back below it is not stopped by its report, in either direction,
    // and neither is the peer.
    [Fact]
    public async Task A_cursor_with_no_identifier_is_no_evidence()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await using var backup = await a.Backup();
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await b.PullFrom(a);
        var stream = (await a.Read(r => r.Counter(default)))!.Stream!.Value;
        await b.Store.Transactions.Run(new Rewrite(async w => await w.Put((await w.Cursor(stream, Cancel))! with { ReceivedChangeId = null }, Cancel)), Cancel);

        await backup.Site.Start(Cancel);
        AssertSetup(
            (await backup.Read(r => r.Counter(default)))!.Head < (await b.Read(r => r.Cursor(stream, default)))!.ReceivedSequence,
            "the put-back instance to be behind what B received of its stream");

        Assert.Equal(ExchangeOutcome.Completed, (await b.PullFrom(backup)).Outcome);
        Assert.NotEqual(ExchangeOutcome.GoneBack, (await backup.PullFrom(b)).Outcome);
        Assert.False(await GoneBack(backup));
        Assert.False(await GoneBack(b));
    }

    private static ChangeEnvelope Next(ChangeEnvelope like, long sequence) =>
        WireChange.Of(like) is var wire
            ? (wire with
            {
                Id = new ChangeId(Guid.Parse($"01900000-0000-7000-8000-{sequence:x12}")),
                Coordinates = like.Coordinates with { Sequence = new Sequence(sequence) },
            }).ToEnvelope()
            : like;

    private static async Task<bool> GoneBack(DirectSite site) => (await site.Read(r => r.State(default)))?.GoneBack ?? false;

    private static async Task Settle(DirectSite a, DirectSite b)
    {
        for (var round = 0; round < 3; round++)
        {
            await a.PullFrom(b);
            await b.PullFrom(a);
        }
    }

    private static void Advance(TimeSpan duration, params DirectSite[] sites)
    {
        foreach (var site in sites)
        {
            site.Clock.Advance(duration);
        }
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");

    /// <summary>Notes changes of a stream as admitted, reading how far the stream counts as received before, after the first and after the second; keeps nothing.</summary>
    private sealed class Admitting(OriginStream stream, ChangeEnvelope following, ChangeEnvelope afterGap) : ISiteTransaction<(Sequence, Sequence, Sequence)>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<(Sequence, Sequence, Sequence)>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var context = new ApplyContext(writer, counter!, cancellationToken) { Fetched = stream };
            var before = await context.Received(stream);
            await context.Admitted(following);
            var after = await context.Received(stream);
            await context.Admitted(afterGap);
            return TransactionEnd<(Sequence, Sequence, Sequence)>.RolledBack((before, after, await context.Received(stream)));
        }
    }

    /// <summary>Retires the stream's incarnation at its origin's site row with the fence given, and commits.</summary>
    private sealed class Retiring(OriginStream stream, Sequence fence) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var row = (await writer.Sites(cancellationToken)).Single(s => s.Id == stream.Site);
            writer.Replace(row with
            {
                RetiredIncarnations = new ValueMap<IncarnationId, Sequence>(row.RetiredIncarnations.Append(KeyValuePair.Create(stream.Incarnation, fence))),
            });
            return TransactionEnd<bool>.Committed(true, null);
        }
    }

    /// <summary>A write of the test's own, committed under the exclusion.</summary>
    private sealed class Rewrite(Func<ISiteWriter, Task> write) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            await write(writer);
            return TransactionEnd<bool>.Committed(true, null);
        }
    }

    /// <summary>A link whose answers of changes have each change rewritten as the test says.</summary>
    private sealed class RewritingLink(IPeerLink inner, Func<WireChange, WireChange> rewrite) : IPeerLink
    {
        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken)
        {
            var answer = await inner.Send(request, cancellationToken);
            return answer is not null && ReplicationMessage.FromBytes(answer) is ChangesAnswer changes
                ? (changes with { Changes = [.. changes.Changes.Select(rewrite)] }).ToBytes()
                : answer;
        }
    }

    /// <summary>A link that runs an action before each request reaches the peer, and counts the requests.</summary>
    private sealed class BeforeAnswerLink(IPeerLink inner, Func<Task> before) : IPeerLink
    {
        public int Asked { get; private set; }

        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken)
        {
            Asked++;
            await before();
            return await inner.Send(request, cancellationToken);
        }
    }
}
