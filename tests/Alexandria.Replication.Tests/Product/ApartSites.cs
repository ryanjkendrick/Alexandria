using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

/// <summary>
/// Two sites initialised apart, for what a site keeps of its peer before it holds the peer's <c>Site</c> row and after: A, whose state
/// the tests read, and B, which has registered A and holds its own row as the first change of its stream. What B's instances report is
/// written by the test, so that one B stands for two: <see cref="Older"/>, the incarnation that B writes under, and
/// <see cref="Current"/>, one adopted after it, of which no instance runs.
/// </summary>
internal sealed class ApartSites : IAsyncDisposable
{
    public static readonly IncarnationId Current = new(Guid.Parse("01900000-0000-7000-8000-0000000f1620"));

    private ApartSites(DirectSite a, DirectSite b, EntityRef administratorOfA, EntityRef administratorOfB, SiteRow rowOfB)
    {
        A = a;
        B = b;
        AdministratorOfA = administratorOfA;
        AdministratorOfB = administratorOfB;
        RowOfB = rowOfB;
    }

    public DirectSite A { get; }

    public DirectSite B { get; }

    public EntityRef AdministratorOfA { get; }

    public EntityRef AdministratorOfB { get; }

    /// <summary>B's <c>Site</c> row as B holds it.</summary>
    public SiteRow RowOfB { get; }

    public IncarnationId Older => RowOfB.CurrentIncarnation;

    public OriginStream OlderStream => new(DirectSite.SiteB, Older);

    public OriginStream CurrentStream { get; } = new(DirectSite.SiteB, Current);

    /// <summary>B itself, as A reaches it.</summary>
    public DirectLink ToB => new(B.Site, DirectSite.SiteA);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private Hlc AdoptionOfCurrent => new(RowOfB.CurrentIncarnationHlc.PhysicalMilliseconds + 1, 0, DirectSite.SiteB, Current);

    /// <param name="registered">Whether A has registered B.</param>
    /// <param name="holdsTheRow">Whether A holds B's <c>Site</c> row.</param>
    /// <param name="ahead">How far B's wall clock is ahead of A's.</param>
    public static async Task<ApartSites> Create(bool registered, bool holdsTheRow, TimeSpan ahead = default)
    {
        var a = await DirectSite.Create(DirectSite.SiteA, "A", 1);
        var b = await DirectSite.Create(DirectSite.SiteB, "B", 2);
        b.Clock.JumpWall(ahead);
        var ofA = (await a.Site.Initialise(Cancel)).Administrator;
        var ofB = (await b.Site.Initialise(Cancel)).Administrator;
        (await b.Site.RegisterPeer(ofB, DirectSite.SiteA, Cancel)).AssertCommitted();
        if (registered)
        {
            (await a.Site.RegisterPeer(ofA, DirectSite.SiteB, Cancel)).AssertCommitted();
        }

        var row = (await b.Read(r => r.Sites(Cancel))).Single(s => s.Id == DirectSite.SiteB);
        var sites = new ApartSites(a, b, ofA, ofB, row);
        if (holdsTheRow)
        {
            await sites.Rewrite(a, writer =>
            {
                writer.Add(row);
                return Task.CompletedTask;
            });
        }

        return sites;
    }

    /// <summary>The older incarnation as the older instance reports it while it knows no later one.</summary>
    public ReportedIncarnation OlderAsCurrent(long head, long? lowest) =>
        new(DirectSite.SiteB, Older, true, new Sequence(head), RowOfB.CurrentIncarnationHlc, null) { Lowest = Of(lowest) };

    public ReportedIncarnation OlderAsRetired(long head, long? lowest, long fence = 0) =>
        new(DirectSite.SiteB, Older, false, new Sequence(head), null, new Sequence(fence)) { Lowest = Of(lowest) };

    public ReportedIncarnation TheCurrent(long head = 0, long? lowest = 1) =>
        new(DirectSite.SiteB, Current, true, new Sequence(head), AdoptionOfCurrent, null) { Lowest = Of(lowest) };

    /// <summary>A link on which B answers a handshake with the report given, in the name of <paramref name="giver"/>; anything else B answers itself.</summary>
    public IPeerLink Answers(IncarnationId? giver, params ReportedIncarnation[] incarnations) => Answers(giver, RuleVersion.One.Value, incarnations);

    public IPeerLink Answers(IncarnationId? giver, int ruleVersion, params ReportedIncarnation[] incarnations) =>
        new Scripted<PullRequest>(ToB, () => new PullAnswer(B.Clock.GetUtcNow(), ReplicationProtocol.Version, new RulesStated(ruleVersion, 1), incarnations) { Reporter = giver });

    /// <summary>A link on which B answers the read-only incarnation call so.</summary>
    public IPeerLink AnswersTheCall(IncarnationId? giver, params ReportedIncarnation[] incarnations) =>
        new Scripted<IncarnationsRequest>(ToB, () => new IncarnationsAnswer(B.Clock.GetUtcNow(), incarnations) { Responder = DirectSite.SiteB, Reporter = giver });

    /// <summary>A link on which B refuses every handshake.</summary>
    public IPeerLink Refuses(RefusalReason reason) => new Scripted<PullRequest>(ToB, () => new RefusedAnswer(B.Clock.GetUtcNow(), reason));

    /// <summary>A link on which B refuses the read-only incarnation call.</summary>
    public IPeerLink RefusesTheCall(RefusalReason reason) => new Scripted<IncarnationsRequest>(ToB, () => new RefusedAnswer(B.Clock.GetUtcNow(), reason));

    public Task<HandshakeResult> Handshake(DirectSite at, IPeerLink link) => at.Site.OpenPull(DirectSite.SiteB, link, Cancel);

    /// <summary>The batch of B's own stream that brings B's <c>Site</c> row, as a request of the pull whose handshake gave <paramref name="answer"/>.</summary>
    public async Task BringsTheRow(DirectSite at, PulledAnswer? answer)
    {
        Assert.DoesNotContain(await at.Read(r => r.Sites(Cancel)), s => s.Id == DirectSite.SiteB);
        var head = (await B.Read(r => r.Counter(Cancel)))!.Head;
        Assert.Equal(ExchangeOutcome.Completed, (await at.Site.PullChanges(DirectSite.SiteB, ToB, OlderStream, head, null, null, answer, Cancel)).Outcome);
        Assert.Contains(await at.Read(r => r.Sites(Cancel)), s => s.Id == DirectSite.SiteB);
    }

    /// <summary>What A keeps of B's word on pruning, where it keeps it: on the row of its registration, or on its state.</summary>
    public static async Task<(PeerReport Last, ValueMap<IncarnationId, Sequence> Older)> WordAt(DirectSite site)
    {
        var state = (await site.Read(r => r.State(Cancel)))!;
        if ((await site.Read(r => r.Peers(Cancel))).SingleOrDefault() is { } row)
        {
            Assert.Null(state.LastReportedIncarnationsWithoutPeerRow);
            return (row.LastReportedIncarnations, row.OlderInstancesServeFrom);
        }

        var kept = Assert.IsType<UnregisteredPeerReport>(state.LastReportedIncarnationsWithoutPeerRow);
        Assert.Equal(DirectSite.SiteB, kept.Peer);
        return (kept.Last, kept.OlderInstancesServeFrom);
    }

    public static async Task<bool> ShowsPrunedHistory(DirectSite site) =>
        (await site.Site.ObserveReport(Cancel)).Alerts.Any(x => x.Kind == SiteAlertKind.PrunedHistory && x.Origin == DirectSite.SiteB);

    public Task Rewrite(DirectSite site, Func<ISiteWriter, Task> write) => site.Store.Transactions.Run(new Written(write), Cancel);

    public async ValueTask DisposeAsync()
    {
        await A.DisposeAsync();
        await B.DisposeAsync();
    }

    private static Sequence? Of(long? sequence) => sequence is { } given ? new Sequence(given) : null;

    private sealed class Scripted<TRequest>(IPeerLink inner, Func<ReplicationMessage> answer) : IPeerLink
        where TRequest : ReplicationMessage
    {
        public SiteId? Site => inner.Site;

        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) =>
            ReplicationMessage.FromBytes(request) is TRequest ? answer().ToBytes() : await inner.Send(request, cancellationToken);
    }

    private sealed class Written(Func<ISiteWriter, Task> write) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            await write(writer);
            return TransactionEnd<bool>.Committed(true, null);
        }
    }
}
