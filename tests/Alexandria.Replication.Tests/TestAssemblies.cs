using System.Reflection;

namespace Alexandria.Replication.Tests;

/// <summary>The test assemblies of the solution that carry rule and case tests.</summary>
internal static class TestAssemblies
{
    /// <summary>To inspect another assembly, add one line naming a type in it.</summary>
    public static IReadOnlyList<Assembly> All { get; } =
    [
        typeof(TestAssemblies).Assembly,
    ];
}
