using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// K-4 and K-2 (decision 153, C-196) with the peer's answer held back, for the orders that a race may never draw: a refusal that comes
// back after the site has itself deregistered the peer records nothing, on the peer's row or on the site's state. And an enabling that
// finds the peer deregistered by then goes on as at a site with no peer, whatever became of its call (decision 155).
public sealed class DeregisteredMeanwhileDirectTests
{
    private static readonly TimeSpan AMinute = TimeSpan.FromMinutes(1);

    private static readonly IncarnationId UnknownOfB = new(Guid.Parse("01900000-0000-7000-8000-0000000f0155"));
    private static readonly ChangeId AnotherChange = new(Guid.Parse("01900000-0000-7000-8000-0000000f0156"));

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>What becomes of the call of an enabling.</summary>
    public enum Becomes
    {
        /// <summary>Refused as deregistered.</summary>
        RefusedAsDeregistered,

        /// <summary>Refused as not registered.</summary>
        RefusedAsNotRegistered,

        /// <summary>Nothing: no answer comes.</summary>
        Unanswered,

        /// <summary>An older instance of the peer answers.</summary>
        AnsweredByAnOlderInstance,

        /// <summary>The peer's current incarnation answers, and holds more than the site does.</summary>
        AnsweredByTheCurrentOneWithMore,

        /// <summary>The same, and it no longer serves what the site lacks.</summary>
        AnsweredByTheCurrentOneThatHasPruned,

        /// <summary>The same, and it knows an incarnation of the site that was adopted later.</summary>
        AnsweredByTheCurrentOneWithALaterIncarnation,
    }

    // "The refusal ... fences nothing and raises no alert. A pull so refused still answers with the refusal (I-9) and stores the counter."
    // Catches: the refusal recorded on the deregistered peer's row, where no alert shows it; or on the state; the counter not
    // stored where nothing is recorded; the pull answered as out of reach; one kind of refusal alone kept off the row.
    [Theory]
    [InlineData(RefusalReason.Deregistered)]
    [InlineData(RefusalReason.NotRegistered)]
    [InlineData(RefusalReason.RuleVersion)]
    public async Task A_pull_refused_after_the_site_deregistered_the_peer_records_nothing_and_stores_the_counter(RefusalReason refusal)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        ReplicationPeerRow? row = null;
        SiteStateRow? state = null;
        SiteCounter? counter = null;
        var link = Refusing<PullRequest>(b, a, refusal, async () =>
        {
            (await a.Site.DeregisterPeer(admin, DirectSite.SiteB, Cancel)).AssertCommitted();
            row = await RowOfB(a);
            state = await a.Read(r => r.State(Cancel));
            counter = await a.Read(r => r.Counter(Cancel));
            a.Clock.Advance(AMinute);
        });

        var pulled = await a.Site.Pull(DirectSite.SiteB, link, Cancel);

        var outcome = refusal switch
        {
            RefusalReason.Deregistered => ExchangeOutcome.RefusedDeregistered,
            RefusalReason.NotRegistered => ExchangeOutcome.NotRegistered,
            _ => ExchangeOutcome.RefusedRuleVersion,
        };
        Assert.Equal((1, outcome), (link.Met, pulled.Outcome));
        Assert.Equal((false, null, false), (row!.IsPeer, row.LastError, row.FencedAsDeregistered));
        Assert.Equal(row, await RowOfB(a));
        Assert.Equal(state, await a.Read(r => r.State(Cancel)));
        Assert.DoesNotContain(
            (await a.Site.ObserveReport(Cancel)).Alerts, x => x.Kind is SiteAlertKind.DeregisteredByPeer or SiteAlertKind.PeerNotRegistered or SiteAlertKind.PeerBelowMinimumRuleVersion);
        Assert.Equal(counter!.RunTime.Elapsed + AMinute, (await a.Read(r => r.Counter(Cancel)))!.RunTime.Elapsed);
        await AssertWritesAndRegistersAgain(a, admin);
    }

    // "An enabling ... goes on as at a site with no peer", whatever became of its call: it opens, writes and registers the peer again.
    // Catches: a deregistered peer taken for one the site holds no row of, whose refusal fences the state, so that the site opens
    // read-only for good; the enabling refused, or left isolated; a mark taken from the answer, which the site can never reach, so that
    // it stays in maintenance; the check for pruned history made of it; what it says of incarnations taken in, or adopted above.
    [Theory]
    [InlineData(Becomes.RefusedAsDeregistered)]
    [InlineData(Becomes.RefusedAsNotRegistered)]
    [InlineData(Becomes.Unanswered)]
    [InlineData(Becomes.AnsweredByAnOlderInstance)]
    [InlineData(Becomes.AnsweredByTheCurrentOneWithMore)]
    [InlineData(Becomes.AnsweredByTheCurrentOneThatHasPruned)]
    [InlineData(Becomes.AnsweredByTheCurrentOneWithALaterIncarnation)]
    public async Task An_enabling_that_finds_the_peer_deregistered_goes_on_as_at_a_site_with_no_peer_whatever_became_of_its_call(Becomes becomes)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        await using var restored = await Isolated(a);
        (await b.Site.CreateProject(admin, "more", "More", Cancel)).AssertCommitted();
        var isolated = (await restored.Read(r => r.Counter(Cancel)))!.Incarnation;
        var link = AnsweringAfterTheDeregistration(b, restored, admin, answer => Of(becomes, answer, b));

        var enabled = await restored.Site.EnableReplication(link, Cancel);

        Assert.Equal((1, null, null, false, false), (link.Met, enabled.Refusal, enabled.PeerCall, enabled.GoneBack, enabled.PrunedHistory));
        Assert.Equal(isolated, enabled.Incarnation);
        Assert.Equal((RestorePhase.Open, ServiceMode.Open), await Completed(restored));
        var state = (await restored.Read(r => r.State(Cancel)))!;
        Assert.Equal((false, false), (state.FencedAsDeregisteredWithoutPeerRow, state.LastAnsweredDeregisteredWithoutPeerRow));
        Assert.Equal((null, null, false), (state.PeerReportedBy, state.MarkGivenBy, state.OlderPeerAnswered));
        Assert.All(await restored.Read(r => r.Sites(Cancel)), s => Assert.False(s.RetiredIncarnations.ContainsKey(UnknownOfB)));
        var row = await RowOfB(restored);
        Assert.Equal((false, null, false), (row.IsPeer, row.LastError, row.FencedAsDeregistered));
        await AssertWritesAndRegistersAgain(restored, admin);
    }

    // "An answer that shows that the site has gone back still stops it": the comparison comes before the look at the peer's row.
    // Catches: the answer dropped whole where the peer is deregistered, so that two histories go on.
    [Fact]
    public async Task An_enabling_that_finds_the_peer_deregistered_stops_at_an_answer_that_shows_a_going_back()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        var loaded = (await a.Read(r => r.Counter(Cancel)))!.Stream!.Value;
        await using var restored = await Isolated(a);
        var link = AnsweringAfterTheDeregistration(
            b, restored, admin, answer => answer with { Incarnations = [.. answer.Incarnations.Select(i => i.Stream == loaded ? i with { HeadChangeId = AnotherChange } : i)] });

        var enabled = await restored.Site.EnableReplication(link, Cancel);

        Assert.True(enabled.GoneBack);
        Assert.Contains((await restored.Site.ObserveReport(Cancel)).Alerts, x => x.Kind == SiteAlertKind.GoneBack && x.Origin == DirectSite.SiteB);
        Assert.Equal(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.GoneBack), (await restored.Site.CreateProject(admin, "refused", "Refused", Cancel)).Refusal);
    }

    // The opposite: a site that holds no row for the peer at all has not deregistered it. The enabling registers the peer that answers
    // and takes its mark from the answer (K-4, C-135).
    // Catches: a peer of which no row is held taken for one deregistered.
    [Fact]
    public async Task An_enabling_at_a_site_with_no_row_for_the_peer_registers_it_and_takes_its_mark_from_the_answer()
    {
        await using var a = await DirectSite.Create(DirectSite.SiteA, "A", 1);
        await using var b = await DirectSite.Create(DirectSite.SiteB, "B", 2);
        await a.Site.Initialise(Cancel);
        var admin = (await b.Site.Initialise(Cancel)).Administrator;
        (await b.Site.RegisterPeer(admin, DirectSite.SiteA, Cancel)).AssertCommitted();
        await using var restored = await Isolated(a);
        AssertSetup((await restored.Read(r => r.Peers(Cancel))).Count == 0, "the restore to hold no row for B");

        var enabled = await restored.Site.EnableReplication(new DirectLink(b.Site, DirectSite.SiteA), Cancel);

        Assert.Equal((null, null, false), (enabled.Refusal, enabled.PeerCall, enabled.PrunedHistory));
        Assert.True((await RowOfB(restored)).IsPeer);
        var ofB = (await b.Read(r => r.Counter(Cancel)))!;
        var state = (await restored.Read(r => r.State(Cancel)))!;
        Assert.Equal((RestorePhase.Adopted, false, ofB.Incarnation), (state.RestorePhase, state.MarkPending, state.MarkGivenBy));
        Assert.Equal(ofB.Head, state.HighWaterMark[ofB.Stream!.Value]);
    }

    // The neighbours of the enabling. A refusal as deregistered at a site that has deregistered nothing is recorded as before: on the
    // peer's row, and on the state where no row at all is held.
    // Catches: the check of the row turned round, or made where there is none.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_enabling_refused_as_deregistered_at_a_site_that_deregistered_nobody_fences_it_and_leaves_it_isolated(bool holdsTheRow)
    {
        await using var a = await DirectSite.Create(DirectSite.SiteA, "A", 1);
        await using var b = await DirectSite.Create(DirectSite.SiteB, "B", 2);
        var admin = (await a.Site.Initialise(Cancel)).Administrator;
        await b.Site.Initialise(Cancel);
        if (holdsTheRow)
        {
            (await a.Site.RegisterPeer(admin, DirectSite.SiteB, Cancel)).AssertCommitted();
        }

        await using var restored = await Isolated(a);

        await restored.Site.EnableReplication(Refusing<IncarnationsRequest>(b, restored, RefusalReason.Deregistered, () => Task.CompletedTask), Cancel);

        var state = (await restored.Read(r => r.State(Cancel)))!;
        Assert.Equal((ServiceMode.OpenIsolated, !holdsTheRow), (state.Mode, state.FencedAsDeregisteredWithoutPeerRow));
        Assert.Equal(holdsTheRow, (await restored.Read(r => r.Peers(Cancel))).Any(p => p.FencedAsDeregistered));
        Assert.Equal(ReadOnlyCause.DeregisteredByPeer, (await restored.Site.ObserveReplication(Cancel)).ReadOnly);
        Assert.Contains((await restored.Site.ObserveReport(Cancel)).Alerts, x => x.Kind == SiteAlertKind.DeregisteredByPeer);
    }

    // "If the site has registered the peer again before the refusal arrives, the peer is registered, and the refusal is recorded as any other."
    // Catches: the refusal dropped for any deregistration made while the pull was under way.
    [Fact]
    public async Task A_pull_refused_as_deregistered_after_the_peer_was_deregistered_and_registered_again_fences_the_site()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        var link = Refusing<PullRequest>(b, a, RefusalReason.Deregistered, async () =>
        {
            (await a.Site.DeregisterPeer(admin, DirectSite.SiteB, Cancel)).AssertCommitted();
            (await a.Site.RegisterPeer(admin, DirectSite.SiteB, Cancel)).AssertCommitted();
        });

        Assert.Equal(ExchangeOutcome.RefusedDeregistered, (await a.Site.Pull(DirectSite.SiteB, link, Cancel)).Outcome);

        var row = await RowOfB(a);
        Assert.Equal((true, PeerError.Deregistered, true), (row.IsPeer, row.LastError, row.FencedAsDeregistered));
        Assert.Equal(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.DeregisteredByPeer), (await a.Site.CreateProject(admin, "refused", "Refused", Cancel)).Refusal);
        Assert.Contains((await a.Site.ObserveReport(Cancel)).Alerts, x => x.Kind == SiteAlertKind.DeregisteredByPeer);
    }

    /// <summary>A link on which <paramref name="meanwhile"/> runs before the request of that kind is answered, with the refusal given.</summary>
    private static Meanwhile<TRequest> Refusing<TRequest>(DirectSite peer, DirectSite caller, RefusalReason refusal, Func<Task> meanwhile)
        where TRequest : ReplicationMessage =>
        new(new DirectLink(peer.Site, caller.Site.Environment.Site), async _ =>
        {
            await meanwhile();
            return new RefusedAnswer(peer.Clock.GetUtcNow(), refusal).ToBytes();
        });

    /// <summary>A link to the peer on which <paramref name="site"/> deregisters it before the answer to its incarnation call arrives, as <paramref name="rewrite"/> makes it.</summary>
    private static Meanwhile<IncarnationsRequest> AnsweringAfterTheDeregistration(
        DirectSite peer, DirectSite site, EntityRef admin, Func<IncarnationsAnswer, ReplicationMessage?> rewrite) =>
        new(new DirectLink(peer.Site, DirectSite.SiteA), async answer =>
        {
            (await site.Site.DeregisterPeer(admin, DirectSite.SiteB, Cancel)).AssertCommitted();
            return rewrite(Assert.IsType<IncarnationsAnswer>(ReplicationMessage.FromBytes(answer!)))?.ToBytes();
        });

    /// <summary>What the enabling is given; an answer tells of an incarnation of B that the site does not know, retired.</summary>
    private static ReplicationMessage? Of(Becomes becomes, IncarnationsAnswer answer, DirectSite b)
    {
        var telling = answer with
        {
            Incarnations = [.. answer.Incarnations, new ReportedIncarnation(DirectSite.SiteB, UnknownOfB, IsCurrent: false, new Sequence(3), null, new Sequence(3))],
        };
        return becomes switch
        {
            Becomes.RefusedAsDeregistered => new RefusedAnswer(b.Clock.GetUtcNow(), RefusalReason.Deregistered),
            Becomes.RefusedAsNotRegistered => new RefusedAnswer(b.Clock.GetUtcNow(), RefusalReason.NotRegistered),
            Becomes.Unanswered => null,
            Becomes.AnsweredByAnOlderInstance => telling with { Reporter = UnknownOfB },
            Becomes.AnsweredByTheCurrentOneThatHasPruned => telling with
            {
                Incarnations = [.. telling.Incarnations.Select(i => i.IsCurrent && i.Site == DirectSite.SiteB ? i with { Lowest = i.Head } : i)],
            },
            Becomes.AnsweredByTheCurrentOneWithALaterIncarnation => telling with
            {
                Incarnations =
                [
                    .. telling.Incarnations.Select(i => i.Site == DirectSite.SiteA ? i with { IsCurrent = false, Fence = i.Head } : i),
                    new ReportedIncarnation(
                        DirectSite.SiteA, UnknownOfB, IsCurrent: true, Sequence.Zero,
                        new Hlc(b.Clock.GetUtcNow().AddMinutes(1).ToUnixTimeMilliseconds(), 0, DirectSite.SiteA, UnknownOfB), null),
                ],
            },
            _ => telling,
        };
    }

    private static async Task<DirectSite> Isolated(DirectSite site)
    {
        var restored = await site.Backup();
        var isolated = await restored.Site.RestoreBackup(
            new RestoreOptions(Rejoin: false, OpenDegradedIfUnreachable: false, StopBeforeReplay: false) { Peer = DirectSite.SiteB }, new OutOfReach(), Cancel);
        AssertSetup(isolated.Mode == ServiceMode.OpenIsolated, $"the restore to open isolated ({isolated.Phase}, {isolated.Mode})");
        return restored;
    }

    private static async Task<(RestorePhase? Phase, ServiceMode? Mode)> Completed(DirectSite site)
    {
        var progress = await site.Site.CompleteRestore(new OutOfReach(), Cancel);
        return (progress.Phase, progress.Mode);
    }

    private static async Task AssertWritesAndRegistersAgain(DirectSite site, EntityRef admin)
    {
        (await site.Site.CreateProject(admin, "alone", "Alone", Cancel)).AssertCommitted();
        (await site.Site.RegisterPeer(admin, DirectSite.SiteB, Cancel)).AssertCommitted();
        (await site.Site.CreateProject(admin, "again", "Again", Cancel)).AssertCommitted();
        var row = await RowOfB(site);
        Assert.Equal((true, null, false), (row.IsPeer, row.LastError, row.FencedAsDeregistered));
        Assert.DoesNotContain((await site.Site.ObserveReport(Cancel)).Alerts, x => x.Kind is SiteAlertKind.DeregisteredByPeer or SiteAlertKind.PeerNotRegistered);
    }

    private static async Task<ReplicationPeerRow> RowOfB(DirectSite site) => Assert.Single(await site.Read(r => r.Peers(Cancel)), p => p.Site == DirectSite.SiteB);

    private static async Task Settle(DirectSite a, DirectSite b)
    {
        for (var round = 0; round < 3; round++)
        {
            await a.PullFrom(b);
            await b.PullFrom(a);
        }
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");

    private sealed class OutOfReach : IPeerLink
    {
        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);
    }
}
