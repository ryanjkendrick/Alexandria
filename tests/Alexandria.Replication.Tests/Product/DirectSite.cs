using System.Data.Common;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Replication.Tests.Product;

/// <summary>
/// One site on an in-memory database, driven directly through its service rather than through the
/// simulation, with a clock the test moves and a hook on its transactions: for what the contract
/// cannot express, such as a stop between two transactions of one write, or a change no correct
/// peer writes.
/// </summary>
internal sealed class DirectSite : IAsyncDisposable
{
    public static readonly SiteId SiteA = new(Guid.Parse("0a000000-0000-0000-0000-0000000000ea"));
    public static readonly SiteId SiteB = new(Guid.Parse("0b000000-0000-0000-0000-0000000000ea"));
    public static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _keepAlive;

    private DirectSite(SqliteConnection keepAlive, EfSiteStore store, SiteService site, TestClock clock, TransactionHook transactions)
    {
        _keepAlive = keepAlive;
        Store = store;
        Site = site;
        Clock = clock;
        Transactions = transactions;
    }

    public EfSiteStore Store { get; }

    public SiteService Site { get; }

    public TestClock Clock { get; }

    public TransactionHook Transactions { get; }

    public static async Task<DirectSite> Create() => await Create(SiteA, "A", machine: 1, configure: null);

    /// <summary>
    /// Two sites as a world starts: A initialised and registering B, B seeded from A and open, each
    /// on a machine of its own whose clocks the test moves together; <paramref name="configure"/>
    /// sets the bounds both are given.
    /// </summary>
    public static async Task<(DirectSite A, DirectSite B, EntityRef Administrator)> CreatePair(Func<SiteEnvironment, SiteEnvironment>? configure = null)
    {
        var a = await Create(SiteA, "A", machine: 1, configure);
        var b = await Create(SiteB, "B", machine: 2, configure);
        var cancel = TestContext.Current.CancellationToken;
        var bootstrap = await a.Site.Initialise(cancel);
        (await a.Site.RegisterPeer(bootstrap.Administrator, SiteB, cancel)).AssertCommitted();
        await b.Site.LoadSeed(await a.Site.ExportSeed(cancel), new DirectLink(a.Site, SiteB), cancel);
        Assert.Equal(RestorePhase.Open, (await b.Site.CompleteRestore(cancel)).Phase);
        return (a, b, bootstrap.Administrator);
    }

    /// <summary>One pull of everything this site's peer <paramref name="from"/> holds, through the product's own loop.</summary>
    public Task<PullResult> PullFrom(DirectSite from) =>
        Site.Pull(from.Site.Environment.Site, new DirectLink(from.Site, Site.Environment.Site), TestContext.Current.CancellationToken);

    private static async Task<DirectSite> Create(SiteId site, string name, int machine, Func<SiteEnvironment, SiteEnvironment>? configure)
    {
        var connection = new SqliteConnectionStringBuilder
        {
            DataSource = "direct-site-" + Path.GetRandomFileName(),
            Mode = SqliteOpenMode.Memory,
            Cache = SqliteCacheMode.Shared,
            Pooling = false,
        }.ToString();
        var keepAlive = new SqliteConnection(connection);
        await keepAlive.OpenAsync();
        var hook = new TransactionHook();
        var store = new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, connection) { Interceptors = [hook] });
        var clock = new TestClock(machine);
        var random = new TestRandom(6 + machine);
        var environment = new SiteEnvironment(site, name, clock, clock, clock, new Version7IdentifierSource(clock, random), random)
        {
            PasswordIterations = 1_000,
        };
        environment = configure?.Invoke(environment) ?? environment;
        return new DirectSite(keepAlive, store, new SiteService(environment, store), clock, hook);
    }

    public Task<T> Read<T>(Func<ISiteReader, Task<T>> read) => Store.Read(read, TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() => _keepAlive.DisposeAsync();
}

/// <summary>Runs an action as the n-th database transaction from now begins, before it takes the exclusion.</summary>
internal sealed class TransactionHook : DbTransactionInterceptor
{
    private readonly Dictionary<int, Action> _at = [];
    private int _started;

    public void At(int nth, Action action) => _at[_started + nth] = action;

    public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
        DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
    {
        Began();
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<DbTransaction> TransactionStarting(
        DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result)
    {
        Began();
        return result;
    }

    private void Began()
    {
        _started++;
        if (_at.Remove(_started, out var action))
        {
            action();
        }
    }
}

/// <summary>The link of a puller to its peer: the peer answers the puller's site as the caller.</summary>
internal sealed class DirectLink(SiteService peer, SiteId caller) : IPeerLink
{
    public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) => await peer.Respond(caller, request, cancellationToken);
}

/// <summary>A wall clock, one boot's monotonic readings and the flag of one machine, moved only by the test.</summary>
internal sealed class TestClock(int machine) : TimeProvider, IMonotonicClock, IClockSynchronisation
{
    private DateTimeOffset _wall = DirectSite.Start;
    private TimeSpan _sinceBoot;

    public BootId CurrentBoot { get; } = new(new Guid(machine, 0, 1, [0xb0, 0, 0, 0, 0, 0, 0, 0xea]));

    public TimeSpan SinceBootIncludingSuspend => _sinceBoot;

    public TimeSpan SinceBootAwake => _sinceBoot;

    public bool IsSynchronised => true;

    public override DateTimeOffset GetUtcNow() => _wall;

    public void Advance(TimeSpan duration)
    {
        _wall += duration;
        _sinceBoot += duration;
    }

    public void JumpWall(TimeSpan offset) => _wall += offset;
}

internal sealed class TestRandom(int seed) : IRandomSource
{
    private readonly Random _random = new(seed);

    public void Fill(Span<byte> destination) => _random.NextBytes(destination);
}
