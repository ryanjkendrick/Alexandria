using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Alexandria.Infrastructure.Tests.OnPostgreSql;

/// <summary>
/// What only a server has beside a migration: a session that holds the history of migrations, as a running dump
/// does, against which the framework's lock on that table would wait; and the settings of durable commits on real
/// connections (decisions 113 and 122).
/// </summary>
public sealed class MigrateOnPostgreSqlTests
{
    private const string History = "SELECT count(*) FROM \"__EFMigrationsHistory\"";

    /// <summary>The framework's history as it makes it, before anything is written to it.</summary>
    private const string EmptyHistory =
        "CREATE TABLE \"__EFMigrationsHistory\" (\"MigrationId\" character varying(150) NOT NULL CONSTRAINT \"PK___EFMigrationsHistory\" PRIMARY KEY, \"ProductVersion\" character varying(32) NOT NULL)";

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(120);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact(Skip = PostgreSqlOnly.Reason, SkipUnless = nameof(PostgreSqlOnly.Configured), SkipType = typeof(PostgreSqlOnly))]
    public async Task Two_that_migrate_an_empty_database_at_once_both_succeed()
    {
        await using var database = await StoreDatabase.OpenPostgreSql();
        var settings = database.Settings with { CounterLockTimeout = Limit };

        await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() => Migrate(settings), Cancel))).WaitAsync(Limit, Cancel);

        Assert.Equal(1L, await PostgreSqlOnly.Scalar(database, History));
        Assert.Equal(0L, await PostgreSqlOnly.Scalar(database, "SELECT count(*) FROM \"Change\""));
    }

    [Fact(Skip = PostgreSqlOnly.Reason, SkipUnless = nameof(PostgreSqlOnly.Configured), SkipType = typeof(PostgreSqlOnly))]
    public async Task A_database_that_lacks_nothing_is_migrated_beside_a_long_read_of_its_history()
    {
        await using var database = await StoreDatabase.OpenPostgreSql();
        await Migrate(database.Settings);
        await using var reader = await ReadsTheHistory(database);
        var sent = new Statements();

        await Migrate(database.Settings with { Interceptors = [.. database.Settings.Interceptors, sent] }).WaitAsync(TimeSpan.FromSeconds(30), Cancel);

        // The product's own look orders nothing: the database's collation has no say in what is pending.
        Assert.Contains(sent.Sent, s => s.Contains("\"MigrationId\"", StringComparison.Ordinal));
        Assert.DoesNotContain(sent.Sent, s => s.Contains("ORDER BY", StringComparison.OrdinalIgnoreCase));
    }

    // A newer build's, or another program's: refused in words, and nothing of it changes.
    [Theory(Skip = PostgreSqlOnly.Reason, SkipUnless = nameof(PostgreSqlOnly.Configured), SkipType = typeof(PostgreSqlOnly))]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_history_with_a_migration_this_build_does_not_have_is_refused(bool newer)
    {
        await using var database = await StoreDatabase.OpenPostgreSql();
        await Migrate(database.Settings);
        await PostgreSqlOnly.Execute(
            database,
            newer
                ? "INSERT INTO \"__EFMigrationsHistory\" VALUES ('20990101000000_Later', '11.0.0')"
                : "DROP TABLE \"Change\"; UPDATE \"__EFMigrationsHistory\" SET \"MigrationId\" = '20990101000000_Other'");
        const string Tables = "SELECT string_agg(tablename, '|' ORDER BY tablename) FROM pg_tables WHERE schemaname = 'public'";
        const string Rows = "SELECT string_agg(\"MigrationId\", '|' ORDER BY \"MigrationId\") FROM \"__EFMigrationsHistory\"";
        var (tables, rows) = (await PostgreSqlOnly.Scalar(database, Tables), await PostgreSqlOnly.Scalar(database, Rows));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Migrate(database.Settings));

        Assert.Contains("20990101000000_", error.Message, StringComparison.Ordinal);
        Assert.Equal((tables, rows), (await PostgreSqlOnly.Scalar(database, Tables), await PostgreSqlOnly.Scalar(database, Rows)));
    }

    // Decision 133: tables beside a history with no line in it, or beside none.
    [Theory(Skip = PostgreSqlOnly.Reason, SkipUnless = nameof(PostgreSqlOnly.Configured), SkipType = typeof(PostgreSqlOnly))]
    [InlineData("CREATE TABLE \"Notes\" (\"Text\" text)")]
    [InlineData("CREATE TABLE \"Notes\" (\"Text\" text); " + EmptyHistory)]
    [InlineData("CREATE SCHEMA \"other\"; CREATE TABLE \"other\".\"Notes\" (\"Text\" text); " + EmptyHistory)]
    [InlineData("CREATE VIEW \"Notes\" AS SELECT 1 AS \"One\"")]
    public async Task Tables_beside_no_migration_in_the_history_are_refused_and_nothing_is_made(string made)
    {
        await using var database = await StoreDatabase.OpenPostgreSql();
        await PostgreSqlOnly.Execute(database, made);
        const string Relations = "SELECT string_agg(relname, '|' ORDER BY relname) FROM pg_class WHERE relnamespace = 'public'::regnamespace";
        var before = await PostgreSqlOnly.Scalar(database, Relations);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Migrate(database.Settings));

        Assert.Contains("no migration in its history", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, await PostgreSqlOnly.Scalar(database, Relations));
    }

    [Fact(Skip = PostgreSqlOnly.Reason, SkipUnless = nameof(PostgreSqlOnly.Configured), SkipType = typeof(PostgreSqlOnly))]
    public async Task The_frameworks_empty_history_alone_is_a_migration_that_was_stopped_and_it_is_run_again()
    {
        await using var database = await StoreDatabase.OpenPostgreSql();
        await PostgreSqlOnly.Execute(database, EmptyHistory);

        await Migrate(database.Settings);

        Assert.Equal(1L, await PostgreSqlOnly.Scalar(database, History));
        Assert.Equal(0L, await PostgreSqlOnly.Scalar(database, "SELECT count(*) FROM \"Change\""));
    }

    // The history is there alone and empty, so that something is pending: the framework then asks for a lock the reader withholds.
    [Fact(Skip = PostgreSqlOnly.Reason, SkipUnless = nameof(PostgreSqlOnly.Configured), SkipType = typeof(PostgreSqlOnly))]
    public async Task A_migration_that_cannot_have_its_lock_in_time_ends_in_the_retryable_error()
    {
        await using var database = await StoreDatabase.OpenPostgreSql();
        await PostgreSqlOnly.Execute(database, EmptyHistory);
        await using var reader = await ReadsTheHistory(database);

        var error = await Assert.ThrowsAsync<CounterUnavailableException>(
            () => Migrate(database.Settings with { CounterLockTimeout = TimeSpan.FromSeconds(1) }).WaitAsync(TimeSpan.FromSeconds(60), Cancel));

        Assert.Equal(PostgresErrorCodes.LockNotAvailable, Assert.IsType<PostgresException>(error.GetBaseException()).SqlState);
    }

    // The default is the role's in this database alone, which goes before the role's own and the database's, and so
    // touches no other test's connections. The strings are those of the store's two pools; the same session answers
    // twice, the second time as the pool gives it again after its reset.
    [Fact(Skip = PostgreSqlOnly.Reason, SkipUnless = nameof(PostgreSqlOnly.Configured), SkipType = typeof(PostgreSqlOnly))]
    public async Task Writers_and_readers_commit_durably_new_and_from_the_pool_whatever_the_roles_default()
    {
        await using var database = await StoreDatabase.OpenPostgreSql();
        var role = $"ALTER ROLE CURRENT_USER IN DATABASE \"{PostgreSqlOnly.NameOf(database)}\"";
        await PostgreSqlOnly.Execute(database, $"{role} SET synchronous_commit = off");
        try
        {
            var plain = new NpgsqlConnectionStringBuilder(database.Settings.ConnectionString) { Pooling = false }.ConnectionString;
            Assert.Equal("off", (await Session(plain)).SynchronousCommit);
            foreach (var forWriters in new[] { true, false })
            {
                var connection = SiteDatabaseProviders.PostgreSqlConnection(database.Settings, forWriters);

                var fresh = await Session(connection);
                var again = await Session(connection);

                Assert.Equal(fresh.Process, again.Process);
                Assert.Equal(("on", "on"), (fresh.SynchronousCommit, again.SynchronousCommit));
            }
        }
        finally
        {
            await PostgreSqlOnly.Execute(database, $"{role} RESET synchronous_commit");
        }
    }

    [Fact(Skip = PostgreSqlOnly.Reason, SkipUnless = nameof(PostgreSqlOnly.Configured), SkipType = typeof(PostgreSqlOnly))]
    public async Task A_server_that_flushes_is_found_to_commit_durably()
    {
        await using var database = await StoreDatabase.OpenPostgreSql();
        Assert.True((string?)await PostgreSqlOnly.Scalar(database, "SHOW fsync") == "on", "Setup: this test needs a server with fsync on.");
        await using var store = new EfSiteStore(database.Settings);

        Assert.True(await store.CommitsDurably(Cancel));
    }

    private sealed class Statements : DbCommandInterceptor
    {
        public ConcurrentQueue<string> Sent { get; } = new();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Sent.Enqueue(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }

    private static async Task Migrate(SiteDatabaseSettings settings)
    {
        await using var store = new EfSiteStore(settings);
        await store.Migrate(Cancel);
    }

    /// <summary>A session in a transaction that has read the history of migrations, and keeps its lock on it.</summary>
    private static async Task<NpgsqlConnection> ReadsTheHistory(StoreDatabase database)
    {
        var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(database.Settings.ConnectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync(Cancel);
        var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, Cancel);
        await using var command = new NpgsqlCommand(History, connection, transaction);
        await command.ExecuteScalarAsync(Cancel);
        return connection;
    }

    private static async Task<(int Process, string SynchronousCommit)> Session(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Cancel);
        await using var command = new NpgsqlCommand("SELECT current_setting('synchronous_commit')", connection);
        return (connection.ProcessID, (string)(await command.ExecuteScalarAsync(Cancel))!);
    }
}
