using Alexandria.Infrastructure.Persistence;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;
using Microsoft.Data.Sqlite;

namespace Alexandria.Infrastructure.Tests;

/// <summary>
/// The database a store test runs on: in a run on PostgreSQL (<see cref="TestDatabases"/>), a database
/// of its own on the server, made and dropped by the harness's provider; otherwise SQLite, in memory or,
/// where writers on several threads must really wait for each other's lock, in a file. The file is
/// SQLite's alone: a shared-cache memory database locks tables rather than the database, and a server's
/// database has no such difference.
/// </summary>
internal sealed class StoreDatabase : IAsyncDisposable
{
    private readonly SiteDatabase? _database;
    private readonly string? _file;

    private StoreDatabase(SiteDatabaseSettings settings, SiteDatabase? database, string? file)
    {
        Settings = settings;
        _database = database;
        _file = file;
    }

    /// <summary>The provider and connection string, every other setting at the product's default.</summary>
    public SiteDatabaseSettings Settings { get; }

    /// <summary>Whether it is PostgreSQL.</summary>
    public bool OnPostgreSql => Settings.Provider == SiteDatabaseProviders.PostgreSql;

    public static async Task<StoreDatabase> Open(bool sqliteFile = false)
    {
        if (TestDatabases.OnPostgreSql || !sqliteFile)
        {
            var database = await TestDatabases.Provider.Create();
            return new StoreDatabase(ProductSite.SettingsOf(database, checkWriterOrder: false), database, file: null);
        }

        // SQLite hands its write lock to whoever polls first, with no queue, so on a busy machine a
        // writer can be passed over again and again. A long wait keeps the tests about contention and
        // not about the load of the machine they run on.
        var path = Path.Combine(Path.GetTempPath(), "alexandria-allocator-" + Path.GetRandomFileName() + ".db");
        var connection = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 300 }.ToString();
        return new StoreDatabase(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, connection), database: null, path);
    }

    /// <summary>A database on the PostgreSQL server of <see cref="TestDatabases.PostgreSql"/>, whatever the run's provider.</summary>
    public static async Task<StoreDatabase> OpenPostgreSql()
    {
        var database = await TestDatabases.PostgreSql.Create();
        return new StoreDatabase(ProductSite.SettingsOf(database, checkWriterOrder: false), database, file: null);
    }

    public async ValueTask DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }

        if (_file is not null)
        {
            SqliteConnection.ClearAllPools();
            File.Delete(_file);
        }
    }
}
