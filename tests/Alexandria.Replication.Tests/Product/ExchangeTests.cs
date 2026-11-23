using Alexandria.Core;
using Alexandria.Core.Clocks;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;
using Microsoft.Data.Sqlite;

namespace Alexandria.Replication.Tests.Product;

// The exchange of P0-9 driven directly on two site services, for what the specification tests cannot
// reach: what a responder serves and refuses, a batch abandoned before it commits, and a received
// change that is no evidence about a rebooted clock (the lead's ruling on T-5).
public sealed class ExchangeTests
{
    private static readonly SiteId SiteA = new(Guid.Parse("0a000000-0000-0000-0000-00000000000a"));
    private static readonly SiteId SiteB = new(Guid.Parse("0b000000-0000-0000-0000-00000000000b"));
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_pull_takes_the_peers_stream_in_batches_to_its_head_and_a_second_pull_brings_nothing()
    {
        await using var pair = await Pair.Create();
        for (var i = 0; i < 250; i++)
        {
            (await pair.A.Site.CreateProject(pair.Administrator, $"p{i}", $"Project {i}", Cancel)).AssertCommitted();
        }

        var first = await pair.B.Site.Pull(SiteA, pair.LinkFromBToA, Cancel);
        var second = await pair.B.Site.Pull(SiteA, pair.LinkFromBToA, Cancel);

        Assert.Equal(ExchangeOutcome.Completed, first.Outcome);
        Assert.Equal(250, first.Delivered.Count);
        Assert.All(first.Delivered, d => Assert.Equal(ChangeDisposition.Applied, d.Disposition));
        Assert.Equal(Enumerable.Range(1, 250).Select(i => first.Delivered[0].Coordinates.Sequence.Value + i - 1), first.Delivered.Select(d => d.Coordinates.Sequence.Value));
        Assert.Empty(second.Delivered);
        var head = (await pair.A.Read(r => r.Counter(default)))!.Head;
        var cursor = Assert.Single(await pair.B.Read(r => r.Cursors(default)), c => c.OriginSite == SiteA);
        Assert.Equal((head, head), (cursor.ReceivedSequence, cursor.AppliedWatermark));
        Assert.Equal(250, (await pair.B.Read(r => r.All<ProjectRow>(default))).Count);
    }

    [Fact]
    public async Task The_responder_serves_a_stream_in_order_up_to_what_it_holds_and_never_a_change_stored_beyond_it()
    {
        await using var pair = await Pair.Create();
        for (var i = 0; i < 5; i++)
        {
            (await pair.A.Site.CreateProject(pair.Administrator, $"p{i}", $"Project {i}", Cancel)).AssertCommitted();
        }

        await pair.B.Site.Pull(SiteA, pair.LinkFromBToA, Cancel);
        var stream = (await pair.A.Read(r => r.Counter(default)))!.Stream!.Value;
        var last = (await pair.A.Read(r => r.Changes(default)))[^1].ToEnvelope();
        var forged = new ChangeEnvelope(
            new ChangeId(Guid.Parse("01900000-0000-7000-8000-0000000f0001")),
            last.Coordinates with { Sequence = new Sequence(1L << 62) },
            last.Hlc,
            last.CreatedAt,
            last.EntityType,
            last.EntityId,
            last.PurgeScope,
            last.Operation,
            last.Payload,
            last.Dependencies,
            last.ActorId,
            last.BlobHashes,
            isStub: false);
        var received = Assert.Single((await pair.B.Site.ReceiveOutOfStream(forged, Cancel)).Received);
        Assert.Equal(ChangeDisposition.Rejected(RejectionReason.Fault), received.Disposition);

        var answer = await Ask(pair.B.Site, SiteA, new ChangesRequest(Start, stream, Sequence.Zero, new Sequence(long.MaxValue), 1000));
        var held = (await pair.B.Read(r => r.Cursor(stream, default)))!.ReceivedSequence;
        Assert.Equal(held, answer.Changes[^1].Coordinates.Sequence);
        Assert.DoesNotContain(answer.Changes, c => c.Id == forged.Id);
        Assert.Equal(answer.Changes.Select(c => c.Coordinates.Sequence).Order(), answer.Changes.Select(c => c.Coordinates.Sequence));

        var limited = await Ask(pair.A.Site, SiteB, new ChangesRequest(Start, stream, new Sequence(2), new Sequence(5), 2));
        Assert.Equal([3L, 4L], limited.Changes.Select(c => c.Coordinates.Sequence.Value));
    }

    [Fact]
    public async Task A_responder_in_maintenance_serves_no_one_once_it_has_checked_who_is_calling()
    {
        await using var a = await Instance.Create(SiteA, "A", seed: 21);
        await using var b = await Instance.Create(SiteB, "B", seed: 22);
        var bootstrap = await a.Site.Initialise(Cancel);
        (await a.Site.RegisterPeer(bootstrap.Administrator, SiteB, Cancel)).AssertCommitted();
        await b.Site.LoadSeed(await a.Site.ExportSeed(Cancel), new Link(a.Site, SiteB), Cancel);
        var stranger = new SiteId(Guid.Parse("0c000000-0000-0000-0000-00000000000c"));

        Assert.Equal(RefusalReason.NotRegistered, Refusal(await b.Site.Respond(stranger, new IncarnationsRequest(Start).ToBytes(), Cancel)));
        Assert.Equal(RefusalReason.NotServing, Refusal(await b.Site.Respond(SiteA, new IncarnationsRequest(Start).ToBytes(), Cancel)));
        Assert.Equal(ExchangeOutcome.Unreachable, (await a.Site.OpenPull(SiteB, new Link(b.Site, SiteA), Cancel)).Outcome);

        await b.Site.CompleteRestore(Cancel);
        Assert.Equal(ExchangeOutcome.Completed, (await a.Site.OpenPull(SiteB, new Link(b.Site, SiteA), Cancel)).Outcome);

        static RefusalReason Refusal(byte[] answer) => Assert.IsType<RefusedAnswer>(ReplicationMessage.FromBytes(answer)).Reason;
    }

    [Fact]
    public async Task A_batch_abandoned_before_it_commits_keeps_nothing_it_applied_and_moves_no_cursor_or_clock()
    {
        await using var pair = await Pair.Create();
        for (var i = 0; i < 4; i++)
        {
            (await pair.A.Site.CreateProject(pair.Administrator, $"p{i}", $"Project {i}", Cancel)).AssertCommitted();
        }

        var before = await pair.B.Read(async r => (await r.Counter(default), await r.Cursors(default), await r.Changes(default)));
        var handshake = await pair.B.Site.OpenPull(SiteA, pair.LinkFromBToA, Cancel);
        var span = Assert.Single(handshake.Streams, s => s.Stream.Site == SiteA);

        await Assert.ThrowsAsync<AbandonedException>(() =>
            pair.B.Site.PullChanges(SiteA, pair.LinkFromBToA, span.Stream, span.Through, null, new AbandonAfter(2), Cancel));

        var after = await pair.B.Read(async r => (await r.Counter(default), await r.Cursors(default), await r.Changes(default)));
        Assert.Equal(before.Item1!.LastHlc, after.Item1!.LastHlc);
        Assert.Equal(before.Item2, after.Item2);
        Assert.Equal(before.Item3.Count, after.Item3.Count);
    }

    [Fact]
    public async Task A_received_change_applied_while_a_rebooted_time_awaits_corroboration_moves_the_hlc_and_leaves_the_time_awaiting()
    {
        await using var pair = await Pair.Create();
        await pair.A.Site.Pull(SiteB, pair.LinkFromAToB, Cancel);
        await pair.B.Site.Pull(SiteA, pair.LinkFromBToA, Cancel);
        var twoHours = TimeSpan.FromHours(2);

        // B reboots for two hours with its clock unsynchronised: its time awaits corroboration.
        await pair.B.Site.Stop(Cancel);
        pair.B.Clock.Reboot(twoHours);
        pair.B.Clock.IsSynchronised = false;
        await pair.B.Site.Start(Cancel);
        Assert.Equal(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.ClockUncorroborated), (await pair.B.Site.CreateProject(pair.Administrator, "b1", "B", Cancel)).Refusal);

        // A writes at the same moment, then its clock is set two hours back: its answer disagrees with
        // B's clock, while the HLC of the change it serves is close to B's wall clock.
        pair.A.Clock.Advance(twoHours);
        var written = (await pair.A.Site.CreateProject(pair.Administrator, "a1", "A", Cancel)).Changes.Single();
        pair.A.Clock.JumpWall(-twoHours);
        var pulled = await pair.B.Site.Pull(SiteA, pair.LinkFromBToA, Cancel);

        Assert.Equal(ChangeDisposition.Applied, Assert.Single(pulled.Delivered).Disposition);
        Assert.True((await pair.B.Read(r => r.Counter(default)))!.LastHlc >= written.Hlc, "T-3: the received change moved B's HLC.");
        Assert.Equal(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.ClockUncorroborated), (await pair.B.Site.CreateProject(pair.Administrator, "b2", "B", Cancel)).Refusal);

        // Once the peer's clock agrees within the bound, the exchange corroborates B's time.
        pair.A.Clock.JumpWall(twoHours);
        await pair.B.Site.OpenPull(SiteA, pair.LinkFromBToA, Cancel);
        var accepted = await pair.B.Site.CreateProject(pair.Administrator, "b3", "B", Cancel);
        Assert.True(accepted.IsCommitted, $"T-5: the peer's clock corroborated B's time, but the write was refused: {accepted.Refusal}.");
        Assert.True(accepted.Hlc > written.Hlc, "T-3: B stamps above every HLC it received.");
    }

    private static async Task<ChangesAnswer> Ask(SiteService responder, SiteId caller, ChangesRequest request) =>
        Assert.IsType<ChangesAnswer>(ReplicationMessage.FromBytes(await responder.Respond(caller, request.ToBytes(), Cancel)));

    /// <summary>Two sites as a world starts: A initialised and registering B, B seeded from A and open.</summary>
    private sealed class Pair : IAsyncDisposable
    {
        private Pair(Instance a, Instance b, EntityRef administrator)
        {
            A = a;
            B = b;
            Administrator = administrator;
        }

        public Instance A { get; }

        public Instance B { get; }

        public EntityRef Administrator { get; }

        public IPeerLink LinkFromBToA => new Link(A.Site, SiteB);

        public IPeerLink LinkFromAToB => new Link(B.Site, SiteA);

        public static async Task<Pair> Create()
        {
            var a = await Instance.Create(SiteA, "A", seed: 1);
            var b = await Instance.Create(SiteB, "B", seed: 2);
            var bootstrap = await a.Site.Initialise(Cancel);
            (await a.Site.RegisterPeer(bootstrap.Administrator, SiteB, Cancel)).AssertCommitted();
            await b.Site.LoadSeed(await a.Site.ExportSeed(Cancel), new Link(a.Site, SiteB), Cancel);
            Assert.Equal(RestorePhase.Open, (await b.Site.CompleteRestore(Cancel)).Phase);
            return new Pair(a, b, bootstrap.Administrator);
        }

        public async ValueTask DisposeAsync()
        {
            await A.DisposeAsync();
            await B.DisposeAsync();
        }
    }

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
                DataSource = "exchange-test-" + Path.GetRandomFileName(),
                Mode = SqliteOpenMode.Memory,
                Cache = SqliteCacheMode.Shared,
                Pooling = false,
            }.ToString();
            var keepAlive = new SqliteConnection(connection);
            await keepAlive.OpenAsync();
            var store = new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, connection));
            var clock = new TestClock(seed);
            var random = new TestRandom(seed);
            var environment = new SiteEnvironment(site, name, clock, clock, clock, new Version7IdentifierSource(clock, random), random)
            {
                PasswordIterations = 1_000,
            };
            return new Instance(keepAlive, store, new SiteService(environment, store), clock);
        }

        public Task<T> Read<T>(Func<ISiteReader, Task<T>> read) => Store.Read(read, Cancel);

        public ValueTask DisposeAsync() => _keepAlive.DisposeAsync();
    }

    /// <summary>A wall clock, the monotonic readings of the current boot and the flag, moved only by the test.</summary>
    private sealed class TestClock(int machine) : TimeProvider, IMonotonicClock, IClockSynchronisation
    {
        private DateTimeOffset _wall = Start;
        private TimeSpan _sinceBoot;
        private int _boots;

        public BootId CurrentBoot => new(new Guid(machine, (short)_boots, 1, [0xb0, 0, 0, 0, 0, 0, 0, 1]));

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

        public void Reboot(TimeSpan downtime)
        {
            _wall += downtime;
            _sinceBoot = TimeSpan.Zero;
            _boots++;
        }
    }

    private sealed class TestRandom(int seed) : IRandomSource
    {
        private readonly Random _random = new(seed);

        public void Fill(Span<byte> destination) => _random.NextBytes(destination);
    }

    private sealed class Link(SiteService peer, SiteId caller) : IPeerLink
    {
        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) =>
            await peer.Respond(caller, request, cancellationToken);
    }

    private sealed class AbandonAfter(int count) : IBatchObserver
    {
        public void Judged(int judged, int total)
        {
            if (judged >= count)
            {
                throw new AbandonedException();
            }
        }
    }

    private sealed class AbandonedException : Exception;
}
