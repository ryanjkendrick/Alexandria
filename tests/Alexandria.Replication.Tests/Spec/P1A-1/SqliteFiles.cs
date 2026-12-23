using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Product;
using Alexandria.Simulation.Hosting;
using Microsoft.Data.Sqlite;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

/// <summary>
/// SQLite databases as files, each in a directory of its own that is deleted with it: what a product
/// database is, where the harness's own provider keeps its databases in memory. These tests need no server
/// and run whatever the run's provider is.
/// </summary>
internal sealed class SqliteFileProvider : ISiteDatabaseProvider
{
    public string Name => SiteDatabase.Sqlite;

    public bool RunsWritersConcurrently => false;

    /// <summary>The files made so far, in their order.</summary>
    public List<SqliteFile> Files { get; } = [];

    public Task<SiteDatabase> Create()
    {
        Files.Add(new SqliteFile());
        return Task.FromResult<SiteDatabase>(Files[^1]);
    }

    public Task<DatabaseSnapshot> Snapshot(SiteDatabase database) => throw new NotSupportedException();

    public Task<SiteDatabase> Restore(DatabaseSnapshot snapshot) => throw new NotSupportedException();
}

/// <summary>One database file, with its write-ahead log beside it.</summary>
internal sealed class SqliteFile : SiteDatabase
{
    private readonly string _directory = Directory.CreateTempSubdirectory("alexandria-p1a1-").FullName;
    private readonly List<string> _connectionStrings = [];

    public string Path => System.IO.Path.Combine(_directory, "site.db");

    public string Log => Path + "-wal";

    public override string Provider => Sqlite;

    public override string ConnectionString => Connect();

    /// <summary>The length of the write-ahead log; zero where there is no file.</summary>
    public long LogLength => new FileInfo(Log) is { Exists: true } log ? log.Length : 0;

    /// <summary>A connection string to the file: pooled as the driver pools by default unless the test says otherwise, with the driver's own timeout unless it gives one.</summary>
    public string Connect(bool pooling = true, int? defaultTimeout = null)
    {
        var builder = new SqliteConnectionStringBuilder { DataSource = Path, Pooling = pooling };
        if (defaultTimeout is { } seconds)
        {
            builder.DefaultTimeout = seconds;
        }

        _connectionStrings.Add(builder.ToString());
        return builder.ToString();
    }

    /// <summary>A connection that goes round the store, as another process's would, open until the test closes it; it waits for no lock.</summary>
    public async Task<SqliteConnection> Another()
    {
        var connection = new SqliteConnection(Connect(pooling: false, defaultTimeout: 1));
        await connection.OpenAsync(RawDatabase.Cancel);
        return connection;
    }

    /// <summary>The bytes of the database file and of its log, read beside whoever has them open.</summary>
    public async Task<IReadOnlyList<byte[]>> Bytes()
    {
        var files = new List<byte[]>();
        foreach (var file in new[] { Path, Log }.Where(File.Exists))
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[stream.Length];
            await stream.ReadExactlyAsync(bytes, RawDatabase.Cancel);
            files.Add(bytes);
        }

        return files;
    }

    public override ValueTask DisposeAsync()
    {
        foreach (var connectionString in _connectionStrings.Distinct())
        {
            using var connection = new SqliteConnection(connectionString);
            SqliteConnection.ClearPool(connection);
        }

        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A connection a failed test left open still holds a file; the directory is the system's to clean.
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>A store on a file with an initialised site, for the tests that run transactions of their own.</summary>
internal sealed class FileSite(SqliteFile file, EfSiteStore store, SiteService site, EntityRef administrator) : IAsyncDisposable
{
    public SqliteFile File => file;

    public EfSiteStore Store => store;

    public SiteService Site => site;

    public EntityRef Administrator => administrator;

    public static async Task<FileSite> Create(Func<SqliteFile, SiteDatabaseSettings>? settings = null, TimeProvider? time = null)
    {
        var file = new SqliteFile();
        var given = settings?.Invoke(file) ?? new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, file.Connect());
        var store = time is null ? new EfSiteStore(given) : Alexandria.Simulation.Product.ProductSlice.OpenStore(given, time);
        await store.CreateSchema(RawDatabase.Cancel);
        var site = Service(store);
        return new FileSite(file, store, site, (await site.Initialise(RawDatabase.Cancel)).Administrator);
    }

    /// <summary>A site's service on a store, on a machine's clock that stands still.</summary>
    public static SiteService Service(EfSiteStore store)
    {
        var clock = new TestClock(1);
        var random = new TestRandom(11);
        return new SiteService(
            new SiteEnvironment(DirectSite.SiteA, "A", clock, clock, clock, new Version7IdentifierSource(clock, random), random) { PasswordIterations = 1_000 }, store);
    }

    /// <summary>Runs a transaction that does <paramref name="work"/> under the exclusion and commits.</summary>
    public Task<bool> Write(Func<CancellationToken, Task> work, Func<CancellationToken, Task>? prepare = null, CancellationToken? cancellationToken = null) =>
        store.Transactions.Run(
            new Work<bool>(
                async (_, counter, cancel) =>
                {
                    await work(cancel);
                    return TransactionEnd<bool>.Committed(true, counter);
                },
                prepare),
            cancellationToken ?? RawDatabase.Cancel);

    public async ValueTask DisposeAsync()
    {
        await store.DisposeAsync();
        await file.DisposeAsync();
    }
}

/// <summary>A clock that stands still until the test advances it, and then fires the timers that are due, in their order.</summary>
internal sealed class ManualTime : TimeProvider
{
    private readonly Lock _lock = new();
    private readonly List<Timer> _timers = [];
    private TimeSpan _elapsed;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow() => DirectSite.Start + Elapsed();

    public override long GetTimestamp() => Elapsed().Ticks;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new Timer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    public void Advance(TimeSpan duration)
    {
        var end = Elapsed() + duration;
        while (true)
        {
            Timer? next;
            lock (_lock)
            {
                next = _timers.Where(t => t.Due <= end).MinBy(t => t.Due);
                _elapsed = next is null ? end : next.Due!.Value > _elapsed ? next.Due.Value : _elapsed;
                next?.Fired();
            }

            if (next is null)
            {
                return;
            }

            next.Call();
        }
    }

    private TimeSpan Elapsed()
    {
        lock (_lock)
        {
            return _elapsed;
        }
    }

    private sealed class Timer(ManualTime time, TimerCallback callback, object? state) : ITimer
    {
        private TimeSpan _period = Timeout.InfiniteTimeSpan;

        public TimeSpan? Due { get; private set; }

        public void Fired() => Due = _period > TimeSpan.Zero ? time._elapsed + _period : null;

        public void Call() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (time._lock)
            {
                _period = period;
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : time._elapsed + dueTime;
                if (!time._timers.Contains(this))
                {
                    time._timers.Add(this);
                }
            }

            return true;
        }

        public void Dispose()
        {
            lock (time._lock)
            {
                Due = null;
                time._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
