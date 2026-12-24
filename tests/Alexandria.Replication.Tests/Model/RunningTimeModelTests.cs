using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Model;

// The store at the interval in the model (K-2; decisions 116 and 120). These run on the model alone, whichever implementation the run selects.
public sealed class RunningTimeModelTests
{
    // "At least every five minutes by each process that runs, in a transaction of its own where the process has stored nothing else in that time" (K-2): a store at the
    // interval is a store, so the next is due five minutes after it.
    [RuleFact("K-2")]
    public async Task The_interval_runs_from_the_last_store_at_the_interval_too()
    {
        await using var w = await ModelWorld();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "project", "Project"));
        await w.Elapse(TimeSpan.FromMinutes(5));
        await w.Act(new StoreRunningTime(w.A));
        var stored = await Reading(w, w.A);

        await w.Elapse(TimeSpan.FromMinutes(4));
        await w.Act(new StoreRunningTime(w.A));
        var atFour = await w.TakeBackup(w.A);
        await w.Elapse(TimeSpan.FromMinutes(1));
        await w.Act(new StoreRunningTime(w.A));
        var atFive = await w.TakeBackup(w.A);

        Assert.Equal(stored, await Stored(w, atFour));
        Assert.Equal(stored + TimeSpan.FromMinutes(5), await Stored(w, atFive));
    }

    // The counter "advances only while the service runs and the machine is awake" (K-2), so a suspend brings nothing to store.
    [RuleFact("K-2")]
    public async Task Time_suspended_does_not_make_a_store_due()
    {
        await using var w = await ModelWorld();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "project", "Project"));
        var stored = await Reading(w, w.A);
        await w.Clock(w.A, new ClockStep.Suspend(TimeSpan.FromHours(1)));
        await w.Elapse(w.A, TimeSpan.FromMinutes(1));

        await w.Act(new StoreRunningTime(w.A));

        Assert.Equal(stored, await Stored(w, await w.TakeBackup(w.A)));
    }

    // A store at the interval stores the counter and nothing else: no change, no register, no cursor.
    [RuleFact("K-2")]
    public async Task A_store_at_the_interval_logs_nothing()
    {
        await using var w = await ModelWorld();
        await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Elapse(TimeSpan.FromMinutes(6));
        var logged = (await w.Log(w.A)).Changes.Count;
        var before = await w.Registers(w.A);

        await w.Act(new StoreRunningTime(w.A));

        Assert.Equal(logged, (await w.Log(w.A)).Changes.Count);
        Assert.Equal(before, await w.Registers(w.A));
    }

    private static async Task<TimeSpan> Reading(SpecWorld w, SiteRef instance) => (await w.Replication(instance)).Clocks.RunningTime.Elapsed;

    /// <summary>The counter as the instance had last stored it when the backup was taken, which a restore starts from.</summary>
    private static async Task<TimeSpan> Stored(SpecWorld w, BackupRef backup)
    {
        var restored = await w.Restore(new RestoreBackup(backup) { StopBeforeReplay = true });
        return await Reading(w, restored.Instance);
    }

    private static async Task<SpecWorld> ModelWorld(WorldSpec? spec = null) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(spec ?? WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
