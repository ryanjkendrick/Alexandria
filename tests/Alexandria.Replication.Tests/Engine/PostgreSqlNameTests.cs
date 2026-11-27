using Alexandria.Simulation.Hosting;

namespace Alexandria.Replication.Tests.Engine;

// The harness's own tests (P0-19): how the PostgreSQL provider recognises the databases it made, which
// is all that keeps its sweep of leftovers off anyone else's. No server is needed.
public class PostgreSqlNameTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 18, 0, 0, TimeSpan.Zero);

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
    public void The_time_in_a_name_is_when_its_run_started_on_the_server()
    {
        Assert.True(PostgreSqlDatabaseProvider.TryParseName("alexandria_harness_20261127113005_0a1b2c3d_7", out var started));

        Assert.Equal(new DateTimeOffset(2026, 11, 27, 11, 30, 5, TimeSpan.Zero), started);
    }

    [Fact]
    public void A_database_is_left_over_only_when_its_name_is_the_providers_its_run_is_old_enough_and_it_carries_the_providers_comment()
    {
        const string Old = "alexandria_harness_20261127113000_0a1b2c3d_1";
        const string Recent = "alexandria_harness_20261127130000_0a1b2c3d_1";
        var marker = PostgreSqlDatabaseProvider.Marker;

        Assert.True(PostgreSqlDatabaseProvider.IsLeftover(Old, marker, Now));
        Assert.False(PostgreSqlDatabaseProvider.IsLeftover(Recent, marker, Now));
        Assert.False(PostgreSqlDatabaseProvider.IsLeftover(Old, null, Now));
        Assert.False(PostgreSqlDatabaseProvider.IsLeftover(Old, marker + " ", Now));
        Assert.False(PostgreSqlDatabaseProvider.IsLeftover("alexandria_test", marker, Now));
        Assert.True(Now - new DateTimeOffset(2026, 11, 27, 13, 0, 0, TimeSpan.Zero) < PostgreSqlDatabaseProvider.LeftoverAge);
    }
}
