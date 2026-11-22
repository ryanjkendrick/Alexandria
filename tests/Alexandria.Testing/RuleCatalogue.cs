using System.Text.RegularExpressions;

namespace Alexandria.Testing;

/// <summary>A rule of the rules document. A withdrawn rule keeps its number and is required by nothing.</summary>
public sealed record RuleDefinition(string Id, string Title, bool IsWithdrawn = false);

/// <summary>
/// A case of the rules document: its rules and the phases in which it is demonstrated. A withdrawn
/// case keeps its number, has no phases and is required by nothing.
/// </summary>
public sealed record CaseDefinition(
    string Id,
    string Title,
    IReadOnlyList<string> Rules,
    IReadOnlyList<string> Phases,
    bool IsWithdrawn = false);

/// <summary>
/// Every rule and every case of the rules document, read from the document itself.
/// </summary>
public sealed partial class RuleCatalogue
{
    private const string ResourceName = "convergence-rules.md";
    private const string EveryPhaseCell = "0, then every phase";
    private const string WithdrawnCell = "withdrawn";
    private const string WithdrawnTitle = "Withdrawn.";

    private readonly Dictionary<string, RuleDefinition> _rules;
    private readonly Dictionary<string, CaseDefinition> _cases;

    private RuleCatalogue(List<RuleDefinition> rules, List<CaseDefinition> cases)
    {
        Rules = rules;
        Cases = cases;
        _rules = rules.ToDictionary(r => r.Id, StringComparer.Ordinal);
        _cases = cases.ToDictionary(c => c.Id, StringComparer.Ordinal);
    }

    /// <summary>Every rule, withdrawn ones included, in document order.</summary>
    public IReadOnlyList<RuleDefinition> Rules { get; }

    /// <summary>Every case, withdrawn ones included, in document order.</summary>
    public IReadOnlyList<CaseDefinition> Cases { get; }

    /// <summary>The rules that are not withdrawn.</summary>
    public IEnumerable<RuleDefinition> LiveRules => Rules.Where(r => !r.IsWithdrawn);

    /// <summary>The cases that are not withdrawn.</summary>
    public IEnumerable<CaseDefinition> LiveCases => Cases.Where(c => !c.IsWithdrawn);

    /// <summary>Reads the copy of the rules document embedded in this assembly.</summary>
    public static RuleCatalogue Load()
    {
        using var stream = typeof(RuleCatalogue).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new CatalogueException($"The embedded resource '{ResourceName}' is missing.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>Reads a rules document. Fails on anything it cannot parse; nothing is skipped silently.</summary>
    public static RuleCatalogue Parse(string document)
    {
        var rules = new List<RuleDefinition>();
        var cases = new List<CaseDefinition>();
        var inCases = false;
        var casesSeen = false;
        var number = 0;
        var lines = document.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();

        var fenced = FencedLines(lines);

        foreach (var line in lines)
        {
            number++;
            if (fenced[number - 1])
            {
                continue;
            }

            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                inCases = line.Trim() == "## Cases";
                casesSeen |= inCases;
                continue;
            }

            if (inCases)
            {
                if (RuleShapedRegex().IsMatch(line))
                {
                    throw new CatalogueException(
                        $"Line {number}: a rule heading inside the Cases section: '{Shorten(line)}'.");
                }

                if (line.TrimStart().StartsWith('|'))
                {
                    ParseCaseRow(line, number, cases);
                }
                else if (line.Contains("| C-", StringComparison.Ordinal) || CaseIdFirstRegex().IsMatch(line))
                {
                    throw new CatalogueException(
                        $"Line {number}: a line that looks like a case row but does not start with a pipe: '{Shorten(line)}'.");
                }

                continue;
            }

            if (CaseRowShapedRegex().IsMatch(line))
            {
                throw new CatalogueException($"Line {number}: a case row outside the Cases section: '{Shorten(line)}'.");
            }

            if (!RuleShapedRegex().IsMatch(line))
            {
                continue;
            }

            if (casesSeen)
            {
                throw new CatalogueException($"Line {number}: a rule heading after the Cases section: '{Shorten(line)}'.");
            }

            var match = RuleHeadingRegex().Match(line);
            if (!match.Success)
            {
                throw new CatalogueException(
                    $"Line {number}: cannot parse the rule heading '{Shorten(line)}'; " +
                    "it must start the line as **X-n. Title.** with one capital letter.");
            }

            var id = match.Groups["id"].Value;
            if (id[0] == 'C')
            {
                throw new CatalogueException($"Line {number}: rule {id} uses the letter C, which belongs to case identifiers.");
            }

            if (rules.Any(r => r.Id == id))
            {
                throw new CatalogueException($"Line {number}: duplicate rule identifier {id}.");
            }

            var title = match.Groups["title"].Value;
            if (title.StartsWith("Withdrawn", StringComparison.OrdinalIgnoreCase) && title != WithdrawnTitle)
            {
                throw new CatalogueException(
                    $"Line {number}: rule {id} has a title that starts with Withdrawn but is not exactly '{WithdrawnTitle}'.");
            }

            rules.Add(new RuleDefinition(id, title, title == WithdrawnTitle));
        }

        if (rules.Count == 0)
        {
            throw new CatalogueException("The document defines no rules.");
        }

        if (cases.Count == 0)
        {
            throw new CatalogueException("The document has no Cases section with case rows.");
        }

        CheckNumbering(rules, cases);

        var known = rules.ToDictionary(r => r.Id, StringComparer.Ordinal);
        foreach (var @case in cases)
        {
            foreach (var rule in @case.Rules)
            {
                if (!known.TryGetValue(rule, out var definition))
                {
                    throw new CatalogueException($"Case {@case.Id} names rule {rule}, which does not exist.");
                }

                if (definition.IsWithdrawn && !@case.IsWithdrawn)
                {
                    throw new CatalogueException($"Case {@case.Id} names rule {rule}, which is withdrawn.");
                }
            }
        }

        number = 0;
        foreach (var line in lines)
        {
            number++;
            if (fenced[number - 1])
            {
                continue;
            }

            foreach (Match token in RuleTokenRegex().Matches(line))
            {
                if (!token.Value.StartsWith("C-", StringComparison.Ordinal) && !known.ContainsKey(token.Value))
                {
                    throw new CatalogueException(
                        $"Line {number}: {token.Value} looks like a rule identifier but no rule defines it.");
                }
            }
        }

        return new RuleCatalogue(rules, cases);
    }

    /// <summary>True when the rule exists, withdrawn or not.</summary>
    public bool HasRule(string id) => _rules.ContainsKey(id);

    /// <summary>True when the rule exists and is withdrawn.</summary>
    public bool IsWithdrawnRule(string id) => _rules.TryGetValue(id, out var rule) && rule.IsWithdrawn;

    /// <summary>The case with this identifier, withdrawn or not, or null.</summary>
    public CaseDefinition? FindCase(string id) => _cases.GetValueOrDefault(id);

    /// <summary>
    /// The earliest phase in which any live case that names the rule is due. A live rule that no case
    /// names is held from phase 0. A withdrawn rule has none.
    /// </summary>
    public string? EarliestPhase(string ruleId)
    {
        if (!_rules.TryGetValue(ruleId, out var rule) || rule.IsWithdrawn)
        {
            return null;
        }

        return LiveCases.Where(c => c.Rules.Contains(ruleId))
            .SelectMany(c => c.Phases)
            .OrderBy(Phases.Order)
            .FirstOrDefault() ?? Phases.All[0];
    }

    // Lines between fences, and the fence lines themselves: nothing in them is read.
    private static bool[] FencedLines(string[] lines)
    {
        var fenced = new bool[lines.Length];
        var inside = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var fence = lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal);
            fenced[i] = inside || fence;
            if (fence)
            {
                inside = !inside;
            }
        }

        return fenced;
    }

    private static void CheckNumbering(List<RuleDefinition> rules, List<CaseDefinition> cases)
    {
        var caseNumbers = cases.Select(c => int.Parse(c.Id[2..], System.Globalization.CultureInfo.InvariantCulture)).Order().ToList();
        for (var i = 0; i < caseNumbers.Count; i++)
        {
            if (caseNumbers[i] != i + 1)
            {
                throw new CatalogueException($"Case identifiers have a gap: C-{i + 1:000} is missing.");
            }
        }

        foreach (var group in rules.GroupBy(r => r.Id[0]))
        {
            var numbers = group.Select(r => int.Parse(r.Id[2..], System.Globalization.CultureInfo.InvariantCulture)).Order().ToList();
            for (var i = 0; i < numbers.Count; i++)
            {
                if (numbers[i] != i + 1)
                {
                    throw new CatalogueException($"Rule identifiers have a gap: {group.Key}-{i + 1} is missing.");
                }
            }
        }
    }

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

        if (cells[3] == WithdrawnCell)
        {
            cases.Add(new CaseDefinition(cells[0], cells[1], caseRules, [], IsWithdrawn: true));
            return;
        }

        var phases = cells[3] == EveryPhaseCell ? [.. Phases.All] : SplitList(cells[3]);
        if (phases.Count == 0 || phases.Any(p => !Phases.IsValid(p)))
        {
            throw new CatalogueException($"Line {number}: case {cells[0]} has an unreadable phase cell '{cells[3]}'.");
        }

        for (var i = 1; i < phases.Count; i++)
        {
            if (Phases.Order(phases[i]) <= Phases.Order(phases[i - 1]))
            {
                throw new CatalogueException(
                    $"Line {number}: case {cells[0]} lists phases out of roadmap order, or twice: '{cells[3]}'.");
            }
        }

        cases.Add(new CaseDefinition(cells[0], cells[1], caseRules, phases));
    }

    private static List<string> SplitList(string cell) =>
        [.. cell.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0)];

    private static string Shorten(string line) => line.Length <= 80 ? line : line[..80] + "...";

    [GeneratedRegex(@"^\s*(?:(?:[-*+>]|\d+[.)])\s+)*\*\*[A-Za-z]+-\d+\.")]
    private static partial Regex RuleShapedRegex();

    [GeneratedRegex(@"^\*\*(?<id>[A-Z]-\d+)\. (?<title>[^*]+?)\*\*")]
    private static partial Regex RuleHeadingRegex();

    [GeneratedRegex(@"^\s*C-\d")]
    private static partial Regex CaseIdFirstRegex();

    [GeneratedRegex(@"^\s*\|\s*C-\d")]
    private static partial Regex CaseRowShapedRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9-])[A-Z]-\d+(?![A-Za-z0-9-])")]
    private static partial Regex RuleTokenRegex();

    [GeneratedRegex(@"^C-\d{3}$")]
    private static partial Regex CaseIdRegex();

    [GeneratedRegex(@"^[A-Z]-\d+$")]
    private static partial Regex RuleIdRegex();
}
