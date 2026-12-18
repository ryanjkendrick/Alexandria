using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// K-1 (decision 102, case C-142) driven directly on site services: where an older instance of the peer
// serves the stream it writes under from is kept beside the report of the peer's current incarnation,
// on either side of an exchange, and raises the alert of pruned history while the site needs any of
// those changes. The older instance here is B as it ran before its backup was restored: it wrote what A
// never received, learns from A that it is retired, and fences itself above the fence A knows. Its
// pruning is shown by rewriting where it says it serves its stream from, since its log could be pruned
// only once A had acknowledged the changes. Also K-4 (decision 102 (2)): the answer that shows a site
// that it has gone back ends the alert of the peer's refusal as deregistered.
public sealed class OlderInstancePrunedDirectTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // The puller's side: the older instance's answer raises the fence A knows, and says that it serves
    // its own stream only from above what A holds. A keeps that, raises the alert naming B, and takes
    // nothing of the stream; the answer acknowledges nothing and makes no peer current.
    [Fact]
    public async Task An_older_instances_answer_that_it_has_pruned_its_own_stream_raises_the_alert_at_the_puller()
    {
        await using var world = await World.Create();
        var answeredBy = (await world.A.Read(r => r.Peers(default))).Single().LastSuccessAnsweredBy;
        AssertSetup(!await PrunedHistoryAlert(world.A), "no alert before the older instance answers");

        await world.A.Site.Pull(DirectSite.SiteB, world.PrunedAnswer(), Cancel);

        Assert.Equal<Sequence?>(world.Written, await world.FenceAtA());
        Assert.Equal(world.Held, await world.HeldAtA());
        Assert.True(await PrunedHistoryAlert(world.A));
        var row = (await world.A.Read(r => r.Peers(default))).Single();
        Assert.Equal(world.PrunedFrom, row.OlderInstancesServeFrom[world.Old.Incarnation]);
        Assert.Equal(answeredBy, row.LastSuccessAnsweredBy);
    }

    // The responder's side: the older instance, fenced, says the same in its pull request.
    [Fact]
    public async Task An_older_instances_request_that_it_has_pruned_its_own_stream_raises_the_alert_at_the_responder()
    {
        await using var world = await World.Create();

        await world.B.Site.Pull(DirectSite.SiteA, world.PrunedRequest(), Cancel);

        Assert.Equal<Sequence?>(world.Written, await world.FenceAtA());
        Assert.True(await PrunedHistoryAlert(world.A));
        Assert.Equal(world.PrunedFrom, (await world.A.Read(r => r.Peers(default))).Single().OlderInstancesServeFrom[world.Old.Incarnation]);
    }

    // The report of the peer's current incarnation, on either side, replaces its own report and not
    // what the older instance said.
    [Fact]
    public async Task The_alert_survives_the_next_report_of_the_peers_current_incarnation()
    {
        await using var world = await World.Create();
        await world.A.Site.Pull(DirectSite.SiteB, world.PrunedAnswer(), Cancel);
        AssertSetup(await PrunedHistoryAlert(world.A), "the alert after the older instance's answer");

        Assert.Equal(ExchangeOutcome.Completed, (await world.A.PullFrom(world.Current)).Outcome);
        Assert.Equal(ExchangeOutcome.Completed, (await world.Current.PullFrom(world.A)).Outcome);

        Assert.True(await PrunedHistoryAlert(world.A));
    }

    // Judged when asked: once A has received those changes, here from an answer that names no
    // reporting incarnation and so keeps and replaces nothing, it needs them no longer and the alert
    // ends, though the entry is still on the row.
    [Fact]
    public async Task The_alert_ends_when_the_site_needs_those_changes_no_longer()
    {
        await using var world = await World.Create();
        await world.A.Site.Pull(DirectSite.SiteB, world.PrunedAnswer(), Cancel);
        AssertSetup(await PrunedHistoryAlert(world.A), "the alert after the older instance's answer");

        await world.A.Site.Pull(DirectSite.SiteB, world.Answer(a => a with { Reporter = null }), Cancel);

        AssertSetup(await world.HeldAtA() == world.Written, "A to have received the older instance's stream to its fence");
        AssertSetup((await world.A.Read(r => r.Peers(default))).Single().OlderInstancesServeFrom.ContainsKey(world.Old.Incarnation), "the entry still on the row");
        Assert.False(await PrunedHistoryAlert(world.A));
    }

    // Only the stream the reporting instance writes under: an instance writing under another
    // incarnation, telling of the same stream pruned, raises nothing and keeps nothing.
    [Fact]
    public async Task What_an_older_instance_says_of_another_stream_raises_nothing()
    {
        await using var world = await World.Create();
        var other = new IncarnationId(Guid.Parse("01900000-0000-7000-8000-0000000f0c42"));
        await world.A.Store.Transactions.Run(new Retiring(new OriginStream(DirectSite.SiteB, other), Sequence.Zero), Cancel);

        await world.A.Site.Pull(DirectSite.SiteB, world.Answer(a => Pruned(a, world.Old, world.PrunedFrom) with { Reporter = other }), Cancel);

        AssertSetup(await world.FenceAtA() == world.Written, "A to need the older stream up to its raised fence");
        Assert.False(await PrunedHistoryAlert(world.A));
        Assert.Empty((await world.A.Read(r => r.Peers(default))).Single().OlderInstancesServeFrom);
    }

    // Several older instances each keep their own: a later report of one replaces its entry alone.
    [Fact]
    public async Task Each_older_instance_keeps_its_own_entry()
    {
        await using var world = await World.Create();
        await world.A.Site.Pull(DirectSite.SiteB, world.PrunedAnswer(), Cancel);
        var other = new IncarnationId(Guid.Parse("01900000-0000-7000-8000-0000000f0c43"));
        var otherStream = new OriginStream(DirectSite.SiteB, other);
        await world.A.Store.Transactions.Run(new Retiring(otherStream, new Sequence(5)), Cancel);

        // The older instance's real answer tells of that incarnation already, as A's request did; its
        // report there says it serves the stream only from above what A holds. The answer also tells
        // of the first older stream served from its start, which replaces nothing.
        await world.A.Site.Pull(
            DirectSite.SiteB,
            world.Answer(a => a with
            {
                Reporter = other,
                Incarnations = [.. a.Incarnations.Select(i => i.Stream == otherStream ? i with { Head = new Sequence(5), Lowest = new Sequence(4) } : i)],
            }),
            Cancel);

        var kept = (await world.A.Read(r => r.Peers(default))).Single().OlderInstancesServeFrom;
        Assert.Equal(world.PrunedFrom, kept[world.Old.Incarnation]);
        Assert.Equal(new Sequence(4), kept[other]);
        Assert.True(await PrunedHistoryAlert(world.A));
    }

    // It stops nothing I-7 does not stop: a restore of A whose mark the older instance's stream has
    // reached, told by that instance that it has pruned what lies above, raises the alert and opens.
    [Fact]
    public async Task The_alert_stops_no_restore()
    {
        await using var world = await World.Create();
        await using var restored = await world.A.Backup();
        await restored.Site.RestoreBackup(
            new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: false) { Peer = DirectSite.SiteB },
            new DirectLink(world.Current.Site, DirectSite.SiteA),
            Cancel);
        await restored.PullFrom(world.Current);

        await restored.Site.Pull(DirectSite.SiteB, world.PrunedAnswer(), Cancel);
        AssertSetup(await PrunedHistoryAlert(restored), "the restore to raise the alert");

        await restored.PullFrom(world.Current);
        var completed = await restored.Site.CompleteRestore(Cancel);
        Assert.Equal(RestorePhase.Open, completed.Phase);
        Assert.False((await restored.Read(r => r.State(default)))!.PrunedHistory);
        Assert.True(await PrunedHistoryAlert(restored));
    }

    // Kept through a deregistration and a registration again: the older instance, fenced, may never
    // report again, and the site still needs those changes.
    [Fact]
    public async Task The_entry_is_kept_through_a_registration_again()
    {
        await using var world = await World.Create();
        await world.A.Site.Pull(DirectSite.SiteB, world.PrunedAnswer(), Cancel);
        (await world.A.Site.DeregisterPeer(world.Administrator, DirectSite.SiteB, Cancel)).AssertCommitted();
        AssertSetup(!await PrunedHistoryAlert(world.A), "no alert of a deregistered peer");

        (await world.A.Site.RegisterPeer(world.Administrator, DirectSite.SiteB, Cancel)).AssertCommitted();

        Assert.True(await PrunedHistoryAlert(world.A));
    }

    // K-4 (decision 102 (2)): a put-back instance of A, refused by B as deregistered, is registered
    // again by B; B's next answer shows it that it has gone back, and that answer ends the alert of
    // the refusal, though nothing lifts the fence.
    [Fact]
    public async Task The_answer_that_shows_a_site_that_it_has_gone_back_ends_the_alert_of_the_refusal()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        await using var putBack = await a.Backup();
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await b.PullFrom(a);
        (await b.Site.DeregisterPeer(admin, DirectSite.SiteA, Cancel)).AssertCommitted();
        await putBack.Site.Start(Cancel);
        await putBack.PullFrom(b);
        AssertSetup((await putBack.Site.ObserveReport(Cancel)).Alerts.Any(x => x.Kind == SiteAlertKind.DeregisteredByPeer), "the put-back instance to show the refusal");
        (await b.Site.RegisterPeer(admin, DirectSite.SiteA, Cancel)).AssertCommitted();

        Assert.Equal(ExchangeOutcome.GoneBack, (await putBack.PullFrom(b)).Outcome);

        var alerts = (await putBack.Site.ObserveReport(Cancel)).Alerts.Select(x => x.Kind).ToList();
        Assert.Contains(SiteAlertKind.GoneBack, alerts);
        Assert.DoesNotContain(SiteAlertKind.DeregisteredByPeer, alerts);
    }

    private static async Task<bool> PrunedHistoryAlert(DirectSite site) =>
        (await site.Site.ObserveReport(Cancel)).Alerts.Any(x => x.Kind == SiteAlertKind.PrunedHistory && x.Origin == DirectSite.SiteB);

    /// <summary>The answer with the stream given served only from <paramref name="from"/>, as if its writer had pruned below it.</summary>
    private static PullAnswer Pruned(PullAnswer answer, OriginStream stream, Sequence from) =>
        answer with { Incarnations = [.. answer.Incarnations.Select(i => i.Stream == stream ? i with { Lowest = from } : i)] };

    private static async Task Settle(DirectSite a, DirectSite b)
    {
        for (var round = 0; round < 3; round++)
        {
            await a.PullFrom(b);
            await b.PullFrom(a);
        }
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");

    /// <summary>
    /// A and B settled; B's backup restored, rejoining, as B's current incarnation, after the B that
    /// keeps running wrote two projects A never received; A told of the restore, fencing the old stream
    /// at what A holds; and the old B told by A that it is retired, so that it fences itself at what it
    /// wrote.
    /// </summary>
    private sealed class World : IAsyncDisposable
    {
        private World(DirectSite a, DirectSite b, DirectSite current, EntityRef administrator, OriginStream old, Sequence held, Sequence written)
        {
            A = a;
            B = b;
            Current = current;
            Administrator = administrator;
            Old = old;
            Held = held;
            Written = written;
        }

        public DirectSite A { get; }

        /// <summary>The older instance of B, fenced.</summary>
        public DirectSite B { get; }

        /// <summary>B's current incarnation.</summary>
        public DirectSite Current { get; }

        public EntityRef Administrator { get; }

        /// <summary>The stream the older instance writes under.</summary>
        public OriginStream Old { get; }

        /// <summary>What A holds of it, the fence A knows before the older instance answers.</summary>
        public Sequence Held { get; }

        /// <summary>What the older instance wrote, the fence it reports.</summary>
        public Sequence Written { get; }

        /// <summary>Where the older instance says it serves its stream from: above all it wrote.</summary>
        public Sequence PrunedFrom => new(Written.Value + 1);

        public static async Task<World> Create()
        {
            var (a, b, admin) = await DirectSite.CreatePair();
            await Settle(a, b);
            var current = await b.Backup();
            (await b.Site.CreateProject(admin, "p2", "P", Cancel)).AssertCommitted();
            (await b.Site.CreateProject(admin, "p3", "Q", Cancel)).AssertCommitted();
            var old = (await b.Read(r => r.Counter(default)))!;
            await current.Site.RestoreBackup(
                new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: false) { Peer = DirectSite.SiteA },
                new DirectLink(a.Site, DirectSite.SiteB),
                Cancel);
            await current.PullFrom(a);
            AssertSetup((await current.Site.CompleteRestore(Cancel)).Phase == RestorePhase.Open, "B's restore to open");
            await a.PullFrom(current);
            await b.PullFrom(a);

            var world = new World(a, b, current, admin, old.Stream!.Value, Sequence.Zero, old.Head);
            var held = await world.HeldAtA();
            AssertSetup(held < old.Head && await world.FenceAtA() == held, "A to hold the old stream to the fence it knows, below what B wrote");
            AssertSetup(
                (await b.Read(r => r.Sites(default))).Single(s => s.Id == DirectSite.SiteB).RetiredIncarnations.GetValueOrDefault(old.Stream!.Value.Incarnation) == old.Head,
                "the old B to have fenced itself at what it wrote");
            return new World(a, b, current, admin, old.Stream!.Value, held, old.Head);
        }

        /// <summary>A link to the older instance, from A or a restore of it, whose answer says it has pruned all it wrote.</summary>
        public IPeerLink PrunedAnswer() => Answer(a => Pruned(a, Old, PrunedFrom));

        /// <summary>A link to the older instance, from A, whose handshake answer is rewritten.</summary>
        public IPeerLink Answer(Func<PullAnswer, PullAnswer> rewrite) => new RewritingPullLink(new DirectLink(B.Site, DirectSite.SiteA), null, rewrite);

        /// <summary>A link from the older instance to A whose pull request says it has pruned all it wrote.</summary>
        public IPeerLink PrunedRequest() => new RewritingPullLink(
            new DirectLink(A.Site, DirectSite.SiteB),
            r => r with { Incarnations = [.. r.Incarnations.Select(i => i.Stream == Old ? i with { Lowest = PrunedFrom } : i)] },
            null);

        public async Task<Sequence> HeldAtA() => (await A.Read(r => r.Cursor(Old, default)))?.ReceivedSequence ?? Sequence.Zero;

        public async Task<Sequence?> FenceAtA() =>
            (await A.Read(r => r.Sites(default))).Single(s => s.Id == DirectSite.SiteB).RetiredIncarnations.TryGetValue(Old.Incarnation, out var fence) ? fence : null;

        public async ValueTask DisposeAsync()
        {
            await Current.DisposeAsync();
            await B.DisposeAsync();
            await A.DisposeAsync();
        }
    }

    /// <summary>A link whose pull requests and handshake answers are rewritten as the test says.</summary>
    private sealed class RewritingPullLink(IPeerLink inner, Func<PullRequest, PullRequest>? request, Func<PullAnswer, PullAnswer>? answer) : IPeerLink
    {
        public async Task<byte[]?> Send(byte[] message, CancellationToken cancellationToken)
        {
            if (request is not null && ReplicationMessage.FromBytes(message) is PullRequest pull)
            {
                message = request(pull).ToBytes();
            }

            var answered = await inner.Send(message, cancellationToken);
            return answer is not null && answered is not null && ReplicationMessage.FromBytes(answered) is PullAnswer handshake
                ? answer(handshake).ToBytes()
                : answered;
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
}
