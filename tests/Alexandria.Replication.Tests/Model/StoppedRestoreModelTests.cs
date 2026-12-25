using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// What a completion and an enabling store and ask where the restore stops (K-2, I-7, I-10). They run on the model alone, whichever implementation the run selects.
public sealed class StoppedRestoreModelTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // K-2: "The counter is stored with every transaction the site commits, the site-local ones included". A completion of a restore that has adopted stores it whatever it answers:
    // the one at which the restore stops, gone back or at pruned history, and each that finds the instance retired. So does an enabling refused for one of the first two. One that
    // only answers that the restore has stopped so already records nothing and stores nothing. An hour passes before the step, and before the step again.
    [RuleTheory("K-2", "I-7", "I-8", "I-10")]
    [InlineData("a completion that finds pruned history", RestoreStep.PrunedHistory, false)]
    [InlineData("a completion that finds that it has gone back", RestoreStep.GoneBack, false)]
    [InlineData("a completion that finds it retired", RestoreStep.Replaying, true)]
    [InlineData("a completion that goes on replaying", RestoreStep.Replaying, true)]
    [InlineData("an enabling that finds pruned history", RestoreStep.PrunedHistory, true)]
    [InlineData("an enabling that finds that it has gone back", RestoreStep.GoneBack, false)]
    public async Task K2_the_step_that_records_a_stop_stores_the_counter_and_one_that_only_answers_so_does_not(string what, RestoreStep step, bool storesAgain)
    {
        foreach (var again in new[] { false, true })
        {
            await using var w = await ModelWorld();
            var instance = what switch
            {
                "a completion that finds pruned history" => (await PeerPrunedWhileTheMarkWasPending(w)).Restored,
                "a completion that finds that it has gone back" => await WentBack(w, rejoin: true),
                "a completion that finds it retired" => await Retired(w),
                "a completion that goes on replaying" => await MarkPending(w),
                "an enabling that finds pruned history" => await IsolatedBeforeWhatThePeerPruned(w),
                _ => await WentBack(w, rejoin: false),
            };
            Task<RestoreReport> Take() => what.StartsWith("an enabling", StringComparison.Ordinal) ? w.Act(new EnableReplication(instance)) : w.Act(new CompleteRestore(instance));
            async Task<TimeSpan> Reading(SiteRef of) => (await w.Replication(of)).Clocks.RunningTime.Elapsed;

            await w.Elapse(TimeSpan.FromHours(1));
            Assert.Equal(step, (await Take()).Step);
            var expected = await Reading(instance);
            if (again)
            {
                await w.Elapse(TimeSpan.FromHours(1));
                Assert.Equal(step, (await Take()).Step);
                expected = storesAgain ? await Reading(instance) : expected;
            }

            var copy = await w.Act(new RestoreBackup(await w.TakeBackup(instance)) { StopBeforeReplay = true });
            Assert.Equal(expected, await Reading(copy.Instance));
        }
    }

    // The same where a handshake recorded the stop (I-7): the completion after it only answers so.
    [RuleFact("K-2", "I-7")]
    public async Task K2_a_completion_after_the_handshake_that_stopped_the_restore_stores_nothing()
    {
        await using var w = await ModelWorld();
        var (restored, _) = await PeerPrunedWhileTheMarkWasPending(w);
        await w.Handshake(restored, w.B);
        AssertSetup((await w.Replication(restored)).RestoreStep == RestoreStep.PrunedHistory, "the handshake to stop the restore");
        var stored = (await w.Replication(restored)).Clocks.RunningTime.Elapsed;
        await w.Elapse(TimeSpan.FromHours(1));

        Assert.Equal(RestoreStep.PrunedHistory, (await w.Act(new CompleteRestore(restored))).Step);

        var copy = await w.Act(new RestoreBackup(await w.TakeBackup(restored)) { StopBeforeReplay = true });
        Assert.Equal(stored, (await w.Replication(copy.Instance)).Clocks.RunningTime.Elapsed);
    }

    // An enabling of an instance that was not opened isolated is refused as invalid, for neither of the two: it records nothing and stores nothing.
    [RuleFact("K-2", "I-6")]
    public async Task K2_an_enabling_refused_as_invalid_stores_nothing()
    {
        await using var w = await ModelWorld();
        var restored = await MarkPending(w);
        var stored = (await w.Replication(restored)).Clocks.RunningTime.Elapsed;
        await w.Elapse(TimeSpan.FromHours(1));

        Assert.Equal(RefusalKind.Invalid, (await w.Act(new EnableReplication(restored) { StopBeforeReplay = true })).Refusal?.Kind);

        var copy = await w.Act(new RestoreBackup(await w.TakeBackup(restored)) { StopBeforeReplay = true });
        Assert.Equal(stored, (await w.Replication(copy.Instance)).Clocks.RunningTime.Elapsed);
    }

    // I-7: a restore that stopped at pruned history "does not replay for good"; what completes it later records nothing. Its peer is put back to before it pruned, and could serve
    // it now: the restore asks for no mark and takes none.
    [RuleFact("I-7", "K-2")]
    public async Task I7_a_restore_that_has_stopped_at_pruned_history_asks_for_no_mark_when_it_is_completed_again()
    {
        await using var w = await ModelWorld();
        var (restored, beforePruning) = await PeerPrunedWhileTheMarkWasPending(w);
        Assert.Equal(RestoreStep.PrunedHistory, (await w.Act(new CompleteRestore(restored))).Step);
        await w.PutBack(beforePruning);
        var stopped = await w.Replication(restored);

        Assert.Equal(RestoreStep.PrunedHistory, (await w.Act(new CompleteRestore(restored))).Step);

        var after = await w.Replication(restored);
        Assert.Empty(after.HighWaterMark);
        Assert.Equal(stopped with { Clocks = after.Clocks }, after);
    }

    /// <summary>A's backup, restored while its peer is out of reach, so that its mark is pending; B has pruned since what the replay needs, and is in reach again. B's backup is from before.</summary>
    private static async Task<(SiteRef Restored, BackupRef BeforePruning)> PeerPrunedWhileTheMarkWasPending(SpecWorld w)
    {
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "after the backup"));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        var beforePruning = await w.TakeBackup(w.B);
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Count > 0, "B to prune");
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(restored is { Step: RestoreStep.Adopted, Incarnation: not null }, "the restore to adopt");
        AssertSetup((await w.Replication(restored.Instance)).HighWaterMark.Count == 0, "its mark to be pending");
        await w.Heal(restored.Instance, w.B);
        return (restored.Instance, beforePruning);
    }

    /// <summary>A's backup of a state in which it had gone back, restored while B, which would show it, is out of reach, and isolated or with its mark pending; B is in reach again.</summary>
    private static async Task<SiteRef> WentBack(SpecWorld w, bool rejoin)
    {
        await w.Settle();
        var before = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "seen"));
        await w.Settle();
        await w.PutBack(before);
        await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "since"));
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = rejoin, StopBeforeReplay = rejoin });
        AssertSetup(restored.Step == (rejoin ? RestoreStep.Adopted : RestoreStep.OpenIsolated) && restored.Incarnation is not null, "the restore to adopt");
        await w.Heal(restored.Instance, w.B);
        return restored.Instance;
    }

    /// <summary>A restore that has learned from a pull, before it was completed, that another restore of its site has replaced it.</summary>
    private static async Task<SiteRef> Retired(SpecWorld w)
    {
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var first = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true })).Instance;
        await w.Elapse(TimeSpan.FromSeconds(1));
        var second = await w.Restore(new RestoreBackup(await w.TakeBackup(first)) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(second.Step == RestoreStep.Open, "the second restore to open");
        await w.Settle();
        await w.Pull(first, w.B);
        AssertSetup((await w.Replication(first)).ReadOnly == ReadOnlyReason.IncarnationRetired, "the first restore to know that it is retired");
        return first;
    }

    /// <summary>A restore whose peer is out of reach.</summary>
    private static async Task<SiteRef> MarkPending(SpecWorld w)
    {
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        return (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true })).Instance;
    }

    /// <summary>An isolated restore of A, whose peer has pruned what a replay would need.</summary>
    private static async Task<SiteRef> IsolatedBeforeWhatThePeerPruned(SpecWorld w)
    {
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "after the backup"));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Count > 0, "B to prune");
        var restored = await w.Restore(new RestoreBackup(backup));
        AssertSetup(restored.Step == RestoreStep.OpenIsolated, "the isolated restore to open");
        return restored.Instance;
    }

    private static async Task<SpecWorld> ModelWorld() =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
