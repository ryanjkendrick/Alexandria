using System.Data.Common;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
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

    public static async Task<DirectSite> Create()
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
        var clock = new TestClock();
        var random = new TestRandom(7);
        var environment = new SiteEnvironment(SiteA, "A", clock, clock, clock, new Version7IdentifierSource(clock, random), random);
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

/// <summary>A wall clock, one boot's monotonic readings and the flag, moved only by the test.</summary>
internal sealed class TestClock : TimeProvider, IMonotonicClock, IClockSynchronisation
{
    private DateTimeOffset _wall = DirectSite.Start;
    private TimeSpan _sinceBoot;

    public BootId CurrentBoot { get; } = new(Guid.Parse("b0000000-0000-0000-0000-0000000000ea"));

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
