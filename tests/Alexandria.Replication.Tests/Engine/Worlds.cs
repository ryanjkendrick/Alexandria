using Alexandria.Core;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;

namespace Alexandria.Replication.Tests.Engine;

/// <summary>Worlds of the fake product, for the engine's own tests.</summary>
internal static class Worlds
{
    public static readonly SiteRef A = new("A");
    public static readonly SiteRef B = new("B");

    public static async Task<(SimulatedWorld World, FakeSite Site)> Create(
        WorldSpec? spec = null, Action<FakeSiteHost>? configure = null, ISiteDatabaseProvider? databases = null,
        TimeSpan? raceWatchdog = null)
    {
        var site = new FakeSite { OnCreate = configure };
        var engine = new SimulationEngine(site, databases ?? new SqliteMemoryDatabaseProvider(), raceWatchdog);
        var world = await engine.CreateAsync(spec ?? WorldSpec.TwoSites, TestContext.Current.CancellationToken);
        return ((SimulatedWorld)world, site);
    }

    /// <summary>A made-up stream of a site, for scripted selections.</summary>
    public static async Task<OriginStream> Stream(ISimulation world, SiteRef site, int number)
    {
        var state = await world.Observe.Replication(site);
        return new OriginStream(state.Site, new IncarnationId(new Guid(number, 0, 0x4000, 0x80, 0, 0, 0, 0, 0, 0, 1)));
    }

    public static CreateProject Project(ISimulation world, SiteRef site, string key) =>
        new(site, world.Administrator, key, "Project " + key);

    public static async Task<ClockReadings> Clocks(ISimulation world, SiteRef site) =>
        (await world.Observe.Replication(site)).Clocks;
}
