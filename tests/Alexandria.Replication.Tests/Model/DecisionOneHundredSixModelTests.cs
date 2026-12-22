using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P1A_0.SeedOverWaitingChangeTests;

namespace Alexandria.Replication.Tests.Model;

// The model's tests of decision 106 at the edges the tests of C-145 to C-148 do not reach (I-7, D-10, I-10): the change that waits may be of any stream, not only of the
// seed's own site; only the exporter's current incarnation names it; a change that waits for an entity a buffered purge names keeps the seed in replay; what lies above
// a mark neither keeps the seed closed nor is reported at its opening; and a restore from a backup of a seed that opened so is a restore. They run against whichever
// implementation the run selects; those that need a seed to open over a waiting change wait with C-145 or C-148 on the pending list.
public sealed class DecisionOneHundredSixModelTests
{
    private static readonly TimeSpan PastTheBound = TimeSpan.FromHours(25);

    // I-7: "every change at or below a mark", of whatever stream. A's first instance updates a page of B's, and B receives the update. A#2 is restored from a backup taken
    // before it received the page, B being out of reach, and then pulls A's first stream alone from B: the update waits for the page, whose stream it does not pull.
    // B#1 is lost, and B is seeded from A#2: the update, of the exporter's own earlier stream, waits at B#2 too. The seed opens and reports it, naming A as its origin.
    [RuleFact("I-7", "D-10")]
    public async Task A_seed_opens_over_a_waiting_change_of_the_exporters_own_earlier_stream()
    {
        WaitFor("C-145"); // The product does not open the seed.
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "P"))).Value;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var backup = await w.TakeBackup(w.A);
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Missing", "Lost with B's first instance"))).Value.Page;
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        var update = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "Waits" })).Last();
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, "A#2 to open degraded, B being out of reach");
        var a2 = restored.Instance;
        await w.Heal(a2, w.B);
        await w.PullThrough(a2, w.B, update);
        (await w.Replication(a2)).AssertBufferHolds(update, BufferReason.MissingDependencies);

        var seeded = await w.SeedFrom(a2, w.B);

        Assert.Equal(RestoreStep.Open, seeded.Step);
        (await w.Replication(seeded.Instance)).AssertBufferHolds(update, BufferReason.MissingDependencies);
        var lost = Assert.Single((await w.Report(seeded.Instance)).AssertAlertActive(AlertKind.LostHistory));
        Assert.Equal(siteA, lost.Origin);
        Assert.Equal([update.Id], lost.Changes.Select(c => c.Id));
        Assert.Equal([page], lost.Subjects);
    }

    // I-7: "one that the exporter's current incarnation says it holds". B#2 is seeded from A#2 and replays; before it is completed A#3 is restored beside A#2 from a backup
    // that holds nothing of the update, and a handshake shows A#3 to B#2 as A's current incarnation. A#3 names nothing. The mark stays where B#2 has received (I-7), and
    // B#2 stays in replay, also after A#2, an older instance now, has named the change again.
    [RuleFact("I-7", "I-10")]
    public async Task What_an_older_instance_of_the_exporter_names_as_waiting_does_not_open_the_seed()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await PeerWaitsForWhatNoInstanceServes(w);
        var b2 = await SeedAndReplay(w, h);
        await w.Elapse(TimeSpan.FromMinutes(5));
        var restored = await w.Restore(new RestoreBackup(h.BackupA) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"A#3 to open degraded, B being out of reach: {restored.Step}");
        await w.Heal(restored.Instance, b2);

        (await w.Handshake(b2, restored.Instance)).AssertExchange(ExchangeResult.Completed);

        var state = await w.Replication(b2);
        AssertSetup(state.IncarnationOf(restored.Incarnation!.Value)?.IsCurrent == true, "B#2 to know A#3 as A's current incarnation");
        Assert.Equal(h.Last.Coordinates.Sequence, state.HighWaterMark[h.StreamB]);
        state.AssertBufferHolds(h.Waiting, BufferReason.MissingDependencies);
        await AssertStaysInReplay(w, b2);
        (await w.Pull(b2, h.Peer)).AssertExchange(ExchangeResult.Completed);
        await AssertStaysInReplay(w, b2);
    }

    // I-7, D-10: "for no entity that a buffered purge names". After B#2 is loaded, its mark captured, B#1 expunges the page, and neither A#2's build nor B#2's knows a
    // purge of a page. The purge lies above B#2's mark and waits as unknown at both; the update below the mark waits for the page the purge names. A#2 names the update,
    // whose buffer reason stays the missing dependency, and B#2 stays in replay. Once both run a build that knows the purge it settles the update, and B#2 opens as any
    // seed whose marks are reached.
    [RuleFact("I-7", "D-10", "D-2")]
    public async Task A_seed_at_which_the_change_waits_for_an_entity_a_buffered_purge_names_stays_in_replay()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await PeerWaitsForWhatNoInstanceServes(w);
        var b2 = (await w.SeedFrom(h.Peer, w.B, stop: true)).Instance;
        await w.StartInstance(w.B);
        var purge = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(h.Missing), "removed"))).Changes[0];
        await w.SetBuild(h.Peer, Builds.Unknown(EntityKind.Page, OperationKind.Purge));
        await w.SetBuild(b2, Builds.Unknown(EntityKind.Page, OperationKind.Purge));
        await w.PullThrough(h.Peer, w.B, purge);
        await w.StopInstance(w.B);
        (await w.Pull(b2, h.Peer)).AssertExchange(ExchangeResult.Completed);
        foreach (var instance in new[] { h.Peer, b2 })
        {
            var state = await w.Replication(instance);
            state.AssertBufferHolds(h.Waiting, BufferReason.MissingDependencies);
            state.AssertBufferHolds(purge, BufferReason.UnknownOperation);
        }

        var mark = (await w.Replication(b2)).HighWaterMark[h.StreamB];
        AssertSetup(mark == h.Last.Coordinates.Sequence && mark < purge.Coordinates.Sequence, "the purge to lie above the mark");

        await AssertStaysInReplay(w, b2);

        await w.SetBuild(h.Peer, SiteBuild.Current);
        await w.SetBuild(b2, SiteBuild.Current);
        (await w.Pull(b2, h.Peer)).AssertExchange(ExchangeResult.Completed);
        (await w.Replication(b2)).AssertBufferEmpty();
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(b2))).Step);
        (await w.Report(b2)).AssertNoActiveAlert(AlertKind.LostHistory);
    }

    // I-7: only what lies at or below a mark is judged. After B#2 is loaded, B#1 writes a second update with its clock two hours ahead, which A#2 and B#2 both defer for
    // skew, above the mark; A#2 does not name it. B#2 opens over the first, and reports that one alone as lost history.
    [RuleFact("I-7", "D-10")]
    public async Task A_change_above_the_mark_neither_keeps_the_seed_in_replay_nor_is_reported_at_its_opening()
    {
        WaitFor("C-145"); // The product does not open the seed.
        await using var w = await SpecWorld.TwoSites();
        var h = await PeerWaitsForWhatNoInstanceServes(w);
        var b2 = (await w.SeedFrom(h.Peer, w.B, stop: true)).Instance;
        await w.StartInstance(w.B);
        await w.Skew(w.B, TimeSpan.FromHours(2));
        var above = (await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, h.Missing) { Title = "Above the mark" })).Last();
        await w.PullThrough(h.Peer, w.B, above);
        await w.StopInstance(w.B);
        (await w.Pull(b2, h.Peer)).AssertExchange(ExchangeResult.Completed);
        var state = await w.Replication(b2);
        state.AssertBufferHolds(above, BufferReason.ClockSkew);
        AssertSetup(state.HighWaterMark[h.StreamB] < above.Coordinates.Sequence, "the second update to lie above the mark");

        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(b2))).Step);

        AssertLostHistory(await w.Report(b2), h);
    }

    // I-7, D-10: "A restore that is not a seed never opens so: it is reported and seeded", and it "is reported as any other site is", at the bound. B#2 is seeded and opens
    // over the update; B#3 is restored, rejoining, from a backup of B#2, which holds the update in its buffer. B#3 stays in replay, though A#2 names the update, and
    // reports it once the bound has passed.
    [RuleFact("I-7", "D-10")]
    public async Task A_restore_from_a_backup_of_a_seed_that_opened_over_the_change_does_not_open()
    {
        WaitFor("C-148"); // The product does not open the seed the backup is taken of.
        await using var w = await SpecWorld.TwoSites();
        var h = await PeerWaitsForWhatNoInstanceServes(w);
        var seeded = await w.SeedFrom(h.Peer, w.B);
        AssertSetup(seeded.Step == RestoreStep.Open, $"the seed to open: {seeded.Step}");

        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(seeded.Instance)) { Rejoin = true });

        Assert.Equal(RestoreStep.Replaying, restored.Step);
        (await w.Replication(restored.Instance)).AssertBufferHolds(h.Waiting, BufferReason.MissingDependencies);
        await AssertStaysInReplay(w, restored.Instance);
        (await w.Report(restored.Instance)).AssertNoActiveAlert(AlertKind.LostHistory);
        await w.Elapse(PastTheBound);
        AssertLostHistory(await w.Report(restored.Instance), h);
        await AssertStaysInReplay(w, restored.Instance);
    }

    /// <summary>Skips the test while the case is on the pending list: the product does not yet do what it needs.</summary>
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
