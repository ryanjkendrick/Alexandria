using Alexandria.Core.Logging;
using Alexandria.Core.Storage;
using Microsoft.Data.Sqlite;

namespace Alexandria.Infrastructure.Persistence;

/// <summary>
/// The truncating checkpoint of one database file (decision 112): what takes a purged text out of the
/// write-ahead log, where the pages a purge replaced stay until the log is reset. It is tried when the store
/// opens the file, which covers a stop between a purge and its own; after each transaction that applied a
/// purge; and once a minute for as long as the log is not empty, whoever left it so, since a command that
/// purges ends before it could try again. A try outside the opening is made on a connection of its own, and
/// each gives up at once where a reader or another process stands in its way.
/// <para>
/// When an hour has passed since the first try that was blocked since the last that succeeded, one warning is
/// logged, and none again until one has succeeded (decisions 120 and 121). Each process counts for itself: it
/// knows nothing of another's tries, and one that restarts more often than hourly never warns (decision 123).
/// A warning the log's sink refuses with an exception is tried again with the next try: it reaches nobody, and
/// fails neither the timer nor a purge.
/// </para>
/// </summary>
/// <param name="settings">Where the database is, and the log a warning is written to.</param>
/// <param name="time">The clock of the minute and of the hour; without one there is neither, and only the first two tries are made.</param>
internal sealed class SqliteLog(SiteDatabaseSettings settings, TimeProvider? time) : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan WarnAfter = TimeSpan.FromHours(1);

    private readonly Lock _lock = new();
    private ITimer? _timer;
    private string? _path;
    private long? _blockedSince;
    private bool _warned;
    private bool _disposed;

    /// <summary>
    /// The first try of the store, on the connection that opened the file, before anything else uses it; and
    /// the start of those that follow. <paramref name="again"/> is called once a minute.
    /// </summary>
    public void Opened(SqliteConnection connection, Action again)
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _path = connection.DataSource + "-wal";
            if (time is not null)
            {
                // The timer is the store's, and carries nothing of the call that happened to open the file.
                using IDisposable? alone = ExecutionContext.IsFlowSuppressed() ? null : ExecutionContext.SuppressFlow();
                _timer = time.CreateTimer(_ => again(), null, Interval, Interval);
            }
        }

        Judge(IsEmpty() || Attempt(connection));
    }

    /// <summary>Tries once, if the log is not empty.</summary>
    public LogTruncation Truncate()
    {
        try
        {
            if (_path is not null && IsEmpty())
            {
                return Judge(true);
            }

            // A store that has opened nothing yet does not know where the log is until a connection says; and to
            // look for the log of a file that is not there makes no file.
            var beside = new SqliteConnectionStringBuilder(settings.ConnectionString) { Pooling = false };
            if (beside.Mode == SqliteOpenMode.ReadWriteCreate)
            {
                beside.Mode = SqliteOpenMode.ReadWrite;
            }

            using var connection = new SqliteConnection(beside.ToString());
            connection.Open();
            SqliteConnectionSetup.OnConnection(connection);
            _path ??= connection.DataSource + "-wal";
            return Judge(IsEmpty() || Attempt(connection));
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        {
            return Judge(false);
        }
    }

    /// <summary>Notes a try that was given up before it reached the file, because a write of this process has it.</summary>
    public LogTruncation GivenUp() => Judge(IsEmpty());

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _timer?.Dispose();
        }
    }

    /// <summary>Whether the log is empty or not there; not where nothing has said yet where it is.</summary>
    private bool IsEmpty() => _path is not null && new FileInfo(_path) is not { Exists: true, Length: > 0 };

    private static bool Attempt(SqliteConnection connection)
    {
        // SQLite answers at once that it was busy; the shortest wait is for a refusal it gives as an error instead,
        // which the driver would try again for as long as the connection's own.
        var waits = connection.DefaultTimeout;
        try
        {
            connection.DefaultTimeout = 1;
            return SqliteConnectionSetup.TruncateLog(connection);
        }
        catch (SqliteException)
        {
            return false;
        }
        finally
        {
            connection.DefaultTimeout = waits;
        }
    }

    private LogTruncation Judge(bool truncated)
    {
        TimeSpan blockedFor;
        lock (_lock)
        {
            if (truncated)
            {
                _blockedSince = null;
                _warned = false;
                return LogTruncation.Truncated;
            }

            if (time is null)
            {
                return LogTruncation.Blocked;
            }

            _blockedSince ??= time.GetTimestamp();
            blockedFor = time.GetElapsedTime(_blockedSince.Value);
            if (_warned || blockedFor < WarnAfter)
            {
                return LogTruncation.Blocked;
            }

            _warned = true;
        }

        try
        {
            settings.Log.Write(InfrastructureEvents.LogNotTruncated, LogValue.Duration(blockedFor));
        }
        catch (Exception)
        {
            // Whoever tries is a timer's thread, which an exception would end the process from, or a purge that has
            // committed.
            lock (_lock)
            {
                _warned = false;
            }
        }

        return LogTruncation.Blocked;
    }
}
