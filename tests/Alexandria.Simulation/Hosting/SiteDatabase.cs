namespace Alexandria.Simulation.Hosting;

/// <summary>
/// Supplies databases to instances: a fresh one for each new instance, and a snapshot of one that
/// can be restored into a fresh one (a backup). The site host never sees which provider it is
/// beyond <see cref="SiteDatabase.Provider"/> and the connection string. This package implements
/// it for in-memory SQLite; package P0-19 adds PostgreSQL.
/// </summary>
public interface ISiteDatabaseProvider
{
    /// <summary>The provider's name, as <see cref="SiteDatabase.Provider"/> gives it.</summary>
    string Name { get; }

    /// <summary>
    /// Whether two writers can hold transactions at once. When false (SQLite) a race interleaves its
    /// two actions at their transaction boundaries, one at a time; when true they run on two threads.
    /// </summary>
    bool RunsWritersConcurrently { get; }

    /// <summary>A fresh, empty database.</summary>
    Task<SiteDatabase> Create();

    /// <summary>A copy of the database as it is now.</summary>
    Task<DatabaseSnapshot> Snapshot(SiteDatabase database);

    /// <summary>A fresh database holding the snapshot's content.</summary>
    Task<SiteDatabase> Restore(DatabaseSnapshot snapshot);
}

/// <summary>One database, alive until it is disposed.</summary>
public abstract class SiteDatabase : IAsyncDisposable
{
    /// <summary>The provider name of in-memory SQLite.</summary>
    public const string Sqlite = "Sqlite";

    /// <summary>The provider name of PostgreSQL.</summary>
    public const string PostgreSql = "PostgreSql";

    /// <summary>Which database engine this is, such as <see cref="Sqlite"/>.</summary>
    public abstract string Provider { get; }

    /// <summary>How the product connects to it.</summary>
    public abstract string ConnectionString { get; }

    public abstract ValueTask DisposeAsync();

    /// <summary>
    /// Tells the database that a client connects to it with <paramref name="connectionString"/>, which may
    /// differ from <see cref="ConnectionString"/> (a client adds its own settings). A provider whose clients
    /// pool their connections closes the idle ones of each such string before it copies or drops the
    /// database. The SQLite provider needs nothing.
    /// </summary>
    public virtual void ConnectsWith(string connectionString)
    {
    }

    /// <summary>
    /// Records a statement a client sent to the database. The PostgreSQL provider checks what was sent when
    /// the database is disposed (<see cref="SqlOrderingGuard"/>); the SQLite provider keeps nothing.
    /// </summary>
    public virtual void Executed(string statement)
    {
    }

    public override string ToString() => Provider;
}

/// <summary>A copy of a database, kept by the engine for a backup.</summary>
public abstract class DatabaseSnapshot : IAsyncDisposable
{
    public abstract ValueTask DisposeAsync();
}
