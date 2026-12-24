using System.Text;
using System.Text.Json.Nodes;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Seeds;
using Alexandria.Replication.Sites;
using Alexandria.Simulation;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;

namespace Alexandria.Replication.Tests.Product;

// The product procedures of P0-8 driven directly, without the engine, for what the specification
// tests cannot reach: the bootstrap's audit, the seed's round trip and its strict reading, the
// adoption (the registration of the exporter, the cursors of retired incarnations, the guard with
// the exporter's clock), the responder's refusals, the overflow of the logical counter, and the
// yield the site host installs.
public sealed class SiteServiceTests
{
    private static readonly SiteId SiteA = new(Guid.Parse("0a000000-0000-0000-0000-00000000000a"));
    private static readonly SiteId SiteB = new(Guid.Parse("0b000000-0000-0000-0000-00000000000b"));
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan TwoHours = TimeSpan.FromHours(2);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Initialising_a_site_records_an_administrative_audit_event_in_the_same_transaction()
    {
        await using var a = await Instance.Create(SiteA, "A", seed: 11);
        await a.Site.Initialise(Cancel);

        var log = await a.Read(r => r.Changes(default));
        var audit = Assert.Single((await a.Read(r => r.ReplicatedRows(default))).OfType<AuditEventRow>());

        Assert.Equal(AuditActions.SiteInitialised, audit.Action);
        Assert.Equal(Alexandria.Core.Storage.AuditClass.Administrative, audit.Class);
        Assert.Single(log.Select(c => c.Hlc).Distinct());
        Assert.Contains(log, c => c.EntityType == EntityKind.AuditEvent && c.EntityId == audit.Id);
    }

    [Fact]
    public async Task A_seed_carries_every_replicated_row_and_the_starting_cursors_and_the_loading_site_adopts_and_registers_the_exporter()
    {
        await using var a = await Instance.Create(SiteA, "A", seed: 1);
        await using var b = await Instance.Create(SiteB, "B", seed: 2);
        var bootstrap = await a.Site.Initialise(Cancel);
        (await a.Site.RegisterPeer(bootstrap.Administrator, SiteB, Cancel)).AssertCommitted();
        (await a.Site.CreateProject(bootstrap.Administrator, "ops", "Operations", Cancel)).AssertCommitted();
        var exporter = (await a.Read(r => r.Counter(default)))!;

        var seed = (await a.Site.ExportSeed(Cancel)).Seed!;
        var document = SeedDocument.FromBytes(seed);
        var rowsAtA = await a.Read(r => r.ReplicatedRows(default));
        Assert.Equal(rowsAtA, document.Rows.All());
        var last = (await a.Read(r => r.Changes(default)))[^1];
        Assert.Equal(new StartingCursor(exporter.Stream!.Value, exporter.Head, last.CreatedAt) { ChangeId = last.Id }, Assert.Single(document.StartingCursors));
        Assert.Equal(exporter.LastHlc, document.Clock);

        b.Clock.Advance(TimeSpan.FromSeconds(5));
        var loaded = await b.Site.LoadSeed(seed, new Link(a.Site, SiteB), Cancel);
        Assert.Equal(RestorePhase.Adopted, loaded.Phase);
        Assert.Equal(ServiceMode.Maintenance, (await b.Site.ObserveReplication(Cancel)).Mode);
        Assert.Equal(RestorePhase.Open, (await b.Site.CompleteRestore(Cancel)).Phase);

        // B holds A's rows, its own new site row and its adoption's audit events, starts from A's
        // head, and has A as its enabled peer.
        var rowsAtB = await b.Read(r => r.ReplicatedRows(default));
        Assert.All(rowsAtA, row => Assert.Contains(row, rowsAtB));
        var own = Assert.IsType<SiteRow>(Assert.Single(rowsAtB, r => r.Entity == new EntityRef(EntityKind.Site, new EntityId(SiteB.Value))));
        Assert.Equal(loaded.Incarnation, own.CurrentIncarnation);
        var cursor = Assert.Single(await b.Read(r => r.Cursors(default)));
        Assert.Equal((exporter.Stream!.Value, exporter.Head), (cursor.Stream, cursor.AppliedWatermark));
        var peer = Assert.Single(await b.Read(r => r.Peers(default)));
        Assert.Equal((SiteA, true, true), (peer.Site, peer.IsEnabled, peer.IsPeer));

        // The adoption logged under the new incarnation, from sequence 1, stamped above every HLC it merged (I-6).
        var log = await b.Read(r => r.Changes(default));
        Assert.Equal(
            [(EntityKind.Site, OperationKind.Create, 1L), (EntityKind.AuditEvent, OperationKind.Create, 2L), (EntityKind.AuditEvent, OperationKind.Create, 3L)],
            log.Select(c => (c.EntityType, c.Operation, c.Sequence.Value)));
        Assert.Equal(
            [AuditActions.IncarnationAdopted, AuditActions.PeerChanged],
            rowsAtB.OfType<AuditEventRow>().Where(e => e.SiteId == SiteB).OrderBy(e => e.OriginSequence).Select(e => e.Action));
        Assert.All(log, c => Assert.Equal(new OriginStream(SiteB, loaded.Incarnation!.Value), c.Coordinates.Stream));
        Assert.All(log, c => Assert.True(c.Hlc > exporter.LastHlc!.Value));
    }

    [Fact]
    public async Task The_cursor_of_a_retired_incarnation_starts_at_what_the_seed_holds_while_its_fence_and_the_mark_take_the_highest_known()
    {
        await using var a = await Instance.Create(SiteA, "A", seed: 21);
        await using var b = await Instance.Create(SiteB, "B", seed: 22);
        await a.Site.Initialise(Cancel);
        var document = SeedDocument.FromBytes((await a.Site.ExportSeed(Cancel)).Seed!);
        var exporterHead = document.StartingCursors[0];

        // The seed holds B's earlier incarnation to 40; the exporter's answer reports it at 50.
        var earlier = new IncarnationId(Guid.Parse("0e000000-0000-0000-0000-000000000001"));
        var earlierHlc = new Hlc(Start.ToUnixTimeMilliseconds() - 1000, 0, SiteB, earlier);
        var earlierStream = new OriginStream(SiteB, earlier);
        var seed = document with
        {
            StartingCursors = [.. document.StartingCursors, new StartingCursor(earlierStream, new Sequence(40), Start.AddMinutes(-7))],
            Rows = document.Rows with
            {
                Sites =
                [
                    .. document.Rows.Sites,
                    new SiteRow
                    {
                        Id = SiteB, Name = "B", CreatedAt = Start, CurrentIncarnation = earlier, CurrentIncarnationHlc = earlierHlc, OriginHlc = earlierHlc,
                        FieldHlcs = ValueMap<string, Hlc>.Empty, UpdatedHlc = earlierHlc,
                        Origin = new Coordinates(SiteB, earlier, new Sequence(1)),
                    },
                ],
            },
        };
        var answer = new IncarnationsAnswer(Start,
        [
            new ReportedIncarnation(SiteA, exporterHead.Stream.Incarnation, true, exporterHead.Sequence, document.Clock, null),
            new ReportedIncarnation(SiteB, earlier, true, new Sequence(50), earlierHlc, null),
        ]);

        var loaded = await b.Site.LoadSeed(seed.ToBytes(), new FixedLink(answer.ToBytes()), Cancel);

        Assert.Equal(RestorePhase.Adopted, loaded.Phase);
        var cursor = Assert.Single(await b.Read(r => r.Cursors(default)), c => c.Stream == earlierStream);
        Assert.Equal((new Sequence(40), new Sequence(40)), (cursor.ReceivedSequence, cursor.AppliedWatermark));
        Assert.Equal(Start.AddMinutes(-7), cursor.AppliedCreatedAt);
        var own = Assert.Single(await b.Read(r => r.Sites(default)), s => s.Id == SiteB);
        Assert.Equal(new Sequence(50), own.RetiredIncarnations[earlier]);
        Assert.Equal(new Sequence(50), (await b.Site.ObserveReplication(Cancel)).HighWaterMark[earlierStream]);

        // Sequences 41 to 50 of that stream are still to be pulled: the site does not open.
        Assert.Equal(RestorePhase.Replaying, (await b.Site.CompleteRestore(Cancel)).Phase);
        Assert.Equal(ServiceMode.Maintenance, (await b.Site.ObserveReplication(Cancel)).Mode);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    public async Task A_seed_adoption_beyond_the_bound_is_accepted_by_the_exporters_clock_or_the_flag_and_otherwise_refused(
        bool exporterClockAgrees, bool synchronised, bool accepted)
    {
        await using var a = await Instance.Create(SiteA, "A", seed: 31);
        await using var b = await Instance.Create(SiteB, "B", seed: 32);
        var bootstrap = await a.Site.Initialise(Cancel);
        (await a.Site.RegisterPeer(bootstrap.Administrator, SiteB, Cancel)).AssertCommitted();
        var seed = (await a.Site.ExportSeed(Cancel)).Seed!;

        // B's wall clock is two hours past the seed's HLC; A's agrees with it, or stays behind.
        b.Clock.JumpWall(TwoHours);
        b.Clock.IsSynchronised = synchronised;
        if (exporterClockAgrees)
        {
            a.Clock.Advance(TwoHours);
        }

        var loaded = await b.Site.LoadSeed(seed, new Link(a.Site, SiteB), Cancel);

        if (accepted)
        {
            Assert.Equal(RestorePhase.Adopted, loaded.Phase);
            var counter = (await b.Read(r => r.Counter(default)))!;
            Assert.Equal(b.Clock.GetUtcNow(), counter.AcceptedWallClock);
            Assert.Equal(b.Clock.GetUtcNow(), counter.CorroboratedWallClock);
            Assert.NotEmpty(await b.Read(r => r.Changes(default)));
        }
        else
        {
            await AssertRefusedUncorroboratedWritingNothing(b, loaded);
        }
    }

    [Fact]
    public async Task A_seed_adoption_beyond_the_bound_with_the_exporter_out_of_reach_and_the_flag_off_is_refused()
    {
        await using var a = await Instance.Create(SiteA, "A", seed: 41);
        await using var b = await Instance.Create(SiteB, "B", seed: 42);
        var bootstrap = await a.Site.Initialise(Cancel);
        (await a.Site.RegisterPeer(bootstrap.Administrator, SiteB, Cancel)).AssertCommitted();
        var seed = (await a.Site.ExportSeed(Cancel)).Seed!;
        b.Clock.JumpWall(TwoHours);
        b.Clock.IsSynchronised = false;

        var loaded = await b.Site.LoadSeed(seed, new FixedLink(null), Cancel);

        await AssertRefusedUncorroboratedWritingNothing(b, loaded);
    }

    [Fact]
    public async Task A_link_that_fails_during_a_load_is_a_peer_out_of_reach_not_an_error()
    {
        await using var a = await Instance.Create(SiteA, "A", seed: 51);
        await using var b = await Instance.Create(SiteB, "B", seed: 52);
        await a.Site.Initialise(Cancel);
        var seed = (await a.Site.ExportSeed(Cancel)).Seed!;
        b.Clock.JumpWall(TwoHours);
        b.Clock.IsSynchronised = true;

        var loaded = await b.Site.LoadSeed(seed, new FailingLink(), Cancel);

        Assert.Equal(RestorePhase.Adopted, loaded.Phase);
        Assert.Equal(RestorePhase.Open, (await b.Site.CompleteRestore(Cancel)).Phase);
    }

    [Fact]
    public async Task A_site_never_registered_is_refused_the_incarnation_call_and_a_loading_site_treats_that_as_unreachable()
    {
        await using var a = await Instance.Create(SiteA, "A", seed: 3);
        await using var b = await Instance.Create(SiteB, "B", seed: 4);
        await a.Site.Initialise(Cancel);

        var refused = ReplicationMessage.FromBytes(await a.Site.Respond(SiteB, new IncarnationsRequest(Start).ToBytes(), Cancel));
        var loaded = await b.Site.LoadSeed((await a.Site.ExportSeed(Cancel)).Seed!, new Link(a.Site, SiteB), Cancel);

        Assert.Equal(RefusalReason.NotRegistered, Assert.IsType<RefusedAnswer>(refused).Reason);
        Assert.Equal(RestorePhase.Adopted, loaded.Phase);
        Assert.Equal(RestorePhase.Open, (await b.Site.CompleteRestore(Cancel)).Phase);
        Assert.Equal(SiteA, Assert.Single(await b.Read(r => r.Peers(default))).Site);
    }

    [Fact]
    public async Task The_responder_checks_the_caller_before_it_reads_the_request_and_refuses_a_malformed_one()
    {
        await using var a = await Instance.Create(SiteA, "A", seed: 61);
        var bootstrap = await a.Site.Initialise(Cancel);
        (await a.Site.RegisterPeer(bootstrap.Administrator, SiteB, Cancel)).AssertCommitted();
        var stranger = new SiteId(Guid.Parse("0c000000-0000-0000-0000-00000000000c"));
        var garbage = Encoding.UTF8.GetBytes("{ not a message");

        Assert.Equal(RefusalReason.NotRegistered, Refusal(await a.Site.Respond(stranger, garbage, Cancel)));
        Assert.Equal(RefusalReason.Malformed, Refusal(await a.Site.Respond(SiteB, garbage, Cancel)));
        Assert.Equal(RefusalReason.Malformed, Refusal(await a.Site.Respond(SiteB, new IncarnationsAnswer(Start, []).ToBytes(), Cancel)));
        Assert.IsType<IncarnationsAnswer>(ReplicationMessage.FromBytes(await a.Site.Respond(SiteB, new IncarnationsRequest(Start).ToBytes(), Cancel)));

        static RefusalReason Refusal(byte[] answer) => Assert.IsType<RefusedAnswer>(ReplicationMessage.FromBytes(answer)).Reason;
    }

    [Fact]
    public async Task Registering_a_site_that_is_already_a_peer_is_invalid()
    {
        await using var a = await Instance.Create(SiteA, "A", seed: 71);
        var bootstrap = await a.Site.Initialise(Cancel);
        (await a.Site.RegisterPeer(bootstrap.Administrator, SiteB, Cancel)).AssertCommitted();

        var again = await a.Site.RegisterPeer(bootstrap.Administrator, SiteB, Cancel);

        Assert.Equal(WriteRefusal.Invalid, again.Refusal);
    }

    [Fact]
    public async Task A_seed_with_a_member_this_build_does_not_know_is_refused_at_any_depth()
    {
        await using var a = await Instance.Create(SiteA, "A", seed: 81);
        await a.Site.Initialise(Cancel);
        var seed = (await a.Site.ExportSeed(Cancel)).Seed!;

        var atTop = JsonNode.Parse(seed)!.AsObject();
        atTop["Surprise"] = 1;
        var inRow = JsonNode.Parse(seed)!.AsObject();
        inRow["Rows"]!["Projects"] = new JsonArray();
        inRow["Rows"]!["Sites"]![0]!["Surprise"] = 1;

        Assert.NotNull(SeedDocument.FromBytes(seed));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => SeedDocument.FromBytes(Encoding.UTF8.GetBytes(atTop.ToJsonString())));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => SeedDocument.FromBytes(Encoding.UTF8.GetBytes(inRow.ToJsonString())));
    }

    [Fact]
    public async Task A_logical_counter_that_would_overflow_stops_writes_with_an_alert_until_the_wall_clock_passes_it()
    {
        await using var a = await Instance.Create(SiteA, "A", seed: 5);
        var bootstrap = await a.Site.Initialise(Cancel);
        var full = new Hlc(Start.ToUnixTimeMilliseconds(), uint.MaxValue, SiteA, (await a.Read(r => r.Counter(default)))!.Incarnation!.Value);
        await a.Store.Transactions.Run(new SetClock(full), Cancel);
        var log = await a.Read(r => r.Changes(default));

        var refused = await a.Site.CreateProject(bootstrap.Administrator, "ops", "Operations", Cancel);
        var seen = await a.Site.ObserveReplication(Cancel);

        Assert.Equal(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.LogicalCounterExhausted), refused.Refusal);
        Assert.Equal(ReadOnlyCause.LogicalCounterExhausted, seen.ReadOnly);
        Assert.Equal([SiteAlertKind.LogicalCounterExhausted], seen.Alerts);
        Assert.Equal(full, seen.LastHlc);
        Assert.Equal(log, await a.Read(r => r.Changes(default)));

        a.Clock.Advance(TimeSpan.FromMilliseconds(1));
        var committed = await a.Site.CreateProject(bootstrap.Administrator, "ops", "Operations", Cancel);
        Assert.True(committed.IsCommitted);
        Assert.Equal(new Hlc(full.PhysicalMilliseconds + 1, 0, SiteA, full.Incarnation), committed.Hlc);
    }

    [Fact]
    public async Task The_site_host_yields_once_before_each_transaction_so_a_race_of_two_writes_has_four_turns()
    {
        // The turns are the cooperative scheduler's, which runs a race on a provider with one writer: on
        // SQLite, whatever provider the run uses. On PostgreSQL a race runs on two threads and has none.
        await using var world = await Simulations.For("sqlite").CreateAsync(WorldSpec.TwoSites, Cancel);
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

    private static async Task AssertRefusedUncorroboratedWritingNothing(Instance site, RestoreProgress loaded)
    {
        var uncorroborated = WriteRefusal.ReadOnlyBecause(ReadOnlyCause.ClockUncorroborated);
        Assert.Equal(RestorePhase.Loaded, loaded.Phase);
        Assert.Equal(uncorroborated, loaded.Refusal);
        Assert.Empty(await site.Read(r => r.Changes(default)));
        Assert.Empty(await site.Read(r => r.Peers(default)));
        Assert.Null((await site.Read(r => r.Counter(default)))!.Incarnation);

        // Completing answers as the load did, and does not throw.
        var completed = await site.Site.CompleteRestore(Cancel);
        Assert.Equal((RestorePhase.Loaded, uncorroborated), (completed.Phase, completed.Refusal));

        // A seed export is refused as not adopted, and does not throw (decision 49, the fuzzer's 59).
        var export = await site.Site.ExportSeed(Cancel);
        Assert.Equal((null, WriteRefusal.NotAdopted), (export.Seed, export.Refusal));
    }

    /// <summary>One site's service on a database of the run's provider (<see cref="TestDatabases"/>), with clocks the test moves.</summary>
    private sealed class Instance : IAsyncDisposable
    {
        private readonly SiteDatabase _database;

        private Instance(SiteDatabase database, EfSiteStore store, SiteService site, TestClock clock)
        {
            _database = database;
            Store = store;
            Site = site;
            Clock = clock;
        }

        public EfSiteStore Store { get; }

        public SiteService Site { get; }

        public TestClock Clock { get; }

        public static async Task<Instance> Create(SiteId site, string name, int seed)
        {
            var database = await TestDatabases.Provider.Create();
            var store = new EfSiteStore(ProductSite.SettingsOf(database));
            await store.CreateSchema(Cancel);
            var clock = new TestClock();
            var random = new TestRandom(seed);
            var environment = new SiteEnvironment(site, name, clock, clock, clock, new Version7IdentifierSource(clock, random), random);
            return new Instance(database, store, new SiteService(environment, store), clock);
        }

        public Task<T> Read<T>(Func<ISiteReader, Task<T>> read) => Store.Read(read, Cancel);

        public ValueTask DisposeAsync() => _database.DisposeAsync();
    }

    /// <summary>A wall clock, one boot's monotonic readings and the flag, moved only by the test.</summary>
    private sealed class TestClock : TimeProvider, IMonotonicClock, IClockSynchronisation
    {
        private DateTimeOffset _wall = Start;
        private TimeSpan _sinceBoot;

        public BootId CurrentBoot { get; } = new(Guid.Parse("b0000000-0000-0000-0000-000000000001"));

        public TimeSpan SinceBootIncludingSuspend => _sinceBoot;

        public TimeSpan SinceBootAwake => _sinceBoot;

        public bool IsSynchronised { get; set; } = true;

        public override DateTimeOffset GetUtcNow() => _wall;

        public void Advance(TimeSpan duration)
        {
            _wall += duration;
            _sinceBoot += duration;
        }

        public void JumpWall(TimeSpan offset) => _wall += offset;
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

    /// <summary>A link that answers every request with the same bytes, or not at all.</summary>
    private sealed class FixedLink(byte[]? answer) : IPeerLink
    {
        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) => Task.FromResult(answer);
    }

    /// <summary>A link whose transport fails.</summary>
    private sealed class FailingLink : IPeerLink
    {
        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) =>
            Task.FromException<byte[]?>(new IOException("The connection was reset."));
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
