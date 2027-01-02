using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// Finding 147 (seed 1198; decision 77) and K-2 (decision 165 (1)): enabling replication at an instance that is not
// opened isolated changes nothing, and its report says where the restore stands, as the report of its completion does.
// It is refused as invalid, but at a restore that the pruned-history check stopped, before its adoption or after it: there
// the step of pruned history is the whole answer, with no refusal beside it.
public sealed class RefusedEnableReportTests
{
    public static TheoryData<string, RestoreStep, RefusalKind?> Stands => new()
    {
        { "loaded and stopped at the pruned-history check", RestoreStep.PrunedHistory, null },
        { "adopted and stopped at the pruned-history check", RestoreStep.PrunedHistory, null },
        { "replaying and not stopped", RestoreStep.Replaying, RefusalKind.Invalid },
        { "open", RestoreStep.Open, RefusalKind.Invalid },
    };

    [Theory]
    [MemberData(nameof(Stands))]
    public async Task An_enable_of_an_instance_not_opened_isolated_changes_nothing_and_reports_where_the_restore_stands(string state, RestoreStep stands, RefusalKind? refusal)
    {
        await using var w = await SpecWorld.TwoSites();
        var instance = state switch
        {
            "loaded and stopped at the pruned-history check" => await LoadedAndStopped(w),
            "adopted and stopped at the pruned-history check" => await AdoptedAndStopped(w),
            "replaying and not stopped" => await ReplayingAndNotStopped(w),
            _ => w.A,
        };
        var completed = state == "open" ? null : await w.Act(new CompleteRestore(instance));
        if (completed is not null)
        {
            AssertSetup(completed.Step == stands, $"the completion to report {stands} ({completed.Step})");
        }

        var replication = await w.Replication(instance);
        var log = (await w.Log(instance)).Changes;
        var alerts = (await w.Report(instance)).Alerts;

        var enabled = await w.Act(new EnableReplication(instance));

        Assert.Equal(stands, enabled.Step);
        Assert.Equal(refusal, enabled.Refusal?.Kind);
        Assert.Equal(state.StartsWith("loaded", StringComparison.Ordinal), enabled.Incarnation is null);
        Assert.Equal(replication, await w.Replication(instance));
        Assert.Equal(log, (await w.Log(instance)).Changes);
        Assert.Equal(alerts, (await w.Report(instance)).Alerts);
        if (completed is not null)
        {
            Assert.Equal(completed.Step, (await w.Act(new CompleteRestore(instance))).Step);
        }
    }

    // Finding 150 (seed 1890): "A refused enable changes nothing." An enable at an instance that is not
    // opened isolated is refused before its peer is asked anything, so a peer that has deregistered it
    // is not heard: no deregistered refusal is recorded, no alert raised, no fence set. A, open, and
    // A#2, a restore opened degraded with B out of reach, each enabled after B deregistered A, the
    // link to B up.
    [Theory]
    [InlineData("open")]
    [InlineData("open degraded")]
    public async Task An_enable_refused_as_invalid_asks_the_peer_nothing(string state)
    {
        await using var w = await SpecWorld.TwoSites();
        var instance = state == "open" ? w.A : await OpenDegraded(w);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.Heal(instance, w.B);
        var replication = await w.Replication(instance);
        var log = (await w.Log(instance)).Changes;
        var alerts = (await w.Report(instance)).Alerts;

        var enabled = await w.Act(new EnableReplication(instance));

        Assert.Equal(RefusalKind.Invalid, enabled.Refusal?.Kind);
        Assert.Equal(state == "open" ? RestoreStep.Open : RestoreStep.OpenDegraded, enabled.Step);
        Assert.Equal(replication, await w.Replication(instance));
        Assert.Equal(log, (await w.Log(instance)).Changes);
        Assert.Equal(alerts, (await w.Report(instance)).Alerts);
    }

    /// <summary>A#2, a restore of A that rejoins with B out of reach and the acknowledgement: it opens degraded.</summary>
    private static async Task<SiteRef> OpenDegraded(SpecWorld w)
    {
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"the restore to open degraded ({restored.Step})");
        return restored.Instance;
    }

    /// <summary>A#2, a restore of A that B, seeded again since A's backup, can no longer serve: stopped at step 3 before it adopts.</summary>
    private static async Task<SiteRef> LoadedAndStopped(SpecWorld w)
    {
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "after the backup" });
        await w.Settle();
        await w.SeedFrom(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.PrunedHistory && restored.Incarnation is null, $"the restore to stop for pruned history before it adopts ({restored.Step})");
        return restored.Instance;
    }

    /// <summary>A#2, a restore of A that adopts while B still holds x; B then prunes x, and the replay meets the gap.</summary>
    private static async Task<SiteRef> AdoptedAndStopped(SpecWorld w)
    {
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var x = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"))).Last();
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Settle();
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(restored.Step == RestoreStep.Adopted && restored.Incarnation is not null, $"A#2 to adopt ({restored.Step})");
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == x.Id), "B to prune x");
        await w.Pull(restored.Instance, w.B);
        return restored.Instance;
    }

    /// <summary>A#2, a restore of A that rejoins with B out of reach and no acknowledgement: it waits, replaying, with its mark pending.</summary>
    private static async Task<SiteRef> ReplayingAndNotStopped(SpecWorld w)
    {
        await w.Settle();
        await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Replaying && restored.Refusal is null, $"the restore to wait, replaying ({restored.Step})");
        return restored.Instance;
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
