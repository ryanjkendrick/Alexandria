using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Tests.Product;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;
using Alexandria.Testing;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// Commits are durable before anything is answered on them (decision 122; data-model.md): a commit a power cut
// takes back after the peer has received its change is a site that has gone back (I-10). What a file of SQLite
// has is read in SqliteFileTests; here is what PostgreSQL's connections start with, and the server's own setting.
public sealed class DurableCommitTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // No server is needed: the parameters are those of the connection string. Where a parameter stands twice the
    // server takes the last, so a string that turns it off is overruled and not only added to.
    [SubjectTheory(Subjects.DurableCommits, "I-10", "122", ProductOnly = true)]
    [InlineData(true, null)]
    [InlineData(true, "-c synchronous_commit=off")]
    [InlineData(false, null)]
    [InlineData(false, "-c synchronous_commit=off")]
    public void A_connection_to_PostgreSQL_starts_with_synchronous_commit_on(bool forWriters, string? given)
    {
        var settings = new SiteDatabaseSettings(
            SiteDatabaseProviders.PostgreSql, new NpgsqlConnectionStringBuilder("Host=unused") { Options = given }.ConnectionString);

        var options = new NpgsqlConnectionStringBuilder(SiteDatabaseProviders.PostgreSqlConnection(settings, forWriters)).Options ?? "";

        var last = options.Split("-c", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault(p => p.StartsWith("synchronous_commit=", StringComparison.Ordinal));
        Assert.Equal("synchronous_commit=on", last);
    }

    // On the run's own provider. The database's default is turned off before the store opens it, and the setting
    // is read back at every statement the store sends, for reading and for writing, on connections that are new
    // and on those the pool gives again after its reset. On SQLite there is no such default to turn off, and the
    // test holds only that nothing sets less than a flush at each commit.
    [SubjectFact(Subjects.DurableCommits, "I-10", "122", ProductOnly = true)]
    public async Task Every_connection_of_the_store_commits_durably_whatever_the_databases_default()
    {
        await using var database = await TestDatabases.Provider.Create();
        if (TestDatabases.OnPostgreSql)
        {
            var name = Assert.Single(await RawDatabase.Query(database.ConnectionString, true, "SELECT current_database()"));
            await RawDatabase.Query(database.ConnectionString, true, $"ALTER DATABASE \"{name}\" SET synchronous_commit = off");
            Assert.Equal(["off"], await RawDatabase.Query(new NpgsqlConnectionStringBuilder(database.ConnectionString) { Pooling = false }.ConnectionString, true, "SHOW synchronous_commit"));
        }

        var observer = new CommitSetting(TestDatabases.OnPostgreSql ? "SHOW synchronous_commit" : "PRAGMA synchronous");
        var settings = ProductSite.SettingsOf(database);
        await using var store = new EfSiteStore(settings with { Interceptors = [.. settings.Interceptors, observer] });
        await store.CreateSchema(Cancel);
        var site = FileSite.Service(store);
        var administrator = (await site.Initialise(Cancel)).Administrator;
        for (var round = 0; round < 2; round++)
        {
            Assert.NotNull(await store.Read(r => r.Counter(Cancel), Cancel));
            Assert.NotNull(await store.ReadConsistent(r => r.Counter(Cancel), Cancel));
            (await site.CreateProject(administrator, $"project-{round}", "Project", Cancel)).AssertCommitted();
        }

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => store.Read(r => r.Counter(Cancel), Cancel))));

        Assert.True(observer.Seen.Count > 10, $"Only {observer.Seen.Count} statements were seen.");
        Assert.All(observer.Seen, s => Assert.Equal(TestDatabases.OnPostgreSql ? "on" : "2", s));
    }

    // "A server run with fsync off is not supported", and nothing of a connection can make up for it: the start
    // asks the server. A server of the harness may well run with it off, so the answer is compared with the
    // server's own. What the start does with it the documents do not say.
    [SubjectFact(Subjects.DurableCommits, "I-10", "122", ProductOnly = true)]
    public async Task The_check_at_the_start_finds_what_the_server_does_with_a_commit()
    {
        await using var database = await TestDatabases.Provider.Create();
        await using var store = new EfSiteStore(ProductSite.SettingsOf(database));
        var durably = !TestDatabases.OnPostgreSql || (await RawDatabase.Query(database.ConnectionString, true, "SHOW fsync")).Single() == "on";

        Assert.Equal(durably, await ProductSlice.ServerCommitsDurably(store, Cancel));
    }

    /// <summary>Reads one setting back on the connection of every statement the store sends.</summary>
    private sealed class CommitSetting(string query) : DbCommandInterceptor
    {
        public ConcurrentQueue<string> Seen { get; } = new();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Read(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Read(command);
            return ValueTask.FromResult(result);
        }

        private void Read(DbCommand command)
        {
            if (command.CommandText.Contains("PRAGMA", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            using var read = command.Connection!.CreateCommand();
            read.Transaction = command.Transaction;
            read.CommandText = query;
            Seen.Enqueue(Convert.ToString(read.ExecuteScalar(), CultureInfo.InvariantCulture)!);
        }
    }
}
