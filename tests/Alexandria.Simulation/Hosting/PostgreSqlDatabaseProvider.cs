using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Npgsql;
using Xunit;

namespace Alexandria.Simulation.Hosting;

/// <summary>
/// PostgreSQL (decision 7): each database is a database of its own on the server that the connection
/// string in <see cref="ConnectionVariable"/> reaches, on which its user may create and drop
/// databases. The provider starts no server. It connects to the database that string names only to
/// create, copy, empty, rename and drop the databases it makes, and to say that its run is alive.
/// </summary>
/// <remarks>
/// <para>
/// <b>Runs and names.</b> A process's first use of a server begins a run, named <c>alexandria_harness_</c>,
/// the server's time then (UTC, to the second) and a random number. The run holds one session for as long
/// as the process lives, whose application name is the run's name: that session is what says the run is
/// alive. Every database is named after its run and a number within it, so that no other run can collide
/// with it, and carries a comment saying the harness made it.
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
/// <b>Disposing: emptied and renamed, never dropped by its own run.</b> Every <c>DROP DATABASE</c> waits
/// for a checkpoint of the whole server, which under a run's load took from one to eleven minutes. So
/// disposing a database closes its pools, ends any session still on it, empties it (its schemas dropped
/// and made again, its own settings reset), and renames it to a new name of its run, so that a client
/// still holding the old connection string reaches nothing, as after a drop. The next new database the
/// process asks for is that one. A failure there is thrown to the disposer, and the database is not used
/// again. Copies are always new databases, so a whole run makes about a thousand.
/// </para>
/// <para>
/// <b>Leftovers, by liveness.</b> Nothing is done at the process's exit: the test runner gives a process
/// about ten seconds to end, and drops there failed every run. A run's databases are dropped by a later
/// run instead: at its first contact with a server, a process starts, in the background, the drop of every
/// database whose name has the provider's form, whose comment is the provider's (or missing, for one made
/// by a process killed before it could mark it), and whose run holds no session. No test waits for it,
/// and nothing a live run uses, or that the provider did not make, is touched.
/// </para>
/// <para>
/// <b>Connections.</b> Pooling is kept: a new connection for every read and transaction left a socket in
/// TIME_WAIT each time and ran the client out of ephemeral ports. What a run may open is bounded by the
/// server's own limit, not by the machine: each pool a site's database is reached by holds at most
/// <see cref="SitePoolSize"/> connections, a test is taken to use up to <see cref="DatabasesPerTest"/> such
/// databases at once, and a test is admitted, at its first database, only while every admitted test of the
/// run fits in the run's share of the server's connections (its limit, less the reserved ones, less what
/// other clients hold, shared among the harness's live runs). A test waits for room, never while it holds
/// a database; where not even one test fits, the first database fails at once and says why.
/// </para>
/// </remarks>
public sealed partial class PostgreSqlDatabaseProvider : ISiteDatabaseProvider
{
    /// <summary>The environment variable that holds the connection string (decision 7).</summary>
    public const string ConnectionVariable = "ALEXANDRIA_TEST_POSTGRES";

    /// <summary>How every run and every database this provider makes is named at the start.</summary>
    public const string NamePrefix = "alexandria_harness_";

    /// <summary>The comment every database this provider makes carries.</summary>
    public const string Marker = "Made by the Alexandria test harness; dropped by a later run once its own has ended.";

    /// <summary>How long a pooled connection of a site may stay idle before it is closed.</summary>
    public const int IdleLifetimeSeconds = 5;

    /// <summary>The most connections each pool of a site's database holds (the product keeps one for writers and one for readers).</summary>
    public const int SitePoolSize = 2;

    /// <summary>How many sites' databases a test is taken to hold connections to at once (two sites and a restored instance).</summary>
    public const int DatabasesPerTest = 3;

    /// <summary>The connections a test is taken to need at most.</summary>
    public const int ConnectionsPerTest = DatabasesPerTest * 2 * SitePoolSize;

    /// <summary>The connections a run holds itself: its session of liveness and its pool for making and dropping databases.</summary>
    public const int ConnectionsPerRun = 1 + AdministrationPoolSize;

    private const int AdministrationPoolSize = 8;

    private static readonly ConcurrentDictionary<string, Lazy<Task<Server>>> s_servers = new(StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<string, Func<Task>> s_betweenSweepReads = new(StringComparer.Ordinal);

    private readonly string _connectionString;
    private readonly RunBounds _bounds;
    private readonly Func<object>? _owner;

    /// <summary>A provider on the server that <paramref name="connectionString"/> reaches.</summary>
    public PostgreSqlDatabaseProvider(string connectionString)
        : this(connectionString, RunBounds.Default, owner: null)
    {
    }

    /// <summary>
    /// For the provider's own tests: a provider whose run, if this provider is the first to reach the server
    /// <paramref name="connectionString"/> names, keeps <paramref name="bounds"/>, and which takes the test a
    /// database is made for from <paramref name="owner"/> rather than from the test that runs.
    /// </summary>
    public PostgreSqlDatabaseProvider(string connectionString, RunBounds bounds, Func<object>? owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(bounds);
        _connectionString = connectionString;
        _bounds = bounds;
        _owner = owner;
    }

    /// <summary>
    /// The bounds a run keeps (<see cref="RunAdmission"/>): how long it may go without progress while a test
    /// waits before it is judged stalled; how long a test may hold databases to which it sends nothing while
    /// another waits before they are taken back; and, for the provider's own tests, how many tests it admits
    /// at once in place of its share of the server.
    /// </summary>
    public sealed record RunBounds(TimeSpan NoProgress, TimeSpan Idle, int? Capacity = null)
    {
        public static RunBounds Default { get; } = new(RunAdmission.DefaultNoProgressBound, RunAdmission.DefaultIdleBound);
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

    public async Task<SiteDatabase> Create() => await (await ServerOf(_connectionString)).NewDatabase(Owner());

    public async Task<DatabaseSnapshot> Snapshot(SiteDatabase database)
    {
        var source = Require(database);
        source.CloseIdleConnections();
        return new PostgreSqlSnapshot(await source.Server.CopyOf(source.DatabaseName, Owner()));
    }

    public async Task<SiteDatabase> Restore(DatabaseSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot is not PostgreSqlSnapshot copy)
        {
            throw new ArgumentException("The snapshot was not taken by this provider.", nameof(snapshot));
        }

        return await copy.Copy.Server.CopyOf(copy.Copy.DatabaseName, Owner());
    }

    /// <summary>
    /// The database is renamed aside, a copy of the snapshot is made under its name, so that its
    /// connection string reaches the copy, and the one set aside is emptied and freed for the next new
    /// database, as a released one is. A copy that fails puts the name back on the database set aside.
    /// </summary>
    public async Task PutBack(SiteDatabase database, DatabaseSnapshot snapshot)
    {
        var target = Require(database);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot is not PostgreSqlSnapshot copy)
        {
            throw new ArgumentException("The snapshot was not taken by this provider.", nameof(snapshot));
        }

        target.CloseIdleConnections();
        await target.Server.PutBack(target.DatabaseName, copy.Copy.DatabaseName);
    }

    public async Task<string?> DescribeSessions(IReadOnlyCollection<int> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        return sessions.Count == 0 ? null : await (await ServerOf(_connectionString)).DescribeSessions(sessions);
    }

    /// <summary>
    /// Ends this process's run on the server before the process ends: its session of liveness is closed,
    /// so that its databases are a later run's to drop. For a test that makes a run of its own; the run of
    /// a test process ends with the process.
    /// </summary>
    public async Task EndRun()
    {
        if (s_servers.TryRemove(_connectionString, out var server))
        {
            await (await server.Value).End();
        }
    }

    /// <summary>
    /// For the provider's own tests: the sweep that the first contact with the server
    /// <paramref name="connectionString"/> reaches begins awaits <paramref name="between"/> between its two reads (the
    /// list of the harness's databases, then the runs that are alive), so that a test can begin a run inside that
    /// window. Used once.
    /// </summary>
    public static void PauseSweepBetweenItsReads(string connectionString, Func<Task> between) =>
        s_betweenSweepReads[connectionString] = between;

    /// <summary>The name of this process's run on the server.</summary>
    public async Task<string> Run() => (await ServerOf(_connectionString)).RunName;

    /// <summary>The sweep of earlier runs' databases this process began at its first contact; it completes when the sweep has.</summary>
    public async Task<SweepResult> Swept() => await (await ServerOf(_connectionString)).Sweep;

    /// <summary>The names of the databases this process has made on the server that are in use now.</summary>
    public async Task<IReadOnlyList<string>> InUse() => (await ServerOf(_connectionString)).InUse();

    /// <summary>The names of the databases this process has made on the server that are empty and free for the next new one.</summary>
    public async Task<IReadOnlyList<string>> Free() => (await ServerOf(_connectionString)).Free();

    /// <summary>How many tests the run may hold databases for at once now, from the server's limit; and how many it does.</summary>
    public async Task<(int Capacity, int Admitted)> Admission() => await (await ServerOf(_connectionString)).Admission();

    /// <summary>How many tables a database holds, outside the server's own schemas; null when there is no such database.</summary>
    public async Task<long?> Tables(string databaseName) => await (await ServerOf(_connectionString)).Tables(databaseName);

    /// <summary>Whether <paramref name="name"/> is the name of a database this provider made; if so, the name of its run.</summary>
    public static bool TryParseName(string name, out string run)
    {
        var match = NameRegex().Match(name ?? string.Empty);
        run = match.Success ? match.Groups["run"].Value : string.Empty;
        return match.Success;
    }

    /// <summary>
    /// Whether a database is left over by an ended run: its name has this provider's form, its comment is
    /// this provider's or missing, and its run is not among <paramref name="liveRuns"/> (the runs that hold
    /// a session).
    /// </summary>
    public static bool IsLeftover(string name, string? comment, IReadOnlySet<string> liveRuns)
    {
        ArgumentNullException.ThrowIfNull(liveRuns);
        return TryParseName(name, out var run)
            && (comment is null || string.Equals(comment, Marker, StringComparison.Ordinal))
            && !liveRuns.Contains(run);
    }

    /// <summary>
    /// How many tests a run may hold databases for at once: the server's limit, less its reserved
    /// connections and what clients other than the harness hold, shared among the harness's live runs,
    /// less what the run holds itself, in tests of <see cref="ConnectionsPerTest"/> connections.
    /// </summary>
    public static int Capacity(int maxConnections, int reserved, int otherClients, int liveRuns) =>
        (((maxConnections - reserved - otherClients) / Math.Max(1, liveRuns)) - ConnectionsPerRun) / ConnectionsPerTest;

    private const string StampFormat = "yyyyMMddHHmmss";

    [GeneratedRegex(@"^(?<run>alexandria_harness_\d{14}_[0-9a-f]{8})_\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex NameRegex();

    /// <summary>Why the run on the server was judged stalled, once it has been (<see cref="RunAdmission"/>); null before.</summary>
    public async Task<string?> Stalled() => (await ServerOf(_connectionString)).Stalled;

    /// <summary>The test a database is made for: databases of one test share its admission.</summary>
    private object Owner() => _owner?.Invoke() ?? TestContext.Current.Test ?? new object();

    private Task<Server> ServerOf(string connectionString) =>
        s_servers.GetOrAdd(connectionString, c => new Lazy<Task<Server>>(() => Server.Open(c, _bounds))).Value;

    private static PostgreSqlDatabase Require(SiteDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);
        return database as PostgreSqlDatabase
            ?? throw new ArgumentException("The database was not created by this provider.", nameof(database));
    }

    private static string Quoted(string name) => "\"" + name + "\"";

    /// <summary>What the sweep of earlier runs' databases found and did.</summary>
    public sealed record SweepResult(IReadOnlyList<string> Dropped, Exception? Failure);

    /// <summary>One server as this process uses it: its run, its administration connections and its databases.</summary>
    private sealed class Server
    {
        private const int DropsAtOnce = 8;

        private readonly NpgsqlDataSource _administration;
        private readonly NpgsqlConnection _liveness;
        private readonly NpgsqlConnectionStringBuilder _siteConnection;
        private readonly ConcurrentDictionary<string, byte> _inUse = new(StringComparer.Ordinal);
        private readonly ConcurrentQueue<string> _free = new();
        private readonly ConcurrentDictionary<string, PostgreSqlDatabase> _databases = new(StringComparer.Ordinal);
        private readonly RunAdmission _admission;
        private readonly int? _fixedCapacity;
        private readonly TimeSpan _idleBound;
        private DateTime _lastIdleLook;
        private readonly Lock _idleGate = new();
        private long _lastNumber;
        private (DateTime At, int Capacity, int Alone) _capacity;

        private readonly string _connectionString;

        private Server(
            NpgsqlDataSource administration, NpgsqlConnection liveness, NpgsqlConnectionStringBuilder siteConnection, string run, string connectionString, RunBounds bounds)
        {
            _connectionString = connectionString;
            _administration = administration;
            _liveness = liveness;
            _siteConnection = siteConnection;
            _admission = new RunAdmission(bounds.NoProgress, RunAdmission.DefaultLongestWait);
            _fixedCapacity = bounds.Capacity;
            _idleBound = bounds.Idle;
            RunName = run;
            Sweep = Task.Run(SweepEndedRuns);
        }

        public string RunName { get; }

        /// <summary>Why the run was judged stalled, once it has been; null before.</summary>
        public string? Stalled => _admission.Stalled;

        /// <summary>The databases in use that were made for <paramref name="owner"/>.</summary>
        public IReadOnlyList<PostgreSqlDatabase> HeldBy(object owner) =>
            [.. _databases.Values.Where(d => ReferenceEquals(d.Owner, owner)).OrderBy(d => d.DatabaseName, StringComparer.Ordinal)];

        /// <summary>The run's session of liveness, held open for the life of the process.</summary>
        public NpgsqlConnection Liveness => _liveness;

        public Task<SweepResult> Sweep { get; }

        public static async Task<Server> Open(string given, RunBounds bounds)
        {
            // Every connection of the run goes to the address of the host that answers (ServerAddress): a name
            // whose first address never answers would make each new connection wait for the operating system to
            // give up on it, about twenty-one seconds on Windows.
            var connectionString = await ServerAddress.Answering(given);
            var administration = new NpgsqlConnectionStringBuilder(connectionString)
            {
                // To make, copy, empty, rename and drop databases and to ask about them. Under a run's load a
                // statement can wait long, and so can a request for one of these connections.
                Pooling = true,
                MaxPoolSize = AdministrationPoolSize,
                ConnectionIdleLifetime = IdleLifetimeSeconds,
                ConnectionPruningInterval = 1,
                Timeout = 300,
                CommandTimeout = 300,
            };
            DateTime now;
            await using (var first = new NpgsqlConnection(administration.ConnectionString))
            {
                await first.OpenAsync();
                await using var command = new NpgsqlCommand("SELECT now()", first);
                now = (DateTime)(await command.ExecuteScalarAsync())!;
            }

            var run = string.Create(
                CultureInfo.InvariantCulture,
                $"{NamePrefix}{now.ToUniversalTime().ToString(StampFormat, CultureInfo.InvariantCulture)}_{Random.Shared.Next():x8}");
            administration.ApplicationName = run + " administration";

            // The run's session of liveness: open for the life of the process and never closed by it, so that
            // it ends with the process however the process ends. The keepalive keeps an idle session open.
            var liveness = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString)
            {
                Pooling = false,
                ApplicationName = run,
                KeepAlive = 30,
            }.ConnectionString);
            await liveness.OpenAsync();
            var site = new NpgsqlConnectionStringBuilder(connectionString)
            {
                // See the remarks of the provider.
                Pooling = true,
                MaxPoolSize = SitePoolSize,
                Timeout = 300,
                ConnectionIdleLifetime = IdleLifetimeSeconds,
                ConnectionPruningInterval = 1,
            };
            return new Server(NpgsqlDataSource.Create(administration.ConnectionString), liveness, site, run, given, bounds);
        }

        public IReadOnlyList<string> InUse() => [.. _inUse.Keys.Order(StringComparer.Ordinal)];

        public async Task End()
        {
            await Sweep;
            await _liveness.DisposeAsync();
            await _administration.DisposeAsync();
        }

        public IReadOnlyList<string> Free() => [.. _free.Order(StringComparer.Ordinal)];

        /// <summary>An empty database: one emptied after an earlier world if there is one, otherwise a new one.</summary>
        public async Task<PostgreSqlDatabase> NewDatabase(object owner)
        {
            await Admit(owner);
            try
            {
                return _free.TryDequeue(out var free) ? Hand(free, owner) : await Make(template: null, owner);
            }
            catch
            {
                Leave(owner);
                throw;
            }
        }

        /// <summary>A new database holding what <paramref name="template"/> holds now.</summary>
        public async Task<PostgreSqlDatabase> CopyOf(string template, object owner)
        {
            await Admit(owner);
            try
            {
                return await Make(template, owner);
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ObjectInUse)
            {
                Leave(owner);
                throw new InvalidOperationException(
                    $"The database {template} could not be copied because sessions are connected to it: a snapshot is taken "
                    + "between actions, when no instance has a connection in use; a client that connects with a string it did "
                    + "not name (SiteDatabase.ConnectsWith) keeps its idle connections open.",
                    e);
            }
            catch
            {
                Leave(owner);
                throw;
            }
        }

        /// <summary>
        /// Makes the database <paramref name="name"/> hold what <paramref name="template"/> holds now, under the
        /// same name: the database is renamed aside once every session on it has ended, a copy of the template is
        /// made under the name, and the one set aside is emptied and freed for the next new database.
        /// </summary>
        public async Task PutBack(string name, string template)
        {
            await Execute($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{name}' AND pid <> pg_backend_pid()");
            var aside = NextName();
            await Execute($"ALTER DATABASE {Quoted(name)} RENAME TO {Quoted(aside)}");
            try
            {
                await Execute($"CREATE DATABASE {Quoted(name)} TEMPLATE {Quoted(template)}");
            }
            catch
            {
                await Execute($"ALTER DATABASE {Quoted(aside)} RENAME TO {Quoted(name)}");
                throw;
            }

            await Execute($"COMMENT ON DATABASE {Quoted(name)} IS '{Marker}'");
            await Execute($"ALTER DATABASE {Quoted(aside)} RESET ALL");
            var connection = new NpgsqlConnectionStringBuilder(_siteConnection.ConnectionString) { Database = aside, Pooling = false };
            await using (var session = new NpgsqlConnection(connection.ConnectionString))
            {
                await session.OpenAsync();
                await using var command = new NpgsqlCommand(EmptySchemas, session);
                await command.ExecuteNonQueryAsync();
            }

            _free.Enqueue(aside);
        }

        /// <summary>
        /// Checks what was sent to the database, ends every session on it, empties it, renames it and makes it
        /// the next new database. A database that cannot be emptied is not used again; a later run drops it.
        /// What the check found is thrown after the database is freed.
        /// </summary>
        public async Task Release(
            string name, object owner, IReadOnlyCollection<string> statements, IReadOnlyCollection<string> beforeTheCounter, IReadOnlyCollection<string> underTheCounter)
        {
            _inUse.TryRemove(name, out _);
            _databases.TryRemove(name, out _);
            try
            {
                await Execute($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{name}' AND pid <> pg_backend_pid()");
                await Execute($"ALTER DATABASE {Quoted(name)} RESET ALL");
                IReadOnlyList<string> offences;
                IReadOnlyList<string> scans;
                var connection = new NpgsqlConnectionStringBuilder(_siteConnection.ConnectionString) { Database = name, Pooling = false };
                await using (var session = new NpgsqlConnection(connection.ConnectionString))
                {
                    await session.OpenAsync();
                    offences = statements.Count == 0 ? [] : SqlOrderingGuard.Offences(statements, await ColumnTypes(session));
                    scans = underTheCounter.Count == 0 ? [] : await ScanGuard.Offences(underTheCounter, session);
                    await using var command = new NpgsqlCommand(EmptySchemas, session);
                    await command.ExecuteNonQueryAsync();
                }

                var renamed = NextName();
                await Execute($"ALTER DATABASE {Quoted(name)} RENAME TO {Quoted(renamed)}");
                _free.Enqueue(renamed);
                if (offences.Count > 0)
                {
                    throw new InvalidOperationException(
                        "A statement sent to a site's database orders, or compares by size, a column whose order is not the "
                        + "model's on both databases (P0-19, part 1, item 5):" + Environment.NewLine
                        + string.Join(Environment.NewLine, offences.Distinct(StringComparer.Ordinal)));
                }

                if (scans.Count > 0)
                {
                    throw new InvalidOperationException(
                        "A writer's transaction read a table that grows with the site's life by scanning it, while it held the "
                        + "counter and every other writer at the site waited, and no index of the model serves the statement "
                        + "(P0-19, part 3; ScanGuard):" + Environment.NewLine
                        + string.Join(Environment.NewLine, scans.Distinct(StringComparer.Ordinal)));
                }

                if (beforeTheCounter.Count > 0)
                {
                    throw new InvalidOperationException(
                        "A writer's transaction sent a statement before the one that takes the counter, so two writers could "
                        + "hold locks in opposite orders (P0-19, part 2, item 7):" + Environment.NewLine
                        + string.Join(Environment.NewLine, beforeTheCounter));
                }
            }
            finally
            {
                Leave(owner);
            }
        }

        /// <summary>The server's view of some sessions and of the sessions that block them, as lines of text; five seconds at most.</summary>
        public async Task<string> DescribeSessions(IReadOnlyCollection<int> sessions)
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                var lines = new List<string>();
                var blockers = new HashSet<int>();
                await using (var command = _administration.CreateCommand(
                    """
                    SELECT pid, coalesce(state, ''), coalesce(wait_event_type, ''), coalesce(wait_event, ''), pg_blocking_pids(pid),
                           coalesce(extract(epoch FROM now() - xact_start)::float8, -1), left(coalesce(query, ''), 300)
                    FROM pg_stat_activity WHERE pid = ANY($1) ORDER BY pid
                    """))
                {
                    command.Parameters.Add(new NpgsqlParameter { Value = sessions.ToArray() });
                    await using var reader = await command.ExecuteReaderAsync(cancel.Token);
                    while (await reader.ReadAsync(cancel.Token))
                    {
                        var blocking = (int[])reader.GetValue(4);
                        blockers.UnionWith(blocking);
                        lines.Add(string.Create(
                            CultureInfo.InvariantCulture,
                            $"session {reader.GetInt32(0)}: {reader.GetString(1)}, waiting for {(reader.GetString(2).Length == 0 ? "nothing" : reader.GetString(2) + "/" + reader.GetString(3))}, in a transaction for {reader.GetDouble(5):0.###} s, blocked by [{string.Join(", ", blocking)}]; its statement: {OneLine(reader.GetString(6))}"));
                    }
                }

                blockers.ExceptWith(sessions);
                if (blockers.Count > 0)
                {
                    await using var command = _administration.CreateCommand(
                        """
                        SELECT pid, coalesce(application_name, ''), coalesce(datname, ''), coalesce(state, ''),
                               coalesce(wait_event_type, ''), coalesce(wait_event, ''),
                               coalesce(extract(epoch FROM now() - xact_start)::float8, -1), left(coalesce(query, ''), 300)
                        FROM pg_stat_activity WHERE pid = ANY($1) ORDER BY pid
                        """);
                    command.Parameters.Add(new NpgsqlParameter { Value = blockers.ToArray() });
                    await using var reader = await command.ExecuteReaderAsync(cancel.Token);
                    while (await reader.ReadAsync(cancel.Token))
                    {
                        lines.Add(string.Create(
                            CultureInfo.InvariantCulture,
                            $"blocking session {reader.GetInt32(0)} (application '{reader.GetString(1)}', database {reader.GetString(2)}): {reader.GetString(3)}, waiting for {(reader.GetString(4).Length == 0 ? "nothing" : reader.GetString(4) + "/" + reader.GetString(5))}, in a transaction for {reader.GetDouble(6):0.###} s; its last statement: {OneLine(reader.GetString(7))}"));
                    }
                }

                if (lines.Count == 0)
                {
                    lines.Add($"the server has no session {string.Join(", ", sessions)} now");
                }

                return string.Join(Environment.NewLine, lines);
            }
            catch (Exception e)
            {
                return $"the server could not be asked about sessions {string.Join(", ", sessions)}: {e.GetType().Name}: {e.Message}";
            }
        }

        private static string OneLine(string text) => string.Join(' ', text.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();

        public async Task<(int Capacity, int Admitted)> Admission()
        {
            var (capacity, _) = await CurrentCapacity(force: true);
            return (capacity, _admission.Admitted);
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

        /// <summary>
        /// Admits a test at its first database: it waits while the run's admitted tests fill its share of the
        /// server's connections, and while that share has no room at all because other runs share the server
        /// (the second review's 21). A test that already holds a database never waits, so no test waits on another
        /// that waits on it. It fails at once where even a run alone on the server could not fit one test; when
        /// the run has been judged stalled (nothing admitted or released for the bound of <see cref="RunAdmission"/>
        /// while a test waited), in which case the databases of the tests that held them then are taken back; and
        /// after thirty minutes of waiting otherwise.
        /// </summary>
        private async Task Admit(object owner)
        {
            var waitedSince = DateTime.UtcNow;
            while (true)
            {
                var (capacity, alone) = await CurrentCapacity(force: false);
                if (capacity < 1)
                {
                    (capacity, alone) = await CurrentCapacity(force: true);
                    if (alone < 1)
                    {
                        throw new InvalidOperationException(
                            $"The PostgreSQL server cannot give a run room for one test, even with no other run on it. A test is "
                            + $"assumed to hold at most {ConnectionsPerTest} connections ({DatabasesPerTest} sites' databases, two pools "
                            + $"each of at most {SitePoolSize}); that is an assumption, not a measurement, and a test with more instances "
                            + $"at once may hold more. The run holds {ConnectionsPerRun} of its own. The server's max_connections, less "
                            + "its reserved connections and what clients other than the harness hold, leaves less. Raise "
                            + "max_connections, or stop the other clients.");
                    }
                }

                var verdict = _admission.TryAdmit(owner, capacity, waitedSince);
                switch (verdict.Kind)
                {
                    case AdmissionKind.Admitted:
                        return;
                    case AdmissionKind.Stalled:
                        await TakeBack(verdict.TakeBack, verdict.Reason!);
                        throw new InvalidOperationException(verdict.Reason);
                    case AdmissionKind.WaitedTooLong:
                        throw new InvalidOperationException(
                            verdict.Reason + $" Each test is assumed to hold at most {ConnectionsPerTest} connections, which is not measured.");
                    default:
                        await TakeBackIdle();
                        await Task.Delay(100);
                        break;
                }
            }
        }

        /// <summary>
        /// Takes back the databases of tests the run was judged stalled with: each is released as its disposal
        /// would release it (its sessions ended, emptied, renamed, freed), and the test is told why when it
        /// next disposes it.
        /// </summary>
        private async Task TakeBack(IReadOnlyList<object> owners, string reason)
        {
            foreach (var database in owners.SelectMany(HeldBy))
            {
                await database.TakeBack(reason);
            }
        }

        /// <summary>
        /// While a test waits for room, takes back, as <see cref="TakeBack"/> does, the databases of every test
        /// that has sent nothing to any of them and been given none for the idle bound: a test that ended without
        /// disposing them (it failed before its <c>await using</c>, or left work behind), or is stuck outside any
        /// statement. Looked at every few seconds at most.
        /// </summary>
        private async Task TakeBackIdle()
        {
            var now = DateTime.UtcNow;
            lock (_idleGate)
            {
                if (now - _lastIdleLook < TimeSpan.FromSeconds(1))
                {
                    return;
                }

                _lastIdleLook = now;
            }

            foreach (var holder in _admission.Holders())
            {
                var databases = HeldBy(holder);
                if (databases.Count == 0 || databases.Any(d => now - d.LastActivity < _idleBound))
                {
                    continue;
                }

                var reason = string.Create(
                    CultureInfo.InvariantCulture,
                    $"nothing was sent to any of the {databases.Count} database(s) of the test {RunAdmission.NameOf(holder)} for {_idleBound.TotalSeconds:0} s while another test of the run waited for room, so they were taken back as a test that has ended without disposing them, or is stuck, gives them back.");
                foreach (var database in databases)
                {
                    await database.TakeBack(reason);
                }
            }
        }

        private void Leave(object owner) => _admission.Leave(owner);

        /// <summary>
        /// The run's capacity in tests, shared with the harness's other live runs, and what it would be with the
        /// server to itself; read from the server at most every two seconds.
        /// </summary>
        private async Task<(int Shared, int Alone)> CurrentCapacity(bool force)
        {
            if (_fixedCapacity is { } fixedCapacity)
            {
                return (fixedCapacity, fixedCapacity);
            }

            var (at, cached, cachedAlone) = _capacity;
            if (!force && DateTime.UtcNow - at < TimeSpan.FromSeconds(2))
            {
                return (cached, cachedAlone);
            }

            await using var command = _administration.CreateCommand(
                $$"""
                SELECT current_setting('max_connections')::int,
                       current_setting('superuser_reserved_connections')::int + current_setting('reserved_connections')::int,
                       (SELECT count(*) FROM pg_stat_activity
                        WHERE backend_type = 'client backend'
                          AND NOT starts_with(coalesce(application_name, ''), '{{NamePrefix}}')
                          AND NOT starts_with(coalesce(datname, ''), '{{NamePrefix}}'))::int,
                       (SELECT count(DISTINCT application_name) FROM pg_stat_activity
                        WHERE application_name ~ '^{{NamePrefix}}[0-9]{14}_[0-9a-f]{8}$')::int
                """);
            await using var reader = await command.ExecuteReaderAsync();
            await reader.ReadAsync();
            var capacity = Capacity(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3));
            var alone = Capacity(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), 1);
            _capacity = (DateTime.UtcNow, capacity, alone);
            return (capacity, alone);
        }

        /// <summary>Drops every schema of a database but the server's own, and makes the public schema again as a new database has it.</summary>
        private const string EmptySchemas =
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
            """;

        private string NextName() => string.Create(CultureInfo.InvariantCulture, $"{RunName}_{Interlocked.Increment(ref _lastNumber)}");

        private async Task<PostgreSqlDatabase> Make(string? template, object owner)
        {
            var name = NextName();
            await Execute(template is null
                ? $"CREATE DATABASE {Quoted(name)}"
                : $"CREATE DATABASE {Quoted(name)} TEMPLATE {Quoted(template)}");
            await Execute($"COMMENT ON DATABASE {Quoted(name)} IS '{Marker}'");
            return Hand(name, owner);
        }

        private PostgreSqlDatabase Hand(string name, object owner)
        {
            _inUse[name] = 0;
            var connection = new NpgsqlConnectionStringBuilder(_siteConnection.ConnectionString) { Database = name };
            var database = new PostgreSqlDatabase(this, name, connection.ConnectionString, owner);
            _databases[name] = database;
            return database;
        }

        private static async Task<IReadOnlyDictionary<string, IReadOnlySet<string>>> ColumnTypes(NpgsqlConnection session)
        {
            await using var command = new NpgsqlCommand(
                "SELECT column_name, data_type FROM information_schema.columns WHERE table_schema = 'public'", session);
            await using var reader = await command.ExecuteReaderAsync();
            var types = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            while (await reader.ReadAsync())
            {
                if (!types.TryGetValue(reader.GetString(0), out var set))
                {
                    types[reader.GetString(0)] = set = new HashSet<string>(StringComparer.Ordinal);
                }

                set.Add(reader.GetString(1));
            }

            return types.ToDictionary(t => t.Key, t => (IReadOnlySet<string>)t.Value, StringComparer.Ordinal);
        }

        /// <summary>
        /// Drops, in the background, the databases of runs that have ended: the provider's form of name, its
        /// comment or none, and no session of their run. Its own run's are never among them.
        /// </summary>
        private async Task<SweepResult> SweepEndedRuns()
        {
            try
            {
                // The databases are listed before the live runs are read. A run opens its session of liveness
                // before it makes any database, so every database listed belongs to a run that the second
                // query sees, if that run is still alive; read the other way round, a run that began between
                // the two queries would have its first databases dropped under it (the second review's 20).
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

                if (s_betweenSweepReads.TryRemove(_connectionString, out var between))
                {
                    await between();
                }

                var live = new HashSet<string>(StringComparer.Ordinal) { RunName };
                await using (var command = _administration.CreateCommand(
                    "SELECT DISTINCT application_name FROM pg_stat_activity WHERE starts_with(application_name, $1)"))
                {
                    command.Parameters.Add(new NpgsqlParameter { Value = NamePrefix });
                    await using var reader = await command.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        live.Add(reader.GetString(0));
                    }
                }

                var leftovers = found.Where(f => IsLeftover(f.Name, f.Comment, live)).Select(f => f.Name).ToList();
                foreach (var chunk in leftovers.Chunk(DropsAtOnce))
                {
                    await Task.WhenAll(chunk.Select(async name =>
                    {
                        // A drop waits for a checkpoint, for as long as the server takes to make one.
                        await using var drop = _administration.CreateCommand($"DROP DATABASE IF EXISTS {Quoted(name)} WITH (FORCE)");
                        drop.CommandTimeout = 0;
                        await drop.ExecuteNonQueryAsync();
                    }));
                }

                return new SweepResult(leftovers, null);
            }
            catch (Exception e)
            {
                return new SweepResult([], e);
            }
        }

        private async Task Execute(string sql)
        {
            await using var command = _administration.CreateCommand(sql);
            await command.ExecuteNonQueryAsync();
        }
    }

    /// <summary>
    /// One database this provider made: emptied, renamed and freed for the next new one when it is disposed,
    /// after the statements sent to it are checked (<see cref="SqlOrderingGuard"/>).
    /// </summary>
    private sealed class PostgreSqlDatabase(Server server, string name, string connectionString, object owner) : SiteDatabase
    {
        private readonly ConcurrentDictionary<string, byte> _clients = new(StringComparer.Ordinal) { [connectionString] = 0 };
        private readonly ConcurrentDictionary<string, byte> _statements = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, byte> _beforeTheCounter = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, byte> _underTheCounter = new(StringComparer.Ordinal);
        private int _disposed;
        private string? _takenBack;
        private long _lastActivity = DateTime.UtcNow.Ticks;
        private Exception? _takenBackFound;

        public Server Server { get; } = server;

        public string DatabaseName { get; } = name;

        /// <summary>The test it was made for.</summary>
        public object Owner { get; } = owner;

        /// <summary>When a statement was last sent to it, or it was made (UTC).</summary>
        public DateTime LastActivity => new(Interlocked.Read(ref _lastActivity), DateTimeKind.Utc);

        public override string Provider => PostgreSql;

        public override string ConnectionString { get; } = connectionString;

        public override void ConnectsWith(string connectionString)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
            _clients[connectionString] = 0;
        }

        public override void Executed(string statement)
        {
            ArgumentNullException.ThrowIfNull(statement);
            _statements.TryAdd(statement, 0);
            Interlocked.Exchange(ref _lastActivity, DateTime.UtcNow.Ticks);
        }

        public override void WriterOrderBroken(string statement)
        {
            ArgumentNullException.ThrowIfNull(statement);
            _beforeTheCounter.TryAdd(statement, 0);
        }

        public override void SentUnderTheCounter(string statement)
        {
            ArgumentNullException.ThrowIfNull(statement);
            _underTheCounter.TryAdd(statement, 0);
        }

        public override IReadOnlyCollection<string> StatementsUnderTheCounter => [.. _underTheCounter.Keys];

        /// <summary>Closes the idle connections of every pool a client named; one in use is closed when it is returned.</summary>
        public void CloseIdleConnections()
        {
            foreach (var client in _clients.Keys)
            {
                using var connection = new NpgsqlConnection(client);
                NpgsqlConnection.ClearPool(connection);
            }
        }

        /// <summary>
        /// Disposes it. One taken back from a stalled run was released then: disposing it throws why, with
        /// anything its release found, once.
        /// </summary>
        public override async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                await ReleaseNow();
            }
            else if (Interlocked.Exchange(ref _takenBack, null) is { } reason)
            {
                throw new InvalidOperationException(
                    $"The database {DatabaseName} of this test was taken back before the test disposed it, and its sessions ended: {reason}",
                    _takenBackFound);
            }
        }

        /// <summary>Releases it now, while its test may still hold it, because the run was judged stalled.</summary>
        public async Task TakeBack(string reason)
        {
            Volatile.Write(ref _takenBack, reason);
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                // Its test disposed it first.
                Volatile.Write(ref _takenBack, null);
            }
            else
            {
                try
                {
                    await ReleaseNow();
                }
                catch (Exception e)
                {
                    _takenBackFound = e;
                }
            }
        }

        private async Task ReleaseNow()
        {
            CloseIdleConnections();
            await Server.Release(DatabaseName, Owner, [.. _statements.Keys], [.. _beforeTheCounter.Keys], [.. _underTheCounter.Keys]);
        }

        public override string ToString() => $"{Provider} {DatabaseName}";
    }

    private sealed class PostgreSqlSnapshot(PostgreSqlDatabase copy) : DatabaseSnapshot
    {
        public PostgreSqlDatabase Copy { get; } = copy;

        public override ValueTask DisposeAsync() => Copy.DisposeAsync();
    }
}
