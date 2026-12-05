using System.Collections.Concurrent;
using System.Data.Common;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Infrastructure.Tests.OnPostgreSql;

// P0-19, part 3, item b and the review of it (finding 6): under the single committer the limits are
// put back as the part that lifted them commits, so that the parts after it in the same database
// transaction keep the writer's. It runs against a database of its own on the server
// ALEXANDRIA_TEST_POSTGRES names, and is skipped where no server is configured (the Windows runner).
public sealed class LiftedLimitsOnPostgreSqlTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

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
