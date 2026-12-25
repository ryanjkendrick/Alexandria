using System.Data.Common;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Infrastructure.Persistence.Migrations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Alexandria.Infrastructure.Tests;

/// <summary>
/// Migrating a file of SQLite's beside what may be there already: what a migration that was killed left, another
/// process's lock, and a file that is not the product's (decisions 113 and 123). The framework's lock on SQLite
/// is a row in a table of its own, which nothing deletes when the process that wrote it dies.
/// </summary>
public sealed class MigrateSqliteTests
{
    private const string Lock = "__EFMigrationsLock";

    /// <summary>The framework's history as it makes it, before anything is written to it.</summary>
    private const string EmptyHistory = "CREATE TABLE \"__EFMigrationsHistory\" (\"MigrationId\" TEXT NOT NULL CONSTRAINT \"PK___EFMigrationsHistory\" PRIMARY KEY, \"ProductVersion\" TEXT NOT NULL)";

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
                var error = await Assert.ThrowsAsync<MigrationNeedsOperatorException>(() => Migrate(copy).WaitAsync(TimeSpan.FromSeconds(60), Cancel));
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

    // The first is told that it may try again, since another process had the file; what it left behind is a person's
    // from then on, however often it is tried.
    [Fact]
    public async Task A_migration_that_loses_the_file_after_it_wrote_its_lock_needs_a_person_from_the_second_try_on()
    {
        using var directory = new Files();
        await using (var loses = new LosesTheFile(directory.Database))
        {
            await Assert.ThrowsAsync<CounterUnavailableException>(() => Migrate(directory.Database, loses).WaitAsync(TimeSpan.FromSeconds(60), Cancel));
            Assert.True(loses.Lost, "Setup: the file was expected to be taken as the migration's first transaction began.");
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var error = await Assert.ThrowsAsync<MigrationNeedsOperatorException>(() => Migrate(directory.Database).WaitAsync(TimeSpan.FromSeconds(60), Cancel));
            Assert.Contains($"DELETE FROM \"{Lock}\"", error.Message, StringComparison.Ordinal);
        }

        await Query(directory.Database, $"DELETE FROM \"{Lock}\"");
        await Migrate(directory.Database);
        Assert.Contains("Change", await Schema(directory.Database));
    }

    // A newer build's, with a migration after ours, or another program's, with none of ours and tables of its own.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_history_with_a_migration_this_build_does_not_have_is_refused_and_the_file_keeps_every_byte(bool newer)
    {
        using var directory = new Files();
        if (newer)
        {
            await Migrate(directory.Database);
        }
        else
        {
            await Query(directory.Database, "CREATE TABLE \"Notes\" (\"Text\" TEXT); CREATE TABLE \"__EFMigrationsHistory\" (\"MigrationId\" TEXT NOT NULL PRIMARY KEY, \"ProductVersion\" TEXT NOT NULL)");
        }

        await Query(directory.Database, "INSERT INTO \"__EFMigrationsHistory\" VALUES ('20990101000000_Other', '11.0.0')");
        var before = await File.ReadAllBytesAsync(directory.Database, Cancel);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Migrate(directory.Database));

            Assert.Contains("20990101000000_Other", error.Message, StringComparison.Ordinal);
            Assert.Equal(before, await File.ReadAllBytesAsync(directory.Database, Cancel));
        }
    }

    // Decision 133. The history is one that a first migration made and wrote nothing to before it was stopped, or that
    // another program has: beside a table it says no more than none does.
    // Catches: an empty history read as a history, so that the baseline is written beside another program's tables.
    [Theory]
    [InlineData("CREATE TABLE \"Notes\" (\"Text\" TEXT); ")]
    [InlineData("CREATE TABLE \"Notes\" (\"Text\" TEXT); CREATE TABLE \"__EFMigrationsLock\" (\"Id\" INTEGER NOT NULL PRIMARY KEY, \"Timestamp\" TEXT NOT NULL); ")]
    [InlineData("CREATE TABLE \"Change\" (\"Id\" TEXT); ")]
    public async Task Tables_beside_an_empty_history_are_refused_and_the_file_keeps_every_byte(string tables)
    {
        using var directory = new Files();
        await Query(directory.Database, tables + EmptyHistory);
        var before = await File.ReadAllBytesAsync(directory.Database, Cancel);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Migrate(directory.Database));

            Assert.Contains("no migration in its history", error.Message, StringComparison.Ordinal);
            Assert.Equal(before, await File.ReadAllBytesAsync(directory.Database, Cancel));
        }
    }

    // Catches: the framework's history counted among the tables, so that a database that needs only to be migrated again is
    // refused for good.
    [Theory]
    [InlineData("")]
    [InlineData("CREATE TABLE \"__EFMigrationsLock\" (\"Id\" INTEGER NOT NULL PRIMARY KEY, \"Timestamp\" TEXT NOT NULL); ")]
    public async Task The_frameworks_own_tables_alone_are_a_migration_that_was_stopped_and_it_is_run_again(string first)
    {
        using var directory = new Files();
        await Query(directory.Database, first + EmptyHistory);

        await Migrate(directory.Database);

        Assert.Contains("Change", await Schema(directory.Database));
        Assert.Equal("1", await Query(directory.Database, "SELECT COUNT(*) FROM \"__EFMigrationsHistory\""));
    }

    // Catches: the history read only where there are tables, so that another build's is migrated.
    [Fact]
    public async Task A_history_alone_with_a_migration_this_build_does_not_have_is_refused()
    {
        using var directory = new Files();
        await Query(directory.Database, EmptyHistory + "; INSERT INTO \"__EFMigrationsHistory\" VALUES ('20990101000000_Other', '11.0.0')");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Migrate(directory.Database));

        Assert.Contains("20990101000000_Other", error.Message, StringComparison.Ordinal);
        Assert.Equal(["__EFMigrationsHistory"], await Schema(directory.Database));
    }

    // The question itself needs a server (MigrateOnPostgreSqlTests); that the provider can put it, and of what, does not.
    [Fact]
    public void The_question_for_tables_on_PostgreSQL_reads_the_catalogue_and_leaves_out_the_frameworks_history()
    {
        var type = typeof(SiteMigrations).Assembly.GetType($"{typeof(SiteMigrations).Namespace}.PostgreSqlDatabase")!;
        var builder = (DbContextOptionsBuilder)Activator.CreateInstance(typeof(DbContextOptionsBuilder<>).MakeGenericType(type))!;
        using var context = (DbContext)Activator.CreateInstance(type, builder.UseNpgsql("Host=none").Options)!;

        var sql = ((IQueryable)type.GetProperty("Tables")!.GetValue(context)!).ToQueryString();

        Assert.Contains("FROM pg_catalog.pg_class", sql, StringComparison.Ordinal);
        Assert.Contains("<> '__EFMigrationsHistory'", sql, StringComparison.Ordinal);
        Assert.Contains("FROM pg_catalog.pg_depend", sql, StringComparison.Ordinal);
    }

    // A power cut in the middle of a write to a file with a rollback journal, as every file has before its switch to
    // the write-ahead log. It is made as a kill makes it: the cache is so small that the transaction's pages, and the
    // journal of what they were, reach the disk before it ends, and both files are copied then.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_file_with_a_journal_to_roll_back_is_left_as_it_is_and_the_error_says_what_to_do(bool foreign)
    {
        using var directory = new Files();
        var file = directory.Database + ".cut";
        await Query(directory.Database, foreign ? "PRAGMA journal_mode = delete; CREATE TABLE \"Notes\" (\"Text\" TEXT)" : "PRAGMA journal_mode = delete; PRAGMA user_version = 1");
        await using (var writer = await Another(directory.Database, "PRAGMA cache_size = 1; PRAGMA cache_spill = 1; BEGIN IMMEDIATE"))
        {
            await using var command = writer.CreateCommand();
            command.CommandText = "CREATE TABLE \"Cut\" (\"Text\" TEXT); INSERT INTO \"Cut\" WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 500) SELECT hex(randomblob(500)) FROM n";
            await command.ExecuteNonQueryAsync(Cancel);
            await Copied(directory.Database, file);
            await Copied(directory.Database + "-journal", file + "-journal");
        }

        var before = (await File.ReadAllBytesAsync(file, Cancel), await File.ReadAllBytesAsync(file + "-journal", Cancel));

        var error = await Assert.ThrowsAsync<MigrationNeedsOperatorException>(() => Migrate(file));

        Assert.Contains("journal", error.Message, StringComparison.Ordinal);
        Assert.Equal(before.Item1, await File.ReadAllBytesAsync(file, Cancel));
        Assert.Equal(before.Item2, await File.ReadAllBytesAsync(file + "-journal", Cancel));

        // What the message says to do: a read by a connection that may write.
        Assert.Equal(foreign ? ["Notes"] : [], await Schema(file));
        if (foreign)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => Migrate(file));
        }
        else
        {
            await Migrate(file);
            Assert.Contains("Change", await Schema(file));
        }
    }

    // Until the first release a baseline is replaced in place, and its name with it: a database made before then holds
    // a migration this build does not have, and is refused in words instead of failing at some statement later. From
    // the first release on the baseline and its name stand as they are, and this test goes.
    [Theory]
    [InlineData(SiteDatabaseProviders.Sqlite, "SqliteBaseline")]
    [InlineData(SiteDatabaseProviders.PostgreSql, "PostgreSqlBaseline")]
    public void The_name_of_a_baseline_ends_with_the_hash_of_its_script(string provider, string type)
    {
        var script = SiteMigrations.BaselineScript(provider).ReplaceLineEndings("\n");
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(script)))[..12];

        var name = typeof(SiteMigrations).Assembly.GetType($"{typeof(SiteMigrations).Namespace}.{type}")!.GetCustomAttribute<MigrationAttribute>()!.Id;

        Assert.Equal($"00000000000001_Baseline_{hash}", name);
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

    private static async Task Migrate(string path, IInterceptor? interceptor = null, int timeout = 1)
    {
        var connection = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = timeout }.ToString();
        await using var store = new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, connection) { Interceptors = interceptor is null ? [] : [interceptor] });
        await store.Migrate(Cancel);
    }

    private static async Task Copied(string from, string to)
    {
        await using var read = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        await using var written = File.Create(to);
        await read.CopyToAsync(written, Cancel);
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

    /// <summary>Another process that takes the file as the migration's first transaction begins, and keeps it until it is disposed.</summary>
    private sealed class LosesTheFile(string path) : DbTransactionInterceptor, IAsyncDisposable
    {
        private SqliteConnection? _other;

        public bool Lost => _other is not null;

        public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            _other ??= await Another(path, "BEGIN IMMEDIATE");
            return result;
        }

        public ValueTask DisposeAsync() => _other?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    private sealed class Files : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("alexandria-migrate-").FullName;

        public string Database => System.IO.Path.Combine(Path, "site.db");

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
