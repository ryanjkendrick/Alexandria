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
            // SQLite hands its write lock to whoever polls first, with no queue, so on a busy machine a
            // writer can be passed over again and again. Few writers, few rounds and a long wait keep the
            // test about contention and not about the load of the machine it runs on.
            var connection = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 300 }.ToString();
            var store = new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, connection));
            await store.CreateSchema(TestContext.Current.CancellationToken);
            await store.Transactions.Run(new Initialise(), TestContext.Current.CancellationToken);

            // Every writer reads the same wall clock, so only the logical counter separates them.
            var writers = Enumerable.Range(0, 4).Select(w => Task.Run(async () =>
            {
                for (var i = 0; i < 10; i++)
                {
                    var id = new EntityId(new Guid(w + 1, (short)(i + 1), 0x7000, [0x80, 0, 0, 0, 0, 0, 0, 1]));
                    await store.Transactions.Run(new CreateProject(id, Now(Start)), TestContext.Current.CancellationToken);
                }
            }));
            await Task.WhenAll(writers);

            var changes = await store.Read(r => r.Changes(default), TestContext.Current.CancellationToken);
            Assert.Equal(40, changes.Count);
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

    [Fact]
    public async Task Every_removal_of_a_replicated_row_is_recorded_with_its_cause_where_rows_are_stored_and_none_is_recorded_until_one_is_removed()
    {
        await using var database = await MemoryDatabase.Open();
        var store = database.Store;
        await store.CreateSchema(TestContext.Current.CancellationToken);
        await store.Transactions.Run(new Initialise(), TestContext.Current.CancellationToken);
        var first = new EntityId(Guid.Parse("01900000-0000-7000-8000-000000000011"));
        var second = new EntityId(Guid.Parse("01900000-0000-7000-8000-000000000012"));
        await store.Transactions.Run(new CreateProject(first, Now(Start)), TestContext.Current.CancellationToken);
        await store.Transactions.Run(new CreateProject(second, Now(Start.AddSeconds(1))), TestContext.Current.CancellationToken);
        Assert.Empty(await store.Read(r => r.Removals(default), TestContext.Current.CancellationToken));

        var purged = new EntityRef(EntityKind.Project, first);
        await store.Transactions.Run(new RemoveProjects([(first, RemovalCause.Purge, purged), (second, RemovalCause.Other, null)]), TestContext.Current.CancellationToken);

        var removals = await store.Read(r => r.Removals(default), TestContext.Current.CancellationToken);
        Assert.Equal(
            [
                new RowRemovalRow { Number = 1, Table = "Project", Row = purged, Cause = RemovalCause.Purge, PurgedEntity = purged },
                new RowRemovalRow { Number = 2, Table = "Project", Row = new EntityRef(EntityKind.Project, second), Cause = RemovalCause.Other },
            ],
            removals);
        Assert.Empty(await store.Read(r => r.All<ProjectRow>(default), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_stream_is_read_in_a_range_in_sequence_order_and_never_past_the_range_or_the_limit()
    {
        await using var database = await MemoryDatabase.Open();
        var store = database.Store;
        await store.CreateSchema(TestContext.Current.CancellationToken);
        await store.Transactions.Run(new Initialise(), TestContext.Current.CancellationToken);
        for (var i = 1; i <= 6; i++)
        {
            var id = new EntityId(new Guid(0x01900000, 0, 0x7000, [0x80, 0, 0, 0, 0, 0, 0, (byte)i]));
            await store.Transactions.Run(new CreateProject(id, Now(Start.AddSeconds(i))), TestContext.Current.CancellationToken);
        }

        var stream = new OriginStream(Site, Incarnation);
        var range = await store.Read(r => r.ChangesOfStream(stream, new Sequence(1), new Sequence(5), 3, default), TestContext.Current.CancellationToken);
        Assert.Equal([2L, 3L, 4L], range.Select(c => c.Sequence.Value));
        var rest = await store.Read(r => r.ChangesOfStream(stream, new Sequence(4), new Sequence(5), 100, default), TestContext.Current.CancellationToken);
        Assert.Equal([5L], rest.Select(c => c.Sequence.Value));
        var other = await store.Read(
            r => r.ChangesOfStream(new OriginStream(Site, new IncarnationId(Guid.Parse("0b000000-0000-0000-0000-000000000099"))), Sequence.Zero, new Sequence(100), 100, default),
            TestContext.Current.CancellationToken);
        Assert.Empty(other);
    }

    [Fact]
    public void The_model_declares_a_role_for_every_column_of_every_replicated_table_and_marks_the_site_local_tables()
    {
        var tables = SiteModel.Describe();

        var replicated = tables.Where(t => t.IsReplicated).ToList();
        Assert.Contains(replicated, t => t.Name == "Page");
        Assert.All(replicated, t => Assert.NotNull(t.Identity));
        var undeclared = replicated.SelectMany(t => t.Columns.Where(c => c.Role is null).Select(c => $"{t.Name}.{c.Name}")).ToList();
        Assert.Empty(undeclared);
        Assert.All(replicated.SelectMany(t => t.Columns), c => Assert.NotEqual(ColumnRole.Count, c.Role));
        Assert.All(
            tables.Where(t => t.Name is "Change" or "SiteCounter" or "ReplicationCursor" or "ReplicationPeer" or "BufferedChange" or "RowRemoval"),
            t => Assert.False(t.IsReplicated, $"{t.Name} is not replicated."));
        var membership = Assert.Single(tables, t => t.Name == "ProjectMembership");
        var relation = Assert.IsType<RelationModel>(membership.Relation);
        Assert.Equal(["ProjectId", "PrincipalId"], relation.DerivedFrom);
        Assert.Equal(("Role", "None"), (relation.RemovalColumn, relation.RemovedValue));
        Assert.Equal(RowIdentity.Derived, membership.Identity);
    }

    // Replace on a row the transaction's unsaved work already tracks keeps that work: the insert of
    // a row added and replaced before the save, and projected values stored on it before the save.
    [Fact]
    public async Task A_row_added_and_replaced_before_the_transaction_saves_is_inserted_with_the_replacing_values()
    {
        await using var database = await MemoryDatabase.Open();
        var store = database.Store;
        await store.CreateSchema(TestContext.Current.CancellationToken);
        var project = new EntityId(Guid.Parse("01900000-0000-7000-8000-000000000011"));
        var hlc = Hlc(1);

        await store.Transactions.Run(
            new Work(writer =>
            {
                writer.Add(ProjectRowOf(project, hlc));
                writer.Replace(ProjectRowOf(project, hlc) with { Name = "Replaced" });
                return Task.CompletedTask;
            }),
            TestContext.Current.CancellationToken);

        var row = Assert.IsType<ProjectRow>(Assert.Single(await store.Read(r => r.ReplicatedRows(default), TestContext.Current.CancellationToken)));
        Assert.Equal("Replaced", row.Name);
    }

    [Fact]
    public async Task Projected_values_stored_before_a_replace_in_the_same_unsaved_work_are_kept_and_a_replace_never_writes_them()
    {
        await using var database = await MemoryDatabase.Open();
        var store = database.Store;
        await store.CreateSchema(TestContext.Current.CancellationToken);
        var project = new EntityId(Guid.Parse("01900000-0000-7000-8000-000000000012"));
        var hlc = Hlc(1);
        await store.Transactions.Run(new Work(writer => { writer.Add(ProjectRowOf(project, hlc)); return Task.CompletedTask; }), TestContext.Current.CancellationToken);

        await store.Transactions.Run(
            new Work(async writer =>
            {
                await writer.Store(project, new ProjectProjected("ops", IsDeleted: true, HasUnseenContent: true), default);
                writer.Replace(ProjectRowOf(project, hlc) with { Name = "Replaced" });
            }),
            TestContext.Current.CancellationToken);
        await store.Transactions.Run(
            new Work(writer => { writer.Replace(ProjectRowOf(project, hlc) with { Name = "Again" }); return Task.CompletedTask; }),
            TestContext.Current.CancellationToken);

        var (rows, projected) = await store.Read(
            async r => (await r.ReplicatedRows(default), await r.ProjectsProjected(null, default)),
            TestContext.Current.CancellationToken);
        Assert.Equal("Again", Assert.IsType<ProjectRow>(Assert.Single(rows)).Name);
        Assert.Equal(new ProjectProjected("ops", true, true), projected[project]);
    }

    [Fact]
    public async Task A_row_removed_in_the_unsaved_work_cannot_be_replaced()
    {
        await using var database = await MemoryDatabase.Open();
        var store = database.Store;
        await store.CreateSchema(TestContext.Current.CancellationToken);
        var project = new EntityId(Guid.Parse("01900000-0000-7000-8000-000000000013"));
        var hlc = Hlc(1);
        await store.Transactions.Run(new Work(writer => { writer.Add(ProjectRowOf(project, hlc)); return Task.CompletedTask; }), TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.Transactions.Run(
            new Work(async writer =>
            {
                writer.Remove((await writer.Find<ProjectRow>(project, default))!, RemovalCause.Purge, null);
                writer.Replace(ProjectRowOf(project, hlc) with { Name = "Replaced" });
            }),
            TestContext.Current.CancellationToken));
        Assert.Single(await store.Read(r => r.ReplicatedRows(default), TestContext.Current.CancellationToken));
    }

    // Remove, like Replace, works through what the unsaved work tracks and loses nothing of it (the
    // review of P0-12, for P0-13): a row added and removed before the save is not inserted, and no
    // removal of a stored row is recorded; a row removed twice keeps the cause first declared; a row
    // whose projected values were stored in the same unsaved work is removed with them.
    [Fact]
    public async Task A_row_added_and_removed_before_the_transaction_saves_is_not_inserted_and_no_removal_is_recorded()
    {
        await using var database = await MemoryDatabase.Open();
        var store = database.Store;
        await store.CreateSchema(TestContext.Current.CancellationToken);
        var project = new EntityId(Guid.Parse("01900000-0000-7000-8000-000000000014"));
        var hlc = Hlc(1);

        await store.Transactions.Run(
            new Work(writer =>
            {
                writer.Add(ProjectRowOf(project, hlc));
                writer.Remove(ProjectRowOf(project, hlc), RemovalCause.Purge, new EntityRef(EntityKind.Project, project));
                return Task.CompletedTask;
            }),
            TestContext.Current.CancellationToken);

        Assert.Empty(await store.Read(r => r.ReplicatedRows(default), TestContext.Current.CancellationToken));
        Assert.Empty(await store.Read(r => r.Removals(default), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_row_removed_twice_in_the_unsaved_work_is_removed_once_with_the_cause_first_declared()
    {
        await using var database = await MemoryDatabase.Open();
        var store = database.Store;
        await store.CreateSchema(TestContext.Current.CancellationToken);
        var project = new EntityId(Guid.Parse("01900000-0000-7000-8000-000000000015"));
        var hlc = Hlc(1);
        await store.Transactions.Run(new Work(writer => { writer.Add(ProjectRowOf(project, hlc)); return Task.CompletedTask; }), TestContext.Current.CancellationToken);
        var purged = new EntityRef(EntityKind.Project, project);

        await store.Transactions.Run(
            new Work(async writer =>
            {
                writer.Remove((await writer.Find<ProjectRow>(project, default))!, RemovalCause.Purge, purged);
                writer.Remove((await writer.Find<ProjectRow>(project, default))!, RemovalCause.Other, null);
            }),
            TestContext.Current.CancellationToken);

        var removal = Assert.Single(await store.Read(r => r.Removals(default), TestContext.Current.CancellationToken));
        Assert.Equal((RemovalCause.Purge, (EntityRef?)purged), (removal.Cause, removal.PurgedEntity));
        Assert.Empty(await store.Read(r => r.ReplicatedRows(default), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_row_whose_projected_values_were_stored_in_the_unsaved_work_is_removed_with_them_and_recorded()
    {
        await using var database = await MemoryDatabase.Open();
        var store = database.Store;
        await store.CreateSchema(TestContext.Current.CancellationToken);
        var project = new EntityId(Guid.Parse("01900000-0000-7000-8000-000000000016"));
        var hlc = Hlc(1);
        await store.Transactions.Run(new Work(writer => { writer.Add(ProjectRowOf(project, hlc)); return Task.CompletedTask; }), TestContext.Current.CancellationToken);
        var purged = new EntityRef(EntityKind.Project, project);

        await store.Transactions.Run(
            new Work(async writer =>
            {
                await writer.Store(project, new ProjectProjected("ops", IsDeleted: true, HasUnseenContent: false), default);
                writer.Remove(ProjectRowOf(project, hlc), RemovalCause.Purge, purged);
            }),
            TestContext.Current.CancellationToken);

        Assert.Empty(await store.Read(r => r.ReplicatedRows(default), TestContext.Current.CancellationToken));
        var removal = Assert.Single(await store.Read(r => r.Removals(default), TestContext.Current.CancellationToken));
        Assert.Equal((purged, RemovalCause.Purge, (EntityRef?)purged), (removal.Row, removal.Cause, removal.PurgedEntity));
    }

    // FindText reads every column of every row of every table as the column stores it: a replicated
    // row's text, a change's payload, and a collection held as JSON.
    [Fact]
    public async Task Find_text_finds_a_text_in_any_column_of_any_table_as_stored_and_nothing_that_is_not_stored()
    {
        await using var database = await MemoryDatabase.Open();
        var store = database.Store;
        await store.CreateSchema(TestContext.Current.CancellationToken);
        await store.Transactions.Run(new Initialise(), TestContext.Current.CancellationToken);
        var project = new EntityId(Guid.Parse("01900000-0000-7000-8000-000000000017"));
        await store.Transactions.Run(new CreateProject(project, Now(Start)), TestContext.Current.CancellationToken);
        await store.Transactions.Run(
            new Work(writer =>
            {
                writer.Replace(ProjectRowOf(project, Hlc(2)) with { Name = "zz-find-name-zz" });
                return Task.CompletedTask;
            }),
            TestContext.Current.CancellationToken);

        var found = await store.FindText("zz-find-name-zz", TestContext.Current.CancellationToken);
        var place = Assert.Single(found);
        Assert.Equal(("Project", "Name", (EntityRef?)new EntityRef(EntityKind.Project, project)), (place.Table, place.Column, place.Row));
        Assert.Empty(await store.FindText("zz-not-stored-zz", TestContext.Current.CancellationToken));
        Assert.NotEmpty(await store.FindText(project.ToString(), TestContext.Current.CancellationToken));
    }

    private static Hlc Hlc(long physical) => new(physical, 0, Site, Incarnation);

    /// <summary>Any writes, under the exclusion, committed with the counter as it was.</summary>
    private sealed class Work(Func<ISiteWriter, Task> write) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            await write(writer);
            return TransactionEnd<bool>.Committed(true, null);
        }
    }

    private static ClockNow Now(DateTimeOffset wall) => new(wall, new MonotonicReading(Boot, TimeSpan.FromTicks(77)));

    /// <summary>Removes projects, each with the cause its remover declares.</summary>
    private sealed class RemoveProjects(IReadOnlyList<(EntityId Id, RemovalCause Cause, EntityRef? Purged)> removals) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            foreach (var (id, cause, purged) in removals)
            {
                writer.Remove((await writer.Find<ProjectRow>(id, cancellationToken))!, cause, purged);
            }

            return TransactionEnd<bool>.Committed(true, null);
        }
    }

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
