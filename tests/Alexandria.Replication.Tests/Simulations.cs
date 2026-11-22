using Alexandria.Simulation;

namespace Alexandria.Replication.Tests;

/// <summary>
/// The single entry point from which every specification test obtains its simulation factory.
/// Until the harness engine (package P0-5) replaces this body, it returns the contract's
/// not-implemented factory, so tests compile and every call into a world throws.
/// </summary>
public static class Simulations
{
    public static ISimulationFactory Factory { get; } = new NotImplementedSimulationFactory();
}
