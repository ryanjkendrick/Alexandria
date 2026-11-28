using Alexandria.Core.Storage;
using Microsoft.EntityFrameworkCore;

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
/// deadlock or because it cannot serialise it, and the first write of a site whose counter another
/// writer made at the same moment: in each the write kept nothing and took no sequence, and nothing here
/// tries it again.
/// </summary>
internal sealed class RowLockSequenceAllocator(Func<SiteDbContext> contexts, string provider) : ISequenceAllocator
{
    public async Task<T> Run<T>(ISiteTransaction<T> transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        var foundCounter = false;
        try
        {
            await using var context = contexts();
            await using var database = await context.Database.BeginTransactionAsync(SiteDatabaseProviders.WriterIsolation, cancellationToken);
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
            await database.CommitAsync(cancellationToken);
            return end.Result;
        }
        catch (Exception e) when (SiteDatabaseProviders.IsRolledBackByServer(provider, e))
        {
            throw CounterExclusion.RolledBack(e);
        }
        catch (Exception e) when (!foundCounter && SiteDatabaseProviders.IsUniqueViolation(provider, e))
        {
            // A site's first write found no counter; another, at the same moment, made it first, and the
            // rows both wrote met on their keys. Tried again, this write finds the counter.
            throw CounterExclusion.MadeMeanwhile(e);
        }
    }
}
