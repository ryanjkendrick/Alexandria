using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Infrastructure.Persistence;

/// <summary>
/// Waits for the turn of a write among the writes of its process (<see cref="SiteDbContext.BeforeTransaction"/>)
/// as its transaction begins. It is the last of a store's interceptors: one the store was given may do anything
/// before a transaction begins, wait for another write among it, and the turn is not held meanwhile.
/// </summary>
internal sealed class SqliteTurnInterceptor : DbTransactionInterceptor
{
    public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
        DbConnection connection,
        TransactionStartingEventData eventData,
        InterceptionResult<DbTransaction> result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is SiteDbContext { BeforeTransaction: { } wait })
        {
            await wait(cancellationToken);
        }

        return result;
    }
}
