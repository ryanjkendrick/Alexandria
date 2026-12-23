using System.Text.RegularExpressions;

namespace Alexandria.Testing;

/// <summary>The numbers of the decisions in <c>docs/implementation/decisions.md</c>, which a test of a subject may name.</summary>
public sealed partial class DecisionLog
{
    private readonly HashSet<string> _numbers;

    private DecisionLog(IEnumerable<string> numbers)
    {
        _numbers = [.. numbers];
    }

    /// <summary>A log with no decisions.</summary>
    public static DecisionLog Empty { get; } = new([]);

    /// <summary>How many decisions were read.</summary>
    public int Count => _numbers.Count;

    /// <summary>Reads the log from the repository.</summary>
    public static DecisionLog Load() =>
        Parse(File.ReadAllText(Path.Combine(RepoLayout.Root, "docs", "implementation", "decisions.md")));

    /// <summary>Reads the first cell of every row of the log's table. Fails when it finds none.</summary>
    public static DecisionLog Parse(string document)
    {
        var numbers = RowRegex().Matches(document).Select(m => m.Groups["number"].Value).ToList();
        return numbers.Count > 0
            ? new DecisionLog(numbers)
            : throw new CatalogueException("The decision log has no row of the form '| number | date | ...'.");
    }

    /// <summary>True when the log has a decision of that number.</summary>
    public bool Has(string number) => _numbers.Contains(number);

    [GeneratedRegex(@"^\|\s*(?<number>[0-9]+)\s*\|\s*[0-9]{4}-[0-9]{2}-[0-9]{2}\s*\|", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex RowRegex();
}
