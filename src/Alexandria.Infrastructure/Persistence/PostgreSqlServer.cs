using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Alexandria.Infrastructure.Persistence;

/// <summary>
/// The one question asked of a PostgreSQL server about itself. The statement reads a setting of the
/// server's and names no table. This type exists apart from the store so that the architecture test's list
/// of permitted raw statements (<c>bulk-write-exceptions.txt</c>) covers this statement and nothing else;
/// nothing that writes, and nothing that names a table, may be added to it.
/// </summary>
internal static class PostgreSqlServer
{
    /// <summary>Whether the server flushes what it commits to the disk: its <c>fsync</c>.</summary>
    public static async Task<bool> Fsync(DatabaseFacade database, CancellationToken cancellationToken) =>
        await database.SqlQueryRaw<string>("SELECT current_setting('fsync') AS \"Value\"").SingleAsync(cancellationToken) == "on";
}
