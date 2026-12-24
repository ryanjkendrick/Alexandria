using System.Data.Common;

namespace Alexandria.Infrastructure.Persistence;

/// <summary>
/// Every statement of SQLite's own that sets up a connection or a database file (decision 112). They are
/// pragmas and name no table, so they change no replicated row. This type exists apart from the store so
/// that the architecture test's list of permitted raw statements (<c>bulk-write-exceptions.txt</c>) covers
/// these and nothing else; no statement that names a table may be added to it.
/// <para>
/// It is called by <see cref="SqliteConnectionInterceptor"/> for the connections of the model, and directly
/// by whatever opens a file without the model, as a backup does. The wait for a lock is no pragma: it is the
/// connection string's <c>Default Timeout</c>, by which the driver tries again itself, and which whoever
/// makes the store chooses.
/// </para>
/// </summary>
internal static class SqliteConnectionSetup
{
    /// <summary>
    /// What belongs to every connection: a deleted row's bytes are overwritten with zeros, so that a purge
    /// leaves none in the file (X-5); the write-ahead log is cut to nothing when it is reset; and each commit
    /// is flushed to the disk before it is answered (I-10; decision 122), whatever SQLite was built to do.
    /// </summary>
    public static void OnConnection(DbConnection connection) =>
        First(connection, "PRAGMA secure_delete = 1; PRAGMA journal_size_limit = 0; PRAGMA synchronous = FULL;");

    /// <summary>
    /// What belongs to the file, once in the life of a store and before its first use: the write-ahead log,
    /// without which a reader and a writer hold each other off. A file made by <c>VACUUM INTO</c>, as a backup
    /// is, does not have it.
    /// </summary>
    public static void OnFile(DbConnection connection)
    {
        if (First(connection, "PRAGMA journal_mode;") is "wal")
        {
            return;
        }

        if (First(connection, "PRAGMA journal_mode = WAL;") is not "wal" and var mode)
        {
            throw new InvalidOperationException(
                $"The database file cannot have a write-ahead log, which a site needs: SQLite left its journal mode at '{mode}'. A file on a network share cannot.");
        }
    }

    /// <summary>
    /// Copies the write-ahead log into the database file and cuts it to nothing (a truncating checkpoint), and
    /// says whether it did: with a reader or a writer in its way SQLite does not wait, and answers that it was
    /// busy. On a connection with no transaction open.
    /// </summary>
    public static bool TruncateLog(DbConnection connection) => First(connection, "PRAGMA wal_checkpoint(TRUNCATE);") is 0L;

    /// <summary>Runs every statement of <paramref name="sql"/>, and gives the first value of the first row that any of them returns.</summary>
    private static object? First(DbConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        object? first = null;
        do
        {
            while (reader.Read())
            {
                first ??= reader.GetValue(0);
            }
        }
        while (reader.NextResult());

        return first;
    }
}
