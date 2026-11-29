using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using static Alexandria.Replication.Tests.Engine.Worlds;

namespace Alexandria.Replication.Tests.Engine;

// The engine's own tests (P0-19): what the engine does itself when the two actions of a race run on
// two threads, as they do on PostgreSQL (engine.md, "For P0-19"). They name no rule and no case.
public class ThreadedRaceTests
{
    // Each stop waits, at the fake's door, for another stop to arrive, or for a second. With nothing
    // to keep them apart, both actions find the instance running and both stop it, and the second
    // arrives within that second; kept apart, the second waits for the first to end and finds the
    // instance stopped.
    [Fact]
    public async Task On_threads_two_stops_of_one_instance_stop_it_once()
    {
        var (world, site) = await Create(databases: new RaceTests.ConcurrentWriters());
        await using var _ = world;
        var stops = 0;
        var another = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        site[A].BeforeStop = async () =>
        {
            if (Interlocked.Increment(ref stops) > 1)
            {
                another.TrySetResult();
                return;
            }

            await Task.WhenAny(another.Task, Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
        };
        var race = new RaceSpec<Done, Done>("two stops of A", async (w, i) =>
        {
            await w.Act(new StartInstance(A));
            Volatile.Write(ref stops, 0);
            another = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return new RacePair<Done, Done>(new StopInstance(A), new StopInstance(A));
        })
        {
            Repetitions = 3,
            Verify = (w, run) =>
            {
                Assert.Equal(1, Volatile.Read(ref stops));
                return Task.CompletedTask;
            },
        };

        var report = await world.Race(race);

        Assert.All(report.Runs, r => Assert.Equal("concurrent", r.Schedule));
        Assert.Equal(3, site.Entries("A stop").Count);
        Assert.Equal(3, world.Trace.Count(t => t == "stopped A"));
    }
}
