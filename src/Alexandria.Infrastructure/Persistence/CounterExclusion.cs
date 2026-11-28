using Alexandria.Core.Storage;
using Microsoft.EntityFrameworkCore;

namespace Alexandria.Infrastructure.Persistence;

/// <summary>
/// Taking the counter, which both mechanisms of <see cref="ISequenceAllocator"/> do the same way: a
/// write to the one <c>SiteCounter</c> row that changes nothing. On PostgreSQL it locks the row until
/// the transaction ends and waits for a holder, for as long as the writer connection's
/// <c>lock_timeout</c> allows; on SQLite it holds the write lock, which a write transaction already
/// has. A wait that the timeout ends is raised as a <see cref="CounterUnavailableException"/>, the one
/// error a caller can recognise as retryable, in place of the provider's own.
/// </summary>
internal static class CounterExclusion
{
    /// <summary>Takes the counter and reads it: null before the site has one.</summary>
    public static async Task<SiteCounter?> Take(SiteDbContext context, SiteDataAccess data, string provider, CancellationToken cancellationToken)
    {
        try
        {
            var locked = await context.Set<SiteCounter>()
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.NextSequence, c => c.NextSequence), cancellationToken);
            return locked == 0 ? null : await data.Counter(cancellationToken);
        }
        catch (Exception e) when (SiteDatabaseProviders.IsLockTimeout(provider, e))
        {
            throw Unavailable(e);
        }
    }

    /// <summary>The retryable error for a provider's lock timeout.</summary>
    public static CounterUnavailableException Unavailable(Exception timeout) =>
        new("The counter could not be taken within the lock timeout; the write kept nothing and took no sequence, and may be tried again.", timeout);

    /// <summary>The retryable error for a transaction the server rolled back to break a deadlock or because it could not serialise it.</summary>
    public static CounterUnavailableException RolledBack(Exception rollback) =>
        new("The database rolled the write's transaction back, to break a deadlock or because it could not serialise it; the write kept nothing and took no sequence, and may be tried again.", rollback);

    /// <summary>
    /// A site's first write that found no counter, met another writer's rows, and finds a counter now: the
    /// site was initialised meanwhile. Not retryable: the product's own answer, as SQLite gives it at once.
    /// </summary>
    public static InvalidOperationException MadeMeanwhile(Exception conflict) =>
        new("The site is already initialised: another writer made its counter while this write ran; the write kept nothing.", conflict);
}
