using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Model;

// Rules I-7 (a responder serves a stream only from where it holds it without a gap, and a restore
// whose peer has pruned what its replay needs stops at the pruned-history check and is seeded), K-1
// (a backup older than the minimum age may need history its peer has pruned) and, for the retry of
// a refused adoption, T-5 and I-9 as ruled in P0-11. Alert PrunedHistory.
public sealed class RestoreModelTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // B is backed up, then A writes x, B takes it and acknowledges it, and 91 days pass: A prunes x,
    // and with it everything B's backup lacks. B is restored with a rejoin. A no longer holds what
    // the replay needs, so the restore stops at the pruned-history check with the alert, replays
    // nothing, and a pull brings no change across the gap.
    [RuleFact("I-7", "K-1")]
    public async Task I7_a_restore_whose_peer_has_pruned_what_its_replay_needs_stops_at_the_pruned_history_check_and_replays_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var x = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"))).Last();
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        Assert.Contains((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });

        Assert.Equal(RestoreStep.PrunedHistory, restored.Step);
        (await w.Report(restored.Instance)).AssertAlertActive(AlertKind.PrunedHistory);
        var pull = await w.Pull(restored.Instance, w.A);
        Assert.DoesNotContain(pull.Delivered, d => d.Change.Id == x.Id);
        Assert.Null(await w.StoredChange(restored.Instance, x));
        Assert.Equal(RestoreStep.PrunedHistory, (await w.Act(new CompleteRestore(restored.Instance))).Step);
    }

    // The same world with nothing pruned: the check passes, and the restore replays and opens.
    [RuleFact("I-7")]
    public async Task I7_a_restore_whose_peer_still_holds_what_its_replay_needs_passes_the_pruned_history_check()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var x = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"))).Last();
        await w.Settle();

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });

        Assert.Equal(RestoreStep.Adopted, restored.Step);
        await w.CompleteAssertOpen(restored.Instance, w.A);
        (await w.Disposition(restored.Instance, x)).AssertDisposition(ChangeDisposition.Applied, "x, replayed to the restored instance");
        (await w.Report(restored.Instance)).AssertNoActiveAlert(AlertKind.PrunedHistory);
    }

    // A seed loaded two hours after its export, its exporter out of reach and the operating system's
    // flag off, is refused as uncorroborated. The operating system then reports its clock
    // synchronised, and completing the restore attempts the adoption again with what the load had:
    // it is adopted, and the instance opens.
    [RuleFact("T-5", "I-9")]
    public async Task T5_completing_a_load_whose_adoption_was_refused_attempts_the_adoption_again()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { Sites = new ValueList<SiteSpec>([new SiteSpec("A"), new SiteSpec("B") { OperatingSystemSynchronised = false }]) });
        var export = await w.ExportSeed(w.A);
        await w.Elapse(TimeSpan.FromHours(2));
        await w.Cut(w.A, w.B);
        var seeded = await w.Act(new SeedSite(export, w.B) { StopBeforeReplay = true });
        var refusal = new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.ClockUncorroborated };
        Assert.Equal(refusal, seeded.Refusal);
        Assert.Equal(refusal, (await w.Act(new CompleteRestore(seeded.Instance))).Refusal);

        await w.Clock(seeded.Instance, new ClockStep.SetOperatingSystemSynchronised(true));
        var completed = await w.Act(new CompleteRestore(seeded.Instance));

        Assert.Null(completed.Refusal);
        Assert.Equal(RestoreStep.Open, completed.Step);
        Assert.NotNull(completed.Incarnation);
    }
}
