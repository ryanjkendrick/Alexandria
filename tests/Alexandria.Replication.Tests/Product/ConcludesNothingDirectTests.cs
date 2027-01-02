using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// I-7 and I-10 as decision 104 completes them (cases C-143 and C-144), driven directly on site services
// for what the case tests do not pin down. (1) A responder that holds another change than a request
// names, of a stream of its own site, and concludes nothing of itself, says that it holds another change
// there, whichever of the three reasons it has; a restore's mark of a stream of the peer's own site falls
// on that word to exactly what the restore has received, and only on the word of the peer's current
// incarnation. (2) A report of how far a side has received gives the streams whose incarnation it does
// not know apart from the incarnations it knows: what a site shows of those does not gain them, nor do
// the retention heads kept of the peer or a restore's fence and mark; only the alert of a stream an older
// instance of the peer alone received reads them, and not before the peer's current incarnation has
// reported, nor where nothing lies above the fence.
public sealed class ConcludesNothingDirectTests
{
    private static readonly SiteId SiteC = new(Guid.Parse("0c000000-0000-0000-0000-0000000000ea"));
    private static readonly IncarnationId OlderInstance = new(Guid.Parse("01900000-0000-7000-8000-0000000f0c01"));
    private static readonly IncarnationId UnknownIncarnation = new(Guid.Parse("01900000-0000-7000-8000-0000000f0c02"));
    private static readonly ChangeId Forged = new(Guid.Parse("01900000-0000-7000-8000-0000000f0c03"));

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Why a responder does not know the puller as the peer's current incarnation.</summary>
    public enum Puller
    {
        /// <summary>The responder holds no row of the puller's site.</summary>
        NoRowOfItsSite,

        /// <summary>The responder knows the incarnation the request names as an older instance of the peer.</summary>
        KnownAsOlder,

        /// <summary>The request names no incarnation.</summary>
        NamesNone,
    }

    /// <summary>Which instance of the peer an answer says it comes from.</summary>
    public enum Sender
    {
        Current,
        Older,
        None,
    }

    // (1), I-10: A#2, restored from a backup of A and opened degraded, is asked for A's earlier stream
    // from a change it does not hold there. In each of the three situations it concludes nothing of
    // itself, serves nothing of the stream and says that it holds another change there.
    [Theory]
    [InlineData(Puller.NoRowOfItsSite)]
    [InlineData(Puller.KnownAsOlder)]
    [InlineData(Puller.NamesNone)]
    public async Task A_responder_that_concludes_nothing_of_its_own_stream_says_it_holds_another_change(Puller puller)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        if (puller != Puller.NoRowOfItsSite)
        {
            await Settle(a, b);
        }

        var old = (await a.Read(r => r.Counter(default)))!;
        await using var a2 = await a.Backup();
        await OpenDegraded(a2, DirectSite.SiteB);
        AssertSetup(await HoldsRowOf(a2, DirectSite.SiteB) == (puller != Puller.NoRowOfItsSite), $"A#2 to hold a row of site B only where the case asks ({puller})");
        var request = new ChangesRequest(a2.Clock.GetUtcNow(), old.Stream!.Value, old.Head, new Sequence(long.MaxValue), 10)
        {
            AfterChangeId = Forged,
            Reporter = puller switch
            {
                Puller.NoRowOfItsSite => (await b.Read(r => r.Counter(default)))!.Incarnation,
                Puller.KnownAsOlder => OlderInstance,
                _ => null,
            },
        };

        var answer = Assert.IsType<ChangesAnswer>(ReplicationMessage.FromBytes(await a2.Site.Respond(DirectSite.SiteB, request.ToBytes(), Cancel)));

        Assert.True(answer.HoldsAnother, "I-10 (decision 104): the responder says that it holds another change there.");
        Assert.Empty(answer.Changes);
        Assert.False(await GoneBack(a2));
    }

    // (1), I-7: B#2, restored from a backup that holds A's stream to s1 and stopped before its replay,
    // has a mark of A's stream at A's head s2. Told by A's current incarnation that it holds another
    // change where B#2 asks from, the mark falls to s1 exactly; told so by an older instance, or by an
    // answer that names none, it does not move.
    [Theory]
    [InlineData(Sender.Current)]
    [InlineData(Sender.Older)]
    [InlineData(Sender.None)]
    public async Task A_restores_mark_falls_to_exactly_what_it_has_received_and_only_on_the_word_of_the_peers_current_incarnation(Sender sender)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await Settle(a, b);
        await using var b2 = await b.Backup();
        (await a.Site.CreateProject(admin, "p2", "Q", Cancel)).AssertCommitted();
        var counterA = (await a.Read(r => r.Counter(default)))!;
        var streamA = counterA.Stream!.Value;
        await b2.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: true) { Peer = DirectSite.SiteA }, new DirectLink(a.Site, DirectSite.SiteB), Cancel);
        var before = (await b2.Read(r => r.State(default)))!;
        var received = (await b2.Read(r => r.Cursor(streamA, default)))!.ReceivedSequence;
        AssertSetup(!before.MarkPending && before.HighWaterMark.GetValueOrDefault(streamA) == counterA.Head, "B#2's mark of A's stream to be A's head");
        AssertSetup(received > Sequence.Zero && received < counterA.Head, "B#2 to have received some of A's stream, and less than its mark");
        IncarnationId? reporter = sender switch
        {
            Sender.Current => counterA.Incarnation,
            Sender.Older => OlderInstance,
            _ => null,
        };

        var pulled = await b2.Site.PullChanges(DirectSite.SiteA, new HoldsAnotherLink(reporter), streamA, new Sequence(long.MaxValue), null, null, null, Cancel);

        Assert.Equal(ExchangeOutcome.Completed, pulled.Outcome);
        Assert.Empty(pulled.Delivered);
        Assert.Equal(sender == Sender.Current ? received : counterA.Head, (await b2.Read(r => r.State(default)))!.HighWaterMark[streamA]);
        Assert.Equal(received, (await b2.Read(r => r.Cursor(streamA, default)))!.ReceivedSequence);
        Assert.False(await GoneBack(b2));
    }

    // (2), I-10: A#2, restored from a backup and opened degraded, holds A's earlier stream retired with
    // the fence of what the backup held. An older instance of B shows that it has received more of that
    // stream, which it does not know: before B's current incarnation has reported, nothing is raised, and
    // the showing is not kept. Once it has reported, the next showing raises the alert, at the first
    // sequence above the fence.
    [Fact]
    public async Task The_alert_is_not_raised_before_the_peers_current_incarnation_has_reported_and_the_showing_is_not_kept()
    {
        var (a, b, a2, old, fence) = await RestoredOpenedDegraded();
        await using var siteA = a;
        await using var siteB = b;
        await using var restored = a2;

        Assert.Equal(ExchangeOutcome.Completed, (await restored.Site.OpenPull(DirectSite.SiteB, OlderShowing(b, old, new Sequence(fence.Value + 2)), Cancel)).Outcome);
        await AssertParted(restored, null);

        Assert.Equal(ExchangeOutcome.Completed, (await restored.PullFrom(b)).Outcome);
        AssertSetup((await restored.Read(r => r.State(default)))!.PeerReportedBy == (await b.Read(r => r.Counter(default)))!.Incarnation, "B's current incarnation to have reported to A#2");
        await AssertParted(restored, null);

        Assert.Equal(ExchangeOutcome.Completed, (await restored.Site.OpenPull(DirectSite.SiteB, OlderShowing(b, old, new Sequence(fence.Value + 2)), Cancel)).Outcome);
        await AssertParted(restored, new Coordinates(old.Site, old.Incarnation, new Sequence(fence.Value + 1)));
        Assert.Equal(fence, await FenceOf(restored, old));
    }

    // (2), I-10: shown at the fence and no further, and naming the change A#2 holds there, nothing lies above
    // it and nothing is raised; one more raises the alert at the first sequence above the fence. Another
    // change named at the fence is C-164's.
    [Fact]
    public async Task The_alert_is_not_raised_where_nothing_lies_above_the_fence()
    {
        var (a, b, a2, old, fence) = await RestoredOpenedDegraded();
        await using var siteA = a;
        await using var siteB = b;
        await using var restored = a2;
        Assert.Equal(ExchangeOutcome.Completed, (await restored.PullFrom(b)).Outcome);

        var held = (await restored.Read(r => r.ChangeAt(new Coordinates(old.Site, old.Incarnation, fence), default)))!.Id;
        Assert.Equal(ExchangeOutcome.Completed, (await restored.Site.OpenPull(DirectSite.SiteB, OlderShowing(b, old, fence, held), Cancel)).Outcome);
        await AssertParted(restored, null);

        Assert.Equal(ExchangeOutcome.Completed, (await restored.Site.OpenPull(DirectSite.SiteB, OlderShowing(b, old, new Sequence(fence.Value + 1)), Cancel)).Outcome);
        await AssertParted(restored, new Coordinates(old.Site, old.Incarnation, new Sequence(fence.Value + 1)));
    }

    // (2), I-5, I-10: B holds changes of a stream whose incarnation it does not know. Its report, in its
    // request, its answer and its answer to the incarnation call, gives that stream apart from the
    // incarnations it knows; what B shows of the incarnations it knows does not gain it.
    [Fact]
    public async Task A_stream_of_an_unknown_incarnation_is_reported_and_not_shown_among_the_known_incarnations()
    {
        var (a, b, _) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        var unknown = new OriginStream(SiteC, UnknownIncarnation);
        await HoldUnknownStream(b, unknown, new Sequence(3));

        var toB = new RecordingLink(new DirectLink(b.Site, DirectSite.SiteA));
        var toA = new RecordingLink(new DirectLink(a.Site, DirectSite.SiteB));
        Assert.Equal(ExchangeOutcome.Completed, (await a.Site.Pull(DirectSite.SiteB, toB, Cancel)).Outcome);
        Assert.Equal(ExchangeOutcome.Completed, (await b.Site.Pull(DirectSite.SiteA, toA, Cancel)).Outcome);
        var call = Assert.IsType<IncarnationsAnswer>(ReplicationMessage.FromBytes(await b.Site.Respond(DirectSite.SiteA, new IncarnationsRequest(b.Clock.GetUtcNow()).ToBytes(), Cancel)));

        var answer = Assert.IsType<PullAnswer>(toB.Answers.Select(x => ReplicationMessage.FromBytes(x)).First(m => m is PullAnswer));
        var request = Assert.IsType<PullRequest>(toA.Requests.Select(x => ReplicationMessage.FromBytes(x)).First(m => m is PullRequest));
        foreach (var (reported, known) in new[] { (answer.UnknownStreams, answer.Incarnations), (request.UnknownStreams, request.Incarnations), (call.UnknownStreams, call.Incarnations) })
        {
            var entry = Assert.Single(reported, s => s.Stream == unknown);
            Assert.Equal(new Sequence(3), entry.Head);
            Assert.Equal(Forged, entry.HeadChangeId);
            Assert.DoesNotContain(known, i => i.Stream == unknown);
        }

        Assert.DoesNotContain((await b.Site.ObserveReplication(Cancel)).Incarnations, i => i.Stream == unknown);
    }

    // (2), X-3: what A keeps of B's report, the heads that retention reads and the incarnations kept for
    // the dashboard, on either side of an exchange, holds nothing of a stream B reports apart.
    [Fact]
    public async Task The_heads_kept_of_the_peer_are_not_fed_by_a_stream_reported_apart()
    {
        var (a, b, _) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        var unknown = new OriginStream(SiteC, UnknownIncarnation);
        await HoldUnknownStream(b, unknown, new Sequence(3));

        Assert.Equal(ExchangeOutcome.Completed, (await a.PullFrom(b)).Outcome);
        var afterPull = Assert.Single(await a.Read(r => r.Peers(default)), p => p.Site == DirectSite.SiteB);
        Assert.NotEmpty(afterPull.LastReportedHeads);
        Assert.False(afterPull.LastReportedHeads.ContainsKey(unknown), "X-3: the heads kept of the peer are of the incarnations it knows.");
        Assert.DoesNotContain(afterPull.LastReportedIncarnations.Incarnations, i => i.Site == unknown.Site && i.Incarnation == unknown.Incarnation);

        Assert.Equal(ExchangeOutcome.Completed, (await b.PullFrom(a)).Outcome);
        var afterRequest = Assert.Single(await a.Read(r => r.Peers(default)), p => p.Site == DirectSite.SiteB);
        Assert.NotEmpty(afterRequest.LastReportedIncarnations.Incarnations);
        Assert.DoesNotContain(afterRequest.LastReportedIncarnations.Incarnations, i => i.Site == unknown.Site && i.Incarnation == unknown.Incarnation);
    }

    // (2), I-7: B holds changes of a stream of A's site whose incarnation B does not know. A restore of
    // A, rejoining, hears of it in the answer to its incarnation call and in its replay: it takes no
    // fence and no mark from it, knows no such incarnation, and opens.
    [Fact]
    public async Task A_restores_fence_and_mark_are_not_fed_by_a_stream_reported_apart()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await Settle(a, b);
        var unknown = new OriginStream(DirectSite.SiteA, UnknownIncarnation);
        await HoldUnknownStream(b, unknown, new Sequence(5));
        await using var a2 = await a.Backup();

        await a2.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: true) { Peer = DirectSite.SiteB }, new DirectLink(b.Site, DirectSite.SiteA), Cancel);
        var adopted = (await a2.Read(r => r.State(default)))!;
        Assert.False(adopted.MarkPending);
        Assert.False(adopted.HighWaterMark.ContainsKey(unknown), "I-7: the mark is of the incarnations the peer knows.");
        Assert.Null(await FenceOf(a2, unknown));

        Assert.Equal(ExchangeOutcome.Completed, (await a2.PullFrom(b)).Outcome);
        Assert.Equal(RestorePhase.Open, (await a2.Site.CompleteRestore(new DirectLink(b.Site, DirectSite.SiteA), Cancel)).Phase);
        Assert.Null(await FenceOf(a2, unknown));
        Assert.DoesNotContain((await a2.Site.ObserveReplication(Cancel)).Incarnations, i => i.Stream == unknown);
    }

    /// <summary>
    /// A writes a project and the pair settles; A#2 is restored, rejoining, from a backup taken then, with
    /// B out of reach, and opens degraded on the acknowledgement: it holds A's earlier stream retired, with
    /// the fence of what the backup held, and no report of B's current incarnation since its load.
    /// </summary>
    private static async Task<(DirectSite A, DirectSite B, DirectSite Restored, OriginStream Old, Sequence Fence)> RestoredOpenedDegraded()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await Settle(a, b);
        var old = (await a.Read(r => r.Counter(default)))!;
        var a2 = await a.Backup();
        await OpenDegraded(a2, DirectSite.SiteB);
        var fence = await FenceOf(a2, old.Stream!.Value);
        AssertSetup(fence == old.Head, "A#2 to hold A's earlier stream retired with the fence of what the backup held");
        AssertSetup((await a2.Read(r => r.State(default)))!.PeerReportedBy is null, "no report of B's current incarnation since A#2's load");
        return (a, b, a2, old.Stream!.Value, fence!.Value);
    }

    /// <summary>
    /// A link to B whose handshake answers come from an older instance of B, as the answer names it, which
    /// reports that it has received <paramref name="stream"/> to <paramref name="head"/> without knowing
    /// its incarnation, and names <paramref name="named"/> there, or <see cref="Forged"/>.
    /// </summary>
    private static RewritingAnswerLink OlderShowing(DirectSite b, OriginStream stream, Sequence head, ChangeId? named = null) =>
        new(new DirectLink(b.Site, DirectSite.SiteA), answer => answer with
        {
            Reporter = OlderInstance,
            UnknownStreams = [new ReceivedStream(stream, head) { HeadChangeId = named ?? Forged }],
        });

    private static async Task OpenDegraded(DirectSite restored, SiteId peer)
    {
        await restored.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: true, StopBeforeReplay: false) { Peer = peer }, new Unanswered(), Cancel);
        var opened = await restored.Site.CompleteRestore(new Unanswered(), Cancel);
        AssertSetup(opened.Mode == ServiceMode.OpenDegraded, $"the restore to open degraded ({opened.Phase}, {opened.Mode})");
    }

    /// <summary>Gives <paramref name="site"/> a received cursor of <paramref name="stream"/>, applied, naming <see cref="Forged"/> at its head.</summary>
    private static async Task HoldUnknownStream(DirectSite site, OriginStream stream, Sequence head)
    {
        await site.Store.Transactions.Run(
            new Rewrite(async w => await w.Put(
                new ReplicationCursorRow
                {
                    OriginSite = stream.Site,
                    OriginIncarnation = stream.Incarnation,
                    ReceivedSequence = head,
                    ReceivedChangeId = Forged,
                    AppliedWatermark = head,
                },
                Cancel)),
            Cancel);
        AssertSetup(!(await site.Read(r => r.Sites(default))).Any(s => s.Id == stream.Site && (s.CurrentIncarnation == stream.Incarnation || s.RetiredIncarnations.ContainsKey(stream.Incarnation))), "the site to know no incarnation of the stream");
    }

    private static async Task<Sequence?> FenceOf(DirectSite site, OriginStream stream) =>
        (await site.Read(r => r.Sites(default))).FirstOrDefault(s => s.Id == stream.Site) is { } row && row.RetiredIncarnations.TryGetValue(stream.Incarnation, out var fence)
            ? fence
            : null;

    private static async Task<bool> HoldsRowOf(DirectSite site, SiteId other) =>
        (await site.Read(r => r.Sites(default))).Any(s => s.Id == other);

    /// <summary>The alert of a parted stream at <paramref name="site"/>: one, naming B and the position given, or none.</summary>
    private static async Task AssertParted(DirectSite site, Coordinates? position)
    {
        var alerts = (await site.Site.ObserveReport(Cancel)).Alerts.Where(x => x.Kind == SiteAlertKind.StreamParted).ToList();
        if (position is null)
        {
            Assert.Empty(alerts);
            return;
        }

        var alert = Assert.Single(alerts);
        Assert.Equal(position, alert.Position);
        Assert.Equal(DirectSite.SiteB, alert.Origin);
    }

    private static async Task<bool> GoneBack(DirectSite site) => (await site.Read(r => r.State(default)))?.GoneBack ?? false;

    private static async Task Settle(DirectSite a, DirectSite b)
    {
        for (var round = 0; round < 3; round++)
        {
            await a.PullFrom(b);
            await b.PullFrom(a);
        }
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");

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

    /// <summary>A link that answers every request for changes with the word that the responder holds another change there, from the sender given.</summary>
    private sealed class HoldsAnotherLink(IncarnationId? sender) : IPeerLink
    {
        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken)
        {
            var asked = (ChangesRequest)ReplicationMessage.FromBytes(request);
            return Task.FromResult<byte[]?>(new ChangesAnswer(asked.WallClock, asked.Stream, []) { HoldsAnother = true, Reporter = sender }.ToBytes());
        }
    }

    /// <summary>A link whose handshake answers are rewritten as the test says.</summary>
    private sealed class RewritingAnswerLink(IPeerLink inner, Func<PullAnswer, PullAnswer> rewrite) : IPeerLink
    {
        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken)
        {
            var answer = await inner.Send(request, cancellationToken);
            return answer is not null && ReplicationMessage.FromBytes(answer) is PullAnswer pull ? rewrite(pull).ToBytes() : answer;
        }
    }

    /// <summary>A link that keeps every request and answer that passes through it.</summary>
    private sealed class RecordingLink(IPeerLink inner) : IPeerLink
    {
        public List<byte[]> Requests { get; } = [];

        public List<byte[]> Answers { get; } = [];

        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var answer = await inner.Send(request, cancellationToken);
            if (answer is not null)
            {
                Answers.Add(answer);
            }

            return answer;
        }
    }

    /// <summary>A link through which nothing is ever answered: the peer is out of reach.</summary>
    private sealed class Unanswered : IPeerLink
    {
        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);
    }
}
