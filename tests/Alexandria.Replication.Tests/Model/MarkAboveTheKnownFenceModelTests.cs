using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P1A_1;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// I-7 (decision 150 (1)): in the check of a restore "the fence of a stream, of whatever site, counts as no lower than the head that the report gives", so that "the fence spares a restore
// nothing up to its mark". Two completions ask B; the first answered takes the mark, and the answer to the second finds it standing. All is of a stream that the restored site wrote itself,
// under an incarnation since retired. These tests run on the model alone. A restore's completions ask over the link of its load, since a handshake would raise the fence.
public sealed class MarkAboveTheKnownFenceModelTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // A writes a project after its backup, and B receives it. The restore reaches nobody, and retires its old incarnation with a fence at what the backup holds.
    [RuleFact("I-7", "I-5", "I-6")]
    public async Task I7_what_the_peer_has_pruned_of_the_sites_old_stream_below_the_mark_stops_the_restore_though_the_known_fence_is_lower()
    {
        var link = new Asked();
        var (hosts, world) = await World(link);
        await using var w = world;
        var backup = await w.TakeBackup(w.A);
        var held = await Current(w, w.A);
        var written = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "written", "Written after the backup"))).Last();
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await w.Elapse(PastTheAge);
        await w.Cut(w.A, w.B);
        var a2 = await RestoredOutOfReach(w, backup, replaces: true);

        await AssertStoppedAtTheSecondAnswer(w, hosts, link, a2, held, written);
    }

    // The backup holds the old stream up to the mark, and lacks a project of B's own, which B still serves. The old instance goes on running, and B receives one more change of it once the mark
    // is taken, and prunes it: that is above the mark. The old instance does not pull, or it would acknowledge B's project, and the same pruning would take that.
    [RuleFact("I-7", "I-6")]
    public async Task I7_what_the_peer_has_pruned_of_the_sites_old_stream_above_the_mark_does_not_stop_the_restore()
    {
        var link = new Asked();
        var (hosts, world) = await World(link);
        await using var w = world;
        var backup = await w.TakeBackup(w.A);
        var held = await Current(w, w.A);
        var served = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "served", "B's own"))).Last();
        await w.Cut(w.A, w.B);
        var a2 = await RestoredOutOfReach(w, backup, replaces: false);
        await w.Heal(a2, w.B);
        var before = default(ReplicationState);
        link.Before = async () =>
        {
            Assert.Equal(RestoreStep.Replaying, (await hosts.HostOf(a2).CompleteRestore()).Step);
            before = await w.Replication(a2);
            var above = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "above", "Written once the mark is taken"))).Last();
            await w.Heal(w.A, w.B);
            (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
            await w.Cut(w.A, w.B);
            await w.Elapse(PastTheAge);
            var pruned = (await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned;
            AssertSetup(pruned.Contains(above) && !pruned.Contains(served), "B to prune what the old instance wrote last, and to serve its own project");
            AssertSetup(before.HighWaterMark[above.Coordinates.Stream] == held.Received && held.Received < above.Coordinates.Sequence, "the mark to be what the backup holds of the old stream");
        };

        var completed = await hosts.HostOf(a2).CompleteRestore();

        Assert.Equal(3, link.Asks); // the load's, and one of each completion.
        Assert.Equal((RestoreStep.Replaying, null), (completed.Step, completed.Refusal));
        var after = await w.Replication(a2);
        Assert.Equal((SiteMode.Maintenance, RestoreStep.Replaying, before!.HighWaterMark), (after.Mode, after.RestoreStep, after.HighWaterMark));
        Assert.Contains((await w.Pull(a2, w.B)).Delivered, d => d.Change == served);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
    }

    // A#2 is restored beside A#1, completes its replay and opens: it knows the fence of A#1, and has received that stream up to it. It is backed up and writes nothing more. A#1 has written one
    // change more; when B next pulls from it, it learns that it is retired and fences itself above that change (I-8), and B receives it. A#2 pulls it, acknowledges it at its next pull, and
    // is lost. A#3 is restored from the backup, with B out of reach. B has heard nothing of A#3, so A#2's acknowledgement counts (K-1), and B prunes the change that the mark of A#3 asks for.
    [RuleFact("I-7", "I-5", "I-8", "K-1")]
    public async Task I7_what_the_peer_has_pruned_one_above_a_fence_that_an_exchange_has_given_stops_a_restore_whose_mark_asks_for_it()
    {
        var link = new Asked();
        var (hosts, world) = await World(link);
        await using var w = world;
        var first = await w.TakeBackup(w.A);
        var held = await Current(w, w.A);
        var a2 = (await w.Restore(new RestoreBackup(first) { Rejoin = true, ReplaceInstance = false })).Instance;
        await w.Cut(w.A, w.B);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        var opened = await w.Replication(a2);
        AssertSetup(
            opened.Mode == SiteMode.Open && opened.IncarnationOf(held.Stream.Incarnation)?.Fence == held.Received && opened.CursorOf(held.Stream)?.Received == held.Received,
            "A#2 to open, to know the fence of A#1 and to have received its stream up to it");
        await w.Settle();
        var second = await w.TakeBackup(a2);

        var written = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "written", "Written by A#1 before it knew"))).Last();
        AssertSetup(written.Coordinates.Sequence.Value == held.Received.Value + 1, "A#1 to write one change above the fence that A#2 knows");
        await w.Heal(w.A, w.B);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(w.A)).ReadOnly == ReadOnlyReason.IncarnationRetired && await w.StoredChange(w.B, written) is not null, "A#1 to fence itself, and B to receive the change");
        await w.Cut(w.A, w.B);
        AssertSetup((await w.Pull(a2, w.B)).Delivered.Any(d => d.Change == written), "A#2 to receive the change");
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        await w.Elapse(PastTheAge);
        await w.Cut(a2, w.B);
        var a3 = await RestoredOutOfReach(w, second, replaces: true);

        await AssertStoppedAtTheSecondAnswer(w, hosts, link, a3, held, written);
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The restore holds the old stream up to <paramref name="held"/>, where the fence that it knows lies. Two completions ask. The first answered takes a mark at <paramref name="written"/>,
    /// which B then prunes. The answer to the second stops the restore, and moves neither the mark nor the fence.
    /// </summary>
    private static async Task AssertStoppedAtTheSecondAnswer(
        SpecWorld w, JudgingInPartsModelTests.WatchedHosts hosts, Asked link, SiteRef restored, (OriginStream Stream, Sequence Received) held, ChangeRef written)
    {
        await w.Heal(restored, w.B);
        var asks = link.Asks;
        var before = default(ReplicationState);
        link.Before = async () =>
        {
            Assert.Equal(RestoreStep.Replaying, (await hosts.HostOf(restored).CompleteRestore()).Step);
            before = await w.Replication(restored);
            AssertSetup(before.HighWaterMark[held.Stream] == written.Coordinates.Sequence, "the mark to ask for the change");
            AssertSetup(
                before.IncarnationOf(held.Stream.Incarnation)?.Fence == held.Received && before.CursorOf(held.Stream)?.Received == held.Received && held.Received < written.Coordinates.Sequence,
                "the fence that the restore knows to lie below the mark, at what it has received");
            AssertSetup(before.HighWaterMark.All(m => m.Key == held.Stream || m.Value.Value == 0 || before.CursorOf(m.Key)?.Received >= m.Value), "the restore to lack nothing else");
            AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Contains(written), "B to prune the change");
        };

        var completed = await hosts.HostOf(restored).CompleteRestore();

        Assert.Equal(asks + 2, link.Asks);
        Assert.Equal((RestoreStep.PrunedHistory, null), (completed.Step, completed.Refusal));
        var after = await w.Replication(restored);
        Assert.Equal((SiteMode.Maintenance, RestoreStep.PrunedHistory, before!.HighWaterMark), (after.Mode, after.RestoreStep, after.HighWaterMark));
        Assert.Equal(before.Incarnations, after.Incarnations);
        (await w.Report(restored)).AssertAlertActive(AlertKind.PrunedHistory);
    }

    /// <summary>What every restore of the world asks over the link of its load, and what goes on beside before the next request is answered.</summary>
    private sealed class Asked
    {
        public Func<Task>? Before { get; set; }

        public int Asks { get; private set; }

        public IPeerChannel On(IPeerChannel link) => new Channel(this, link);

        private sealed class Channel(Asked asked, IPeerChannel link) : IPeerChannel
        {
            public SiteRef Peer => link.Peer;

            public async Task<ExchangeMessage?> Send(ExchangeMessage request)
            {
                asked.Asks++;
                var before = asked.Before;
                asked.Before = null;
                await (before?.Invoke() ?? Task.CompletedTask);
                return await link.Send(request);
            }
        }
    }

    private static async Task<(JudgingInPartsModelTests.WatchedHosts Hosts, SpecWorld World)> World(Asked link)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts { OnTheLinkOfALoad = link.On };
        var w = SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
        await w.Settle();
        return (hosts, w);
    }

    /// <summary>The stream that the instance writes under, and how far it has written it.</summary>
    private static async Task<(OriginStream Stream, Sequence Received)> Current(SpecWorld w, SiteRef instance)
    {
        var state = await w.Replication(instance);
        var stream = new OriginStream(state.Site, state.CurrentIncarnation);
        return (stream, (await w.Log(instance)).Changes.Select(c => c.Envelope.Coordinates).Where(c => c.Stream == stream).Max(c => c.Sequence));
    }

    private static async Task<SiteRef> RestoredOutOfReach(SpecWorld w, BackupRef backup, bool replaces)
    {
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = replaces });
        AssertSetup(restored is { Refusal: null, Incarnation: not null } && (await w.Replication(restored.Instance)).HighWaterMark.Count == 0, $"the restore to adopt, its mark pending ({restored.Step})");
        return restored.Instance;
    }
}
