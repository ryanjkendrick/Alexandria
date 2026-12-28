using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// I-6, I-10, K-2 (decision 146): what gives a restore its mark, and its peer's report, where two steps of the restore run beside
// each other and different instances of the peer answer them. The simulation runs one step after another. A is restored; B runs
// on beside the instance restored from its backup, which is the peer's current one and has written since.
public sealed class OlderInstanceMarkTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // "A completion that found a mark standing, and so asked nobody, does not open the restore degraded where that mark is pending
    // by its end: it answers that the restore replays." The handshake with the current instance commits between the completion's
    // reading of the mark and its open check.
    // Catches: the restore opened degraded on the operator's acknowledgement though its peer was asked nothing.
    [Fact]
    public async Task A_completion_that_asked_nobody_does_not_open_the_restore_degraded_on_a_mark_that_became_pending_meanwhile()
    {
        await using var w = await World.Create();
        var restored = w.Restored;
        await restored.Site.RestoreBackup(new RestoreOptions(true, true, false), null, Cancel);
        Assert.Equal(RestorePhase.Replaying, (await restored.Site.CompleteRestore(w.ToOlder, Cancel)).Phase);
        await restored.PullFrom(w.Older);
        Assert.Equal((w.OlderIncarnation, false), await MarkOf(restored));
        var asked = new Meanwhile<IncarnationsRequest>(w.ToOlder, Task.FromResult);
        var handshake = ExchangeOutcome.Unreachable;
        restored.Transactions.At(1, () => handshake = Task.Run(() => restored.Site.OpenPull(DirectSite.SiteB, w.ToCurrent, Cancel)).GetAwaiter().GetResult().Outcome);

        var progress = await restored.Site.CompleteRestore(asked, Cancel);

        Assert.Equal((ExchangeOutcome.Completed, 0), (handshake, asked.Met));
        Assert.Equal((RestorePhase.Replaying, ServiceMode.Maintenance, null), (progress.Phase, progress.Mode, progress.Refusal));
        Assert.Empty((await restored.Site.ObserveReplication(Cancel)).HighWaterMark);

        // The next one asks, and finds the peer out of reach.
        Assert.Equal(ServiceMode.OpenDegraded, (await restored.Site.CompleteRestore(null, Cancel)).Mode);
        Assert.Equal((null, true), await MarkOf(restored));
        Assert.Empty((await restored.Site.ObserveReplication(Cancel)).HighWaterMark);
    }

    /// <summary>What answers the completion that commits second.</summary>
    public enum Second
    {
        /// <summary>The older instance, which the restore knows by then as one.</summary>
        OlderInstance,

        /// <summary>The current instance, before it wrote what the first answer tells of.</summary>
        CurrentInstanceEarlier,
    }

    // I-10: "An answer to a completion's call that finds a mark standing (I-6), judged as if what it says of the peer's
    // incarnations were merged [...] brings no such report: it may be older than the one that came with the mark."
    // Catches: the report, and with it the mark, put back to an earlier answer, on which the restore opens without what the later
    // one told of.
    [Theory]
    [InlineData(Second.OlderInstance)]
    [InlineData(Second.CurrentInstanceEarlier)]
    public async Task An_answer_that_finds_a_mark_standing_brings_no_report_and_moves_no_mark(Second second)
    {
        await using var w = await World.Create();
        var restored = w.Restored;
        await restored.Site.RestoreBackup(new RestoreOptions(true, false, false), null, Cancel);
        SiteStateRow? taken = null;
        var link = new Meanwhile<IncarnationsRequest>(second == Second.OlderInstance ? w.ToOlder : w.ToCurrent, async answer =>
        {
            (await w.Current.Site.CreateProject(w.Administrator, "later-still", "Later still", Cancel)).AssertCommitted();
            Assert.Equal(RestorePhase.Replaying, (await restored.Site.CompleteRestore(w.ToCurrent, Cancel)).Phase);
            taken = await restored.Read(r => r.State(Cancel));
            return answer;
        });

        var progress = await restored.Site.CompleteRestore(link, Cancel);

        Assert.Equal((1, RestorePhase.Replaying), (link.Met, progress.Phase));
        var current = (await w.Current.Read(r => r.Counter(Cancel)))!;
        Assert.Equal((current.Incarnation, current.Incarnation, current.Head), (taken!.MarkGivenBy, taken.PeerReportedBy, taken.HighWaterMark[current.Stream!.Value]));
        Assert.Equal(taken, await restored.Read(r => r.State(Cancel)));
    }

    // The same clause of an answer "that finds the instance open". Another completion, which reached nobody, opened it degraded.
    // Catches: the report kept at an open instance, or a mark taken there.
    [Fact]
    public async Task An_answer_that_finds_the_instance_open_brings_no_report_and_no_mark()
    {
        await using var w = await World.Create();
        var restored = w.Restored;
        await restored.Site.RestoreBackup(new RestoreOptions(true, true, false), null, Cancel);
        SiteStateRow? opened = null;
        var link = new Meanwhile<IncarnationsRequest>(w.ToOlder, async answer =>
        {
            Assert.Equal(ServiceMode.OpenDegraded, (await restored.Site.CompleteRestore(null, Cancel)).Mode);
            opened = await restored.Read(r => r.State(Cancel));
            return answer;
        });

        Assert.Equal((1, ServiceMode.OpenDegraded), ((await restored.Site.CompleteRestore(link, Cancel)).Mode is var mode ? link.Met : 0, mode));

        Assert.Equal((null, null, true), (opened!.PeerReportedBy, opened.MarkGivenBy, opened.MarkPending));
        Assert.Equal(opened, await restored.Read(r => r.State(Cancel)));
    }

    // "A start of the service attempts an adoption as a completion does (T-5); where it finds the restore adopted meanwhile, the
    // answer to its call counts as that to a completion's, here as in I-5, I-7, I-10, K-2 and K-4." A completion that reached nobody
    // has adopted; the backup knows the peer's current instance. What I-7 asks there is in AnswerThatFindsTheLoadAdoptedTests.
    // Catches: the answer dropped, or the mark taken from the older instance because no completion asked.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_start_that_finds_the_restore_adopted_uses_its_answer_as_a_completion_does(bool byTheCurrentInstance)
    {
        await using var w = await World.Create(knowsTheCurrentInstance: true);
        var restored = w.Restored;
        restored.Clock.IsSynchronised = false;
        restored.Clock.JumpWall(TimeSpan.FromHours(1));
        Assert.Equal(RestorePhase.Loaded, (await restored.Site.RestoreBackup(new RestoreOptions(true, false, false), null, Cancel)).Phase);
        await restored.Site.Stop(Cancel);
        restored.Clock.IsSynchronised = true;
        var link = new Meanwhile<IncarnationsRequest>(byTheCurrentInstance ? w.ToCurrent : w.ToOlder, async answer =>
        {
            Assert.Equal(RestorePhase.Replaying, (await restored.Site.CompleteRestore(null, Cancel)).Phase);
            Assert.Equal((null, true), await MarkOf(restored));
            return answer;
        });

        await restored.Site.Start(link, Cancel);

        Assert.Equal(1, link.Met);
        var current = (await w.Current.Read(r => r.Counter(Cancel)))!;
        Assert.Equal(byTheCurrentInstance ? (current.Incarnation, false) : (null, true), await MarkOf(restored));
        var state = (await restored.Read(r => r.State(Cancel)))!;
        Assert.Equal((byTheCurrentInstance ? current.Incarnation : null, !byTheCurrentInstance), (state.PeerReportedBy, state.OlderPeerAnswered));
        Assert.Equal(byTheCurrentInstance, state.HighWaterMark.Count != 0);
    }

    // I-7: "While only such an instance answers, the restore waits as for a peer out of reach", and the backup document: "the tool
    // says that it waits for that one".
    // Catches: a restore that waits without a word of why, or that says so of a peer whose current instance has answered.
    [Fact]
    public async Task A_completion_says_that_the_restore_waits_for_the_peers_current_instance_while_only_an_older_one_answers()
    {
        await using var w = await World.Create(knowsTheCurrentInstance: true);
        var restored = w.Restored;
        await restored.Site.RestoreBackup(new RestoreOptions(true, false, false), null, Cancel);
        Assert.False((await restored.Site.CompleteRestore(null, Cancel)).WaitsForCurrentInstance);

        Assert.True((await restored.Site.CompleteRestore(w.ToOlder, Cancel)).WaitsForCurrentInstance);
        Assert.Equal((null, true), await MarkOf(restored));

        var answered = await restored.Site.CompleteRestore(w.ToCurrent, Cancel);
        Assert.Equal((RestorePhase.Replaying, false), (answered.Phase, answered.WaitsForCurrentInstance));
        await restored.PullFrom(w.Current);
        var opened = await restored.Site.CompleteRestore(w.ToCurrent, Cancel);
        Assert.Equal((ServiceMode.Open, false), (opened.Mode, opened.WaitsForCurrentInstance));
    }

    private static async Task<(IncarnationId? GivenBy, bool Pending)> MarkOf(DirectSite site)
    {
        var state = (await site.Read(r => r.State(Cancel)))!;
        return (state.MarkGivenBy, state.MarkPending);
    }

    private sealed class World : IAsyncDisposable
    {
        private readonly DirectSite _lost;

        private World(DirectSite lost, DirectSite older, DirectSite current, DirectSite restored, IncarnationId olderIncarnation, EntityRef administrator)
        {
            _lost = lost;
            Older = older;
            Current = current;
            Restored = restored;
            OlderIncarnation = olderIncarnation;
            Administrator = administrator;
        }

        /// <summary>B, whose database the current instance was restored from, and which still runs.</summary>
        public DirectSite Older { get; }

        /// <summary>The peer's current instance, open, with a project of its own that the older one lacks.</summary>
        public DirectSite Current { get; }

        /// <summary>A backup of A, not loaded yet, that lacks a project both instances of B hold.</summary>
        public DirectSite Restored { get; }

        public IncarnationId? OlderIncarnation { get; }

        public EntityRef Administrator { get; }

        public DirectLink ToOlder => new(Older.Site, DirectSite.SiteA);

        public DirectLink ToCurrent => new(Current.Site, DirectSite.SiteA);

        public static async Task<World> Create(bool knowsTheCurrentInstance = false)
        {
            var (a, b, administrator) = await DirectSite.CreatePair();
            await a.PullFrom(b);
            var before = knowsTheCurrentInstance ? null : await a.Backup();
            (await b.Site.CreateProject(administrator, "of-both", "Of both", Cancel)).AssertCommitted();
            var current = await b.Backup();
            a.Clock.Advance(TimeSpan.FromMinutes(1));
            b.Clock.Advance(TimeSpan.FromMinutes(1));
            var toA = new DirectLink(a.Site, DirectSite.SiteB);
            await current.Site.RestoreBackup(new RestoreOptions(true, false, false), toA, Cancel);
            await current.PullFrom(a);
            Assert.Equal(ServiceMode.Open, (await current.Site.CompleteRestore(toA, Cancel)).Mode);
            if (knowsTheCurrentInstance)
            {
                Assert.Equal(ExchangeOutcome.Completed, (await a.Site.OpenPull(DirectSite.SiteB, new DirectLink(current.Site, DirectSite.SiteA), Cancel)).Outcome);
            }

            (await current.Site.CreateProject(administrator, "later", "Later", Cancel)).AssertCommitted();
            return new World(a, b, current, before ?? await a.Backup(), (await b.Read(r => r.Counter(Cancel)))!.Incarnation!.Value, administrator);
        }

        public async ValueTask DisposeAsync()
        {
            await Restored.DisposeAsync();
            await Current.DisposeAsync();
            await Older.DisposeAsync();
            await _lost.DisposeAsync();
        }
    }
}
