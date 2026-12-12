using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// Finding 156 (I-7, I-2; decision 84): "Nor does it need what it would not admit: of a retired
// incarnation's stream it needs nothing above the fence it knows when it is asked (I-2), whatever head
// the report gives, and the need begins when that fence rises." The alert of pruned history at an
// open site is judged against the fences the site knows when it is asked, as against what it holds.
public sealed class RetiredStreamNeedTests
{
    private static readonly TimeSpan PastMinimumAge = TimeSpan.FromDays(91);

    // The finding's shape. A backup of A holds A's own stream to h; A goes on to write x, which B
    // pulls and, past the minimum age, prunes with the rest of the stream. A is restored beside its
    // old instance without reaching B and opens degraded: A#2 has retired A#1 with the fence h. B
    // then pulls from A#2, and its request reports A#1's stream to x, served from above x. A#2
    // needs nothing above h of it, so no alert is raised (before the fix it was raised at once,
    // naming B). B, told that A#1 is retired, sets its fence to what it has received; when A#2
    // learns that fence from B's answer the need begins, B still cannot serve it, and the alert is
    // raised, naming B.
    [Fact]
    public async Task A_site_needs_nothing_of_a_retired_stream_above_the_fence_it_knows_and_the_alert_comes_when_the_fence_rises()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);
        var a1 = await w.CurrentStream(w.A);
        var x = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"))).Last();
        await PruneAtB(w, x);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"A#2 to open degraded ({restored.Step})");
        var a2 = restored.Instance;
        var atA2 = await w.Replication(a2);
        var held = atA2.CursorOf(a1)?.Received ?? Sequence.Zero;
        AssertSetup(held > Sequence.Zero && held < x.Coordinates.Sequence && atA2.IncarnationOf(a1.Incarnation)?.Fence == held, "A#2 to retire A#1 at what the backup holds of it, below x");
        await w.Heal(a2, w.B);

        await w.Pull(w.B, a2);

        Assert.Equal(held, (await w.Replication(a2)).IncarnationOf(a1.Incarnation)?.Fence);
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.PrunedHistory);

        await w.Pull(a2, w.B);

        var r = await w.Replication(a2);
        Assert.Equal(x.Coordinates.Sequence, r.IncarnationOf(a1.Incarnation)?.Fence);
        Assert.Equal(held, r.CursorOf(a1)?.Received);
        Assert.Equal(siteB, Assert.Single((await w.Report(a2)).AssertAlertActive(AlertKind.PrunedHistory)).Origin);
    }

    // The control: a stream of an incarnation that is not retired is judged as before. x is written
    // at B after A's backup, and B prunes it; A#2, restored from the backup and opened degraded, holds
    // B's stream below x, and once B's request reports that stream served from above x, the alert is
    // raised at once, naming B. Passes before the fix as after it.
    [Fact]
    public async Task A_stream_of_an_incarnation_that_is_not_retired_raises_the_alert_as_soon_as_its_report_shows_it_unservable()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);
        var x = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "x", "X"))).Last();
        await PruneAtB(w, x);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"A#2 to open degraded ({restored.Step})");
        var a2 = restored.Instance;
        await w.Heal(a2, w.B);

        await w.Pull(w.B, a2);

        Assert.Equal(siteB, Assert.Single((await w.Report(a2)).AssertAlertActive(AlertKind.PrunedHistory)).Origin);
    }

    /// <summary>x reaches B, and B, past the minimum age, prunes it.</summary>
    private static async Task PruneAtB(SpecWorld w, ChangeRef x)
    {
        await w.Settle();
        await w.Elapse(PastMinimumAge);
        await w.Settle();
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == x.Id), "B to prune x");
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
