using System.Data.Common;
using Alexandria.Core;
using Alexandria.Core.Logging;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Alexandria.Replication.Tests.Product;

/// <summary>
/// One site on a database of the run's provider (<see cref="TestDatabases"/>: in-memory SQLite, or
/// PostgreSQL in a run on it), driven directly through its service rather than through the
/// simulation, with a clock the test moves and a hook on its transactions: for what the contract
/// cannot express, such as a stop between two transactions of one write, or a change no correct
/// peer writes.
/// </summary>
internal sealed class DirectSite : IAsyncDisposable
{
    public static readonly SiteId SiteA = new(Guid.Parse("0a000000-0000-0000-0000-0000000000ea"));
    public static readonly SiteId SiteB = new(Guid.Parse("0b000000-0000-0000-0000-0000000000ea"));
    public static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly ISiteDatabaseProvider _databases;
    private readonly SiteDatabase _database;
    private readonly string _name;
    private readonly int _randomSeed;
    private readonly Func<SiteEnvironment, SiteEnvironment>? _configure;
    private readonly IInterceptor? _observer;
    private readonly IProductLog? _log;

    private DirectSite(
        ISiteDatabaseProvider databases,
        SiteDatabase database,
        EfSiteStore store,
        SiteService site,
        TestClock clock,
        TransactionHook transactions,
        string name,
        int randomSeed,
        Func<SiteEnvironment, SiteEnvironment>? configure,
        IInterceptor? observer,
        IProductLog? log)
    {
        _log = log;
        _databases = databases;
        _database = database;
        Store = store;
        Site = site;
        Clock = clock;
        Transactions = transactions;
        _name = name;
        _randomSeed = randomSeed;
        _configure = configure;
        _observer = observer;
    }

    public EfSiteStore Store { get; }

    /// <summary>The connection string of the site's database, as the harness's provider gives it.</summary>
    public string ConnectionString => _database.ConnectionString;

    public SiteService Site { get; }

    public TestClock Clock { get; }

    public TransactionHook Transactions { get; }

    /// <summary>The principal background jobs act as, once the pair this site belongs to is made.</summary>
    public EntityRef? Jobs { get; private set; }

    public static async Task<DirectSite> Create() => await Create(SiteA, "A", machine: 1, configure: null);

    /// <summary>One site on a machine of its own, not initialised, registering no one: with <see cref="Create()"/>, two sites that never met.</summary>
    public static async Task<DirectSite> Create(SiteId site, string name, int machine) => await Create(site, name, machine, configure: null);

    /// <summary>
    /// Two sites as a world starts: A initialised and registering B, B seeded from A and open, each
    /// on a machine of its own whose clocks the test moves together; <paramref name="configure"/>
    /// sets the bounds both are given.
    /// </summary>
    /// <param name="configure">The bounds both sites are given.</param>
    /// <param name="databases">Where their databases are made: the run's provider (<see cref="TestDatabases"/>) unless given.</param>
    /// <param name="observer">An interceptor both sites' stores are given besides their own, such as one that records their SQL.</param>
    /// <param name="log">The log both sites and their stores are given; none unless the test reads it.</param>
    public static async Task<(DirectSite A, DirectSite B, EntityRef Administrator)> CreatePair(
        Func<SiteEnvironment, SiteEnvironment>? configure = null, ISiteDatabaseProvider? databases = null, IInterceptor? observer = null,
        IProductLog? log = null)
    {
        var a = await Create(SiteA, "A", machine: 1, configure, databases, observer, log);
        var b = await Create(SiteB, "B", machine: 2, configure, databases, observer, log);
        var cancel = TestContext.Current.CancellationToken;
        var bootstrap = await a.Site.Initialise(cancel);
        a.Jobs = b.Jobs = bootstrap.Jobs;
        (await a.Site.RegisterPeer(bootstrap.Administrator, SiteB, cancel)).AssertCommitted();
        await b.Site.LoadSeed((await a.Site.ExportSeed(cancel)).Seed!, new DirectLink(a.Site, SiteB), cancel);
        Assert.Equal(RestorePhase.Open, (await b.Site.CompleteRestore(cancel)).Phase);
        return (a, b, bootstrap.Administrator);
    }

    /// <summary>One pull of everything this site's peer <paramref name="from"/> holds, through the product's own loop.</summary>
    public Task<PullResult> PullFrom(DirectSite from) =>
        Site.Pull(from.Site.Environment.Site, new DirectLink(from.Site, Site.Environment.Site), TestContext.Current.CancellationToken);

    /// <summary>
    /// A backup of this site as it is now: a copy of its database, with a service for the instance
    /// that will run on it on the same machine, which nothing starts until the test restores it
    /// (<see cref="SiteService.RestoreBackup"/>). Its identifiers and incarnations are drawn from a
    /// source of its own, so that they repeat none of the instance it was taken from.
    /// </summary>
    public async Task<DirectSite> Backup()
    {
        var snapshot = await _databases.Snapshot(_database);
        await using (snapshot)
        {
            return await Open(_databases, await _databases.Restore(snapshot), restored: true, Site.Environment.Site, _name, Clock, _randomSeed + 1_000, _configure, log: _log);
        }
    }

    /// <summary>
    /// A new instance of this site on a database that holds nothing but the schema, on the same machine, to be seeded
    /// (<see cref="SiteService.LoadSeed"/>); its identifiers and incarnations are its own, and its store
    /// is given the observer this site's was given.
    /// </summary>
    public async Task<DirectSite> NewInstance() =>
        await Open(_databases, await _databases.Create(), restored: false, Site.Environment.Site, _name, Clock, _randomSeed + 2_000, _configure, _observer, _log);

    private static async Task<DirectSite> Create(
        SiteId site, string name, int machine, Func<SiteEnvironment, SiteEnvironment>? configure, ISiteDatabaseProvider? databases = null,
        IInterceptor? observer = null, IProductLog? log = null)
    {
        databases ??= TestDatabases.Provider;
        return await Open(databases, await databases.Create(), restored: false, site, name, new TestClock(machine), 6 + machine, configure, observer, log);
    }

    // The schema of a new database is made here, in place of the host, which migrates before it opens a site
    // (decision 123); a restored one has the schema it was copied with, and is given none.
    private static async Task<DirectSite> Open(
        ISiteDatabaseProvider databases, SiteDatabase database, bool restored, SiteId site, string name, TestClock clock, int randomSeed,
        Func<SiteEnvironment, SiteEnvironment>? configure, IInterceptor? observer = null, IProductLog? log = null)
    {
        var hook = new TransactionHook();
        var settings = ProductSite.SettingsOf(database);
        var store = new EfSiteStore(settings with
        {
            Log = log ?? settings.Log,
            Interceptors = observer is null ? [.. settings.Interceptors, hook] : [.. settings.Interceptors, hook, observer],
        });
        if (!restored)
        {
            await store.CreateSchema(TestContext.Current.CancellationToken);
        }

        var random = new TestRandom(randomSeed);
        var environment = new SiteEnvironment(site, name, clock, clock, clock, new Version7IdentifierSource(clock, random), random)
        {
            PasswordIterations = 1_000,
            Log = log ?? ProductLog.None,
        };
        environment = configure?.Invoke(environment) ?? environment;
        return new DirectSite(databases, database, store, new SiteService(environment, store), clock, hook, name, randomSeed, configure, observer, log);
    }

    public Task<T> Read<T>(Func<ISiteReader, Task<T>> read) => Store.Read(read, TestContext.Current.CancellationToken);

    /// <summary>
    /// Marks the instance as one that has gone back (I-10), as another transaction of it would, on a connection of its own: for a
    /// stop that comes between two steps of something else. It records the mark alone, and ends no alert.
    /// </summary>
    public void HasGoneBack() => Mark("\"GoneBack\" = TRUE");

    /// <summary>
    /// Marks the instance as a restore that the pruned-history check has stopped in its replay (I-7, I-9), in the same way and for the
    /// same reason.
    /// </summary>
    public void HasStoppedAtPrunedHistory() =>
        Mark("\"Mode\" = 'Maintenance', \"RestorePhase\" = 'Replaying', \"Loaded\" = 'Backup', \"PrunedHistory\" = TRUE");

    private void Mark(string set)
    {
        using DbConnection connection = TestDatabases.OnPostgreSql ? new NpgsqlConnection(ConnectionString) : new SqliteConnection(ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"UPDATE \"SiteState\" SET {set}";
        Assert.Equal(1, command.ExecuteNonQuery());
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();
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
    public SiteId? Site => peer.Environment.Site;

    public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) => await peer.Respond(caller, request, cancellationToken);
}

/// <summary>A link on which something happens at the puller between a request of one kind and its answer, which it may change.</summary>
internal sealed class Meanwhile<TRequest>(IPeerLink inner, Func<byte[]?, Task<byte[]?>> meanwhile) : IPeerLink
    where TRequest : ReplicationMessage
{
    public SiteId? Site => inner.Site;

    public int Met { get; private set; }

    public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken)
    {
        var answer = await inner.Send(request, cancellationToken);
        if (ReplicationMessage.FromBytes(request) is not TRequest)
        {
            return answer;
        }

        Met++;
        return await meanwhile(answer);
    }
}

/// <summary>A link on which something happens before a request of one kind reaches the peer, which answers as it stands afterwards.</summary>
internal sealed class Beforehand<TRequest>(IPeerLink inner, Func<Task> before) : IPeerLink
    where TRequest : ReplicationMessage
{
    public SiteId? Site => inner.Site;

    public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken)
    {
        if (ReplicationMessage.FromBytes(request) is TRequest)
        {
            await before();
        }

        return await inner.Send(request, cancellationToken);
    }
}

/// <summary>A wall clock, the current boot's monotonic readings and the flag of one machine, moved only by the test.</summary>
internal sealed class TestClock(int machine) : TimeProvider, IMonotonicClock, IClockSynchronisation
{
    private DateTimeOffset _wall = DirectSite.Start;
    private TimeSpan _sinceBoot;
    private int _boots;

    public BootId CurrentBoot => new(new Guid(machine, (short)_boots, 1, [0xb0, 0, 0, 0, 0, 0, 0, 0xea]));

    public TimeSpan SinceBootIncludingSuspend => _sinceBoot;

    public TimeSpan SinceBootAwake => _sinceBoot;

    /// <summary>The operating system's flag (T-5): set unless the test clears it.</summary>
    public bool IsSynchronised { get; set; } = true;

    public override DateTimeOffset GetUtcNow() => _wall;

    public void Advance(TimeSpan duration)
    {
        _wall += duration;
        _sinceBoot += duration;
    }

    public void JumpWall(TimeSpan offset) => _wall += offset;

    /// <summary>The machine reboots: a new boot whose readings start at zero, the wall clock <paramref name="downtime"/> later.</summary>
    public void Reboot(TimeSpan downtime)
    {
        _wall += downtime;
        _sinceBoot = TimeSpan.Zero;
        _boots++;
    }
}

internal sealed class TestRandom(int seed) : IRandomSource
{
    private readonly Random _random = new(seed);

    public void Fill(Span<byte> destination) => _random.NextBytes(destination);
}
