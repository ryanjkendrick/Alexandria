using System.Data;
using System.Globalization;
using Alexandria.Core.Logging;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Alexandria.Infrastructure.Persistence;

/// <summary>The two mechanisms of <c>ISequenceAllocator</c> (T-1, T-2): the one exclusion every write passes through.</summary>
public enum SequenceMechanism
{
    /// <summary>Each transaction runs on its own connection and holds the counter row until it commits.</summary>
    RowLock,

    /// <summary>One committer runs queued transactions one after another, several in one database transaction.</summary>
    SingleCommitter,
}

/// <summary>What a connection is opened for, which decides the timeouts it starts with on PostgreSQL.</summary>
public enum ConnectionUse
{
    Read,
    Write,
    Migrate,
}

/// <summary>Where a site's database is and how to reach it, as a composition root gives it.</summary>
/// <param name="Provider">One of <see cref="SiteDatabaseProviders"/>.</param>
/// <param name="ConnectionString">The provider's connection string.</param>
public sealed record SiteDatabaseSettings(string Provider, string ConnectionString)
{
    /// <summary>Where the store logs; nothing is kept unless the composition root gives a log.</summary>
    public IProductLog Log { get; init; } = ProductLog.None;

    /// <summary>Interceptors the composition root adds to every context, such as one that observes transactions.</summary>
    public IReadOnlyList<IInterceptor> Interceptors { get; init; } = [];

    /// <summary>
    /// Which mechanism allocates sequences and the HLC; the row lock unless the composition root says
    /// otherwise. <b>The single committer is not to be chosen yet.</b> Three things must be done first, each
    /// recorded in the load tool's document: a deadline for each transaction it runs (code that never
    /// returns stops every write at the site for as long as it does, and the server's timeouts cannot return
    /// it); a deadline for a request from when it is queued, and a bound on the queue, so that a caller that
    /// cannot be served fails with the retryable error (<see cref="CounterLockTimeout"/> applies only to the
    /// batch's own statement that takes the counter); and a decision on how a whole request is bounded, since
    /// <c>lock_timeout</c> bounds each wait for a lock and not a request (PostgreSQL 19's
    /// <c>transaction_timeout</c> could). A transaction that runs another through the same committer from
    /// inside its own part is refused at once, but one that does it with the flow of control suppressed
    /// or through a worker it waits for cannot be recognised, and waits for itself: only the deadline for
    /// each transaction ends that. A store with the committer owns a task: make it a singleton and
    /// dispose it.
    /// </summary>
    public SequenceMechanism Mechanism { get; init; } = SequenceMechanism.RowLock;

    /// <summary>
    /// The most transactions the single committer runs in one database transaction. A larger batch
    /// shares one flush among more writes and holds the counter longer; the bound keeps the longest
    /// wait of the last write of a batch in view. Used by <see cref="SequenceMechanism.SingleCommitter"/> only.
    /// </summary>
    public int CommitterBatchLimit { get; init; } = 32;

    // ---- PostgreSQL timeouts (multi-site-replication.md, "Sequence and HLC allocation"). Each is
    // ---- set on the connection when it starts, by the provider seam; none applies on SQLite but the first,
    // ---- which bounds the queue of writers there. Zero turns one off.

    /// <summary>
    /// <c>lock_timeout</c> of a writer connection: how long a statement waits for a lock, the
    /// statement that takes the counter above all, before it fails and the write fails with a
    /// <see cref="Alexandria.Core.Storage.CounterUnavailableException"/> (5 seconds, the design's default).
    /// It bounds each wait for a lock, not the whole request: a wait for the counter waits for the row's
    /// tuple lock and then for the holder's transaction, each under it. Zero turns it off, and a wait for
    /// the counter then ends at <see cref="WriterStatementTimeout"/> with an error that is not the
    /// retryable one. On SQLite it is how long a write waits in the process's own queue, with the same error
    /// (decision 112); the wait for another process's lock on the file is the connection string's
    /// <c>Default Timeout</c>.
    /// </summary>
    public TimeSpan CounterLockTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// <c>statement_timeout</c> of a writer connection: how long one statement of a write may run.
    /// Thirty seconds: far above the longest statement a write issues (a batch of inserts for a
    /// generation's chunks takes well under a second), and above the lock timeout, so that a wait for
    /// a lock ends as a lock timeout and never as a statement timeout; a statement that runs for
    /// longer is stuck and is better ended than waited for.
    /// </summary>
    public TimeSpan WriterStatementTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// <c>idle_in_transaction_session_timeout</c>: a session that sits idle in a transaction this long
    /// is ended by the server, and its locks are released (30 seconds, the design's default).
    /// </summary>
    public TimeSpan IdleInTransactionTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// TCP keepalives on both ends of a connection: the idle time before the first probe, set as
    /// Npgsql's <c>Tcp Keepalive Time</c> and the server's <c>tcp_keepalives_idle</c> (5 seconds).
    /// </summary>
    public TimeSpan TcpKeepAliveTime { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The time between probes: Npgsql's <c>Tcp Keepalive Interval</c> and the server's <c>tcp_keepalives_interval</c> (2 seconds).</summary>
    public TimeSpan TcpKeepAliveInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How many probes the server leaves unanswered before it ends the connection: <c>tcp_keepalives_count</c> (3).</summary>
    public int TcpKeepAliveCount { get; init; } = 3;

    /// <summary>
    /// The server's <c>tcp_user_timeout</c>: how long data sent to the client may stay unacknowledged
    /// before the server ends the connection (10 seconds). Npgsql has no client-side counterpart.
    /// </summary>
    public TimeSpan TcpUserTimeout { get; init; } = TimeSpan.FromSeconds(10);
}

/// <summary>
/// The provider seam: the only place a provider is named. Everything else in the model is the same
/// on both. What differs by provider is how a connection is made (and, on PostgreSQL, the timeouts
/// it starts with) and how a provider's error is recognised.
/// </summary>
public static class SiteDatabaseProviders
{
    public const string Sqlite = "Sqlite";

    public const string PostgreSql = "PostgreSql";

    /// <summary><c>SQLITE_BUSY</c>: another connection has the file's lock.</summary>
    private const int SqliteBusy = 5;

    /// <summary><c>SQLITE_LOCKED</c>: another connection of a shared cache has the lock.</summary>
    private const int SqliteLocked = 6;

    /// <summary>
    /// Configures a context's provider, for one use of its connections. A connection for writers (every write
    /// transaction) starts with
    /// the writer timeouts too; one for readers has the keepalives and the idle-in-transaction limit
    /// only, so that a long consistent read is not cut by a statement timeout meant for writes. The two
    /// connection strings differ, and Npgsql keeps one pool for each string: a process has up to two
    /// pools, each bounded by the connection string's <c>Maximum Pool Size</c>, so the connections it
    /// may open are twice that, and a server's <c>max_connections</c> must allow both. A migration's connection
    /// is of no pool.
    /// </summary>
    internal static DbContextOptionsBuilder<TContext> Use<TContext>(this DbContextOptionsBuilder<TContext> builder, SiteDatabaseSettings settings, ConnectionUse use)
        where TContext : DbContext =>
        settings.Provider switch
        {
            Sqlite => builder.UseSqlite(settings.ConnectionString),
            PostgreSql => builder.UseNpgsql(PostgreSqlConnection(settings, use)),
            _ => throw new NotSupportedException($"There is no site database provider named '{settings.Provider}'."),
        };

    /// <summary>
    /// Whether the settings name a database of SQLite's in a file that connections share through its
    /// write-ahead log, which is what a site's database is. A database in memory has no log, and does not let a
    /// reader go on beside a writer.
    /// </summary>
    internal static bool IsSqliteFile(SiteDatabaseSettings settings)
    {
        if (settings.Provider != Sqlite)
        {
            return false;
        }

        var connection = new SqliteConnectionStringBuilder(settings.ConnectionString);
        return connection.DataSource.Length > 0
            && !connection.DataSource.Contains(":memory:", StringComparison.OrdinalIgnoreCase)
            && !connection.DataSource.Contains("mode=memory", StringComparison.OrdinalIgnoreCase)
            && connection.Mode != SqliteOpenMode.Memory;
    }

    /// <summary>
    /// Refuses a file of SQLite's whose connections are to share a cache: they would lock tables against each
    /// other, a reader and a writer among them, whatever the write-ahead log keeps for the reader.
    /// </summary>
    /// <exception cref="ArgumentException">The settings ask for it.</exception>
    internal static void RefuseSharedCacheOnFile(SiteDatabaseSettings settings)
    {
        if (!IsSqliteFile(settings))
        {
            return;
        }

        var connection = new SqliteConnectionStringBuilder(settings.ConnectionString);
        if (connection.Cache == SqliteCacheMode.Shared || connection.DataSource.Contains("cache=shared", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "A site's database file cannot be opened with a shared cache (Cache=Shared): readers and writers would hold each other off. Leave the setting out.",
                nameof(settings));
        }
    }

    /// <summary>
    /// The connection string a PostgreSQL context uses: the given one with TCP keepalives and, as
    /// startup parameters of the session (the <c>options</c> of the startup packet, which the server
    /// keeps as the session's defaults, so that the pool's reset of a connection does not lose them),
    /// the timeouts. A startup parameter is used, not a statement run at each start, so that the
    /// settings apply to every statement, the one that takes the counter included, with no SQL of
    /// the product's own to keep in step.
    /// </summary>
    public static string PostgreSqlConnection(SiteDatabaseSettings settings, bool forWriters) =>
        PostgreSqlConnection(settings, forWriters ? ConnectionUse.Write : ConnectionUse.Read);

    /// <summary>
    /// As <see cref="PostgreSqlConnection(SiteDatabaseSettings, bool)"/>, for any use. A migration's waits for a
    /// lock are bounded as a write's are (<c>lock_timeout</c>), and its statements are not, neither by the server
    /// nor by the driver, whose own bound is 30 seconds: one may alter a large table. It is made once, so its
    /// connection is not pooled. SQLite needs none of this: the driver's timeout there is the wait for the file's
    /// lock alone, and no statement that runs is ever cut.
    /// </summary>
    public static string PostgreSqlConnection(SiteDatabaseSettings settings, ConnectionUse use)
    {
        var builder = new NpgsqlConnectionStringBuilder(settings.ConnectionString)
        {
            TcpKeepAlive = true,
            TcpKeepAliveTime = Seconds(settings.TcpKeepAliveTime),
            TcpKeepAliveInterval = Seconds(settings.TcpKeepAliveInterval),
        };
        var parameters = new List<string>();
        if (!string.IsNullOrWhiteSpace(builder.Options))
        {
            parameters.Add(builder.Options);
        }

        parameters.Add(Parameter("idle_in_transaction_session_timeout", Milliseconds(settings.IdleInTransactionTimeout)));
        parameters.Add(Parameter("tcp_keepalives_idle", Seconds(settings.TcpKeepAliveTime)));
        parameters.Add(Parameter("tcp_keepalives_interval", Seconds(settings.TcpKeepAliveInterval)));
        parameters.Add(Parameter("tcp_keepalives_count", settings.TcpKeepAliveCount));
        parameters.Add(Parameter("tcp_user_timeout", Milliseconds(settings.TcpUserTimeout)));

        // Durable commits on every connection (decision 122): a commit a power cut took back after the peer
        // had received its change would be a site that has gone back (I-10). It stands after the caller's own
        // parameters, because the server takes the last of a name.
        parameters.Add("-c synchronous_commit=on");
        if (use != ConnectionUse.Read)
        {
            parameters.Add(Parameter("lock_timeout", Milliseconds(settings.CounterLockTimeout)));
        }

        if (use == ConnectionUse.Write)
        {
            parameters.Add(Parameter("statement_timeout", Milliseconds(settings.WriterStatementTimeout)));
        }

        if (use == ConnectionUse.Migrate)
        {
            builder.Pooling = false;
            builder.CommandTimeout = 0;
        }

        builder.Options = string.Join(' ', parameters);
        return builder.ConnectionString;
    }

    /// <summary>
    /// Whether an exception, or one it wraps, is the provider's report that a statement waited longer
    /// than <c>lock_timeout</c> for a lock (SQLSTATE 55P03), or, on SQLite, that the database stayed locked for
    /// as long as the connection waits. The allocators turn it into a
    /// <see cref="Alexandria.Core.Storage.CounterUnavailableException"/> where it ends the statement that takes the counter.
    /// </summary>
    public static bool IsLockTimeout(string provider, Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (provider == PostgreSql
                ? e is PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable }
                : provider == Sqlite && e is SqliteException { SqliteErrorCode: SqliteBusy or SqliteLocked })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether an exception, or one it wraps, is the provider's report that the server rolled the
    /// transaction back: to break a deadlock (SQLSTATE 40P01) or because it could not serialise it (40001).
    /// The transaction kept nothing, so the row lock's allocator turns it into a
    /// <see cref="Alexandria.Core.Storage.CounterUnavailableException"/>, wherever in the transaction it came.
    /// </summary>
    public static bool IsRolledBackByServer(string provider, Exception exception) =>
        HasSqlState(provider, exception, PostgresErrorCodes.DeadlockDetected, PostgresErrorCodes.SerializationFailure);

    /// <summary>Whether an exception, or one it wraps, is the provider's report that the server broke a deadlock (SQLSTATE 40P01).</summary>
    public static bool IsDeadlock(string provider, Exception exception) =>
        HasSqlState(provider, exception, PostgresErrorCodes.DeadlockDetected);

    /// <summary>Whether an exception, or one it wraps, is the provider's report of a unique violation (SQLSTATE 23505).</summary>
    public static bool IsUniqueViolation(string provider, Exception exception) =>
        HasSqlState(provider, exception, PostgresErrorCodes.UniqueViolation);

    private static bool HasSqlState(string provider, Exception exception, params string[] states)
    {
        if (provider != PostgreSql)
        {
            return false;
        }

        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is PostgresException postgres && states.Contains(postgres.SqlState, StringComparer.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The isolation every writer's transaction asks for, stated rather than left to the driver or the
    /// server: read committed, so that each statement sees what was committed before it began, and above
    /// all a statement issued after the counter is granted sees what the previous holder committed (the
    /// exclusion of T-1, and the purge set a writer reads under it). Npgsql begins a transaction of
    /// unspecified level as read committed whatever the database's default; SQLite has no such level and
    /// runs it serializable, as it runs every transaction, and still begins it immediate.
    /// </summary>
    internal const IsolationLevel WriterIsolation = IsolationLevel.ReadCommitted;

    /// <summary>
    /// The isolation of a consistent read: repeatable read on PostgreSQL, which reads one snapshot for
    /// the whole transaction. SQLite's transactions are serializable whatever is asked, and what is asked
    /// says how one begins: the driver begins a transaction deferred for read uncommitted, and immediate
    /// for every other level. On a file a deferred one sees one state throughout and holds off no writer,
    /// since the write-ahead log keeps that state for it (decision 112). The driver lets the level mean what it
    /// says only over a shared cache, which no file has (<see cref="RefuseSharedCacheOnFile"/>); in memory
    /// the transaction begins immediate.
    /// </summary>
    internal static IsolationLevel ConsistentReadIsolation(SiteDatabaseSettings settings) =>
        settings.Provider == PostgreSql ? IsolationLevel.RepeatableRead
        : IsSqliteFile(settings) ? IsolationLevel.ReadUncommitted
        : IsolationLevel.Serializable;

    private static string Parameter(string name, long value) =>
        $"-c {name}={value.ToString(CultureInfo.InvariantCulture)}";

    private static long Milliseconds(TimeSpan value) =>
        value < TimeSpan.Zero ? throw new ArgumentOutOfRangeException(nameof(value), value, "A timeout is not negative.") : (long)value.TotalMilliseconds;

    private static int Seconds(TimeSpan value) =>
        value < TimeSpan.Zero ? throw new ArgumentOutOfRangeException(nameof(value), value, "A timeout is not negative.") : (int)Math.Ceiling(value.TotalSeconds);
}
