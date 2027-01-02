using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// K-2, K-4, I-10 (decisions 164 (2), 165 (1) and 168 (3)): the second of two enablings side by side, whose call is with the peer while
// the first takes the site out of open isolated. The contract can race the two and cannot name that order.
public sealed class EnablingsSideBySideDirectTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // "The second of two enablings side by side, which finds after its call that the other has taken the site out of open isolated, answers
    // as one that begins there would. That is as invalid [...] but where the restore has stopped at pruned history meanwhile", and then it
    // "reports that step, with the incarnation where one was adopted, and no refusal"; it "goes on storing nothing".
    // Catches: the refusal as invalid beside the step; the answer of its call heard, merged or taken for a mark.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task It_reports_the_stop_of_the_first_at_pruned_history_without_a_refusal_and_stores_nothing(bool stopped)
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await a.PullFrom(b);
        await using var restored = await Isolated(a);
        var toB = new DirectLink(b.Site, DirectSite.SiteA);
        object? before = null;
        var link = new Meanwhile<IncarnationsRequest>(toB, async answer =>
        {
            Assert.Equal((RestorePhase.Adopted, null), (await restored.Site.EnableReplication(toB, Cancel)) is var enabled ? (enabled.Phase, enabled.Refusal) : default);
            if (stopped)
            {
                restored.HasStoppedAtPrunedHistory();
            }

            before = await Stored(restored);
            return answer;
        });
        (await b.Site.CreateProject(administrator, "later", "Later", Cancel)).AssertCommitted();

        var progress = await restored.Site.EnableReplication(link, Cancel);

        Assert.Equal(1, link.Met);
        Assert.Equal((stopped, stopped ? null : WriteRefusal.Invalid), (progress.PrunedHistory, progress.Refusal));
        Assert.Equal((await restored.Read(r => r.Counter(Cancel)))!.Incarnation, progress.Incarnation);
        Assert.NotNull(progress.Incarnation);
        Assert.Equal(before, await Stored(restored));
    }

    // "An answer that shows that the site has gone back stops it before that, as it does any enabling (I-10)."
    // Catches: the second enabling found invalid before its answer is compared, so that a site goes on that its peer has contradicted.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Its_answer_that_shows_the_site_gone_back_stops_the_site_first(bool stopped)
    {
        var (a, b, _) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await a.PullFrom(b);
        await using var restored = await Isolated(a);
        var toB = new DirectLink(b.Site, DirectSite.SiteA);
        var link = new Meanwhile<IncarnationsRequest>(toB, async answer =>
        {
            await restored.Site.EnableReplication(toB, Cancel);
            if (stopped)
            {
                restored.HasStoppedAtPrunedHistory();
            }

            // B holds another change than the restore at the head of the stream the restore writes under.
            var own = (await restored.Read(r => r.Counter(Cancel)))!;
            var told = (IncarnationsAnswer)ReplicationMessage.FromBytes(answer!);
            var contradicts = new ReportedIncarnation(DirectSite.SiteA, own.Incarnation!.Value, true, own.Head, null, null)
            {
                HeadChangeId = new ChangeId(Guid.Parse("01900000-0000-7000-8000-0000000f1642")),
            };
            return (told with { Incarnations = [.. told.Incarnations.Where(i => i.Stream != own.Stream), contradicts] }).ToBytes();
        });

        var progress = await restored.Site.EnableReplication(link, Cancel);

        Assert.Equal((true, ReadOnlyCause.GoneBack), (progress.GoneBack, progress.Refusal?.ReadOnly));
        Assert.True((await restored.Read(r => r.State(Cancel)))!.GoneBack);
    }

    // Decision 164 (2): the stop leaves the site in the mode and at the step where the other call has brought it.
    // Catches: the step put back to the replay at every stop of an enabling, also where the site has left open isolated.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_stop_as_gone_back_leaves_the_mode_and_the_step_that_another_call_has_brought(bool completed)
    {
        var (a, b, _) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await a.PullFrom(b);
        await b.PullFrom(a);
        await using var restored = await Isolated(a);
        var toB = new DirectLink(b.Site, DirectSite.SiteA);
        (ServiceMode, RestorePhase?) brought = default;
        var link = new Meanwhile<IncarnationsRequest>(toB, async answer =>
        {
            Assert.Null((await restored.Site.EnableReplication(toB, Cancel)).Refusal);
            if (completed)
            {
                await restored.PullFrom(b);
                await restored.Site.CompleteRestore(toB, Cancel);
            }

            var state = (await restored.Read(r => r.State(Cancel)))!;
            brought = (state.Mode, state.RestorePhase);
            Assert.Equal(completed ? (ServiceMode.Open, RestorePhase.Open) : (ServiceMode.Maintenance, RestorePhase.Adopted), brought);
            var own = (await restored.Read(r => r.Counter(Cancel)))!;
            var told = (IncarnationsAnswer)ReplicationMessage.FromBytes(answer!);
            var contradicts = new ReportedIncarnation(DirectSite.SiteA, own.Incarnation!.Value, true, own.Head, null, null)
            {
                HeadChangeId = new ChangeId(Guid.Parse("01900000-0000-7000-8000-0000000f1643")),
            };
            return (told with { Incarnations = [.. told.Incarnations.Where(i => i.Stream != own.Stream), contradicts] }).ToBytes();
        });

        var progress = await restored.Site.EnableReplication(link, Cancel);

        Assert.Equal((1, true), (link.Met, progress.GoneBack));
        var stands = (await restored.Read(r => r.State(Cancel)))!;
        Assert.Equal((true, brought), (stands.GoneBack, (stands.Mode, stands.RestorePhase)));
    }

    // K-4: "A refusal as deregistered that an enabling's call meets is recorded also where another enabling has meanwhile taken the site
    // out of open isolated."
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Its_refusal_as_deregistered_is_recorded_where_the_first_has_taken_the_site_out_of_open_isolated(bool stopped)
    {
        var (a, b, _) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await a.PullFrom(b);
        await using var restored = await Isolated(a);
        var toB = new DirectLink(b.Site, DirectSite.SiteA);
        var link = new Meanwhile<IncarnationsRequest>(toB, async _ =>
        {
            await restored.Site.EnableReplication(toB, Cancel);
            if (stopped)
            {
                restored.HasStoppedAtPrunedHistory();
            }

            return new RefusedAnswer(b.Clock.GetUtcNow(), RefusalReason.Deregistered).ToBytes();
        });

        var progress = await restored.Site.EnableReplication(link, Cancel);

        Assert.Equal((stopped, stopped ? null : WriteRefusal.Invalid), (progress.PrunedHistory, progress.Refusal));
        var row = Assert.Single(await restored.Read(r => r.Peers(Cancel)));
        Assert.Equal((true, PeerError.Deregistered), (row.FencedAsDeregistered, row.LastError));
    }

    // Decision 168 (3): an enabling that the pruned-history check refuses "reports the step of pruned history, the incarnation that the site
    // goes on writing under, and no refusal", and "keeps nothing of the report that the peer's answer brought".
    // Catches: the report committed with the stop.
    [Fact]
    public async Task One_refused_for_pruned_history_keeps_nothing_of_the_report_in_the_answer()
    {
        var (a, b, _) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await a.PullFrom(b);
        await using var restored = await Isolated(a);
        var before = (await restored.Read(r => r.State(Cancel)))!;
        var link = new Meanwhile<IncarnationsRequest>(new DirectLink(b.Site, DirectSite.SiteA), answer =>
        {
            var told = (IncarnationsAnswer)ReplicationMessage.FromBytes(answer!);
            return Task.FromResult<byte[]?>((told with
            {
                Incarnations = [.. told.Incarnations.Select(i => i.Stream == new OriginStream(DirectSite.SiteB, told.Reporter!.Value)
                    ? i with { Head = new Sequence(i.Head.Value + 5), Lowest = new Sequence(i.Head.Value + 4) }
                    : i)],
            }).ToBytes());
        });

        var progress = await restored.Site.EnableReplication(link, Cancel);

        Assert.Equal((true, null, ServiceMode.OpenIsolated), (progress.PrunedHistory, progress.Refusal, progress.Mode));
        Assert.Equal((await restored.Read(r => r.Counter(Cancel)))!.Incarnation, progress.Incarnation);
        Assert.Equal(before with { PrunedHistory = true, PrunedHistoryPeer = DirectSite.SiteB }, await restored.Read(r => r.State(Cancel)));
    }

    private static async Task<DirectSite> Isolated(DirectSite site)
    {
        var restored = await site.Backup();
        var loaded = await restored.Site.RestoreBackup(new RestoreOptions(false, false, false), null, Cancel);
        Assert.Equal((RestorePhase.Open, ServiceMode.OpenIsolated), (loaded.Phase, loaded.Mode));
        return restored;
    }

    private static async Task<object> Stored(DirectSite site) => (
        await site.Read(r => r.State(Cancel)),
        await site.Read(r => r.Counter(Cancel)),
        new ValueList<ReplicationPeerRow>(await site.Read(r => r.Peers(Cancel))),
        new ValueList<SiteRow>(await site.Read(r => r.Sites(Cancel))));
}
