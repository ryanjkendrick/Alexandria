using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// K-4 (decisions 91, 122 and 152): what a registration of a peer that this site deregistered says and clears, where the contract
// carries numbers alone and shows no field of the site's state.
public sealed class RegisteredAgainDirectTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // K-4: "That refusal says that the peer will have to be seeded, or this site seeded from it, unless the peer has received them all
    // the same. It also asks whether this site was put back to an earlier state since the two last exchanged". Each number is said for
    // what it counts, and what is not asked for is not spoken of.
    [Theory]
    [InlineData(null, 3L)]
    [InlineData(2L, null)]
    [InlineData(2L, 3L)]
    public void A_refusal_says_what_each_number_counts_and_asks_whether_the_site_was_put_back_where_changes_are_pruned(long? purged, long? pruned)
    {
        var text = new WriteRefusal(WriteRefusalKind.Unacknowledged) { PurgedEntities = purged, PrunedChanges = pruned }.ToAcknowledge;

        Assert.NotNull(text);
        Assert.Equal(purged is not null, text.Contains("retention has purged since it deregistered the peer: 2.", StringComparison.Ordinal));
        Assert.Equal(pruned is not null, text.Contains("no longer holds and that the peer has not acknowledged: 3.", StringComparison.Ordinal));
        Assert.Equal(
            pruned is not null,
            text.Contains("The peer will have to be seeded, or this site seeded from it, unless the peer has received them all the same.", StringComparison.Ordinal));
        Assert.Equal(pruned is not null, text.Contains("Was this site put back to an earlier state since the two last exchanged?", StringComparison.Ordinal));
    }

    [Fact]
    public void No_other_refusal_asks_for_an_acknowledgement()
    {
        foreach (var kind in Enum.GetValues<WriteRefusalKind>().Where(k => k != WriteRefusalKind.Unacknowledged))
        {
            Assert.Null(new WriteRefusal(kind).ToAcknowledge);
        }
    }

    // A site that acknowledges changes B never had: the refusal changes nothing, the right number registers B, and the report of B's
    // current incarnation is gone from the state, while an older instance's word on the row stays.
    // Catches: the state cleared by a request that is refused, or not at all; the older instance's word cleared with the report.
    [Fact]
    public async Task A_registration_again_clears_the_reports_and_keeps_an_older_instances_word_and_a_refused_one_changes_nothing()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        var older = new ValueMap<IncarnationId, Sequence>([KeyValuePair.Create(new IncarnationId(Guid.Parse("01900000-0000-7000-8000-0000000f0123")), new Sequence(4))]);
        var state = (await a.Read(r => r.State(Cancel)))!;
        AssertSetup(state.PeerReportedBy is not null && state.PeerReportedHeads.Count != 0, "A to have kept the report of B's current incarnation");
        await a.Store.Transactions.Run(
            new Rewrite(async writer =>
            {
                var waiting = new WaitingChange(
                    new Coordinates(DirectSite.SiteA, state.PeerReportedHeads.Keys.First().Incarnation, new Sequence(1)), new ChangeId(Guid.Parse("01900000-0000-7000-8000-0000000f0124")));
                await writer.Put(state with { PeerReportedWaiting = new ValueList<WaitingChange>([waiting]) }, Cancel);
                await writer.Put((await writer.Peers(Cancel)).Single() with { OlderInstancesServeFrom = older }, Cancel);
            }),
            Cancel);
        (await a.Site.DeregisterPeer(admin, DirectSite.SiteB, Cancel)).AssertCommitted();
        (await a.Site.CreateProject(admin, "lacking", "Lacking", Cancel)).AssertCommitted();
        a.Clock.Advance(TimeSpan.FromDays(91));
        await a.Site.PruneChangeLog(Cancel);
        var before = (State: await a.Read(r => r.State(Cancel)), Peers: await a.Read(r => r.Peers(Cancel)), Audited: (await a.Read(r => r.Changes(Cancel))).Count);

        var refused = await a.Site.RegisterPeer(admin, DirectSite.SiteB, Cancel);

        Assert.Equal((WriteRefusalKind.Unacknowledged, null), (refused.Refusal!.Kind, refused.Refusal.PurgedEntities));
        var asked = Assert.NotNull(refused.Refusal.PrunedChanges);
        Assert.Equal(before.State, await a.Read(r => r.State(Cancel)));
        Assert.Equal(before.Peers, await a.Read(r => r.Peers(Cancel)));
        Assert.Equal(before.Audited, (await a.Read(r => r.Changes(Cancel))).Count);

        (await a.Site.RegisterPeer(admin, DirectSite.SiteB, null, asked, Cancel)).AssertCommitted();

        var after = (await a.Read(r => r.State(Cancel)))!;
        Assert.Null(after.PeerReportedBy);
        Assert.Empty(after.PeerReportedHeads);
        Assert.Empty(after.PeerReportedWaiting);
        var row = Assert.Single(await a.Read(r => r.Peers(Cancel)));
        Assert.Equal((true, null), (row.IsPeer, row.WatermarksReportedBy));
        Assert.Empty(row.LastReportedWatermarks);
        Assert.Empty(row.LastReportedHeads);
        Assert.Equal(older, row.OlderInstancesServeFrom);
    }

    // Row 122 (3): "The clearing depends on a deregistered row being there, since the same write serves a restore's first registration,
    // which must not discard the answer it has just heard." An enabling registers the peer that answered it, in the transaction that heard it.
    // The report is kept twice over: the write clears nothing where no deregistered row is there, and a restore writes the state it holds
    // after it registers. So this catches only the loss of both; the write's own part is held by
    // A_registration_by_hand_at_a_site_that_holds_no_row_of_the_peer_keeps_the_report_heard_at_the_load.
    [Fact]
    public async Task A_first_registration_keeps_the_report_of_the_answer_that_brought_it()
    {
        await using var a = await DirectSite.Create(DirectSite.SiteA, "A", 1);
        await using var b = await DirectSite.Create(DirectSite.SiteB, "B", 2);
        var adminOfA = (await a.Site.Initialise(Cancel)).Administrator;
        var adminOfB = (await b.Site.Initialise(Cancel)).Administrator;
        await using var restored = await a.Backup();
        (await a.Site.RegisterPeer(adminOfA, DirectSite.SiteB, Cancel)).AssertCommitted();
        (await b.Site.RegisterPeer(adminOfB, DirectSite.SiteA, Cancel)).AssertCommitted();
        await Settle(a, b);

        // B's Site row, which A's backup lacks: without it no answer is taken for one of B's current incarnation.
        var siteB = (await a.Read(r => r.Sites(Cancel))).Single(s => s.Id == DirectSite.SiteB);
        await restored.Store.Transactions.Run(
            new Rewrite(writer =>
            {
                writer.Add(siteB);
                return Task.CompletedTask;
            }),
            Cancel);
        await restored.Site.RestoreBackup(new RestoreOptions(Rejoin: false, OpenDegradedIfUnreachable: false, StopBeforeReplay: false), null, Cancel);
        AssertSetup((await restored.Read(r => r.Peers(Cancel))).Count == 0, "the restore to hold no row for B");

        var enabled = await restored.Site.EnableReplication(new DirectLink(b.Site, DirectSite.SiteA), Cancel);

        Assert.Null(enabled.Refusal);
        AssertSetup(Assert.Single(await restored.Read(r => r.Peers(Cancel))).IsPeer, "the enabling to register B");
        Assert.Equal((await b.Read(r => r.Counter(Cancel)))!.Incarnation, (await restored.Read(r => r.State(Cancel)))!.PeerReportedBy);
    }

    // The same, by the write alone: the operator registers B by hand at the isolated restore, which heard B's report at its load.
    // Catches: the report cleared at every registration, also where no deregistered row is there.
    [Fact]
    public async Task A_registration_by_hand_at_a_site_that_holds_no_row_of_the_peer_keeps_the_report_heard_at_the_load()
    {
        await using var a = await DirectSite.Create(DirectSite.SiteA, "A", 1);
        await using var b = await DirectSite.Create(DirectSite.SiteB, "B", 2);
        var adminOfA = (await a.Site.Initialise(Cancel)).Administrator;
        var adminOfB = (await b.Site.Initialise(Cancel)).Administrator;
        await using var restored = await a.Backup();
        (await a.Site.RegisterPeer(adminOfA, DirectSite.SiteB, Cancel)).AssertCommitted();
        (await b.Site.RegisterPeer(adminOfB, DirectSite.SiteA, Cancel)).AssertCommitted();
        await Settle(a, b);
        var siteB = (await a.Read(r => r.Sites(Cancel))).Single(s => s.Id == DirectSite.SiteB);
        await restored.Store.Transactions.Run(
            new Rewrite(writer =>
            {
                writer.Add(siteB);
                return Task.CompletedTask;
            }),
            Cancel);
        var loaded = await restored.Site.RestoreBackup(
            new RestoreOptions(Rejoin: false, OpenDegradedIfUnreachable: false, StopBeforeReplay: false) { Peer = DirectSite.SiteB },
            new DirectLink(b.Site, DirectSite.SiteA),
            Cancel);
        AssertSetup(loaded.Mode == ServiceMode.OpenIsolated, $"the restore to open isolated ({loaded.Phase}, {loaded.Mode})");
        AssertSetup((await restored.Read(r => r.Peers(Cancel))).Count == 0, "the restore to hold no row for B");
        var heard = (await restored.Read(r => r.State(Cancel)))!;
        AssertSetup(heard.PeerReportedBy == (await b.Read(r => r.Counter(Cancel)))!.Incarnation && heard.PeerReportedHeads.Count != 0, "the load to keep B's report");

        (await restored.Site.RegisterPeer(adminOfA, DirectSite.SiteB, Cancel)).AssertCommitted();

        AssertSetup(Assert.Single(await restored.Read(r => r.Peers(Cancel))).IsPeer, "B to be registered");
        var state = (await restored.Read(r => r.State(Cancel)))!;
        Assert.Equal((heard.PeerReportedBy, heard.PeerReportedHeads, heard.PeerReportedWaiting), (state.PeerReportedBy, state.PeerReportedHeads, state.PeerReportedWaiting));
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
}
