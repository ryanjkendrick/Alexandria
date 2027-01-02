using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;
using static Alexandria.Replication.Tests.Product.ApartSites;

namespace Alexandria.Replication.Tests.Product;

// K-1, K-4 (decisions 162, 165, 167 and 168): what a site keeps of its peer's word on pruning, where it lies and whose it is, which no
// view of the contract shows; and a message that does not say from where a stream is served, which no build of the contract sends.
public sealed class PeerWordDirectTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // "What that instance said of the stream it writes under is then kept as an older instance's, where the site has not received all
    // that lies below it"; "the condition is what the site has received, and not what it needs then, because a fence may rise". The
    // current instance's report shows the same gap in the same stream, or none.
    // Catches: the word dropped while the fence is low; kept only where the newer report shows no gap; kept whole, other streams
    // among it; written where a peer never registered has no row, or dropped there.
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task The_word_of_an_instance_learned_to_be_older_outlasts_the_next_report_and_waits_for_the_fence(bool registered, bool showsTheGapToo)
    {
        await using var s = await ApartSites.Create(registered, holdsTheRow: true);
        var third = new IncarnationId(Guid.Parse("01900000-0000-7000-8000-0000000f1621"));
        var another = new ReportedIncarnation(DirectSite.SiteB, third, false, new Sequence(7), null, new Sequence(7)) { Lowest = new Sequence(7) };
        await Completes(s, s.Answers(s.Older, s.OlderAsCurrent(5, 4), another));
        Assert.Equal((s.Older, 2, 0), await Word(s));
        Assert.True(await ShowsPrunedHistory(s.A));

        await Completes(s, s.Answers(Current, s.TheCurrent(), s.OlderAsRetired(0, showsTheGapToo ? 4 : 1)));

        var word = await WordAt(s.A);
        Assert.Equal(Current, word.Last.GivenBy);
        Assert.Equal(new ValueMap<IncarnationId, Sequence>([KeyValuePair.Create(s.Older, new Sequence(4))]), word.Older);
        await Completes(s, s.Answers(Current, s.TheCurrent(), s.OlderAsRetired(0, 1, fence: 5)));
        Assert.True(await ShowsPrunedHistory(s.A));
    }

    // "A message of that instance that does not say from where it serves the stream [...] is no later word and replaces none". "An
    // instance's last word on its own stream is the one that counts [...] also in the report that the site still keeps of it".
    // Catches: the kept word dropped at a message that says nothing of it, beside the report or in it; a later word that leaves the first.
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task A_message_that_does_not_say_from_where_the_stream_is_served_replaces_nothing_and_a_later_word_does(bool registered, bool replaced)
    {
        await using var s = await ApartSites.Create(registered, holdsTheRow: true);
        await Completes(s, s.Answers(s.Older, s.OlderAsCurrent(5, 4)));
        if (replaced)
        {
            await Completes(s, s.Answers(Current, s.TheCurrent(), s.OlderAsRetired(0, 1)));
        }

        // The older instance has learned of the later one, and A learns of it from that answer at the latest.
        await Completes(s, s.Answers(s.Older, s.TheCurrent(), s.OlderAsRetired(5, null, fence: 5)));

        Assert.True(await ShowsPrunedHistory(s.A));
        Assert.Equal(new Sequence(4), await ServesFrom());

        await Completes(s, s.Answers(s.Older, s.TheCurrent(), s.OlderAsRetired(5, 3, fence: 5)));
        Assert.Equal(new Sequence(3), await ServesFrom());

        await Completes(s, s.Answers(s.Older, s.TheCurrent(), s.OlderAsRetired(5, 1, fence: 5)));
        Assert.False(await ShowsPrunedHistory(s.A));
        await Completes(s, s.Answers(Current, s.TheCurrent(), s.OlderAsRetired(0, 1)));
        Assert.Equal((Current, 2, 0), await Word(s));
        Assert.False(await ShowsPrunedHistory(s.A));

        async Task<Sequence?> ServesFrom()
        {
            var word = await WordAt(s.A);
            var inTheReport = word.Last.GivenBy == s.Older ? word.Last.OfItsOwnStream(DirectSite.SiteB)?.Lowest : null;
            var beside = word.Older.TryGetValue(s.Older, out var from) ? from : (Sequence?)null;
            Assert.Equal(!replaced, inTheReport is not null);
            if (beside is not null && inTheReport is not null)
            {
                Assert.Equal(inTheReport, beside);
            }

            return inTheReport ?? beside;
        }
    }

    // The same of an instance that is the peer's current one as far as the site knows, or whose row the site does not hold.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_later_report_of_the_same_instance_that_does_not_say_it_keeps_what_it_said(bool holdsTheRow)
    {
        await using var s = await ApartSites.Create(registered: true, holdsTheRow);
        await Completes(s, s.Answers(s.Older, s.OlderAsCurrent(5, 4)));

        await Completes(s, s.Answers(s.Older, s.OlderAsCurrent(6, null)));

        var own = (await WordAt(s.A)).Last.OfItsOwnStream(DirectSite.SiteB);
        Assert.Equal((new Sequence(6), new Sequence(4)), (own?.Head, own?.Lowest));
    }

    // K-4: a registration again keeps "the same one thing of such a report, and drops the rest. [...] The report of an instance that is the
    // current one as far as the site knows goes whole". Without the row it stays where it was, "until the next report replaces it".
    // Catches: the one entry moved, without the row, to where no later report ends it; more than the one entry kept; the report of the
    // current instance kept.
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task A_registration_again_keeps_the_one_entry_where_it_belongs(bool holdsTheRow, bool knownAsOlder)
    {
        await using var s = await ApartSites.Create(registered: true, holdsTheRow);
        var other = new ReportedIncarnation(DirectSite.SiteA, (await s.A.Read(r => r.Counter(Cancel)))!.Incarnation!.Value, true, new Sequence(0), null, null) { Lowest = new Sequence(1) };
        await Completes(s, s.Answers(s.Older, s.OlderAsCurrent(5, 4), other));
        if (holdsTheRow && knownAsOlder)
        {
            await s.Rewrite(s.A, async writer =>
            {
                var row = (await writer.Sites(Cancel)).Single(x => x.Id == DirectSite.SiteB);
                writer.Replace(row with { RetiredIncarnations = new ValueMap<IncarnationId, Sequence>([KeyValuePair.Create(s.Older, new Sequence(5))]) });
            });
        }

        (await s.A.Site.DeregisterPeer(s.AdministratorOfA, DirectSite.SiteB, Cancel)).AssertCommitted();
        Assert.False(await ShowsPrunedHistory(s.A));
        (await s.A.Site.RegisterPeer(s.AdministratorOfA, DirectSite.SiteB, Cancel)).AssertCommitted();

        Assert.Equal(
            !holdsTheRow ? (s.Older, 1, 0)
                : knownAsOlder ? ((IncarnationId?)null, 0, 1)
                : (null, 0, 0),
            await Word(s));
        Assert.Equal(!holdsTheRow || knownAsOlder, await ShowsPrunedHistory(s.A));
        var registered = Assert.Single(await s.A.Read(r => r.Peers(Cancel)));
        Assert.Equal((null, null), (registered.WatermarksReportedBy, registered.LastSuccessAt));
        if (!holdsTheRow)
        {
            await Completes(s, s.Answers(Current, s.TheCurrent(), s.OlderAsRetired(0, 1)));
            Assert.Equal((Current, 2, 0), await Word(s));
            Assert.False(await ShowsPrunedHistory(s.A));
        }
    }

    // K-1: "the registration moves it", the report and what is kept beside it alike, and the alert stands on.
    // Catches: one of the two left on the state, where nothing reads it once the row is there, or lost.
    [Fact]
    public async Task A_first_registration_moves_everything_kept_to_the_row()
    {
        await using var s = await ApartSites.Create(registered: false, holdsTheRow: true);
        await Completes(s, s.Answers(s.Older, s.OlderAsCurrent(5, 4)));
        await Completes(s, s.Answers(Current, s.TheCurrent(), s.OlderAsRetired(0, 1, fence: 5)));
        var before = await WordAt(s.A);
        Assert.True(await ShowsPrunedHistory(s.A));

        (await s.A.Site.RegisterPeer(s.AdministratorOfA, DirectSite.SiteB, Cancel)).AssertCommitted();

        Assert.Equal(before, await WordAt(s.A));
        Assert.Equal((Current, 1), (before.Last.GivenBy, before.Older.Count));
        Assert.True(await ShowsPrunedHistory(s.A));
        Assert.Null(Assert.Single(await s.A.Read(r => r.Peers(Cancel))).LastSuccessAt);
    }

    // "A load of a backup keeps the word"; I-7: it "stops no restore. It raises the alert alone, in maintenance too".
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_load_of_a_backup_keeps_the_word_and_the_alert_shows_in_maintenance(bool registered)
    {
        await using var s = await ApartSites.Create(registered, holdsTheRow: true);
        await Completes(s, s.Answers(s.Older, s.OlderAsCurrent(5, 4)));
        var before = await WordAt(s.A);
        await using var restored = await s.A.Backup();

        var loaded = await restored.Site.RestoreBackup(new RestoreOptions(true, false, false) { Peer = DirectSite.SiteB }, null, Cancel);

        Assert.Equal((RestorePhase.Adopted, false), (loaded.Phase, loaded.PrunedHistory));
        Assert.Equal(before, await WordAt(restored));
        Assert.Equal((RestorePhase.Replaying, false), (await restored.Site.CompleteRestore(Cancel)) is var completed ? (completed.Phase, completed.PrunedHistory) : default);
        Assert.True(await ShowsPrunedHistory(restored));
    }

    private static async Task Completes(ApartSites s, IPeerLink link) => Assert.Equal(ExchangeOutcome.Completed, (await s.Handshake(s.A, link)).Outcome);

    /// <summary>Who gave the report kept, of how many streams it tells, and how many older instances have a word beside it.</summary>
    private static async Task<(IncarnationId? GivenBy, int Streams, int Older)> Word(ApartSites s)
    {
        var (last, older) = await WordAt(s.A);
        return (last.GivenBy, last.Incarnations.Count, older.Count);
    }
}
