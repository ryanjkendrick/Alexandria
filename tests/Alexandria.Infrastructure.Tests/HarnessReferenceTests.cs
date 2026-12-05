using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Alexandria.Infrastructure.Tests;

// The store's tests reference the simulation assembly for its database providers alone (P0-19): the
// assembly also holds the engine and the reference model, and nothing of either may judge the store.
// Every type this assembly refers to in the simulation assembly is read from its metadata.
public sealed class HarnessReferenceTests
{
    [Fact]
    public void The_store_tests_use_the_harness_for_its_databases_and_nothing_else()
    {
        using var file = File.OpenRead(typeof(HarnessReferenceTests).Assembly.Location);
        using var pe = new PEReader(file);
        var metadata = pe.GetMetadataReader();

        var used = metadata.TypeReferences
            .Select(handle => metadata.GetTypeReference(handle))
            .Select(type => metadata.GetString(type.Namespace))
            .Where(ns => ns.StartsWith("Alexandria.Simulation", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(used);
        Assert.All(used, ns => Assert.Contains(ns, new[] { "Alexandria.Simulation.Hosting", "Alexandria.Simulation.Product" }));
    }
}
