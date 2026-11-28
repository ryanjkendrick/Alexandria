using System.Globalization;
using System.Runtime.InteropServices;
using Alexandria.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Alexandria.CounterLoad;

/// <summary>
/// Where the connection string comes from: an environment variable or a file, never the command line,
/// and it is never printed. Anything the tool prints that might carry it goes through
/// <see cref="Redaction"/>.
/// </summary>
public static class ConnectionSource
{
    public const string DefaultVariable = "ALEXANDRIA_LOAD_POSTGRES";

    public static string Read(Arguments arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var file = arguments.OptionalString("connection-file");
        var variable = arguments.String("connection-env", DefaultVariable);
        if (file is not null)
        {
            if (!File.Exists(file))
            {
                throw new UsageException($"The connection file '{file}' does not exist.");
            }

            var text = File.ReadAllText(file).Trim();
            return text.Length == 0 ? throw new UsageException($"The connection file '{file}' is empty.") : text;
        }

        var value = Environment.GetEnvironmentVariable(variable);
        return string.IsNullOrWhiteSpace(value)
            ? throw new UsageException($"No connection: set the environment variable {variable} to an Npgsql connection string (to a role that may create a database), or name a file with --connection-file. It is never taken from the command line.")
            : value.Trim();
    }
}

/// <summary>Removes the connection string, and the parts of it that are secret, from text that is about to be printed.</summary>
public static class Redaction
{
    private static string[] _secrets = [];

    public static void Register(string connectionString)
    {
        var secrets = new List<string> { connectionString };
        try
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString);
            if (!string.IsNullOrEmpty(builder.Password))
            {
                secrets.Add(builder.Password);
            }
        }
        catch (ArgumentException)
        {
            // Not parsable: the whole string is still redacted.
        }

        _secrets = [.. secrets.OrderByDescending(s => s.Length)];
    }

    public static string Scrub(string text)
    {
        foreach (var secret in _secrets)
        {
            text = text.Replace(secret, "***", StringComparison.Ordinal);
        }

        return text;
    }
}

/// <summary>How a run keeps to a place of its own on the server.</summary>
public enum Isolation
{
    /// <summary>A database of its own, with a random name; dropped at the end. Needs the right to create one.</summary>
    Database,

    /// <summary>A schema of its own, with a random name, in the database the connection names; dropped at the end.</summary>
    Schema,
}

/// <summary>
/// The place a run works in: a database or a schema with a random name that it creates, uses and
/// removes, at the end and when it is interrupted. It touches nothing else on the server.
/// </summary>
public sealed class TestDatabase : IAsyncDisposable
{
    private readonly string _admin;
    private readonly Isolation _isolation;
    private int _dropped;
    private int _done;

    private TestDatabase(string admin, Isolation isolation, string name, string connection)
    {
        _admin = admin;
        _isolation = isolation;
        Name = name;
        ConnectionString = connection;
    }

    public string Name { get; }

    public Isolation Isolation => _isolation;

    /// <summary>The connection string a run uses: the place's own, with the pool as asked. Secret.</summary>
    public string ConnectionString { get; }

    public static async Task<TestDatabase> Create(string connection, Isolation isolation, int poolSize, CancellationToken cancellationToken)
    {
        var admin = new NpgsqlConnectionStringBuilder(connection) { ApplicationName = "counter-load-admin", Pooling = false };
        var name = "alexandria_load_" + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6));
        await using (var open = new NpgsqlConnection(admin.ConnectionString))
        {
            await open.OpenAsync(cancellationToken);
            await using var command = open.CreateCommand();
            command.CommandText = isolation == Isolation.Database ? $"create database \"{name}\"" : $"create schema \"{name}\"";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        var run = new NpgsqlConnectionStringBuilder(connection)
        {
            ApplicationName = "counter-load",
            MaxPoolSize = poolSize,
            MinPoolSize = 0,
            Pooling = true,
            Timeout = 60,
            CommandTimeout = 120,
        };
        if (isolation == Isolation.Database)
        {
            run.Database = name;
        }
        else
        {
            run.SearchPath = name;
        }

        var database = new TestDatabase(admin.ConnectionString, isolation, name, run.ConnectionString);
        CleanUpAtExit.Register(database);
        if (isolation == Isolation.Schema)
        {
            // The product creates its tables with EnsureCreated, which on PostgreSQL takes a database that
            // has a table in any schema for one that is already made and creates nothing, so in the case
            // schema isolation is for (a database that is not new) it would create no table here. The
            // model's own create script is run in the schema instead; EnsureCreated then finds the tables.
            await CreateTables(database.ConnectionString, cancellationToken);
        }

        return database;
    }

    private static async Task CreateTables(string connectionString, CancellationToken cancellationToken)
    {
        var options = new DbContextOptionsBuilder<SiteDbContext>().UseNpgsql(connectionString).Options;
        await using var context = new SiteDbContext(options);
        var script = context.Database.GenerateCreateScript();
        await using var open = new NpgsqlConnection(connectionString);
        await open.OpenAsync(cancellationToken);
        await using var command = open.CreateCommand();
        command.CommandText = script;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Removes the database or schema. Safe to call more than once, from any thread.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _dropped, 1) != 0)
        {
            return;
        }

        NpgsqlConnection.ClearAllPools();
        try
        {
            await using var open = new NpgsqlConnection(_admin);
            await open.OpenAsync();
            await using var command = open.CreateCommand();
            command.CommandText = _isolation == Isolation.Database
                ? $"drop database if exists \"{Name}\" with (force)"
                : $"drop schema if exists \"{Name}\" cascade";
            await command.ExecuteNonQueryAsync();
            Volatile.Write(ref _done, 1);
        }
        catch (Exception e)
        {
            throw new InvalidOperationException(
                $"The {_isolation.ToString().ToLowerInvariant()} '{Name}' could not be removed; drop it by hand. {Redaction.Scrub(e.GetType().Name + ": " + e.Message)}", e);
        }
    }

    /// <summary>The drop, as a last resort when the process is going and nothing awaits.</summary>
    internal void DropNow()
    {
        try
        {
            DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(20));

            // A drop that was already running, which the call above does not wait for, is given a few
            // seconds to finish; if it has not, the name to drop by hand is said before the process goes.
            if (!SpinWait.SpinUntil(() => Volatile.Read(ref _done) == 1, TimeSpan.FromSeconds(5)))
            {
                Console.Error.WriteLine($"The {_isolation.ToString().ToLowerInvariant()} '{Name}' may not have been removed; if it is still on the server, drop it by hand.");
            }
        }
        catch (Exception)
        {
            Console.Error.WriteLine($"The {_isolation.ToString().ToLowerInvariant()} '{Name}' could not be removed; drop it by hand.");
        }
    }
}

/// <summary>Removes what the run created when the process ends by a signal, a close or an unhandled error.</summary>
internal static class CleanUpAtExit
{
    private static readonly List<TestDatabase> Registered = [];
    private static readonly List<PosixSignalRegistration> Signals = [];
    private static bool _hooked;

    public static void Register(TestDatabase database)
    {
        lock (Registered)
        {
            Registered.Add(database);
            if (_hooked)
            {
                return;
            }

            _hooked = true;
            AppDomain.CurrentDomain.ProcessExit += (_, _) => DropAll();
            foreach (var signal in new[] { PosixSignal.SIGTERM, PosixSignal.SIGHUP })
            {
                Signals.Add(PosixSignalRegistration.Create(signal, context =>
                {
                    // Leave the cancellation to the run, which unwinds and drops; the process-exit hook is the net.
                    context.Cancel = true;
                    Interrupt.Request();
                }));
            }
        }
    }

    internal static void DropAll()
    {
        TestDatabase[] all;
        lock (Registered)
        {
            all = [.. Registered];
        }

        foreach (var database in all)
        {
            database.DropNow();
        }
    }
}

/// <summary>Ctrl+C, SIGTERM and SIGHUP all end a run the same way: its token is cancelled and it cleans up.</summary>
public static class Interrupt
{
    private static readonly CancellationTokenSource Source = new();
    private static int _installed;

    public static CancellationToken Token => Source.Token;

    public static void Install()
    {
        if (Interlocked.Exchange(ref _installed, 1) != 0)
        {
            return;
        }

        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            if (Source.IsCancellationRequested)
            {
                // The second interrupt: a run that is stuck while it unwinds is ended, after a last
                // attempt to remove what it made.
                CleanUpAtExit.DropAll();
                Environment.Exit(130);
            }

            Request();
        };
    }

    public static void Request()
    {
        try
        {
            Source.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already ending.
        }
    }
}

/// <summary>What the server is and how it is set, read through a connection as the product's writers make it.</summary>
public sealed record ServerFacts(
    string Version,
    IReadOnlyDictionary<string, string> Settings,
    bool? ServerOnLoopback)
{
    /// <summary>The settings that decide the result, and the timeouts of the design, in the order they are reported.</summary>
    public static readonly IReadOnlyList<string> Names =
    [
        "synchronous_commit", "fsync", "wal_sync_method", "full_page_writes", "synchronous_standby_names", "commit_delay",
        "wal_level", "max_wal_size", "shared_buffers", "max_connections", "default_transaction_isolation",
        "lock_timeout", "statement_timeout", "idle_in_transaction_session_timeout",
        "tcp_keepalives_idle", "tcp_keepalives_interval", "tcp_keepalives_count", "tcp_user_timeout",
    ];

    public string? Setting(string name) => Settings.GetValueOrDefault(name);

    /// <summary>
    /// Reads the server through one connection made as the product's writers make theirs, so that the
    /// timeouts shown are the ones in force for a write, not the server's defaults.
    /// </summary>
    public static async Task<ServerFacts> Read(SiteDatabaseSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await using var open = new NpgsqlConnection(SiteDatabaseProviders.PostgreSqlConnection(settings, forWriters: true));
        await open.OpenAsync(cancellationToken);
        var values = new Dictionary<string, string>();
        foreach (var name in Names)
        {
            await using var command = open.CreateCommand();
            command.CommandText = "select current_setting($1, true)";
            command.Parameters.AddWithValue(name);
            if (await command.ExecuteScalarAsync(cancellationToken) is string value)
            {
                values[name] = value;
            }
        }

        string version;
        await using (var command = open.CreateCommand())
        {
            command.CommandText = "select version()";
            version = Convert.ToString(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture) ?? "unknown";
        }

        bool? loopback = null;
        await using (var command = open.CreateCommand())
        {
            command.CommandText = "select inet_server_addr()::text";
            if (await command.ExecuteScalarAsync(cancellationToken) is string address)
            {
                loopback = address.StartsWith("127.", StringComparison.Ordinal) || address.StartsWith("::1", StringComparison.Ordinal);
            }
        }

        return new ServerFacts(version, values, loopback);
    }
}

/// <summary>Reads what the server allows in connections, before anything is created on it.</summary>
public static class ServerLimitsReader
{
    public static async Task<ServerLimits> Read(string connection, CancellationToken cancellationToken)
    {
        var admin = new NpgsqlConnectionStringBuilder(connection) { ApplicationName = "counter-load-admin", Pooling = false };
        await using var open = new NpgsqlConnection(admin.ConnectionString);
        await open.OpenAsync(cancellationToken);
        var maximum = await Setting(open, "max_connections", cancellationToken);
        var reserved = await Setting(open, "superuser_reserved_connections", cancellationToken) + await Setting(open, "reserved_connections", cancellationToken);
        return new ServerLimits(maximum, reserved);
    }

    private static async Task<int> Setting(NpgsqlConnection open, string name, CancellationToken cancellationToken)
    {
        await using var command = open.CreateCommand();
        command.CommandText = "select current_setting($1, true)";
        command.Parameters.AddWithValue(name);
        return await command.ExecuteScalarAsync(cancellationToken) is string text && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;
    }
}

/// <summary>What the machine the tool runs on is.</summary>
public sealed record MachineFacts(string OperatingSystem, string Architecture, int ProcessorCount, string Runtime)
{
    public static MachineFacts Read() => new(
        RuntimeInformation.OSDescription,
        RuntimeInformation.OSArchitecture.ToString(),
        Environment.ProcessorCount,
        RuntimeInformation.FrameworkDescription);
}
