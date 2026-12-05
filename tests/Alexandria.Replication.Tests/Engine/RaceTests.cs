using Alexandria.Core;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using static Alexandria.Replication.Tests.Engine.Worlds;

namespace Alexandria.Replication.Tests.Engine;

// The engine's own tests (P0-5): the race scheduler. Each fake write is two transactions on the
// instance's in-memory SQLite database, each preceded by an interleaving point. They name no rule
// and no case.
public class RaceTests
{
    private static RaceSpec<WriteOutcome<EntityRef>, WriteOutcome<EntityRef>> TwoWrites(int repetitions, ulong seed) =>
        new("two writes at A", (w, i) => Task.FromResult(
            new RacePair<WriteOutcome<EntityRef>, WriteOutcome<EntityRef>>(Project(w, A, $"first{i}"), Project(w, A, $"second{i}"))))
        {
            Repetitions = repetitions,
            Seed = seed,
        };

    private static Task<(Alexandria.Simulation.Engine.SimulatedWorld World, FakeSite Site)> TwoTransactions() =>
        Create(configure: host => host.TransactionsPerWrite = 2);

    /// <summary>Which write, F or S, made each commit of one repetition, in commit order, from the fake's journal.</summary>
    private static string Commits(FakeSite site, int repetition) =>
        string.Join(" ", site.Entries("A CreateProject transaction")
            .Where(e => e.Contains($"RequestedKey = first{repetition},", StringComparison.Ordinal)
                || e.Contains($"RequestedKey = second{repetition},", StringComparison.Ordinal))
            .Select(e => e.Contains("RequestedKey = first", StringComparison.Ordinal) ? "F" : "S"));

    [Fact]
    public async Task A_race_explores_more_than_one_interleaving()
    {
        var (world, site) = await TwoTransactions();
        await using var _ = world;

        var report = await world.Race(TwoWrites(20, 1));

        Assert.Equal(20, report.Runs.Count);
        Assert.True(report.Runs.Select(r => r.Schedule).Distinct().Count() > 2, string.Join(" | ", report.Runs.Select(r => r.Schedule)));
        Assert.All(report.Runs, r => Assert.True(r.First.IsCommitted && r.Second.IsCommitted));
        Assert.All(report.Runs, r => Assert.Equal(3, r.Schedule.Split(' ').Count(t => t == "F")));
        Assert.Equal(80, site.Entries("A CreateProject").Count);
    }

    [Fact]
    public async Task The_first_repetition_has_the_spec_seed_and_every_repetition_its_own()
    {
        var (world, _) = await TwoTransactions();
        await using var _ = world;

        var report = await world.Race(TwoWrites(10, 99));

        Assert.Equal(99UL, report.Runs[0].Seed);
        Assert.Equal(10, report.Runs.Select(r => r.Seed).Distinct().Count());
        Assert.Equal(Enumerable.Range(0, 10), report.Runs.Select(r => r.Repetition));
    }

    [Fact]
    public async Task A_repetition_replays_alone_from_its_seed()
    {
        var (world, site) = await TwoTransactions();
        await using var first = world;
        var report = await world.Race(TwoWrites(20, 7));
        var chosen = report.Runs.First(r => r.Schedule != report.Runs[0].Schedule);

        var (again, againSite) = await TwoTransactions();
        await using var second = again;
        var replay = await again.Race(TwoWrites(1, chosen.Seed));

        Assert.Equal(chosen.Schedule, Assert.Single(replay.Runs).Schedule);
        Assert.Equal(chosen.Seed, replay.Runs[0].Seed);
        Assert.Equal(Commits(site, chosen.Repetition), Commits(againSite, 0));
    }

    [Fact]
    public async Task Transactions_commit_in_the_order_the_schedule_gives()
    {
        var (world, site) = await TwoTransactions();
        await using var _ = world;

        var report = await world.Race(TwoWrites(10, 100));

        foreach (var run in report.Runs)
        {
            // An action's first turn runs it to its first interleaving point; each later turn commits one transaction.
            var turns = run.Schedule.Split(' ');
            var expected = turns.Where((turn, i) => Array.IndexOf(turns, turn) != i);
            Assert.Equal(string.Join(" ", expected), Commits(site, run.Repetition));
        }
    }

    [Fact]
    public async Task Prepare_may_act_and_Verify_may_only_observe()
    {
        var (world, _) = await TwoTransactions();
        await using var _ = world;
        var prepared = TwoWrites(2, 1) with
        {
            Prepare = async (w, i) =>
            {
                await w.Act(Project(w, B, $"prepared{i}"));
                return new RacePair<WriteOutcome<EntityRef>, WriteOutcome<EntityRef>>(Project(w, A, "f"), Project(w, A, "s"));
            },
            Verify = async (w, run) => await w.Observe.State(A),
        };
        Assert.Equal(2, (await world.Race(prepared)).Runs.Count);

        var acting = prepared with { Verify = async (w, run) => await w.Act(Project(w, A, "not allowed")) };
        var refused = await Assert.ThrowsAsync<RaceFailedException>(() => world.Race(acting));
        Assert.IsType<InvalidOperationException>(refused.InnerException);
    }

    [Fact]
    public async Task A_verification_that_throws_fails_the_race()
    {
        var (world, _) = await TwoTransactions();
        await using var _ = world;
        var failing = TwoWrites(3, 1) with { Verify = (w, run) => throw new InvalidOperationException($"repetition {run.Repetition}") };

        var error = await Assert.ThrowsAsync<RaceFailedException>(() => world.Race(failing));

        Assert.Equal("repetition 0", error.InnerException?.Message);
        Assert.Contains("at repetition 0 (seed 1)", error.Message, StringComparison.Ordinal);
        Assert.Contains("Seed = 1 and Repetitions = 1", error.Message, StringComparison.Ordinal);
    }

    // On two threads too, no transaction begins without the scheduler's leave, and which action is let
    // through first is drawn from the repetition's seed: each write's turns are its start and its one
    // transaction, and the fake takes no counter, so no turn overlaps.
    [Fact]
    public async Task On_a_provider_whose_writers_run_concurrently_each_transaction_begins_when_the_seed_says()
    {
        var (world, _) = await Create(databases: new ConcurrentWriters());
        await using var _ = world;

        var report = await world.Race(TwoWrites(8, 1));

        Assert.All(report.Runs, r => Assert.Equal(2, r.Schedule.Split(' ').Count(t => t == "F")));
        Assert.All(report.Runs, r => Assert.Equal(2, r.Schedule.Split(' ').Count(t => t == "S")));
        Assert.Contains(report.Runs, r => r.Schedule.StartsWith('F'));
        Assert.Contains(report.Runs, r => r.Schedule.StartsWith('S'));
        Assert.True(report.Runs.Select(r => r.Schedule).Distinct().Count() > 2, string.Join(", ", report.Runs.Select(r => r.Schedule)));
    }

    /// <summary>In-memory SQLite presented as a provider with concurrent writers, for the threaded strategy.</summary>
    internal sealed class ConcurrentWriters : ISiteDatabaseProvider
    {
        private readonly SqliteMemoryDatabaseProvider _inner = new();

        public string Name => _inner.Name;

        public bool RunsWritersConcurrently => true;

        public Task<SiteDatabase> Create() => _inner.Create();

        public Task<DatabaseSnapshot> Snapshot(SiteDatabase database) => _inner.Snapshot(database);

        public Task<SiteDatabase> Restore(DatabaseSnapshot snapshot) => _inner.Restore(snapshot);
    }
}
