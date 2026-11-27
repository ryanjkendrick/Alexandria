namespace Alexandria.Simulation.Hosting;

/// <summary>
/// Which database the tests of a run use, from the environment variable <see cref="ProviderVariable"/>:
/// absent or <c>sqlite</c> is in-memory SQLite, <c>postgres</c> is PostgreSQL on the server that
/// <see cref="PostgreSqlDatabaseProvider.ConnectionVariable"/> names (decision 7). The specification tests
/// choose their simulation from it (<c>Simulations</c>, which also knows the reference model); the
/// product's own tests and the store's tests take their databases from <see cref="Provider"/>, so that a
/// run on PostgreSQL runs them there too.
/// </summary>
public static class TestDatabases
{
    public const string ProviderVariable = "ALEXANDRIA_TEST_PROVIDER";

    /// <summary>The value of <see cref="ProviderVariable"/>, trimmed and in lower case; empty when it is not set.</summary>
    public static string Selected => Environment.GetEnvironmentVariable(ProviderVariable)?.Trim().ToLowerInvariant() ?? string.Empty;

    /// <summary>Whether this run is on PostgreSQL; a value of <see cref="ProviderVariable"/> that names no provider fails.</summary>
    public static bool OnPostgreSql => IsPostgreSql(Selected);

    /// <summary>
    /// The databases of a product or store test. The reference model has no database, so a run of it
    /// uses SQLite for the tests that need one. Asked for PostgreSQL with no connection string, it fails
    /// at once (<see cref="PostgreSqlDatabaseProvider.FromEnvironment"/>); a value that names no provider
    /// fails too, and never means SQLite.
    /// </summary>
    public static ISiteDatabaseProvider Provider =>
        For(Selected, Environment.GetEnvironmentVariable(PostgreSqlDatabaseProvider.ConnectionVariable));

    /// <summary>As <see cref="Provider"/>, for a value of <see cref="ProviderVariable"/> and a connection string given rather than read.</summary>
    public static ISiteDatabaseProvider For(string? selected, string? postgres) => IsPostgreSql(selected)
        ? PostgreSqlDatabaseProvider.From(postgres)
        : new SqliteMemoryDatabaseProvider();

    /// <summary>Whether a value of <see cref="ProviderVariable"/> means PostgreSQL; one that names no provider fails.</summary>
    public static bool IsPostgreSql(string? selected) => selected?.Trim().ToLowerInvariant() switch
    {
        null or "" or "sqlite" or "reference" => false,
        "postgres" => true,
        _ => throw new InvalidOperationException(
            $"{ProviderVariable} is '{selected}'; it is 'sqlite' (the default), 'reference' (the model of P0-7) or 'postgres'."),
    };

    /// <summary>
    /// The reason a test that exists only for PostgreSQL is skipped where no server is configured. It
    /// begins <c>PostgreSQL:</c>, which tools/ci/allowed-skips.txt allows on the runner without a server.
    /// </summary>
    public const string PostgreSqlSkipReason = "PostgreSQL: no server is configured (ALEXANDRIA_TEST_POSTGRES is not set).";

    /// <summary>
    /// Whether a server is configured for the tests that exist only for PostgreSQL. They are skipped
    /// where it is not (the Windows runner has no server) with a reason that begins <c>PostgreSQL:</c>,
    /// and run wherever it is, whatever <see cref="ProviderVariable"/> says.
    /// </summary>
    public static bool PostgreSqlConfigured =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgreSqlDatabaseProvider.ConnectionVariable));

    /// <summary>The provider of the tests that exist only for PostgreSQL.</summary>
    public static PostgreSqlDatabaseProvider PostgreSql => PostgreSqlDatabaseProvider.FromEnvironment();
}
