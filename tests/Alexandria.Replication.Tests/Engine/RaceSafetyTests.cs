using Alexandria.Core;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using static Alexandria.Replication.Tests.Engine.Worlds;

namespace Alexandria.Replication.Tests.Engine;

// The engine's own tests (P0-5): a race never hangs. A host that breaks the obligations of
// IInterleaving makes the race fail with the repetition's index, seed and schedule. They name no
// rule and no case.
public class RaceSafetyTests
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromMilliseconds(300);

    private static RaceSpec<WriteOutcome<EntityRef>, WriteOutcome<EntityRef>> TwoWrites(int repetitions) =>
        new("two writes at A", (w, i) => Task.FromResult(
            new RacePair<WriteOutcome<EntityRef>, WriteOutcome<EntityRef>>(Project(w, A, $"first{i}"), Project(w, A, $"second{i}"))))
        {
            Repetitions = repetitions,
        };

    // The second yield is made in the parked action's own flow while the other action holds the turn.
    // The scheduler runs one action at a time and resumes the parked one only when the running one
    // parks or ends, so at that moment the first action is parked at its yield whatever the timing.
    // (Two yields issued back to back by the action itself, as ParallelYields does, depend on the
    // scheduler not resuming the first before the second is made, which load can upset: P0-16.)
    // Which repetition first starts the second action while the first is parked depends on the seed
    // alone; a repetition in which the first action ends before the second starts makes no second yield.
    [Fact]
    public async Task A_second_yield_from_one_action_while_it_is_parked_fails_the_race()
    {
        var (world, site) = await Create();
        await using var _ = world;
        var host = site[A];
        ExecutionContext? parked = null;
        var firstEnded = false;
        host.BeforeWrite = () =>
        {
            if (parked is null)
            {
                parked = ExecutionContext.Capture();
                return Task.CompletedTask;
            }

            if (firstEnded)
            {
                return Task.CompletedTask;
            }

            ValueTask second = default;
            ExecutionContext.Run(parked!, _ => second = host.Context.Interleaving.Yield(), null);
            return second.AsTask();
        };
        host.AfterWrite = () => firstEnded = parked is not null;
        var race = new RaceSpec<WriteOutcome<EntityRef>, WriteOutcome<EntityRef>>("two writes at A", (w, i) =>
        {
            (parked, firstEnded) = (null, false);
            return Task.FromResult(new RacePair<WriteOutcome<EntityRef>, WriteOutcome<EntityRef>>(Project(w, A, $"first{i}"), Project(w, A, $"second{i}")));
        })
        {
            Repetitions = 20,
        };

        var error = await Assert.ThrowsAsync<RaceFailedException>(() => world.Race(race));

        var inner = Assert.IsType<InvalidOperationException>(error.InnerException);
        Assert.Contains("Parallel work inside a race action", inner.Message, StringComparison.Ordinal);
        Assert.Contains("yielded again while already parked", inner.Message, StringComparison.Ordinal);
        Assert.Matches(@"at repetition \d+ \(seed \d+\)", error.Message);
    }

    [Fact]
    public async Task An_action_waiting_for_what_the_parked_action_holds_stalls_and_the_watchdog_fails_the_race()
    {
        var (world, site) = await Create(raceWatchdog: Watchdog);
        await using var _ = world;
        using var gate = new SemaphoreSlim(1);
        site[A].BeforeWrite = () => gate.WaitAsync();
        site[A].AfterWrite = () => gate.Release();

        var error = await Assert.ThrowsAsync<RaceFailedException>(() => world.Race(TwoWrites(30)));

        var stalled = Assert.IsType<RaceStalledException>(error.InnerException);
        Assert.Contains("neither parked nor ended", stalled.Message, StringComparison.Ordinal);
        Assert.Contains("Schedule so far: ", stalled.Message, StringComparison.Ordinal);
        Assert.Matches(@"[FS] holds the turn, and [FS] is parked\. The thread pool has \d+ threads, and \d+ work items wait for one\.", stalled.Message);
        Assert.Matches(@"at repetition \d+ \(seed \d+\)", error.Message);
    }

    [Fact]
    public async Task A_transaction_held_across_a_yield_fails_the_race_instead_of_hanging()
    {
        var (world, site) = await Create(raceWatchdog: Watchdog);
        await using var _ = world;
        site[A].YieldInsideTransaction = true;

        var error = await Assert.ThrowsAsync<RaceFailedException>(() => world.Race(TwoWrites(30)));

        // The other action meets the held write lock and waits on SQLite's busy timeout; the watchdog ends it.
        Assert.IsType<RaceStalledException>(error.InnerException);
    }

    [Fact]
    public async Task A_yield_from_work_that_lost_the_action_flow_fails_the_race_but_not_an_ordinary_action()
    {
        var (world, site) = await Create();
        await using var _ = world;
        site[A].YieldWithoutFlow = true;

        Assert.True((await world.Act(Project(world, A, "alone"))).IsCommitted);
        var error = await Assert.ThrowsAsync<RaceFailedException>(() => world.Race(TwoWrites(3)));

        var inner = Assert.IsType<InvalidOperationException>(error.InnerException);
        Assert.Contains("outside the race's two actions", inner.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_well_behaved_race_is_untouched_by_the_watchdog()
    {
        var (world, site) = await Create(configure: host => host.TransactionsPerWrite = 2);
        await using var _ = world;

        var report = await world.Race(TwoWrites(10));

        Assert.Equal(10, report.Runs.Count);
        Assert.Equal(40, site.Entries("A CreateProject transaction").Count);
    }
}
