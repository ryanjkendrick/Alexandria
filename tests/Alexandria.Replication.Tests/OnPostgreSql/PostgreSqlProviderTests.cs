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

    /// <summary>
    /// A provider on the configured server that no other test of this process uses: another connection
    /// string is another server to the provider, so what it holds is this test's alone.
    /// </summary>
    private static PostgreSqlDatabaseProvider OwnProvider() => new(new NpgsqlConnectionStringBuilder(
        Environment.GetEnvironmentVariable(PostgreSqlDatabaseProvider.ConnectionVariable)!)
    {
        ApplicationName = "provider-test-" + Guid.NewGuid().ToString("N"),
    }.ConnectionString);

    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task A_world_drops_every_database_it_made_when_it_is_disposed()
    {
        var provider = OwnProvider();
        await provider.Settled();
        var before = await provider.Held();
        string[] made;
        await using (var world = await new SimulationEngine(new ProductSite(), provider).CreateAsync(WorldSpec.TwoSites, Cancel))
        {
            var backup = await world.Act(new TakeBackup(new SiteRef("A")));
            Assert.NotNull(backup);
            made = [.. (await provider.Held()).Except(before)];
            Assert.True(made.Length >= 3, $"the world holds {made.Length} databases: two sites and a backup");
            foreach (var name in made)
            {
                Assert.True(await provider.Exists(name), name);
            }
        }

        await provider.Settled();
        foreach (var name in made)
        {
            Assert.False(await provider.Exists(name), $"{name} was not dropped with its world");
        }
    }

    // The second site's seed load fails, after both sites' databases were made: the world that was never
    // returned drops them all the same.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task A_world_that_fails_while_it_is_built_drops_what_it_made()
    {
        var provider = OwnProvider();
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
        await provider.Settled();
        var before = await provider.Held();

        await Assert.ThrowsAsync<NotImplementedException>(() => new SimulationEngine(site, provider).CreateAsync(WorldSpec.TwoSites, Cancel));

        await provider.Settled();
        Assert.Empty((await provider.Held()).Except(before));
        Assert.Equal(2, site.Entries("disposed").Count);
    }

    // Three databases of the provider's form: one of an earlier run, old enough, with the provider's
    // comment; one as old without it; one of a run started now. A provider that meets the server for the
    // first time drops the first alone.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task A_provider_drops_only_its_own_leftovers_that_are_old_enough()
    {
        var connection = Environment.GetEnvironmentVariable(PostgreSqlDatabaseProvider.ConnectionVariable)!;
        await using var administration = NpgsqlDataSource.Create(connection);
        var now = (DateTime)(await administration.CreateCommand("SELECT now()").ExecuteScalarAsync(Cancel))!;
        var run = Random.Shared.Next().ToString("x8", System.Globalization.CultureInfo.InvariantCulture);
        string Name(DateTime started, int n) => string.Create(
            System.Globalization.CultureInfo.InvariantCulture, $"{PostgreSqlDatabaseProvider.NamePrefix}{started:yyyyMMddHHmmss}_{run}_{n}");
        var old = now - PostgreSqlDatabaseProvider.LeftoverAge - TimeSpan.FromMinutes(5);
        var (leftover, foreign, current) = (Name(old, 1), Name(old, 2), Name(now, 3));
        foreach (var name in new[] { leftover, foreign, current })
        {
            await administration.CreateCommand($"CREATE DATABASE \"{name}\"").ExecuteNonQueryAsync(Cancel);
        }

        await administration.CreateCommand($"COMMENT ON DATABASE \"{leftover}\" IS '{PostgreSqlDatabaseProvider.Marker}'").ExecuteNonQueryAsync(Cancel);
        await administration.CreateCommand($"COMMENT ON DATABASE \"{current}\" IS '{PostgreSqlDatabaseProvider.Marker}'").ExecuteNonQueryAsync(Cancel);
        try
        {
            // Another connection string is another server to the provider, which it has not met in this process.
            var fresh = new PostgreSqlDatabaseProvider(new NpgsqlConnectionStringBuilder(connection) { ApplicationName = "leftover-test-" + run }.ConnectionString);
            await using (await fresh.Create())
            {
            }

            Assert.False(await fresh.Exists(leftover), "an old database of the provider's was left");
            Assert.True(await fresh.Exists(foreign), "a database without the provider's comment was dropped");
            Assert.True(await fresh.Exists(current), "a database of a run that may still be going was dropped");
        }
        finally
        {
            foreach (var name in new[] { leftover, foreign, current })
            {
                await administration.CreateCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)").ExecuteNonQueryAsync(Cancel);
            }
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
        while (writers.Any(w => !w.IsCompleted))
        {
            exports.Add(SeedDocument.FromBytes((await a.Site.ExportSeed(Cancel)).Seed!));
        }

        await Task.WhenAll(writers);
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
