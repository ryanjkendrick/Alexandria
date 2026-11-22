using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Engine;

/// <summary>
/// The harness engine: creates worlds of simulated sites, each instance a host of
/// <paramref name="product"/> on a database of <paramref name="databases"/>.
/// </summary>
public sealed class SimulationEngine(ISiteProduct product, ISiteDatabaseProvider databases) : ISimulationFactory
{
    private readonly ISiteProduct _product = product ?? throw new ArgumentNullException(nameof(product));
    private readonly ISiteDatabaseProvider _databases = databases ?? throw new ArgumentNullException(nameof(databases));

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

        var world = new SimulatedWorld(_product, _databases, spec);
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
