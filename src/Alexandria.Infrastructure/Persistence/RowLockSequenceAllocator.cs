using Alexandria.Core.Storage;
using Microsoft.EntityFrameworkCore;

namespace Alexandria.Infrastructure.Persistence;

/// <summary>
/// The row-lock mechanism of <see cref="ISequenceAllocator"/> (T-1, T-2): each transaction runs on a
/// context of its own; its unstamped work is written first, then it takes the exclusion by updating
/// the one <c>SiteCounter</c> row, which locks it until commit on PostgreSQL and holds the write
/// lock on SQLite (whose write transactions begin immediate), reads the counter under that lock,
/// does its stamped work, stores the counter and commits. A rollback undoes the counter with
/// everything else, so a refused or failed write takes no sequence.
/// </summary>
internal sealed class RowLockSequenceAllocator(Func<SiteDbContext> contexts) : ISequenceAllocator
{
    public async Task<T> Run<T>(ISiteTransaction<T> transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        await using var context = contexts();
        await using var database = await context.Database.BeginTransactionAsync(cancellationToken);
        var data = new SiteDataAccess(context);

        await transaction.Prepare(data, cancellationToken);
        if (context.ChangeTracker.HasChanges())
        {
            await context.SaveChangesAsync(cancellationToken);
        }

        // The exclusion: a write to the counter row, held until the transaction ends.
        var locked = await context.Set<SiteCounter>()
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.NextSequence, c => c.NextSequence), cancellationToken);
        var counter = locked == 0 ? null : await data.Counter(cancellationToken);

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
}
