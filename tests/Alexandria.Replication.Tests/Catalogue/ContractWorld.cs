using System.Reflection;
using Alexandria.Simulation;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;

namespace Alexandria.Replication.Tests.Catalogue;

/// <summary>
/// What makes the contract's world of sites: whatever makes or is a simulation, its observer, an action, or a
/// product or a host the engine runs. A test that names a member of any of these, on its way, uses the world, and
/// the reference model could answer it. The static members of <see cref="ProductSite"/> are not it: they give the
/// settings of a database to the product's own tests.
/// </summary>
internal static class ContractWorld
{
    private static readonly Type[] Roots =
    [
        typeof(ISimulationFactory), typeof(ISimulation), typeof(ISimulationObserver), typeof(SimulationAction), typeof(ISiteProduct), typeof(ISiteHost),
    ];

    public static bool Holds(MemberInfo member)
    {
        var type = member as Type ?? member.DeclaringType;
        return Roots.Any(r => r.IsAssignableFrom(type)) && !(type == typeof(ProductSite) && member is MethodBase { IsStatic: true });
    }
}
