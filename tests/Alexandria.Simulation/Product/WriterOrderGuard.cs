using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Alexandria.Simulation.Hosting;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Simulation.Product;

/// <summary>The statement by which a writer takes the exclusion: a write to the one counter row that changes nothing.</summary>
internal static partial class CounterStatement
{
    /// <summary>Whether <paramref name="sql"/> is the statement that takes the counter, as either provider sends it.</summary>
    public static bool Takes(string sql) => !string.IsNullOrEmpty(sql) && Pattern().IsMatch(sql);

    /// <summary>
    /// Whether <paramref name="sql"/> ends with the statement that takes the counter, alone or after others in
    /// one command (as a change from test code may send it): what the race scheduler watches for.
    /// </summary>
    public static bool EndsWithIt(string sql) => !string.IsNullOrEmpty(sql) && Ending().IsMatch(sql);

    [GeneratedRegex(
        """^\s*UPDATE\s+"SiteCounter"\s+AS\s+"?(?<alias>\w+)"?\s+SET\s+"NextSequence"\s*=\s*"?\k<alias>"?\."NextSequence"\s*;?\s*$""",
        RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Pattern();

    [GeneratedRegex(
        """(?:^|;)\s*UPDATE\s+"SiteCounter"\s+AS\s+"?(?<alias>\w+)"?\s+SET\s+"NextSequence"\s*=\s*"?\k<alias>"?\."NextSequence"\s*;?\s*$""",
        RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Ending();
}

/// <summary>
/// The guard on the order of a writer's locks (P0-19, part 2, item 7). Every writer's transaction asks
/// for read committed (the product's writer isolation); in each, the first statement sent must be
/// the one that takes the counter. Since every writer takes the counter before anything else, no two
/// writers can hold locks in opposite orders. A transaction of any other level (a consistent read, the
/// creation of the schema) is not a writer's and is not checked. What breaks the rule is handed to
/// <see cref="SiteDatabase.WriterOrderBroken"/>, which the PostgreSQL provider checks as the database is
/// released, so that the test that issued it fails, whatever path issued it.
/// </summary>
internal sealed class WriterOrderGuard(SiteDatabase database)
{
    private readonly ConditionalWeakTable<DbConnection, StrongBox<IsolationLevel>> _asked = [];
    private readonly ConditionalWeakTable<DbTransaction, StrongBox<bool>> _awaitingCounter = [];

    public IInterceptor[] Interceptors => [new Transactions(this), new Commands(this)];

    // The level the product asks for, not the one the driver reports: Npgsql reports an unspecified
    // level (EF's own transaction that creates the schema) as read committed.
    private void Asking(DbConnection connection, IsolationLevel level) => _asked.AddOrUpdate(connection, new StrongBox<IsolationLevel>(level));

    private void Began(DbConnection connection, DbTransaction transaction)
    {
        if (_asked.TryGetValue(connection, out var level) && level.Value == IsolationLevel.ReadCommitted)
        {
            _awaitingCounter.AddOrUpdate(transaction, new StrongBox<bool>(true));
        }
    }

    private void Sending(DbCommand command)
    {
        if (command.Transaction is not { } transaction
            || !_awaitingCounter.TryGetValue(transaction, out var awaiting))
        {
            return;
        }

        if (!awaiting.Value)
        {
            // The counter is held: every writer at the site waits while this statement runs (P0-19, part 3).
            database.SentUnderTheCounter(command.CommandText);
            return;
        }

        awaiting.Value = false;
        if (!CounterStatement.Takes(command.CommandText))
        {
            database.WriterOrderBroken(command.CommandText);
        }
    }

    private sealed class Transactions(WriterOrderGuard guard) : DbTransactionInterceptor
    {
        public override InterceptionResult<DbTransaction> TransactionStarting(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result)
        {
            guard.Asking(connection, eventData.IsolationLevel);
            return result;
        }

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            guard.Asking(connection, eventData.IsolationLevel);
            return ValueTask.FromResult(result);
        }

        public override DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
        {
            guard.Began(connection, result);
            return result;
        }

        public override ValueTask<DbTransaction> TransactionStartedAsync(
            DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
        {
            guard.Began(connection, result);
            return ValueTask.FromResult(result);
        }
    }

    private sealed class Commands(WriterOrderGuard guard) : DbCommandInterceptor
    {
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            guard.Sending(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            guard.Sending(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            guard.Sending(command);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            guard.Sending(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            guard.Sending(command);
            return result;
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            guard.Sending(command);
            return ValueTask.FromResult(result);
        }
    }
}
