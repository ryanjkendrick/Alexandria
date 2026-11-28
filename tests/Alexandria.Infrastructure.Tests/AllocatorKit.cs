using System.Data.Common;
using Alexandria.Core;
using Alexandria.Core.Clocks;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Infrastructure.Tests;

// What the tests of the two mechanisms of ISequenceAllocator share: a database in a file, so that a
// reader on another connection sees only what is committed and writers on several threads really wait
// for each other; transactions that stamp a project the way the product stamps, and end as a test
// asks; and an observer of the database transactions, to count commits, hold one back or fail one.
internal static class AllocatorKit
{
    public static readonly SiteId Site = new(Guid.Parse("0a000000-0000-0000-0000-000000000001"));
    public static readonly IncarnationId Incarnation = new(Guid.Parse("0b000000-0000-0000-0000-000000000001"));
    public static readonly BootId Boot = new(Guid.Parse("0c000000-0000-0000-0000-000000000001"));
    public static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static IEnumerable<object[]> Mechanisms() =>
    [
        [SequenceMechanism.RowLock],
        [SequenceMechanism.SingleCommitter],
    ];

    public static EntityId Id(int number) => new(new Guid(number, 0, 0x7000, [0x80, 0, 0, 0, 0, 0, 0, 1]));

    public static ClockNow Now() => new(Start, new MonotonicReading(Boot, TimeSpan.FromTicks(77)));

    public static ProjectRow ProjectRowOf(EntityId id, Hlc hlc) => new()
    {
        Id = id,
        RequestedKey = "ops",
        Name = "Operations",
        Description = string.Empty,
        Visibility = ProjectVisibility.Private,
        IsArchived = false,
        FieldHlcs = new ValueMap<string, Hlc>([KeyValuePair.Create("Name", hlc)]),
        UpdatedHlc = hlc,
        Origin = new Coordinates(Site, Incarnation, new Sequence(1)) with { },
    };

    /// <summary>The sequences the log holds, in order, and the projects the database holds, by identifier.</summary>
    public static async Task<(IReadOnlyList<ChangeRow> Changes, IReadOnlyList<ProjectRow> Projects, SiteCounter? Counter)> Stored(ISiteStore store) =>
        await store.Read(
            async r => (await r.Changes(default), await r.All<ProjectRow>(default), await r.Counter(default)),
            TestContext.Current.CancellationToken);

    /// <summary>Asserts what T-1 and T-2 say of a log: its sequences are 1, 2, 3 and so on, and its HLCs rise with them.</summary>
    public static void AssertGapFreeAndRising(IReadOnlyList<ChangeRow> changes)
    {
        for (var i = 0; i < changes.Count; i++)
        {
            Assert.Equal(i + 1, changes[i].Sequence.Value);
            if (i > 0)
            {
                Assert.True(changes[i - 1].Hlc < changes[i].Hlc, $"sequence {i + 1} is stamped below sequence {i}");
            }
        }
    }

    public static async Task<T> Within<T>(Task<T> task) => await task.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

    public static async Task Within(Task task) => await task.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

    public static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>A site's database in a file, with a store on it, initialised.</summary>
    public sealed class Database : IAsyncDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), "alexandria-allocator-" + Path.GetRandomFileName() + ".db");

        private Database(SequenceMechanism mechanism, int batchLimit, IReadOnlyList<IInterceptor>? interceptors)
        {
            // SQLite hands its write lock to whoever polls first, with no queue, so on a busy machine a
            // writer can be passed over again and again. A long wait keeps the tests about contention and
            // not about the load of the machine they run on.
            var connection = new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false, DefaultTimeout = 300 }.ToString();
            Store = new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, connection)
            {
                Mechanism = mechanism,
                CommitterBatchLimit = batchLimit,
                Interceptors = interceptors ?? [],
            });
        }

        public EfSiteStore Store { get; }

        public static async Task<Database> Open(SequenceMechanism mechanism, int batchLimit = 32, IReadOnlyList<IInterceptor>? interceptors = null)
        {
            var database = new Database(mechanism, batchLimit, interceptors);
            await database.Store.CreateSchema(TestContext.Current.CancellationToken);
            await database.Store.Transactions.Run(new Initialise(), TestContext.Current.CancellationToken);
            return database;
        }

        public async ValueTask DisposeAsync()
        {
            await Store.DisposeAsync();
            SqliteConnection.ClearAllPools();
            File.Delete(_path);
        }
    }

    /// <summary>What a transaction stamped: the sequence and the HLC it took.</summary>
    public sealed record Stamped(long Sequence, Hlc Hlc);

    /// <summary>How a <see cref="ProjectWrite"/> ends.</summary>
    public enum Ending
    {
        Commit,
        RollBack,
        Throw,
        ThrowInPrepare,

        /// <summary>Commits, having added a row whose key is a stored one's, so that saving it fails.</summary>
        Duplicate,
    }

    /// <summary>The first write of a site: the counter, as the product's initialisation makes it.</summary>
    public sealed class Initialise : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken) =>
            Task.FromResult(TransactionEnd<bool>.Committed(true, new SiteCounter
            {
                Site = Site,
                Incarnation = Incarnation,
                NextSequence = new Sequence(1),
                RunTime = RunningTime.Zero,
            }));
    }

    /// <summary>
    /// Creates a project, stamped as the product stamps it (one change, one row), and ends as asked. A
    /// transaction that does not commit has written its rows first, so that a leak would show. It
    /// writes one unstamped row in <see cref="ISiteTransaction{T}.Prepare"/>, a project of the identifier
    /// one more than its own, and records what it saw and in what order.
    /// </summary>
    public sealed class ProjectWrite(int number) : ISiteTransaction<Stamped?>
    {
        public EntityId Id { get; } = AllocatorKit.Id(number);

        public EntityId PreparedId { get; } = AllocatorKit.Id(number + 100_000);

        public Ending Ends { get; init; } = Ending.Commit;

        /// <summary>For <see cref="Ending.Duplicate"/>: the number of the write whose project this one adds again.</summary>
        public int DuplicateOf { get; init; }

        /// <summary>Awaited at the start of the transaction's part under the exclusion, after <see cref="Started"/> is set.</summary>
        public Task? Gate { get; init; }

        /// <summary>Set when the transaction's part under the exclusion begins.</summary>
        public TaskCompletionSource Started { get; } = Signal();

        /// <summary>The counter's next sequence as the transaction was given it; null if it was given none.</summary>
        public long? SawNext { get; private set; }

        /// <summary>Whether the token the transaction was given was cancelled when it came to its writes, after its gate.</summary>
        public bool? TokenCancelledAfterGate { get; private set; }

        public List<string> Trace { get; } = [];

        public async Task Prepare(ISiteWriter writer, CancellationToken cancellationToken)
        {
            Trace.Add("prepare");
            writer.Add(ProjectRowOf(PreparedId, new Hlc(1, 0, Site, Incarnation)));
            await Task.Yield();
            if (Ends == Ending.ThrowInPrepare)
            {
                throw new InvalidOperationException("The preparation failed.");
            }
        }

        public async Task<TransactionEnd<Stamped?>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            Trace.Add("exclusion");
            SawNext = counter?.NextSequence.Value;
            Started.TrySetResult();
            if (Gate is not null)
            {
                await Gate;
            }

            TokenCancelledAfterGate = cancellationToken.IsCancellationRequested;
            Assert.NotNull(await writer.Find<ProjectRow>(PreparedId, cancellationToken));
            var stamp = Stamp.Decide(counter!, Now(), TimeSpan.FromSeconds(60), () => true, hasPeer: true).Stamp!;
            var coordinates = stamp.Take();
            var change = new ChangeEnvelope(
                new ChangeId(Id.Value), coordinates, stamp.Hlc, stamp.WallClock, EntityKind.Project, Id,
                new PurgeScope([new EntityRef(EntityKind.Project, Id)]), OperationKind.Create, "{}",
                ValueSet<EntityRef>.Empty, null, ValueSet<ContentHash>.Empty, isStub: false);
            writer.AddChange(ChangeRow.From(change, Start, new RunningTime(TimeSpan.FromTicks(99))));
            writer.Add(ProjectRowOf(Ends == Ending.Duplicate ? AllocatorKit.Id(DuplicateOf) : Id, stamp.Hlc) with { Origin = coordinates });
            return Ends switch
            {
                Ending.RollBack => TransactionEnd<Stamped?>.RolledBack(null),
                Ending.Throw => throw new InvalidOperationException("The write failed."),
                _ => TransactionEnd<Stamped?>.Committed(new Stamped(coordinates.Sequence.Value, stamp.Hlc), stamp.Complete(RunningTime.Zero)),
            };
        }
    }

    /// <summary>
    /// Observes the database transactions of a store: counts commits, can hold one back and can fail
    /// one. A commit is numbered from 1 for the first made after <see cref="Reset"/>.
    /// </summary>
    public sealed class CommitObserver : DbTransactionInterceptor
    {
        private int _committing;
        private int _committed;

        public int Committed => Volatile.Read(ref _committed);

        /// <summary>Runs as each commit begins, with its number; a delay holds the commit back, an exception fails it.</summary>
        public Func<int, Task>? OnCommitting { get; set; }

        public void Reset()
        {
            _committing = 0;
            _committed = 0;
            OnCommitting = null;
        }

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            var number = Interlocked.Increment(ref _committing);
            if (OnCommitting is { } hook)
            {
                await hook(number);
            }

            return result;
        }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _committed);
            return Task.CompletedTask;
        }
    }
}

/// <summary>
/// Removes a project row, so that the save records the removal of a replicated row, and ends as asked:
/// kept, or rolled back after the removal was made.
/// </summary>
internal sealed class ProjectRemoval(int number, bool keep = true) : ISiteTransaction<bool>
{
    public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
    {
        var row = await writer.Find<ProjectRow>(AllocatorKit.Id(number), cancellationToken);
        writer.Remove(row!, RemovalCause.Other, null);
        if (!keep)
        {
            // Saved before it is refused, so that a removal record has been written and numbered when the
            // transaction is undone: the next removal must take the number this one had.
            await writer.Flush(cancellationToken);
        }

        return keep ? TransactionEnd<bool>.Committed(true, null) : TransactionEnd<bool>.RolledBack(false);
    }
}

/// <summary>
/// A transaction that asks the store to run another, from inside its own preparation or its own part
/// under the exclusion, and records what that call did.
/// </summary>
internal sealed class NestingWrite(ISiteStore store, bool inPrepare) : ISiteTransaction<bool>
{
    public Exception? Thrown { get; private set; }

    public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => inPrepare ? Nest(cancellationToken) : Task.CompletedTask;

    public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
    {
        if (!inPrepare)
        {
            await Nest(cancellationToken);
        }

        return TransactionEnd<bool>.RolledBack(false);
    }

    private async Task Nest(CancellationToken cancellationToken)
    {
        try
        {
            await store.Transactions.Run(new AllocatorKit.ProjectWrite(900), cancellationToken);
        }
        catch (Exception e)
        {
            Thrown = e;
        }
    }
}

/// <summary>
/// Starts work from inside its own part under the exclusion that writes through the same store only
/// when told to, which is after the transaction has ended: not a nested call, since it waits for nothing.
/// </summary>
internal sealed class SpawningWrite(ISiteStore store, Task writeWhen) : ISiteTransaction<bool>
{
    public Task<AllocatorKit.Stamped?>? Background { get; private set; }

    public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
    {
        Background = Task.Run(async () =>
        {
            await writeWhen;
            return await store.Transactions.Run(new AllocatorKit.ProjectWrite(901), CancellationToken.None);
        });
        return Task.FromResult(TransactionEnd<bool>.RolledBack(false));
    }
}

/// <summary>
/// Records, in order, the statement that takes the counter and the creation of each savepoint, to
/// show on a database that does not hold the counter whatever happens that the committer takes it
/// before the first savepoint: on SQLite every other test would pass either way.
/// </summary>
internal sealed class CommandOrder
{
    private readonly List<string> _events = [];

    public IReadOnlyList<string> Events
    {
        get
        {
            lock (_events)
            {
                return [.. _events];
            }
        }
    }

    public void Clear()
    {
        lock (_events)
        {
            _events.Clear();
        }
    }

    public IReadOnlyList<IInterceptor> Interceptors => [new CommandSide(this), new TransactionSide(this)];

    private void Add(string name)
    {
        lock (_events)
        {
            _events.Add(name);
        }
    }

    private sealed class CommandSide(CommandOrder order) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase) && command.CommandText.Contains("\"SiteCounter\"", StringComparison.Ordinal))
            {
                order.Add("counter");
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class TransactionSide(CommandOrder order) : DbTransactionInterceptor
    {
        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            order.Add("commit");
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult> CreatingSavepointAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            order.Add("savepoint");
            return ValueTask.FromResult(result);
        }
    }
}

/// <summary>
/// Breaks the connection, as Npgsql does when a server does not answer a cancel request in time, if a
/// command is run with a token that has been cancelled.
/// </summary>
internal sealed class ConnectionBreaker : DbCommandInterceptor
{
    private int _sawCancelled;

    public bool SawCancelledToken => Volatile.Read(ref _sawCancelled) != 0;

    private void Check(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            Interlocked.Exchange(ref _sawCancelled, 1);
            throw new IOException("The connection broke when a statement was cancelled.");
        }
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Check(cancellationToken);
        return ValueTask.FromResult(result);
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Check(cancellationToken);
        return ValueTask.FromResult(result);
    }
}

/// <summary>Fails a rollback to a savepoint, the nth made after it is armed: the connection is lost as the batch undoes a transaction.</summary>
internal sealed class SavepointRollbackFailure(int nth) : DbTransactionInterceptor
{
    private int _rollbacks;

    public override ValueTask<InterceptionResult> RollingBackToSavepointAsync(
        DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
        Interlocked.Increment(ref _rollbacks) == nth
            ? throw new IOException("The connection was lost while the batch was undone.")
            : ValueTask.FromResult(result);
}

/// <summary>Fails the statement that takes the counter, once when armed: what a lock timeout is to the committer.</summary>
internal sealed class CounterStatementFailure : DbCommandInterceptor
{
    public bool Armed { get; set; }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (Armed && command.CommandText.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase) && command.CommandText.Contains("\"SiteCounter\"", StringComparison.Ordinal))
        {
            Armed = false;
            throw new IOException("The counter could not be taken.");
        }

        return ValueTask.FromResult(result);
    }
}
