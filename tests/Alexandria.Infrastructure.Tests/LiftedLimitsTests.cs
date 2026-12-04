using System.Collections.Concurrent;
using System.Data.Common;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Infrastructure.Tests.OnPostgreSql;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static Alexandria.Infrastructure.Tests.AllocatorKit;

namespace Alexandria.Infrastructure.Tests;

// P0-19, part 3, item b and the review of it (finding 6): a writer lifts the statement and idle limits
// only where its database holds no counter, the one state in which a seed load runs; and under the
// single committer the limits are put back as the part that lifted them commits, so that the parts
// after it in the same database transaction keep the writer's.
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

    // PostgreSQL, the single committer: a part that lifts the limits and commits. As its savepoint is
    // released, inside the database transaction the next part would run in, the limits in force are the
    // writer's again.
    [Fact(Skip = PostgreSqlOnly.Reason, SkipUnless = nameof(PostgreSqlOnly.Configured), SkipType = typeof(PostgreSqlOnly))]
    public async Task The_single_committer_puts_the_limits_back_as_a_part_that_lifted_them_commits()
    {
        await using var database = await StoreDatabase.OpenPostgreSql();
        var probe = new AtRelease();
        await using (var schema = new EfSiteStore(database.Settings))
        {
            await schema.CreateSchema(Cancel);
        }

        await using var store = new EfSiteStore(database.Settings with { Mechanism = SequenceMechanism.SingleCommitter, Interceptors = [.. database.Settings.Interceptors, probe] });

        Assert.True(await store.Transactions.Run(new Lifting(), Cancel));

        var released = Assert.Single(probe.Limits);
        Assert.Equal(("30s", "30s", "5s"), released);
    }

    /// <summary>A transaction that asks for the limits to be lifted, and commits nothing else.</summary>
    private sealed class Lifting : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            await writer.LiftStatementAndIdleLimits(cancellationToken);
            return TransactionEnd<bool>.Committed(true, null);
        }
    }

    /// <summary>Reads the limits in force on the connection as each savepoint is released, inside its transaction.</summary>
    private sealed class AtRelease : DbTransactionInterceptor
    {
        public ConcurrentQueue<(string Statement, string Idle, string Lock)> Limits { get; } = new();

        public override async Task ReleasedSavepointAsync(DbTransaction transaction, TransactionEventData eventData, CancellationToken cancellationToken = default)
        {
            await using var probe = transaction.Connection!.CreateCommand();
            probe.Transaction = transaction;
            probe.CommandText = "SELECT current_setting('statement_timeout'), current_setting('idle_in_transaction_session_timeout'), current_setting('lock_timeout')";
            await using var reader = await probe.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            Limits.Enqueue((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }
    }
}
