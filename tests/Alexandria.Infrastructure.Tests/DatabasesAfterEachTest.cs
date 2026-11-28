using Alexandria.Simulation.Hosting;

// Whatever PostgreSQL databases a test was given and did not dispose are given back when it ends,
// however it ended, so that its connections and its admission are the run's again (engine.md,
// "Connections").
[assembly: ReleaseDatabasesLeftByTest]

namespace Alexandria.Infrastructure.Tests;

public sealed class DatabasesAfterEachTest
{
    [Fact]
    public void Every_test_of_this_assembly_gives_back_the_databases_it_leaves()
    {
        Assert.True(ReleaseDatabasesLeftByTestAttribute.Began(TestContext.Current.Test!), "the attribute that releases what a test leaves did not run before this test");
    }
}
