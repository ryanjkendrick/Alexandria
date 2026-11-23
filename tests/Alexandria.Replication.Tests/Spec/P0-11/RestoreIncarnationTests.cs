using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_11;

// Rules I-1 (every restore and every seed is a new incarnation), I-4 (retired is final), I-5 (the
// fixed evaluation order) and I-6 (a restore merges before it adopts).
// Cases: C-007 (I-1, I-4, I-5): one backup restored twice in turn and twice at once, and, as a rule
// test of I-1, one seed export loaded twice. C-008 (I-4, I-5, I-6): a second restore on a slow clock
// with the peer in reach and out of reach, and, as a rule test of I-6, an isolated restore that
// could not reach the peer, enabled later, and a restore whose peer refuses it as not registered,
// which it treats as a peer it cannot reach.
//
// Before P0-12 convergence is asserted on registers, between the peer and the instance that
// holds the current incarnation. An instance that fenced itself is not compared: I-8 says it stops
// writing, not whether it goes on applying what it pulls.
public sealed class RestoreIncarnationTests
{
    // ---- C-007 -------------------------------------------------------------------------------

    [CaseFact("C-007", "I-1", "I-4", "I-5")]
    public async Task C007_one_backup_restored_twice_gives_two_new_incarnations_of_which_only_the_later_is_current_and_the_others_are_fenced_at_what_the_peer_received()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var original = (await w.Replication(w.A)).CurrentIncarnation;
        var backup = await w.TakeBackup(w.A);
        var afterBackup = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "after the backup" })).Last();
        await w.Settle();

        var first = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        Assert.Equal(RestoreStep.Open, first.Step);
        await w.Settle();
        var fromFirst = (await w.ActAssertCommitted(new UpdatePage(first.Instance, w.Admin, page) { Position = "from the first restore" })).Last();
        await w.Settle();

        // With ReplaceInstance (the default) the most recent instance of A, the first restore, is
        // stopped; B has taken everything it wrote.
        var second = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        Assert.Equal(RestoreStep.Open, second.Step);
        await w.Settle();

        var firstIncarnation = (await w.Replication(first.Instance)).CurrentIncarnation;
        var secondIncarnation = (await w.Replication(second.Instance)).CurrentIncarnation;
        Assert.Equal(firstIncarnation, first.Incarnation);
        Assert.Equal(secondIncarnation, second.Incarnation);
        Assert.NotEqual(original, firstIncarnation);
        Assert.NotEqual(original, secondIncarnation);
        Assert.NotEqual(firstIncarnation, secondIncarnation);

        // I-1: each new incarnation's first change has sequence 1.
        await AssertStreamStartsAtOne(w, first.Instance, new OriginStream(siteA, firstIncarnation));
        await AssertStreamStartsAtOne(w, second.Instance, new OriginStream(siteA, secondIncarnation));

        // The peer received A's stream through afterBackup and the first restore's through
        // fromFirst; each retired incarnation is fenced at what the peer received of it.
        var atB = await w.Replication(w.B);
        Assert.Equal(afterBackup.Coordinates.Sequence, atB.CursorOf(new OriginStream(siteA, original))?.Received);
        Assert.Equal(fromFirst.Coordinates.Sequence, atB.CursorOf(new OriginStream(siteA, firstIncarnation))?.Received);
        foreach (var observer in new[] { w.B, second.Instance })
        {
            var r = await w.Replication(observer);
            Assert.Equal(secondIncarnation, Assert.Single(r.Incarnations, i => i.Site == siteA && i.IsCurrent).Incarnation);
            AssertRetired(r, original, afterBackup.Coordinates.Sequence, observer);
            AssertRetired(r, firstIncarnation, fromFirst.Coordinates.Sequence, observer);
        }

        var registers = (await w.Registers(second.Instance)).Pages[page.Id];
        Assert.Equal(new Register<string>("after the backup", afterBackup.Hlc), registers.Title);
        Assert.Equal(new Register<string>("from the first restore", fromFirst.Hlc), registers.Position);
        await w.AssertRegistersEqual(second.Instance, w.B);
    }

    // Both restores stop before their replay, so neither adoption is known to B when the other
    // reads B's incarnations. Each runs on a machine of its own, one or two seconds ahead of world
    // time: within the skew bound of the backup's last HLC, so T-5 accepts the time at once, and the
    // one two seconds ahead stamps the higher adoption HLC (T-3). The theory runs both outcomes:
    // the later restore winning, and the earlier one.
    //
    // A pull request announces the puller's incarnation. The restore with the lower adoption HLC
    // completes first, so B takes it as current; when the higher one completes, B retires the lower
    // with a fence of zero, what B has received of it. The lower instance does not know yet: its
    // write commits, and in the settle it learns, fences itself at what it wrote and reports that
    // fence, so the peer takes everything it wrote (I-8). The other order of completion is the
    // next test.
    [CaseTheory("C-007", "I-1", "I-4", "I-5")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C007_two_restores_of_one_backup_at_once_end_with_exactly_one_current_incarnation_the_higher_and_the_peer_takes_everything_the_other_wrote(bool laterRestoreWins)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var original = (await w.Replication(w.A)).CurrentIncarnation;
        var backup = await w.TakeBackup(w.A);
        var (first, firstIncarnation, second, secondIncarnation) = await RestoreTwiceAtOnceAssertAdopted(
            w,
            backup,
            original,
            firstAhead: TimeSpan.FromSeconds(laterRestoreWins ? 1 : 2),
            secondAhead: TimeSpan.FromSeconds(laterRestoreWins ? 2 : 1),
            firstIsHigher: !laterRestoreWins);
        var (winner, winnerIncarnation) = laterRestoreWins ? (second, secondIncarnation) : (first, firstIncarnation);
        var (loser, loserIncarnation) = laterRestoreWins ? (first, firstIncarnation) : (second, secondIncarnation);

        await w.CompleteAssertOpen(loser, w.B);
        await w.CompleteAssertOpen(winner, w.B);

        var fromLoser = (await w.ActAssertCommitted(new UpdatePage(loser, w.Admin, page) { Title = "from the losing restore" })).Last();
        var fromWinner = (await w.ActAssertCommitted(new UpdatePage(winner, w.Admin, page) { Position = "from the winning restore" })).Last();
        Assert.Equal(new OriginStream(siteA, loserIncarnation), fromLoser.Coordinates.Stream);
        Assert.Equal(new OriginStream(siteA, winnerIncarnation), fromWinner.Coordinates.Stream);
        await w.Settle();

        foreach (var observer in new[] { w.B, winner })
        {
            var r = await w.Replication(observer);
            Assert.Equal(winnerIncarnation, Assert.Single(r.Incarnations, i => i.Site == siteA && i.IsCurrent).Incarnation);
        }

        Assert.False(Assert.IsType<KnownIncarnation>((await w.Replication(loser)).IncarnationOf(loserIncarnation)).IsCurrent);

        // The losing instance and the original one each learned in an exchange that they are
        // retired, stopped writing, and are fenced at what they wrote, and the peer received each
        // stream up to that fence. B was seeded from A, so its log starts where the seed did: the
        // original stream is checked by B's received cursor, the loser's whole stream by the logs.
        var atB = await w.Replication(w.B);
        foreach (var (instance, incarnation) in new[] { (loser, loserIncarnation), (w.A, original) })
        {
            var r = await w.Replication(instance);
            Assert.Equal(ReadOnlyReason.IncarnationRetired, r.ReadOnly);
            (await w.Report(instance)).AssertAlertActive(AlertKind.SelfFenced);
            var stream = new OriginStream(siteA, incarnation);
            var head = (await w.Log(instance)).Changes
                .Where(c => c.Envelope.Coordinates.Stream == stream)
                .Max(c => c.Envelope.Coordinates.Sequence);
            Assert.Equal(head, r.IncarnationOf(incarnation)?.Fence);
            Assert.Equal(head, atB.IncarnationOf(incarnation)?.Fence);
            Assert.Equal(head, atB.CursorOf(stream)?.Received);
        }

        Assert.Equal(fromLoser.Coordinates.Sequence, atB.IncarnationOf(loserIncarnation)?.Fence);
        var loserStream = (await w.Log(loser)).Changes
            .Where(c => c.Envelope.Coordinates.Stream == new OriginStream(siteA, loserIncarnation))
            .Select(c => c.Ref.Id)
            .ToList();
        var logB = (await w.Log(w.B)).Changes.Select(c => c.Ref.Id).ToHashSet();
        var logWinner = (await w.Log(winner)).Changes.Select(c => c.Ref.Id).ToHashSet();
        Assert.All(loserStream, id => Assert.Contains(id, logB));
        Assert.All(loserStream, id => Assert.Contains(id, logWinner));
        (await w.Disposition(w.B, fromLoser)).AssertDisposition(ChangeDisposition.Applied, "the losing restore's write at B");
        (await w.Disposition(winner, fromLoser)).AssertDisposition(ChangeDisposition.Applied, "the losing restore's write at the winner");

        await AssertStreamStartsAtOne(w, winner, new OriginStream(siteA, winnerIncarnation));
        await AssertStreamStartsAtOne(w, loser, new OriginStream(siteA, loserIncarnation));
        await w.AssertRegistersEqual(winner, w.B);
    }

    // The other order of completion: the restore with the higher adoption HLC completes first and B
    // takes it as current. The other's replay pull announces its incarnation, which B retires at
    // once (I-5) with a fence of zero, what B has received of it, and the answer tells the puller,
    // which fences itself at what it wrote (I-8). A restore retired during its replay does not open:
    // it stays at Replaying, refused as retired, and says so again when asked again.
    [CaseFact("C-007", "I-1", "I-4", "I-5")]
    public async Task C007_of_two_restores_of_one_backup_the_lower_completing_second_learns_in_its_replay_that_it_is_retired_and_does_not_open()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var original = (await w.Replication(w.A)).CurrentIncarnation;
        var backup = await w.TakeBackup(w.A);
        var (higher, higherIncarnation, lower, lowerIncarnation) = await RestoreTwiceAtOnceAssertAdopted(
            w, backup, original, firstAhead: TimeSpan.FromSeconds(2), secondAhead: TimeSpan.FromSeconds(1), firstIsHigher: true);

        await w.CompleteAssertOpen(higher, w.B);
        (await w.Pull(lower, w.B)).AssertExchange(ExchangeResult.Completed).AssertPullerFenced();
        var completed = await w.Act(new CompleteRestore(lower));
        var again = await w.Act(new CompleteRestore(lower));

        var retired = new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.IncarnationRetired };
        foreach (var report in new[] { completed, again })
        {
            Assert.Equal(RestoreStep.Replaying, report.Step);
            Assert.Equal(retired, report.Refusal);
        }

        var atLower = await w.Replication(lower);
        Assert.Equal(ReadOnlyReason.IncarnationRetired, atLower.ReadOnly);
        (await w.Report(lower)).AssertAlertActive(AlertKind.SelfFenced);
        var head = (await w.Log(lower)).Changes
            .Where(c => c.Envelope.Coordinates.Stream == new OriginStream(siteA, lowerIncarnation))
            .Max(c => c.Envelope.Coordinates.Sequence);
        AssertRetired(atLower, lowerIncarnation, head, lower);

        var atB = await w.Replication(w.B);
        Assert.Equal(higherIncarnation, Assert.Single(atB.Incarnations, i => i.Site == siteA && i.IsCurrent).Incarnation);
        AssertRetired(atB, lowerIncarnation, Sequence.Zero, w.B);
    }

    // I-1 says every seed is a new incarnation, with an identifier that is random and not derived
    // from what was loaded: one export loaded twice gives two.
    [CaseFact("C-007", "I-1", "I-4", "I-5")]
    public async Task C007_one_seed_export_loaded_twice_gives_two_new_incarnations_of_which_only_the_later_is_current()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var original = (await w.Replication(w.B)).CurrentIncarnation;
        var beforeExport = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "before", "Before the export"))).Last();
        await w.Settle();
        var export = await w.ExportSeed(w.A);

        var first = await w.SeedFrom(export, w.B);
        Assert.Equal(RestoreStep.Open, first.Step);
        await w.Settle();
        var fromFirst = await w.ActAssertCommitted(new CreateProject(first.Instance, w.Admin, "first", "From the first seed"));
        await w.Settle();
        var second = await w.SeedFrom(export, first.Instance);
        Assert.Equal(RestoreStep.Open, second.Step);
        await w.Settle();

        var firstIncarnation = (await w.Replication(first.Instance)).CurrentIncarnation;
        var secondIncarnation = (await w.Replication(second.Instance)).CurrentIncarnation;
        Assert.NotEqual(original, firstIncarnation);
        Assert.NotEqual(original, secondIncarnation);
        Assert.NotEqual(firstIncarnation, secondIncarnation);
        await AssertStreamStartsAtOne(w, first.Instance, new OriginStream(siteB, firstIncarnation));
        await AssertStreamStartsAtOne(w, second.Instance, new OriginStream(siteB, secondIncarnation));

        foreach (var observer in new[] { w.A, second.Instance })
        {
            var r = await w.Replication(observer);
            Assert.Equal(secondIncarnation, Assert.Single(r.Incarnations, i => i.Site == siteB && i.IsCurrent).Incarnation);
            AssertRetired(r, original, beforeExport.Coordinates.Sequence, observer);
            AssertRetired(r, firstIncarnation, fromFirst.Last().Coordinates.Sequence, observer);
        }

        Assert.True((await w.Registers(second.Instance)).Projects.ContainsKey(fromFirst.Value.Id), "The write of the first seeded instance reaches the second through the peer.");
        await w.AssertRegistersEqual(w.A, second.Instance);
    }

    // ---- C-008 -------------------------------------------------------------------------------

    // Ten minutes pass between the backup and the first restore, so the first restore adopts ten
    // minutes after the backup's last HLC. The second restore's machine is an hour behind world
    // time: without I-6 it would adopt at the backup's last HLC, below the first; with I-6 it
    // merges the first's adoption HLC, which B reports, and adopts above it.
    [CaseFact("C-008", "I-4", "I-5", "I-6")]
    public async Task C008_a_second_restore_on_a_slow_clock_that_reaches_the_peer_adopts_above_the_first_retires_it_and_is_the_one_current_incarnation()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var backup = await w.TakeBackup(w.A);
        await w.Elapse(TimeSpan.FromMinutes(10));

        var first = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        Assert.Equal(RestoreStep.Open, first.Step);
        await w.Settle();
        var firstIncarnation = (await w.Replication(first.Instance)).CurrentIncarnation;
        var firstHlc = Assert.NotNull(Assert.IsType<KnownIncarnation>((await w.Replication(first.Instance)).IncarnationOf(firstIncarnation)).AdoptionHlc);
        var written = (await w.ActAssertCommitted(new UpdatePage(first.Instance, w.Admin, page) { Title = "from the first restore" })).Last();
        var receivedOfFirst = Assert.IsType<StreamCursor>((await w.Replication(w.B)).CursorOf(new OriginStream(siteA, firstIncarnation))).Received;
        Assert.True(receivedOfFirst < written.Coordinates.Sequence, "B has not pulled the first restore's last write when the second restore reads B's incarnations.");

        var second = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, WallClockOffset = TimeSpan.FromHours(-1) });

        Assert.Equal(RestoreStep.Open, second.Step);
        var atSecond = await w.Replication(second.Instance);
        var secondIncarnation = atSecond.CurrentIncarnation;
        var secondHlc = Assert.NotNull(Assert.IsType<KnownIncarnation>(atSecond.IncarnationOf(secondIncarnation)).AdoptionHlc);
        Assert.True(secondHlc > firstHlc, "I-6: a restore that reaches the peer merges the adoption HLCs the peer reports before it adopts, so a slow clock adopts above them.");
        AssertRetired(atSecond, firstIncarnation, receivedOfFirst, second.Instance);

        await w.Settle();

        foreach (var observer in new[] { w.B, second.Instance })
        {
            var r = await w.Replication(observer);
            Assert.Equal(secondIncarnation, Assert.Single(r.Incarnations, i => i.Site == siteA && i.IsCurrent).Incarnation);
            AssertRetired(r, firstIncarnation, written.Coordinates.Sequence, observer);
        }

        Assert.Equal(ReadOnlyReason.IncarnationRetired, (await w.Replication(first.Instance)).ReadOnly);
        (await w.Report(first.Instance)).AssertAlertActive(AlertKind.SelfFenced);
        (await w.Disposition(w.B, written)).AssertDisposition(ChangeDisposition.Applied, "the first restore's last write at B");
        (await w.Disposition(second.Instance, written)).AssertDisposition(ChangeDisposition.Applied, "the first restore's last write at the second restore");
        Assert.Equal(new Register<string>("from the first restore", written.Hlc), (await w.Registers(second.Instance)).Pages[page.Id].Title);
        await w.AssertRegistersEqual(second.Instance, w.B);
    }

    // The same, with the peer out of reach when the second restore adopts: it cannot merge, so its
    // adoption HLC (the backup's last HLC, its clock being an hour behind) is below the first's, and
    // it loses the contest when it reconnects (I-5). Its incarnation is then retired for good (I-4),
    // and what it wrote while degraded is kept (I-8).
    [CaseFact("C-008", "I-4", "I-5", "I-6")]
    public async Task C008_a_second_restore_on_a_slow_clock_out_of_reach_adopts_below_the_first_loses_the_contest_and_keeps_what_it_wrote_while_degraded()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (project, _, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var q = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Q", "Text"))).Value.Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var backup = await w.TakeBackup(w.A);
        await w.Elapse(TimeSpan.FromMinutes(10));
        var first = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        Assert.Equal(RestoreStep.Open, first.Step);
        await w.Settle();
        var firstIncarnation = (await w.Replication(first.Instance)).CurrentIncarnation;
        var firstHlc = Assert.NotNull(Assert.IsType<KnownIncarnation>((await w.Replication(first.Instance)).IncarnationOf(firstIncarnation)).AdoptionHlc);

        // The second restore takes the links of A, the instance the backup was taken from.
        await w.Cut(first.Instance, w.B);
        await w.Cut(w.A, w.B);
        var second = await w.Restore(new RestoreBackup(backup)
        {
            Rejoin = true,
            ReplaceInstance = false,
            WallClockOffset = TimeSpan.FromHours(-1),
            OpenDegradedIfUnreachable = true,
        });

        Assert.Equal(RestoreStep.OpenDegraded, second.Step);
        var atSecond = await w.Replication(second.Instance);
        var secondIncarnation = atSecond.CurrentIncarnation;
        var secondHlc = Assert.NotNull(Assert.IsType<KnownIncarnation>(atSecond.IncarnationOf(secondIncarnation)).AdoptionHlc);
        Assert.Null(atSecond.IncarnationOf(firstIncarnation));
        Assert.True(secondHlc < firstHlc, "Out of reach, the second restore merged nothing and adopted at its own HLC, below the first's.");
        var degraded = (await w.ActAssertCommitted(new UpdatePage(second.Instance, w.Admin, q) { Title = "degraded" })).Last();

        await w.Heal(first.Instance, w.B);
        await w.Heal(second.Instance, w.B);
        await w.Settle();

        foreach (var observer in new[] { w.B, first.Instance })
        {
            var r = await w.Replication(observer);
            Assert.Equal(firstIncarnation, Assert.Single(r.Incarnations, i => i.Site == siteA && i.IsCurrent).Incarnation);
            AssertRetired(r, secondIncarnation, degraded.Coordinates.Sequence, observer);
        }

        var loser = await w.Replication(second.Instance);
        Assert.False(Assert.IsType<KnownIncarnation>(loser.IncarnationOf(secondIncarnation)).IsCurrent);
        Assert.Equal(degraded.Coordinates.Sequence, loser.IncarnationOf(secondIncarnation)?.Fence);
        Assert.Equal(ReadOnlyReason.IncarnationRetired, loser.ReadOnly);
        (await w.Report(second.Instance)).AssertAlertActive(AlertKind.SelfFenced);
        (await w.Act(new UpdatePage(second.Instance, w.Admin, q) { Title = "after it lost" }))
            .AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.IncarnationRetired);

        (await w.Disposition(w.B, degraded)).AssertDisposition(ChangeDisposition.Applied, "the degraded write at B");
        (await w.Disposition(first.Instance, degraded)).AssertDisposition(ChangeDisposition.Applied, "the degraded write at the first restore");
        foreach (var site in new[] { w.B, first.Instance })
        {
            Assert.Equal(new Register<string>("degraded", degraded.Hlc), (await w.Registers(site)).Pages[q.Id].Title);
        }

        await w.AssertRegistersEqual(first.Instance, w.B);
    }

    // An isolated restore that could not reach the peer adopted without merging its HLCs. When
    // replication is enabled and the peer holds an incarnation of this site with a higher adoption
    // HLC, the site adopts afresh, with the peer's HLCs merged (I-6), which retires the isolated
    // incarnation at its own counter, so that what was written while isolated travels as a retired
    // stream (the contract's EnableReplication and the restore state machine of the backup
    // document).
    [CaseFact("C-008", "I-5", "I-6")]
    public async Task C008_enabling_replication_after_an_isolated_restore_out_of_reach_adopts_afresh_above_the_peer_and_keeps_what_was_written_while_isolated()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var backup = await w.TakeBackup(w.A);
        await w.Elapse(TimeSpan.FromMinutes(10));
        var first = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        Assert.Equal(RestoreStep.Open, first.Step);
        await w.Settle();
        var firstIncarnation = (await w.Replication(first.Instance)).CurrentIncarnation;
        var firstHlc = Assert.NotNull(Assert.IsType<KnownIncarnation>((await w.Replication(first.Instance)).IncarnationOf(firstIncarnation)).AdoptionHlc);

        await w.Cut(w.A, w.B);
        var isolated = await w.Restore(new RestoreBackup(backup) { ReplaceInstance = false, WallClockOffset = TimeSpan.FromHours(-1) });
        Assert.Equal(RestoreStep.OpenIsolated, isolated.Step);
        var isolatedIncarnation = (await w.Replication(isolated.Instance)).CurrentIncarnation;
        var isolatedHlc = Assert.NotNull(Assert.IsType<KnownIncarnation>((await w.Replication(isolated.Instance)).IncarnationOf(isolatedIncarnation)).AdoptionHlc);
        Assert.True(isolatedHlc < firstHlc, "Out of reach, the isolated restore adopted at its own HLC, below the first restore's.");
        var whileIsolated = (await w.ActAssertCommitted(new UpdatePage(isolated.Instance, w.Admin, page) { Title = "written while isolated" })).Last();
        Assert.Equal(isolatedIncarnation, whileIsolated.Coordinates.Incarnation);

        await w.Heal(isolated.Instance, w.B);
        var enabled = await w.Act(new EnableReplication(isolated.Instance));

        Assert.Equal(RestoreStep.Open, enabled.Step);
        var afterEnable = await w.Replication(isolated.Instance);
        var freshIncarnation = afterEnable.CurrentIncarnation;
        Assert.NotEqual(isolatedIncarnation, freshIncarnation);
        Assert.NotEqual(firstIncarnation, freshIncarnation);
        Assert.Equal(freshIncarnation, enabled.Incarnation);
        var freshHlc = Assert.NotNull(Assert.IsType<KnownIncarnation>(afterEnable.IncarnationOf(freshIncarnation)).AdoptionHlc);
        Assert.True(freshHlc > firstHlc, "I-6: the fresh adoption merges the adoption HLCs the peer reports first.");
        AssertRetired(afterEnable, isolatedIncarnation, whileIsolated.Coordinates.Sequence, isolated.Instance);

        await w.Settle();

        foreach (var observer in new[] { w.B, isolated.Instance })
        {
            var r = await w.Replication(observer);
            Assert.Equal(freshIncarnation, Assert.Single(r.Incarnations, i => i.Site == siteA && i.IsCurrent).Incarnation);
            AssertRetired(r, isolatedIncarnation, whileIsolated.Coordinates.Sequence, observer);
            Assert.False(Assert.IsType<KnownIncarnation>(r.IncarnationOf(firstIncarnation)).IsCurrent);
        }

        Assert.Equal(ReadOnlyReason.IncarnationRetired, (await w.Replication(first.Instance)).ReadOnly);
        (await w.Disposition(w.B, whileIsolated)).AssertDisposition(ChangeDisposition.Applied, "the write made while isolated, at B");
        var afterwards = (await w.ActAssertCommitted(new UpdatePage(isolated.Instance, w.Admin, page) { Position = "after enabling" })).Last();
        Assert.Equal(freshIncarnation, afterwards.Coordinates.Incarnation);
        await w.Settle();
        await w.AssertRegistersEqual(isolated.Instance, w.B);
    }

    // A world built without registrations: A never registers B, so A refuses every request of B
    // as not registered (K-4); B was seeded from A, and loading the seed registered A at B, so B
    // answers A. The restoring site must be one its peer never registered: B, restored against A.
    //
    // 1. B writes a project (its first incarnation's head, h) and is backed up. Nothing has been
    //    exchanged: the world's own build made only the read-only call, which A refused.
    // 2. The restore replaces B and keeps its machine, so its wall clock is world time. Adoption:
    //    the read-only incarnation call goes to A, which refuses it as not registered; the restore
    //    treats A as a peer it cannot reach (I-6), so it merges no HLC and knows only the backup's
    //    own counter: B's first incarnation is retired with fence h. T-5 at the adoption: the wall
    //    clock is not ahead of the last HLC the loaded rows hold (no time has passed), so the time
    //    is accepted at once (the operating system's flag is on as well). The new incarnation logs
    //    its adoption from sequence 1. With the peer out of reach and the operator's
    //    acknowledgement, it opens degraded, and it does not fence itself: nothing deregistered it.
    // 3. It writes a project under the new incarnation.
    // 4. A registers B. Settle pairs A with the restored instance (A has B registered) and the
    //    restored instance with A (its backup holds A registered). A pulls first: its request
    //    announces A's current incarnation and an empty retired map, which change nothing at B;
    //    B's answer announces its new incarnation and its retired map with B's first incarnation at
    //    h. A knew no incarnation of B before, so the new one is current and the first is retired at
    //    max(h, A's received 0) = h, and A takes both streams from the restored instance: the first
    //    up to h, the project included, and the new one. Then the restored instance pulls from A,
    //    whose answer it merges without change, and takes A's registration of B.
    [CaseFact("C-008", "I-6")]
    public async Task C008_a_restore_whose_peer_refuses_it_as_not_registered_treats_the_peer_as_out_of_reach_and_opens_degraded_without_fencing_itself()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var siteB = (await w.Replication(w.B)).Site;
        var original = (await w.Replication(w.B)).CurrentIncarnation;
        var project = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ops", "Ops"))).Last();
        var backup = await w.TakeBackup(w.B);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });

        Assert.Equal(RestoreStep.OpenDegraded, restored.Step);
        var r = await w.Replication(restored.Instance);
        Assert.Null(r.ReadOnly);
        Assert.NotEqual(original, r.CurrentIncarnation);
        AssertRetired(r, original, project.Coordinates.Sequence, restored.Instance);
        await AssertStreamStartsAtOne(w, restored.Instance, new OriginStream(siteB, r.CurrentIncarnation));
        var written = (await w.ActAssertCommitted(new CreateProject(restored.Instance, w.Admin, "after", "After the restore"))).Last();
        Assert.Equal(new OriginStream(siteB, r.CurrentIncarnation), written.Coordinates.Stream);

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await w.Settle();

        Assert.Null((await w.Replication(restored.Instance)).ReadOnly);
        var atA = await w.Replication(w.A);
        Assert.Equal(r.CurrentIncarnation, Assert.Single(atA.Incarnations, i => i.Site == siteB && i.IsCurrent).Incarnation);
        AssertRetired(atA, original, project.Coordinates.Sequence, w.A);
        (await w.Disposition(w.A, project)).AssertDisposition(ChangeDisposition.Applied, "the backed-up project at A");
        (await w.Disposition(w.A, written)).AssertDisposition(ChangeDisposition.Applied, "the restored instance's write at A");
        await w.AssertRegistersEqual(restored.Instance, w.A);
    }

    // ---- Helpers -------------------------------------------------------------------------------

    /// <summary>
    /// Two restores of one backup without replacement, each stopped before its replay, on machines
    /// the given offsets ahead of world time. Asserts that both adopted new, distinct incarnations,
    /// and that the one expected to be higher adopted at the higher HLC.
    /// </summary>
    private static async Task<(SiteRef First, IncarnationId FirstIncarnation, SiteRef Second, IncarnationId SecondIncarnation)> RestoreTwiceAtOnceAssertAdopted(
        SpecWorld w, BackupRef backup, IncarnationId original, TimeSpan firstAhead, TimeSpan secondAhead, bool firstIsHigher)
    {
        var first = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, StopBeforeReplay = true, WallClockOffset = firstAhead });
        var second = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, StopBeforeReplay = true, WallClockOffset = secondAhead });
        Assert.Equal(RestoreStep.Adopted, first.Step);
        Assert.Equal(RestoreStep.Adopted, second.Step);
        var firstIncarnation = (await w.Replication(first.Instance)).CurrentIncarnation;
        var secondIncarnation = (await w.Replication(second.Instance)).CurrentIncarnation;
        Assert.NotEqual(firstIncarnation, secondIncarnation);
        Assert.NotEqual(original, firstIncarnation);
        Assert.NotEqual(original, secondIncarnation);
        var firstHlc = Assert.NotNull(Assert.IsType<KnownIncarnation>((await w.Replication(first.Instance)).IncarnationOf(firstIncarnation)).AdoptionHlc);
        var secondHlc = Assert.NotNull(Assert.IsType<KnownIncarnation>((await w.Replication(second.Instance)).IncarnationOf(secondIncarnation)).AdoptionHlc);
        Assert.True(
            firstIsHigher ? firstHlc > secondHlc : secondHlc > firstHlc,
            "The restore whose clock is two seconds ahead adopts at the higher HLC (T-3), which is the outcome the test sets out to exercise.");
        return (first.Instance, firstIncarnation, second.Instance, secondIncarnation);
    }


    private static void AssertRetired(ReplicationState replication, IncarnationId incarnation, Sequence fence, SiteRef observer)
    {
        var known = Assert.IsType<KnownIncarnation>(replication.IncarnationOf(incarnation));
        Assert.False(known.IsCurrent, $"I-4: {incarnation} is retired at {observer} and is never current.");
        Assert.Equal(fence, known.Fence);
    }

    // I-1: the first change of an incarnation has sequence 1, and the stream runs on without a gap.
    private static async Task AssertStreamStartsAtOne(SpecWorld w, SiteRef instance, OriginStream stream)
    {
        var sequences = (await w.Log(instance)).Changes
            .Where(c => c.Envelope.Coordinates.Stream == stream)
            .Select(c => c.Envelope.Coordinates.Sequence.Value)
            .Order()
            .ToList();
        Assert.NotEmpty(sequences);
        Assert.Equal(Enumerable.Range(1, sequences.Count).Select(i => (long)i), sequences);
    }
}
