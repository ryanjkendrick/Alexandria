using System.Data.Common;
using Alexandria.Core;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Alexandria.Replication.Tests.OnPostgreSql;

// The engine's own tests of races on two threads against PostgreSQL (P0-19, part 2): the watchdog with
// a real lock, the scheduler's handling of the exclusion, and the guard on the order of a writer's locks.
// They name no rule and no case. Each runs on the server ALEXANDRIA_TEST_POSTGRES names, whatever
// provider the run uses, and is skipped where no server is configured, with a reason that begins
// "PostgreSQL:".
public sealed class ThreadedRaceOnPostgreSqlTests
{
    private static readonly SiteRef A = new("A");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>A world on the configured server whose instances' databases the test can reach, with the given change to every store.</summary>
    private static async Task<(SimulatedWorld World, IReadOnlyDictionary<SiteRef, SiteDatabase> Databases)> World(
        TimeSpan? raceWatchdog = null, Func<SiteHostContext, IReadOnlyList<IInterceptor>>? mutation = null)
    {
        var databases = new Dictionary<SiteRef, SiteDatabase>();
        var product = new ProductSite
        {
            Mutation = context =>
            {
                lock (databases)
                {
                    databases[context.Instance] = context.Database;
                }

                return mutation?.Invoke(context) ?? [];
            },
        };
        var world = await new SimulationEngine(product, PostgreSqlDatabaseProvider.FromEnvironment(), raceWatchdog).CreateAsync(WorldSpec.TwoSites, Cancel);
        return ((SimulatedWorld)world, databases);
    }

    private static RaceSpec<WriteOutcome<EntityRef>, WriteOutcome<EntityRef>> TwoCreationsAtA(int repetitions) =>
        new("two project creations at A", (w, i) => Task.FromResult(new RacePair<WriteOutcome<EntityRef>, WriteOutcome<EntityRef>>(
            new CreateProject(A, w.Administrator, $"f{i}", $"F {i}"),
            new CreateProject(A, w.Administrator, $"s{i}", $"S {i}"))))
        {
            Repetitions = repetitions,
        };

    // Another session holds A's counter, so the action given the first turn waits for its lock: the race
    // makes no progress, and within the watchdog's bound (shorter here than the lock timeout) it fails with
    // the statement the action waits at, its session, what the server says the session waits for, and the
    // session that blocks it.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task A_race_stuck_on_a_lock_fails_within_the_watchdog_naming_the_statement_and_the_session_that_holds_the_lock()
    {
        var (world, databases) = await World(raceWatchdog: TimeSpan.FromSeconds(2));
        await using var _ = world;
        await using var holder = new NpgsqlConnection(databases[A].ConnectionString);
        await holder.OpenAsync(Cancel);
        await using var transaction = await holder.BeginTransactionAsync(Cancel);
        await using (var take = new NpgsqlCommand("UPDATE \"SiteCounter\" SET \"NextSequence\" = \"NextSequence\"", holder, transaction))
        {
            await take.ExecuteNonQueryAsync(Cancel);
        }

        var failure = await Assert.ThrowsAsync<RaceFailedException>(() => world.Race(TwoCreationsAtA(1)));
        await transaction.RollbackAsync(Cancel);

        var stalled = Assert.IsType<RaceStalledException>(failure.InnerException);
        Assert.Contains("made no progress for", stalled.Message, StringComparison.Ordinal);
        Assert.Contains("for a statement at A (server session", stalled.Message, StringComparison.Ordinal);
        Assert.Contains("UPDATE \"SiteCounter\"", stalled.Message, StringComparison.Ordinal);
        Assert.Contains("waiting for Lock/", stalled.Message, StringComparison.Ordinal);
        Assert.Contains($"blocked by [{holder.ProcessID}]", stalled.Message, StringComparison.Ordinal);
        Assert.Contains($"blocking session {holder.ProcessID}", stalled.Message, StringComparison.Ordinal);
        Assert.Contains("waiting for its turn", stalled.Message, StringComparison.Ordinal);
    }

    // Two writers at one site: over the repetitions each is let through the exclusion first, some turns
    // overlap, and in some the second asks for the counter while the first holds it and so waits for its
    // lock in the server; whatever the order, their sequences and HLCs agree and no sequence is taken twice.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task Two_writers_at_one_site_run_in_both_orders_and_the_second_waits_for_the_counter_in_the_server()
    {
        var (world, _) = await World();
        await using var _ = world;

        var report = await world.Race(TwoCreationsAtA(40) with
        {
            Verify = (w, run) =>
            {
                Assert.Null(run.First.Refusal);
                Assert.Null(run.Second.Refusal);
                var first = Assert.Single(run.First.Changes);
                var second = Assert.Single(run.Second.Changes);
                Assert.NotEqual(first.Coordinates.Sequence, second.Coordinates.Sequence);
                Assert.Equal(first.Coordinates.Sequence < second.Coordinates.Sequence, first.Hlc < second.Hlc);
                return Task.CompletedTask;
            },
        });

        var orders = world.Trace.Where(t => t.Contains(" order ", StringComparison.Ordinal)).ToList();
        Assert.Equal(40, orders.Count);
        Assert.Contains(orders, o => o.Contains("order F first at A", StringComparison.Ordinal));
        Assert.Contains(orders, o => o.Contains("order S first at A", StringComparison.Ordinal));
        Assert.Contains(report.Runs, r => r.Schedule.Contains('+', StringComparison.Ordinal));
        Assert.Contains(orders, o => o.EndsWith("one waited for the counter the other held", StringComparison.Ordinal));
    }

    // The guard on the order of a writer's locks: a change from test code that sends a statement before the
    // counter's, in the same command, fails the disposal of the database the writer used, naming the statement.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task A_writer_that_sends_anything_before_the_counter_fails_the_disposal_of_its_database()
    {
        var (world, _) = await World(mutation: _ => [new SelectBeforeTheCounter()]);
        var disposed = false;
        try
        {
            Assert.Null((await world.Act(new CreateProject(A, world.Administrator, "late", "Late"))).Refusal);
            disposed = true;
            var failure = await Record.ExceptionAsync(() => world.DisposeAsync().AsTask());
            var all = failure is AggregateException many ? many.InnerExceptions : failure is null ? [] : [failure];
            Assert.Contains(all, e => e.Message.Contains("before the one that takes the counter", StringComparison.Ordinal)
                && e.Message.Contains("SELECT 1;", StringComparison.Ordinal));
        }
        finally
        {
            if (!disposed)
            {
                await Record.ExceptionAsync(() => world.DisposeAsync().AsTask());
            }
        }
    }

    /// <summary>Sends <c>SELECT 1</c> ahead of the counter's statement, in its command: what the guard must catch.</summary>
    private sealed class SelectBeforeTheCounter : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.Transaction is not null && command.CommandText.TrimStart().StartsWith("UPDATE \"SiteCounter\" AS", StringComparison.Ordinal))
            {
                command.CommandText = "SELECT 1; " + command.CommandText;
            }

            return ValueTask.FromResult(result);
        }
    }
}
