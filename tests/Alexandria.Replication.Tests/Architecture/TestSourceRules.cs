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

    /// <summary>The marker xUnit v3 puts in the reason of a test that skips itself while it runs.</summary>
    public const string DynamicSkipMarker = "$Xunit" + "DynamicSkip$";

    /// <summary>Attributes allowed on an assembly of a test project; anything else could change how tests run.</summary>
    public static IReadOnlyList<string> AllowedAssemblyAttributes { get; } = ["InternalsVisibleTo"];

    /// <summary>
    /// The other ways a test can fail to run that reflection does not show, found in a file outside
    /// <c>tests/Alexandria.Testing</c>: any mention of <c>SkipException</c>; the dynamic-skip marker (searched in
    /// the raw text); <c>Skip =</c> or <c>Explicit =</c> in a file that uses <c>TheoryDataRow</c> (a deliberately
    /// blunt match: it also catches such an initialiser in any attribute of that file); an assembly-level
    /// attribute not on <see cref="AllowedAssemblyAttributes"/>; and a class deriving from
    /// <c>BeforeAfterTestAttribute</c>.
    /// </summary>
    public static IReadOnlyList<SourceHit> FindOtherSkipMechanisms(string file, string source)
    {
        var text = SourceText.StripCommentsAndStrings(source);
        var hits = new List<SourceHit>();

        foreach (Match match in SkipExceptionRegex().Matches(text))
        {
            hits.Add(new SourceHit(file, LineOf(text, match.Index), "SkipException"));
        }

        var marker = source.IndexOf(DynamicSkipMarker, StringComparison.Ordinal);
        if (marker >= 0)
        {
            hits.Add(new SourceHit(file, LineOf(source, marker), DynamicSkipMarker));
        }

        if (TheoryDataRowRegex().IsMatch(text))
        {
            foreach (Match match in RowSkipRegex().Matches(text))
            {
                hits.Add(new SourceHit(file, LineOf(text, match.Index), $"TheoryDataRow file with {match.Groups["name"].Value} ="));
            }
        }

        foreach (Match match in AssemblyAttributeRegex().Matches(text))
        {
            foreach (var name in AttributeNames(match.Groups["body"].Value))
            {
                var simple = name[(name.LastIndexOf('.') + 1)..];
                simple = simple.EndsWith("Attribute", StringComparison.Ordinal) ? simple[..^"Attribute".Length] : simple;
                if (!AllowedAssemblyAttributes.Contains(simple))
                {
                    hits.Add(new SourceHit(file, LineOf(text, match.Index), "[assembly: " + name + "]"));
                }
            }
        }

        foreach (Match match in BeforeAfterRegex().Matches(text))
        {
            hits.Add(new SourceHit(file, LineOf(text, match.Index), "class deriving from BeforeAfterTestAttribute"));
        }

        return hits;
    }

    // The attribute names in the body of an attribute list, ignoring argument lists.
    private static IEnumerable<string> AttributeNames(string body)
    {
        var depth = 0;
        var current = new System.Text.StringBuilder();
        foreach (var c in body)
        {
            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                yield return current.ToString().Trim();
                current.Clear();
            }
            else if (depth == 0)
            {
                current.Append(c);
            }
        }

        if (current.ToString().Trim().Length > 0)
        {
            yield return current.ToString().Trim();
        }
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

    [GeneratedRegex(@"\bSkipException\b")]
    private static partial Regex SkipExceptionRegex();

    [GeneratedRegex(@"\bTheoryDataRow\b")]
    private static partial Regex TheoryDataRowRegex();

    [GeneratedRegex(@"\b(?<name>Skip|Explicit)\s*=(?!=)")]
    private static partial Regex RowSkipRegex();

    [GeneratedRegex(@"\[\s*assembly\s*:(?<body>[^\]]*)\]")]
    private static partial Regex AssemblyAttributeRegex();

    [GeneratedRegex(@"\bclass\s+\w+[^{;=]*:[^{;=]*\bBeforeAfterTest(?:Attribute)?\b")]
    private static partial Regex BeforeAfterRegex();

    [GeneratedRegex(@"\bAssert\s*\.\s*Skip(?:When|Unless)?\b")]
    private static partial Regex RuntimeSkipRegex();

    [GeneratedRegex(@"\busing\s+static\s+(?:global::)?(?:Xunit\.)?Assert\s*;")]
    private static partial Regex UsingStaticAssertRegex();

    [GeneratedRegex(@"(?<![\w.])(?:Alexandria\.Testing\.)?(?<name>CaseFact|CaseTheory|RuleFact|RuleTheory)(?:Attribute)?\s*[(\],]")]
    private static partial Regex CatalogueAttributeRegex();
}
