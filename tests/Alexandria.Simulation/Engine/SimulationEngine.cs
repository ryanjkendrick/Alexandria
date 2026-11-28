using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Engine;

/// <summary>
/// The harness engine: creates worlds of simulated sites, each instance a host of
/// <paramref name="product"/> on a database of <paramref name="databases"/>.
/// <paramref name="raceWatchdog"/> bounds how long a race may make no progress before it fails as
/// stalled: under the cooperative scheduler, how long a granted action may run without parking or
/// ending (10 seconds when not given); on two threads, how long no action reaches its next stop (60
/// seconds when not given, since a real server under a whole run's load is slower than SQLite in memory).
/// </summary>
public sealed class SimulationEngine(ISiteProduct product, ISiteDatabaseProvider databases, TimeSpan? raceWatchdog = null)
    : ISimulationFactory
{
    public static readonly TimeSpan DefaultRaceWatchdog = TimeSpan.FromSeconds(10);

    public static readonly TimeSpan DefaultThreadedRaceWatchdog = TimeSpan.FromSeconds(60);

    private readonly ISiteProduct _product = product ?? throw new ArgumentNullException(nameof(product));
    private readonly ISiteDatabaseProvider _databases = databases ?? throw new ArgumentNullException(nameof(databases));
    private readonly TimeSpan _raceWatchdog = raceWatchdog is { } bound && bound > TimeSpan.Zero
        ? bound
        : raceWatchdog is null ? DefaultRaceWatchdog : throw new ArgumentOutOfRangeException(nameof(raceWatchdog));

    private readonly TimeSpan _threadedRaceWatchdog = raceWatchdog ?? DefaultThreadedRaceWatchdog;

    public async Task<ISimulation> CreateAsync(WorldSpec spec, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(spec.Sites);
        if (spec.Sites.Count != 2)
        {
            throw new ArgumentException("A phase 0 world has exactly two sites (ruling Q2).", nameof(spec));
        }

        if (spec.Sites.Any(s => string.IsNullOrWhiteSpace(s.Name)) || spec.Sites[0].Name == spec.Sites[1].Name)
        {
            throw new ArgumentException("The two sites of a world have names, and different ones.", nameof(spec));
        }

        var world = new SimulatedWorld(_product, _databases, spec, _raceWatchdog, _threadedRaceWatchdog);
        try
        {
            await world.Build(cancellationToken);
            return world;
        }
        catch (SiteHostNotImplementedException e)
        {
            await world.DisposeAsync();
            throw SimulatedWorld.Missing(e);
        }
        catch
        {
            await world.DisposeAsync();
            throw;
        }
    }
}
