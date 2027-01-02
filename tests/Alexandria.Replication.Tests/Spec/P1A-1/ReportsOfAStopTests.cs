using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.StoppedRestoreTests;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// Decision 168, points 3 and 5: what an enabling reports that the pruned-history check refuses, and what the backup of a restore that has
// stopped at that check starts with. Point 4, the incarnation in the report of an instance that has gone back, is in EnablingElsewhereTests.
public sealed class ReportsOfAStopTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // K-2: "One that the pruned-history check refuses on that answer (I-7) reports the step of pruned history, with the incarnation that the
    // site goes on writing under, and no refusal: nothing is wrong with the command, and the site stays open isolated."
    // Catches: a refusal as invalid, which sends an operator to look for a fault in the command; no incarnation, as for a command that did
    // nothing; the site taken out of open isolated.
    [SubjectFact(Subjects.EnablingRefusedForPrunedHistoryHeld, "K-2", "I-7", "168")]
    public async Task An_enabling_that_the_pruned_history_check_refuses_reports_the_step_and_the_sites_incarnation_and_no_refusal()
    {
        await using var w = await SpecWorld.TwoSites();
        var (backup, _) = await PrunedAtB(w);
        var siteB = (await w.Replication(w.B)).Site;
        await w.Cut(w.A, w.B);
        var a = await IsolatedAssertOpen(w, backup);
        await w.Heal(a, w.B);
        var own = (await w.CurrentStream(a)).Incarnation;

        for (var i = 0; i < 2; i++)
        {
            var report = await w.Act(new EnableReplication(a));

            Assert.Equal((RestoreStep.PrunedHistory, own, null), (report.Step, report.Incarnation, report.Refusal));
            Assert.Equal(SiteMode.OpenIsolated, (await w.Replication(a)).Mode);
            Assert.Equal(siteB, Assert.Single((await w.Report(a)).AssertAlertActive(AlertKind.PrunedHistory)).Origin);
            var written = await w.ActAssertCommitted(new CreateProject(a, w.Admin, $"on{i}", $"On {i}"));
            Assert.Equal(own, written.Last().Coordinates.Stream.Incarnation);
        }
    }

    // C-197's history: A has received x of B#2's stream and does not know its incarnation. B#3 is restored isolated from before x, and A
    // has pruned a project of its own that B#3 lacks. A's answer to the enabling's call reports x, and the enabling is refused.
    // I-10: no report is "the answer to an enabling that is refused, whoever gave it: such an enabling leaves the site as it was, but for
    // what K-2 and K-4 have it record". So B#3, which is open, shows no alert of what it lacks.
    // What this holds today: that a side which has that alert does not raise it here. The product has no such alert yet (decision 154,
    // point 4), and would pass though it kept the report. From the step that builds the alert on, this holds the product too.
    [SubjectFact(Subjects.EnablingRefusedForPrunedHistoryHeld, "I-10", "K-2", "168")]
    public async Task An_enabling_that_the_pruned_history_check_refuses_keeps_nothing_of_what_the_peer_reported_in_its_answer()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await ReportedWithoutItsIncarnationTests.PeerHoldsTheStreamAndNoRow(w);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, h.Site, PeerAction.Deregister));
        var needed = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "needed", "Needed"))).Last();
        await w.Elapse(PastTheAge);
        AssertSetup((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == needed.Id), "A to prune the project");
        var asked = (await w.Act(new ConfigurePeer(w.A, w.Admin, h.Site, PeerAction.Register))).AssertRefused(RefusalKind.Unacknowledged);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, h.Site, PeerAction.Register) { AcknowledgedPrunedChanges = asked.PrunedChanges });
        await w.Cut(w.A, h.Site);
        var b3 = await IsolatedAssertOpen(w, h.Sound);
        await w.Heal(b3, w.A);
        var stream = h.X.Coordinates.Stream;
        AssertSetup((await w.Replication(w.A)).CursorOf(stream)?.Received >= h.X.Coordinates.Sequence, "A to report x");
        AssertSetup((await w.Replication(w.A)).IncarnationOf(stream.Incarnation) is null, "A not to know the incarnation of x's stream");
        AssertSetup((await w.Replication(b3)).CursorOf(stream)?.Received < h.X.Coordinates.Sequence, "B#3 to lack x");

        for (var i = 0; i < 2; i++)
        {
            var report = await w.Act(new EnableReplication(b3));

            Assert.Equal((RestoreStep.PrunedHistory, null), (report.Step, report.Refusal));
            Assert.Equal(SiteMode.OpenIsolated, (await w.Replication(b3)).Mode);
            (await w.Report(b3)).AssertNoActiveAlert(AlertKind.OwnChangesLacked);
        }
    }

    /// <summary>What the check had found when the backup was taken.</summary>
    public enum Found
    {
        /// <summary>At the load, in the answer to its call: the restore has stopped.</summary>
        AtItsLoad,

        /// <summary>At the first exchange of the replay: the restore has stopped.</summary>
        AtAnExchange,

        /// <summary>At the enabling of a site open isolated, which stays so.</summary>
        AtItsEnabling,
    }

    /// <summary>How the backup of the stopped restore is loaded, with the peer out of reach.</summary>
    public enum Loaded
    {
        WithRejoin,
        WithRejoinAcknowledged,
        Isolated,
    }

    // I-7, and the data model: a load of a backup starts with no record of the stop and no name of who showed it, "since the restore makes
    // the check itself". Where the first restore stopped at its load, the answer that showed it left no word on pruning (I-5), and nothing
    // raises the alert at the second. Where it stopped at an exchange, B's report is kept, and raises the alert and nothing else. A site
    // open isolated whose enabling the check has refused shows the alert on that answer, which leaves no word either.
    // Catches: the stop carried over by the load, so that the backup of a stopped restore never opens; the alert raised on a name of a peer
    // that has shown this instance nothing; the kept report taken for a stop.
    [SubjectTheory(Subjects.BackupOfAStoppedRestoreHeld, "I-7", "I-6", "168")]
    [InlineData(Found.AtItsLoad, Loaded.WithRejoin)]
    [InlineData(Found.AtItsLoad, Loaded.WithRejoinAcknowledged)]
    [InlineData(Found.AtItsLoad, Loaded.Isolated)]
    [InlineData(Found.AtAnExchange, Loaded.WithRejoin)]
    [InlineData(Found.AtAnExchange, Loaded.WithRejoinAcknowledged)]
    [InlineData(Found.AtAnExchange, Loaded.Isolated)]
    [InlineData(Found.AtItsEnabling, Loaded.WithRejoin)]
    [InlineData(Found.AtItsEnabling, Loaded.WithRejoinAcknowledged)]
    [InlineData(Found.AtItsEnabling, Loaded.Isolated)]
    public async Task The_backup_of_a_restore_that_the_pruned_history_check_has_found_wanting_is_not_loaded_as_stopped(Found found, Loaded loaded)
    {
        await using var w = await SpecWorld.TwoSites();
        var earlier = (await PrunedAtB(w)).Backup;
        var stopped = found == Found.AtItsEnabling
            ? await RefusedAtItsEnabling(w, earlier)
            : await StoppedAssertPrunedHistory(w, earlier, adopted: found == Found.AtAnExchange);
        (await w.Report(stopped)).AssertAlertActive(AlertKind.PrunedHistory);
        var backup = await w.TakeBackup(stopped);
        await w.Cut(stopped, w.B);

        var restored = await w.Restore(new RestoreBackup(backup)
        {
            Rejoin = loaded != Loaded.Isolated,
            OpenDegradedIfUnreachable = loaded == Loaded.WithRejoinAcknowledged,
        });

        var expected = loaded switch
        {
            Loaded.WithRejoin => RestoreStep.Replaying,
            Loaded.WithRejoinAcknowledged => RestoreStep.OpenDegraded,
            _ => RestoreStep.OpenIsolated,
        };
        Assert.Equal((expected, null), (restored.Step, restored.Refusal));
        Assert.NotNull(restored.Incarnation);
        var a = restored.Instance;
        Assert.Equal(expected, (await w.Replication(a)).RestoreStep);
        if (found == Found.AtAnExchange)
        {
            (await w.Report(a)).AssertAlertActive(AlertKind.PrunedHistory);
        }
        else
        {
            (await w.Report(a)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        }

        if (loaded != Loaded.WithRejoin)
        {
            await w.ActAssertCommitted(new CreateProject(a, w.Admin, "goes-on", "Goes on"));
            return;
        }

        Assert.Equal(RestoreStep.Replaying, (await w.Act(new CompleteRestore(a))).Step);
        await w.Heal(a, w.B);
        Assert.Equal(RestoreStep.PrunedHistory, (await w.Act(new CompleteRestore(a))).Step); // B's answer shows it again.
    }

    private static async Task<SiteRef> RefusedAtItsEnabling(SpecWorld w, BackupRef backup)
    {
        await w.Cut(w.A, w.B);
        var a = await IsolatedAssertOpen(w, backup);
        await w.Heal(a, w.B);
        AssertSetup((await w.Act(new EnableReplication(a))).Step == RestoreStep.PrunedHistory, "the enabling to be refused at pruned history");
        return a;
    }
}
