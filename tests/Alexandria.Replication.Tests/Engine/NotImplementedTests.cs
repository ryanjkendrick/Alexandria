using Alexandria.Core;
using Alexandria.Simulation;
using Alexandria.Simulation.Hosting;
using static Alexandria.Replication.Tests.Engine.Worlds;

namespace Alexandria.Replication.Tests.Engine;

// The engine's own tests (P0-5): a member the site host does not implement yet surfaces as the
// NotImplementedException the contract's stand-in throws. They name no rule and no case.
public class NotImplementedTests
{
    [Fact]
    public async Task A_write_the_host_does_not_implement_is_not_implemented()
    {
        var (world, site) = await Create();
        await using var _ = world;
        site[A].Missing.Add(nameof(ISiteHost.Write));

        var error = await Assert.ThrowsAsync<NotImplementedException>(() => world.Act(Project(world, A, "k")));

        Assert.IsType<SiteHostNotImplementedException>(error.InnerException);
        Assert.Contains("Write", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_observation_or_an_exchange_the_host_does_not_implement_is_not_implemented()
    {
        var (world, site) = await Create();
        await using var _ = world;
        site[B].Missing.Add(nameof(ISiteHost.State));
        site[A].Missing.Add(nameof(ISiteHost.OpenPull));

        await Assert.ThrowsAsync<NotImplementedException>(() => world.Observe.State(B));
        await Assert.ThrowsAsync<NotImplementedException>(() => world.Act(Pull.Everything(A, B)));
        await Assert.ThrowsAsync<NotImplementedException>(() => world.Act(new Settle()));
    }

    [Fact]
    public async Task A_world_whose_host_cannot_start_is_not_implemented()
    {
        await Assert.ThrowsAsync<NotImplementedException>(() => Create(configure: host => host.Missing.Add(nameof(ISiteHost.Initialise))));
        await Assert.ThrowsAsync<NotImplementedException>(() => Create(configure: host => host.Missing.Add(nameof(ISiteHost.LoadSeed))));
    }

    [Fact]
    public async Task An_action_of_a_race_the_host_does_not_implement_is_not_implemented()
    {
        var (world, site) = await Create();
        await using var _ = world;
        site[A].Missing.Add(nameof(ISiteHost.Write));
        var spec = new RaceSpec<WriteOutcome<EntityRef>, Done>(
            "write and clock",
            (w, i) => Task.FromResult(new RacePair<WriteOutcome<EntityRef>, Done>(
                Project(w, A, "k"), new ChangeClock(null, new ClockStep.Elapse(TimeSpan.FromSeconds(1))))));

        await Assert.ThrowsAsync<NotImplementedException>(() => world.Race(spec));
    }

    [Fact]
    public async Task The_entry_point_gives_the_engine_over_the_product_which_implements_every_job()
    {
        // From P0-8 the product builds a world, from P0-9 it exchanges and observes its registers,
        // from P0-12 its projections, from P0-15 its derived rows and two of its jobs, and from P0-16
        // retention and the pruning of the change log: every job runs, and on a new world does nothing.
        await using var world = await Simulations.For(null).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken);
        foreach (var job in Enum.GetValues<SiteJob>())
        {
            var report = await world.Act(new RunJob(A, job));
            Assert.Equal(job, report.Job);
            Assert.Empty(report.PurgesIssued);
            Assert.Empty(report.ChangesPruned);
        }

        // PostgreSQL asked for with no connection string fails at once and says what to set; with one, the
        // engine is made over the product without reaching the server, which the first world does.
        var missing = Assert.Throws<InvalidOperationException>(() => Simulations.For("postgres", postgres: null));
        Assert.Contains("ALEXANDRIA_TEST_POSTGRES", missing.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => Simulations.For("Postgres", postgres: " "));
        Assert.IsType<Alexandria.Simulation.Engine.SimulationEngine>(Simulations.For("postgres", "Host=db.example;Database=postgres"));
        Assert.Throws<InvalidOperationException>(() => Simulations.For("oracle"));
        Assert.IsType<Alexandria.Simulation.Engine.SimulationEngine>(Simulations.For("SQLite"));
    }
}
