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
/// create, copy, empty and drop the databases it makes.
/// </summary>
/// <remarks>
/// <para>
/// <b>Names.</b> Every database is named <c>alexandria_harness_</c>, the server's time when this
/// process first used the server (UTC, to the second), a random run number and a number within the
/// run, so that no other run, on this machine or another, can collide with it; and it carries a
/// comment saying it was made here.
/// </para>
/// <para>
/// <b>Making and copying.</b> A new database is <c>CREATE DATABASE</c> from the server's default
/// template, as a site's own database would be; the product makes its schema. A snapshot is
/// <c>CREATE DATABASE ... TEMPLATE</c> of the database, and a restore the same of the snapshot. A
/// template copy fails while any other session is connected to the template, and the product pools its
/// connections as a site does, so idle ones stay open between actions (engine.md, "For P0-19"). Every
/// client names the connection strings it uses (<see cref="SiteDatabase.ConnectsWith"/>), and before a
/// copy the provider closes the idle connections of each of those pools; the engine takes a backup
/// between actions, when none is in use.
/// </para>
/// <para>
/// <b>Disposing: emptied at once, dropped when the process ends.</b> Every <c>DROP DATABASE</c> waits for
/// a checkpoint of the whole server. Under a run's load one took half a minute on Docker Desktop, and
/// even six hundred drops made thirty-two at a time took three and a half minutes: a run that dropped
/// each database as its world ended spent most of its time waiting for checkpoints. So disposing a
/// database closes its pools, ends any session still on it, and empties it (its schema dropped and
/// made again, its own settings reset), which needs no checkpoint; the next new database this process
/// asks for is that one, as empty as a new one. A failure there is thrown to the disposer, and the
/// database is not used again. Copies (snapshots and restores) are always new databases, so the free
/// ones grow with them: a whole run of the suite made about a thousand, some eight gigabytes. Beyond
/// <see cref="FreeKept"/>, a guard on the server's disk, a disposed database is not emptied but dropped,
/// by one task of the process that drops in batches sharing a checkpoint, and the disposer does not wait
/// for it (a drop that fails is thrown by the next database asked for). The guard is set above what a
/// run makes: drops made during a run on Docker Desktop backed up behind checkpoints for minutes, and
/// the ports of the connections that waited ran out. When the process exits normally it waits for those
/// drops and drops every database it made, many at once.
/// </para>
/// <para>
/// <b>Leftovers.</b> A run that is killed drops nothing. The first time a process uses a server, the
/// provider drops every database whose name has the form above, whose time is more than
/// <see cref="LeftoverAge"/> before the server's time now, and whose comment is this provider's: nothing
/// it did not make, and nothing a run still going could be using.
/// </para>
/// <para>
/// <b>Connections.</b> Pooling is not turned off: a new connection for every read and transaction
/// leaves a socket in TIME_WAIT each time, and a run of the suite exhausted the client's ephemeral ports
/// (on Windows, which holds them for two minutes). An idle pooled connection is closed after
/// <see cref="IdleLifetimeSeconds"/>, so that only the worlds being run hold sessions, and a database's
/// pools are closed when it is disposed; the image's default <c>max_connections</c> of 100 is then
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
    public const string Marker = "Made by the Alexandria test harness; dropped when its run ends.";

    /// <summary>How old a database of an earlier run must be before it is taken as left over.</summary>
    public static readonly TimeSpan LeftoverAge = TimeSpan.FromHours(6);

    /// <summary>How long a pooled connection of a site may stay idle before it is closed.</summary>
    public const int IdleLifetimeSeconds = 5;

    /// <summary>The most emptied databases a process keeps for its next new ones; a disposed database beyond them is dropped.</summary>
    public const int FreeKept = 2048;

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

    public async Task<SiteDatabase> Create() => await (await ServerOf(_connectionString)).NewDatabase();

    public async Task<DatabaseSnapshot> Snapshot(SiteDatabase database)
    {
        var source = Require(database);
        source.CloseIdleConnections();
        return new PostgreSqlSnapshot(await source.Server.CopyOf(source.DatabaseName));
    }

    public async Task<SiteDatabase> Restore(DatabaseSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot is not PostgreSqlSnapshot copy)
        {
            throw new ArgumentException("The snapshot was not taken by this provider.", nameof(snapshot));
        }

        return await copy.Copy.Server.CopyOf(copy.Copy.DatabaseName);
    }

    /// <summary>The names of the databases this process has made on the server that are in use now.</summary>
    public async Task<IReadOnlyList<string>> InUse() => (await ServerOf(_connectionString)).InUse();

    /// <summary>The names of the databases this process has made on the server that are empty and free for the next new one.</summary>
    public async Task<IReadOnlyList<string>> Free() => (await ServerOf(_connectionString)).Free();

    /// <summary>How many tables a database holds, outside the server's own schemas; null when there is no such database.</summary>
    public async Task<long?> Tables(string databaseName) => await (await ServerOf(_connectionString)).Tables(databaseName);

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

    private static string Quoted(string name) => "\"" + name + "\"";

    /// <summary>One server as this process uses it: its administration connections, its run and its databases.</summary>
    private sealed class Server
    {
        /// <summary>The most drops made at once, sharing checkpoints; the administration pool has a few connections more, to make databases meanwhile.</summary>
        private const int DropsAtOnce = 8;

        private readonly NpgsqlDataSource _administration;
        private readonly NpgsqlConnectionStringBuilder _siteConnection;
        private readonly string _run;
        private readonly ConcurrentDictionary<string, byte> _inUse = new(StringComparer.Ordinal);
        private readonly ConcurrentQueue<string> _free = new();
        private readonly ConcurrentDictionary<string, byte> _made = new(StringComparer.Ordinal);
        private readonly Channel<string> _toDrop = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
        private readonly ConcurrentQueue<Exception> _dropFailures = new();
        private readonly Task _dropper;
        private long _lastNumber;

        private Server(NpgsqlDataSource administration, NpgsqlConnectionStringBuilder siteConnection, string run)
        {
            _administration = administration;
            _siteConnection = siteConnection;
            _run = run;
            _dropper = Task.Run(DropWhatIsHanded);
        }

        public static async Task<Server> Open(string connectionString)
        {
            var administration = new NpgsqlConnectionStringBuilder(connectionString)
            {
                // Connections to the database the string names, to make, copy, empty and drop databases
                // and to ask about them. Under a run's load a statement can wait long, and so can a
                // request for one of these connections: both waits are generous.
                Pooling = true,
                MaxPoolSize = DropsAtOnce + 4,
                ConnectionIdleLifetime = IdleLifetimeSeconds,
                ConnectionPruningInterval = 1,
                Timeout = 300,
                CommandTimeout = 300,
            };
            var dataSource = NpgsqlDataSource.Create(administration.ConnectionString);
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
                    ConnectionPruningInterval = 1,
                };
                var server = new Server(dataSource, site, run);
                await server.DropAll(await server.Leftovers(now));
                AppDomain.CurrentDomain.ProcessExit += (_, _) => server.DropAllOnExit();
                return server;
            }
            catch
            {
                await dataSource.DisposeAsync();
                throw;
            }
        }

        public IReadOnlyList<string> InUse() => [.. _inUse.Keys.Order(StringComparer.Ordinal)];

        public IReadOnlyList<string> Free() => [.. _free.Order(StringComparer.Ordinal)];

        /// <summary>An empty database: one emptied after an earlier world if there is one, otherwise a new one.</summary>
        public async Task<PostgreSqlDatabase> NewDatabase()
        {
            if (_dropFailures.TryDequeue(out var failure))
            {
                throw new InvalidOperationException("A database the harness disposed earlier could not be dropped.", failure);
            }

            if (_free.TryDequeue(out var free))
            {
                return Hand(free);
            }

            return await Make(template: null);
        }

        /// <summary>A new database holding what <paramref name="template"/> holds now.</summary>
        public async Task<PostgreSqlDatabase> CopyOf(string template)
        {
            try
            {
                return await Make(template);
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ObjectInUse)
            {
                throw new InvalidOperationException(
                    $"The database {template} could not be copied because sessions are connected to it: a snapshot is taken "
                    + "between actions, when no instance has a connection in use; a client that connects with a string it did "
                    + "not name (SiteDatabase.ConnectsWith) keeps its idle connections open.",
                    e);
            }
        }

        /// <summary>
        /// Ends every session on the database, empties it and makes it the next new database. A database
        /// that cannot be emptied is not used again; it is dropped when the process ends.
        /// </summary>
        public async Task Release(string name)
        {
            _inUse.TryRemove(name, out _);
            if (_free.Count >= FreeKept && _toDrop.Writer.TryWrite(name))
            {
                return;
            }

            await Execute($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{name}' AND pid <> pg_backend_pid()");
            await Execute($"ALTER DATABASE {Quoted(name)} RESET ALL");
            var connection = new NpgsqlConnectionStringBuilder(_siteConnection.ConnectionString) { Database = name, Pooling = false };
            await using (var session = new NpgsqlConnection(connection.ConnectionString))
            {
                await session.OpenAsync();
                await using var command = new NpgsqlCommand(
                    """
                    DO $$
                    DECLARE s name;
                    BEGIN
                      FOR s IN SELECT nspname FROM pg_namespace
                               WHERE nspname NOT LIKE 'pg\_%' AND nspname <> 'information_schema'
                      LOOP
                        EXECUTE format('DROP SCHEMA %I CASCADE', s);
                      END LOOP;
                    END $$;
                    CREATE SCHEMA public AUTHORIZATION pg_database_owner;
                    GRANT USAGE ON SCHEMA public TO PUBLIC;
                    COMMENT ON SCHEMA public IS 'standard public schema';
                    """,
                    session);
                await command.ExecuteNonQueryAsync();
            }

            _free.Enqueue(name);
        }

        public async Task<long?> Tables(string name)
        {
            await using (var exists = _administration.CreateCommand($"SELECT count(*) FROM pg_database WHERE datname = '{name}'"))
            {
                if ((long)(await exists.ExecuteScalarAsync())! == 0)
                {
                    return null;
                }
            }

            var connection = new NpgsqlConnectionStringBuilder(_siteConnection.ConnectionString) { Database = name, Pooling = false };
            await using var session = new NpgsqlConnection(connection.ConnectionString);
            await session.OpenAsync();
            await using var command = new NpgsqlCommand(
                "SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace "
                + "WHERE c.relkind = 'r' AND n.nspname NOT LIKE 'pg\\_%' AND n.nspname <> 'information_schema'",
                session);
            return (long)(await command.ExecuteScalarAsync())!;
        }

        private async Task<PostgreSqlDatabase> Make(string? template)
        {
            var name = string.Create(
                CultureInfo.InvariantCulture, $"{NamePrefix}{_run}_{Interlocked.Increment(ref _lastNumber)}");
            await Execute(template is null
                ? $"CREATE DATABASE {Quoted(name)}"
                : $"CREATE DATABASE {Quoted(name)} TEMPLATE {Quoted(template)}");
            _made[name] = 0;
            await Execute($"COMMENT ON DATABASE {Quoted(name)} IS '{Marker}'");
            return Hand(name);
        }

        private PostgreSqlDatabase Hand(string name)
        {
            _inUse[name] = 0;
            var connection = new NpgsqlConnectionStringBuilder(_siteConnection.ConnectionString) { Database = name };
            return new PostgreSqlDatabase(this, name, connection.ConnectionString);
        }

        private async Task<IReadOnlyList<string>> Leftovers(DateTimeOffset now)
        {
            var found = new List<(string Name, string? Comment)>();
            await using (var command = _administration.CreateCommand(
                "SELECT datname, shobj_description(oid, 'pg_database') FROM pg_database WHERE starts_with(datname, $1)"))
            {
                command.Parameters.Add(new NpgsqlParameter { Value = NamePrefix });
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    found.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
                }
            }

            return [.. found.Where(f => IsLeftover(f.Name, f.Comment, now)).Select(f => f.Name)];
        }

        /// <summary>Drops what <see cref="Release"/> hands over, in batches that share a checkpoint.</summary>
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

                try
                {
                    await DropAll(batch);
                    foreach (var name in batch)
                    {
                        _made.TryRemove(name, out _);
                    }
                }
                catch (Exception e)
                {
                    _dropFailures.Enqueue(e);
                }
            }
        }

        /// <summary>Drops databases many at once, so that they share the checkpoints each drop waits for.</summary>
        private async Task DropAll(IReadOnlyList<string> names)
        {
            foreach (var chunk in names.Chunk(DropsAtOnce))
            {
                await Task.WhenAll(chunk.Select(async name =>
                {
                    // A drop waits for a checkpoint, for as long as the server takes to make one.
                    await using var command = _administration.CreateCommand($"DROP DATABASE IF EXISTS {Quoted(name)} WITH (FORCE)");
                    command.CommandTimeout = 0;
                    await command.ExecuteNonQueryAsync();
                }));
            }
        }

        /// <summary>
        /// Best effort, when the process exits normally: every database this process made is dropped. What is
        /// left, if the process is killed or this fails, is a leftover for the sweep of a later run.
        /// </summary>
        private void DropAllOnExit()
        {
            try
            {
                _toDrop.Writer.TryComplete();
                _dropper.Wait(TimeSpan.FromMinutes(2));
                DropAll([.. _made.Keys]).Wait(TimeSpan.FromMinutes(5));
            }
            catch (AggregateException)
            {
                // The sweep of a later run removes what is left once it is old enough.
            }
        }

        private async Task Execute(string sql)
        {
            await using var command = _administration.CreateCommand(sql);
            await command.ExecuteNonQueryAsync();
        }
    }

    /// <summary>One database this provider made, emptied and freed for the next new one when it is disposed.</summary>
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

        public override async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                CloseIdleConnections();
                await Server.Release(DatabaseName);
            }
        }

        public override string ToString() => $"{Provider} {DatabaseName}";
    }

    private sealed class PostgreSqlSnapshot(PostgreSqlDatabase copy) : DatabaseSnapshot
    {
        public PostgreSqlDatabase Copy { get; } = copy;

        public override ValueTask DisposeAsync() => Copy.DisposeAsync();
    }
}
