namespace Alexandria.Testing;

/// <summary>
/// The cases, and the subjects of packages (<see cref="PackageSubject"/>), whose tests are written but
/// whose implementation is not: one <c>C-nnn phase</c> or <c>package/subject phase</c> per line of
/// <c>tests/pending-cases.txt</c>. A test whose case or subject is listed for its phase is skipped.
/// </summary>
public sealed class PendingList
{
    private static readonly Lazy<PendingList> CurrentList = new(Load);

    private readonly HashSet<(string CaseId, string Phase)> _entries;

    private PendingList(IEnumerable<(string CaseId, string Phase)> entries)
    {
        _entries = [.. entries];
    }

    /// <summary>The list in the repository, read once per process.</summary>
    public static PendingList Current => CurrentList.Value;

    /// <summary>A list with no entries.</summary>
    public static PendingList Empty { get; } = new([]);

    /// <summary>The entries, in no particular order.</summary>
    public IReadOnlyCollection<(string CaseId, string Phase)> Entries => _entries;

    /// <summary>Reads <c>tests/pending-cases.txt</c> from the repository.</summary>
    public static PendingList Load() =>
        Parse(File.ReadAllText(Path.Combine(RepoLayout.Tests, "pending-cases.txt")), "pending-cases.txt");

    /// <summary>Reads a pending list. Fails on a line it cannot parse or on a repeated entry.</summary>
    public static PendingList Parse(string text, string source = "pending list")
    {
        var entries = new List<(string, string)>();
        var number = 0;
        foreach (var raw in text.Split('\n'))
        {
            number++;
            var line = StripComment(raw).Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || !Phases.IsValid(parts[1]))
            {
                throw new CatalogueException($"{source}, line {number}: expected 'C-nnn phase' or 'package/subject phase', found '{line}'.");
            }

            if (entries.Contains((parts[0], parts[1])))
            {
                throw new CatalogueException($"{source}, line {number}: '{line}' is listed twice.");
            }

            entries.Add((parts[0], parts[1]));
        }

        return new PendingList(entries);
    }

    /// <summary>True when the case, or the subject, is listed as pending for the phase.</summary>
    public bool IsPending(string caseId, string phase) => _entries.Contains((caseId, phase));

    internal static string StripComment(string line)
    {
        var hash = line.IndexOf('#', StringComparison.Ordinal);
        return hash >= 0 ? line[..hash] : line;
    }
}
