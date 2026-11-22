using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Seeds;
using Alexandria.Replication.Sites;
using Alexandria.Simulation;
using Microsoft.Data.Sqlite;

namespace Alexandria.Replication.Tests.Product;

// The product procedures of P0-8 driven directly, without the engine, for what the specification
// tests cannot reach: the seed's round trip, the read-only incarnation call refused as not
// registered, the overflow of the logical counter, and the yield the site host installs.
public sealed class SiteServiceTests
{
    private static readonly SiteId SiteA = new(Guid.Parse("0a000000-0000-0000-0000-00000000000a"));
    private static readonly SiteId SiteB = new(Guid.Parse("0b000000-0000-0000-0000-00000000000b"));
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_seed_carries_every_replicated_row_and_the_starting_cursors_and_the_loading_site_adopts_a_new_incarnation()
    {
        await using var a = await Instance.Create(SiteA, "A", seed: 1);
        await using var b = await Instance.Create(SiteB, "B", seed: 2);
        var bootstrap = await a.Site.Initialise(TestContext.Current.CancellationToken);
        (await a.Site.RegisterPeer(bootstrap.Administrator, SiteB, TestContext.Current.CancellationToken)).AssertCommitted();
        (await a.Site.CreateProject(bootstrap.Administrator, "ops", "Operations", TestContext.Current.CancellationToken)).AssertCommitted();
        var exporterHead = (await a.Read(r => r.Counter(default)))!;

        var seed = await a.Site.ExportSeed(TestContext.Current.CancellationToken);
        var document = SeedDocument.FromBytes(seed);
        var rowsAtA = await a.Read(r => r.ReplicatedRows(default));
        Assert.Equal(rowsAtA, document.Rows.All());
        Assert.Equal(new StartingCursor(exporterHead.Stream!.Value, exporterHead.Head, (await a.Read(r => r.Changes(default)))[^1].CreatedAt), Assert.Single(document.StartingCursors));
        Assert.Equal(exporterHead.LastHlc, document.Clock);

        b.Clock.Advance(TimeSpan.FromSeconds(5));
        var loaded = await b.Site.LoadSeed(seed, new Link(a.Site, SiteB), TestContext.Current.CancellationToken);
        Assert.Equal(RestorePhase.Adopted, loaded.Phase);
        Assert.Equal(ServiceMode.Maintenance, (await b.Site.ObserveReplication(TestContext.Current.CancellationToken)).Mode);
        Assert.Equal(RestorePhase.Open, (await b.Site.CompleteRestore(TestContext.Current.CancellationToken)).Phase);

        // B holds A's rows, its own new site row and its adoption's audit event, and starts from A's head.
        var rowsAtB = await b.Read(r => r.ReplicatedRows(default));
        Assert.All(rowsAtA, row => Assert.Contains(row, rowsAtB));
        var own = Assert.IsType<SiteRow>(Assert.Single(rowsAtB, r => r.Entity == new EntityRef(EntityKind.Site, new EntityId(SiteB.Value))));
        Assert.Equal(loaded.Incarnation, own.CurrentIncarnation);
        var cursor = Assert.Single(await b.Read(r => r.Cursors(default)));
        Assert.Equal((exporterHead.Stream!.Value, exporterHead.Head), (cursor.Stream, cursor.AppliedWatermark));

        // The adoption logged under the new incarnation, from sequence 1, stamped above every HLC it merged (I-6).
        var log = await b.Read(r => r.Changes(default));
        Assert.Equal(
            [(EntityKind.Site, OperationKind.Create, 1L), (EntityKind.AuditEvent, OperationKind.Create, 2L)],
            log.Select(c => (c.EntityType, c.Operation, c.Sequence.Value)));
        Assert.All(log, c => Assert.Equal(new OriginStream(SiteB, loaded.Incarnation!.Value), c.Coordinates.Stream));
        Assert.All(log, c => Assert.True(c.Hlc > exporterHead.LastHlc!.Value));
    }

    [Fact]
    public async Task A_site_never_registered_is_refused_the_incarnation_call_and_a_loading_site_treats_that_as_unreachable()
    {
        await using var a = await Instance.Create(SiteA, "A", seed: 3);
        await using var b = await Instance.Create(SiteB, "B", seed: 4);
        await a.Site.Initialise(TestContext.Current.CancellationToken);

        var refused = ReplicationMessage.FromBytes(await a.Site.Respond(SiteB, new IncarnationsRequest(Start).ToBytes(), TestContext.Current.CancellationToken));
        var loaded = await b.Site.LoadSeed(await a.Site.ExportSeed(TestContext.Current.CancellationToken), new Link(a.Site, SiteB), TestContext.Current.CancellationToken);

        Assert.Equal(RefusalReason.NotRegistered, Assert.IsType<RefusedAnswer>(refused).Reason);
        Assert.Equal(RestorePhase.Adopted, loaded.Phase);
        Assert.Equal(RestorePhase.Open, (await b.Site.CompleteRestore(TestContext.Current.CancellationToken)).Phase);
    }

    [Fact]
    public async Task A_logical_counter_that_would_overflow_stops_writes_with_an_alert_until_the_wall_clock_passes_it()
    {
        await using var a = await Instance.Create(SiteA, "A", seed: 5);
        var bootstrap = await a.Site.Initialise(TestContext.Current.CancellationToken);
        var full = new Hlc(Start.ToUnixTimeMilliseconds(), uint.MaxValue, SiteA, (await a.Read(r => r.Counter(default)))!.Incarnation!.Value);
        await a.Store.Transactions.Run(new SetClock(full), TestContext.Current.CancellationToken);
        var log = await a.Read(r => r.Changes(default));

        var refused = await a.Site.CreateProject(bootstrap.Administrator, "ops", "Operations", TestContext.Current.CancellationToken);
        var seen = await a.Site.ObserveReplication(TestContext.Current.CancellationToken);

        Assert.Equal(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.LogicalCounterExhausted), refused.Refusal);
        Assert.Equal(ReadOnlyCause.LogicalCounterExhausted, seen.ReadOnly);
        Assert.Equal([SiteAlertKind.LogicalCounterExhausted], seen.Alerts);
        Assert.Equal(full, seen.LastHlc);
        Assert.Equal(log, await a.Read(r => r.Changes(default)));

        a.Clock.Advance(TimeSpan.FromMilliseconds(1));
        var committed = await a.Site.CreateProject(bootstrap.Administrator, "ops", "Operations", TestContext.Current.CancellationToken);
        Assert.True(committed.IsCommitted);
        Assert.Equal(new Hlc(full.PhysicalMilliseconds + 1, 0, SiteA, full.Incarnation), committed.Hlc);
    }

    [Fact]
    public async Task The_site_host_yields_once_before_each_transaction_so_a_race_of_two_writes_has_four_turns()
    {
        await using var world = await Simulations.Factory.CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken);
        var a = new SiteRef("A");

        var report = await world.Race(new RaceSpec<WriteOutcome<EntityRef>, WriteOutcome<EntityRef>>(
            "two creations",
            (w, i) => Task.FromResult(new RacePair<WriteOutcome<EntityRef>, WriteOutcome<EntityRef>>(
                new CreateProject(a, w.Administrator, $"p{i}", "P"), new CreateProject(a, w.Administrator, $"q{i}", "Q"))))
        {
            Repetitions = 20,
        });

        // Each action's first turn runs it to its one transaction, and the next commits it.
        Assert.All(report.Runs, run => Assert.Equal(4, run.Schedule.Split(' ').Length));
        Assert.Contains(report.Runs, run => run.Schedule is "F S F S" or "S F S F" or "F S S F" or "S F F S");
    }

    /// <summary>One site's service on an in-memory database, with clocks the test moves.</summary>
    private sealed class Instance : IAsyncDisposable
    {
        private readonly SqliteConnection _keepAlive;

        private Instance(SqliteConnection keepAlive, EfSiteStore store, SiteService site, TestClock clock)
        {
            _keepAlive = keepAlive;
            Store = store;
            Site = site;
            Clock = clock;
        }

        public EfSiteStore Store { get; }

        public SiteService Site { get; }

        public TestClock Clock { get; }

        public static async Task<Instance> Create(SiteId site, string name, int seed)
        {
            var connection = new SqliteConnectionStringBuilder
            {
                DataSource = "site-service-test-" + Path.GetRandomFileName(),
                Mode = SqliteOpenMode.Memory,
                Cache = SqliteCacheMode.Shared,
                Pooling = false,
            }.ToString();
            var keepAlive = new SqliteConnection(connection);
            await keepAlive.OpenAsync();
            var store = new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, connection));
            var clock = new TestClock();
            var random = new TestRandom(seed);
            var environment = new SiteEnvironment(site, name, clock, clock, clock, new Version7IdentifierSource(clock, random), random);
            return new Instance(keepAlive, store, new SiteService(environment, store), clock);
        }

        public Task<T> Read<T>(Func<ISiteReader, Task<T>> read) => Store.Read(read, TestContext.Current.CancellationToken);

        public ValueTask DisposeAsync() => _keepAlive.DisposeAsync();
    }

    /// <summary>A wall clock and one boot's monotonic readings that move only when the test moves them.</summary>
    private sealed class TestClock : TimeProvider, IMonotonicClock, IClockSynchronisation
    {
        private DateTimeOffset _wall = Start;
        private TimeSpan _sinceBoot;

        public BootId CurrentBoot { get; } = new(Guid.Parse("b0000000-0000-0000-0000-000000000001"));

        public TimeSpan SinceBootIncludingSuspend => _sinceBoot;

        public TimeSpan SinceBootAwake => _sinceBoot;

        public bool IsSynchronised => true;

        public override DateTimeOffset GetUtcNow() => _wall;

        public void Advance(TimeSpan duration)
        {
            _wall += duration;
            _sinceBoot += duration;
        }
    }

    private sealed class TestRandom(int seed) : IRandomSource
    {
        private readonly Random _random = new(seed);

        public void Fill(Span<byte> destination) => _random.NextBytes(destination);
    }

    /// <summary>The peer's responder, reached directly, as the caller's site.</summary>
    private sealed class Link(SiteService peer, SiteId caller) : IPeerLink
    {
        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) =>
            await peer.Respond(caller, request, cancellationToken);
    }

    /// <summary>Sets the site's clock, as many stamps within one millisecond would have.</summary>
    private sealed class SetClock(Hlc hlc) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken) =>
            Task.FromResult(TransactionEnd<bool>.Committed(true, counter! with { LastHlc = hlc }));
    }
}

internal static class LocalWriteOutcomeAssertions
{
    public static T AssertCommitted<T>(this LocalWriteOutcome<T> outcome)
    {
        Assert.True(outcome.IsCommitted, $"Expected the write to commit, but it was refused: {outcome.Refusal}.");
        return outcome.Result!;
    }
}
