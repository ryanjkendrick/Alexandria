using System.Data.Common;
using Alexandria.Simulation.Hosting;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Simulation.Product;

/// <summary>
/// The race scheduler's interleaving point (engine.md, "Races"): every database transaction the
/// product begins at this instance first awaits <see cref="IInterleaving.Yield"/>. The product only
/// accepts interceptors from its composition root and knows nothing of the simulation. When the
/// interceptor runs, the context holds an open connection and no transaction: an open SQLite
/// connection holds no lock, so the other action of a race cannot wait on it.
/// </summary>
internal sealed class InterleavingInterceptor(IInterleaving interleaving) : DbTransactionInterceptor
{
    public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
        DbConnection connection,
        TransactionStartingEventData eventData,
        InterceptionResult<DbTransaction> result,
        CancellationToken cancellationToken = default)
    {
        await interleaving.Yield();
        return result;
    }

    public override InterceptionResult<DbTransaction> TransactionStarting(
        DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result)
    {
        // A synchronous caller may block on the yield (IInterleaving); the product begins every
        // transaction asynchronously, so this path is only a safeguard.
        interleaving.Yield().AsTask().GetAwaiter().GetResult();
        return result;
    }
}
