using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// K-4 (decisions 48, 155 and 157) at a site that holds the row of a site which does not exist beside its peer's, or in its place:
// registering takes any identifier but the site's own, and deregistering leaves the row. "Left with no peer" is asked of the peer that
// the restore or the enabling is pointed at, or has called: "the site holds the peer's row, and that row says deregistered". What another
// row says answers nothing.
public sealed class MistakenPeerDirectTests
{
    private static readonly SiteId Mistaken = new(Guid.Parse("0c000000-0000-0000-0000-0000000000ea"));

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // "An enabling that finds the peer deregistered here when it comes to its transaction goes on as at a site with no peer, whatever
    // became of its call", also where the site holds a mistaken peer that is still registered.
    // Catches: the question asked of all rows at once, in the enabling's transaction, so that the site takes a mark it can never reach,
    // or stays isolated; or at the open check, so that it waits for a report that nobody will make; the refusal of a peer that the site
    // no longer has recorded on the row of the other, which then fences the site.
    [Theory]
    [InlineData("current incarnation")]
    [InlineData("no answer")]
    [InlineData("refused as deregistered")]
    public async Task An_enabling_that_finds_its_peer_deregistered_goes_on_without_it_whatever_other_peer_is_registered(string becomes)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        (await a.Site.RegisterPeer(admin, Mistaken, Cancel)).AssertCommitted();
        await using var restored = await a.Backup();
        await Load(restored, rejoin: false, new OutOfReach());
        (await b.Site.CreateProject(admin, "more", "More", Cancel)).AssertCommitted();
        var link = new Meanwhile<IncarnationsRequest>(new DirectLink(b.Site, DirectSite.SiteA), async answer =>
        {
            (await restored.Site.DeregisterPeer(admin, DirectSite.SiteB, Cancel)).AssertCommitted();
            return becomes switch
            {
                "no answer" => null,
                "refused as deregistered" => new RefusedAnswer(b.Clock.GetUtcNow(), RefusalReason.Deregistered).ToBytes(),
                _ => answer,
            };
        });

        var enabled = await restored.Site.EnableReplication(link, Cancel);

        Assert.Equal((1, null, null, RestorePhase.Adopted), (link.Met, enabled.Refusal, enabled.PeerCall, enabled.Phase));
        await AssertOpensWithoutItsPeer(restored, admin);
    }

    // K-4: "asks nothing of a peer that its rows hold deregistered", though it holds another that is registered: at an enabling, and at a
    // load that rejoins, which has its own rows as its mark (decision 48).
    // Catches: the question asked of all rows at once at the enabling's first look, or at the load's.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_peer_deregistered_before_is_asked_nothing_whatever_other_peer_is_registered(bool atTheLoad)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        (await a.Site.RegisterPeer(admin, Mistaken, Cancel)).AssertCommitted();
        (await a.Site.DeregisterPeer(admin, DirectSite.SiteB, Cancel)).AssertCommitted();
        (await b.Site.CreateProject(admin, "more", "More", Cancel)).AssertCommitted();
        await using var restored = await a.Backup();
        var link = Counting(b);

        await Load(restored, rejoin: atTheLoad, link);
        if (!atTheLoad)
        {
            var enabled = await restored.Site.EnableReplication(link, Cancel);
            Assert.Equal((null, null), (enabled.Refusal, enabled.PeerCall));
        }

        Assert.Equal(0, link.Met);
        await AssertOpensWithoutItsPeer(restored, admin);
    }

    // K-4: "a site that holds no peer row at all is not so left: it asks the peer its restore was pointed at, and while that peer is out
    // of reach its mark is pending (I-6)". No more is one that holds the row of another site, deregistered.
    // Catches: a deregistered row of another site read as the peer's, at the load's call or in its transaction, so that nobody is asked or
    // registered and the restore opens as if it lacked nothing; the same at a completion that finds the mark pending.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_restore_that_holds_only_another_sites_row_deregistered_asks_the_peer_it_is_pointed_at(bool inReachAtTheLoad)
    {
        var (a, b, admin) = await Apart();
        await using var siteA = a;
        await using var siteB = b;
        await using var restored = await a.Backup();
        var link = Counting(b);

        await Load(restored, rejoin: true, inReachAtTheLoad ? link : new OutOfReach());
        if (!inReachAtTheLoad)
        {
            Assert.True((await StateOf(restored)).MarkPending);
            var without = await restored.Site.CompleteRestore(new OutOfReach(), Cancel);
            Assert.Equal((RestorePhase.Replaying, ServiceMode.Maintenance), (without.Phase, without.Mode));
            await restored.Site.CompleteRestore(link, Cancel);
        }

        Assert.Equal(1, link.Met);
        await AssertWaitsForThePeerAndOpens(restored, b, admin);
    }

    // The same where the adoption was refused at the load, for the clock (T-5), and is attempted again with no peer to ask: the load has
    // recorded the peer it was pointed at, and that it is yet to be registered.
    // Catches: an attempt that is given no peer judged by whatever rows there are, so that the restore opens as if it had no peer.
    [Fact]
    public async Task An_adoption_attempted_again_with_no_peer_to_ask_waits_for_the_one_the_load_was_pointed_at()
    {
        var (a, b, admin) = await Apart();
        await using var siteA = a;
        await using var siteB = b;
        await using var restored = await a.Backup();
        restored.Clock.Advance(TimeSpan.FromDays(1));
        b.Clock.Advance(TimeSpan.FromDays(1));
        restored.Clock.IsSynchronised = false;
        var loaded = await restored.Site.RestoreBackup(
            new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: false) { Peer = DirectSite.SiteB }, new OutOfReach(), Cancel);
        AssertSetup(loaded.Phase == RestorePhase.Loaded && loaded.Refusal?.ReadOnly == ReadOnlyCause.ClockUncorroborated, "the adoption to be refused for the clock");
        restored.Clock.IsSynchronised = true;

        var without = await restored.Site.CompleteRestore(Cancel);

        Assert.Equal((RestorePhase.Replaying, ServiceMode.Maintenance, true), (without.Phase, without.Mode, (await StateOf(restored)).MarkPending));
        await restored.Site.CompleteRestore(Counting(b), Cancel);
        await AssertWaitsForThePeerAndOpens(restored, b, admin);
    }

    // K-4: enabling "registers the peer, as a restore that rejoins does, where the instance holds no row for it", and takes its mark.
    // Catches: a deregistered row of another site read as the peer's at the enabling, so that it is not asked, is registered all the same,
    // and gives no mark.
    [Fact]
    public async Task An_enabling_that_holds_only_another_sites_row_deregistered_asks_the_peer_and_takes_its_mark()
    {
        var (a, b, admin) = await Apart();
        await using var siteA = a;
        await using var siteB = b;
        await using var restored = await a.Backup();
        await Load(restored, rejoin: false, new OutOfReach());
        var link = Counting(b);

        var unanswered = await restored.Site.EnableReplication(new OutOfReach(), Cancel);
        Assert.Equal((ServiceMode.OpenIsolated, PeerCallFailure.Unreachable), (unanswered.Mode, unanswered.PeerCall));
        var enabled = await restored.Site.EnableReplication(link, Cancel);

        Assert.Equal((1, null, null), (link.Met, enabled.Refusal, enabled.PeerCall));
        await AssertWaitsForThePeerAndOpens(restored, b, admin);
    }

    // I-10 (decision 98): a restore that rejoins "opens only after the peer's current incarnation has reported to it". The answer that
    // gave this one its mark named nothing the site lacks, and the site knows no incarnation of the peer yet.
    // Catches: any deregistered row taken for a restore that was left with no peer, at the open check.
    [Fact]
    public async Task A_restore_whose_peer_gave_the_mark_waits_for_its_report_whatever_another_row_says()
    {
        var (a, b, admin) = await Apart();
        await using var siteA = a;
        await using var siteB = b;
        await using var restored = await a.Backup();
        var link = new Meanwhile<IncarnationsRequest>(
            new DirectLink(b.Site, DirectSite.SiteA),
            answer => Task.FromResult<byte[]?>((Assert.IsType<IncarnationsAnswer>(ReplicationMessage.FromBytes(answer!)) with { Incarnations = [] }).ToBytes()));

        await Load(restored, rejoin: true, link);
        var state = await StateOf(restored);
        AssertSetup(state is { MarkPending: false, MarkGivenBy: not null }, "the answer to give the mark");

        Assert.Equal(RestorePhase.Replaying, (await restored.Site.CompleteRestore(link, Cancel)).Phase);

        await Replay(restored, b);
        Assert.Equal((RestorePhase.Open, ServiceMode.Open), await Completed(restored));
        (await restored.Site.CreateProject(admin, "open", "Open", Cancel)).AssertCommitted();
    }

    /// <summary>A holds the row of a site that does not exist, deregistered, and none of B; B has A registered and holds changes that A lacks.</summary>
    private static async Task<(DirectSite A, DirectSite B, EntityRef AdministratorOfA)> Apart()
    {
        var a = await DirectSite.Create(DirectSite.SiteA, "A", 1);
        var b = await DirectSite.Create(DirectSite.SiteB, "B", 2);
        var admin = (await a.Site.Initialise(Cancel)).Administrator;
        (await b.Site.RegisterPeer((await b.Site.Initialise(Cancel)).Administrator, DirectSite.SiteA, Cancel)).AssertCommitted();
        (await a.Site.RegisterPeer(admin, Mistaken, Cancel)).AssertCommitted();
        (await a.Site.DeregisterPeer(admin, Mistaken, Cancel)).AssertCommitted();
        return (a, b, admin);
    }

    private static async Task Load(DirectSite site, bool rejoin, IPeerLink link)
    {
        var loaded = await site.Site.RestoreBackup(
            new RestoreOptions(rejoin, OpenDegradedIfUnreachable: false, StopBeforeReplay: false) { Peer = DirectSite.SiteB }, link, Cancel);
        AssertSetup((loaded.Refusal, loaded.PrunedHistory, loaded.GoneBack) == (null, false, false), $"the load to adopt ({loaded.Phase}, {loaded.Refusal})");
    }

    /// <summary>The site opens without replaying, not degraded, with the other peer's row untouched, writes, and registers its peer again.</summary>
    private static async Task AssertOpensWithoutItsPeer(DirectSite site, EntityRef admin)
    {
        var state = await StateOf(site);
        Assert.Equal((false, null, false), (state.MarkPending, state.MarkGivenBy, state.FencedAsDeregisteredWithoutPeerRow));
        Assert.Equal((RestorePhase.Open, ServiceMode.Open), await Completed(site));
        var other = Assert.Single(await site.Read(r => r.Peers(Cancel)), p => p.Site == Mistaken);
        Assert.Equal((true, null, false), (other.IsPeer, other.LastError, other.FencedAsDeregistered));
        (await site.Site.CreateProject(admin, "alone", "Alone", Cancel)).AssertCommitted();
        (await site.Site.RegisterPeer(admin, DirectSite.SiteB, Cancel)).AssertCommitted();
        (await site.Site.CreateProject(admin, "again", "Again", Cancel)).AssertCommitted();
    }

    /// <summary>The site has registered B, has its mark from B's current incarnation, and opens once it has replayed to it, not before.</summary>
    private static async Task AssertWaitsForThePeerAndOpens(DirectSite site, DirectSite b, EntityRef admin)
    {
        var ofB = (await b.Read(r => r.Counter(Cancel)))!;
        var state = await StateOf(site);
        Assert.Equal((false, ofB.Incarnation, null), (state.MarkPending, state.MarkGivenBy, state.PeerToRegister));
        Assert.Equal(ofB.Head, state.HighWaterMark[ofB.Stream!.Value]);
        Assert.Contains(await site.Read(r => r.Peers(Cancel)), p => p.Site == DirectSite.SiteB && p.IsPeer);
        Assert.Equal((RestorePhase.Replaying, ServiceMode.Maintenance), await Completed(site));

        await Replay(site, b);

        Assert.Equal((RestorePhase.Open, ServiceMode.Open), await Completed(site));
        (await site.Site.CreateProject(admin, "open", "Open", Cancel)).AssertCommitted();
    }

    /// <summary>Two exchanges: the site learns of B's incarnation in the first, and B's report counts from the one after (I-6).</summary>
    private static async Task Replay(DirectSite site, DirectSite b)
    {
        await site.PullFrom(b);
        await site.PullFrom(b);
    }

    private static async Task<(RestorePhase? Phase, ServiceMode? Mode)> Completed(DirectSite site)
    {
        var progress = await site.Site.CompleteRestore(new OutOfReach(), Cancel);
        return (progress.Phase, progress.Mode);
    }

    private static Meanwhile<IncarnationsRequest> Counting(DirectSite peer) =>
        new(new DirectLink(peer.Site, DirectSite.SiteA), Task.FromResult);

    private static async Task<SiteStateRow> StateOf(DirectSite site) => (await site.Read(r => r.State(Cancel)))!;

    private static async Task Settle(DirectSite a, DirectSite b)
    {
        for (var round = 0; round < 3; round++)
        {
            await a.PullFrom(b);
            await b.PullFrom(a);
        }
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");

    /// <summary>B's link, on which nobody answers.</summary>
    private sealed class OutOfReach : IPeerLink
    {
        public SiteId? Site => DirectSite.SiteB;

        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);
    }
}
