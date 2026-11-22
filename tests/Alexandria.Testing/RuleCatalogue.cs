using System.Text.RegularExpressions;

namespace Alexandria.Testing;

/// <summary>A rule of the rules document.</summary>
public sealed record RuleDefinition(string Id, string Title);

/// <summary>A case of the rules document: its rules and the phases in which it is demonstrated.</summary>
public sealed record CaseDefinition(
    string Id,
    string Title,
    IReadOnlyList<string> Rules,
    IReadOnlyList<string> Phases);

/// <summary>
/// Every rule and every case of the rules document, read from the document itself.
/// </summary>
public sealed partial class RuleCatalogue
{
    private const string ResourceName = "convergence-rules.md";
    private const string EveryPhaseCell = "0, then every phase";

    private readonly Dictionary<string, RuleDefinition> _rules;
    private readonly Dictionary<string, CaseDefinition> _cases;

    private RuleCatalogue(List<RuleDefinition> rules, List<CaseDefinition> cases)
    {
        Rules = rules;
        Cases = cases;
        _rules = rules.ToDictionary(r => r.Id, StringComparer.Ordinal);
        _cases = cases.ToDictionary(c => c.Id, StringComparer.Ordinal);
    }

    /// <summary>Every rule, in document order.</summary>
    public IReadOnlyList<RuleDefinition> Rules { get; }

    /// <summary>Every case, in document order.</summary>
    public IReadOnlyList<CaseDefinition> Cases { get; }

    /// <summary>Reads the copy of the rules document embedded in this assembly.</summary>
    public static RuleCatalogue Load()
    {
        using var stream = typeof(RuleCatalogue).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new CatalogueException($"The embedded resource '{ResourceName}' is missing.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>Reads a rules document. Fails on anything it cannot parse.</summary>
    public static RuleCatalogue Parse(string document)
    {
        var rules = new List<RuleDefinition>();
        var cases = new List<CaseDefinition>();
        var inCases = false;
        var number = 0;

        foreach (var raw in document.Split('\n'))
        {
            number++;
            var line = raw.TrimEnd('\r');

            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                inCases = line.Trim() == "## Cases";
                continue;
            }

            if (inCases)
            {
                if (line.StartsWith('|'))
                {
                    ParseCaseRow(line, number, cases);
                }

                continue;
            }

            if (RuleLikeRegex().IsMatch(line))
            {
                var match = RuleHeadingRegex().Match(line);
                if (!match.Success)
                {
                    throw new CatalogueException($"Line {number}: cannot parse the rule heading '{Shorten(line)}'.");
                }

                var id = match.Groups["id"].Value;
                if (rules.Any(r => r.Id == id))
                {
                    throw new CatalogueException($"Line {number}: duplicate rule identifier {id}.");
                }

                rules.Add(new RuleDefinition(id, match.Groups["title"].Value));
            }
        }

        if (rules.Count == 0)
        {
            throw new CatalogueException("The document defines no rules.");
        }

        if (cases.Count == 0)
        {
            throw new CatalogueException("The document has no Cases section with case rows.");
        }

        var known = rules.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var @case in cases)
        {
            foreach (var rule in @case.Rules.Where(r => !known.Contains(r)))
            {
                throw new CatalogueException($"Case {@case.Id} names rule {rule}, which does not exist.");
            }
        }

        return new RuleCatalogue(rules, cases);
    }

    /// <summary>True when the rule exists.</summary>
    public bool HasRule(string id) => _rules.ContainsKey(id);

    /// <summary>The case with this identifier, or null.</summary>
    public CaseDefinition? FindCase(string id) => _cases.GetValueOrDefault(id);

    /// <summary>
    /// The earliest phase in which any case that names the rule is due, or null when no case names it.
    /// </summary>
    public string? EarliestPhase(string ruleId) =>
        Cases.Where(c => c.Rules.Contains(ruleId))
            .SelectMany(c => c.Phases)
            .OrderBy(Phases.Order)
            .FirstOrDefault();

    private static void ParseCaseRow(string line, int number, List<CaseDefinition> cases)
    {
        var cells = line.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray();
        if (cells.All(c => c.Length > 0 && c.All(ch => ch is '-' or ':')))
        {
            return;
        }

        if (cells.Length == 4 && cells[0] == "Id")
        {
            return;
        }

        if (cells.Length != 4)
        {
            throw new CatalogueException(
                $"Line {number}: a case row needs four cells, found {cells.Length}: '{Shorten(line)}'.");
        }

        if (!CaseIdRegex().IsMatch(cells[0]))
        {
            throw new CatalogueException($"Line {number}: '{cells[0]}' is not a case identifier.");
        }

        if (cases.Any(c => c.Id == cells[0]))
        {
            throw new CatalogueException($"Line {number}: duplicate case identifier {cells[0]}.");
        }

        if (cells[1].Length == 0)
        {
            throw new CatalogueException($"Line {number}: case {cells[0]} has no text.");
        }

        var caseRules = SplitList(cells[2]);
        if (caseRules.Count == 0 || caseRules.Any(r => !RuleIdRegex().IsMatch(r)))
        {
            throw new CatalogueException($"Line {number}: case {cells[0]} has an unreadable rule list '{cells[2]}'.");
        }

        if (caseRules.Distinct().Count() != caseRules.Count)
        {
            throw new CatalogueException($"Line {number}: case {cells[0]} lists a rule twice.");
        }

        var phases = cells[3] == EveryPhaseCell ? [.. Phases.All] : SplitList(cells[3]);
        if (phases.Count == 0 || phases.Any(p => !Phases.IsValid(p)) || phases.Distinct().Count() != phases.Count)
        {
            throw new CatalogueException($"Line {number}: case {cells[0]} has an unreadable phase cell '{cells[3]}'.");
        }

        cases.Add(new CaseDefinition(cells[0], cells[1], caseRules, phases));
    }

    private static List<string> SplitList(string cell) =>
        [.. cell.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0)];

    private static string Shorten(string line) => line.Length <= 80 ? line : line[..80] + "...";

    [GeneratedRegex(@"^\*\*[A-Z]-\d")]
    private static partial Regex RuleLikeRegex();

    [GeneratedRegex(@"^\*\*(?<id>[A-Z]-\d+)\. (?<title>[^*]+?)\*\*")]
    private static partial Regex RuleHeadingRegex();

    [GeneratedRegex(@"^C-\d{3}$")]
    private static partial Regex CaseIdRegex();

    [GeneratedRegex(@"^[A-Z]-\d+$")]
    private static partial Regex RuleIdRegex();
}
