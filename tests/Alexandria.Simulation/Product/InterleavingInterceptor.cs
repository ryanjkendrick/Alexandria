using System.Data;
using System.Data.Common;
using Alexandria.Simulation.Hosting;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Alexandria.Simulation.Product;

/// <summary>
/// The race scheduler's interleaving point (engine.md, "Races"): every database transaction the
/// product begins at this instance first awaits <see cref="IInterleaving.Yield"/>. The product only
/// accepts interceptors from its composition root and knows nothing of the simulation. When the
/// interceptor runs, the context holds an open connection and no transaction: an open SQLite
/// connection holds no lock, so the other action of a race cannot wait on it, and an open PostgreSQL
/// connection outside a transaction holds none either. A transaction that reads one snapshot (a
/// consistent read: any level the product asks for above read committed) is reported as it begins.
/// </summary>
internal sealed class InterleavingInterceptor(IInterleaving interleaving, SiteRef site) : DbTransactionInterceptor
{
    public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
        DbConnection connection,
        TransactionStartingEventData eventData,
        InterceptionResult<DbTransaction> result,
        CancellationToken cancellationToken = default)
    {
        await interleaving.Yield();
        Began(eventData.IsolationLevel);
        return result;
    }

    public override InterceptionResult<DbTransaction> TransactionStarting(
        DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result)
    {
        // A synchronous caller may block on the yield (IInterleaving); the product begins every
        // transaction asynchronously, so this path is only a safeguard.
        interleaving.Yield().AsTask().GetAwaiter().GetResult();
        Began(eventData.IsolationLevel);
        return result;
    }

    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) => interleaving.Ended(site);

    public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        interleaving.Ended(site);
        return Task.CompletedTask;
    }

    public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) => interleaving.Ended(site);

    public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        interleaving.Ended(site);
        return Task.CompletedTask;
    }

    public override void TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData) => interleaving.Ended(site);

    public override Task TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        interleaving.Ended(site);
        return Task.CompletedTask;
    }

    private void Began(IsolationLevel level)
    {
        if (level is IsolationLevel.RepeatableRead or IsolationLevel.Serializable or IsolationLevel.Snapshot)
        {
            interleaving.Snapshot(site);
        }
    }
}

/// <summary>
/// Reports to the race scheduler every statement the product sends at this instance (<see
/// cref="IInterleaving.Sending"/>, <see cref="IInterleaving.Sent"/>), and the moment a transaction holds
/// the exclusion: when the statement that takes the counter returns (<see cref="IInterleaving.Holds"/>).
/// It changes no statement and waits for nothing.
/// </summary>
internal sealed class ExclusionInterceptor(IInterleaving interleaving, SiteRef site) : DbCommandInterceptor
{
    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Sending(command);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Sending(command);
        return ValueTask.FromResult(result);
    }

    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        interleaving.Sent(site);
        return result;
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        interleaving.Sent(site);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Sending(command);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Sending(command);
        return ValueTask.FromResult(result);
    }

    public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
    {
        Executed(command).AsTask().GetAwaiter().GetResult();
        return result;
    }

    public override async ValueTask<int> NonQueryExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        await Executed(command);
        return result;
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Sending(command);
        return result;
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Sending(command);
        return ValueTask.FromResult(result);
    }

    public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
    {
        interleaving.Sent(site);
        return result;
    }

    public override ValueTask<object?> ScalarExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, object? result, CancellationToken cancellationToken = default)
    {
        interleaving.Sent(site);
        return ValueTask.FromResult(result);
    }

    public override void CommandFailed(DbCommand command, CommandErrorEventData eventData) => interleaving.Sent(site);

    public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        interleaving.Sent(site);
        return Task.CompletedTask;
    }

    private void Sending(DbCommand command)
    {
        if (command.Transaction is not null && CounterStatement.EndsWithIt(command.CommandText))
        {
            interleaving.Requests(site);
        }

        interleaving.Sending(site, command.CommandText, (command.Connection as NpgsqlConnection)?.ProcessID);
    }

    private ValueTask Executed(DbCommand command)
    {
        interleaving.Sent(site);
        return command.Transaction is not null && CounterStatement.EndsWithIt(command.CommandText)
            ? interleaving.Holds(site)
            : ValueTask.CompletedTask;
    }
}
