using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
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
/// template copy fails while any other session is connected to the template, so the connection strings
/// this provider gives the product turn pooling off: a connection is open only while the product reads
/// or writes, and the engine takes a backup between actions, when the instance has none open. Disposing
/// a database drops it with <c>WITH (FORCE)</c>, which ends any session still on it.
/// </para>
/// <para>
/// <b>Leftovers.</b> A run that is killed drops nothing. The first time a process uses a server, the
/// provider drops every database whose name has the form above, whose time is more than
/// <see cref="LeftoverAge"/> before the server's time now, and whose comment is this provider's: nothing
/// it did not make, and nothing a run still going could be using. What a process still holds when it
/// exits normally is dropped then.
/// </para>
/// <para>
/// <b>Connections.</b> Without pooling, the product holds a connection only for one read or one
/// transaction, so a world holds at most one for each action running (two in a race) and the
/// provider's own administration a few more; a run of every test assembly at once stays far below the
/// image's default <c>max_connections</c> of 100.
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
        private readonly NpgsqlDataSource _administration;
        private readonly NpgsqlConnectionStringBuilder _siteConnection;
        private readonly string _run;
        private readonly ConcurrentDictionary<string, byte> _held = new(StringComparer.Ordinal);
        private long _lastNumber;

        private Server(NpgsqlDataSource administration, NpgsqlConnectionStringBuilder siteConnection, string run)
        {
            _administration = administration;
            _siteConnection = siteConnection;
            _run = run;
        }

        public static async Task<Server> Open(string connectionString)
        {
            var administration = new NpgsqlConnectionStringBuilder(connectionString)
            {
                // A few connections to the database the string names, for CREATE and DROP DATABASE only.
                Pooling = true,
                MaxPoolSize = 4,
                CommandTimeout = 120,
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
                    // See the remarks of the provider: a template copy needs the source free of sessions.
                    Pooling = false,
                };
                var server = new Server(dataSource, site, run);
                await server.DropLeftovers(now);
                AppDomain.CurrentDomain.ProcessExit += (_, _) => server.DropHeldOnExit();
                return server;
            }
            catch
            {
                await dataSource.DisposeAsync();
                throw;
            }
        }

        public IReadOnlyList<string> Held() => [.. _held.Keys.Order(StringComparer.Ordinal)];

        public async Task<PostgreSqlDatabase> CreateDatabase(string? template)
        {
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
                    + "while no instance holds a connection (the provider's connection strings have no pool).",
                    e);
            }

            _held[name] = 0;
            try
            {
                await Execute($"COMMENT ON DATABASE \"{name}\" IS '{Marker}'");
            }
            catch
            {
                await Drop(name);
                throw;
            }

            var connection = new NpgsqlConnectionStringBuilder(_siteConnection.ConnectionString) { Database = name };
            return new PostgreSqlDatabase(this, name, connection.ConnectionString);
        }

        public async Task Drop(string name)
        {
            await Execute($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
            _held.TryRemove(name, out _);
        }

        public async Task<bool> Exists(string name)
        {
            await using var command = _administration.CreateCommand("SELECT count(*) FROM pg_database WHERE datname = $1");
            command.Parameters.Add(new NpgsqlParameter { Value = name });
            return (long)(await command.ExecuteScalarAsync())! > 0;
        }

        private async Task DropLeftovers(DateTimeOffset now)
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

            foreach (var (name, _) in found.Where(f => IsLeftover(f.Name, f.Comment, now)))
            {
                await Execute($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
            }
        }

        /// <summary>Best effort, when the process exits normally: what a test did not dispose is not left behind.</summary>
        private void DropHeldOnExit()
        {
            foreach (var name in _held.Keys)
            {
                try
                {
                    using var command = _administration.CreateCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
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

    /// <summary>One database this provider made, dropped when it is disposed.</summary>
    private sealed class PostgreSqlDatabase(Server server, string name, string connectionString) : SiteDatabase
    {
        private int _disposed;

        public Server Server { get; } = server;

        public string DatabaseName { get; } = name;

        public override string Provider => PostgreSql;

        public override string ConnectionString { get; } = connectionString;

        public override async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                await Server.Drop(DatabaseName);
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
