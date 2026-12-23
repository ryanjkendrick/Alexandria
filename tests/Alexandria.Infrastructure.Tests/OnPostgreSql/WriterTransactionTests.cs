using System.Collections.Concurrent;
using System.Data.Common;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Logging;
using Alexandria.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using static Alexandria.Infrastructure.Tests.AllocatorKit;

namespace Alexandria.Infrastructure.Tests.OnPostgreSql;

// What the reviews of P0-8 to P0-12 asked to have settled on PostgreSQL itself (P0-19, part 1, item
// 5): how a writer's transaction is isolated and excluded, what a consistent read sees, and how the
// record of removals is numbered when writers contend. Each runs against a database of its own on the
// server ALEXANDRIA_TEST_POSTGRES names, whatever provider the run uses, and is skipped where no
// server is configured (the Windows runner), with a reason that begins "PostgreSQL:".
public sealed class WriterTransactionTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // The database's own default is made serializable, so that a writer that left its isolation to the
    // default would be serializable here: what the writer gets is what it asked for.
    [Fact(Skip = PostgreSqlOnly.Reason, SkipUnless = nameof(PostgreSqlOnly.Configured), SkipType = typeof(PostgreSqlOnly))]
    public async Task A_writer_states_read_committed_and_a_consistent_read_repeatable_read_whatever_the_database_default()
    {
        await using var database = await StoreDatabase.OpenPostgreSql();
        await PostgreSqlOnly.Execute(database, $"ALTER DATABASE \"{PostgreSqlOnly.NameOf(database)}\" SET default_transaction_isolation = 'serializable'");
        var probe = new IsolationProbe();
        foreach (var mechanism in new[] { SequenceMechanism.RowLock, SequenceMechanism.SingleCommitter })
        {
            await using var store = new EfSiteStore(database.Settings with { Mechanism = mechanism, Interceptors = [.. database.Settings.Interceptors, probe] });
            if (mechanism == SequenceMechanism.RowLock)
            {
                await store.CreateSchema(Cancel);
                await store.Transactions.Run(new Initialise(), Cancel);
            }

            await store.Transactions.Run(new ProjectWrite(mechanism == SequenceMechanism.RowLock ? 1 : 2), Cancel);
            await store.ReadConsistent(r => r.Counter(default), Cancel);
            await store.Read(r => r.Counter(default), Cancel);
        }

        // Without a stated level the server's default would show here as serializable.
        Assert.Equal(["serializable"], probe.OutsideTransactions.Distinct());
        Assert.NotEmpty(probe.AtTheCounter);
        Assert.All(probe.AtTheCounter, level => Assert.Equal("read committed", level));
        Assert.Equal(["repeatable read"], probe.InConsistentReads.Distinct());
    }

    [Fact(Skip = PostgreSqlOnly.Reason, SkipUnless = nameof(PostgreSqlOnly.Configured), SkipType = typeof(PostgreSqlOnly))]
    public async Task A_second_writer_waits_at_the_counter_until_the_first_commits_and_then_reads_what_it_committed()
    {
        await using var database = await StoreDatabase.OpenPostgreSql();
        await using var store = new EfSiteStore(database.Settings);
        await store.CreateSchema(Cancel);
        await store.Transactions.Run(new Initialise(), Cancel);
        var release = Signal();
        var first = new ProjectWrite(1) { Gate = release.Task };
        var second = new ReadAtTheCounter(first.Id);

        var firstRun = Task.Run(() => store.Transactions.Run(first, Cancel), Cancel);
        await Within(first.Started.Task);
        var secondRun = Task.Run(() => store.Transactions.Run(second, Cancel), Cancel);

        // The second's statement on the counter waits for the first's row lock, and it does nothing more.
        await PostgreSqlOnly.UntilSessionWaitsForALock(database);
        Assert.False(second.Granted.Task.IsCompleted, "the second writer went past the counter while the first held it");
        release.TrySetResult();

        var stamped = await Within(firstRun);
        var seen = await Within(secondRun);
        Assert.Equal(1, stamped!.Sequence);
        Assert.True(seen, "the second writer, granted the counter, did not see the project the first committed");
    }

    // Both writers find the counter row absent and both insert it; the key of the counter is the site,
    // so the second insert waits for the first's commit and fails, and one row is all there is.
    [Fact(Skip = PostgreSqlOnly.Reason, SkipUnless = nameof(PostgreSqlOnly.Configured), SkipType = typeof(PostgreSqlOnly))]
    public async Task The_counter_row_of_a_new_site_cannot_be_raced_into_two()
    {
        await using var database = await StoreDatabase.OpenPostgreSql();
        await using var store = new EfSiteStore(database.Settings);
        await store.CreateSchema(Cancel);
        var bothAtTheCounter = new Barrier(2);
        var runs = Enumerable.Range(0, 2)
            .Select(_ => Task.Run(() => store.Transactions.Run(new MeetingInitialise(bothAtTheCounter), Cancel), Cancel))
            .ToList();

        var outcomes = await Task.WhenAll(runs.Select(async r =>
        {
            try
            {
                return (Committed: await Within(r), Error: (Exception?)null);
            }
            catch (Exception e) when (e is not TimeoutException)
            {
                return (Committed: false, Error: e);
            }
        }));

        Assert.Single(outcomes, o => o.Committed);
        var refused = Assert.Single(outcomes, o => o.Error is not null).Error!;
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(refused.GetBaseException()).SqlState);
        Assert.Equal(1L, await PostgreSqlOnly.Scalar(database, "SELECT count(*) FROM \"SiteCounter\""));
    }

    // Writers stamp projects on four threads while consistent reads are taken: each read sees a log
    // with no gap (no sequence without its predecessor), the counter that follows it, and the projects
    // of exactly the changes it sees. A plain read, one statement at a time, is not required to.
    [Fact(Skip = PostgreSqlOnly.Reason, SkipUnless = nameof(PostgreSqlOnly.Configured), SkipType = typeof(PostgreSqlOnly))]
    public async Task A_consistent_read_taken_during_writes_is_one_snapshot()
    {
        await using var database = await StoreDatabase.OpenPostgreSql();
        await using var store = new EfSiteStore(database.Settings);
        await store.CreateSchema(Cancel);
        await store.Transactions.Run(new Initialise(), Cancel);
        using var stop = new CancellationTokenSource();
        var writers = Enumerable.Range(0, 4).Select(w => Task.Run(async () =>
        {
            for (var i = 0; i < 40 && !stop.IsCancellationRequested; i++)
            {
                await store.Transactions.Run(new ProjectWrite((w * 1_000) + i + 1), Cancel);
            }
        }, Cancel)).ToList();

        var reads = 0;
        try
        {
            while (writers.Any(w => !w.IsCompleted))
            {
                var (changes, counter, projects) = await store.ReadConsistent(
                    async r => (await r.Changes(default), await r.Counter(default), await r.All<ProjectRow>(default)),
                    Cancel);
                AssertGapFreeAndRising(changes);
                Assert.Equal(changes.Count + 1, counter!.NextSequence.Value);
                Assert.Equal(changes.Count * 2, projects.Count); // each write stores a project before the counter and one under it
                reads++;
            }
        }
        finally
        {
            // No writer is left running against a database that is about to be emptied and handed on.
            await stop.CancelAsync();
            await Within(Task.WhenAll(writers));
        }

        Assert.True(reads > 1, $"only {reads} consistent read was taken while the writers ran");
    }

    // Two writers remove rows at once: each numbers its records after the highest committed, in a
    // statement issued after it is granted the counter, so the record has no gap and no number twice.
    [Fact(Skip = PostgreSqlOnly.Reason, SkipUnless = nameof(PostgreSqlOnly.Configured), SkipType = typeof(PostgreSqlOnly))]
    public async Task Writers_that_remove_at_once_number_the_record_of_removals_without_a_gap()
    {
        await using var database = await StoreDatabase.OpenPostgreSql();
        await using var store = new EfSiteStore(database.Settings);
        await store.CreateSchema(Cancel);
        await store.Transactions.Run(new Initialise(), Cancel);
        const int Writers = 4;
        const int Each = 10;
        for (var n = 1; n <= Writers * Each * 2; n++)
        {
            await store.Transactions.Run(new ProjectWrite(n), Cancel);
        }

        var removers = Enumerable.Range(0, Writers).Select(w => Task.Run(async () =>
        {
            for (var i = 0; i < Each; i++)
            {
                var first = (((w * Each) + i) * 2) + 1;
                await store.Transactions.Run(new RemoveProjects([Id(first), Id(first + 1)]), Cancel);
            }
        }, Cancel));
        await Within(Task.WhenAll(removers));

        var removals = await store.Read(r => r.Removals(default), Cancel);
        Assert.Equal(Enumerable.Range(1, Writers * Each * 2).Select(n => (long)n), removals.Select(r => r.Number));
        Assert.Equal(Writers * Each * 2, (await store.Read(r => r.All<ProjectRow>(default), Cancel)).Count);
    }

    // Times are stored as UTC ticks in a 64-bit integer, not in a time type of the server, which keeps
    // microseconds only: what a rule compares at a tick is what it reads back.
    [Fact(Skip = PostgreSqlOnly.Reason, SkipUnless = nameof(PostgreSqlOnly.Configured), SkipType = typeof(PostgreSqlOnly))]
    public async Task Times_keep_every_tick()
    {
        await using var database = await StoreDatabase.OpenPostgreSql();
        await using var store = new EfSiteStore(database.Settings);
        await store.CreateSchema(Cancel);
        await store.Transactions.Run(new Initialise(), Cancel);

        await store.Transactions.Run(new ProjectWrite(1), Cancel);

        var change = Assert.Single(await store.Read(r => r.Changes(default), Cancel));
        Assert.Equal(Start, change.StoredAt);
        Assert.Equal(TimeSpan.FromTicks(99), change.StoredRunTime.Elapsed);
        var odd = Start.AddTicks(1_234_567);
        await store.Transactions.Run(new Touch(Id(1), odd), Cancel);
        var touched = Assert.Single(await store.Read(r => r.Changes(default), Cancel));
        Assert.Equal(odd, touched.StoredAt);
        Assert.Equal(odd.UtcTicks % 10, touched.StoredAt.UtcTicks % 10);
        Assert.Equal(
            "bigint",
            await PostgreSqlOnly.Scalar(database, "SELECT data_type FROM information_schema.columns WHERE table_name = 'Change' AND column_name = 'StoredAt'"));
    }

    // P0-19, part 2, item 7: a deadlock made from a second connection. It holds the change log's table,
    // the writer takes the counter and waits for the table to store its change, and the second connection
    // then asks for the counter: each waits for the other. The second connection waits ten seconds before
    // it looks for a deadlock, the writer one, so the server ends the writer's transaction. The caller gets
    // the retryable error and nothing else; the write kept nothing, took no sequence, and was not tried
    // again (the store saw one writer's transaction begin).
    [Fact(Skip = PostgreSqlOnly.Reason, SkipUnless = nameof(PostgreSqlOnly.Configured), SkipType = typeof(PostgreSqlOnly))]
    public async Task A_writer_the_server_ends_to_break_a_deadlock_gets_the_retryable_error_and_keeps_nothing()
    {
        await using var database = await StoreDatabase.OpenPostgreSql();
        var begun = new BegunCounter();
        using var logged = new CapturedLog();
        await using var store = new EfSiteStore(database.Settings with
        {
            Interceptors = [.. database.Settings.Interceptors, begun],
            Log = new LoggerProductLog(logged.Factory),
        });
        await store.CreateSchema(Cancel);
        await store.Transactions.Run(new Initialise(), Cancel);
        await using var other = new NpgsqlConnection(database.Settings.ConnectionString);
        await other.OpenAsync(Cancel);
        await using var holding = await other.BeginTransactionAsync(Cancel);
        await Run(other, holding, "SET LOCAL deadlock_timeout = '10s'; LOCK TABLE \"Change\" IN EXCLUSIVE MODE");
        begun.Reset();

        var write = Task.Run(() => store.Transactions.Run(new ProjectWrite(1), Cancel), Cancel);
        await PostgreSqlOnly.UntilSessionWaitsForALock(database);
        var otherTakesTheCounter = Run(other, holding, "UPDATE \"SiteCounter\" SET \"NextSequence\" = \"NextSequence\"");

        var error = await Assert.ThrowsAsync<CounterUnavailableException>(() => Within(write));
        await Within(otherTakesTheCounter);
        await holding.RollbackAsync(Cancel);

        var server = Assert.IsType<PostgresException>(error.GetBaseException());
        Assert.Equal(PostgresErrorCodes.DeadlockDetected, server.SqlState);
        Assert.Equal(1, begun.Count);

        // One event, with the reason and the types of the failure, and nothing the server said of it.
        var (id, message, exception) = Assert.Single(logged.Entries);
        Assert.Equal(InfrastructureEvents.WriterRolledBack.Id, id);
        Assert.Contains("(Deadlock; ", message, StringComparison.Ordinal);
        Assert.Contains(typeof(PostgresException).FullName!, message, StringComparison.Ordinal);
        Assert.Null(exception);
        Assert.DoesNotContain(server.MessageText, message, StringComparison.Ordinal);
        Assert.NotNull(server.Detail);
        Assert.DoesNotContain(server.Detail, message, StringComparison.Ordinal);
        var (changes, projects, counter) = await Stored(store);
        Assert.Empty(changes);
        Assert.Empty(projects);
        Assert.Equal(1, counter!.NextSequence.Value);
    }

    // A serialisation failure reported on a writer's transaction (made here by a trigger of the second
    // connection's, since at read committed the server raises none of its own on a writer's statements)
    // reaches the caller as the retryable error too.
    [Fact(Skip = PostgreSqlOnly.Reason, SkipUnless = nameof(PostgreSqlOnly.Configured), SkipType = typeof(PostgreSqlOnly))]
    public async Task A_writer_whose_transaction_cannot_be_serialised_gets_the_retryable_error_and_keeps_nothing()
    {
        await using var database = await StoreDatabase.OpenPostgreSql();
        await using var store = new EfSiteStore(database.Settings);
        await store.CreateSchema(Cancel);
        await store.Transactions.Run(new Initialise(), Cancel);
        await PostgreSqlOnly.Execute(
            database,
            """
            CREATE FUNCTION refuse_to_serialise() RETURNS trigger LANGUAGE plpgsql AS
            $$ BEGIN RAISE EXCEPTION 'could not serialize access' USING ERRCODE = '40001'; END $$;
            CREATE TRIGGER refuse_to_serialise BEFORE INSERT ON "Change" FOR EACH ROW EXECUTE FUNCTION refuse_to_serialise();
            """);

        var error = await Assert.ThrowsAsync<CounterUnavailableException>(() => Within(store.Transactions.Run(new ProjectWrite(1), Cancel)));

        Assert.Equal(PostgresErrorCodes.SerializationFailure, Assert.IsType<PostgresException>(error.GetBaseException()).SqlState);
        var (changes, projects, counter) = await Stored(store);
        Assert.Empty(changes);
        Assert.Empty(projects);
        Assert.Equal(1, counter!.NextSequence.Value);
    }

    private static async Task Run(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(Cancel);
    }

    /// <summary>Keeps what the product's log is given.</summary>
    private sealed class CapturedLog : ILoggerProvider, ILogger
    {
        public CapturedLog() => Factory = LoggerFactory.Create(builder => builder.AddProvider(this));

        public ILoggerFactory Factory { get; }

        public ConcurrentQueue<(int Id, string Message, Exception? Exception)> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => categoryName == LoggerProductLog.Category ? this : NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Enqueue((eventId.Id, formatter(state, exception), exception));

        public void Dispose()
        {
        }
    }

    /// <summary>Counts the database transactions a store begins.</summary>
    private sealed class BegunCounter : DbTransactionInterceptor
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Reset() => Volatile.Write(ref _count, 0);

        public override ValueTask<DbTransaction> TransactionStartedAsync(
            DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>Reads whether a project is stored, once granted the counter, and commits nothing.</summary>
    private sealed class ReadAtTheCounter(EntityId project) : ISiteTransaction<bool>
    {
        public TaskCompletionSource Granted { get; } = Signal();

        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            Granted.TrySetResult();
            var found = await writer.Find<ProjectRow>(project, cancellationToken) is not null;
            return TransactionEnd<bool>.RolledBack(found);
        }
    }

    /// <summary>The first write of a site, which waits under the exclusion until the other has reached it too.</summary>
    private sealed class MeetingInitialise(Barrier meeting) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            Assert.Null(counter);
            Assert.True(meeting.SignalAndWait(TimeSpan.FromSeconds(30), cancellationToken), "the other writer never reached the counter");
            return Task.FromResult(TransactionEnd<bool>.Committed(true, new SiteCounter
            {
                Site = Site,
                Incarnation = Incarnation,
                NextSequence = new Sequence(1),
                RunTime = RunningTime.Zero,
            }));
        }
    }

    /// <summary>Removes projects, under the exclusion.</summary>
    private sealed class RemoveProjects(IReadOnlyList<EntityId> projects) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            foreach (var id in projects)
            {
                writer.Remove((await writer.Find<ProjectRow>(id, cancellationToken))!, RemovalCause.Other, null);
            }

            return TransactionEnd<bool>.Committed(true, null);
        }
    }

    /// <summary>Rewrites the one change of a project with another storage time.</summary>
    private sealed class Touch(EntityId project, DateTimeOffset storedAt) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var change = (await writer.ChangeById(new ChangeId(project.Value), cancellationToken))!;
            writer.ReplaceChange(change with { StoredAt = storedAt });
            return TransactionEnd<bool>.Committed(true, null);
        }
    }

    /// <summary>
    /// The isolation level of each transaction the store begins, read from the server inside it: for a
    /// writer, right after its statement on the counter; for a consistent read, at its first statement.
    /// </summary>
    private sealed class IsolationProbe : DbCommandInterceptor
    {
        private readonly Lock _gate = new();

        public List<string> AtTheCounter { get; } = [];

        public List<string> InConsistentReads { get; } = [];

        public List<string> OutsideTransactions { get; } = [];

        public override async ValueTask<int> NonQueryExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("UPDATE \"SiteCounter\"", StringComparison.Ordinal))
            {
                Add(AtTheCounter, (await Read(command, cancellationToken)).Isolation);
            }

            return result;
        }

        // A read of the counter outside any transaction is a plain read; inside one, on a connection without
        // the writer's lock timeout, it is a consistent read (a writer's own read of the counter has it).
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM \"SiteCounter\"", StringComparison.Ordinal))
            {
                var (isolation, lockTimeout) = await Read(command, cancellationToken);
                if (command.Transaction is null)
                {
                    Add(OutsideTransactions, isolation);
                }
                else if (lockTimeout == "0")
                {
                    Add(InConsistentReads, isolation);
                }
            }

            return result;
        }

        private void Add(List<string> list, string level)
        {
            lock (_gate)
            {
                list.Add(level);
            }
        }

        private static async Task<(string Isolation, string LockTimeout)> Read(DbCommand command, CancellationToken cancellationToken)
        {
            await using var probe = command.Connection!.CreateCommand();
            probe.Transaction = command.Transaction;
            probe.CommandText = "SELECT current_setting('transaction_isolation'), current_setting('lock_timeout')";
            await using var reader = await probe.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            return (reader.GetString(0), reader.GetString(1));
        }
    }
}
