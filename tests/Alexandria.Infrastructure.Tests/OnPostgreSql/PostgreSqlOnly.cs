using Alexandria.Simulation.Hosting;
using Npgsql;

namespace Alexandria.Infrastructure.Tests.OnPostgreSql;

/// <summary>
/// What the tests that exist only for PostgreSQL share: the condition and reason of their skip, and
/// statements run on their database from a connection of the test's own.
/// </summary>
public static class PostgreSqlOnly
{
    /// <summary>
    /// The reason a test that exists only for PostgreSQL gives where no server is configured. It begins
    /// <c>PostgreSQL:</c>, which tools/ci/allowed-skips.txt allows on the runner without a server alone.
    /// </summary>
    public const string Reason = "PostgreSQL: no server is configured (ALEXANDRIA_TEST_POSTGRES is not set).";

    /// <summary>Whether a server is configured: such a test runs wherever one is.</summary>
    public static bool Configured => TestDatabases.PostgreSqlConfigured;

    internal static string NameOf(StoreDatabase database) =>
        new NpgsqlConnectionStringBuilder(database.Settings.ConnectionString).Database!;

    internal static async Task Execute(StoreDatabase database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.Settings.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    internal static async Task<object?> Scalar(StoreDatabase database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.Settings.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Waits, up to ten seconds, until a session on the database waits for a lock.</summary>
    internal static async Task UntilSessionWaitsForALock(StoreDatabase database)
    {
        var name = NameOf(database);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var waiting = (long)(await Scalar(
                database,
                $"SELECT count(*) FROM pg_stat_activity WHERE datname = '{name}' AND wait_event_type = 'Lock'"))!;
            if (waiting > 0)
            {
                return;
            }

            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.Fail("No session on the database waited for a lock within ten seconds.");
    }
}
