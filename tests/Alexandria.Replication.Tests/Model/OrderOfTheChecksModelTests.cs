using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// I-10, T-5 (decision 165): "an attempt to adopt asks first whether the instance has gone back, then whether the peer has pruned what it needs, and only then judges the clock and the counter", at a load,
// a completion, an enabling and a start alike, wherever its call is answered. These tests run on the model alone, whichever implementation the run selects.
public sealed class OrderOfTheChecksModelTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    public enum Attempt
    {
        Load,
        Completion,
        Start,
    }

    public enum Shown
    {
        GoneBack,
        PrunedHistory,
        Neither,
    }

    // Two hours have passed since the backup's last HLC, A's operating system does not vouch for its clock, and B's clock does not agree with it: each attempt would be refused as uncorroborated. The
    // completion and the start follow a load whose call nobody answered: "nothing is compared, and the clock and the counter decide alone". The stop takes the place of the reason recorded then, the
    // instance has adopted nothing, and putting the clock right changes nothing of it.
    [RuleTheory("I-10", "I-7", "T-5", "I-9")]
    [InlineData(Attempt.Load, Shown.GoneBack)]
    [InlineData(Attempt.Load, Shown.PrunedHistory)]
    [InlineData(Attempt.Load, Shown.Neither)]
    [InlineData(Attempt.Completion, Shown.GoneBack)]
    [InlineData(Attempt.Completion, Shown.PrunedHistory)]
    [InlineData(Attempt.Completion, Shown.Neither)]
    [InlineData(Attempt.Start, Shown.GoneBack)]
    [InlineData(Attempt.Start, Shown.PrunedHistory)]
    [InlineData(Attempt.Start, Shown.Neither)]
    public async Task T5_an_attempt_to_adopt_asks_first_what_its_peer_shows_and_then_what_the_clock_says(Attempt attempt, Shown shown)
    {
        await using var w = await World();
        var backup = (await BackupThat(w, shown)).Backup;
        if (shown == Shown.PrunedHistory)
        {
            await BPrunes(w);
        }

        await w.Elapse(TimeSpan.FromHours(2));
        await w.Clock(w.B, new ClockStep.JumpWallClock(TimeSpan.FromHours(1)));
        if (attempt != Attempt.Load)
        {
            await w.Cut(w.A, w.B);
        }

        var report = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        var instance = report.Instance;
        if (attempt != Attempt.Load)
        {
            AssertUncorroborated(report);
            AssertUncorroborated(await w.Act(new CompleteRestore(instance))); // nobody answers it either.
            (await w.Report(instance)).AssertNoActiveAlert(AlertKind.GoneBack);
            (await w.Report(instance)).AssertNoActiveAlert(AlertKind.PrunedHistory);
            await w.Heal(instance, w.B);
        }

        if (attempt == Attempt.Start)
        {
            await w.Clock(instance, new ClockStep.RestartService(TimeSpan.Zero));
            var started = await w.Replication(instance);
            Assert.Equal(shown switch { Shown.GoneBack => RestoreStep.GoneBack, Shown.PrunedHistory => RestoreStep.PrunedHistory, _ => RestoreStep.Replaying }, started.RestoreStep);
            Assert.Equal(default, started.CurrentIncarnation);
            (await w.Report(instance)).AssertNoActiveAlert(shown == Shown.GoneBack ? AlertKind.PrunedHistory : AlertKind.GoneBack);
        }

        if (attempt == Attempt.Completion || (attempt == Attempt.Start && shown != Shown.Neither))
        {
            report = await w.Act(new CompleteRestore(instance));
        }

        Assert.Null(report.Incarnation);
        (await w.Act(new CreateLabel(instance, w.Admin, "refused"))).AssertRefused(RefusalKind.NotAdopted);
        switch (shown)
        {
            case Shown.GoneBack:
                Assert.Equal((RestoreStep.GoneBack, RefusalKind.NotAdopted), (report.Step, report.Refusal?.Kind));
                (await w.Report(instance)).AssertAlertActive(AlertKind.GoneBack);
                break;
            case Shown.PrunedHistory:
                Assert.Equal((RestoreStep.PrunedHistory, null), (report.Step, report.Refusal));
                (await w.Report(instance)).AssertAlertActive(AlertKind.PrunedHistory);
                break;
            default:
                AssertUncorroborated(attempt == Attempt.Start ? await w.Act(new CompleteRestore(instance)) : report);
                break;
        }

        await w.Clock(w.B, new ClockStep.JumpWallClock(TimeSpan.FromHours(-1)));
        var later = await w.Act(new CompleteRestore(instance));
        Assert.Equal(shown == Shown.Neither, later.Incarnation is not null);
        if (shown != Shown.Neither)
        {
            Assert.Equal((report.Step, report.Refusal), (later.Step, later.Refusal));
        }
    }

    // An enabling judges the clock where it adopts afresh: here A#2, open isolated, whose wall clock has jumped, and B knows A#3, adopted after it. Gone back, it stops; at pruned history it stays open
    // isolated, and the clock is not what it is refused for.
    [RuleTheory("I-10", "I-7", "T-5", "K-2")]
    [InlineData(Shown.GoneBack)]
    [InlineData(Shown.PrunedHistory)]
    [InlineData(Shown.Neither)]
    public async Task T5_an_enabling_asks_first_what_its_peer_shows_and_then_what_the_clock_says(Shown shown)
    {
        await using var w = await World();
        var (backup, sound) = await BackupThat(w, shown);
        await w.Cut(w.A, w.B); // the load is not told.
        var isolated = (await w.Restore(new RestoreBackup(backup) { Rejoin = false, ReplaceInstance = false })).Instance;
        AssertSetup((await w.Replication(isolated)).Mode == SiteMode.OpenIsolated, "A#2 to be open isolated");
        await w.Heal(w.A, w.B);
        await w.Heal(isolated, w.B);
        await w.Elapse(TimeSpan.FromSeconds(1));
        var current = (await w.Restore(new RestoreBackup(sound) { Rejoin = true, ReplaceInstance = false })).Instance;
        AssertSetup((await w.Replication(current)).Mode == SiteMode.Open, "A#3 to open");
        await w.Settle();
        if (shown == Shown.PrunedHistory)
        {
            await BPrunes(w);
        }

        await w.Clock(isolated, new ClockStep.JumpWallClock(TimeSpan.FromHours(1)));
        await w.Elapse(TimeSpan.FromMinutes(10));
        var before = await w.Replication(isolated);

        var enabled = await w.Act(new EnableReplication(isolated) { StopBeforeReplay = true });

        Assert.Equal(before.CurrentIncarnation, enabled.Incarnation);
        var after = await w.Replication(isolated);
        var expected = shown switch
        {
            Shown.GoneBack => (RestoreStep.GoneBack, ReadOnlyReason.GoneBack, SiteMode.GoneBack),
            Shown.PrunedHistory => (RestoreStep.PrunedHistory, default(ReadOnlyReason?), SiteMode.OpenIsolated),
            _ => (RestoreStep.OpenIsolated, ReadOnlyReason.ClockJumped, SiteMode.OpenIsolated),
        };
        Assert.Equal(expected, (enabled.Step, enabled.Refusal?.ReadOnlyReason, after.Mode));
        Assert.Equal(shown == Shown.GoneBack, (await w.Report(isolated)).Alerts.Any(a => a.Kind == AlertKind.GoneBack && a.IsActive));
        Assert.Equal(shown == Shown.PrunedHistory, (await w.Report(isolated)).Alerts.Any(a => a.Kind == AlertKind.PrunedHistory && a.IsActive));
    }

    /// <summary>A backup of A, of which B has received a later change: of a state in which A had gone back, or sound. And a sound one.</summary>
    private static async Task<(BackupRef Backup, BackupRef Sound)> BackupThat(SpecWorld w, Shown shown)
    {
        await w.Settle();
        var sound = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "after the backup"));
        await w.Settle();
        if (shown != Shown.GoneBack)
        {
            return (sound, sound);
        }

        await w.PutBack(sound);
        await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "since"));
        return (await w.TakeBackup(w.A), sound);
    }

    private static async Task BPrunes(SpecWorld w)
    {
        await w.Elapse(PastTheAge);
        await w.Settle();
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Count > 0, "B to prune");
    }

    private static void AssertUncorroborated(RestoreReport report) =>
        Assert.Equal((RestoreStep.Replaying, ReadOnlyReason.ClockUncorroborated, null), (report.Step, report.Refusal?.ReadOnlyReason, report.Incarnation));

    private static async Task<SpecWorld> World() =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(
            WorldSpec.TwoSites with { Sites = new ValueList<SiteSpec>([new SiteSpec("A") { OperatingSystemSynchronised = false }, new SiteSpec("B")]) }, TestContext.Current.CancellationToken));
}
