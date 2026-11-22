using System.Text.RegularExpressions;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Architecture;

/// <summary>A source line that breaks a rule about how tests are written.</summary>
public sealed record SourceHit(string File, int Line, string What);

/// <summary>Rules about the source of the test projects, which reflection cannot see.</summary>
public static partial class TestSourceRules
{
    /// <summary>Every C# file under <c>tests</c>, as a path relative to it with forward slashes.</summary>
    public static IEnumerable<(string Relative, string Text)> Files()
    {
        foreach (var path in Directory.EnumerateFiles(RepoLayout.Tests, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(RepoLayout.Tests, path).Replace('\\', '/');
            if (relative.Contains("/obj/", StringComparison.Ordinal) || relative.Contains("/bin/", StringComparison.Ordinal))
            {
                continue;
            }

            yield return (relative, File.ReadAllText(path));
        }
    }

    /// <summary>Calls of <c>Assert.Skip</c>, <c>SkipWhen</c> and <c>SkipUnless</c>, and <c>using static Xunit.Assert</c>.</summary>
    public static IReadOnlyList<SourceHit> FindRuntimeSkips(string file, string source)
    {
        var text = SourceText.StripCommentsAndStrings(source);
        var hits = new List<SourceHit>();
        foreach (Match match in RuntimeSkipRegex().Matches(text))
        {
            hits.Add(new SourceHit(file, LineOf(text, match.Index), Regex.Replace(match.Value, @"\s+", string.Empty)));
        }

        foreach (Match match in UsingStaticAssertRegex().Matches(text))
        {
            hits.Add(new SourceHit(file, LineOf(text, match.Index), "using static Xunit.Assert"));
        }

        return hits;
    }

    /// <summary>
    /// Uses of the four catalogue attributes. The caller decides which projects are expected to hold them.
    /// </summary>
    public static IReadOnlyList<SourceHit> FindCatalogueAttributeUses(string file, string source)
    {
        var text = SourceText.StripCommentsAndStrings(source);
        return [.. CatalogueAttributeRegex().Matches(text)
            .Select(m => new SourceHit(file, LineOf(text, m.Index), m.Groups["name"].Value))];
    }

    private static int LineOf(string text, int index) => text.AsSpan(0, index).Count((char)10) + 1;

    /// <summary>The project a file belongs to: the first directory under <c>tests</c>.</summary>
    public static string ProjectOf(string relative) => relative.Split('/')[0];

    [GeneratedRegex(@"\bAssert\s*\.\s*Skip(?:When|Unless)?\b")]
    private static partial Regex RuntimeSkipRegex();

    [GeneratedRegex(@"\busing\s+static\s+(?:global::)?(?:Xunit\.)?Assert\s*;")]
    private static partial Regex UsingStaticAssertRegex();

    [GeneratedRegex(@"(?<![\w.])(?:Alexandria\.Testing\.)?(?<name>CaseFact|CaseTheory|RuleFact|RuleTheory)(?:Attribute)?\s*[(\],]")]
    private static partial Regex CatalogueAttributeRegex();
}
