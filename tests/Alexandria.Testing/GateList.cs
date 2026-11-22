namespace Alexandria.Testing;

/// <summary>
/// The phases whose gate is being enforced, read from <c>tests/gate.txt</c>: phases separated by
/// whitespace or commas, comments allowed.
/// </summary>
public sealed class GateList
{
    private GateList(IReadOnlyList<string> phases)
    {
        Phases = phases;
    }

    /// <summary>A gate file that enforces nothing.</summary>
    public static GateList None { get; } = new([]);

    /// <summary>The enforced phases, in roadmap order.</summary>
    public IReadOnlyList<string> Phases { get; }

    /// <summary>Reads <c>tests/gate.txt</c> from the repository.</summary>
    public static GateList Load() =>
        Parse(File.ReadAllText(Path.Combine(RepoLayout.Tests, "gate.txt")), "gate.txt");

    /// <summary>Builds a gate list from phases directly.</summary>
    public static GateList Of(params string[] phases) => Parse(string.Join('\n', phases));

    /// <summary>Reads a gate file. Fails on a phase that does not exist, is listed twice, or leaves out an earlier phase.</summary>
    public static GateList Parse(string text, string source = "gate file")
    {
        var phases = new List<string>();
        var number = 0;
        foreach (var raw in text.Split('\n'))
        {
            number++;
            var tokens = PendingList.StripComment(raw)
                .Split([' ', '\t', '\r', ','], StringSplitOptions.RemoveEmptyEntries);
            foreach (var token in tokens)
            {
                if (!Testing.Phases.IsValid(token))
                {
                    throw new CatalogueException($"{source}, line {number}: '{token}' is not a phase.");
                }

                if (phases.Contains(token))
                {
                    throw new CatalogueException($"{source}, line {number}: phase {token} is listed twice.");
                }

                phases.Add(token);
            }
        }

        var ordered = phases.OrderBy(Testing.Phases.Order).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            if (ordered[i] != Testing.Phases.All[i])
            {
                throw new CatalogueException(
                    $"{source}: phase {ordered[i]} is enforced but {Testing.Phases.All[i]} is not; " +
                    "the phases must be a prefix of roadmap order.");
            }
        }

        return new GateList(ordered);
    }

    /// <summary>True when the phase's gate is enforced.</summary>
    public bool IsEnforced(string phase) => Phases.Contains(phase);
}
