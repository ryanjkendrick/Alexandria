using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using static Alexandria.Infrastructure.Tests.AllocatorKit;

namespace Alexandria.Infrastructure.Tests;

// P0-19, part 3, item b: a writer lifts the statement and idle limits only where its database holds no
// counter, the one state in which a seed load runs. Both run on the run's provider; the part that
// concerns the single committer on PostgreSQL is in OnPostgreSql.LiftedLimitsOnPostgreSqlTests.
public sealed class LiftedLimitsTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // On the run's provider: once the site is initialised, a transaction that asks is refused, by
    // throwing, and nothing it would have written is kept.
    [Fact]
    public async Task A_writer_refuses_to_lift_the_limits_where_the_database_holds_a_counter()
    {
        await using var database = await StoreDatabase.Open();
        await using var store = new EfSiteStore(database.Settings);
        await store.CreateSchema(Cancel);
        await store.Transactions.Run(new Initialise(), Cancel);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => store.Transactions.Run(new Lifting(), Cancel));

        Assert.Contains("holds no counter", refused.Message, StringComparison.Ordinal);
    }

    // On an empty database it is not refused.
    [Fact]
    public async Task A_writer_lifts_the_limits_where_the_database_holds_no_counter()
    {
        await using var database = await StoreDatabase.Open();
        await using var store = new EfSiteStore(database.Settings);
        await store.CreateSchema(Cancel);

        Assert.True(await store.Transactions.Run(new Lifting(), Cancel));
    }
}
