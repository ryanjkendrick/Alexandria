using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// Decision 159 (I-5, I-6, I-7, I-8, K-4, T-4, T-6): the peer knows an incarnation of the site that an earlier restore adopted while the
// site's clock stood two hours ahead. The backup document, from "Restore isolated a backup that holds the peer deregistered" to "The site
// itself may have to wait before it opens", sends an operator down each way tried here. A is the site, restored; B is the peer.
public sealed class LaterIncarnationDirectTests
{
    private static readonly TimeSpan Ahead = TimeSpan.FromHours(2);

    // Longer than the skew bound, which is a minute (T-4).
    private static readonly TimeSpan Gap = TimeSpan.FromMinutes(10);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // I-6: "One that is left with no peer (K-4) asks nobody and opens, and it is retired (I-8) when it meets a peer, registered again, that
    // knows of such a one"; "where its rows do not name that incarnation it is retired again, until the site's clock has passed the later
    // adoption". The site learns it in an exchange of either's asking (I-8).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_restore_of_a_backup_that_holds_the_peer_deregistered_is_retired_each_time_until_the_clock_has_passed_the_later_adoption(bool theSiteAsks)
    {
        await using var later = await Later.Adopted();
        var b = later.B;

        foreach (var elapsed in new[] { TimeSpan.Zero, Ahead / 2 })
        {
            later.Advance(elapsed);
            var restored = await later.Backup();
            await RestoreAlone(later, restored);
            Assert.True(await AdoptionOf(restored) < later.Adoption);

            await (theSiteAsks ? restored.PullFrom(b) : b.PullFrom(restored));

            await AssertRetired(restored, later.Administrator);
            await Settle(restored, b);
            await AssertRetired(restored, later.Administrator);
            Assert.Equal(later.Incarnation, (await RowOfA(b)).CurrentIncarnation);
        }

        later.Advance(Ahead / 2 + TimeSpan.FromMinutes(1));
        var last = await later.Backup();
        await RestoreAlone(later, last);
        Assert.True(await AdoptionOf(last) > later.Adoption);

        await (theSiteAsks ? last.PullFrom(b) : b.PullFrom(last));

        await AssertStands(last, later);
        var written = (await last.Site.CreateProject(later.Administrator, "stands", "Stands", Cancel)).AssertCommitted();
        await b.PullFrom(last);
        Assert.True(await Holds(b, written));
    }

    // I-6: "Such a backup is restored isolated, and the peer is registered before the enabling, whose call then asks it", and the new
    // incarnation "adopts above every other incarnation of its site that those rows or an answer name". The site is registered at the peer
    // too, which had deregistered it (K-4). T-4: the peer then defers what the site writes, since the adoption is more than the bound
    // ahead of its clock, until its operator accepts it (T-6); it does not where it has accepted the earlier restore's changes already.
    // The site takes the peer's changes meanwhile.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_same_backup_restored_isolated_asks_the_peer_registered_before_the_enabling_and_is_not_retired(bool acceptedBefore)
    {
        await using var later = await Later.Adopted();
        var (b, admin) = (later.B, later.Administrator);
        if (acceptedBefore)
        {
            (await b.Site.AcceptSkew(admin, DirectSite.SiteA, Cancel)).AssertCommitted();
        }

        (await b.Site.DeregisterPeer(admin, DirectSite.SiteA, Cancel)).AssertCommitted();
        var restored = await later.Backup();
        await EnableAfterAnIsolatedRestore(later, restored);
        Assert.True(await AdoptionOf(restored) > later.Adoption);

        await Settle(restored, b);

        Assert.Equal((RestorePhase.Open, ServiceMode.Open), await Completed(restored));
        await AssertStands(restored, later);
        var ofTheSite = (await restored.Site.CreateProject(admin, "site", "Site", Cancel)).AssertCommitted();
        var ofThePeer = (await b.Site.CreateProject(admin, "peer", "Peer", Cancel)).AssertCommitted();
        await Settle(restored, b);
        Assert.True(await Holds(restored, ofThePeer));
        Assert.Equal(acceptedBefore, await Holds(b, ofTheSite));
        Assert.Equal(
            acceptedBefore ? [] : [DirectSite.SiteA],
            (await b.Site.ObserveReport(Cancel)).Alerts.Where(a => a.Kind == SiteAlertKind.ClockSkewDeferred).Select(a => a.Origin!.Value));
        if (!acceptedBefore)
        {
            (await b.Site.AcceptSkew(admin, DirectSite.SiteA, Cancel)).AssertCommitted();
            Assert.True(await Holds(b, ofTheSite));
        }
    }

    // I-6: "A backup of the retired instance itself is such a one, and its rows name the later incarnation too, since the exchange that
    // retired it told it (I-5)", so that a restore of it adopts above that one "whether or not anyone answers"; "the new instance retires
    // that incarnation at what it had written, and serves its stream to the peer as any retired one (I-7)". The mark is what the peer
    // holds of each stream (I-7), taken at the load or, where nobody answered it, at the completion (I-6).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_backup_of_the_retired_instance_that_holds_its_peer_adopts_above_the_later_incarnation_and_brings_what_it_wrote(bool inReachAtTheLoad)
    {
        await using var later = await Later.Adopted();
        var retired = await later.Backup();
        var written = await RestoreAlone(later, retired);
        await retired.PullFrom(later.B);
        await AssertRetired(retired, later.Administrator);
        AssertSetup(Assert.Single(await retired.Read(r => r.Peers(Cancel))).IsPeer, "the retired instance to hold its peer registered");

        await AssertItsBackupBringsWhatItWrote(later, retired, written, inReachAtTheLoad);
    }

    // The same "where the restore had not registered that peer yet (K-4)": it opened degraded, its peer out of reach, and was retired by the
    // first exchange. The peer cannot pull from it. A restore of its backup asks "the peer its restore was pointed at" (K-4), and registers it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_backup_of_an_instance_retired_before_it_registered_its_peer_does_the_same_and_registers_the_peer(bool inReachAtTheLoad)
    {
        await using var later = await Later.Adopted(beforeTheRegistration: true);
        var retired = await later.Backup();
        await retired.Site.RestoreBackup(
            new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: true, StopBeforeReplay: false) { Peer = DirectSite.SiteB }, new OutOfReach(), Cancel);
        AssertSetup(await Completed(retired) == (RestorePhase.Open, ServiceMode.OpenDegraded), "the restore to open degraded");
        var written = (await retired.Site.CreateProject(later.Administrator, "alone", "Alone", Cancel)).AssertCommitted();
        await retired.PullFrom(later.B);
        await AssertRetired(retired, later.Administrator);
        AssertSetup((await retired.Read(r => r.Peers(Cancel))).Count == 0, "the retired instance to hold no row of its peer");
        Assert.Equal(ExchangeOutcome.NotRegistered, (await later.B.PullFrom(retired)).Outcome);

        await AssertItsBackupBringsWhatItWrote(later, retired, written, inReachAtTheLoad);
    }

    // I-7, T-4: the answer names the later incarnation by its adoption HLC alone, so what was written under it after a gap longer than the
    // bound is deferred in the replay, "also where the peer has accepted it", and so is what the peer stamped since; the restore does not
    // open short of its mark. T-6: the override may run on an instance that is replaying, "and it may name the site itself where the
    // deferred changes belong to an incarnation of the site that is retired"; run for the site it "raises the site's clock to where the
    // peer's was raised by the same changes, and the next exchange then passes the peer's" (decision 159).
    [Theory]
    [InlineData("isolated", true)]
    [InlineData("isolated", false)]
    [InlineData("backup of the retired instance", true)]
    [InlineData("backup of the retired instance", false)]
    public async Task What_the_later_incarnation_wrote_after_a_gap_keeps_the_restore_in_its_replay_until_the_override_names_the_site(string way, bool accepted)
    {
        await using var later = await Later.Adopted();
        var (b, admin) = (later.B, later.Administrator);
        var late = await later.WriteAfterAGap(async site => (await site.CreateProject(admin, "late", "Late", Cancel)).AssertCommitted());
        EntityRef? after = null;
        if (accepted)
        {
            (await b.Site.AcceptSkew(admin, DirectSite.SiteA, Cancel)).AssertCommitted();
            after = (await b.Site.CreateProject(admin, "after", "After", Cancel)).AssertCommitted();
        }

        var restored = await Remedy(later, way);
        await Replay(restored, b);

        Assert.Equal((RestorePhase.Replaying, ServiceMode.Maintenance), await Completed(restored));
        Assert.Equal(accepted ? [DirectSite.SiteA, DirectSite.SiteB] : [DirectSite.SiteA], await DeferredForSkew(restored));
        Assert.False(await Holds(restored, late));

        (await restored.Site.AcceptSkew(admin, DirectSite.SiteA, Cancel)).AssertCommitted();
        await restored.PullFrom(b);

        Assert.Empty(await restored.Read(r => r.Buffer(Cancel)));
        Assert.Equal((RestorePhase.Open, ServiceMode.Open), await Completed(restored));
        Assert.True(await Holds(restored, late));
        Assert.True(after is not { } ofThePeer || await Holds(restored, ofThePeer));
        await AssertStands(restored, later);
    }

    // Decision 159: "where it does not, as where those changes have become stubs, which move no clock, the peer is named in a second run".
    // T-6: the override "is refused as invalid when the named origin has none, whatever else of that origin is buffered".
    [Theory]
    [InlineData("isolated")]
    [InlineData("backup of the retired instance")]
    public async Task Where_only_the_peers_changes_are_deferred_the_override_for_the_site_is_invalid_and_the_one_for_the_peer_ends_the_wait(string way)
    {
        await using var later = await Later.Adopted();
        var (b, admin) = (later.B, later.Administrator);
        var late = await later.WriteAfterAGap(async site => (await site.CreatePage(admin, later.Project.Id, "Late", "Text", null, null, Cancel)).AssertCommitted().Page);
        (await b.Site.AcceptSkew(admin, DirectSite.SiteA, Cancel)).AssertCommitted();
        (await b.Site.Expunge(admin, [late], "removed", Cancel)).AssertCommitted();
        var after = (await b.Site.CreateProject(admin, "after", "After", Cancel)).AssertCommitted();

        var restored = await Remedy(later, way);
        await Replay(restored, b);

        Assert.Equal((RestorePhase.Replaying, ServiceMode.Maintenance), await Completed(restored));
        Assert.Equal([DirectSite.SiteB], await DeferredForSkew(restored));
        Assert.Contains(await restored.Read(r => r.Stubs(Cancel)), c => c.OriginIncarnation == later.Incarnation);
        Assert.Equal(WriteRefusal.Invalid, (await restored.Site.AcceptSkew(admin, DirectSite.SiteA, Cancel)).Refusal);
        Assert.Equal([DirectSite.SiteB], await DeferredForSkew(restored));

        (await restored.Site.AcceptSkew(admin, DirectSite.SiteB, Cancel)).AssertCommitted();

        Assert.Empty(await restored.Read(r => r.Buffer(Cancel)));
        Assert.Equal((RestorePhase.Open, ServiceMode.Open), await Completed(restored));
        Assert.True(await Holds(restored, after));
        Assert.Null(await restored.Read(r => r.Find<PageRow>(late.Id, Cancel)));
        await AssertStands(restored, later);
    }

    // Decision 159: a seed "taken before waits as a restore does, since a seed opens over nothing that waits for clock skew (I-7), and the
    // same override ends it", whether or not its exporter has accepted the changes since.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_seed_taken_before_the_peer_accepted_waits_in_its_replay_until_the_override_names_the_site(bool acceptedSince)
    {
        await using var later = await Later.Adopted();
        var (b, admin) = (later.B, later.Administrator);
        var late = await later.WriteAfterAGap(async site => (await site.CreateProject(admin, "late", "Late", Cancel)).AssertCommitted());
        var seed = (await b.Site.ExportSeed(Cancel)).Seed!;
        EntityRef? after = null;
        if (acceptedSince)
        {
            (await b.Site.AcceptSkew(admin, DirectSite.SiteA, Cancel)).AssertCommitted();
            after = (await b.Site.CreateProject(admin, "after", "After", Cancel)).AssertCommitted();
        }

        await using var seeded = await Seeded(later, seed);
        await Replay(seeded, b);

        Assert.Equal((RestorePhase.Replaying, ServiceMode.Maintenance), await Completed(seeded));
        Assert.Equal(acceptedSince ? [DirectSite.SiteA, DirectSite.SiteB] : [DirectSite.SiteA], await DeferredForSkew(seeded));

        (await seeded.Site.AcceptSkew(admin, DirectSite.SiteA, Cancel)).AssertCommitted();
        await seeded.PullFrom(b);

        Assert.Equal((RestorePhase.Open, ServiceMode.Open), await Completed(seeded));
        Assert.True(await Holds(seeded, late));
        Assert.True(after is not { } ofThePeer || await Holds(seeded, ofThePeer));
        await AssertStands(seeded, later);
    }

    // Decision 159: "A seed taken after the peer has accepted the changes does not wait: its adoption is stamped above the last HLC of the
    // exporter (T-5), which is past them, and its cursors stand above them." What the peer writes since passes too.
    [Fact]
    public async Task A_seed_taken_after_the_peer_accepted_does_not_wait()
    {
        await using var later = await Later.Adopted();
        var (b, admin) = (later.B, later.Administrator);
        var late = await later.WriteAfterAGap(async site => (await site.CreateProject(admin, "late", "Late", Cancel)).AssertCommitted());
        (await b.Site.AcceptSkew(admin, DirectSite.SiteA, Cancel)).AssertCommitted();
        var exported = (await b.Read(r => r.Counter(Cancel)))!.LastHlc!.Value;
        var seed = (await b.Site.ExportSeed(Cancel)).Seed!;
        var after = (await b.Site.CreateProject(admin, "after", "After", Cancel)).AssertCommitted();

        await using var seeded = await Seeded(later, seed);
        Assert.True(await AdoptionOf(seeded) > exported);
        Assert.True(await Holds(seeded, late));
        await seeded.PullFrom(b);

        Assert.Empty(await DeferredForSkew(seeded));
        Assert.Equal((RestorePhase.Open, ServiceMode.Open), await Completed(seeded));
        Assert.True(await Holds(seeded, after));
        await AssertStands(seeded, later);
    }

    /// <summary>
    /// A backup of the retired instance, restored with rejoin: above the later incarnation by its own rows, its mark from the peer; and
    /// its exchanges raise the peer's fence (I-3), up to which the peer then pulls the retired incarnation's stream.
    /// </summary>
    private static async Task AssertItsBackupBringsWhatItWrote(Later later, DirectSite retired, EntityRef written, bool inReachAtTheLoad)
    {
        var b = later.B;
        var counter = (await retired.Read(r => r.Counter(Cancel)))!;
        var (stream, head) = (counter.Stream!.Value, counter.Head);
        Assert.False(await Holds(b, written));
        Assert.NotEqual(head, (await RowOfA(b)).RetiredIncarnations.GetValueOrDefault(stream.Incarnation));
        await using var restored = await retired.Backup();
        Assert.Equal((later.Incarnation, later.Adoption), ((await RowOfA(restored)).CurrentIncarnation, (await RowOfA(restored)).CurrentIncarnationHlc));
        var link = Counting(b);

        await Load(restored, rejoin: true, inReachAtTheLoad ? link : new OutOfReach());

        Assert.True(await AdoptionOf(restored) > later.Adoption);
        Assert.Equal(!inReachAtTheLoad, (await StateOf(restored)).MarkPending);
        if (!inReachAtTheLoad)
        {
            await restored.Site.CompleteRestore(link, Cancel);
        }

        Assert.Equal(1, link.Met);
        var state = await StateOf(restored);
        var ofB = (await b.Read(r => r.Counter(Cancel)))!;
        Assert.Equal((false, ofB.Incarnation), (state.MarkPending, state.MarkGivenBy));
        Assert.Equal(ofB.Head, state.HighWaterMark[ofB.Stream!.Value]);
        Assert.Equal((await b.Read(r => r.Cursor(later.Stream, Cancel)))!.ReceivedSequence, state.HighWaterMark[later.Stream]);
        Assert.Equal(head, (await RowOfA(restored)).RetiredIncarnations[stream.Incarnation]);
        Assert.True(Assert.Single(await restored.Read(r => r.Peers(Cancel))).IsPeer);

        await Replay(restored, b);
        Assert.Equal((RestorePhase.Open, ServiceMode.Open), await Completed(restored));
        Assert.Equal(head, (await RowOfA(b)).RetiredIncarnations[stream.Incarnation]);
        await b.PullFrom(restored);

        Assert.True(await Holds(b, written));
        var cursor = (await b.Read(r => r.Cursor(stream, Cancel)))!;
        Assert.Equal((head, head), (cursor.ReceivedSequence, cursor.AppliedWatermark));
        await AssertStands(restored, later);
    }

    /// <summary>One of the two ways the backup document gives for a site that is, or would be, retired; the restore has adopted above the later incarnation.</summary>
    private static async Task<DirectSite> Remedy(Later later, string way)
    {
        var restored = await later.Backup();
        if (way == "isolated")
        {
            await EnableAfterAnIsolatedRestore(later, restored);
            Assert.True(await AdoptionOf(restored) > later.Adoption);
            return restored;
        }

        await RestoreAlone(later, restored);
        await restored.PullFrom(later.B);
        await AssertRetired(restored, later.Administrator);
        var again = later.Owned(await restored.Backup());
        await Load(again, rejoin: true, Counting(later.B));
        Assert.True(await AdoptionOf(again) > later.Adoption);
        return again;
    }

    /// <summary>The backup that holds B deregistered, restored with rejoin: it asks nobody and opens, writes, and registers B again. Returns what it wrote.</summary>
    private static async Task<EntityRef> RestoreAlone(Later later, DirectSite restored)
    {
        var link = Counting(later.B);
        await Load(restored, rejoin: true, link);
        Assert.Equal((RestorePhase.Open, ServiceMode.Open), await Completed(restored));
        Assert.Equal(0, link.Met);
        var written = (await restored.Site.CreateProject(later.Administrator, "alone", "Alone", Cancel)).AssertCommitted();
        (await restored.Site.RegisterPeer(later.Administrator, DirectSite.SiteB, Cancel)).AssertCommitted();
        return written;
    }

    /// <summary>The backup that holds B deregistered, restored isolated; B registered there, and the site at B where B had deregistered it; and then the enabling, which B answers.</summary>
    private static async Task EnableAfterAnIsolatedRestore(Later later, DirectSite restored)
    {
        await Load(restored, rejoin: false, null);
        AssertSetup(await StateOf(restored) is { Mode: ServiceMode.OpenIsolated }, "the restore to open isolated");
        (await restored.Site.RegisterPeer(later.Administrator, DirectSite.SiteB, Cancel)).AssertCommitted();
        if (!Assert.Single(await later.B.Read(r => r.Peers(Cancel))).IsPeer)
        {
            (await later.B.Site.RegisterPeer(later.Administrator, DirectSite.SiteA, Cancel)).AssertCommitted();
        }

        var link = Counting(later.B);

        var enabled = await restored.Site.EnableReplication(link, Cancel);

        Assert.Equal((1, null, null), (link.Met, enabled.Refusal, enabled.PeerCall));
    }

    private static async Task<DirectSite> Seeded(Later later, byte[] seed)
    {
        var site = await later.A.NewInstance();
        var loaded = await site.Site.LoadSeed(seed, new DirectLink(later.B.Site, DirectSite.SiteA), Cancel);
        AssertSetup((loaded.Refusal, loaded.PrunedHistory, loaded.GoneBack) == (null, false, false), $"the seed to adopt ({loaded.Phase}, {loaded.Refusal})");
        return site;
    }

    private static async Task Load(DirectSite site, bool rejoin, IPeerLink? link)
    {
        var loaded = await site.Site.RestoreBackup(
            new RestoreOptions(rejoin, OpenDegradedIfUnreachable: false, StopBeforeReplay: false) { Peer = DirectSite.SiteB }, link, Cancel);
        AssertSetup((loaded.Refusal, loaded.PrunedHistory, loaded.GoneBack) == (null, false, false), $"the load to adopt ({loaded.Phase}, {loaded.Refusal})");
    }

    /// <summary>I-8: the instance stops writing changes of its own for good and raises an alert.</summary>
    private static async Task AssertRetired(DirectSite site, EntityRef admin)
    {
        Assert.Equal(ReadOnlyCause.IncarnationRetired, (await site.Site.CreateProject(admin, "refused", "Refused", Cancel)).Refusal?.ReadOnly);
        Assert.Contains((await site.Site.ObserveReport(Cancel)).Alerts, a => a.Kind == SiteAlertKind.SelfFenced);
    }

    /// <summary>The instance writes, and once the two have exchanged its incarnation is A's current one at both, the later one retired.</summary>
    private static async Task AssertStands(DirectSite site, Later later)
    {
        await Settle(site, later.B);
        (await site.Site.CreateProject(later.Administrator, "open", "Open", Cancel)).AssertCommitted();
        var incarnation = (await site.Read(r => r.Counter(Cancel)))!.Incarnation;
        foreach (var at in new[] { site, later.B })
        {
            var row = await RowOfA(at);
            Assert.Equal(incarnation, row.CurrentIncarnation);
            Assert.Contains(later.Incarnation, row.RetiredIncarnations.Keys);
        }
    }

    private static async Task<bool> Holds(DirectSite site, EntityRef project) => await site.Read(r => r.Find<ProjectRow>(project.Id, Cancel)) is not null;

    /// <summary>The sites whose changes are deferred for skew at the site, in the order of their identifiers.</summary>
    private static async Task<IReadOnlyList<SiteId>> DeferredForSkew(DirectSite site) =>
        [.. (await site.Read(r => r.Buffer(Cancel))).Where(e => e.Reason == BufferReason.ClockSkew).Select(e => e.OriginSite).Distinct().OrderBy(s => s.Value)];

    private static async Task<SiteRow> RowOfA(DirectSite at) => (await at.Read(r => r.Sites(Cancel))).Single(s => s.Id == DirectSite.SiteA);

    /// <summary>The adoption HLC of the incarnation the site, an instance of A, writes under.</summary>
    private static async Task<Hlc> AdoptionOf(DirectSite site)
    {
        var row = await RowOfA(site);
        AssertSetup(row.CurrentIncarnation == (await site.Read(r => r.Counter(Cancel)))!.Incarnation, "the instance's own incarnation to be current in its rows");
        return row.CurrentIncarnationHlc;
    }

    private static async Task<SiteStateRow> StateOf(DirectSite site) => (await site.Read(r => r.State(Cancel)))!;

    private static async Task<(RestorePhase? Phase, ServiceMode? Mode)> Completed(DirectSite site)
    {
        var progress = await site.Site.CompleteRestore(new OutOfReach(), Cancel);
        return (progress.Phase, progress.Mode);
    }

    private static Meanwhile<IncarnationsRequest> Counting(DirectSite peer) =>
        new(new DirectLink(peer.Site, DirectSite.SiteA), Task.FromResult);

    /// <summary>Two exchanges: the site may learn of B's incarnation in the first, and B's report counts from the one after (I-6).</summary>
    private static async Task Replay(DirectSite site, DirectSite b)
    {
        await site.PullFrom(b);
        await site.PullFrom(b);
    }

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
    /// A pair that has exchanged everything; a backup of A that holds B deregistered, or no row of B; and an instance of A restored from
    /// another backup while A's clock stood <see cref="Ahead"/> ahead, whose incarnation B knows. A's clock is right again.
    /// </summary>
    private sealed class Later : IAsyncDisposable
    {
        private readonly List<DirectSite> _owned = [];
        private DirectSite _unused;

        private Later(DirectSite a, DirectSite b, EntityRef administrator, EntityRef project, DirectSite instance, DirectSite source)
        {
            (A, B, Administrator, Project, Instance, _unused) = (a, b, administrator, project, instance, source);
            _owned.AddRange([a, b, instance, source]);
        }

        public DirectSite A { get; }

        public DirectSite B { get; }

        public EntityRef Administrator { get; }

        public EntityRef Project { get; }

        public DirectSite Instance { get; }

        public OriginStream Stream { get; private set; }

        public IncarnationId Incarnation => Stream.Incarnation;

        public Hlc Adoption { get; private set; }

        public static async Task<Later> Adopted(bool beforeTheRegistration = false)
        {
            var a = await DirectSite.Create(DirectSite.SiteA, "A", 1);
            var b = await DirectSite.Create(DirectSite.SiteB, "B", 2);
            var admin = (await a.Site.Initialise(Cancel)).Administrator;
            var source = beforeTheRegistration ? await a.Backup() : null;
            (await a.Site.RegisterPeer(admin, DirectSite.SiteB, Cancel)).AssertCommitted();
            if (beforeTheRegistration)
            {
                // Not seeded from A: B would then hold nothing of A's stream from before its seed, which that backup lacks (I-7).
                (await b.Site.RegisterPeer((await b.Site.Initialise(Cancel)).Administrator, DirectSite.SiteA, Cancel)).AssertCommitted();
            }
            else
            {
                await b.Site.LoadSeed((await a.Site.ExportSeed(Cancel)).Seed!, new DirectLink(a.Site, DirectSite.SiteB), Cancel);
                AssertSetup((await b.Site.CompleteRestore(Cancel)).Phase == RestorePhase.Open, "B's seed to open");
            }

            var project = (await a.Site.CreateProject(admin, "ops", "Ops", Cancel)).AssertCommitted();
            await Settle(a, b);
            var instance = await a.Backup();
            if (source is null)
            {
                (await a.Site.DeregisterPeer(admin, DirectSite.SiteB, Cancel)).AssertCommitted();
                source = await a.Backup();
            }

            // One further on, since the first copy of A draws the identifiers that the instance above draws.
            var later = new Later(a, b, admin, project, instance, await source.Backup());
            later.Owned(source);
            a.Clock.JumpWall(Ahead);
            await Load(instance, rejoin: true, Counting(b));
            await Replay(instance, b);
            AssertSetup(await Completed(instance) == (RestorePhase.Open, ServiceMode.Open), "the earlier restore to open");
            await b.PullFrom(instance);
            later.Stream = (await instance.Read(r => r.Counter(Cancel)))!.Stream!.Value;
            later.Adoption = await AdoptionOf(instance);
            a.Clock.JumpWall(-Ahead);
            AssertSetup((await RowOfA(b)).CurrentIncarnation == later.Incarnation, "B to know the later incarnation as A's current one");
            return later;
        }

        /// <summary>A write of the later incarnation, <see cref="Gap"/> after its adoption by its own clock, which B has pulled and defers.</summary>
        public async Task<EntityRef> WriteAfterAGap(Func<SiteService, Task<EntityRef>> write)
        {
            Advance(Gap);
            A.Clock.JumpWall(Ahead);
            var written = await write(Instance.Site);
            await B.PullFrom(Instance);
            A.Clock.JumpWall(-Ahead);
            AssertSetup((await DeferredForSkew(B)).SequenceEqual([DirectSite.SiteA]), "B to defer what the later incarnation wrote");
            return written;
        }

        /// <summary>Time passes at both sites.</summary>
        public void Advance(TimeSpan duration)
        {
            A.Clock.Advance(duration);
            B.Clock.Advance(duration);
        }

        /// <summary>The backup, each time on a database of its own and for an instance that draws its identifiers from a source of its own.</summary>
        public async Task<DirectSite> Backup()
        {
            var given = _unused;
            _unused = Owned(await given.Backup());
            return given;
        }

        public DirectSite Owned(DirectSite site)
        {
            _owned.Add(site);
            return site;
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var site in _owned)
            {
                await site.DisposeAsync();
            }
        }
    }

    /// <summary>B's link, on which nobody answers.</summary>
    private sealed class OutOfReach : IPeerLink
    {
        public SiteId? Site => DirectSite.SiteB;

        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);
    }
}
