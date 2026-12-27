using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P1A_0.ConcludesNothingTests;

namespace Alexandria.Replication.Tests.Model;

// The model's tests of decision 104, at the edges C-143's and C-144's tests do not reach. (1), I-7, I-10, seed 102571: only the peer's current incarnation lets a restore's
// mark fall; the mark falls to what the restore has received, never below it, and is never raised; a running site concludes nothing of itself. (2), I-10, seed 102547: the
// alert is drawn at the fence the instance holds once the exchange is merged. It is not raised before the peer's current incarnation has reported since the load, a showing
// before that not being kept; nor where the older instance holds nothing above the fence, also where it reports the fence it raised itself and the instance takes what it
// holds as before; it is raised whichever side of the exchange the older instance is on, names the first sequence above the fence, and nothing above it is admitted. They run against whichever
// implementation the run selects; those the product does not pass as it stands wait with C-143 or C-144 on the pending list, each with its reason.
public sealed class DecisionOneHundredFourModelTests
{
    // ---- (1) --------------------------------------------------------------------------------------

    // I-7: "The peer's part of the mark of a stream of the peer's own site is nothing where the peer's current incarnation answers ... that it holds another change": an
    // older instance's answer moves nothing. C-143's history; A#3 is restored beside A#2 from a backup of it and opens degraded, so that A#2 is an older instance of A, and
    // B#3 hears A#3 in a handshake. A#2 answers B#3's replay that it holds another change of A's first stream: the mark stays at A's head, and the restore does not open.
    // A#3 then says the same, and the mark falls.
    // Decision 146 (1) changed the set-up: the mark that A#1 gave is pending once B#3 knows A#3, so a completion takes another from A#3 before A#2 answers.
    // The set-up takes a mark as decision 146 gives it, so on a product that has not followed that decision the test waits with the subject on the pending list.
    [SubjectFact(Spec.P1A_1.Subjects.MarkOfAnOlderInstance, "I-7", "I-10", "146")]
    public async Task The_mark_does_not_move_when_an_older_instance_of_the_peer_says_it_holds_another_change()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await SeededThenPeerPutBackAndBothRestored(w);
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(h.RestoredA)) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, "A#3 to open degraded beside A#2");
        var a3 = restored.Instance;
        await TakeTheMarkFrom(w, h.RestoredB, a3);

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
    // Decision 146 (1) changed the set-up: the mark that A#1 gave is pending once B#3 knows A#2, so a completion takes another from A#2, which then falls.
    // The set-up takes a mark as decision 146 gives it, so on a product that has not followed that decision the test waits with the subject on the pending list.
    [SubjectFact(Spec.P1A_1.Subjects.MarkOfAnOlderInstance, "I-7", "I-10", "146")]
    public async Task A_running_site_told_that_the_peer_holds_another_change_of_its_own_stream_concludes_nothing_of_itself()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await SeededThenPeerPutBackAndBothRestored(w);
        await TakeTheMarkFrom(w, h.RestoredB, h.RestoredA);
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

    // I-10: "The alert is not raised before the peer's current incarnation has reported since the load ... A showing made before it is not kept: the next exchange with the
    // older instance makes it again." C-144's history, A#1's head above B#3's fence: exchanges with A#1 both ways before A#2 has reported raise nothing. A#2 reports to B#3,
    // and B#3 is backed up and restored again as B#4, A out of reach: A#2's report to B#3 does not count for B#4, and exchanges with A#1 raise nothing until A#2 has
    // reported to B#4; the next exchange with A#1 after that raises it.
    [RuleFact("I-10")]
    public async Task The_alert_is_not_raised_before_the_peers_current_incarnation_has_reported_since_the_load()
    {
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
    // the first sequence above the fence B#3 holds of B#2's stream: not the older instance's head, nor one past what the peer's current incarnation reported. Nothing above
    // the fence is admitted, by either exchange (I-2).
    [RuleTheory("I-10", "I-2")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_alert_is_raised_from_either_side_alone_names_the_first_sequence_above_the_fence_and_admits_nothing_above_it(bool restoredAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await OnlyAnOlderInstanceReceivedWhatWasWrittenAfterABackup(w);
        await w.Heal(h.CurrentA, h.RestoredB);
        (await w.Handshake(h.RestoredB, h.CurrentA)).AssertExchange(ExchangeResult.Completed);
        await w.Heal(h.OlderA, h.RestoredB);

        await ExchangeWithOlder(w, h, restoredAsks);
        await ExchangeWithOlder(w, h, restoredAsks);

        var fence = Assert.IsType<KnownIncarnation>((await w.Replication(h.RestoredB)).IncarnationOf(h.StreamB2.Incarnation)).Fence;
        Assert.NotNull(fence);
        var aboveTheFence = new Sequence(fence.Value.Value + 1);
        Assert.NotEqual(h.OlderHolds, aboveTheFence);
        Assert.NotEqual(new Sequence(((await w.Replication(h.RestoredB)).PeerOf(h.SiteA)?.ReportedHeads.TryGetValue(h.StreamB2, out var reported) == true ? reported.Value : 0) + 1), aboveTheFence);
        await AssertParted(w, h, aboveTheFence);
        await AssertTookNone(w, h);
    }

    // I-10, I-3, the smallest case of decision 104 (2): "An older instance that knows the incarnation as retired raises its own fence to what it has received and reports
    // it (I-3), so that nothing is left above and the instance takes it as before." A#2 is restored beside A, so that A#1 is an older instance of A that holds B's row. B
    // is backed up, writes two projects that A#1 alone receives, and is restored from the backup as B#2, out of reach, opening degraded with B's first stream retired at
    // the backup's head. A#1 learns from B#2 that B's first incarnation is retired and raises its fence to what it has received. A#2 reports to B#2; B#2 then pulls from
    // A#1, merges A#1's fence, which leaves nothing above it, asks A#1 for the two projects and admits them; no alert is raised.
    [RuleFact("I-10", "I-3", "I-2")]
    public async Task An_older_instance_that_reports_the_fence_it_raised_is_taken_from_as_before_and_raises_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var restoredA = await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(restoredA.Step == RestoreStep.Open, "A#2 to open beside A");
        var a2 = restoredA.Instance;
        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        var streamB = await w.CurrentStream(w.B);
        var backup = await w.TakeBackup(w.B);
        var held = (await w.Log(w.B)).Changes.Where(c => c.Ref.Coordinates.Stream == streamB).Select(c => c.Ref.Coordinates.Sequence).Max();
        await w.Cut(a2, w.B);
        var written = new List<EntityRef>();
        for (var i = 1; i <= 2; i++)
        {
            written.Add((await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, $"offered{i}", $"Offered {i}"))).Value);
        }

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        var olderHolds = (await w.Replication(w.A)).CursorOf(streamB)?.Received;
        AssertSetup(olderHolds > held, "A#1 alone to have received what B wrote after the backup");
        await w.Cut(w.A, w.B);
        var restoredB = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restoredB.Step == RestoreStep.OpenDegraded, "B#2 to open degraded, A being out of reach");
        var b2 = restoredB.Instance;
        AssertSetup((await w.Replication(b2)).IncarnationOf(streamB.Incarnation)?.Fence == held, "B#2 to hold B's first stream retired at the backup's head");

        await w.Heal(w.A, b2);
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(w.A)).IncarnationOf(streamB.Incarnation)?.Fence == olderHolds, "A#1 to raise its fence of B's first stream to what it has received");
        await w.Heal(a2, b2);
        (await w.Handshake(b2, a2)).AssertExchange(ExchangeResult.Completed);

        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.Completed);

        var r = await w.Replication(b2);
        Assert.Equal(olderHolds, r.IncarnationOf(streamB.Incarnation)?.Fence);
        Assert.Equal(olderHolds, r.CursorOf(streamB)?.Received);
        var projects = (await w.Registers(b2)).Projects;
        Assert.All(written, p => Assert.True(projects.ContainsKey(p.Id), "I-3: B#2 takes from the older instance what lies within the fence it reported."));
        (await w.Report(b2)).AssertNoActiveAlert(AlertKind.StreamParted);
    }

    // I-10, I-3, decision 104 (2): the alert is for a stream whose incarnation the older instance does not know. Here A#1 holds B's row and knows B's first incarnation
    // as current when it asks: B#2 is restored, A#2 reports to it first, and only then does A#1 pull, its request showing more of B's first stream than B#2's fence.
    // Nothing is raised: A#1 learns in that exchange that the incarnation is retired and raises its fence, and at the next B#2 merges the fence and takes the two.
    [RuleFact("I-10", "I-3", "I-2")]
    public async Task An_older_instance_that_knows_the_incarnation_as_current_and_shows_more_than_the_fence_raises_nothing_and_is_taken_from_at_the_next_exchange()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var restoredA = await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(restoredA.Step == RestoreStep.Open, "A#2 to open beside A");
        var a2 = restoredA.Instance;
        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        var streamB = await w.CurrentStream(w.B);
        var backup = await w.TakeBackup(w.B);
        var held = (await w.Log(w.B)).Changes.Where(c => c.Ref.Coordinates.Stream == streamB).Select(c => c.Ref.Coordinates.Sequence).Max();
        await w.Cut(a2, w.B);
        var written = new List<EntityRef>();
        for (var i = 1; i <= 2; i++)
        {
            written.Add((await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, $"later{i}", $"Later {i}"))).Value);
        }

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        var olderHolds = (await w.Replication(w.A)).CursorOf(streamB)?.Received;
        AssertSetup(olderHolds > held, "A#1 alone to have received what B wrote after the backup");
        await w.Cut(w.A, w.B);
        var restoredB = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restoredB.Step == RestoreStep.OpenDegraded, "B#2 to open degraded, A being out of reach");
        var b2 = restoredB.Instance;
        AssertSetup((await w.Replication(b2)).IncarnationOf(streamB.Incarnation)?.Fence == held, "B#2 to hold B's first stream retired at the backup's head");

        await w.Heal(a2, b2);
        (await w.Handshake(b2, a2)).AssertExchange(ExchangeResult.Completed);
        await w.Heal(w.A, b2);
        AssertSetup((await w.Replication(w.A)).IncarnationOf(streamB.Incarnation)?.Fence is null, "A#1 still to know B's first incarnation as current when it asks");
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);

        (await w.Report(b2)).AssertNoActiveAlert(AlertKind.StreamParted);
        Assert.Equal(olderHolds, (await w.Replication(w.A)).IncarnationOf(streamB.Incarnation)?.Fence);

        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.Completed);

        var r = await w.Replication(b2);
        Assert.Equal(olderHolds, r.IncarnationOf(streamB.Incarnation)?.Fence);
        Assert.Equal(olderHolds, r.CursorOf(streamB)?.Received);
        var projects = (await w.Registers(b2)).Projects;
        Assert.All(written, p => Assert.True(projects.ContainsKey(p.Id), "I-3: B#2 takes from the older instance what lies within the fence it raised."));
        (await w.Report(b2)).AssertNoActiveAlert(AlertKind.StreamParted);
    }

    // I-10: not raised where the older instance holds nothing above the fence. B#2 is restored beside B; both instances of B receive three projects of A's; A is
    // restored, rejoining, from a backup taken before them, and stops before its replay, holding A's first stream retired with a fence at least as high as what B holds.
    // B#2 reports in a handshake; A#2's pull from the older B (which cannot pull from a restore in maintenance) takes nothing of A's first stream while A#2 lacks what
    // B#2 reported (decision 98), and raises nothing; A#2 then takes the three from B#2 and opens, and exchanges with the older B, both ways, still raise nothing.
    [RuleFact("I-10", "I-2")]
    public async Task The_alert_is_not_raised_where_the_older_instance_holds_nothing_above_the_fence()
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
        AssertSetup((await w.Replication(a2)).IncarnationOf(streamA.Incarnation)?.Fence >= head, "A#2 to hold A's first stream retired with a fence at or above what both instances of B hold");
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

    // ---- The report and the observed state ----------------------------------------------------------

    // I-5, decision 104: a site that has received changes of a stream whose incarnation it does not know shows no incarnation of that stream's site in its observed
    // state, since it holds no row of that site; only its exchange report gives the stream's head. C-144's history: A#1 holds B#2's stream past what the backup held,
    // and no row of site B. The report itself is not seen through the contract; it is seen in what B#3 draws from it alone: once A#2 has reported, A#1 asks B#3, and
    // B#3 raises the alert of B#2's stream from A#1's request, which is all that tells it how far A#1 has received. A#1 still shows no incarnation of B.
    [RuleFact("I-5", "I-10")]
    public async Task A_site_shows_no_incarnation_of_a_site_whose_row_it_does_not_hold_while_its_report_gives_the_head_of_a_stream_of_that_site()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await OnlyAnOlderInstanceReceivedWhatWasWrittenAfterABackup(w);
        var siteB = (await w.Replication(h.RestoredB)).Site;

        var atOlder = await w.Replication(h.OlderA);
        Assert.DoesNotContain(atOlder.Incarnations, i => i.Site == siteB);
        Assert.Null(atOlder.IncarnationOf(h.StreamB2.Incarnation));
        Assert.Equal(h.OlderHolds, atOlder.CursorOf(h.StreamB2)?.Received);

        await w.Heal(h.CurrentA, h.RestoredB);
        (await w.Pull(h.RestoredB, h.CurrentA)).AssertExchange(ExchangeResult.Completed);
        await w.Heal(h.OlderA, h.RestoredB);
        await ExchangeWithOlder(w, h, restoredAsks: false);

        await AssertParted(w, h, new Sequence(h.Received.Value + 1));
        Assert.DoesNotContain((await w.Replication(h.OlderA)).Incarnations, i => i.Site == siteB);
    }

    // ---- Setups ------------------------------------------------------------------------------------

    /// <summary>I-6 (decision 146): a completion that <paramref name="peer"/> answers gives the restore its mark, where the one before is an older instance's; it goes on replaying.</summary>
    private static async Task TakeTheMarkFrom(SpecWorld w, SiteRef restored, SiteRef peer)
    {
        (await w.Handshake(restored, peer)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(restored)).HighWaterMark.Count == 0, "the mark to be pending again");
        AssertSetup((await w.Act(new CompleteRestore(restored))).Step == RestoreStep.Replaying && (await w.Replication(restored)).HighWaterMark.Count != 0, $"{peer} to give the mark");
    }

    /// <summary>What <see cref="RestoreReceivedPastItsLoadedRows"/> leaves.</summary>
    private sealed record ReceivedHistory(SiteRef RestoredA, SiteRef RestoredB, OriginStream StreamA, Sequence Loaded, Sequence Received);

    /// <summary>
    /// A history of C-143's shape in which the restore of B receives part of A's stream before A is put back. A has never received anything of B; A writes a project; B
    /// exports a seed and is backed up. A writes a project, and a second one unless <paramref name="receivedPastTheMark"/>; B is rebuilt from the seed (B#3), stopping before its
    /// replay, its mark of A's stream at A's head. (Decision 146 (1) changed this: B#3 was restored from a backup, whose mark is pending once A#1, which gave it, is known to be an
    /// older instance. "A seed's falls, whichever instance gave it.") B#3 pulls from A the next change of A's stream, short of its mark; or,
    /// where <paramref name="receivedPastTheMark"/>, A writes one more project and B#3 pulls the whole stream, past its mark. A is put back and writes past what B#3 has received; A#2 is restored, rejoining, from a backup of A, and opens degraded, B#3 being out of reach.
    /// </summary>
    private static async Task<ReceivedHistory> RestoreReceivedPastItsLoadedRows(SpecWorld w, bool receivedPastTheMark)
    {
        var siteB = (await w.Replication(w.B)).Site;
        var streamA = await w.CurrentStream(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "seeded", "Seeded"));
        var seed = await w.ExportSeed(w.A);
        var before = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "received", "Received"));
        if (!receivedPastTheMark)
        {
            await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "unreceived", "Not received"));
        }

        var restoredB = await w.SeedFrom(seed, w.B, stop: true);
        AssertSetup(restoredB.Step == RestoreStep.Adopted, "B#3 to stop before its replay");
        var b3 = restoredB.Instance;
        var loaded = (await w.Replication(b3)).CursorOf(streamA)?.Received ?? Sequence.Zero;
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

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}.");
}
