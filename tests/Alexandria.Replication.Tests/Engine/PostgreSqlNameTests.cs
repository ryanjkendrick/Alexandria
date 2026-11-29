using Alexandria.Simulation.Hosting;

namespace Alexandria.Replication.Tests.Engine;

// The harness's own tests (P0-19): how the PostgreSQL provider recognises the databases it made and the
// runs that made them, which is all that keeps its sweep of leftovers off anyone else's; how it reads a
// statement for the guard on ordering; how it sizes a run from the server's limit; and how the provider
// of a run is chosen. No server is needed.
public class PostgreSqlNameTests
{
    private const string Run = "alexandria_harness_20261127113000_0a1b2c3d";

    [Theory]
    [InlineData("alexandria_harness_20261127113000_0a1b2c3d_1", true)]
    [InlineData("alexandria_harness_20261127113000_0a1b2c3d_12345", true)]
    [InlineData("alexandria_harness_20261127113000_0A1B2C3D_1", false)]
    [InlineData("alexandria_harness_2026112711300_0a1b2c3d_1", false)]
    [InlineData("alexandria_harness_20261127113000_0a1b2c3d", false)]
    [InlineData("alexandria_harness_20261127113000_0a1b2c3d_1_copy", false)]
    [InlineData("xalexandria_harness_20261127113000_0a1b2c3d_1", false)]
    [InlineData("alexandria_test", false)]
    [InlineData("postgres", false)]
    [InlineData("", false)]
    public void Only_a_name_of_the_providers_form_is_one_of_its_databases(string name, bool ours)
    {
        Assert.Equal(ours, PostgreSqlDatabaseProvider.TryParseName(name, out _));
    }

    [Fact]
    public void A_databases_name_names_its_run()
    {
        Assert.True(PostgreSqlDatabaseProvider.TryParseName(Run + "_7", out var run));

        Assert.Equal(Run, run);
    }

    // A database is the sweep's when its name is the provider's, its comment the provider's or none (made
    // by a process killed before it could mark it), and its run holds no session; never otherwise, however
    // old it is.
    [Fact]
    public void A_database_is_left_over_only_when_its_run_holds_no_session_and_it_is_the_providers()
    {
        var marker = PostgreSqlDatabaseProvider.Marker;
        var none = new HashSet<string>(StringComparer.Ordinal);
        var live = new HashSet<string>(StringComparer.Ordinal) { Run };

        Assert.True(PostgreSqlDatabaseProvider.IsLeftover(Run + "_1", marker, none));
        Assert.True(PostgreSqlDatabaseProvider.IsLeftover(Run + "_1", null, none));
        Assert.False(PostgreSqlDatabaseProvider.IsLeftover(Run + "_1", marker, live));
        Assert.False(PostgreSqlDatabaseProvider.IsLeftover(Run + "_1", null, live));
        Assert.False(PostgreSqlDatabaseProvider.IsLeftover(Run + "_1", "someone else's", none));
        Assert.False(PostgreSqlDatabaseProvider.IsLeftover(Run + "_1", marker + " ", none));
        Assert.False(PostgreSqlDatabaseProvider.IsLeftover("alexandria_test", marker, none));
        Assert.False(PostgreSqlDatabaseProvider.IsLeftover("alexandria_harness_20261127113000_0a1b2c3d", marker, none));
    }

    // The image's default of 100 connections, 3 reserved: one run alone admits 7 tests of 12 connections
    // after its own 9; two runs share it; nothing fits on a server with 30, which fails rather than waits.
    [Theory]
    [InlineData(100, 3, 0, 1, 7)]
    [InlineData(100, 3, 0, 2, 3)]
    [InlineData(100, 3, 10, 1, 6)]
    [InlineData(30, 3, 0, 2, 0)]
    public void A_runs_capacity_is_read_from_the_servers_limit(int max, int reserved, int others, int runs, int capacity)
    {
        Assert.Equal(capacity, PostgreSqlDatabaseProvider.Capacity(max, reserved, others, runs));
    }

    [Fact]
    public void A_provider_value_that_names_no_provider_fails_wherever_it_is_read()
    {
        Assert.IsType<SqliteMemoryDatabaseProvider>(TestDatabases.For(null, postgres: null));
        Assert.IsType<SqliteMemoryDatabaseProvider>(TestDatabases.For("SQLite", postgres: null));
        Assert.IsType<SqliteMemoryDatabaseProvider>(TestDatabases.For("reference", postgres: null));
        Assert.IsType<PostgreSqlDatabaseProvider>(TestDatabases.For(" postgres ", "Host=db.example;Database=postgres"));
        var unknown = Assert.Throws<InvalidOperationException>(() => TestDatabases.For("postgresql", "Host=db.example"));
        Assert.Contains("ALEXANDRIA_TEST_PROVIDER", unknown.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => TestDatabases.IsPostgreSql("sqlite3"));
        Assert.Throws<InvalidOperationException>(() => TestDatabases.For("postgres", postgres: null));
    }

    // The reading of a statement that the guard on ordering relies on.
    [Theory]
    [InlineData("SELECT c.\"Id\" FROM \"Change\" AS c ORDER BY c.\"Sequence\" LIMIT @p", "Sequence")]
    [InlineData("SELECT p.\"Id\" FROM \"Project\" AS p ORDER BY p.\"Name\", p.\"Id\"", "Name Id")]
    [InlineData("SELECT max(r.\"Number\") FROM \"RowRemoval\" AS r", "Number")]
    [InlineData("SELECT 1 FROM \"Change\" AS c WHERE c.\"Sequence\" > @after AND c.\"Sequence\" <= @through", "Sequence Sequence")]
    [InlineData("SELECT 1 FROM \"Label\" AS l WHERE @p < l.\"Name\"", "Name")]
    [InlineData("SELECT 1 FROM \"Label\" AS l WHERE l.\"Name\" = @p AND l.\"Name\" <> @q", "")]
    [InlineData("SELECT 1 FROM t ORDER BY coalesce(t.\"X\", 0), t.\"Name\"", "X Name")]
    [InlineData("SELECT * FROM (SELECT t.\"A\" FROM t ORDER BY t.\"B\") AS s ORDER BY s.\"A0\" OFFSET 1", "B A0")]
    [InlineData("SELECT 1 FROM t WHERE t.\"Name\" = 'a < \"Fake\"' ORDER BY t.\"Seq\"", "Seq")]
    public void A_statement_is_read_for_the_columns_it_orders_and_compares_by_size(string sql, string columns)
    {
        Assert.Equal(columns, string.Join(" ", SqlOrderingGuard.OrderedOrComparedColumns(sql)));
    }

    [Fact]
    public void The_guard_allows_integers_bytes_and_booleans_and_nothing_else_or_unknown()
    {
        var types = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["Sequence"] = new HashSet<string> { "bigint" },
            ["Hlc"] = new HashSet<string> { "bytea" },
            ["Name"] = new HashSet<string> { "text" },
            ["Id"] = new HashSet<string> { "uuid" },
        };

        Assert.Empty(SqlOrderingGuard.Offences(["SELECT 1 FROM c ORDER BY c.\"Sequence\", c.\"Hlc\""], types));
        Assert.Single(SqlOrderingGuard.Offences(["SELECT 1 FROM c ORDER BY c.\"Name\""], types));
        Assert.Single(SqlOrderingGuard.Offences(["SELECT 1 FROM c WHERE c.\"Id\" > @p"], types));
        Assert.Single(SqlOrderingGuard.Offences(["SELECT 1 FROM c ORDER BY c.\"Id0\""], types));
        Assert.Empty(SqlOrderingGuard.Offences(["SELECT 1 FROM c WHERE c.\"Name\" = @p"], types));
    }
}
