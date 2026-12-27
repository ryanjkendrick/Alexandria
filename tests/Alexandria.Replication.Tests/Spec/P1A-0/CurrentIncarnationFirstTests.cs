using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P1A_1;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_0;

// Rule I-10 as decision 98 completes it: of a stream of its own site that it does not write under, an
// instance takes nothing from an older instance of its peer before the peer's current incarnation has
// reported to it since its load, nor while it lacks what that report shows; a restore that rejoins
// opens only after such a report, and while only an older instance answers, the peer is out of reach
// (I-6); an instance told by an older one that such a stream has parted goes on and raises an alert
// that names it. Rule I-7: the peer's part of a mark falls with whatever the peer's current
// incarnation reports, a stream it writes itself included.
// Cases: C-138 (a restore from a sound backup beside an older instance of the peer that holds what the
// lost instance wrote after going back), C-139 (a backup that had gone back, from before it held a row
// of the peer), C-140 (a stream parted between the peer's current incarnation and an older one, either
// way round), C-141 (a peer put back during a restore here, what it lost received by nobody).
//
// Every history has B restored beside its running instance, so that B#2 is the peer's current
// instance and B an older one that still runs, but for C-139 and C-141. The tests write projects; a
// project's key names what it stands for.
public sealed class CurrentIncarnationFirstTests
{
    // ---- C-138 -----------------------------------------------------------------------------------

    // A writes three projects, received by B#2 alone. A is put back to a backup taken before them,
    // writes five others from the first of the same sequences, and B receives those. A is lost and
    // restored, rejoining, from that backup, which knows B#2, while its link to B#2 is down: the
    // incarnation call and the replay reach the older B alone. The restore takes nothing of A's lost
    // stream from B and does not open. Once B#2 is reached and has reported, it takes the three from
    // B#2, opens, writes, and is not stopped by B#2.
    [CaseFact("C-138", "I-10", "I-6", Phase = "1A")]
    public async Task C138_a_restore_from_a_sound_backup_takes_nothing_from_an_older_instance_and_opens_once_the_peers_current_incarnation_has_reported()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (b2, before, kept, since) = await OlderInstanceHoldsWhatWasWrittenAfter(w, 5);
        await w.Cut(w.A, b2);

        var report = await w.Restore(new RestoreBackup(before) { Rejoin = true });

        Assert.NotEqual(RestoreStep.Open, report.Step);
        var a2 = report.Instance;
        AssertHoldsNone(await w.Registers(a2), since, "I-10: the restore takes nothing the lost instance wrote after going back from an older instance of its peer.");
        Assert.NotEqual(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);

        await w.Heal(a2, b2);
        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
        await w.ActAssertCommitted(new CreateProject(a2, w.Admin, "after", "After"));
        (await w.Pull(b2, a2)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        await AssertNotGoneBack(w, a2, b2);
        var projects = (await w.Registers(a2)).Projects;
        Assert.All(kept, p => Assert.True(projects.ContainsKey(p.Id), "the restore holds what A wrote before it went back, which B#2 holds."));
        AssertHoldsNone(await w.Registers(a2), since, "I-10: nothing the lost instance wrote after going back reaches the restore.");
    }

    // The opening alone: the older B has received no more of A's stream than the backup holds, so the
    // restore lacks nothing that it could name. Only an older instance answers, whose answer gives no
    // mark (decision 146), so the peer is out of reach (I-6): the restore waits, or opens degraded on
    // the operator's acknowledgement.
    [CaseTheory("C-138", "I-10", "I-6", Phase = "1A")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C138_a_restore_answered_only_by_an_older_instance_of_its_peer_waits_or_opens_degraded(bool acknowledged)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Open, "B#2 to open");
        var b2 = restored.Instance;
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, b2);

        var report = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = acknowledged });

        var expected = acknowledged ? RestoreStep.OpenDegraded : RestoreStep.Replaying;
        Assert.Equal(expected, report.Step);
        Assert.Equal(expected, (await w.Act(new CompleteRestore(report.Instance))).Step);
    }

    // A report counts while the incarnation that gave it is the peer's current one (decision 99). A has
    // heard B while B was current. Both sites are then restored beside their running instances, and A
    // hears of both at once from the older B: B#2 is the peer's current instance now, and has not
    // reported to A, so A takes nothing of A#2's stream from B. Once B#2 has answered it, it does.
    [CaseFact("C-138", "I-10", Phase = "1A")]
    public async Task C138_a_report_of_an_incarnation_that_is_no_longer_the_peers_current_one_counts_no_more()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var a2 = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true, ReplaceInstance = false })).Instance;
        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Completed);
        var b2 = await RestoreBBeside(w);
        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Completed);
        var streamOfA2 = await w.CurrentStream(a2);
        AssertSetup((await w.Replication(w.B)).CursorOf(streamOfA2)?.Received > Sequence.Zero, "the older B to hold what A#2 wrote");

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(Sequence.Zero, (await w.Replication(w.A)).CursorOf(streamOfA2)?.Received ?? Sequence.Zero);

        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        Assert.True((await w.Replication(w.A)).CursorOf(streamOfA2)?.Received > Sequence.Zero, "A takes A#2's stream once B#2 has reported.");
    }

    // What an older instance of the peer has pruned of a stream it is not asked for stops nothing
    // (decision 100). Both instances of B hold three projects of A's that A's backup lacks, and the
    // older B prunes them after 91 days. A is restored from that backup, only the older B answering,
    // which has pruned at the restore's adoption or at its replay: the restore waits, and is not
    // stopped for pruned history. B#2 still serves the three: once it is reached, the restore takes
    // them from it and opens. The enabling of an isolated restore is the test after this one.
    [CaseTheory("C-138", "I-10", "I-7", Phase = "1A")]
    [InlineData("adoption")]
    [InlineData("replay")]
    public async Task C138_a_restore_is_not_stopped_by_what_an_older_instance_has_pruned_of_a_stream_it_is_not_asked_for(string prunedAt)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var b2 = await RestoreBBeside(w);
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        var before = await w.TakeBackup(w.A);
        var kept = await WriteProjects(w, "kept", 3);
        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.Cut(w.A, b2);
        if (prunedAt != "replay")
        {
            await PruneWhatAWrote(w, kept);
        }

        var restored = await w.Restore(new RestoreBackup(before) { Rejoin = true, StopBeforeReplay = prunedAt == "replay" });
        var a2 = restored.Instance;
        if (prunedAt == "replay")
        {
            await PruneWhatAWrote(w, kept);
            (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        }

        Assert.Equal(RestoreStep.Replaying, (await w.Act(new CompleteRestore(a2))).Step);
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.PrunedHistory);

        await w.Heal(a2, b2);
        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
        var projects = (await w.Registers(a2)).Projects;
        Assert.All(kept, p => Assert.True(projects.ContainsKey(p.Id), "the peer's current incarnation serves what the older instance has pruned."));
    }

    // The same at the enabling of an isolated restore, to which the answer of the older B is none
    // (decision 146): the restore stays open isolated, and is not stopped for pruned history. The
    // older B is then cut off, and B#2 enables the restore, which takes the three from it and opens.
    [SubjectFact(Subjects.EnablingByAnOlderInstance, "I-7", "I-6", "I-10", "146")]
    public async Task C138_an_enabling_is_not_stopped_by_what_an_older_instance_has_pruned_and_waits_for_the_peers_current_one()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var b2 = await RestoreBBeside(w);
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        var before = await w.TakeBackup(w.A);
        var kept = await WriteProjects(w, "kept", 3);
        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.Cut(w.A, b2);
        await PruneWhatAWrote(w, kept);
        var a2 = (await w.Restore(new RestoreBackup(before))).Instance;

        await OlderInstanceTests.EnableAssertAnsweredByAnOlderInstanceAlone(w, a2);

        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        await w.Cut(a2, w.B);
        await w.Heal(a2, b2);
        Assert.Null((await w.Act(new EnableReplication(a2))).Refusal);
        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
        var projects = (await w.Registers(a2)).Projects;
        Assert.All(kept, p => Assert.True(projects.ContainsKey(p.Id), "the peer's current incarnation serves what the older instance has pruned."));
    }

    private static async Task PruneWhatAWrote(SpecWorld w, IReadOnlyCollection<EntityRef> kept)
    {
        await w.Elapse(TimeSpan.FromDays(91));
        var pruned = (await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned;
        AssertSetup(pruned.Count >= kept.Count, "the older B to prune what A wrote");
    }

    // ---- C-139 -----------------------------------------------------------------------------------

    // A is backed up before it has received anything of B, so the backup holds no row of B. A writes,
    // and B receives it; A is put back to that backup, writes four projects from the sequence B holds,
    // and is backed up again. Restored with rejoin, the load knows no incarnation of B, and B's report is
    // no evidence until B's row has arrived: the restore does not open before an exchange after that,
    // which shows B holding another change where the loaded rows hold one. It stops, refuses writes as
    // gone back, and nothing it holds reaches B.
    [CaseTheory("C-139", "I-10", "I-5", Phase = "1A")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task C139_a_backup_that_had_gone_back_from_before_it_held_a_row_of_its_peer_does_not_open_before_a_comparison_made_with_that_row_and_stops(string lower)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier(lower);
        var siteB = (await w.Replication(w.B)).Site;
        var streamA = await w.CurrentStream(w.A);
        var early = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "first", "First"));
        await w.Settle();
        await w.PutBack(early);
        var since = new List<EntityRef>();
        ChangeRef last = default;
        for (var i = 1; i <= 4; i++)
        {
            var written = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"after{i}", $"After {i}"));
            since.Add(written.Value);
            last = written.Last();
        }

        var wentBack = await w.TakeBackup(w.A);
        AssertSetup((await w.Replication(w.B)).CursorOf(streamA)?.Received < last.Coordinates.Sequence, "B to hold less of A's stream than the backup");

        var report = await w.Restore(new RestoreBackup(wentBack) { Rejoin = true });

        Assert.NotEqual(RestoreStep.Open, report.Step);
        var a2 = report.Instance;
        Assert.NotEqual(SiteMode.Open, (await w.Replication(a2)).Mode);
        Assert.False((await w.Act(new CreateProject(a2, w.Admin, "opened", "Opened"))).IsCommitted, "the restore accepts no write before the comparison.");
        Assert.NotEqual(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);

        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.GoneBack);
        Assert.Equal(RestoreStep.GoneBack, (await w.Act(new CompleteRestore(a2))).Step);
        var r = await w.Replication(a2);
        Assert.Equal(SiteMode.GoneBack, r.Mode);
        Assert.Equal(ReadOnlyReason.GoneBack, r.ReadOnly);
        Assert.Contains((await w.Report(a2)).AssertAlertActive(AlertKind.GoneBack), a => a.Origin == siteB);
        (await w.Act(new CreateProject(a2, w.Admin, "refused", "Refused"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.GoneBack);
        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Unreachable);
        AssertHoldsNone(await w.Registers(w.B), since, "I-10: nothing written after going back reaches the peer through a restore of it.");
    }

    // ---- C-140 -----------------------------------------------------------------------------------

    // A's stream parts between B#2 and the older B: one holds what A wrote before it was put back, the
    // other what it wrote after. A is replaced by a restore, rejoining, that holds what B#2 holds, and
    // opens. Whichever side asks first, exchanges with the older B both ways complete: the new instance
    // goes on, takes nothing of that stream from B, and raises the alert that names B, A's lost stream
    // and the lowest sequence it was told of, which is how far B has received it. The alert stands
    // after more exchanges and a restart. The new instance writes and converges with B#2.
    [CaseTheory("C-140", "I-10", Phase = "1A")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task C140_a_stream_parted_between_the_peers_current_incarnation_and_an_older_one_is_reported_by_the_instance_that_replaced_the_lost_one(
        bool olderHoldsWhatWasWrittenAfter, bool replacementAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var streamA = await w.CurrentStream(w.A);
        var (b2, replacement, olderOnly, currentHolds) = olderHoldsWhatWasWrittenAfter
            ? await PartedOlderHoldingWhatWasWrittenAfter(w)
            : await PartedOlderHoldingWhatWasWrittenBefore(w);
        var toldAt = (await w.Replication(w.B)).CursorOf(streamA)?.Received;

        var restored = await w.Restore(new RestoreBackup(replacement) { Rejoin = true });
        Assert.Equal(RestoreStep.Open, restored.Step);
        var a2 = restored.Instance;
        var received = (await w.Replication(a2)).CursorOf(streamA)?.Received;
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.StreamParted);

        var first = replacementAsks ? await w.Pull(a2, w.B) : await w.Pull(w.B, a2);
        var second = replacementAsks ? await w.Pull(w.B, a2) : await w.Pull(a2, w.B);
        first.AssertExchange(ExchangeResult.Completed);
        second.AssertExchange(ExchangeResult.Completed);
        Assert.DoesNotContain(first.Delivered.Concat(second.Delivered), d => d.Change.Coordinates.Stream == streamA);
        await AssertNotGoneBack(w, a2, w.B);
        Assert.Equal(received, (await w.Replication(a2)).CursorOf(streamA)?.Received);
        AssertHoldsNone(await w.Registers(a2), olderOnly, "I-10: what only the older instance holds of the stream is not taken.");
        await AssertParted(w, a2, siteB, streamA, toldAt);

        await w.Pull(a2, w.B);
        await w.Pull(w.B, a2);
        await w.StopInstance(a2);
        await w.StartInstance(a2);
        await AssertParted(w, a2, siteB, streamA, toldAt);

        var after = (await w.ActAssertCommitted(new CreateProject(a2, w.Admin, "after", "After"))).Value;
        (await w.Pull(b2, a2)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        await AssertNotGoneBack(w, a2, b2);
        foreach (var instance in new[] { a2, b2 })
        {
            var projects = (await w.Registers(instance)).Projects;
            Assert.All(currentHolds.Append(after), p => Assert.True(projects.ContainsKey(p.Id), $"{instance} holds what the peer's current incarnation holds of the stream, and what the new instance wrote."));
            AssertHoldsNone(await w.Registers(instance), olderOnly, "I-10: what only the older instance holds of the stream reaches no one.");
        }
    }

    // ---- C-141 -----------------------------------------------------------------------------------

    // Both sites are backed up; B writes a project that nobody receives. A is restored, rejoining, and
    // stopped before its replay: its mark asks for B's stream through that project. B is then put back
    // to its backup, so it reports less of its own stream than the mark asks for. The mark falls to
    // what B now reports, the restore opens, and neither side stops. What B writes next at the same
    // sequence reaches A.
    [CaseFact("C-141", "I-7", "I-10", Phase = "1A")]
    public async Task C141_a_peer_put_back_during_a_restore_here_with_what_it_lost_received_by_nobody_lowers_the_mark_and_the_restore_opens()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var streamB = await w.CurrentStream(w.B);
        var ofA = await w.TakeBackup(w.A);
        var ofB = await w.TakeBackup(w.B);
        var lost = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "lost", "Lost"))).Last();

        var report = await w.Restore(new RestoreBackup(ofA) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(report.Step == RestoreStep.Adopted, "the restore to stop before its replay");
        var a2 = report.Instance;
        AssertSetup((await w.Replication(a2)).HighWaterMark.TryGetValue(streamB, out var mark) && mark == lost.Coordinates.Sequence, "the mark to ask for B's stream through the lost project");
        await w.PutBack(ofB);

        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        var held = (await w.Replication(a2)).CursorOf(streamB)?.Received;
        Assert.True(held < lost.Coordinates.Sequence);
        Assert.Equal(held, (await w.Replication(a2)).HighWaterMark[streamB]);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
        await AssertNotGoneBack(w, a2, w.B);

        var next = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "next", "Next"))).Last();
        Assert.Equal(lost.Coordinates, next.Coordinates);
        await w.Settle();
        await AssertNotGoneBack(w, a2, w.B);
        await w.AssertFreshOk(w.B, a2);
    }

    // ---- Setups and assertions -------------------------------------------------------------------

    /// <summary>
    /// C-138's history and one of C-140's: B restored beside its running instance; a backup of A; A writes
    /// three projects, received by B#2 alone; a second backup of A; A put back to the first, writing others,
    /// received by the older B alone. Returns B#2, the first backup, the three projects and the others.
    /// </summary>
    private static async Task<(SiteRef Current, BackupRef Before, IReadOnlyList<EntityRef> Kept, IReadOnlyList<EntityRef> Since)> OlderInstanceHoldsWhatWasWrittenAfter(
        SpecWorld w, int written)
    {
        var b2 = await RestoreBBeside(w);
        var before = await w.TakeBackup(w.A);
        var kept = await WriteProjects(w, "kept", 3);
        await w.Pull(b2, w.A);
        await w.Pull(w.A, b2);
        await w.PutBack(before);
        var since = await WriteProjects(w, "since", written);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Registers(w.B)).Projects.ContainsKey(since[^1].Id), "the older instance of B to hold what A wrote after going back");
        AssertSetup((await w.Registers(b2)).Projects.ContainsKey(kept[^1].Id), "the current instance of B to hold what A wrote before");
        return (b2, before, kept, since);
    }

    /// <summary>C-140, the older B holding what was written after A went back, two projects, short of the three B#2 holds. The replacement is the backup from before.</summary>
    private static async Task<(SiteRef Current, BackupRef Replacement, IReadOnlyList<EntityRef> OlderOnly, IReadOnlyList<EntityRef> CurrentHolds)> PartedOlderHoldingWhatWasWrittenAfter(SpecWorld w)
    {
        var (b2, before, kept, since) = await OlderInstanceHoldsWhatWasWrittenAfter(w, 2);
        return (b2, before, since, kept);
    }

    /// <summary>
    /// C-140, the other way round: B restored beside its running instance; a backup of A; A writes three
    /// projects, received by the older B alone; A put back, writing three others, received by B#2; a second
    /// backup of A, the replacement.
    /// </summary>
    private static async Task<(SiteRef Current, BackupRef Replacement, IReadOnlyList<EntityRef> OlderOnly, IReadOnlyList<EntityRef> CurrentHolds)> PartedOlderHoldingWhatWasWrittenBefore(SpecWorld w)
    {
        var b2 = await RestoreBBeside(w);
        var before = await w.TakeBackup(w.A);
        var first = await WriteProjects(w, "first", 3);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.PutBack(before);
        var second = await WriteProjects(w, "second", 3);
        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Registers(w.B)).Projects.ContainsKey(first[^1].Id), "the older instance of B to hold what A wrote before going back");
        AssertSetup((await w.Registers(b2)).Projects.ContainsKey(second[^1].Id), "the current instance of B to hold what A wrote after");
        return (b2, await w.TakeBackup(w.A), first, second);
    }

    private static async Task<SiteRef> RestoreBBeside(SpecWorld w)
    {
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Open, "B#2 to open");
        return restored.Instance;
    }

    private static async Task<IReadOnlyList<EntityRef>> WriteProjects(SpecWorld w, string key, int count)
    {
        var written = new List<EntityRef>();
        for (var i = 1; i <= count; i++)
        {
            written.Add((await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"{key}{i}", $"{key} {i}"))).Value);
        }

        return written;
    }

    /// <summary>The alert of a parted stream: active, naming the peer, the stream and the sequence.</summary>
    private static async Task AssertParted(SpecWorld w, SiteRef instance, SiteId peer, OriginStream stream, Sequence? sequence)
    {
        var alert = Assert.Single((await w.Report(instance)).AssertAlertActive(AlertKind.StreamParted));
        Assert.Equal(peer, alert.Origin);
        Assert.Equal(stream, alert.Position?.Stream);
        Assert.Equal(sequence, alert.Position?.Sequence);
    }

    private static void AssertHoldsNone(RegisterState registers, IEnumerable<EntityRef> projects, string why) =>
        Assert.All(projects, p => Assert.False(registers.Projects.ContainsKey(p.Id), why));

    /// <summary>Neither instance has gone back: neither is stopped for it, nor read-only for it, nor alerting.</summary>
    private static async Task AssertNotGoneBack(SpecWorld w, SiteRef first, SiteRef second)
    {
        foreach (var instance in new[] { first, second })
        {
            var r = await w.Replication(instance);
            Assert.NotEqual(SiteMode.GoneBack, r.Mode);
            Assert.NotEqual(ReadOnlyReason.GoneBack, r.ReadOnly);
            (await w.Report(instance)).AssertNoActiveAlert(AlertKind.GoneBack);
        }
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}.");
}
