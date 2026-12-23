using System.Text.Json;
using System.Xml.Linq;

namespace Alexandria.Core.Tests.Architecture;

/// <summary>
/// The project references the overview (section 5) allows. Dependency direction is strictly inwards:
/// Core depends on nothing; the feature libraries depend on Core; the two hosts that compose the
/// system depend on everything but each other and the inference host; the inference host shares only
/// the contracts project. The program of the sandbox self-test depends on Core and Documents, as the
/// extraction child it stands in for does.
/// </summary>
/// <remarks>
/// Edges are read two ways, because each misses something the other sees. The project files give the
/// direct references as written; the committed <c>packages.lock.json</c> of each project lists every
/// project its restore resolved, whatever imported props, conditions or transitive references added.
/// In a lock file, entries of type <c>Project</c> are the project's whole closure (a reference of a
/// reference appears too), each carrying its own direct dependencies; a project with none has an empty
/// framework object.
/// </remarks>
internal static class DependencyDirection
{
    private static readonly string[] FeatureLibraries =
        ["Alexandria.Infrastructure", "Alexandria.Documents", "Alexandria.Assistant", "Alexandria.Replication", "Alexandria.Jobs"];

    private static readonly string[] Composers = ["Alexandria.Web", "Alexandria.Cli"];

    /// <summary>For each project under <c>src</c>, the projects it may reference directly.</summary>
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

    /// <summary>
    /// The project names referenced by the text of a project file. Elements are matched by local name
    /// (so a project file in an XML namespace is read) and an <c>Include</c> may hold several paths
    /// separated by semicolons.
    /// </summary>
    public static IReadOnlyList<string> ReferencesIn(string projectXml) =>
        [.. XDocument.Parse(projectXml)
            .Descendants()
            .Where(e => e.Name.LocalName == "ProjectReference")
            .SelectMany(e => ((string?)e.Attribute("Include") ?? throw new InvalidOperationException("A ProjectReference has no Include."))
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(include => Path.GetFileNameWithoutExtension(include.Replace('\\', '/')))];

    /// <summary>The names of elements in a project file that match any of <paramref name="localNames"/>.</summary>
    public static IReadOnlyList<string> ElementsNamed(string projectXml, params string[] localNames) =>
        [.. XDocument.Parse(projectXml).Descendants().Select(e => e.Name.LocalName).Where(localNames.Contains)];

    /// <summary>Every direct reference that is not allowed, and every project the map does not know.</summary>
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

    /// <summary>
    /// The projects that a lock file lists, each with the projects it depends on directly. Names are
    /// compared without regard to case, since the lock file lowercases the keys.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> LockedProjects(string lockJson)
    {
        var projects = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        using var document = JsonDocument.Parse(lockJson);
        foreach (var framework in document.RootElement.GetProperty("dependencies").EnumerateObject())
        {
            foreach (var entry in framework.Value.EnumerateObject())
            {
                if (entry.Value.GetProperty("type").GetString() != "Project")
                {
                    continue;
                }

                projects[entry.Name] = entry.Value.TryGetProperty("dependencies", out var dependencies)
                    ? [.. dependencies.EnumerateObject().Select(d => d.Name)]
                    : [];
            }
        }

        return projects;
    }

    /// <summary>True when a lock file lists nothing at all: no package and no project, in any framework.</summary>
    public static bool LockIsEmpty(string lockJson)
    {
        using var document = JsonDocument.Parse(lockJson);
        return document.RootElement.GetProperty("dependencies").EnumerateObject().All(f => !f.Value.EnumerateObject().Any());
    }

    /// <summary>
    /// What the lock file of each project shows that the overview does not allow: a project in its
    /// closure outside what the project may reach, and a dependency of any listed project outside what
    /// that project may reference. <paramref name="locks"/> maps a project name to the text of its lock file.
    /// </summary>
    public static IReadOnlyList<string> LockViolations(
        IReadOnlyDictionary<string, string> locks,
        IReadOnlyDictionary<string, IReadOnlySet<string>> allowed)
    {
        var violations = new List<string>();
        foreach (var (project, json) in locks.OrderBy(l => l.Key, StringComparer.Ordinal))
        {
            if (!allowed.ContainsKey(project))
            {
                violations.Add($"{project} is not in the dependency map; add it to DependencyDirection with the references the overview allows.");
                continue;
            }

            var reachable = Reachable(project, allowed);
            var locked = LockedProjects(json);
            foreach (var (name, dependencies) in locked.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (!reachable.Contains(name))
                {
                    violations.Add($"The lock file of {project} lists project {name}, which {project} may not depend on, directly or not.");
                }

                var canonical = allowed.Keys.FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
                if (canonical is null)
                {
                    continue;
                }

                // A project entry lists its packages beside its projects. Only the projects are edges
                // of the dependency direction; which packages a project may use is the business of the
                // dependency list, and of the rule that Alexandria.Core uses none at all.
                violations.AddRange(dependencies
                    .Where(d => (locked.ContainsKey(d) || allowed.Keys.Contains(d, StringComparer.OrdinalIgnoreCase))
                        && !allowed[canonical].Contains(d))
                    .Select(d => $"The lock file of {project} shows {canonical} depending on {d}, which the overview does not allow."));
            }
        }

        return violations;
    }

    private static HashSet<string> Reachable(string project, IReadOnlyDictionary<string, IReadOnlySet<string>> allowed)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>(allowed[project]);
        while (pending.Count > 0)
        {
            var next = pending.Pop();
            if (seen.Add(next) && allowed.TryGetValue(next, out var onward))
            {
                foreach (var project2 in onward)
                {
                    pending.Push(project2);
                }
            }
        }

        return seen;
    }

    private static Dictionary<string, IReadOnlySet<string>> BuildAllowed()
    {
        var map = new Dictionary<string, IReadOnlySet<string>>
        {
            ["Alexandria.Core"] = new HashSet<string>(),
            ["Alexandria.Inference.Contracts"] = new HashSet<string>(),
            ["Alexandria.Inference"] = new HashSet<string> { "Alexandria.Inference.Contracts" },

            // It runs as the extraction child, through the entry point in Documents (ADR-0015).
            ["Alexandria.SandboxSelfTest"] = new HashSet<string> { "Alexandria.Core", "Alexandria.Documents" },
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

        // The command-line program carries the self-test's program into the installation; it uses nothing of it.
        ((HashSet<string>)map["Alexandria.Cli"]).Add("Alexandria.SandboxSelfTest");

        return map;
    }
}
