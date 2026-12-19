using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P1A_0.ConcludesNothingTests;

namespace Alexandria.Replication.Tests.Model;

// The model's tests of decision 104, at the edges C-143's and C-144's tests do not reach. (1), I-7, I-10, seed 102571: only the peer's current incarnation lets a restore's
// mark fall; the mark falls to what the restore has received, never below it, and is never raised; a running site concludes nothing of itself. (2), I-10, seed 102547: the
// alert is not raised before the peer's current incarnation has reported since the load, nor where the older instance holds no more than that incarnation reported; it is
// raised whichever side of the exchange the older instance is on, names the first sequence lacked, and nothing of the surplus is admitted. They run against whichever
// implementation the run selects; those the product does not pass as it stands wait with C-143 or C-144 on the pending list, each with its reason.
public sealed class DecisionOneHundredFourModelTests
{
    // ---- (1) --------------------------------------------------------------------------------------

    // I-7: "The peer's part of the mark of a stream of the peer's own site is nothing where the peer's current incarnation answers ... that it holds another change": an
    // older instance's answer moves nothing. C-143's history; A#3 is restored beside A#2 from a backup of it and opens degraded, so that A#2 is an older instance of A, and
    // B#3 hears A#3 in a handshake. A#2 answers B#3's replay that it holds another change of A's first stream: the mark stays at A's head, and the restore does not open.
    // A#3 then says the same, and the mark falls.
    [RuleFact("I-7", "I-10")]
    public async Task The_mark_does_not_move_when_an_older_instance_of_the_peer_says_it_holds_another_change()
    {
        WaitFor("C-143"); // The product keeps the mark whoever says so; the last part of the test needs the fall.
        await using var w = await SpecWorld.TwoSites();
        var h = await SeededThenPeerPutBackAndBothRestored(w);
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(h.RestoredA)) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, "A#3 to open degraded beside A#2");
        var a3 = restored.Instance;
        (await w.Handshake(h.RestoredB, a3)).AssertExchange(ExchangeResult.Completed);

        (await w.Pull(h.RestoredB, h.RestoredA)).AssertExchange(ExchangeResult.Completed);

        Assert.Equal(h.Head, (await w.Replication(h.RestoredB)).HighWaterMark[h.StreamA]);
        Assert.NotEqual(RestoreStep.Open, (await w.Act(new CompleteRestore(h.RestoredB))).Step);

        (await w.Pull(h.RestoredB, a3)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(h.Seeded, (await w.Replication(h.RestoredB)).HighWaterMark[h.StreamA]);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(h.RestoredB))).Step);
    }

    // I-7: "a mark never falls below what the site itself has received of the stream, the loaded rows and what it has received since". The restore receives one change
    // of A's stream past what its loaded rows hold, from A before A is put back; A then writes others at those sequences. Told by A#2 that it holds another change where
    // the restore asks from, the mark falls to what the restore has received, which is above its loaded rows.
    [RuleFact("I-7", "I-10")]
    public async Task The_mark_falls_to_what_the_restore_has_received_and_not_below_it()
    {
        WaitFor("C-143"); // The product keeps the mark.
        await using var w = await SpecWorld.TwoSites();
        var h = await RestoreReceivedPastItsLoadedRows(w, receivedPastTheMark: false);

        (await w.Pull(h.RestoredB, h.RestoredA)).AssertExchange(ExchangeResult.Completed);

        var r = await w.Replication(h.RestoredB);
        Assert.Equal(h.Received, r.CursorOf(h.StreamA)?.Received);
        Assert.True(h.Received > h.Loaded, "Setup: the restore to have received more than its loaded rows hold.");
        Assert.Equal(h.Received, r.HighWaterMark[h.StreamA]);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(h.RestoredB))).Step);
    }

    // I-7, decision 101: "Nor does it ever raise one." The restore has received more of A's stream than its mark asks for, A having written after the mark was taken; A
    // is then put back and writes others at those sequences. Told by A#2 that it holds another change where the restore asks from, the mark stays where it was.
    [RuleFact("I-7", "I-10")]
    public async Task The_fall_never_raises_the_mark()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await RestoreReceivedPastItsLoadedRows(w, receivedPastTheMark: true);
        var mark = (await w.Replication(h.RestoredB)).HighWaterMark[h.StreamA];
        Assert.True(h.Received > mark, "Setup: the restore to have received more than its mark asks for.");

        (await w.Pull(h.RestoredB, h.RestoredA)).AssertExchange(ExchangeResult.Completed);

        Assert.Equal(mark, (await w.Replication(h.RestoredB)).HighWaterMark[h.StreamA]);
    }

    // I-7, I-10: the fall is a restore's; "nothing more is made of it here". B#3, opened, pulls from A#2 again, which still holds no row of site B and says again that it
    // holds another change of A's first stream: the exchange completes, B#3 takes nothing of that stream, stays open with no alert, and writes.
    [RuleFact("I-7", "I-10")]
    public async Task A_running_site_told_that_the_peer_holds_another_change_of_its_own_stream_concludes_nothing_of_itself()
    {
        WaitFor("C-143"); // B#3 opens only once its mark falls, which the product does not do.
        await using var w = await SpecWorld.TwoSites();
        var h = await SeededThenPeerPutBackAndBothRestored(w);
        (await w.Pull(h.RestoredB, h.RestoredA)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Act(new CompleteRestore(h.RestoredB))).Step == RestoreStep.Open, "B#3 to open");

        var again = await w.Pull(h.RestoredB, h.RestoredA);

        again.AssertExchange(ExchangeResult.Completed);
        Assert.DoesNotContain(again.Delivered, d => d.Change.Coordinates.Stream == h.StreamA);
        var r = await w.Replication(h.RestoredB);
        Assert.Equal(SiteMode.Open, r.Mode);
        Assert.Equal(h.Seeded, r.CursorOf(h.StreamA)?.Received);
        var report = await w.Report(h.RestoredB);
        report.AssertNoActiveAlert(AlertKind.GoneBack);
        report.AssertNoActiveAlert(AlertKind.StreamParted);
        await w.ActAssertCommitted(new CreateProject(h.RestoredB, w.Admin, "running", "Running"));
    }

    // ---- (2) --------------------------------------------------------------------------------------

    // I-10: "It is not raised before the peer's current incarnation has reported since the load". C-144's history: exchanges with A#1 both ways before A#2 has reported
    // raise nothing. A#2 reports to B#3, and B#3 is backed up and restored again as B#4, A out of reach: A#2's report to B#3 does not count for B#4, and exchanges with A#1
    // raise nothing until A#2 has reported to B#4.
    [RuleFact("I-10")]
    public async Task The_alert_is_not_raised_before_the_peers_current_incarnation_has_reported_since_the_load()
    {
        WaitFor("C-144"); // The product raises no such alert, and the last part of the test needs it.
        await using var w = await SpecWorld.TwoSites();
        var h = await OnlyAnOlderInstanceReceivedWhatWasWrittenAfterABackup(w);
        await w.Heal(h.OlderA, h.RestoredB);
        await ExchangeWithOlder(w, h, restoredAsks: true);
        await ExchangeWithOlder(w, h, restoredAsks: false);
        (await w.Report(h.RestoredB)).AssertNoActiveAlert(AlertKind.StreamParted);

        await w.Heal(h.CurrentA, h.RestoredB);
        (await w.Handshake(h.RestoredB, h.CurrentA)).AssertExchange(ExchangeResult.Completed);
        await w.Cut(h.CurrentA, h.RestoredB);
        await w.Cut(h.OlderA, h.RestoredB);
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(h.RestoredB)) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, "B#4 to open degraded, A being out of reach");
        var b4 = h with { RestoredB = restored.Instance };
        await w.Heal(h.OlderA, b4.RestoredB);
        await ExchangeWithOlder(w, b4, restoredAsks: true);
        await ExchangeWithOlder(w, b4, restoredAsks: false);
        (await w.Report(b4.RestoredB)).AssertNoActiveAlert(AlertKind.StreamParted);

        await w.Heal(h.CurrentA, b4.RestoredB);
        (await w.Handshake(b4.RestoredB, h.CurrentA)).AssertExchange(ExchangeResult.Completed);
        await ExchangeWithOlder(w, b4, restoredAsks: true);
        await AssertParted(w, b4, new Sequence(h.Received.Value + 1));
        await AssertTookNone(w, b4);
    }

    // I-10: raised whichever side of an exchange the older instance is on, from what that side alone says: B#3 never pulls from A#1, or A#1 never pulls from B#3. It names
    // the first sequence B#3 lacks, one past what it has received: not the older instance's head, nor one past what the peer's current incarnation reported. Nothing of the
    // older instance's surplus is admitted, by either exchange.
    [RuleTheory("I-10", "I-2")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_alert_is_raised_from_either_side_alone_names_the_first_sequence_lacked_and_admits_nothing(bool restoredAsks)
    {
        WaitFor("C-144"); // The product raises no such alert.
        await using var w = await SpecWorld.TwoSites();
        var h = await OnlyAnOlderInstanceReceivedWhatWasWrittenAfterABackup(w);
        await w.Heal(h.CurrentA, h.RestoredB);
        (await w.Handshake(h.RestoredB, h.CurrentA)).AssertExchange(ExchangeResult.Completed);
        await w.Heal(h.OlderA, h.RestoredB);

        await ExchangeWithOlder(w, h, restoredAsks);
        await ExchangeWithOlder(w, h, restoredAsks);

        var lacks = new Sequence(h.Received.Value + 1);
        Assert.NotEqual(h.OlderHolds, lacks);
        Assert.NotEqual(new Sequence(((await w.Replication(h.RestoredB)).PeerOf(h.SiteA)?.ReportedHeads.TryGetValue(h.StreamB2, out var reported) == true ? reported.Value : 0) + 1), lacks);
        await AssertParted(w, h, lacks);
        await AssertTookNone(w, h);
    }

    // I-10: not raised where the older instance holds no more of the stream than the peer's current incarnation last reported, though more than the instance has
    // received: there the instance asks the older instance for nothing while it lacks what that report shows, and takes it from the current incarnation, as before
    // (decision 98). B#2 is restored beside B; both instances of B receive three projects of A's; A is restored, rejoining, from a backup taken before them, and stops
    // before its replay. B#2 reports in a handshake; A#2's pull from the older B (which cannot pull from a restore in maintenance) takes nothing of A's first stream and
    // raises nothing; A#2 then takes the three from B#2 and opens, and exchanges with the older B, both ways, still raise nothing.
    [RuleFact("I-10")]
    public async Task The_alert_is_not_raised_where_the_older_instance_holds_no_more_than_the_peers_current_incarnation_reported()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var restoredB = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(restoredB.Step == RestoreStep.Open, "B#2 to open");
        var b2 = restoredB.Instance;
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        var streamA = await w.CurrentStream(w.A);
        var before = await w.TakeBackup(w.A);
        var kept = new List<EntityRef>();
        for (var i = 1; i <= 3; i++)
        {
            kept.Add((await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"kept{i}", $"Kept {i}"))).Value);
        }

        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        var head = (await w.Replication(b2)).CursorOf(streamA)?.Received;
        AssertSetup(head is not null && head == (await w.Replication(w.B)).CursorOf(streamA)?.Received, "both instances of B to hold A's stream to its head");

        var restored = await w.Restore(new RestoreBackup(before) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, "A#2 to stop before its replay");
        var a2 = restored.Instance;
        (await w.Handshake(a2, b2)).AssertExchange(ExchangeResult.Completed);
        var received = (await w.Replication(a2)).CursorOf(streamA)?.Received;
        AssertSetup(received < head, "A#2 to have received less of A's first stream than B#2 reported");

        var asked = await w.Pull(a2, w.B);

        asked.AssertExchange(ExchangeResult.Completed);
        Assert.DoesNotContain(asked.Delivered, d => d.Change.Coordinates.Stream == streamA);
        Assert.Equal(received, (await w.Replication(a2)).CursorOf(streamA)?.Received);
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.StreamParted);

        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
        var projects = (await w.Registers(a2)).Projects;
        Assert.All(kept, p => Assert.True(projects.ContainsKey(p.Id), "A#2 takes from B#2 what it reported."));
        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.StreamParted);
    }

    // ---- Setups ------------------------------------------------------------------------------------

    /// <summary>What <see cref="RestoreReceivedPastItsLoadedRows"/> leaves.</summary>
    private sealed record ReceivedHistory(SiteRef RestoredA, SiteRef RestoredB, OriginStream StreamA, Sequence Loaded, Sequence Received);

    /// <summary>
    /// A history of C-143's shape in which the restore of B receives part of A's stream before A is put back. A has never received anything of B; A writes a project; B
    /// is seeded from A and backed up, and A is backed up. A writes a project, and a second one unless <paramref name="receivedPastTheMark"/>; B#3 is restored, rejoining,
    /// from the backup of the seed, stopping before its replay, its mark of A's stream at A's head. B#3 pulls from A the next change of A's stream, short of its mark; or,
    /// where <paramref name="receivedPastTheMark"/>, A writes one more project and B#3 pulls the whole stream, past its mark. A is put back and writes past what B#3 has received; A#2 is restored, rejoining, from a backup of A, and opens degraded, B#3 being out of reach.
    /// </summary>
    private static async Task<ReceivedHistory> RestoreReceivedPastItsLoadedRows(SpecWorld w, bool receivedPastTheMark)
    {
        var siteB = (await w.Replication(w.B)).Site;
        var streamA = await w.CurrentStream(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "seeded", "Seeded"));
        var seeded = await w.SeedFrom(w.A, w.B);
        AssertSetup(seeded.Step == RestoreStep.Open, "the seed of B to open");
        var ofSeed = await w.TakeBackup(seeded.Instance);
        var before = await w.TakeBackup(w.A);
        var loaded = (await w.Replication(seeded.Instance)).CursorOf(streamA)?.Received ?? Sequence.Zero;
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "received", "Received"));
        if (!receivedPastTheMark)
        {
            await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "unreceived", "Not received"));
        }

        var restoredB = await w.Restore(new RestoreBackup(ofSeed) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(restoredB.Step == RestoreStep.Adopted, "B#3 to stop before its replay");
        var b3 = restoredB.Instance;
        if (receivedPastTheMark)
        {
            await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "pastthemark", "Past the mark"));
            (await w.Pull(b3, w.A)).AssertExchange(ExchangeResult.Completed);
        }
        else
        {
            (await w.PullBatch(b3, w.A, streamA, 1)).AssertExchange(ExchangeResult.Completed);
        }

        var received = (await w.Replication(b3)).CursorOf(streamA)?.Received ?? Sequence.Zero;
        AssertSetup(received > loaded, "B#3 to have received more of A's stream than its loaded rows hold");
        var mark = (await w.Replication(b3)).HighWaterMark[streamA];
        AssertSetup(receivedPastTheMark ? received > mark : received < mark, receivedPastTheMark ? "B#3 to have received more than its mark" : "B#3's mark to be above what it has received");

        await w.PutBack(before);
        Sequence head;
        var i = 0;
        do
        {
            head = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"other{++i}", $"Other {i}"))).Last().Coordinates.Sequence;
        }
        while (head <= received);

        var restoredA = await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restoredA.Step == RestoreStep.OpenDegraded, "A#2 to open degraded, B#3 being out of reach");
        AssertSetup(!(await w.Replication(restoredA.Instance)).Incarnations.Any(k => k.Site == siteB), "A#2 to know no incarnation of B");
        return new ReceivedHistory(restoredA.Instance, b3, streamA, loaded, received);
    }

    /// <summary>A test the product does not pass as it stands waits, with its case on the pending list, until the product's change to decision 104.</summary>
    private static void WaitFor(string caseId)
    {
        if (PendingSkip.ForCurrent(caseId, "1A") is { } pending)
        {
            Assert.Skip(pending);
        }
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}.");
}
