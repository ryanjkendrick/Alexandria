using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// I-7 (decisions 149 and 150): what the answer to a completion's call that finds a restore's mark standing is checked for. "The
// fence of a stream, of whatever site, counts as no lower than the head that the report gives", and "what the peer has pruned above
// the mark stops nothing". Two attempts at one restore of A run beside each other; the first to be answered takes the mark, and B,
// or the old instance of A that still runs, does something before the second is answered.
public sealed class PrunedAtAStandingMarkTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // ---- The restored site's own old stream (decision 150) ---------------------------------------------

    // The change was written after the backup, so the mark lies above the fence that the adoption gave the old incarnation. "The
    // answer to a completion's call moves no fence of the site's own incarnations."
    // Catches: the stored fence asked, which says that nothing above it is needed, so that the restore goes on until a handshake.
    [Fact]
    public async Task What_the_peer_has_pruned_of_the_sites_old_stream_above_its_fence_and_below_the_mark_stops_the_restore()
    {
        await using var w = await World.Create();
        await using var restored = await w.A.Backup();
        var written = await w.Write(w.A, "after-the-backup");
        await w.B.PullFrom(w.A);
        await w.AcknowledgedAndOld(w.A);
        await RestoreWithNobodyInReach(restored);
        var fence = await FenceOf(restored, written.Stream);
        AssertSetup(fence < written.Sequence, "the restore to have retired its old incarnation below the change");

        var progress = await SecondAnswer(restored, w.ToB, async () =>
        {
            Assert.Equal(written.Sequence, (await StateOf(restored)).HighWaterMark[written.Stream]);
            await AssertLacksOnly(restored, w.B, written.Stream);
            await w.Prune(w.B, written);
        });

        Assert.True(progress.PrunedHistory);
        await AssertStopped(restored);
        Assert.Equal(fence, await FenceOf(restored, written.Stream));
    }

    // The backup holds the old stream up to the mark, and lacks a change of B's own that B still serves, without which the first
    // completion would open it. The old instance does not pull: it would acknowledge that change too, and B prune it with the other.
    // Catches: the mark not asked, so that what the peer has pruned anywhere above what the restore holds stops it.
    [Fact]
    public async Task What_the_peer_has_pruned_of_the_sites_old_stream_above_the_mark_does_not_stop_the_restore()
    {
        await using var w = await World.Create();
        await using var restored = await w.A.Backup();
        var served = await w.Write(w.B, "still-served");
        await RestoreWithNobodyInReach(restored);
        var old = (await w.A.Read(r => r.Counter(Cancel)))!;
        Sequence? marked = null;

        var progress = await SecondAnswer(restored, w.ToB, async () =>
        {
            marked = (await StateOf(restored)).HighWaterMark[old.Stream!.Value];
            Assert.Equal((old.Head, await HeldOf(restored, old.Stream.Value)), (marked, marked));
            var above = await w.Write(w.A, "above-the-mark");
            await w.B.PullFrom(w.A);
            w.Elapse(PastTheAge);
            await w.B.PullFrom(w.A);
            var pruned = await w.Prune(w.B, above);
            AssertSetup(!pruned.Contains(served), "B to serve its own change still");
        });

        Assert.Equal((RestorePhase.Replaying, false, null), (progress.Phase, progress.PrunedHistory, progress.Refusal));
        var state = await StateOf(restored);
        Assert.Equal((false, marked), (state.PrunedHistory, state.HighWaterMark[old.Stream!.Value]));
    }

    // A site restored twice. The first restore completed a handshake, so the backup made of it knows a fence of the first instance
    // and holds its stream up to there; that instance wrote one more change before it learned that it was retired (I-8). The first
    // restore acknowledged that change after the backup and is lost, and B has heard nothing of the second (K-1).
    // Catches: a fence that an exchange has settled taken for one that spares the restore, where one the adoption gave is not.
    [Fact]
    public async Task What_the_peer_has_pruned_one_above_a_fence_learned_in_an_exchange_stops_a_site_restored_a_second_time()
    {
        await using var w = await World.Create();
        await using var a2 = await w.A.Backup();
        w.Elapse(TimeSpan.FromMinutes(1));
        await a2.Site.RestoreBackup(new RestoreOptions(true, false, false), w.ToB, Cancel);
        await a2.PullFrom(w.B);
        AssertSetup((await a2.Site.CompleteRestore(w.ToB, Cancel)).Mode == ServiceMode.Open, "the first restore to open");
        var a1 = (await w.A.Read(r => r.Counter(Cancel)))!;
        var fence = await FenceOf(a2, a1.Stream!.Value);
        Assert.Equal((a1.Head, a1.Head), (fence, await HeldOf(a2, a1.Stream.Value)));
        await using var a3 = await a2.Backup();

        var written = await w.Write(w.A, "one-above-the-fence");
        Assert.Equal((a1.Stream.Value, a1.Head.Value + 1), (written.Stream, written.Sequence.Value));
        await w.B.PullFrom(w.A);
        AssertSetup((await w.A.Site.ObserveReplication(Cancel)).ReadOnly == ReadOnlyCause.IncarnationRetired, "the first instance to have fenced itself");
        Assert.Equal(written.Sequence, await FenceOf(w.A, written.Stream));
        await a2.PullFrom(w.B);
        Assert.Equal(written.Sequence, await HeldOf(a2, written.Stream));
        await w.AcknowledgedAndOld(a2);
        await RestoreWithNobodyInReach(a3);
        Assert.Equal(fence, await FenceOf(a3, written.Stream));

        var progress = await SecondAnswer(a3, w.ToB, async () =>
        {
            Assert.Equal(written.Sequence, (await StateOf(a3)).HighWaterMark[written.Stream]);
            await AssertLacksOnly(a3, w.B, written.Stream);
            await w.Prune(w.B, written);
        });

        Assert.True(progress.PrunedHistory);
        await AssertStopped(a3);
        Assert.Equal(fence, await FenceOf(a3, written.Stream));
    }

    // ---- The peer's own stream -------------------------------------------------------------------------

    // B serves the later of the two changes that the restore lacks, and no longer the earlier one.
    // Catches: no check where a mark stands; and one that is content where the peer still serves the change at the mark.
    [Fact]
    public async Task What_the_peer_has_pruned_of_its_own_stream_below_the_mark_stops_the_restore_though_it_serves_the_change_at_the_mark()
    {
        await using var w = await World.Create();
        await using var restored = await w.A.Backup();
        var written = await w.Write(w.B, "below-the-mark");
        await w.A.PullFrom(w.B);
        await w.AcknowledgedAndOld(w.A);
        var served = await w.Write(w.B, "at-the-mark");
        await RestoreWithNobodyInReach(restored);

        var progress = await SecondAnswer(restored, w.ToB, async () =>
        {
            Assert.Equal(served.Sequence, (await StateOf(restored)).HighWaterMark[served.Stream]);
            var pruned = await w.Prune(w.B, written);
            AssertSetup(!pruned.Contains(served), "B to serve the change at the mark still");
        });

        Assert.True(progress.PrunedHistory);
        await AssertStopped(restored);
    }

    // The answer was given before B pruned, and is late. It shows nothing that is pruned; the handshake after it does.
    // Catches: a restore stopped because a second answer finds it short of its mark, whatever the answer says.
    [Fact]
    public async Task A_second_answer_given_before_the_peer_pruned_does_not_stop_the_restore_and_the_next_handshake_does()
    {
        await using var w = await World.Create();
        await using var restored = await w.A.Backup();
        var written = await w.Write(w.B, "below-the-mark");
        await w.A.PullFrom(w.B);
        await w.AcknowledgedAndOld(w.A);
        await RestoreWithNobodyInReach(restored);
        var link = new Meanwhile<IncarnationsRequest>(w.ToB, async answer =>
        {
            await TakeTheMark(restored, w.ToB);
            await w.Prune(w.B, written);
            return answer;
        });

        var progress = await restored.Site.CompleteRestore(link, Cancel);

        Assert.Equal((1, RestorePhase.Replaying, false, null), (link.Met, progress.Phase, progress.PrunedHistory, progress.Refusal));
        Assert.False((await StateOf(restored)).PrunedHistory);
        Assert.Equal(ExchangeOutcome.Completed, (await restored.Site.OpenPull(DirectSite.SiteB, w.ToB, Cancel)).Outcome);
        await AssertStopped(restored);
    }

    // The restore holds all that its mark asks, which a start of the service took beside the completion and did not open it on. The
    // old instance has acknowledged what B wrote since, and B has pruned it.
    // Catches: the mark not asked; the restore would be seeded for what an open site only raises an alert of.
    [Fact]
    public async Task What_the_peer_has_pruned_of_its_own_stream_above_a_mark_that_is_reached_does_not_keep_the_restore_from_opening()
    {
        await using var w = await World.Create();
        await using var restored = await w.A.Backup();
        w.Elapse(TimeSpan.FromHours(1));
        restored.Clock.IsSynchronised = false;
        AssertSetup((await restored.Site.RestoreBackup(new RestoreOptions(true, false, false), null, Cancel)).Phase == RestorePhase.Loaded, "the adoption to be refused for the clock");
        restored.Clock.IsSynchronised = true;
        var asked = 0;
        var link = new Beforehand<IncarnationsRequest>(w.ToB, async () =>
        {
            asked++;
            await restored.Site.Stop(Cancel);
            await restored.Site.Start(w.ToB, Cancel);
            var state = await StateOf(restored);
            Assert.Equal((RestorePhase.Adopted, false), (state.RestorePhase, state.MarkPending));
            var above = await w.Write(w.B, "above-the-mark");
            Assert.True(state.HighWaterMark[above.Stream] < above.Sequence);
            Assert.Equal(state.HighWaterMark[above.Stream], await HeldOf(restored, above.Stream));
            await w.A.PullFrom(w.B);
            await w.AcknowledgedAndOld(w.A);
            await w.Prune(w.B, above);
        });

        var progress = await restored.Site.CompleteRestore(link, Cancel);

        Assert.Equal((1, ServiceMode.Open, false), (asked, progress.Mode, progress.PrunedHistory));
        Assert.False((await StateOf(restored)).PrunedHistory);
    }

    // Another completion, which reached nobody, has opened the restore degraded on the operator's acknowledgement, and B has pruned
    // what it lacks. An open instance raises an alert of what it needs, and is not put back.
    // Catches: the check made at an instance that is open, whose mark was never taken and so would ask for every stream.
    [Fact]
    public async Task An_answer_that_finds_the_restore_open_does_not_stop_it_for_what_the_peer_has_pruned()
    {
        await using var w = await World.Create();
        await using var restored = await w.A.Backup();
        var written = await w.Write(w.B, "lacking");
        await w.A.PullFrom(w.B);
        await w.AcknowledgedAndOld(w.A);
        await RestoreWithNobodyInReach(restored, acknowledged: true);
        var asked = 0;
        var link = new Beforehand<IncarnationsRequest>(w.ToB, async () =>
        {
            asked++;
            Assert.Equal(ServiceMode.OpenDegraded, (await restored.Site.CompleteRestore(null, Cancel)).Mode);
            await w.Prune(w.B, written);
        });

        var progress = await restored.Site.CompleteRestore(link, Cancel);

        Assert.Equal((1, ServiceMode.OpenDegraded, false), (asked, progress.Mode, progress.PrunedHistory));
        var state = await StateOf(restored);
        Assert.Equal((ServiceMode.OpenDegraded, RestorePhase.Open, false), (state.Mode, state.RestorePhase, state.PrunedHistory));
    }

    // "Nor, at a restore, what an older instance has pruned of any stream: the peer's current incarnation may serve it" (decisions
    // 146 and 148). B's current instance gives the mark, and holds the change that the older one has pruned.
    // Catches: the check made on the word of an instance that the site knows to be an older one of its peer.
    [Fact]
    public async Task What_a_known_older_instance_of_the_peer_has_pruned_below_the_mark_does_not_stop_the_restore()
    {
        await using var w = await World.Create();
        await using var restored = await w.A.Backup();
        var written = await w.Write(w.B, "of-both");
        await w.A.PullFrom(w.B);
        await w.AcknowledgedAndOld(w.A);
        await using var current = await w.B.Backup();
        var toA = new DirectLink(w.A.Site, DirectSite.SiteB);
        await current.Site.RestoreBackup(new RestoreOptions(true, false, false), toA, Cancel);
        await current.PullFrom(w.A);
        AssertSetup((await current.Site.CompleteRestore(toA, Cancel)).Mode == ServiceMode.Open, "the peer's current instance to open");
        var toCurrent = new DirectLink(current.Site, DirectSite.SiteA);
        await RestoreWithNobodyInReach(restored);
        var asked = 0;
        var link = new Beforehand<IncarnationsRequest>(w.ToB, async () =>
        {
            asked++;
            await TakeTheMark(restored, toCurrent);
            Assert.Equal(written.Sequence, (await StateOf(restored)).HighWaterMark[written.Stream]);
            await w.Prune(w.B, written);
        });

        var progress = await restored.Site.CompleteRestore(link, Cancel);

        Assert.Equal((1, RestorePhase.Replaying, false, null), (asked, progress.Phase, progress.PrunedHistory, progress.Refusal));
        Assert.False((await StateOf(restored)).PrunedHistory);
        await restored.PullFrom(current);
        Assert.Equal(ServiceMode.Open, (await restored.Site.CompleteRestore(toCurrent, Cancel)).Mode);
        Assert.Equal(written.Sequence, await HeldOf(restored, written.Stream));
    }

    // ---- The setup -------------------------------------------------------------------------------------

    /// <summary>The restore adopts with its peer out of reach, so that its mark is pending and it retires what the backup wrote under.</summary>
    private static async Task RestoreWithNobodyInReach(DirectSite backup, bool acknowledged = false)
    {
        await backup.Site.RestoreBackup(new RestoreOptions(true, acknowledged, false), null, Cancel);
        var state = await StateOf(backup);
        AssertSetup((state.RestorePhase, state.MarkPending) == (RestorePhase.Adopted, true), $"the restore to adopt, its mark pending ({state.RestorePhase}, {state.MarkPending})");
    }

    private static async Task TakeTheMark(DirectSite restored, IPeerLink peer)
    {
        Assert.Equal(RestorePhase.Replaying, (await restored.Site.CompleteRestore(peer, Cancel)).Phase);
        var state = await StateOf(restored);
        Assert.Equal((false, false), (state.MarkPending, state.PrunedHistory));
        Assert.NotNull(state.MarkGivenBy);
    }

    /// <summary>Two completions ask; before the first's call is answered the second has taken the mark, and what is given has happened.</summary>
    private static async Task<RestoreProgress> SecondAnswer(DirectSite restored, IPeerLink peer, Func<Task> meanwhile)
    {
        var asked = 0;
        var link = new Beforehand<IncarnationsRequest>(peer, async () =>
        {
            asked++;
            await TakeTheMark(restored, peer);
            await meanwhile();
        });
        var progress = await restored.Site.CompleteRestore(link, Cancel);
        Assert.Equal(1, asked);
        return progress;
    }

    /// <summary>The peer holds nothing beyond the restore but of <paramref name="stream"/>, so that nothing else can stop it.</summary>
    private static async Task AssertLacksOnly(DirectSite restored, DirectSite peer, OriginStream stream)
    {
        var writes = (await peer.Read(r => r.Counter(Cancel)))!;
        var heads = (await peer.Read(r => r.Cursors(Cancel))).ToDictionary(c => c.Stream, c => c.ReceivedSequence);
        heads[writes.Stream!.Value] = writes.Head;
        var own = (await restored.Read(r => r.Counter(Cancel)))!.Stream;
        var held = (await restored.Read(r => r.Cursors(Cancel))).ToDictionary(c => c.Stream, c => c.ReceivedSequence);
        Assert.Equal([stream], heads.Where(h => h.Key != own && h.Value > held.GetValueOrDefault(h.Key, Sequence.Zero)).Select(h => h.Key));
    }

    private static async Task AssertStopped(DirectSite restored)
    {
        var state = await StateOf(restored);
        Assert.Equal((ServiceMode.Maintenance, true, DirectSite.SiteB), (state.Mode, state.PrunedHistory, state.PrunedHistoryPeer));
        Assert.True((await restored.Site.CompleteRestore(null, Cancel)).PrunedHistory);
    }

    private static async Task<SiteStateRow> StateOf(DirectSite site) => (await site.Read(r => r.State(Cancel)))!;

    private static async Task<Sequence> HeldOf(DirectSite site, OriginStream stream) =>
        (await site.Read(r => r.Cursor(stream, Cancel)))?.ReceivedSequence ?? Sequence.Zero;

    /// <summary>The fence the site's rows hold for an incarnation of A.</summary>
    private static async Task<Sequence> FenceOf(DirectSite site, OriginStream stream) =>
        (await site.Read(r => r.Sites(Cancel))).Single(s => s.Id == stream.Site).RetiredIncarnations[stream.Incarnation];

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");

    /// <summary>A, the instance that runs on while its backups are restored, and B, its peer, each with all that the other holds.</summary>
    private sealed class World : IAsyncDisposable
    {
        private readonly EntityRef _administrator;

        private World(DirectSite a, DirectSite b, EntityRef administrator) => (A, B, _administrator) = (a, b, administrator);

        public DirectSite A { get; }

        public DirectSite B { get; }

        public DirectLink ToB => new(B.Site, DirectSite.SiteA);

        public static async Task<World> Create()
        {
            var (a, b, administrator) = await DirectSite.CreatePair();
            await a.PullFrom(b);
            await b.PullFrom(a);
            await a.PullFrom(b);
            return new World(a, b, administrator);
        }

        public async Task<Coordinates> Write(DirectSite site, string slug)
        {
            var written = await site.Site.CreateProject(_administrator, slug, slug, Cancel);
            written.AssertCommitted();
            return written.Changes[^1].Coordinates;
        }

        public void Elapse(TimeSpan time)
        {
            A.Clock.Advance(time);
            B.Clock.Advance(time);
        }

        /// <summary>What <paramref name="ofA"/> holds has passed the minimum age, and that instance tells B that it holds it.</summary>
        public async Task AcknowledgedAndOld(DirectSite ofA)
        {
            Elapse(PastTheAge);
            Assert.Equal(ExchangeOutcome.Completed, (await ofA.PullFrom(B)).Outcome);
        }

        public async Task<IReadOnlyList<Coordinates>> Prune(DirectSite site, Coordinates expected)
        {
            var pruned = (await site.Site.PruneChangeLog(Cancel)).Pruned.Select(c => c.Coordinates).ToList();
            Assert.Contains(expected, pruned);
            return pruned;
        }

        public async ValueTask DisposeAsync()
        {
            await B.DisposeAsync();
            await A.DisposeAsync();
        }
    }
}
