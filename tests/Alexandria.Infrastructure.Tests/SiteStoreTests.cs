using Alexandria.Core;
using Alexandria.Core.Clocks;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace Alexandria.Infrastructure.Tests;

// The EF Core model and the row-lock allocator on SQLite (P0-8). The specification tests reach
// them only through the simulation; these show what they cannot: every column round-trips exactly,
// a rolled-back transaction keeps nothing, and sequences and HLCs stay in commit order when
// transactions really contend for the counter.
public sealed class SiteStoreTests
{
    private static readonly SiteId Site = new(Guid.Parse("0a000000-0000-0000-0000-000000000001"));
    private static readonly IncarnationId Incarnation = new(Guid.Parse("0b000000-0000-0000-0000-000000000001"));
    private static readonly BootId Boot = new(Guid.Parse("0c000000-0000-0000-0000-000000000001"));
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Rows_written_in_a_transaction_read_back_exactly()
    {
        await using var database = await MemoryDatabase.Open();
        var store = database.Store;
        await store.CreateSchema(TestContext.Current.CancellationToken);
        await store.Transactions.Run(new Initialise(), TestContext.Current.CancellationToken);

        var project = new EntityId(Guid.Parse("01900000-0000-7000-8000-000000000001"));
        var hlc = await store.Transactions.Run(new CreateProject(project, Now(Start.AddTicks(12345))), TestContext.Current.CancellationToken);

        var (counter, changes, rows) = await store.Read(
            async r => (await r.Counter(default), await r.Changes(default), await r.ReplicatedRows(default)),
            TestContext.Current.CancellationToken);
        Assert.NotNull(hlc);
        Assert.Equal(new Sequence(2), counter!.NextSequence);
        Assert.Equal(hlc, counter.LastHlc);
        Assert.Equal(Boot, counter.LastHlcBoot);
        Assert.Equal(TimeSpan.FromTicks(77), counter.LastHlcBootClock);
        var change = Assert.Single(changes);
        Assert.Equal(new Coordinates(Site, Incarnation, new Sequence(1)), change.Coordinates);
        Assert.Equal(Start.AddTicks(12345), change.StoredAt);
        Assert.Equal(new RunningTime(TimeSpan.FromTicks(99)), change.StoredRunTime);
        var envelope = change.ToEnvelope();
        Assert.Equal(hlc, envelope.Hlc);
        Assert.Equal(new PurgeScope([new EntityRef(EntityKind.Project, project)]), envelope.PurgeScope);
        var row = Assert.IsType<ProjectRow>(Assert.Single(rows));
        Assert.Equal(ProjectRowOf(project, hlc!.Value), row);
    }

    [Fact]
    public async Task A_transaction_that_rolls_back_keeps_nothing_and_takes_no_sequence()
    {
        await using var database = await MemoryDatabase.Open();
        var store = database.Store;
        await store.CreateSchema(TestContext.Current.CancellationToken);
        await store.Transactions.Run(new Initialise(), TestContext.Current.CancellationToken);
        var before = await store.Read(r => r.Counter(default), TestContext.Current.CancellationToken);

        var project = new EntityId(Guid.Parse("01900000-0000-7000-8000-000000000002"));
        await store.Transactions.Run(new CreateProject(project, Now(Start), commit: false), TestContext.Current.CancellationToken);

        Assert.Equal(before, await store.Read(r => r.Counter(default), TestContext.Current.CancellationToken));
        Assert.Empty(await store.Read(r => r.Changes(default), TestContext.Current.CancellationToken));
        Assert.Empty(await store.Read(r => r.ReplicatedRows(default), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Transactions_that_contend_for_the_counter_take_gap_free_sequences_in_the_order_of_their_hlcs()
    {
        // A file, so that writers on several threads really wait for each other's lock.
        var path = Path.Combine(Path.GetTempPath(), "alexandria-allocator-" + Path.GetRandomFileName() + ".db");
        try
        {
            var connection = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 60 }.ToString();
            var store = new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, connection));
            await store.CreateSchema(TestContext.Current.CancellationToken);
            await store.Transactions.Run(new Initialise(), TestContext.Current.CancellationToken);

            // Every writer reads the same wall clock, so only the logical counter separates them.
            var writers = Enumerable.Range(0, 8).Select(w => Task.Run(async () =>
            {
                for (var i = 0; i < 20; i++)
                {
                    var id = new EntityId(new Guid(w + 1, (short)(i + 1), 0x7000, [0x80, 0, 0, 0, 0, 0, 0, 1]));
                    await store.Transactions.Run(new CreateProject(id, Now(Start)), TestContext.Current.CancellationToken);
                }
            }));
            await Task.WhenAll(writers);

            var changes = await store.Read(r => r.Changes(default), TestContext.Current.CancellationToken);
            Assert.Equal(160, changes.Count);
            for (var i = 0; i < changes.Count; i++)
            {
                Assert.Equal(i + 1, changes[i].Sequence.Value);
                if (i > 0)
                {
                    Assert.True(changes[i - 1].Hlc < changes[i].Hlc, $"sequence {i + 1} is stamped below sequence {i}");
                }
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    private static ClockNow Now(DateTimeOffset wall) => new(wall, new MonotonicReading(Boot, TimeSpan.FromTicks(77)));

    private static ProjectRow ProjectRowOf(EntityId id, Hlc hlc) => new()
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

    private sealed class Initialise : ISiteTransaction<bool>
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

    private sealed class CreateProject(EntityId id, ClockNow now, bool commit = true) : ISiteTransaction<Hlc?>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<TransactionEnd<Hlc?>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var stamp = Stamp.Decide(counter!, now, TimeSpan.FromSeconds(60), () => true, hasPeer: true).Stamp!;
            var coordinates = stamp.Take();
            var change = new ChangeEnvelope(
                new ChangeId(id.Value), coordinates, stamp.Hlc, stamp.WallClock, EntityKind.Project, id,
                new PurgeScope([new EntityRef(EntityKind.Project, id)]), OperationKind.Create, "{}",
                ValueSet<EntityRef>.Empty, null, ValueSet<ContentHash>.Empty, isStub: false);
            writer.AddChange(ChangeRow.From(change, now.WallClock, new RunningTime(TimeSpan.FromTicks(99))));
            writer.Add(ProjectRowOf(id, stamp.Hlc) with { Origin = coordinates });
            return Task.FromResult(commit
                ? TransactionEnd<Hlc?>.Committed(stamp.Hlc, stamp.Complete(RunningTime.Zero))
                : TransactionEnd<Hlc?>.RolledBack(null));
        }
    }

    /// <summary>An in-memory database kept alive by one open connection, as the simulation keeps its own.</summary>
    private sealed class MemoryDatabase : IAsyncDisposable
    {
        private readonly SqliteConnection _keepAlive;

        private MemoryDatabase(SqliteConnection keepAlive, EfSiteStore store)
        {
            _keepAlive = keepAlive;
            Store = store;
        }

        public EfSiteStore Store { get; }

        public static async Task<MemoryDatabase> Open()
        {
            var connection = new SqliteConnectionStringBuilder
            {
                DataSource = "store-test-" + Path.GetRandomFileName(),
                Mode = SqliteOpenMode.Memory,
                Cache = SqliteCacheMode.Shared,
                Pooling = false,
            }.ToString();
            var keepAlive = new SqliteConnection(connection);
            await keepAlive.OpenAsync();
            return new MemoryDatabase(keepAlive, new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, connection)));
        }

        public ValueTask DisposeAsync() => _keepAlive.DisposeAsync();
    }
}
