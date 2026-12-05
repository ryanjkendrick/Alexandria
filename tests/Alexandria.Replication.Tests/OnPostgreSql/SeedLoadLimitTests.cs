using System.Collections.Concurrent;
using System.Data.Common;
using Alexandria.Replication.Tests.Product;
using Alexandria.Simulation.Hosting;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Replication.Tests.OnPostgreSql;

// P0-19, part 3, item b: a seed load asks for its own limits through the writer's port, and gets no
// statement limit and no idle limit for the rest of its transaction, with the limit on a wait for a
// lock unchanged. Only the seed load asks: every other writer transaction runs with the writer's
// limits, among them those that run later on the connection the load used. That the lift ends with the
// transaction, and not with the session, is read on the load's own connection the moment it commits,
// before the pool's reset could put the connection's settings back (the review's finding 7).
public sealed class SeedLoadLimitTests
{
    private const string Lifted = "set_config('statement_timeout'";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // Two sites made as a world starts, B seeded from A, then writes and pulls at both. Every statement
    // of a writer transaction (a connection with a lock limit) is probed for the limits in force as it
    // is sent: the seed load's, once it has asked, have none but the lock limit; every other's, before
    // the load asked and in every other transaction, have the writer's.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task Only_the_seed_load_runs_without_a_statement_or_idle_limit_and_its_connection_hands_on_the_writers_limits()
    {
        var probe = new LimitsProbe();
        var (a, b, admin) = await DirectSite.CreatePair(databases: TestDatabases.PostgreSql, observer: probe);
        await using var siteA = a;
        await using var siteB = b;
        for (var round = 0; round < 3; round++)
        {
            (await b.Site.CreateProject(admin, $"b{round}", "At B", Cancel)).AssertCommitted();
            (await a.Site.CreateProject(admin, $"a{round}", "At A", Cancel)).AssertCommitted();
            await b.PullFrom(a);
            await a.PullFrom(b);
        }

        var writers = probe.Probes.Where(p => p.LockLimit == "5s").GroupBy(p => p.Transaction).ToList();
        var asked = Assert.Single(writers, t => t.Any(p => p.Text.Contains(Lifted, StringComparison.Ordinal)));
        var load = asked.ToList();
        var at = load.FindIndex(p => p.Text.Contains(Lifted, StringComparison.Ordinal));
        Assert.True(at > 0, "the load asks after its first statement, the counter's");
        Assert.All(load.Take(at + 1), p => Assert.Equal(("30s", "30s"), (p.StatementLimit, p.IdleLimit)));
        Assert.True(load.Count > at + 1, "statements of the load after it asked");
        Assert.All(load.Skip(at + 1), p => Assert.Equal(("0", "0", "5s"), (p.StatementLimit, p.IdleLimit, p.LockLimit)));

        var others = writers.Where(t => t.Key != asked.Key).SelectMany(t => t).ToList();
        Assert.True(others.Count > 20, $"only {others.Count} statements of other writer transactions were probed");
        Assert.All(others, p => Assert.Equal(("30s", "30s"), (p.StatementLimit, p.IdleLimit)));
        var loadsConnection = load[0].Backend;
        Assert.Contains(others, p => p.Backend == loadsConnection && p.Sequence > load[^1].Sequence);

        // On the same open connection, outside any transaction, as the load's commit returns.
        var afterCommit = Assert.Single(probe.AfterCommit, c => c.Transaction == asked.Key);
        Assert.Equal(("30s", "30s", "5s"), (afterCommit.StatementLimit, afterCommit.IdleLimit, afterCommit.LockLimit));
    }

    /// <summary>
    /// Reads the limits in force on the connection and transaction of every statement a store sends,
    /// as it is sent, by a statement of its own on the same connection that the store's interceptors
    /// do not see.
    /// </summary>
    private sealed class LimitsProbe : DbCommandInterceptor, IDbTransactionInterceptor
    {
        private readonly ConcurrentDictionary<DbConnection, string> _current = new();
        private long _sequence;

        public ConcurrentQueue<Probe> Probes { get; } = new();

        /// <summary>The limits read on a connection as a writer transaction's commit returns, by that transaction.</summary>
        public ConcurrentQueue<Probe> AfterCommit { get; } = new();

        public async Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (eventData.Context?.Database is not { } database
                || Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.GetDbConnection(database) is not { State: System.Data.ConnectionState.Open } connection
                || !_current.TryRemove(connection, out var committed))
            {
                return;
            }

            await using var probe = connection.CreateCommand();
            probe.CommandText = "SELECT current_setting('statement_timeout'), current_setting('idle_in_transaction_session_timeout'), "
                + "current_setting('lock_timeout'), pg_backend_pid()";
            await using var reader = await probe.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            AfterCommit.Enqueue(new Probe(
                Interlocked.Increment(ref _sequence), committed, "(after the commit)", reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3)));
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await Read(command, cancellationToken);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await Read(command, cancellationToken);
            return result;
        }

        public override async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            await Read(command, cancellationToken);
            return result;
        }

        private async Task Read(DbCommand command, CancellationToken cancellationToken)
        {
            if (command.Transaction is not { } transaction || command.Connection is not { } connection)
            {
                return;
            }

            await using var probe = connection.CreateCommand();
            probe.Transaction = transaction;
            probe.CommandText = "SELECT current_setting('statement_timeout'), current_setting('idle_in_transaction_session_timeout'), "
                + "current_setting('lock_timeout'), pg_backend_pid(), transaction_timestamp()::text";
            await using var reader = await probe.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            var named = $"{reader.GetInt32(3)} {reader.GetString(4)}";
            _current[connection] = named;
            Probes.Enqueue(new Probe(
                Interlocked.Increment(ref _sequence),
                named,
                command.CommandText,
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(3)));
        }
    }

    /// <summary>
    /// The limits in force as one statement was sent: its statement limit, idle limit and lock limit. The
    /// transaction is named by its connection's server process and its start time, since the client reuses
    /// its transaction objects.
    /// </summary>
    private sealed record Probe(long Sequence, string Transaction, string Text, string StatementLimit, string IdleLimit, string LockLimit, int Backend);
}
