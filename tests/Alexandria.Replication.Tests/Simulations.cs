using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;
using Alexandria.Simulation.Reference;

namespace Alexandria.Replication.Tests;

/// <summary>
/// The one place from which every specification test obtains its simulation factory: the harness
/// engine over the product's site host. The database provider is chosen for the whole run by the
/// environment variable <see cref="ProviderVariable"/> (<see cref="TestDatabases"/>): absent or
/// <c>sqlite</c> is in-memory SQLite; <c>reference</c> is the reference model of P0-7 (its own
/// provider, no database); <c>postgres</c> is PostgreSQL on the server named by the connection string
/// in <c>ALEXANDRIA_TEST_POSTGRES</c> (decision 7), and fails at once, naming what to set, when that
/// is not set.
/// </summary>
public static class Simulations
{
    public const string ProviderVariable = TestDatabases.ProviderVariable;

    public static ISimulationFactory Factory => For(Environment.GetEnvironmentVariable(ProviderVariable));

    internal static ISimulationFactory For(string? provider) =>
        For(provider, Environment.GetEnvironmentVariable(PostgreSqlDatabaseProvider.ConnectionVariable));

    /// <summary>As <see cref="For(string?)"/>, with the PostgreSQL connection string given rather than read.</summary>
    internal static ISimulationFactory For(string? provider, string? postgres) => provider?.Trim().ToLowerInvariant() switch
    {
        null or "" or "sqlite" => new SimulationEngine(new ProductSite(), new SqliteMemoryDatabaseProvider()),
        "reference" => new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()),
        "postgres" => new SimulationEngine(new ProductSite { Mutation = Mutations.FromEnvironment() }, PostgreSqlDatabaseProvider.From(postgres)),
        _ => throw new InvalidOperationException(
            $"{ProviderVariable} is '{provider}'; it is 'sqlite' (the default), 'reference' (the model of P0-7) or 'postgres'."),
    };
}
