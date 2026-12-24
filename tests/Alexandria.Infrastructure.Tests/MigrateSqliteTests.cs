using System.Data.Common;
using System.Globalization;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Infrastructure.Tests;

/// <summary>
/// Migrating a file of SQLite's beside what may be there already: what a migration that was killed left, another
/// process's lock, and a file that is not the product's (decisions 113 and 123). The framework's lock on SQLite
/// is a row in a table of its own, which nothing deletes when the process that wrote it dies.
/// </summary>
public sealed class MigrateSqliteTests
{
    private const string Lock = "__EFMigrationsLock";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // The file is copied before each statement of a migration and once after it: each copy is what a process killed
    // there leaves. The statements are the framework's as it sends them, so a version that takes other steps is
    // tried at those.
    [Fact]
    public async Task What_a_migration_killed_anywhere_leaves_is_migrated_or_says_what_the_operator_does()
    {
        using var directory = new Files();
        var kills = new CopiedAtEachStatement(directory);
        await Migrate(directory.Database, kills);
        kills.Copy();
        var expected = await Schema(directory.Database);
        Assert.Contains("Change", expected);
        var refused = 0;
        var begun = 0;

        foreach (var copy in kills.Copies)
        {
            var tables = await Schema(copy);
            var held = tables.Contains(Lock) && await Query(copy, $"SELECT COUNT(*) FROM \"{Lock}\"") == "1";
            begun += tables is [Lock] ? 1 : 0;
            if (held && !tables.Contains("Change"))
            {
                refused++;
                var error = await Assert.ThrowsAsync<CounterUnavailableException>(() => Migrate(copy).WaitAsync(TimeSpan.FromSeconds(60), Cancel));
                Assert.Contains($"DELETE FROM \"{Lock}\"", error.Message, StringComparison.Ordinal);
                Assert.Contains(await Query(copy, $"SELECT \"Timestamp\" FROM \"{Lock}\"") ?? "no row", error.Message, StringComparison.Ordinal);
                Assert.Equal(tables, await Schema(copy));
                await Query(copy, $"DELETE FROM \"{Lock}\"");
            }

            await Migrate(copy).WaitAsync(TimeSpan.FromSeconds(60), Cancel);
            Assert.Equal(expected, await Schema(copy));
            Assert.Equal("1", await Query(copy, "SELECT COUNT(*) FROM \"__EFMigrationsHistory\""));
        }

        Assert.True(begun > 0 && refused > 0, $"Of {kills.Copies.Count} copies {begun} held the lock's table alone and {refused} its row before the schema: the framework takes other steps than it did.");
    }

    [Fact]
    public async Task Two_that_migrate_a_new_file_at_once_both_succeed()
    {
        using var directory = new Files();

        await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() => Migrate(directory.Database, timeout: 60), Cancel))).WaitAsync(TimeSpan.FromSeconds(120), Cancel);

        Assert.Equal("1", await Query(directory.Database, "SELECT COUNT(*) FROM \"__EFMigrationsHistory\""));
        Assert.Contains("Change", await Schema(directory.Database));
    }

    // It would fail at the driver's timeout if it asked for any lock.
    [Fact]
    public async Task A_database_that_lacks_nothing_is_migrated_beside_another_process_that_writes()
    {
        using var directory = new Files();
        await Migrate(directory.Database);
        await using var other = await Another(directory.Database, "BEGIN IMMEDIATE");

        await Migrate(directory.Database);
    }

    [Theory]
    [InlineData("delete")]
    [InlineData("wal")]
    public async Task A_migration_that_cannot_have_the_file_in_time_ends_in_the_retryable_error(string journal)
    {
        using var directory = new Files();
        await Query(directory.Database, $"PRAGMA journal_mode = {journal}");
        await using (await Another(directory.Database, "BEGIN IMMEDIATE"))
        {
            var error = await Assert.ThrowsAsync<CounterUnavailableException>(() => Migrate(directory.Database).WaitAsync(TimeSpan.FromSeconds(60), Cancel));
            Assert.IsType<SqliteException>(error.InnerException);
        }

        await Migrate(directory.Database);
        Assert.Contains("Change", await Schema(directory.Database));
    }

    // Decision 123: refused before anything is written to it. Whoever reads a file that has a write-ahead log makes
    // the log's own files beside it, and one that can only read cannot take them away: they are empty.
    [Theory]
    [InlineData("delete")]
    [InlineData("wal")]
    public async Task A_file_of_another_program_is_refused_and_keeps_every_byte_and_its_journal(string journal)
    {
        using var directory = new Files();
        await Query(directory.Database, $"PRAGMA journal_mode = {journal}; CREATE TABLE \"Notes\" (\"Text\" TEXT); INSERT INTO \"Notes\" VALUES ('kept')");
        var before = await File.ReadAllBytesAsync(directory.Database, Cancel);
        var written = File.GetLastWriteTimeUtc(directory.Database);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => Migrate(directory.Database));

            if (journal == "delete")
            {
                Assert.Equal([directory.Database], Directory.GetFiles(directory.Path));
            }
            else
            {
                Assert.True(new FileInfo(directory.Database + "-wal") is not { Exists: true, Length: > 0 }, "The refusal wrote to the log.");
            }

            Assert.Equal(before, await File.ReadAllBytesAsync(directory.Database, Cancel));
            Assert.Equal(written, File.GetLastWriteTimeUtc(directory.Database));
        }
    }

    [Theory]
    [InlineData("Data Source=site.db;Cache=Shared")]
    [InlineData("Data Source=file:site.db?cache=shared")]
    public void A_file_with_a_shared_cache_is_refused_as_the_store_is_made(string connection)
    {
        var error = Assert.Throws<ArgumentException>(() => new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, connection)));

        Assert.Contains("shared cache", error.Message, StringComparison.Ordinal);
    }

    private static async Task Migrate(string path, DbCommandInterceptor? interceptor = null, int timeout = 1)
    {
        var connection = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = timeout }.ToString();
        await using var store = new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, connection) { Interceptors = interceptor is null ? [] : [interceptor] });
        await store.Migrate(Cancel);
    }

    private static async Task<SqliteConnection> Another(string path, string begin)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        await connection.OpenAsync(Cancel);
        await using var command = connection.CreateCommand();
        command.CommandText = begin;
        await command.ExecuteNonQueryAsync(Cancel);
        return connection;
    }

    private static async Task<string?> Query(string path, string sql)
    {
        await using var connection = await Another(path, "SELECT 1");
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync(Cancel), CultureInfo.InvariantCulture);
    }

    /// <summary>The names of the tables, in their order.</summary>
    private static async Task<IReadOnlyList<string>> Schema(string path) =>
        (await Query(path, "SELECT group_concat(name, '|') FROM (SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name)"))!
            .Split('|', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Copies the file and its log before each statement a context sends, as they stand on the disk.</summary>
    private sealed class CopiedAtEachStatement(Files directory) : DbCommandInterceptor
    {
        public List<string> Copies { get; } = [];

        public void Copy()
        {
            if (!File.Exists(directory.Database))
            {
                return;
            }

            var copy = $"{directory.Database}.{Copies.Count}";
            foreach (var suffix in new[] { "", "-wal" }.Where(s => File.Exists(directory.Database + s)))
            {
                using var from = new FileStream(directory.Database + suffix, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var to = File.Create(copy + suffix);
                from.CopyTo(to);
            }

            Copies.Add(copy);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Copy();
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Copy();
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            Copy();
            return ValueTask.FromResult(result);
        }
    }

    private sealed class Files : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("alexandria-migrate-").FullName;

        public string Database => System.IO.Path.Combine(Path, "site.db");

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
