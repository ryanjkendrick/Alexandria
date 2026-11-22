namespace Alexandria.Testing;

/// <summary>
/// Reads an exceptions file: one entry per line, cells separated by a pipe, every cell non-empty
/// (the last is the reason), lines that start with a hash or are blank ignored.
/// </summary>
public static class ExceptionList
{
    /// <summary>Reads the text of an exceptions file whose entries have <paramref name="cells"/> cells.</summary>
    public static IReadOnlyList<string[]> Parse(string text, int cells, string source)
    {
        var entries = new List<string[]>();
        var number = 0;
        foreach (var raw in text.Split('\n'))
        {
            number++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var parts = line.Split('|', StringSplitOptions.TrimEntries);
            if (parts.Length != cells || parts.Any(p => p.Length == 0))
            {
                throw new CatalogueException(
                    $"{source}, line {number}: expected {cells} non-empty cells separated by '|', the last being the reason.");
            }

            entries.Add(parts);
        }

        return entries;
    }
}
