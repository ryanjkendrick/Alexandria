using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.WithoutThePeersRowTests;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// K-4: "A site that holds no row of the peer's site cannot tell whether the instance that reported last is such a one. Of that report it
// therefore keeps, in the same way, from where that instance serves the stream it writes under, where the site still needs any of what
// was pruned there; all else of the report goes. What is kept raises the alert from the registration on, and is no report for anything
// else [...]. The next report that the site keeps replaces it, whichever instance gives it" (decision 165, point 2). C-163 says it from
// "At one that holds none" on. Its other tests, of a site that holds the row, are in RegisteredAgainTests.
public sealed class RegisteredAgainWithoutTheRowTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // B deregisters A before A has received anything, prunes its stream with the creation of its row, and registers A again.
    // Catches: the whole report cleared, as at a site that holds the row, so that two writes at A end an alert that is true; more kept
    // than what raises the alert, so that A prunes or purges on what it was told before; the alert lost at the next report, which says
    // the same again.
    [SubjectTheory(Subjects.RegisteredAgainWithoutTheRow, "K-4", "K-1", "I-7", "165")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_alert_stands_from_the_registration_on_where_the_last_reporter_pruned_the_stream_it_writes_under(bool siteAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        var siteB = await HearsThatTheStreamIsPruned(w, siteAsks);

        await RegisteredAgain(w);

        await AssertPrunedHistory(w, siteB);
        await AssertNoReport(w, siteB);
        for (var i = 0; i < 2; i++)
        {
            await Exchange(w, w.B, siteAsks);
            await AssertPrunedHistory(w, siteB);
        }

        Assert.False(await HoldsTheRow(w, w.A, siteB));
    }

    // B#2 is restored beside B, with A out of reach, from a backup of before all that. It serves B's stream from its start, and its own.
    // Catches: what is kept put with the words of older instances, where it outlives the next report, so that the alert stands though
    // the peer's current instance serves everything; replaced only by a report of the instance that gave it.
    [SubjectTheory(Subjects.RegisteredAgainWithoutTheRow, "K-4", "K-1", "I-7", "165")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_next_report_ends_the_alert_where_another_instance_gives_it_that_has_pruned_nothing(bool siteAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        var beforePruning = await w.TakeBackup(w.B);
        var siteB = await HearsThatTheStreamIsPruned(w, siteAsks: true);
        await RegisteredAgain(w);
        await w.Cut(w.A, w.B);
        var beside = await w.Restore(new RestoreBackup(beforePruning) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(beside.Step == RestoreStep.OpenDegraded, $"B#2 to open degraded ({beside.Step})");
        await w.Heal(w.A, beside.Instance);
        await AssertPrunedHistory(w, siteB);

        await Exchange(w, beside.Instance, siteAsks);

        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        (await w.Pull(w.A, beside.Instance)).AssertExchange(ExchangeResult.Completed);
        Assert.True(await HoldsTheRow(w, w.A, siteB));
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
    }

    // B prunes its stream to its head and is restored, so that B#2, which reported last, has pruned a stream that it does not write
    // under, and none of its own. Passes where the whole report is cleared, which is why it has a subject of its own.
    // Catches: the kept entry taken for every stream that the last reporter has pruned.
    [SubjectTheory(Subjects.RegisteredAgainWithoutTheRowHeld, "K-4", "K-1", "I-7", "165")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_the_last_reporter_pruned_of_another_stream_goes_and_returns_at_the_next_exchange(bool siteAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        var siteB = (await w.Replication(w.B)).Site;
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.Elapse(PastTheAge);
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Count > 0, "B to prune its stream");
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, $"B#2 to open ({restored.Step})");
        var b2 = restored.Instance;
        await RegistersAgain(w, b2);
        await Exchange(w, b2, siteAsks);
        await AssertPrunedHistory(w, siteB);
        AssertSetup(!await HoldsTheRow(w, w.A, siteB), "A to hold no row of B's site");

        await RegisteredAgain(w);

        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        await AssertNoReport(w, siteB);
        await Exchange(w, b2, siteAsks);
        await AssertPrunedHistory(w, siteB);
    }

    /// <summary>Who wrote what B pruned, once A holds the row and knows both instances of B.</summary>
    public enum Reporter
    {
        TheCurrentInstance,

        /// <summary>It does not know that it is retired, and tells no fence: A, without the row, tells it nothing of its site's incarnations.</summary>
        AnOlderInstance,

        /// <summary>It knows that it is retired, and its request tells A the fence of the stream that it wrote under.</summary>
        AnOlderInstanceThatToldItsFence,
    }

    // K-4: "Where the row arrives before that, it stands as an older instance's word if the row shows that instance to be one, and
    // otherwise until the current one reports." Two sites initialised apart, B's clock five minutes ahead, so that B's row waits at A
    // for clock skew. B prunes a project that A lacks. A is asked and asks nobody until the override lets the row pass. In the other
    // rows B#2, restored from before the project, is the current one: A has heard of it, B reported last, and is never heard again.
    //
    // Until the row arrives A knows no incarnation of B's site to be retired (K-1), and needs what B pruned in every row. Once the row
    // is there, what A kept is merged, and B's stream is retired. A has received it to where B#2's backup held it, and B#2 adopted with
    // its fence there. A needs nothing above the fence it knows (I-7), and a site that learns that an incarnation is retired sets the
    // fence no lower than what it has received (I-3), which is the same place. All that B pruned and A lacks lies above it. So where
    // nobody has told a higher fence, the alert ends with the row, by the fence, and B#2's report, which tells no other, does not bring
    // it back. Where B has told its own, which is the head of what it wrote, A needs what lies between, and the alert stands: at the
    // arrival on what was kept, and after B#2's report on the same word as an older instance's.
    // Catches: what was kept dropped with the move to the peer's row; dropped at the current instance's report, though an older one
    // gave it, which may never say it again; the fence not asked, so that the alert asks for what no site would take in.
    [SubjectTheory(Subjects.RegisteredAgainWithoutTheRow, "K-4", "K-1", "I-7", "165")]
    [InlineData(Reporter.TheCurrentInstance)]
    [InlineData(Reporter.AnOlderInstance)]
    [InlineData(Reporter.AnOlderInstanceThatToldItsFence)]
    public async Task What_is_kept_stands_when_the_row_arrives_before_the_next_report(Reporter reporter)
    {
        await using var w = await KeptOfAnOlderInstanceTests.RowWaitsForSkew();
        var siteB = (await w.Replication(w.B)).Site;
        var stream = await w.CurrentStream(w.B);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        AssertSetup(!await HoldsTheRow(w, w.A, siteB), "the row to wait at A");
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed); // B's backup holds the row of A's site, so that B#2 opens at its load.
        SiteRef? current = null;
        if (reporter != Reporter.TheCurrentInstance)
        {
            var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false });
            AssertSetup(restored.Step == RestoreStep.Open, $"B#2 to open ({restored.Step})");
            current = restored.Instance;
            (await w.Handshake(restored.Instance, w.A)).AssertExchange(ExchangeResult.Completed);
            await w.Cut(w.A, restored.Instance);
        }

        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.AdminOf(w.B), w.A, PeerAction.Deregister));
        await w.ActAssertCommitted(new CreateProject(w.B, w.AdminOf(w.B), "pruned", "Pruned"));
        await w.Elapse(PastTheAge);
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Count > 0, "B to prune its stream");
        var asked = (await w.Act(new ConfigurePeer(w.B, w.AdminOf(w.B), w.A, PeerAction.Register))).AssertRefused(RefusalKind.Unacknowledged);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.AdminOf(w.B), w.A, PeerAction.Register) { AcknowledgedPrunedChanges = asked.PrunedChanges });
        if (reporter == Reporter.AnOlderInstanceThatToldItsFence)
        {
            // A lets the row pass once, so that its answer tells B of B#2, and is put back to where the row waits.
            var waiting = await w.TakeBackup(w.A);
            await w.ActAssertCommitted(new AcceptSkew(w.A, w.Admin, w.B));
            (await w.Handshake(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
            AssertSetup((await w.Replication(w.B)).ReadOnly == ReadOnlyReason.IncarnationRetired, "B to have learned from A's answer that it is retired");
            await w.PutBack(waiting);
        }

        (await w.Handshake(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, siteB);
        AssertSetup(!await HoldsTheRow(w, w.A, siteB), "the row to wait at A still, which has asked nobody");
        await RegisteredAgain(w);
        await AssertPrunedHistory(w, siteB);

        await w.ActAssertCommitted(new AcceptSkew(w.A, w.Admin, w.B));

        AssertSetup(await HoldsTheRow(w, w.A, siteB), "the override to let the row pass");
        await AssertAlertAsTheFenceHasIt();
        await AssertNoReport(w, siteB);
        if (current is { } b2)
        {
            AssertSetup((await w.Replication(w.A)).IncarnationOf((await w.Replication(b2)).CurrentIncarnation)?.IsCurrent == true, "A to know that B#2 is the current one");
            await w.StopInstance(w.B);
            await w.Heal(w.A, b2);
        }

        (await w.Pull(w.A, current ?? w.B)).AssertExchange(ExchangeResult.Completed);
        await AssertAlertAsTheFenceHasIt();

        async Task AssertAlertAsTheFenceHasIt()
        {
            if (reporter == Reporter.AnOlderInstance)
            {
                var state = await w.Replication(w.A);
                AssertSetup(state.IncarnationOf(stream.Incarnation)?.Fence == state.CursorOf(stream)?.Received, "A to know no fence of B's stream above what it has received");
                (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
            }
            else
            {
                await AssertPrunedHistory(w, siteB);
            }
        }
    }

    /// <summary>
    /// B deregisters A, which has received nothing of it and does not hear of that, prunes its stream to its head, and registers A again. A
    /// then hears it from B, asking or asked, and shows the alert.
    /// </summary>
    private static async Task<SiteId> HearsThatTheStreamIsPruned(SpecWorld w, bool siteAsks)
    {
        var siteB = (await w.Replication(w.B)).Site;
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.Elapse(PastTheAge);
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Count > 0, "B to prune its stream");
        await RegistersAgain(w, w.B);
        await Exchange(w, w.B, siteAsks);
        await AssertPrunedHistory(w, siteB);
        AssertSetup(!await HoldsTheRow(w, w.A, siteB), "A to hold no row of B's site");
        AssertSetup((await w.Replication(w.A)).ReadOnly is null, "A to be under no fence");
        return siteB;
    }

    /// <summary>A deregisters the peer it has, which ends the alert, and registers it again. A has pruned nothing and is asked nothing.</summary>
    private static async Task RegisteredAgain(SpecWorld w)
    {
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
    }

    private static async Task Exchange(SpecWorld w, SiteRef peer, bool siteAsks) =>
        (siteAsks ? await w.Handshake(w.A, peer) : await w.Handshake(peer, w.A)).AssertExchange(ExchangeResult.Completed);

    private static async Task AssertPrunedHistory(SpecWorld w, SiteId peer) =>
        Assert.Equal(peer, Assert.Single((await w.Report(w.A)).AssertAlertActive(AlertKind.PrunedHistory)).Origin);

    /// <summary>A's peer is registered and has reported nothing that anything but the alert reads.</summary>
    private static async Task AssertNoReport(SpecWorld w, SiteId peer)
    {
        var view = (await w.Replication(w.A)).PeerOf(peer);
        Assert.NotNull(view);
        Assert.Empty(view.AcknowledgedWatermarks);
        Assert.Empty(view.ReportedHeads);
        Assert.Null(view.ReportedRules);
        Assert.Null(view.LastSuccessAt);
        Assert.False(view.IsCurrent);
    }
}
