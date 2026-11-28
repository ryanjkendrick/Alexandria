using Alexandria.Core;
using Alexandria.Replication.Seeds;
using Alexandria.Replication.Tests.Engine;
using Alexandria.Replication.Tests.Product;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;
using Npgsql;

namespace Alexandria.Replication.Tests.OnPostgreSql;

// The harness's PostgreSQL provider (P0-19, part 1, item 1) and the one item of part 1's list that
// needs a site service rather than a store (item 5: a seed export taken during writes is the state of
// one moment). Each runs on the server ALEXANDRIA_TEST_POSTGRES names, whatever provider the run
// uses, and is skipped where no server is configured (the Windows runner), with a reason that begins
// "PostgreSQL:".
public sealed class PostgreSqlProviderTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static string Connection => Environment.GetEnvironmentVariable(PostgreSqlDatabaseProvider.ConnectionVariable)!;

    /// <summary>
    /// A provider on the configured server that no other test of this process uses: another connection
    /// string is another server to the provider, and so a run of its own, whose databases are this test's
    /// alone. The test ends the run when it is done (<see cref="PostgreSqlDatabaseProvider.EndRun"/>).
    /// </summary>
    private static PostgreSqlDatabaseProvider OwnProvider() => new(OwnConnection());

    private static string OwnConnection() => new NpgsqlConnectionStringBuilder(Connection)
    {
        ApplicationName = "provider-test-" + Guid.NewGuid().ToString("N"),
    }.ConnectionString;

    // A world's databases are in use while it lives; disposed, each is emptied (no table left), renamed and
    // free for the next world, which gets one of them rather than a new one.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task A_world_empties_renames_and_frees_every_database_it_used_when_it_is_disposed()
    {
        var provider = OwnProvider();
        try
        {
            IReadOnlyList<string> used;
            await using (var world = await new SimulationEngine(new ProductSite(), provider).CreateAsync(WorldSpec.TwoSites, Cancel))
            {
                await world.Act(new TakeBackup(new SiteRef("A")));
                used = await provider.InUse();
                Assert.Equal(3, used.Count);
                foreach (var name in used)
                {
                    Assert.True(await provider.Tables(name) > 0, name);
                }
            }

            Assert.Empty(await provider.InUse());
            var free = await provider.Free();
            Assert.Equal(3, free.Count);
            Assert.Empty(free.Intersect(used));
            foreach (var name in used)
            {
                Assert.Null(await provider.Tables(name));
            }

            foreach (var name in free)
            {
                Assert.Equal(0L, await provider.Tables(name));
            }

            await using (var again = await new SimulationEngine(new ProductSite(), provider).CreateAsync(WorldSpec.TwoSites, Cancel))
            {
                Assert.Subset(free.ToHashSet(), (await provider.InUse()).ToHashSet());
                Assert.NotNull(await again.Observe.State(new SiteRef("A")));
            }
        }
        finally
        {
            await provider.EndRun();
        }
    }

    // The review's P1: a client that still holds a disposed database's connection string (a test that
    // left work running when it failed) reaches nothing, as after a drop, rather than the next world's
    // database.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task A_disposed_databases_connection_string_reaches_nothing()
    {
        var provider = OwnProvider();
        try
        {
            var first = await provider.Create();
            var stale = first.ConnectionString;
            await first.DisposeAsync();
            await using var next = await provider.Create();

            Assert.NotEqual(stale, next.ConnectionString);
            await using var connection = new NpgsqlConnection(stale);
            var refused = await Assert.ThrowsAsync<PostgresException>(() => connection.OpenAsync(Cancel));
            Assert.Equal(PostgresErrorCodes.InvalidCatalogName, refused.SqlState);
        }
        finally
        {
            await provider.EndRun();
        }
    }

    // The second site's seed load fails, after both sites' databases were made: the world that was never
    // returned empties and frees them all the same.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task A_world_that_fails_while_it_is_built_frees_what_it_used()
    {
        var provider = OwnProvider();
        try
        {
            var site = new FakeSite
            {
                OnCreate = host =>
                {
                    host.TransactionsPerWrite = 0;
                    if (host.Me.Name == "B")
                    {
                        host.Missing.Add(nameof(host.LoadSeed));
                    }
                },
            };

            await Assert.ThrowsAsync<NotImplementedException>(() => new SimulationEngine(site, provider).CreateAsync(WorldSpec.TwoSites, Cancel));

            Assert.Empty(await provider.InUse());
            Assert.Equal(2, (await provider.Free()).Count);
            Assert.Equal(2, site.Entries("disposed").Count);
            Assert.Equal(0, (await provider.Admission()).Admitted);
        }
        finally
        {
            await provider.EndRun();
        }
    }

    // A database of a run that holds no session, with the provider's comment, is dropped by the sweep a new
    // run begins in the background at its first contact; none of a run that holds one (this process's own
    // runs among them) is. Which databases are the sweep's is shown without a server by the name tests; here
    // one database is made and dropped, so that the test waits for one checkpoint at most.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task A_new_run_drops_in_the_background_the_databases_of_runs_that_have_ended_and_no_others()
    {
        var mine = await TestDatabases.PostgreSql.Run();
        await using var administration = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(Connection) { CommandTimeout = 0 }.ConnectionString);
        var ended = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{PostgreSqlDatabaseProvider.NamePrefix}20200101000000_{Random.Shared.Next():x8}_1");
        await administration.CreateCommand($"CREATE DATABASE \"{ended}\"").ExecuteNonQueryAsync(Cancel);
        await administration.CreateCommand($"COMMENT ON DATABASE \"{ended}\" IS '{PostgreSqlDatabaseProvider.Marker}'").ExecuteNonQueryAsync(Cancel);
        var fresh = OwnProvider();
        try
        {
            var swept = await fresh.Swept();

            Assert.Null(swept.Failure);
            Assert.Contains(ended, swept.Dropped);
            Assert.DoesNotContain(swept.Dropped, d => PostgreSqlDatabaseProvider.TryParseName(d, out var run) && (run == mine || run == fresh.Run().Result));
            Assert.Equal(0L, (long)(await administration.CreateCommand($"SELECT count(*) FROM pg_database WHERE datname = '{ended}'").ExecuteScalarAsync(Cancel))!);
        }
        finally
        {
            await fresh.EndRun();
        }
    }

    // The second review's 20: a run that begins while another run's sweep is between its two reads keeps its
    // databases. The sweep is held between them while a second run opens its session and makes a database; read
    // in the other order (the live runs first), that database would be listed with its run unseen, and dropped.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task A_run_that_begins_during_another_runs_sweep_keeps_its_databases()
    {
        var connection = OwnConnection();
        var sweeping = new PostgreSqlDatabaseProvider(connection);
        var beginning = OwnProvider();
        string? made = null;
        SiteDatabase? database = null;
        PostgreSqlDatabaseProvider.PauseSweepBetweenItsReads(connection, async () =>
        {
            database = await beginning.Create();
            made = new NpgsqlConnectionStringBuilder(database.ConnectionString).Database;
        });
        try
        {
            var swept = await sweeping.Swept();

            Assert.Null(swept.Failure);
            Assert.NotNull(made);
            Assert.DoesNotContain(made, swept.Dropped);
            Assert.NotNull(await beginning.Tables(made));
        }
        finally
        {
            if (database is not null)
            {
                await database.DisposeAsync();
            }

            await beginning.EndRun();
            await sweeping.EndRun();
        }
    }

    // The second review's 21: with so many runs on the server that a run's share holds no test, a new test waits
    // for room rather than failing, and is admitted once the other runs end. Five runs are begun beside this
    // process's own, which leaves each a share of no test on a server of 100 connections.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task A_test_waits_for_room_while_other_runs_fill_the_server_and_is_admitted_when_they_end()
    {
        var others = Enumerable.Range(0, 5).Select(_ => OwnProvider()).ToList();
        var waiting = OwnProvider();
        SiteDatabase? database = null;
        try
        {
            foreach (var other in others)
            {
                await other.Run();
            }

            await waiting.Run();
            var (capacity, _) = await waiting.Admission();
            Assert.Equal(0, capacity);
            var create = waiting.Create();
            await Task.WhenAny(create, Task.Delay(TimeSpan.FromSeconds(3), Cancel));
            Assert.False(create.IsCompleted, create.Exception?.GetBaseException().Message ?? "The test was admitted with no room.");

            foreach (var other in others)
            {
                await other.EndRun();
            }

            database = await create.WaitAsync(TimeSpan.FromSeconds(120), Cancel);
            Assert.NotNull(await waiting.Tables(new NpgsqlConnectionStringBuilder(database.ConnectionString).Database!));
        }
        finally
        {
            foreach (var other in others)
            {
                await other.EndRun();
            }

            if (database is not null)
            {
                await database.DisposeAsync();
            }

            await waiting.EndRun();
        }
    }

    // One failure must not become a run of hours. The run's own tests fill its share of the server and none
    // of them is admitted or released for the bound (five seconds here) while another test waits: that wait
    // fails then, naming them. Their databases are taken back: a statement still running on one fails, its
    // connection string reaches nothing, and each test is told why when it disposes its database. Every later
    // test of the run fails at once rather than waiting.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task A_run_whose_admitted_tests_make_no_progress_fails_every_wait_for_room_and_takes_their_databases_back()
    {
        // The run admits two tests at once, whatever the server's share would be with the other runs on it; it
        // takes nothing back for being idle within the test's time.
        var test = new AsyncLocal<object?>();
        var bounds = new PostgreSqlDatabaseProvider.RunBounds(NoProgress: TimeSpan.FromSeconds(5), Idle: TimeSpan.FromMinutes(10), Capacity: 2);
        var provider = new PostgreSqlDatabaseProvider(OwnConnection(), bounds, () => test.Value!);
        var held = new List<SiteDatabase>();
        try
        {
            for (var i = 0; i < 2; i++)
            {
                test.Value = new object();
                held.Add(await provider.Create());
            }

            test.Value = new object();
            var waiting = provider.Create();
            await Task.WhenAny(waiting, Task.Delay(TimeSpan.FromSeconds(2), Cancel));
            Assert.False(waiting.IsCompleted, waiting.Exception?.GetBaseException().Message ?? "A third test was admitted where two fit.");

            await using var stuck = new NpgsqlConnection(held[0].ConnectionString);
            await stuck.OpenAsync(Cancel);
            var sleeping = new NpgsqlCommand("SELECT pg_sleep(600)", stuck).ExecuteNonQueryAsync(Cancel);

            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(60), Cancel));

            Assert.Contains("can no longer make progress", refused.Message, StringComparison.Ordinal);
            Assert.Contains($"{held.Count} of its tests hold databases", refused.Message, StringComparison.Ordinal);
            await Assert.ThrowsAnyAsync<NpgsqlException>(() => sleeping.WaitAsync(TimeSpan.FromSeconds(30), Cancel));
            Assert.Empty(await provider.InUse());
            Assert.Equal(0, (await provider.Admission()).Admitted);
            Assert.Equal(refused.Message, await provider.Stalled());
            foreach (var database in held)
            {
                await using var connection = new NpgsqlConnection(database.ConnectionString);
                Assert.Equal(PostgresErrorCodes.InvalidCatalogName, (await Assert.ThrowsAsync<PostgresException>(() => connection.OpenAsync(Cancel))).SqlState);
                var told = await Assert.ThrowsAsync<InvalidOperationException>(() => database.DisposeAsync().AsTask());
                Assert.Contains("was taken back", told.Message, StringComparison.Ordinal);
            }

            held.Clear();
            test.Value = new object();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var later = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.Create());
            Assert.Equal(refused.Message, later.Message);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"A test after the stall waited {clock.Elapsed} to be refused.");
        }
        finally
        {
            foreach (var database in held)
            {
                try
                {
                    await database.DisposeAsync();
                }
                catch (InvalidOperationException)
                {
                    // Taken back already.
                }
            }

            await provider.EndRun();
        }
    }

    // A test that ended without disposing its database (or is stuck outside any statement) gives it back when
    // another test needs the room: nothing sent to it for the idle bound (three seconds here) while a test
    // waits, it is taken back, the waiting test is admitted, and the run is not judged stalled. A test that keeps
    // sending statements keeps its database meanwhile.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task A_database_its_test_has_left_idle_is_taken_back_when_another_test_needs_the_room()
    {
        var test = new AsyncLocal<object?>();
        var bounds = new PostgreSqlDatabaseProvider.RunBounds(NoProgress: TimeSpan.FromMinutes(10), Idle: TimeSpan.FromSeconds(3), Capacity: 2);
        var provider = new PostgreSqlDatabaseProvider(OwnConnection(), bounds, () => test.Value!);
        SiteDatabase? admitted = null;
        try
        {
            test.Value = new object();
            var left = await provider.Create();
            var name = new NpgsqlConnectionStringBuilder(left.ConnectionString).Database!;
            test.Value = new object();
            await using var busy = await provider.Create();
            using var stop = new CancellationTokenSource();
            var working = Task.Run(
                async () =>
                {
                    while (!stop.IsCancellationRequested)
                    {
                        busy.Executed("SELECT 1");
                        await Task.Delay(200, CancellationToken.None);
                    }
                },
                Cancel);

            test.Value = new object();
            admitted = await provider.Create().WaitAsync(TimeSpan.FromSeconds(60), Cancel);
            await stop.CancelAsync();
            await working;

            Assert.Null(await provider.Stalled());
            Assert.Null(await provider.Tables(name));
            Assert.Equal(2, (await provider.InUse()).Count);
            var told = await Assert.ThrowsAsync<InvalidOperationException>(() => left.DisposeAsync().AsTask());
            Assert.Contains("nothing was sent to any of the 1 database(s)", told.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (admitted is not null)
            {
                await admitted.DisposeAsync();
            }

            await provider.EndRun();
        }
    }

    // A creates projects on three threads and exports seeds meanwhile. Each seed's starting cursor for
    // A's own stream names the last change the export saw, and the seed holds the project of every write
    // whose changes are all at or below it, and of no other.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task A_seed_exported_during_writes_is_the_state_of_one_moment()
    {
        var (a, b, administrator) = await DirectSite.CreatePair(databases: TestDatabases.PostgreSql);
        await using var _ = a;
        await using var __ = b;
        var written = new System.Collections.Concurrent.ConcurrentDictionary<EntityId, long>();
        var writers = Enumerable.Range(0, 3).Select(w => Task.Run(async () =>
        {
            for (var i = 0; i < 15; i++)
            {
                var outcome = await a.Site.CreateProject(administrator, $"p{w}-{i}", $"Project {w}.{i}", Cancel);
                written[outcome.AssertCommitted().Id] = outcome.Changes.Max(c => c.Coordinates.Sequence.Value);
            }
        }, Cancel)).ToList();

        var exports = new List<SeedDocument>();
        try
        {
            while (writers.Any(w => !w.IsCompleted))
            {
                exports.Add(SeedDocument.FromBytes((await a.Site.ExportSeed(Cancel)).Seed!));
            }
        }
        finally
        {
            // No writer is left running against a database that is about to be emptied and handed on.
            await Task.WhenAll(writers);
        }

        Assert.True(exports.Count > 1, $"only {exports.Count} export was taken while the writes ran");
        var stream = (await a.Read(r => r.Counter(default)))!;
        foreach (var seed in exports)
        {
            var cursor = seed.StartingCursors.Single(c => c.Stream == new OriginStream(stream.Site, stream.Incarnation!.Value)).Sequence.Value;
            var expected = written.Where(p => p.Value <= cursor).Select(p => p.Key).Order().ToList();
            var held = seed.Rows.Projects.Select(p => p.Id).Where(written.ContainsKey).Order().ToList();
            Assert.Equal(expected, held);
        }
    }
}
