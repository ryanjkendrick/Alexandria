using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Npgsql;

namespace Alexandria.Simulation.Hosting;

/// <summary>
/// PostgreSQL (decision 7): each database is a database of its own on the server that the connection
/// string in <see cref="ConnectionVariable"/> reaches, on which its user may create and drop
/// databases. The provider starts no server. It connects to the database that string names only to
/// create, copy and drop the databases it makes.
/// </summary>
/// <remarks>
/// <para>
/// <b>Names.</b> Every database is named <c>alexandria_harness_</c>, the server's time when this
/// process first used the server (UTC, to the second), a random run number and a number within the
/// run, so that no other run, on this machine or another, can collide with it; and it carries a
/// comment saying it was made here.
/// </para>
/// <para>
/// <b>Making, copying, dropping.</b> A new database is <c>CREATE DATABASE</c> from the server's default
/// template, as a site's own database would be; the product makes its schema. A snapshot is
/// <c>CREATE DATABASE ... TEMPLATE</c> of the database, and a restore the same of the snapshot. A
/// template copy fails while any other session is connected to the template, and the product pools its
/// connections as a site does, so idle ones stay open between actions (engine.md, "For P0-19"). Every
/// client names the connection strings it uses (<see cref="SiteDatabase.ConnectsWith"/>), and before a
/// copy the provider closes the idle connections of each of those pools; the engine takes a backup
/// between actions, when none is in use. Disposing a database closes them too and drops it with
/// <c>WITH (FORCE)</c>, which ends any session still on it.
/// </para>
/// <para>
/// <b>Dropping in the background.</b> Every <c>DROP DATABASE</c> waits for a checkpoint of the whole
/// server, which under a run's load took half a minute on Docker Desktop: a world that waited for its
/// drops held its test, and the run with it. So disposing a database closes its connections and hands
/// the drop to one task of the process, which drops what it is handed in batches, each batch sharing
/// one checkpoint, and the world goes on. A drop that fails is not lost: the next database asked of the
/// server, and <see cref="Settled"/>, throw it. When the process exits normally it waits for the drops
/// still to be made.
/// </para>
/// <para>
/// <b>Leftovers.</b> A run that is killed drops nothing. The first time a process uses a server, the
/// provider drops every database whose name has the form above, whose time is more than
/// <see cref="LeftoverAge"/> before the server's time now, and whose comment is this provider's: nothing
/// it did not make, and nothing a run still going could be using. What a process still holds when it
/// exits normally is dropped then.
/// </para>
/// <para>
/// <b>Connections.</b> Pooling is not turned off: a new connection for every read and transaction
/// leaves a socket in TIME_WAIT each time, and a run of the suite exhausts the client's ephemeral ports
/// (found on Windows, where they are held for two minutes). An idle pooled connection is closed after
/// <see cref="IdleLifetimeSeconds"/>, so that only the worlds being run hold sessions, and a database's
/// pools are closed when it is dropped; the image's default <c>max_connections</c> of 100 is then
/// enough for a run of every test assembly at once.
/// </para>
/// </remarks>
public sealed partial class PostgreSqlDatabaseProvider : ISiteDatabaseProvider
{
    /// <summary>The environment variable that holds the connection string (decision 7).</summary>
    public const string ConnectionVariable = "ALEXANDRIA_TEST_POSTGRES";

    /// <summary>How every database this provider makes is named at the start.</summary>
    public const string NamePrefix = "alexandria_harness_";

    /// <summary>The comment every database this provider makes carries.</summary>
    public const string Marker = "Made by the Alexandria test harness; dropped with its world.";

    /// <summary>How old a database of an earlier run must be before it is taken as left over.</summary>
    public static readonly TimeSpan LeftoverAge = TimeSpan.FromHours(6);

    /// <summary>How long a pooled connection of a site may stay idle before it is closed.</summary>
    public const int IdleLifetimeSeconds = 10;

    private static readonly ConcurrentDictionary<string, Lazy<Task<Server>>> s_servers = new(StringComparer.Ordinal);

    private readonly string _connectionString;

    /// <summary>A provider on the server that <paramref name="connectionString"/> reaches.</summary>
    public PostgreSqlDatabaseProvider(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
    }

    /// <summary>
    /// The provider on the server <see cref="ConnectionVariable"/> names. When it is not set, this fails at
    /// once with a message that says what to set: a run that asked for PostgreSQL never runs on anything else.
    /// </summary>
    public static PostgreSqlDatabaseProvider FromEnvironment() => From(Environment.GetEnvironmentVariable(ConnectionVariable));

    /// <summary>
    /// The provider on the server <paramref name="connectionString"/> reaches, as if
    /// <see cref="ConnectionVariable"/> held it; null or blank fails as <see cref="FromEnvironment"/> does.
    /// Nothing connects to the server until a database is first asked for.
    /// </summary>
    public static PostgreSqlDatabaseProvider From(string? connectionString) =>
        !string.IsNullOrWhiteSpace(connectionString)
            ? new PostgreSqlDatabaseProvider(connectionString)
            : throw new InvalidOperationException(
                $"PostgreSQL was asked for, but {ConnectionVariable} is not set. Set it to the connection string of a "
                + "PostgreSQL server on which the user may create and drop databases, for example "
                + $"{ConnectionVariable}=\"Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=...\".");

    public string Name => SiteDatabase.PostgreSql;

    public bool RunsWritersConcurrently => true;

    public async Task<SiteDatabase> Create()
    {
        var server = await ServerOf(_connectionString);
        return await server.CreateDatabase(template: null);
    }

    public async Task<DatabaseSnapshot> Snapshot(SiteDatabase database)
    {
        var source = Require(database);
        source.CloseIdleConnections();
        return new PostgreSqlSnapshot(await source.Server.CreateDatabase(template: source.DatabaseName));
    }

    public async Task<SiteDatabase> Restore(DatabaseSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot is not PostgreSqlSnapshot copy)
        {
            throw new ArgumentException("The snapshot was not taken by this provider.", nameof(snapshot));
        }

        return await copy.Copy.Server.CreateDatabase(template: copy.Copy.DatabaseName);
    }

    /// <summary>
    /// The names of the databases this process has made on the server and not yet dropped, for a
    /// test that shows a world drops what it made.
    /// </summary>
    public async Task<IReadOnlyList<string>> Held() => (await ServerOf(_connectionString)).Held();

    /// <summary>
    /// Waits until every database this process disposed on the server has been dropped, and throws the
    /// first drop that failed, if any did.
    /// </summary>
    public async Task Settled() => await (await ServerOf(_connectionString)).Settled();

    /// <summary>Whether a database of that name exists on the server.</summary>
    public async Task<bool> Exists(string databaseName) => await (await ServerOf(_connectionString)).Exists(databaseName);

    /// <summary>
    /// Whether <paramref name="name"/> is the name of a database this provider made, and the server time
    /// its run started. Exposed for the provider's own tests.
    /// </summary>
    public static bool TryParseName(string name, out DateTimeOffset runStarted)
    {
        runStarted = default;
        var match = NameRegex().Match(name ?? string.Empty);
        return match.Success && DateTimeOffset.TryParseExact(
            match.Groups["stamp"].Value, StampFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out runStarted);
    }

    /// <summary>
    /// Whether a database of an earlier run is left over: its name has this provider's form, its run
    /// started more than <see cref="LeftoverAge"/> before <paramref name="serverNow"/>, and its comment is
    /// this provider's.
    /// </summary>
    public static bool IsLeftover(string name, string? comment, DateTimeOffset serverNow) =>
        TryParseName(name, out var started)
        && serverNow - started > LeftoverAge
        && string.Equals(comment, Marker, StringComparison.Ordinal);

    private const string StampFormat = "yyyyMMddHHmmss";

    [GeneratedRegex(@"^alexandria_harness_(?<stamp>\d{14})_[0-9a-f]{8}_\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex NameRegex();

    private static Task<Server> ServerOf(string connectionString) =>
        s_servers.GetOrAdd(connectionString, c => new Lazy<Task<Server>>(() => Server.Open(c))).Value;

    private static PostgreSqlDatabase Require(SiteDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);
        return database as PostgreSqlDatabase
            ?? throw new ArgumentException("The database was not created by this provider.", nameof(database));
    }

    /// <summary>One server as this process uses it: its administration connections, its run and what it holds.</summary>
    private sealed class Server
    {
        /// <summary>The most drops made at once, sharing one checkpoint, each on a connection of its own.</summary>
        private const int DropsAtOnce = 12;

        private readonly NpgsqlDataSource _administration;
        private readonly NpgsqlDataSource _dropping;
        private readonly NpgsqlConnectionStringBuilder _siteConnection;
        private readonly string _run;
        private readonly ConcurrentDictionary<string, byte> _held = new(StringComparer.Ordinal);
        private readonly Channel<string> _toDrop = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
        private readonly ConcurrentQueue<Exception> _dropFailures = new();
        private readonly Task _dropper;
        private long _lastNumber;
        private long _dropsPending;

        private Server(NpgsqlDataSource administration, NpgsqlDataSource dropping, NpgsqlConnectionStringBuilder siteConnection, string run)
        {
            _administration = administration;
            _dropping = dropping;
            _siteConnection = siteConnection;
            _run = run;
            _dropper = Task.Run(DropWhatIsHanded);
        }

        public static async Task<Server> Open(string connectionString)
        {
            var administration = new NpgsqlConnectionStringBuilder(connectionString)
            {
                // Connections to the database the string names, to make databases and to ask about them;
                // under a run's load a statement can wait long, and so can a request for a connection.
                Pooling = true,
                MaxPoolSize = 4,
                ConnectionIdleLifetime = IdleLifetimeSeconds,
                Timeout = 300,
                CommandTimeout = 300,
            };
            var dataSource = NpgsqlDataSource.Create(administration.ConnectionString);
            var dropping = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(administration.ConnectionString)
            {
                // The drops, each of which waits for a checkpoint.
                MaxPoolSize = DropsAtOnce,
            }.ConnectionString);
            try
            {
                DateTimeOffset now;
                await using (var command = dataSource.CreateCommand("SELECT now()"))
                {
                    now = new DateTimeOffset((DateTime)(await command.ExecuteScalarAsync())!, TimeSpan.Zero);
                }

                var run = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{now.UtcDateTime.ToString(StampFormat, CultureInfo.InvariantCulture)}_{Random.Shared.Next():x8}");
                var site = new NpgsqlConnectionStringBuilder(connectionString)
                {
                    // See the remarks of the provider.
                    Pooling = true,
                    ConnectionIdleLifetime = IdleLifetimeSeconds,
                    ConnectionPruningInterval = Math.Min(5, IdleLifetimeSeconds),
                };
                await DropLeftovers(dataSource, dropping, now);
                var server = new Server(dataSource, dropping, site, run);
                AppDomain.CurrentDomain.ProcessExit += (_, _) => server.DropHeldOnExit();
                return server;
            }
            catch
            {
                await dataSource.DisposeAsync();
                await dropping.DisposeAsync();
                throw;
            }
        }

        public IReadOnlyList<string> Held() => [.. _held.Keys.Order(StringComparer.Ordinal)];

        public async Task<PostgreSqlDatabase> CreateDatabase(string? template)
        {
            ThrowAFailedDrop();
            var name = string.Create(
                CultureInfo.InvariantCulture, $"{NamePrefix}{_run}_{Interlocked.Increment(ref _lastNumber)}");
            var create = template is null
                ? $"CREATE DATABASE \"{name}\""
                : $"CREATE DATABASE \"{name}\" TEMPLATE \"{template}\"";
            try
            {
                await Execute(create);
            }
            catch (PostgresException e) when (template is not null && e.SqlState == PostgresErrorCodes.ObjectInUse)
            {
                throw new InvalidOperationException(
                    $"The database {template} could not be copied because sessions are connected to it: a snapshot is taken "
                    + "between actions, when no instance has a connection in use; a client that connects with a string it did "
                    + "not name (SiteDatabase.ConnectsWith) keeps its idle connections open.",
                    e);
            }

            _held[name] = 0;
            try
            {
                await Execute($"COMMENT ON DATABASE \"{name}\" IS '{Marker}'");
            }
            catch
            {
                await DropNow(name);
                throw;
            }

            var connection = new NpgsqlConnectionStringBuilder(_siteConnection.ConnectionString) { Database = name };
            return new PostgreSqlDatabase(this, name, connection.ConnectionString);
        }

        /// <summary>Hands a database to the task that drops them; it stays held until it is dropped.</summary>
        public void Drop(string name)
        {
            Interlocked.Increment(ref _dropsPending);
            if (!_toDrop.Writer.TryWrite(name))
            {
                Interlocked.Decrement(ref _dropsPending);
                throw new InvalidOperationException($"The database {name} cannot be dropped: the process is exiting.");
            }
        }

        public async Task Settled()
        {
            while (Interlocked.Read(ref _dropsPending) > 0)
            {
                await Task.Delay(50);
            }

            ThrowAFailedDrop();
        }

        private void ThrowAFailedDrop()
        {
            if (_dropFailures.TryDequeue(out var failure))
            {
                throw new InvalidOperationException("A database the harness disposed earlier could not be dropped.", failure);
            }
        }

        private async Task DropWhatIsHanded()
        {
            var batch = new List<string>(DropsAtOnce);
            while (await _toDrop.Reader.WaitToReadAsync())
            {
                batch.Clear();
                while (batch.Count < DropsAtOnce && _toDrop.Reader.TryRead(out var name))
                {
                    batch.Add(name);
                }

                await Task.WhenAll(batch.Select(async name =>
                {
                    try
                    {
                        await DropNow(name);
                    }
                    catch (Exception e)
                    {
                        _dropFailures.Enqueue(new InvalidOperationException($"Dropping the database {name} failed.", e));
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _dropsPending);
                    }
                }));
            }
        }

        private async Task DropNow(string name)
        {
            await using var command = _dropping.CreateCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
            await command.ExecuteNonQueryAsync();
            _held.TryRemove(name, out _);
        }

        public async Task<bool> Exists(string name)
        {
            await using var command = _administration.CreateCommand("SELECT count(*) FROM pg_database WHERE datname = $1");
            command.Parameters.Add(new NpgsqlParameter { Value = name });
            return (long)(await command.ExecuteScalarAsync())! > 0;
        }

        private static async Task DropLeftovers(NpgsqlDataSource administration, NpgsqlDataSource dropping, DateTimeOffset now)
        {
            var found = new List<(string Name, string? Comment)>();
            await using (var command = administration.CreateCommand(
                "SELECT datname, shobj_description(oid, 'pg_database') FROM pg_database WHERE starts_with(datname, $1)"))
            {
                command.Parameters.Add(new NpgsqlParameter { Value = NamePrefix });
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    found.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
                }
            }

            // Together, so that they share checkpoints.
            foreach (var chunk in found.Where(f => IsLeftover(f.Name, f.Comment, now)).Chunk(DropsAtOnce))
            {
                await Task.WhenAll(chunk.Select(async f =>
                {
                    await using var command = dropping.CreateCommand($"DROP DATABASE IF EXISTS \"{f.Name}\" WITH (FORCE)");
                    await command.ExecuteNonQueryAsync();
                }));
            }
        }

        /// <summary>
        /// Best effort, when the process exits normally: the drops still to be made are waited for, and what
        /// a test did not dispose is not left behind.
        /// </summary>
        private void DropHeldOnExit()
        {
            _toDrop.Writer.TryComplete();
            _dropper.Wait(TimeSpan.FromMinutes(2));
            foreach (var name in _held.Keys)
            {
                try
                {
                    using var command = _dropping.CreateCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
                    command.CommandTimeout = 5;
                    command.ExecuteNonQuery();
                }
                catch (NpgsqlException)
                {
                    // The sweep of a later run removes it once it is old enough.
                }
            }
        }

        private async Task Execute(string sql)
        {
            await using var command = _administration.CreateCommand(sql);
            await command.ExecuteNonQueryAsync();
        }
    }

    /// <summary>One database this provider made, dropped (in the background) when it is disposed.</summary>
    private sealed class PostgreSqlDatabase(Server server, string name, string connectionString) : SiteDatabase
    {
        private readonly ConcurrentDictionary<string, byte> _clients = new(StringComparer.Ordinal) { [connectionString] = 0 };
        private int _disposed;

        public Server Server { get; } = server;

        public string DatabaseName { get; } = name;

        public override string Provider => PostgreSql;

        public override string ConnectionString { get; } = connectionString;

        public override void ConnectsWith(string connectionString)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
            _clients[connectionString] = 0;
        }

        /// <summary>Closes the idle connections of every pool a client named; one in use is closed when it is returned.</summary>
        public void CloseIdleConnections()
        {
            foreach (var client in _clients.Keys)
            {
                using var connection = new NpgsqlConnection(client);
                NpgsqlConnection.ClearPool(connection);
            }
        }

        public override ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                CloseIdleConnections();
                Server.Drop(DatabaseName);
            }

            return ValueTask.CompletedTask;
        }

        public override string ToString() => $"{Provider} {DatabaseName}";
    }

    private sealed class PostgreSqlSnapshot(PostgreSqlDatabase copy) : DatabaseSnapshot
    {
        public PostgreSqlDatabase Copy { get; } = copy;

        public override ValueTask DisposeAsync() => Copy.DisposeAsync();
    }
}
