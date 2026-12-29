using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_0;

// Rules I-7 and I-10 as decision 104 completes them. (1) A responder that holds another change than a
// request names, of a stream of its own site, and concludes nothing of it because it does not know the
// puller as the peer's current incarnation, serves nothing of the stream and says that it holds another
// change there. A restore told so by the peer's current incarnation, of a stream of the peer's own site,
// lets its mark of that stream fall to what it has received itself, and opens; a mark that is pending
// has nothing to fall (I-6), so the restore has to have its mark first. The peer is then found to
// have gone back once it holds the restored site's row. (2) A report of how far a side has received
// gives every stream it holds changes of, whether or not it knows the stream's incarnation. An instance
// that an older instance of its peer shows, on either side of an exchange, to have received more of a
// retired stream of the instance's own site than the fence the instance holds once that exchange is
// merged, admits nothing above the fence (I-2) and raises the alert of a parted stream, naming the peer,
// the stream and the first sequence above the fence, once the peer's current incarnation has reported
// since the load.
// Cases: C-143 and C-144. The tests write projects and pages; a key names what it stands for.
public sealed class ConcludesNothingTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // ---- C-143 -----------------------------------------------------------------------------------

    // The history (see SeededThenPeerPutBackAndBothRestored): B is seeded from A, which has never received
    // anything of B; A is put back to before what the seed holds of its stream and writes others at the
    // same sequences; B#3 is restored from a backup of the seed and stopped before its replay, its mark of
    // A's first stream at A's head; A#2 is restored from a backup of A and opens degraded, holding no row
    // of site B. B#3's replay asks A#2 for A's first stream from the change the seed holds: A#2 holds
    // another there and does not know B#3, so it says so and serves nothing of the stream. That exchange
    // also tells B#3 that A#1, which gave its mark, is an older instance: the mark is pending again, and
    // nothing falls (I-6, decision 146). The next completion takes the mark from A#2, whose head of the
    // stream B#3 has not received, so B#3 goes on replaying; the next pull is told the same as the first,
    // B#3's mark of that stream falls to what B#3 has received, and B#3 opens.
    // Decision 146 changed this history. Where the case has it that A#2 is asked, the mark falls and the
    // restore opens, with one exchange, the tests follow the rule: the completion that takes the mark, and
    // the exchange in which it falls, come after that one.
    // A#2's first pull from B#3 brings B's row;
    // at the next exchange, whichever side asks, B#3 shows A#2 another change of a stream of A's own site,
    // and A#2 has gone back: it stops and raises the alert that names B.
    [CaseTheory("C-143", "I-7", "I-10", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C143_a_restore_told_by_the_peers_current_incarnation_that_it_holds_another_change_of_its_own_stream_opens_and_the_peer_is_found_gone_back(bool peerAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await SeededThenPeerPutBackAndBothRestored(w);

        await PullAssertNothingOfStreamA(w, h);
        Assert.Empty((await w.Replication(h.RestoredB)).HighWaterMark);

        await CompleteAssertMarkTakenFromTheCurrentInstance(w, h);

        await PullAssertNothingOfStreamA(w, h);
        Assert.Equal(h.Seeded, (await w.Replication(h.RestoredB)).HighWaterMark[h.StreamA]);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(h.RestoredB))).Step);
        await AssertNotGoneBack(w, h.RestoredB);

        (await w.Pull(h.RestoredA, h.RestoredB)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(h.RestoredA)).Incarnations.Any(i => i.Site == h.SiteB && i.IsCurrent), "A#2 to know B's current incarnation once B's row has arrived");
        if (peerAsks)
        {
            (await w.Pull(h.RestoredA, h.RestoredB)).AssertExchange(ExchangeResult.GoneBack);
        }
        else
        {
            (await w.Pull(h.RestoredB, h.RestoredA)).AssertExchange(ExchangeResult.Unreachable);
        }

        var atA = await w.Replication(h.RestoredA);
        Assert.Equal(SiteMode.GoneBack, atA.Mode);
        Assert.Equal(ReadOnlyReason.GoneBack, atA.ReadOnly);
        Assert.Contains((await w.Report(h.RestoredA)).AssertAlertActive(AlertKind.GoneBack), a => a.Origin == h.SiteB);
        await AssertNotGoneBack(w, h.RestoredB);
        Assert.Equal(SiteMode.Open, (await w.Replication(h.RestoredB)).Mode);
        await w.ActAssertCommitted(new CreateProject(h.RestoredB, w.Admin, "afterb", "After B"));
    }

    // Before the ruling the restore replayed for good: completed again, it does not wait on a mark that
    // no exchange can bring, and its replay takes nothing of A's other history. It is completed before
    // any exchange too, on A#1's mark, which stands until A#2 is heard of. However often B#3 pulls before
    // the completion that takes the mark from A#2, it needs that one, one pull and one more completion.
    [CaseFact("C-143", "I-7", "I-10", Phase = "1A")]
    public async Task C143_the_restore_takes_nothing_of_the_peers_other_history_and_does_not_replay_for_good()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await SeededThenPeerPutBackAndBothRestored(w);

        Assert.NotEqual(RestoreStep.Open, (await w.Act(new CompleteRestore(h.RestoredB))).Step);
        await PullAssertNothingOfStreamA(w, h);
        await PullAssertNothingOfStreamA(w, h);
        await CompleteAssertMarkTakenFromTheCurrentInstance(w, h);
        await PullAssertNothingOfStreamA(w, h);

        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(h.RestoredB))).Step);
        var projects = (await w.Registers(h.RestoredB)).Projects;
        Assert.True(projects.ContainsKey(h.SeededProject.Id), "B#3 holds what the seed held of A's stream.");
        Assert.All(h.Other, p => Assert.False(projects.ContainsKey(p.Id), "I-10: nothing of A's other history reaches B#3."));
        (await w.Report(h.RestoredB)).AssertNoActiveAlert(AlertKind.GoneBack);
    }

    /// <summary>B#3 pulls from A#2, which serves nothing of A's first stream: B#3 has received no more of it than the seed held.</summary>
    private static async Task PullAssertNothingOfStreamA(SpecWorld w, SeededHistory h)
    {
        var replay = (await w.Pull(h.RestoredB, h.RestoredA)).AssertExchange(ExchangeResult.Completed);
        Assert.DoesNotContain(replay.Delivered, d => d.Change.Coordinates.Stream == h.StreamA);
        Assert.Equal(h.Seeded, (await w.Replication(h.RestoredB)).CursorOf(h.StreamA)?.Received);
    }

    /// <summary>I-6: the completion that finds the mark pending asks A#2, whose head is then the mark of A's first stream, and the restore goes on replaying.</summary>
    private static async Task CompleteAssertMarkTakenFromTheCurrentInstance(SpecWorld w, SeededHistory h)
    {
        var completed = await w.Act(new CompleteRestore(h.RestoredB));

        Assert.Equal((RestoreStep.Replaying, null), (completed.Step, completed.Refusal));
        Assert.Equal(h.Head, (await w.Replication(h.RestoredB)).HighWaterMark[h.StreamA]);
    }

    // ---- C-144 -----------------------------------------------------------------------------------

    // The history (see OnlyAnOlderInstanceReceivedWhatWasWrittenAfterABackup): A#1, an older instance of A
    // that holds no row of site B, alone received two changes B#2 wrote after a backup; B#3 is restored
    // from that backup and opens degraded; A#2 is A's current instance. An exchange of B#3 with A#1 before
    // A#2 has reported raises nothing. A#2 reports; at the next exchange with A#1, whichever side asks,
    // B#3 raises the alert of a parted stream, which names A, B#2's stream and the first sequence above
    // the fence B#3 holds, which is where the backup held the stream. B#3 takes none of the two changes,
    // and the alert stands after more exchanges and a restart.
    [CaseTheory("C-144", "I-10", "I-5", "I-2", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C144_what_only_an_older_instance_of_the_peer_received_of_a_stream_of_the_site_is_reported_once_the_peers_current_incarnation_has_reported(bool restoredAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await OnlyAnOlderInstanceReceivedWhatWasWrittenAfterABackup(w);
        var aboveTheFence = new Sequence(h.Received.Value + 1); // B#3's fence of B#2's stream is what the backup held.

        await w.Heal(h.OlderA, h.RestoredB);
        await ExchangeWithOlder(w, h, restoredAsks);
        (await w.Report(h.RestoredB)).AssertNoActiveAlert(AlertKind.StreamParted);

        await w.Heal(h.CurrentA, h.RestoredB);
        (await w.Pull(h.RestoredB, h.CurrentA)).AssertExchange(ExchangeResult.Completed);
        await ExchangeWithOlder(w, h, restoredAsks);

        await AssertParted(w, h, aboveTheFence);
        await AssertTookNone(w, h);

        await ExchangeWithOlder(w, h, !restoredAsks);
        await w.StopInstance(h.RestoredB);
        await w.StartInstance(h.RestoredB);
        await AssertParted(w, h, aboveTheFence);
        await AssertTookNone(w, h);
    }

    // The fence, I-2: B#3 and A#2 hold B#2's stream retired with the fence of what the backup held, so
    // that B#3 admits nothing of what A#1 holds above it, whoever serves it. A#2 holds none of it either.
    [CaseFact("C-144", "I-10", "I-2", Phase = "1A")]
    public async Task C144_the_restored_site_and_the_peers_current_incarnation_hold_the_stream_retired_with_the_fence_of_the_backup()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await OnlyAnOlderInstanceReceivedWhatWasWrittenAfterABackup(w);
        await w.Heal(h.CurrentA, h.RestoredB);
        await w.Heal(h.OlderA, h.RestoredB);
        (await w.Pull(h.RestoredB, h.CurrentA)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(h.CurrentA, h.RestoredB)).AssertExchange(ExchangeResult.Completed);
        await ExchangeWithOlder(w, h, restoredAsks: true);
        await ExchangeWithOlder(w, h, restoredAsks: false);

        foreach (var instance in new[] { h.RestoredB, h.CurrentA })
        {
            var known = Assert.IsType<KnownIncarnation>((await w.Replication(instance)).IncarnationOf(h.StreamB2.Incarnation));
            Assert.False(known.IsCurrent);
            Assert.Equal(h.Received, known.Fence);
            Assert.False((await w.Registers(instance)).Pages.ContainsKey(h.Surplus.Id), $"I-2: {instance} admits nothing of B#2's stream above the fence.");
        }

        await AssertParted(w, h, new Sequence(h.Received.Value + 1));
    }

    // ---- Setups and assertions -------------------------------------------------------------------

    /// <summary>What <see cref="SeededThenPeerPutBackAndBothRestored"/> leaves.</summary>
    internal sealed record SeededHistory(
        SiteRef RestoredA, SiteRef RestoredB, SiteId SiteA, SiteId SiteB, OriginStream StreamA, Sequence Seeded, Sequence Head, EntityRef SeededProject, IReadOnlyList<EntityRef> Other);

    /// <summary>
    /// C-143's history. A has never received anything of B. A is backed up, and writes a project with a page; B is seeded from A, so that the seed's cursor of A's
    /// stream is at A's head, with the identifier of the change there. A is put back to the backup (no restore) and writes other changes under the same incarnation,
    /// from the same sequences past the seeded head. No exchange happens meanwhile. B#3 is restored, rejoining, from a backup of the seed, and stops before its replay:
    /// A answers its incarnation call, and its mark of A's stream is A's head. A#2 is restored, rejoining, from a backup of A; B#3 is in maintenance and out of reach,
    /// so A#2 opens degraded on the acknowledgement. A#2 holds no row of site B.
    /// </summary>
    internal static async Task<SeededHistory> SeededThenPeerPutBackAndBothRestored(SpecWorld w, bool stopBeforeReplay = true)
    {
        var siteA = (await w.Replication(w.A)).Site;
        var siteB = (await w.Replication(w.B)).Site;
        var streamA = await w.CurrentStream(w.A);
        var before = await w.TakeBackup(w.A);
        var seededProject = await w.CreateProjectWithPageAssertCommitted(w.A, "seeded");
        var seeded = await w.SeedFrom(w.A, w.B);
        AssertSetup(seeded.Step == RestoreStep.Open, "the seed of B to open");
        var b2 = seeded.Instance;
        var seededAt = (await w.Replication(b2)).CursorOf(streamA)?.Received ?? Sequence.Zero;
        AssertSetup(seededAt > Sequence.Zero, "the seed to hold A's stream");

        await w.PutBack(before);
        var other = new List<EntityRef>();
        var first = await w.CreateProjectWithPageAssertCommitted(w.A, "other");
        other.Add(first.Project);
        var last = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "more", "More"));
        other.Add(last.Value);
        var head = last.Last().Coordinates.Sequence;
        AssertSetup(head > seededAt, "A to have written past what the seed holds of its stream");

        var restoredB = await w.Restore(new RestoreBackup(await w.TakeBackup(b2)) { Rejoin = true, StopBeforeReplay = stopBeforeReplay });
        AssertSetup(restoredB.Step is RestoreStep.Adopted or RestoreStep.Replaying, "B#3 to be left replaying");
        var b3 = restoredB.Instance;
        AssertSetup((await w.Replication(b3)).HighWaterMark.TryGetValue(streamA, out var mark) && mark == head, "B#3's mark of A's stream to be A's head");

        var restoredA = await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restoredA.Step == RestoreStep.OpenDegraded, "A#2 to open degraded, B#3 being out of reach");
        var a2 = restoredA.Instance;
        AssertSetup(!(await w.Replication(a2)).Incarnations.Any(i => i.Site == siteB), "A#2 to know no incarnation of B");
        return new SeededHistory(a2, b3, siteA, siteB, streamA, seededAt, head, seededProject.Project, other);
    }

    /// <summary>What <see cref="OnlyAnOlderInstanceReceivedWhatWasWrittenAfterABackup"/> leaves.</summary>
    internal sealed record OlderSurplusHistory(SiteRef OlderA, SiteRef CurrentA, SiteRef RestoredB, SiteId SiteA, OriginStream StreamB2, Sequence Received, Sequence OlderHolds, EntityRef Surplus);

    /// <summary>
    /// C-144's history. A has never received anything of B when it writes a project p and is backed up; A#2 is restored, rejoining, from that backup, opens, and receives
    /// B's stream, its row of site B with it. 91 days pass and B prunes its stream, the creation of its row included. A's database is put back to the backup, so that
    /// A#1 runs again beside A#2; it pulls from B, learns that it is retired and fences itself, and can never learn B's incarnations, holding no row of site B (I-5).
    /// B#2 is restored, rejoining, from a backup of B while A#1 is cut off, and opens. The link of B#2 to A#2 goes down and the one to A#1 comes up; B#2 is backed up;
    /// B#2 writes a page in p, and only A#1 pulls it. The links of B#2 to A go down, and B#3 is restored, rejoining, from the backup of B#2, and opens degraded on the
    /// acknowledgement. B#3 holds B#2's stream retired with the fence of what that backup held.
    /// <paramref name="anotherWritten"/> (C-164): once A#1 has pulled the page, B#2 is put back to its backup and writes another page, at the same sequences; it is backed
    /// up then, and B#3 is restored from that backup. B#3 then holds another change than A#1 at the sequence A#1 has received to, and nothing of A#1's is above the fence.
    /// </summary>
    internal static async Task<OlderSurplusHistory> OnlyAnOlderInstanceReceivedWhatWasWrittenAfterABackup(SpecWorld w, bool anotherWritten = false)
    {
        var siteA = (await w.Replication(w.A)).Site;
        var siteB = (await w.Replication(w.B)).Site;
        var streamB = await w.CurrentStream(w.B);
        var p = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "P"))).Value;
        var b1 = await w.TakeBackup(w.A);

        var restoredA = await w.Restore(new RestoreBackup(b1) { Rejoin = true });
        var a2 = restoredA.Instance;
        if (restoredA.Step != RestoreStep.Open)
        {
            await w.CompleteAssertOpen(a2, w.B);
        }

        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed); // K-1: A#2's request reports what it has applied.
        AssertSetup((await w.Replication(a2)).Incarnations.Any(i => i.Site == siteB), "A#2 to hold B's row");
        await w.Elapse(PastTheAge);
        var pruned = (await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned;
        AssertSetup(pruned.Any(c => c.Coordinates.Stream == streamB && c.Coordinates.Sequence == new Sequence(1)), "B to prune the start of its stream, the creation of its row");

        await w.PutBack(b1);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await w.Settle();
        var atOlder = await w.Replication(w.A);
        AssertSetup(atOlder.ReadOnly == ReadOnlyReason.IncarnationRetired, "A#1 to have learnt that it is retired");
        AssertSetup(!atOlder.Incarnations.Any(i => i.Site == siteB), "A#1 to know no incarnation of B");

        await w.Cut(w.A, w.B);
        var restoredB = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true });
        var b2 = restoredB.Instance;
        if (restoredB.Step != RestoreStep.Open)
        {
            await w.CompleteAssertOpen(b2, a2);
        }

        var streamB2 = await w.CurrentStream(b2);
        await w.Cut(a2, b2);
        await w.Heal(w.A, b2);
        var b3Backup = await w.TakeBackup(b2);
        var received = (await w.Log(b2)).Changes.Where(c => c.Ref.Coordinates.Stream == streamB2).Select(c => c.Ref.Coordinates.Sequence).DefaultIfEmpty(Sequence.Zero).Max();
        var surplus = (await w.ActAssertCommitted(new CreatePage(b2, w.Admin, p, "Surplus", "Written after the backup"))).Value.Page;
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        var olderHolds = (await w.Replication(w.A)).CursorOf(streamB2)?.Received ?? Sequence.Zero;
        AssertSetup(olderHolds > received, "A#1 to have received what B#2 wrote after the backup");
        AssertSetup(((await w.Replication(a2)).CursorOf(streamB2)?.Received ?? Sequence.Zero) <= received, "A#2 not to have received it");

        await w.Cut(w.A, b2);
        if (anotherWritten)
        {
            await w.PutBack(b3Backup);
            var other = (await w.ActAssertCommitted(new CreatePage(b2, w.Admin, p, "Another", "Written after it was put back"))).Last();
            AssertSetup(other.Coordinates.Stream == streamB2 && other.Coordinates.Sequence == olderHolds, "B#2's other page to end at the sequence A#1 has received to");
            b3Backup = await w.TakeBackup(b2);
            received = olderHolds;
        }

        var b3 = await w.Restore(new RestoreBackup(b3Backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(b3.Step == RestoreStep.OpenDegraded, "B#3 to open degraded, A being out of reach");
        AssertSetup((await w.Replication(b3.Instance)).CursorOf(streamB2)?.Received == received, "B#3 to hold B#2's stream as the backup held it");
        return new OlderSurplusHistory(w.A, a2, b3.Instance, siteA, streamB2, received, olderHolds, surplus);
    }

    /// <summary>One exchange between B#3 and the older instance of A, the side that asks as given; both complete.</summary>
    internal static async Task ExchangeWithOlder(SpecWorld w, OlderSurplusHistory h, bool restoredAsks)
    {
        var exchange = restoredAsks ? await w.Pull(h.RestoredB, h.OlderA) : await w.Pull(h.OlderA, h.RestoredB);
        exchange.AssertExchange(ExchangeResult.Completed);
        Assert.DoesNotContain(exchange.Delivered, d => d.Change.Coordinates.Stream == h.StreamB2 && d.Change.Coordinates.Sequence > h.Received);
    }

    /// <summary>The alert of a parted stream at B#3: one, active, naming A, B#2's stream and the sequence given.</summary>
    internal static async Task AssertParted(SpecWorld w, OlderSurplusHistory h, Sequence sequence)
    {
        var alert = Assert.Single((await w.Report(h.RestoredB)).AssertAlertActive(AlertKind.StreamParted));
        Assert.Equal(h.SiteA, alert.Origin);
        Assert.Equal(h.StreamB2, alert.Position?.Stream);
        Assert.Equal(sequence, alert.Position?.Sequence);
    }

    /// <summary>B#3 took nothing of what only the older instance of A holds: its cursor is where the backup held it, and it holds no row of the page.</summary>
    internal static async Task AssertTookNone(SpecWorld w, OlderSurplusHistory h)
    {
        Assert.Equal(h.Received, (await w.Replication(h.RestoredB)).CursorOf(h.StreamB2)?.Received);
        Assert.False((await w.Registers(h.RestoredB)).Pages.ContainsKey(h.Surplus.Id), "I-10: B#3 takes nothing only an older instance of its peer holds.");
    }

    private static async Task AssertNotGoneBack(SpecWorld w, SiteRef instance)
    {
        var r = await w.Replication(instance);
        Assert.NotEqual(SiteMode.GoneBack, r.Mode);
        Assert.NotEqual(ReadOnlyReason.GoneBack, r.ReadOnly);
        (await w.Report(instance)).AssertNoActiveAlert(AlertKind.GoneBack);
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}.");
}
