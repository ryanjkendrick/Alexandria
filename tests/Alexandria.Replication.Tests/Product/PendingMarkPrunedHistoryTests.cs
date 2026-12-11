using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// Finding 149 (seed 1686): I-7, "A restore whose peer has pruned, since the check at its adoption,
// what its replay still needs stops at that check and is seeded ... It stops only for what its replay
// still needs: a stream still below its mark, or any stream while the mark is pending." The check is
// made at every handshake, so a restore whose mark is pending, its peer out of reach at its adoption,
// stops at the first pull that shows the peer can serve a stream only from above what the restore
// holds, whoever wrote the stream, and does not wait for a completion to find it.
public sealed class PendingMarkPrunedHistoryTests
{
    private static readonly TimeSpan PastMinimumAge = TimeSpan.FromDays(91);

    // A is backed up; then x is written at A (the stream A#2 will hold as its own earlier one) or at B,
    // and B prunes it once the minimum age has passed. A is restored with a rejoin while B is out of
    // reach, without the acknowledgement to open degraded: A#2 replays with its mark pending. Healed,
    // A#2 pulls from B, which can serve x's stream only from above what A#2 holds: A#2 stops at the
    // pruned-history check in that handshake, and its completion reports the same.
    [Theory]
    [InlineData("A")]
    [InlineData("B")]
    public async Task A_restore_whose_mark_is_pending_stops_at_the_pull_that_meets_pruned_history(string writer)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var at = writer == "A" ? w.A : w.B;
        var x = (await w.ActAssertCommitted(new CreateProject(at, w.Admin, "x", "X"))).Last();
        await w.Settle();
        await w.Elapse(PastMinimumAge);
        await w.Settle();
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == x.Id), "B to prune x");
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        var a2 = restored.Instance;
        AssertSetup(restored.Step == RestoreStep.Replaying && (await w.Replication(a2)).HighWaterMark.Count == 0, $"A#2 to replay with its mark pending ({restored.Step})");
        await w.Heal(a2, w.B);

        await w.Pull(a2, w.B);

        var r = await w.Replication(a2);
        Assert.Equal((SiteMode.Maintenance, RestoreStep.PrunedHistory), (r.Mode, r.RestoreStep));
        var siteB = (await w.Replication(w.B)).Site;
        Assert.Contains((await w.Report(a2)).AssertAlertActive(AlertKind.PrunedHistory), a => a.Origin == siteB);
        Assert.Null(await w.StoredChange(a2, x));
        Assert.Equal(RestoreStep.PrunedHistory, (await w.Act(new CompleteRestore(a2))).Step);
    }

    // The neighbour that must not stop: B has pruned only what the backup holds. A#2, its mark
    // pending, pulls from B and goes on replaying; completed, it reaches B, captures its mark and opens.
    [Fact]
    public async Task A_restore_whose_mark_is_pending_does_not_stop_for_what_its_peer_pruned_that_it_holds()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var x = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "x", "X"))).Last();
        await w.Settle();
        await w.Elapse(PastMinimumAge);
        await w.Settle();
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == x.Id), "B to prune x");
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        var a2 = restored.Instance;
        AssertSetup(restored.Step == RestoreStep.Replaying && (await w.Replication(a2)).HighWaterMark.Count == 0, $"A#2 to replay with its mark pending ({restored.Step})");
        await w.Heal(a2, w.B);

        await w.Pull(a2, w.B);

        Assert.Equal(RestoreStep.Replaying, (await w.Replication(a2)).RestoreStep);
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
