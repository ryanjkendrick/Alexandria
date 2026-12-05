using Alexandria.Core;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using static Alexandria.Replication.Tests.Engine.Worlds;

namespace Alexandria.Replication.Tests.Engine;

// The engine's own tests (P0-19): what the engine does itself when the two actions of a race run on
// two threads, as they do on PostgreSQL (engine.md, "Races on two threads"). They name no rule and no
// case. The fake product takes no counter, so its races are scheduled by their transactions' starts
// alone; the scheduler's handling of the exclusion is shown on PostgreSQL (OnPostgreSql).
public class ThreadedRaceTests
{
    // Each stop waits for its turn inside the host's Stop, as a host does before a transaction, while
    // the engine holds the instance's lifecycle. The other stop, given its turn, finds the lifecycle
    // held and waits for it; the scheduler then gives the holder its turn, and the second stop finds
    // the instance stopped. With nothing to keep them apart both would find it running and stop it.
    [Fact]
    public async Task On_threads_two_stops_of_one_instance_stop_it_once()
    {
        var (world, site) = await Create(databases: new RaceTests.ConcurrentWriters());
        await using var _ = world;
        var stops = 0;
        site[A].BeforeStop = async () =>
        {
            Interlocked.Increment(ref stops);
            await site[A].Context.Interleaving.Yield();
        };
        var race = new RaceSpec<Done, Done>("two stops of A", async (w, i) =>
        {
            await w.Act(new StartInstance(A));
            Volatile.Write(ref stops, 0);
            return new RacePair<Done, Done>(new StopInstance(A), new StopInstance(A));
        })
        {
            Repetitions = 6,
            Verify = (w, run) =>
            {
                Assert.Equal(1, Volatile.Read(ref stops));
                return Task.CompletedTask;
            },
        };

        var report = await world.Race(race);

        Assert.Equal(6, site.Entries("A stop").Count);
        Assert.Equal(6, world.Trace.Count(t => t == "stopped A"));
        Assert.Contains(report.Runs, r => r.Schedule.StartsWith('F'));
        Assert.Contains(report.Runs, r => r.Schedule.StartsWith('S'));
    }

    // Two builds set at one instance on two threads: each host sets its build and then waits for its turn
    // before it returns, as a re-projection's transactions do. Kept apart by the instance's lifecycle, the
    // build the engine records (which a restore replacing the instance takes) is the one the host runs;
    // with nothing to keep them apart, the engine could record the first while the host runs the second.
    [Fact]
    public async Task On_threads_two_builds_set_at_one_instance_leave_the_engine_and_the_host_with_the_same_build()
    {
        var (world, site) = await Create(databases: new RaceTests.ConcurrentWriters());
        await using var _ = world;
        site[A].AfterSetBuild = () => site[A].Context.Interleaving.Yield().AsTask();
        var one = SiteBuild.Current with { UnknownChangeTypes = new ValueSet<ChangeType>([new ChangeType(EntityKind.Page, OperationKind.Update)]) };
        var two = SiteBuild.Current with { UnknownChangeTypes = new ValueSet<ChangeType>([new ChangeType(EntityKind.Project, OperationKind.Update)]) };
        var race = new RaceSpec<Done, Done>(
            "two builds at A",
            (w, i) => Task.FromResult(new RacePair<Done, Done>(new SetBuild(A, one), new SetBuild(A, two))))
        {
            Repetitions = 12,
            Verify = async (w, run) =>
            {
                var host = (await w.Observe.Replication(A)).Build;
                var recorded = world.Trace.Last(t => t.StartsWith("recorded the build of A", StringComparison.Ordinal));
                Assert.EndsWith($"unknown [{string.Join(", ", host.UnknownChangeTypes.Select(t => t.ToString()))}]", recorded, StringComparison.Ordinal);
            },
        };

        var report = await world.Race(race);

        // A restore that replaces the instance takes the build the engine recorded.
        var host = (await world.Observe.Replication(A)).Build;
        var backup = await world.Act(new TakeBackup(A));
        var restored = await world.Act(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = true });
        Assert.Equal(host, (await world.Observe.Replication(restored.Instance)).Build);
        Assert.Contains(report.Runs, r => r.Schedule.StartsWith('F'));
        Assert.Contains(report.Runs, r => r.Schedule.StartsWith('S'));
    }

    // The watchdog of the threaded path: an action given its turn that never reaches its next stop (here
    // a write that waits for something nobody will give it) fails the race within the bound, with what
    // each action was doing; the race never hangs.
    [Fact]
    public async Task On_threads_a_race_that_makes_no_progress_fails_within_the_watchdog_and_says_what_each_action_was_doing()
    {
        var (world, site) = await Create(databases: new RaceTests.ConcurrentWriters(), raceWatchdog: TimeSpan.FromSeconds(1));
        await using var _ = world;
        var never = new TaskCompletionSource();
        site[A].BeforeWrite = () => never.Task;
        var race = new RaceSpec<WriteOutcome<EntityRef>, WriteOutcome<EntityRef>>(
            "two writes, one stuck",
            (w, i) => Task.FromResult(new RacePair<WriteOutcome<EntityRef>, WriteOutcome<EntityRef>>(Project(w, A, "f"), Project(w, A, "s"))))
        {
            Repetitions = 1,
        };

        var started = DateTime.UtcNow;
        var failure = await Assert.ThrowsAsync<RaceFailedException>(() => world.Race(race));

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(20), "The stalled race failed within the watchdog's bound, not at a test's limit.");
        var stalled = Assert.IsType<RaceStalledException>(failure.InnerException);
        Assert.Contains("made no progress for", stalled.Message, StringComparison.Ordinal);
        Assert.Contains("Action F: ", stalled.Message, StringComparison.Ordinal);
        Assert.Contains("Action S: ", stalled.Message, StringComparison.Ordinal);
        Assert.Contains("running its turn", stalled.Message, StringComparison.Ordinal);
        Assert.Contains("waiting for its turn, at its start or at a transaction's start", stalled.Message, StringComparison.Ordinal);
        never.TrySetResult();
    }
}
