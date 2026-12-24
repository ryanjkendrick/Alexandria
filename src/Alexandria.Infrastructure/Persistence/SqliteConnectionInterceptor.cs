using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Infrastructure.Persistence;

/// <summary>
/// Sets up each connection of one store's contexts as it is opened (<see cref="SqliteConnectionSetup"/>):
/// each time, since a pool gives a connection again whose settings another use may have changed; and, on
/// the first of the store's connections that can write, the file. Every context of the store opens its
/// connections through it, so nothing the store reads or writes comes before either. The driver runs every
/// statement of SQLite's synchronously, the asynchronous calls included.
/// </summary>
/// <param name="opened">
/// Called once, with the connection that opened the file as it has been set up; null where the database is no
/// file with a log (<see cref="SiteDatabaseProviders.IsSqliteFile"/>), and so has nothing to set up.
/// </param>
internal sealed class SqliteConnectionInterceptor(Action<SqliteConnection>? opened) : DbConnectionInterceptor
{
    private readonly Lock _opening = new();
    private volatile bool _opened = opened is null;

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) => SetUp(connection);

    public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        SetUp(connection);
        return Task.CompletedTask;
    }

    private void SetUp(DbConnection connection)
    {
        SqliteConnectionSetup.OnConnection(connection);

        // Before it creates a database, the framework looks for one through a connection that can only read.
        if (_opened || new SqliteConnectionStringBuilder(connection.ConnectionString).Mode == SqliteOpenMode.ReadOnly)
        {
            return;
        }

        lock (_opening)
        {
            if (!_opened)
            {
                SqliteConnectionSetup.OnFile(connection);
                opened!((SqliteConnection)connection);
                _opened = true;
            }
        }
    }
}
