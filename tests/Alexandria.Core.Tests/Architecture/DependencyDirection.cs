using System.Xml.Linq;

namespace Alexandria.Core.Tests.Architecture;

/// <summary>
/// The project references the overview (section 5) allows. Dependency direction is strictly inwards:
/// Core depends on nothing; the feature libraries depend on Core; the two hosts that compose the
/// system depend on everything but each other and the inference host; the inference host shares only
/// the contracts project.
/// </summary>
internal static class DependencyDirection
{
    private static readonly string[] FeatureLibraries =
        ["Alexandria.Infrastructure", "Alexandria.Documents", "Alexandria.Assistant", "Alexandria.Replication", "Alexandria.Jobs"];

    private static readonly string[] Composers = ["Alexandria.Web", "Alexandria.Cli"];

    /// <summary>For each project under <c>src</c>, the projects it may reference.</summary>
    public static IReadOnlyDictionary<string, IReadOnlySet<string>> Allowed { get; } = BuildAllowed();

    /// <summary>Reads the project references of every project file under a <c>src</c> directory.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> ReadReferences(string sourceDirectory)
    {
        var references = new Dictionary<string, IReadOnlyList<string>>();
        foreach (var file in Directory.EnumerateFiles(sourceDirectory, "*.csproj", SearchOption.AllDirectories))
        {
            references[Path.GetFileNameWithoutExtension(file)] = ReferencesIn(File.ReadAllText(file));
        }

        return references;
    }

    /// <summary>The project names referenced by the text of a project file.</summary>
    public static IReadOnlyList<string> ReferencesIn(string projectXml) =>
        [.. XDocument.Parse(projectXml)
            .Descendants("ProjectReference")
            .Select(e => (string?)e.Attribute("Include") ?? throw new InvalidOperationException("A ProjectReference has no Include."))
            .Select(include => Path.GetFileNameWithoutExtension(include.Replace('\\', '/')))];

    /// <summary>Every reference that is not allowed, and every project the map does not know.</summary>
    public static IReadOnlyList<string> Violations(
        IReadOnlyDictionary<string, IReadOnlyList<string>> references,
        IReadOnlyDictionary<string, IReadOnlySet<string>> allowed)
    {
        var violations = new List<string>();
        foreach (var (project, referenced) in references.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!allowed.TryGetValue(project, out var permitted))
            {
                violations.Add($"{project} is not in the dependency map; add it to DependencyDirection with the references the overview allows.");
                continue;
            }

            violations.AddRange(referenced
                .Where(r => !permitted.Contains(r))
                .Select(r => $"{project} references {r}, which the overview does not allow."));
        }

        return violations;
    }

    private static Dictionary<string, IReadOnlySet<string>> BuildAllowed()
    {
        var map = new Dictionary<string, IReadOnlySet<string>>
        {
            ["Alexandria.Core"] = new HashSet<string>(),
            ["Alexandria.Inference.Contracts"] = new HashSet<string>(),
            ["Alexandria.Inference"] = new HashSet<string> { "Alexandria.Inference.Contracts" },
        };

        foreach (var library in FeatureLibraries)
        {
            map[library] = new HashSet<string> { "Alexandria.Core" };
        }

        foreach (var composer in Composers)
        {
            map[composer] = new HashSet<string>(
                ["Alexandria.Core", .. FeatureLibraries, "Alexandria.Inference.Contracts"]);
        }

        return map;
    }
}
