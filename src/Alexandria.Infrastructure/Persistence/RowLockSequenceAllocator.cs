using Alexandria.Core.Logging;
using Alexandria.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Alexandria.Infrastructure.Persistence;

/// <summary>
/// The row-lock mechanism of <see cref="ISequenceAllocator"/> (T-1, T-2): each transaction runs on a
/// context of its own, at read committed (<see cref="SiteDatabaseProviders.WriterIsolation"/>); its
/// unstamped work is written first, then it takes the exclusion by updating the one <c>SiteCounter</c> row, which locks it until commit on PostgreSQL and holds the write
/// lock on SQLite (whose write transactions begin immediate), reads the counter under that lock,
/// does its stamped work, stores the counter and commits. A rollback undoes the counter with
/// everything else, so a refused or failed write takes no sequence. On PostgreSQL a wait for the
/// counter that outlasts the writer connection's <c>lock_timeout</c> fails with a
/// <see cref="CounterUnavailableException"/>, and so does a transaction the server rolls back to break a
/// deadlock or because it cannot serialise it, which is also logged, to the product's log, as a
/// warning: writers that all take the counter first cannot deadlock with one another, so one that does
/// means something else took a lock first. In each the write kept nothing and took no sequence, and
/// nothing here tries it again. A site's first write that found no counter and then met a unique
/// violation reads the counter again once it has rolled back: if another writer made it meanwhile, the
/// write is told the site is initialised; if there is still none, the fault is the database's or the
/// caller's, and the provider's error is thrown as it came. Nothing is called retryable for want of a
/// counter.
/// </summary>
internal sealed class RowLockSequenceAllocator(Func<SiteDbContext> contexts, string provider, IProductLog log) : ISequenceAllocator
{
    public async Task<T> Run<T>(ISiteTransaction<T> transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        var foundCounter = false;
        try
        {
            await using var context = contexts();
            context.BeforeTransaction = transaction is IQueuedTransaction queued ? queued.TakeTurn : null;
            await using var database = await Begin(context, cancellationToken);
            var data = new SiteDataAccess(context);

            await transaction.Prepare(data, cancellationToken);
            if (context.ChangeTracker.HasChanges())
            {
                await context.SaveChangesAsync(cancellationToken);
            }

            // The exclusion: a write to the counter row, held until the transaction ends.
            var counter = await CounterExclusion.Take(context, data, provider, cancellationToken);
            foundCounter = counter is not null;

            var end = await transaction.UnderExclusion(data, counter, cancellationToken);
            if (!end.Commit)
            {
                await database.RollbackAsync(cancellationToken);
                return end.Result;
            }

            if (end.Counter is { } stored && !stored.Equals(counter))
            {
                data.PutCounter(stored, exists: counter is not null);
            }

            await context.SaveChangesAsync(cancellationToken);
            await context.CheckFencesBeforeCommit(cancellationToken);
            await database.CommitAsync(cancellationToken);
            return end.Result;
        }
        catch (Exception e) when (SiteDatabaseProviders.IsRolledBackByServer(provider, e))
        {
            log.Write(
                InfrastructureEvents.WriterRolledBack,
                LogValue.Enumerated(SiteDatabaseProviders.IsDeadlock(provider, e) ? RollbackReason.Deadlock : RollbackReason.SerializationFailure),
                LogValue.Failure(e));
            throw CounterExclusion.RolledBack(e);
        }
        catch (Exception e) when (!foundCounter && SiteDatabaseProviders.IsUniqueViolation(provider, e))
        {
            // A site's first write found no counter and its rows met another's on their keys. Only if a
            // counter is there now did another writer make the site's first rows meanwhile; otherwise the
            // rows were there without a counter, which trying again would never mend.
            if (await CounterExists(cancellationToken))
            {
                throw CounterExclusion.MadeMeanwhile(e);
            }

            throw;
        }
    }

    /// <summary>
    /// Begins the transaction, which on SQLite takes the file's write lock: where another process has it for
    /// longer than the connection waits (its default timeout), the write fails with the retryable error, before
    /// it has read anything.
    /// </summary>
    private async Task<IDbContextTransaction> Begin(SiteDbContext context, CancellationToken cancellationToken)
    {
        try
        {
            return await context.Database.BeginTransactionAsync(SiteDatabaseProviders.WriterIsolation, cancellationToken);
        }
        catch (Exception e) when (SiteDatabaseProviders.IsLockTimeout(provider, e))
        {
            throw CounterExclusion.Unavailable(e);
        }
    }

    private async Task<bool> CounterExists(CancellationToken cancellationToken)
    {
        await using var context = contexts();
        return await context.Set<SiteCounter>().AsNoTracking().AnyAsync(cancellationToken);
    }
}
