using Alexandria.Testing;

namespace Alexandria.Core.Tests.Architecture;

/// <summary>
/// The compiled assemblies of src, found beside their projects. Core.Tests references every src project
/// (most for build order only, without referencing their assemblies), so each is built before a test runs.
/// </summary>
internal static class SourceAssemblies
{
    public static IReadOnlyList<(string Name, string Path)> All()
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var framework = output.Name;
        var configuration = output.Parent!.Name;
        return [.. Directory.EnumerateFiles(RepoLayout.Source, "*.csproj", SearchOption.AllDirectories)
            .Select(p => Path.GetFileNameWithoutExtension(p))
            .Order(StringComparer.Ordinal)
            .Select(name => (name, Path.Combine(RepoLayout.Source, name, "bin", configuration, framework, name + ".dll")))];
    }

    /// <summary>Fails, naming each, when an assembly of src was not found and so would not be scanned.</summary>
    public static IReadOnlyList<(string Name, string Path)> AllOrFail()
    {
        var assemblies = All();
        var missing = assemblies.Where(a => !File.Exists(a.Path)).ToList();
        Assert.True(
            missing.Count == 0,
            "These src assemblies were not found, so they were not scanned; give Alexandria.Core.Tests a ProjectReference with " +
            "ReferenceOutputAssembly=\"false\" to each, and build the solution: " + string.Join(", ", missing.Select(m => $"{m.Name} ({m.Path})")));
        Assert.NotEmpty(assemblies);
        return assemblies;
    }
}
