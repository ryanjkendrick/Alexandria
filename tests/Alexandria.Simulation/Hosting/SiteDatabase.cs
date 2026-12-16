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

    /// <summary>
    /// Puts <paramref name="database"/> back, in place, to the snapshot's content (<see cref="Simulation.PutBack"/>
    /// of the contract, I-10): the same database under the same connection string, holding afterwards
    /// what the snapshot holds and nothing of what was written since. The engine calls it only while
    /// the instance on the database is stopped and no client has a connection to it in use; the
    /// snapshot is kept. A provider that cannot do it yet throws
    /// <see cref="SiteHostNotImplementedException"/>, which the engine turns into "not implemented".
    /// </summary>
    Task PutBack(SiteDatabase database, DatabaseSnapshot snapshot) =>
        throw new SiteHostNotImplementedException($"{nameof(ISiteDatabaseProvider)}.{nameof(PutBack)} of {Name}", "P1A-0");

    /// <summary>
    /// What the server says of its sessions <paramref name="sessions"/> now: for each, what it is doing and
    /// what it waits for, and of every session that blocks one of them, what that one is doing. For the
    /// report of a stalled race; null from a provider that has no sessions. It never waits long.
    /// </summary>
    Task<string?> DescribeSessions(IReadOnlyCollection<int> sessions) => Task.FromResult<string?>(null);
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

    /// <summary>
    /// Records that a writer's transaction sent <paramref name="statement"/> before the statement that takes
    /// the counter (P0-19, part 2, item 7). The PostgreSQL provider fails the database's disposal with every
    /// such statement; the SQLite provider, whose writers queue at the start of their transactions, keeps
    /// nothing.
    /// </summary>
    public virtual void WriterOrderBroken(string statement)
    {
    }

    /// <summary>
    /// Records a statement a writer's transaction sent after the one that takes the counter, so while every other
    /// writer at the site waits (P0-19, part 3). The PostgreSQL provider asks the server how it would run each as
    /// the database is disposed, and fails the disposal with every one that scans a growing table that no index
    /// serves (<see cref="ScanGuard"/>); the SQLite provider keeps nothing.
    /// </summary>
    public virtual void SentUnderTheCounter(string statement)
    {
    }

    /// <summary>The distinct statements recorded by <see cref="SentUnderTheCounter"/> so far; none on SQLite.</summary>
    public virtual IReadOnlyCollection<string> StatementsUnderTheCounter => [];

    public override string ToString() => Provider;
}

/// <summary>A copy of a database, kept by the engine for a backup.</summary>
public abstract class DatabaseSnapshot : IAsyncDisposable
{
    public abstract ValueTask DisposeAsync();
}
