using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Alexandria.Infrastructure.Persistence;

/// <summary>
/// The raw statements that lift the statement and idle limits for the rest of a PostgreSQL transaction
/// and put them back. They set two session parameters with <c>set_config</c> and name no table, so they
/// change no replicated row. This type exists apart from <see cref="SiteDataAccess"/>, the one class
/// that makes every replicated write, so that the architecture test's list of permitted raw statements
/// (<c>bulk-write-exceptions.txt</c>) covers these statements and nothing else: an exception for
/// <see cref="SiteDataAccess"/> would cover any raw statement added there later. Nothing else may be
/// added to this type; in particular no statement that names a table, and nothing that sends SQL other
/// than these.
/// </summary>
internal static class WriterLimits
{
    /// <summary>Sets <c>statement_timeout</c> and <c>idle_in_transaction_session_timeout</c> to none, to the end of the transaction.</summary>
    public static Task Lift(DatabaseFacade database, CancellationToken cancellationToken) =>
        database.ExecuteSqlRawAsync(
            "SELECT set_config('statement_timeout', '0', true), set_config('idle_in_transaction_session_timeout', '0', true)",
            cancellationToken);

    /// <summary>Sets both back to the connection's own values, to the end of the transaction.</summary>
    public static async Task PutBack(DatabaseFacade database, CancellationToken cancellationToken)
    {
        await database.ExecuteSqlRawAsync(
            "SELECT set_config('statement_timeout', reset_val, true) FROM pg_settings WHERE name = 'statement_timeout'",
            cancellationToken);
        await database.ExecuteSqlRawAsync(
            "SELECT set_config('idle_in_transaction_session_timeout', reset_val, true) FROM pg_settings WHERE name = 'idle_in_transaction_session_timeout'",
            cancellationToken);
    }
}
