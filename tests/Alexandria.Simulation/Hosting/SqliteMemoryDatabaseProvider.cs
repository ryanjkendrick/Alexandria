using Microsoft.Data.Sqlite;

namespace Alexandria.Simulation.Hosting;

/// <summary>
/// In-memory SQLite: each database is a named shared-cache memory database, kept alive by one
/// connection the provider holds open until the database is disposed. Any number of further
/// connections to its connection string see the same database. A snapshot is another such
/// database filled by SQLite's online backup.
/// </summary>
public sealed class SqliteMemoryDatabaseProvider : ISiteDatabaseProvider
{
    // Names only need to be unique in the process; they never reach an observation or a trace.
    private static long s_lastName;

    public string Name => SiteDatabase.Sqlite;

    public bool RunsWritersConcurrently => false;

    public Task<SiteDatabase> Create() => Task.FromResult<SiteDatabase>(Open());

    public Task<DatabaseSnapshot> Snapshot(SiteDatabase database)
    {
        var source = Require(database);
        var copy = Open();
        source.KeepAlive.BackupDatabase(copy.KeepAlive);
        return Task.FromResult<DatabaseSnapshot>(new SqliteSnapshot(copy));
    }

    public Task<SiteDatabase> Restore(DatabaseSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot is not SqliteSnapshot sqlite)
        {
            throw new ArgumentException("The snapshot was not taken by this provider.", nameof(snapshot));
        }

        var restored = Open();
        sqlite.Copy.KeepAlive.BackupDatabase(restored.KeepAlive);
        return Task.FromResult<SiteDatabase>(restored);
    }

    /// <summary>
    /// SQLite's online backup copies the snapshot over the database through the connection that
    /// keeps it alive, so its name, and so its connection string, stay as they were.
    /// </summary>
    public Task PutBack(SiteDatabase database, DatabaseSnapshot snapshot)
    {
        var target = Require(database);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot is not SqliteSnapshot sqlite)
        {
            throw new ArgumentException("The snapshot was not taken by this provider.", nameof(snapshot));
        }

        sqlite.Copy.KeepAlive.BackupDatabase(target.KeepAlive);
        return Task.CompletedTask;
    }

    private static SqliteMemoryDatabase Open()
    {
        var name = "alexandria-" + Interlocked.Increment(ref s_lastName).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = name,
            Mode = SqliteOpenMode.Memory,
            Cache = SqliteCacheMode.Shared,
            Pooling = false,
        }.ToString();
        var keepAlive = new SqliteConnection(connectionString);
        keepAlive.Open();
        return new SqliteMemoryDatabase(connectionString, keepAlive);
    }

    private static SqliteMemoryDatabase Require(SiteDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);
        return database as SqliteMemoryDatabase
            ?? throw new ArgumentException("The database was not created by this provider.", nameof(database));
    }

    private sealed class SqliteMemoryDatabase(string connectionString, SqliteConnection keepAlive) : SiteDatabase
    {
        public SqliteConnection KeepAlive { get; } = keepAlive;

        public override string Provider => Sqlite;

        public override string ConnectionString { get; } = connectionString;

        public override ValueTask DisposeAsync() => KeepAlive.DisposeAsync();
    }

    private sealed class SqliteSnapshot(SqliteMemoryDatabase copy) : DatabaseSnapshot
    {
        public SqliteMemoryDatabase Copy { get; } = copy;

        public override ValueTask DisposeAsync() => Copy.DisposeAsync();
    }
}
