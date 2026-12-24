using Alexandria.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace Alexandria.Infrastructure.Tests;

/// <summary>
/// The design has SQLite run with a write-ahead log (data-model.md, "SQLite specifics"). The EF Core
/// provider sets it when it creates a database file, and the file keeps the mode: these tests hold the
/// provider to that, whatever the run's provider. A file that lacks it, as a backup does, is given it by
/// the store when it opens the file, which the specification tests of P1A-1 hold.
/// </summary>
public class SqliteJournalModeTests
{
    [Fact]
    public async Task A_database_file_the_store_creates_uses_a_write_ahead_log_and_keeps_it_when_opened_again()
    {
        var cancel = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(), "alexandria-journal-" + Path.GetRandomFileName() + ".db");
        var connection = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        try
        {
            await using (var store = new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, connection)))
            {
                await store.CreateSchema(cancel);
            }

            Assert.Equal("wal", await JournalMode(connection, cancel));

            await using (var again = new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, connection)))
            {
                await again.CreateSchema(cancel);
            }

            Assert.Equal("wal", await JournalMode(connection, cancel));
        }
        finally
        {
            foreach (var file in new[] { path, path + "-wal", path + "-shm" })
            {
                File.Delete(file);
            }
        }
    }

    private static async Task<string?> JournalMode(string connectionString, CancellationToken cancel)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancel);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode;";
        return (string?)await command.ExecuteScalarAsync(cancel);
    }
}
