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
    private static readonly SiteId NeverRegistered = new(Guid.Parse("0d000000-0000-0000-0000-0000000000ea"));
    private static readonly ChangeId AnotherChange = new(Guid.Parse("01900000-0000-7000-8000-0000000f0157"));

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
        await LoadRefusedForTheClock(restored, new OutOfReach(), DirectSite.SiteB, b);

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

    // K-4: a load "asks nothing of a peer that its own loaded rows hold deregistered", what its rows hold "is its mark still", and "a site
    // so left with no peer restores as a site with no peer does". The restore adopted while nothing told it that its peer is that one: its
    // adoption was refused for the clock and made again with nobody to ask, or it was given no peer at all, or another that does not
    // answer. The completion that is given B's link tells it.
    // Catches: a completion that asks nothing of B and leaves the mark pending, so that the restore replays for good.
    [Theory]
    [InlineData("completed with no link")]
    [InlineData("started with no link")]
    [InlineData("loaded with no peer")]
    [InlineData("pointed at the other site")]
    public async Task A_completion_whose_peer_is_deregistered_takes_the_mark_a_restore_lacks_from_its_own_rows(string adopted)
    {
        var (a, b, admin) = await BesideAMistakenOne();
        await using var siteA = a;
        await using var siteB = b;
        await using var restored = await a.Backup();
        var link = Counting(b);
        switch (adopted)
        {
            case "loaded with no peer":
                await Load(restored, rejoin: true, null, peer: null);
                break;
            case "pointed at the other site":
                await Load(restored, rejoin: true, new OutOfReach(Mistaken), Mistaken);
                break;
            default:
                await LoadRefusedForTheClock(restored, link, DirectSite.SiteB, b);
                if (adopted == "started with no link")
                {
                    await restored.Site.Stop(Cancel);
                    await restored.Site.Start(null, Cancel);
                }
                else
                {
                    await restored.Site.CompleteRestore(Cancel);
                }

                break;
        }

        AssertSetup(await StateOf(restored) is { MarkPending: true, RestorePhase: RestorePhase.Adopted or RestorePhase.Replaying }, "the restore to have adopted with its mark pending");

        var completed = await restored.Site.CompleteRestore(link, Cancel);

        Assert.Equal((RestorePhase.Open, ServiceMode.Open, null), (completed.Phase, completed.Mode, completed.Refusal));
        Assert.Equal(0, link.Met);
        await AssertOpensWithoutItsPeer(restored, admin);
    }

    // The opposite. K-4: a restore that holds no row of the peer it was pointed at "asks the peer its restore was pointed at, and while
    // that peer is out of reach its mark is pending (I-6)": it has a peer, though the completion's link leads to one that is deregistered.
    // Catches: the restore opened as one with no peer, without what the peer it has yet to register holds, at the completion that finds
    // the mark pending or at the adoption it makes again; and an answer of the deregistered one that opens it, or gives it a mark.
    [Theory]
    [InlineData("the completion", false)]
    [InlineData("the adoption", false)]
    [InlineData("the completion", true)]
    [InlineData("the adoption", true)]
    public async Task A_restore_with_a_peer_yet_to_register_waits_for_it_whatever_deregistered_peer_is_reached(string at, bool answers)
    {
        var (a, b, _) = await BesideAMistakenOne();
        await using var siteA = a;
        await using var siteB = b;
        await using var restored = await a.Backup();
        var counting = Counting(b);
        IPeerLink link = answers ? new Naming(counting, null) : counting;
        if (at == "the adoption")
        {
            await LoadRefusedForTheClock(restored, new OutOfReach(NeverRegistered), NeverRegistered, b);
        }
        else
        {
            await Load(restored, rejoin: true, new OutOfReach(NeverRegistered), NeverRegistered);
        }

        var completed = await restored.Site.CompleteRestore(link, Cancel);

        Assert.Equal((RestorePhase.Replaying, ServiceMode.Maintenance), (completed.Phase, completed.Mode));
        Assert.Equal(answers, counting.Met != 0);
        var state = await StateOf(restored);
        Assert.Equal((true, null, NeverRegistered, null), (state.MarkPending, state.MarkGivenBy, state.PeerToRegister, state.PeerReportedBy));
        Assert.DoesNotContain(await restored.Read(r => r.Peers(Cancel)), p => p.Site == NeverRegistered);
    }

    // I-6 (decision 146): a mark is pending again where its giver turns out to be an older instance. A peer gave that one, so the restore has
    // a peer, though the completion's link leads to one that is deregistered. The mark and its giver are written by the test: it takes a
    // third site to get there.
    // Catches: every pending mark taken from the restore's own rows, so that it opens without what the current instance of the giver holds.
    [Fact]
    public async Task A_mark_whose_giver_turned_out_to_be_an_older_instance_is_not_taken_from_the_restores_own_rows()
    {
        var (a, b, _) = await BesideAMistakenOne();
        await using var siteA = a;
        await using var siteB = b;
        await using var restored = await a.Backup();
        await Load(restored, rejoin: true, null, peer: null);
        var giver = new IncarnationId(Guid.Parse("01900000-0000-7000-8000-0000000f0158"));
        await restored.Store.Transactions.Run(new GivenByAnOlderInstance(giver), Cancel);

        var completed = await restored.Site.CompleteRestore(Counting(b), Cancel);

        Assert.Equal((RestorePhase.Replaying, ServiceMode.Maintenance), (completed.Phase, completed.Mode));
        Assert.Equal(giver, (await StateOf(restored)).MarkGivenBy);
    }

    // K-4: a load "takes no mark from its answer": the row asked for is that of the site that answered, which a link that names nobody, or a
    // wrong site, does not tell. So at the completion that is the first to be answered; and so at an enabling (decision 155).
    // Catches: the question asked of the site the link names alone, or of all rows where it names none, so that the restore takes a mark
    // that it can never reach.
    [Theory]
    [InlineData("the load", true)]
    [InlineData("the load", false)]
    [InlineData("the completion", true)]
    [InlineData("the completion", false)]
    [InlineData("the enabling", true)]
    [InlineData("the enabling", false)]
    public async Task An_answer_of_a_deregistered_peer_is_set_aside_whatever_the_link_names(string at, bool named)
    {
        var (a, b, admin) = await BesideAMistakenOne();
        await using var siteA = a;
        await using var siteB = b;
        await using var restored = await a.Backup();
        var counting = Counting(b);
        var link = new Naming(counting, named ? Mistaken : null);

        await Load(restored, rejoin: at != "the enabling", at == "the load" ? link : null, peer: null);
        if (at == "the completion")
        {
            AssertSetup((await StateOf(restored)).MarkPending, "the mark to be pending");
            await restored.Site.CompleteRestore(link, Cancel);
        }
        else if (at == "the enabling")
        {
            var enabled = await restored.Site.EnableReplication(link, Cancel);
            Assert.Equal((null, null), (enabled.Refusal, enabled.PeerCall));
        }

        Assert.Equal(1, counting.Met);
        Assert.Null((await StateOf(restored)).PeerReportedBy);
        await AssertOpensWithoutItsPeer(restored, admin);
    }

    // K-4: of such an answer nothing is taken, "but one that shows that the site has gone back stops it first (I-10)", whoever the peer is.
    // The loaded stream is not the one the restore writes under, so only the peer's current incarnation shows it (decision 97): which that
    // is stands on the row of the site that answered, and the site that a link names wrongly has none.
    // Catches: the answer set aside before it is compared; the instance that answered judged by the row of the site the link names.
    [Theory]
    [InlineData("the load", true)]
    [InlineData("the load", false)]
    [InlineData("the completion", true)]
    [InlineData("the completion", false)]
    [InlineData("the enabling", true)]
    [InlineData("the enabling", false)]
    public async Task An_answer_of_a_deregistered_peer_that_shows_a_going_back_stops_the_restore(string at, bool named)
    {
        var (a, b, _) = await BesideAMistakenOne();
        await using var siteA = a;
        await using var siteB = b;
        var loaded = (await b.Read(r => r.Cursors(Cancel))).Single(c => c.OriginSite == DirectSite.SiteA).Stream;
        await using var restored = await a.Backup();
        var link = new Naming(
            new Meanwhile<IncarnationsRequest>(new DirectLink(b.Site, DirectSite.SiteA), answer =>
            {
                var said = Assert.IsType<IncarnationsAnswer>(ReplicationMessage.FromBytes(answer!));
                return Task.FromResult<byte[]?>(
                    (said with { Incarnations = [.. said.Incarnations.Select(i => i.Stream == loaded ? i with { HeadChangeId = AnotherChange } : i)] }).ToBytes());
            }),
            named ? Mistaken : null);

        var progress = await restored.Site.RestoreBackup(
            new RestoreOptions(Rejoin: at != "the enabling", OpenDegradedIfUnreachable: false, StopBeforeReplay: false), at == "the load" ? link : null, Cancel);
        if (at != "the load")
        {
            AssertSetup(!progress.GoneBack, "the load to adopt");
            progress = at == "the completion" ? await restored.Site.CompleteRestore(link, Cancel) : await restored.Site.EnableReplication(link, Cancel);
        }

        Assert.True(progress.GoneBack);
        Assert.True((await StateOf(restored)).GoneBack);
    }

    // A request that contradicts itself: the peer given is one the site has deregistered, and the link leads to the one it has registered.
    // By the first nobody would be asked, and the restore would open, not degraded, without what the second holds of the site's own writes.
    // Catches: either of the two taken for the peer without a word; anything written before the refusal.
    [Fact]
    public async Task A_load_whose_peer_and_link_name_two_sites_is_refused_before_it_changes_anything()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        (await a.Site.RegisterPeer(admin, Mistaken, Cancel)).AssertCommitted();
        (await a.Site.DeregisterPeer(admin, Mistaken, Cancel)).AssertCommitted();
        await using var restored = await a.Backup();
        (await b.Site.CreateProject(admin, "more", "More", Cancel)).AssertCommitted();
        var link = Counting(b);
        var before = (await restored.Read(r => r.Counter(Cancel)), await StateOf(restored));

        var refused = await restored.Site.RestoreBackup(
            new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: false) { Peer = Mistaken }, link, Cancel);

        Assert.Equal((WriteRefusal.Invalid, 0), (refused.Refusal, link.Met));
        Assert.Equal(before, (await restored.Read(r => r.Counter(Cancel)), await StateOf(restored)));
        await Load(restored, rejoin: true, link);
        await restored.PullFrom(b);
        Assert.Equal((RestorePhase.Open, ServiceMode.Open), await Completed(restored));
        (await restored.Site.CreateProject(admin, "open", "Open", Cancel)).AssertCommitted();
    }

    // K-4: the refusal as deregistered stands on the row of the peer that gave it, and "a completed exchange" with that peer lifts its fence.
    // Catches: the refusal of a load's call recorded on every registered row: no exchange is ever made with the mistaken site, so the fence
    // on its row makes the site read-only for good, and it cannot deregister that site either.
    [Fact]
    public async Task A_refusal_of_a_loads_call_is_recorded_for_the_peer_asked_alone_and_goes_once_that_peer_registers_the_site_again()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        (await a.Site.RegisterPeer(admin, Mistaken, Cancel)).AssertCommitted();
        await using var restored = await a.Backup();
        (await b.Site.DeregisterPeer(admin, DirectSite.SiteA, Cancel)).AssertCommitted();
        var link = new DirectLink(b.Site, DirectSite.SiteA);

        await Load(restored, rejoin: true, link);

        var rows = await restored.Read(r => r.Peers(Cancel));
        Assert.Equal((true, PeerError.Deregistered), rows.Where(p => p.Site == DirectSite.SiteB).Select(p => (p.FencedAsDeregistered, p.LastError)).Single());
        Assert.Equal((false, null), rows.Where(p => p.Site == Mistaken).Select(p => (p.FencedAsDeregistered, p.LastError)).Single());
        (await b.Site.RegisterPeer(admin, DirectSite.SiteA, Cancel)).AssertCommitted();
        await restored.Site.CompleteRestore(link, Cancel);
        await Replay(restored, b);
        Assert.Equal((RestorePhase.Open, ServiceMode.Open), await Completed(restored));
        (await restored.Site.CreateProject(admin, "open", "Open", Cancel)).AssertCommitted();
        (await restored.Site.DeregisterPeer(admin, Mistaken, Cancel)).AssertCommitted();
    }

    /// <summary>A holds B deregistered and a site that does not exist registered; B, which has A registered, holds one change that A lacks.</summary>
    private static async Task<(DirectSite A, DirectSite B, EntityRef Administrator)> BesideAMistakenOne()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await Settle(a, b);
        (await a.Site.RegisterPeer(admin, Mistaken, Cancel)).AssertCommitted();
        (await a.Site.DeregisterPeer(admin, DirectSite.SiteB, Cancel)).AssertCommitted();
        (await b.Site.CreateProject(admin, "more", "More", Cancel)).AssertCommitted();
        return (a, b, admin);
    }

    /// <summary>A load that rejoins and whose adoption is refused for the clock (T-5), which is vouched for from then on.</summary>
    private static async Task LoadRefusedForTheClock(DirectSite site, IPeerLink link, SiteId peer, DirectSite b)
    {
        site.Clock.Advance(TimeSpan.FromDays(1));
        b.Clock.Advance(TimeSpan.FromDays(1));
        site.Clock.IsSynchronised = false;
        var loaded = await site.Site.RestoreBackup(
            new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: false) { Peer = peer }, link, Cancel);
        AssertSetup(loaded.Phase == RestorePhase.Loaded && loaded.Refusal?.ReadOnly == ReadOnlyCause.ClockUncorroborated, "the adoption to be refused for the clock");
        site.Clock.IsSynchronised = true;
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

    private static Task Load(DirectSite site, bool rejoin, IPeerLink link) => Load(site, rejoin, link, DirectSite.SiteB);

    private static async Task Load(DirectSite site, bool rejoin, IPeerLink? link, SiteId? peer)
    {
        var loaded = await site.Site.RestoreBackup(
            new RestoreOptions(rejoin, OpenDegradedIfUnreachable: false, StopBeforeReplay: false) { Peer = peer }, link, Cancel);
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

    /// <summary>The restore's mark given by an incarnation that another site's row says is retired.</summary>
    private sealed class GivenByAnOlderInstance(IncarnationId giver) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var other = (await writer.Sites(cancellationToken)).Single(s => s.Id == DirectSite.SiteB);
            writer.Replace(other with
            {
                RetiredIncarnations = new ValueMap<IncarnationId, Sequence>(other.RetiredIncarnations.Append(KeyValuePair.Create(giver, new Sequence(1)))),
            });
            await writer.Put((await writer.State(cancellationToken))! with { MarkPending = false, MarkGivenBy = giver }, cancellationToken);
            return TransactionEnd<bool>.Committed(true, null);
        }
    }

    /// <summary>A link that names what the test says as the site it leads to, whoever answers over it.</summary>
    private sealed class Naming(IPeerLink inner, SiteId? site) : IPeerLink
    {
        public SiteId? Site => site;

        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) => inner.Send(request, cancellationToken);
    }

    /// <summary>A link on which nobody answers: B's, unless the test says another's.</summary>
    private sealed class OutOfReach(SiteId? site = null) : IPeerLink
    {
        public SiteId? Site => site ?? DirectSite.SiteB;

        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);
    }
}
