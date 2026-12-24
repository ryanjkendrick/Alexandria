using System.Text.RegularExpressions;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

/// <summary>The tables of data-model.md: the entities with their fields, and which column of "Replicated versus site-local tables" each is in.</summary>
internal sealed partial record DataModelDocument(
    IReadOnlyDictionary<string, IReadOnlyList<string>> Fields, IReadOnlySet<string> Replicated, IReadOnlySet<string> SiteLocal)
{
    public static DataModelDocument Load()
    {
        var lines = File.ReadAllLines(Path.Combine(RepoLayout.Root, "docs", "architecture", "data-model.md"));
        var fields = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var cells in Rows(Section(lines, "## Entities")))
        {
            var names = Quoted().Matches(cells[0]).Select(m => m.Groups[1].Value).ToList();
            if (names.Count == 0)
            {
                continue;
            }

            // A row for two entities separates their fields by a semicolon.
            var parts = names.Count == 1 ? [cells[1]] : OutsideParentheses(cells[1]).Split(';');
            for (var i = 0; i < names.Count; i++)
            {
                fields.Add(names[i], [.. Quoted().Matches(OutsideParentheses(parts[i])).Select(m => m.Groups[1].Value)]);
            }
        }

        var columns = Rows(Section(lines, "## Replicated versus site-local tables")).Single(c => c[0].Contains("Principal", StringComparison.Ordinal));
        return new DataModelDocument(fields, Names(columns[0]), Names(columns[1]));
    }

    private static HashSet<string> Names(string cell) =>
        OutsideParentheses(cell).Split(',').Select(n => n.Trim()).ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<string> Section(IEnumerable<string> lines, string heading) =>
        lines.SkipWhile(l => l != heading).Skip(1).TakeWhile(l => !l.StartsWith("## ", StringComparison.Ordinal));

    private static IEnumerable<string[]> Rows(IEnumerable<string> lines) => lines
        .Where(l => l.StartsWith('|') && !l.StartsWith("|--", StringComparison.Ordinal))
        .Select(l => l.Split('|')[1..^1])
        .Select(c => c.Select(x => x.Trim()).ToArray());

    // What a field means or may hold stands in parentheses after its name.
    private static string OutsideParentheses(string text)
    {
        for (var before = string.Empty; before != text;)
        {
            before = text;
            text = Innermost().Replace(text, string.Empty);
        }

        return text;
    }

    [GeneratedRegex("`([A-Za-z]+)`")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"\([^()]*\)")]
    private static partial Regex Innermost();
}
