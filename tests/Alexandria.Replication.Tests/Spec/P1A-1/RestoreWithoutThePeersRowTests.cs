using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.WithoutThePeersRowTests;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// C-161: a restore with rejoin whose loaded rows hold no `Site` row of the peer's site, but a report that the site has kept of the
// peer's current incarnation (I-7, K-1, I-5, I-10; decisions 122 and 148, point 1). A is the site restored, and has B registered
// throughout: the row that it lacks is the replicated one. B, which goes on running beside the instance that is B's current one,
// is the older instance of the peer.
public sealed class RestoreWithoutThePeersRowTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // ---- The mark --------------------------------------------------------------------------------------

    // B#2 is B's current instance and has received x, which A wrote after its backup; it answers the call of the restore. B has
    // never received x.
    // Catches: the mark lowered by whoever reports less, because without the row nobody is known to be older, or by the
    // transaction that applies the row, which judges the answer of that very exchange: the restore would open without x and say
    // nothing.
    [CaseTheory("C-161", "I-7", "K-1", "I-5", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C161_the_older_instance_lowers_no_mark_before_or_after_it_brings_the_row_and_the_restore_waits_for_what_it_asks(bool handshakeFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await MarkOfTheCurrentInstance(w);

        if (handshakeFirst)
        {
            (await w.Handshake(h.Restored, w.B)).AssertExchange(ExchangeResult.Completed);
            Assert.False(await HoldsTheRow(w, h.Restored, h.SiteB));
            Assert.Equal(h.Mark, (await w.Replication(h.Restored)).HighWaterMark);
        }

        (await w.Pull(h.Restored, w.B)).AssertExchange(ExchangeResult.Completed);

        Assert.True(await HoldsTheRow(w, h.Restored, h.SiteB));
        Assert.Equal(h.Mark, (await w.Replication(h.Restored)).HighWaterMark);
        (await w.Pull(h.Restored, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(h.Mark, (await w.Replication(h.Restored)).HighWaterMark);
        Assert.Equal((RestoreStep.Replaying, null), await Completed(w, h.Restored));

        (await w.Pull(h.Restored, h.Current)).AssertExchange(ExchangeResult.Completed);
        Assert.NotNull(await w.StoredChange(h.Restored, h.Written));
        Assert.Equal((RestoreStep.Open, null), await Completed(w, h.Restored));
    }

    /// <summary>Who brings the row, and when the current instance, put back to before it had received x, reports.</summary>
    public enum LessReported
    {
        /// <summary>The older instance has brought the row.</summary>
        AfterTheRow,

        /// <summary>The current one's own first answer brings the row.</summary>
        WithTheRow,

        /// <summary>The current one answers a handshake alone, and then the pull that brings the row.</summary>
        BeforeTheRowAndWithIt,
    }

    // Nothing that B#2 loses with the put back had reached anybody but A, which lost it too: nobody can serve x any more.
    // K-1: no answer lowers a mark until the row is held, and "a mark falls with the next report of the peer's current
    // incarnation", so that the exchange that brings the row lowers none either.
    // Catches: a mark that no report lowers once the row has come late; one that falls before, or with the row.
    [CaseTheory("C-161", "I-7", "K-1", "I-5", Phase = "1A")]
    [InlineData(LessReported.AfterTheRow)]
    [InlineData(LessReported.WithTheRow)]
    [InlineData(LessReported.BeforeTheRowAndWithIt)]
    public async Task C161_the_mark_falls_with_the_next_report_of_the_current_instance_once_the_row_is_held(LessReported when)
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await MarkOfTheCurrentInstance(w);
        await w.PutBack(h.BeforeItReceivedWhatWasWritten);
        var held = (await w.Replication(h.Restored)).CursorOf(h.Written.Coordinates.Stream)!.Received;
        AssertSetup(held < h.Written.Coordinates.Sequence, "the restore to lack what the mark asks for");

        if (when == LessReported.BeforeTheRowAndWithIt)
        {
            (await w.Handshake(h.Restored, h.Current)).AssertExchange(ExchangeResult.Completed);
            Assert.False(await HoldsTheRow(w, h.Restored, h.SiteB));
            Assert.Equal(h.Mark, (await w.Replication(h.Restored)).HighWaterMark);
        }

        (await w.Pull(h.Restored, when == LessReported.AfterTheRow ? w.B : h.Current)).AssertExchange(ExchangeResult.Completed);

        Assert.True(await HoldsTheRow(w, h.Restored, h.SiteB));
        Assert.Equal(h.Mark, (await w.Replication(h.Restored)).HighWaterMark);

        (await w.Pull(h.Restored, h.Current)).AssertExchange(ExchangeResult.Completed);

        Assert.Equal(held, (await w.Replication(h.Restored)).HighWaterMark[h.Written.Coordinates.Stream]);
        Assert.Equal((RestoreStep.Open, null), await Completed(w, h.Restored));
        (await w.Report(h.Restored)).AssertNoActiveAlert(AlertKind.GoneBack);
        await w.ActAssertCommitted(new CreateProject(h.Restored, w.Admin, "after", "After"));
    }

    private sealed record Marked(
        SiteRef Restored, SiteRef Current, SiteId SiteB, ChangeRef Written, BackupRef BeforeItReceivedWhatWasWritten, ValueMap<OriginStream, Sequence> Mark);

    /// <summary>
    /// B#2 is restored beside B and pulls from A, which keeps its report. A is backed up, and writes x, which B#2 alone receives. A#2 is
    /// restored from the backup, with B#2 answering its call, and stops before its replay: its mark of A's stream is x.
    /// </summary>
    private static async Task<Marked> MarkOfTheCurrentInstance(SpecWorld w)
    {
        var (ofB, current) = await CurrentInstanceWhoseReportIsKept(w);
        var backup = await w.TakeBackup(w.A);
        var before = await w.TakeBackup(current);
        var x = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"))).Last();
        (await w.Pull(current, w.A)).AssertExchange(ExchangeResult.Completed);
        var a2 = await RestoredAssertAdopted(w, backup, acknowledged: false);
        AssertSetup(!await HoldsTheRow(w, a2, ofB), "the restore to hold no row of B's site");
        var mark = (await w.Replication(a2)).HighWaterMark;
        Assert.Equal(x.Coordinates.Sequence, mark[x.Coordinates.Stream]);
        return new Marked(a2, current, ofB, x, before, mark);
    }

    // ---- What the older instance has pruned ------------------------------------------------------------

    /// <summary>What the older instance answers.</summary>
    public enum Asked
    {
        ByTheLoad,

        /// <summary>Whose load was refused as deregistered, or reached nobody, so that its mark is pending.</summary>
        ByACompletion,
        ByAPull,
    }

    // B has pruned the whole of its stream, its `Site` row's creation with it, so that no pull from it brings the row; B#2 serves it
    // still. The restore lacks all of it, and knows by the report it has kept that B is the older one. A completion asks whom the
    // load was pointed at, and only where the load has left the mark pending: B, which has not yet registered A again at the load.
    // That the mark is there shows that an instance has answered (K-1: that of an older one too gives it here).
    // Catches: a restore stopped for good, and to be seeded, by what the older instance has pruned, since without the row nobody is
    // known to be older; one that waits for good, with the operator's acknowledgement given, because the mark stands or because the
    // last to answer is taken for the peer.
    [CaseTheory("C-161", "I-7", "K-1", "I-10", Phase = "1A")]
    [InlineData(Asked.ByTheLoad, false)]
    [InlineData(Asked.ByTheLoad, true)]
    [InlineData(Asked.ByACompletion, false)]
    [InlineData(Asked.ByACompletion, true)]
    [InlineData(Asked.ByAPull, false)]
    [InlineData(Asked.ByAPull, true)]
    public async Task C161_what_the_older_instance_has_pruned_stops_no_restore_without_the_row_and_it_opens_degraded_on_the_acknowledgement(Asked asked, bool acknowledged)
    {
        await using var w = await SpecWorld.TwoSites();
        var (ofB, current) = await CurrentInstanceWhoseReportIsKept(w);
        var backup = await w.TakeBackup(w.A);
        await PrunedToItsHead(w, w.B);
        if (asked != Asked.ByACompletion)
        {
            await RegistersAgain(w, w.B);
        }

        await w.Cut(w.A, asked == Asked.ByAPull ? w.B : current);
        var a2 = await RestoredAssertAdopted(w, backup, acknowledged);
        AssertSetup(!await HoldsTheRow(w, a2, ofB), "the restore to hold no row of B's site");
        Assert.Equal(asked == Asked.ByACompletion, (await w.Replication(a2)).HighWaterMark.Count == 0);
        if (asked == Asked.ByACompletion)
        {
            await RegistersAgain(w, w.B);
        }
        else if (asked == Asked.ByAPull)
        {
            await w.Heal(a2, w.B);
            (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
            await AssertNotStopped(w, a2);
        }

        Assert.Equal((acknowledged ? RestoreStep.OpenDegraded : RestoreStep.Replaying, null), await Completed(w, a2));

        Assert.NotEmpty((await w.Replication(a2)).HighWaterMark);
        Assert.False(await HoldsTheRow(w, a2, ofB));
        Assert.Equal(acknowledged ? SiteMode.OpenDegraded : SiteMode.Maintenance, (await w.Replication(a2)).Mode);
        await CaughtUpFromTheCurrentInstance(w, a2, current, acknowledged);
    }

    // Here it is the other way round: B#2, the current instance, has pruned both streams of its site, the row's creation with them, and B
    // serves them still. A has heard both, B#2 alone or B after it. I-7: "An instance that the site knows to be an older one" is spared,
    // and by decision 148 (1) "what the peer's current instance has pruned stops it at that one's own handshake".
    // Catches: the check left out for every instance of the peer where the row is not held; the last that was heard taken for the
    // current one, so that the restore waits for good for changes that it will not be served.
    [CaseTheory("C-161", "I-7", "K-1", "I-5", Phase = "1A")]
    [InlineData(Asked.ByTheLoad, false)]
    [InlineData(Asked.ByTheLoad, true)]
    [InlineData(Asked.ByACompletion, false)]
    [InlineData(Asked.ByACompletion, true)]
    [InlineData(Asked.ByAPull, false)]
    [InlineData(Asked.ByAPull, true)]
    public async Task C161_what_the_current_instance_has_pruned_stops_a_restore_without_the_row_that_knows_an_older_one_too(Asked asked, bool olderHeardLast)
    {
        await using var w = await SpecWorld.TwoSites();
        var (ofB, current) = await CurrentInstanceWhoseReportIsKept(w);
        if (olderHeardLast)
        {
            (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
            AssertSetup(!await HoldsTheRow(w, w.A, ofB), "A to hold no row of B's site");
        }

        var backup = await w.TakeBackup(w.A);
        await PrunedToItsHead(w, current);
        await RegistersAgain(w, current);
        await w.Cut(w.A, w.B);
        if (asked != Asked.ByTheLoad)
        {
            await w.Cut(w.A, current);
        }

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        var a2 = restored.Instance;
        if (asked == Asked.ByTheLoad)
        {
            Assert.Equal((RestoreStep.PrunedHistory, null), (restored.Step, restored.Incarnation));
        }
        else
        {
            AssertSetup(restored.Step == RestoreStep.Adopted, $"the restore to adopt with B's site out of reach ({restored.Step})");
            await w.Heal(a2, current);
            if (asked == Asked.ByAPull)
            {
                (await w.Pull(a2, current)).AssertExchange(ExchangeResult.Completed); // I-9: a pull that the check has stopped answers so.
            }
        }

        if (asked != Asked.ByACompletion)
        {
            Assert.Equal(RestoreStep.PrunedHistory, (await w.Replication(a2)).RestoreStep);
        }

        Assert.Equal(RestoreStep.PrunedHistory, (await Completed(w, a2)).Step);
        var stopped = await w.Replication(a2);
        Assert.Equal((RestoreStep.PrunedHistory, SiteMode.Maintenance), (stopped.RestoreStep, stopped.Mode));
        Assert.False(await HoldsTheRow(w, a2, ofB));
        Assert.Equal(ofB, Assert.Single((await w.Report(a2)).AssertAlertActive(AlertKind.PrunedHistory)).Origin);
    }

    // The older instance is itself a seed here, of B's second incarnation, which received what B's first one wrote, the creation of
    // the `Site` row with it, three months after it had adopted. So it prunes its own first changes and serves the row still.
    // Catches: the restore stopped in the exchange that brings the row, judged before the merge of what was kept; or stopped by it
    // afterwards; or left waiting for good with the acknowledgement given.
    [CaseTheory("C-161", "I-7", "K-1", "I-5", "I-10", Phase = "1A")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C161_what_the_older_instance_has_pruned_stops_no_restore_in_the_pull_that_brings_the_row_either(bool acknowledged)
    {
        await using var w = await SpecWorld.TwoSites();
        var ofB = (await w.Replication(w.B)).Site;
        var seed = await w.ExportSeed(w.A);
        var withoutTheRow = await w.TakeBackup(w.A);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        var seeded = await w.SeedFrom(seed, w.B, stop: true);
        AssertSetup(seeded.Step == RestoreStep.Adopted, $"the seed to stop before its replay ({seeded.Step})");
        var older = seeded.Instance;
        var pruned = await w.CurrentStream(older);
        await w.Elapse(PastTheAge);
        await w.CompleteAssertOpen(older, w.A);
        var beside = await w.Restore(new RestoreBackup(await w.TakeBackup(older)) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(beside.Step == RestoreStep.Open, $"B's current instance to open ({beside.Step})");
        var current = beside.Instance;
        await w.ActAssertCommitted(new ConfigurePeer(older, w.Admin, w.A, PeerAction.Deregister));
        await w.RunJob(older, SiteJob.ChangeLogPruning);
        var start = (await LogStartTests.LogStartOf(w, older, pruned))?.Sequence;
        AssertSetup(start is not null && start > Sequence.Zero, "the older instance to prune what it wrote first under its own incarnation");
        await w.ActAssertCommitted(new ConfigurePeer(older, w.Admin, w.A, PeerAction.Register) { AcknowledgedPrunedChanges = start!.Value.Value });
        await w.PutBack(withoutTheRow);
        (await w.Pull(current, w.A)).AssertExchange(ExchangeResult.Completed);
        AssertSetup(!await HoldsTheRow(w, w.A, ofB), "A to hold no row of B's site");
        var a2 = await RestoredAssertAdopted(w, await w.TakeBackup(w.A), acknowledged);
        var mark = (await w.Replication(a2)).HighWaterMark;
        AssertSetup(mark[pruned] >= start, "the mark to ask for what the older instance has pruned");

        (await w.Pull(a2, older)).AssertExchange(ExchangeResult.Completed);

        await AssertNotStopped(w, a2);
        Assert.True(await HoldsTheRow(w, a2, ofB));
        Assert.Equal(mark, (await w.Replication(a2)).HighWaterMark);
        Assert.Equal((acknowledged ? RestoreStep.OpenDegraded : RestoreStep.Replaying, null), await Completed(w, a2));
        await CaughtUpFromTheCurrentInstance(w, a2, current, acknowledged);
    }

    // I-6: "A restore that holds no row of the peer's site counts no such report: there the last answer decides, and the peer is out
    // of reach where it came from an instance known so (I-7)." The mark stands throughout, given by B#2, and is not reached.
    // Catches: an older instance's answer remembered after the current one has answered; the current one's report counted, so that
    // the restore waits for it also once the older one is the last to answer.
    [CaseFact("C-161", "I-7", "K-1", "I-10", Phase = "1A")]
    public async Task C161_without_the_row_the_last_answer_decides_whether_the_peer_is_out_of_reach()
    {
        await using var w = await SpecWorld.TwoSites();
        var (ofB, current) = await CurrentInstanceWhoseReportIsKept(w);
        var backup = await w.TakeBackup(w.A);
        await PrunedToItsHead(w, w.B);
        await RegistersAgain(w, w.B);
        var a2 = await RestoredAssertAdopted(w, backup, acknowledged: true);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);

        (await w.Handshake(a2, current)).AssertExchange(ExchangeResult.Completed);

        Assert.Equal((RestoreStep.Replaying, null), await Completed(w, a2));
        Assert.False(await HoldsTheRow(w, a2, ofB));

        (await w.Handshake(a2, w.B)).AssertExchange(ExchangeResult.Completed);

        Assert.Equal((RestoreStep.OpenDegraded, null), await Completed(w, a2));
    }

    // ---- The setup -------------------------------------------------------------------------------------

    /// <summary>B#2 is restored beside B, and is B's current instance; it pulls from A, which keeps its report and holds no row of B's site.</summary>
    private static async Task<(SiteId SiteB, SiteRef Current)> CurrentInstanceWhoseReportIsKept(SpecWorld w)
    {
        var ofB = (await w.Replication(w.B)).Site;
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Open, $"B#2 to open ({restored.Step})");
        (await w.Pull(restored.Instance, w.A)).AssertExchange(ExchangeResult.Completed);
        AssertSetup(!await HoldsTheRow(w, w.A, ofB), "A to hold no row of B's site");
        return (ofB, restored.Instance);
    }

    /// <summary>The instance deregisters A, and prunes by age every change of the stream it writes under.</summary>
    private static async Task PrunedToItsHead(SpecWorld w, SiteRef instance)
    {
        var stream = await w.CurrentStream(instance);
        var deregistered = (await w.ActAssertCommitted(new ConfigurePeer(instance, w.Admin, w.A, PeerAction.Deregister))).Last().Coordinates;
        await w.Elapse(PastTheAge);
        await w.RunJob(instance, SiteJob.ChangeLogPruning);
        AssertSetup((await LogStartTests.LogStartOf(w, instance, stream))?.Sequence == deregistered.Sequence, $"{instance} to prune its stream to its head");
    }

    private static async Task<SiteRef> RestoredAssertAdopted(SpecWorld w, BackupRef backup, bool acknowledged)
    {
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, OpenDegradedIfUnreachable = acknowledged });
        Assert.Equal((RestoreStep.Adopted, null), (restored.Step, restored.Refusal));
        return restored.Instance;
    }

    private static async Task AssertNotStopped(SpecWorld w, SiteRef instance)
    {
        var after = await w.Replication(instance);
        Assert.NotEqual(RestoreStep.PrunedHistory, after.RestoreStep);
        Assert.Equal(SiteMode.Maintenance, after.Mode);
    }

    /// <summary>The current instance serves all that the older one has pruned, and the row; the restore opens where it had not opened degraded.</summary>
    private static async Task CaughtUpFromTheCurrentInstance(SpecWorld w, SiteRef instance, SiteRef current, bool openedDegraded)
    {
        await w.Heal(instance, current);
        for (var i = 0; i < 2; i++)
        {
            (await w.Pull(instance, current)).AssertExchange(ExchangeResult.Completed); // I-10: one more once the row has arrived.
        }

        if (!openedDegraded)
        {
            Assert.Equal((RestoreStep.Open, null), await Completed(w, instance));
        }

        (await w.Pull(current, instance)).AssertExchange(ExchangeResult.Completed);
        await w.AssertRegistersEqual(instance, current);
    }

    private static async Task<(RestoreStep Step, Refusal? Refusal)> Completed(SpecWorld w, SiteRef instance)
    {
        var report = await w.Act(new CompleteRestore(instance));
        return (report.Step, report.Refusal);
    }
}
