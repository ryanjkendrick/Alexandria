using Alexandria.Testing;

namespace Alexandria.Core.Tests.Architecture;

/// <summary>One permitted use, with the reason it is permitted.</summary>
internal sealed record SourceException(string File, string Token, string Reason);

/// <summary>
/// The exceptions to the injected-sources rule, read from <c>injected-source-exceptions.txt</c>
/// beside this file, one <c>file | token | reason</c> per line; the file is relative to <c>src</c>.
/// Composition roots (the <c>Program.cs</c> of a host) may name <c>TimeProvider.System</c> without a line.
/// </summary>
internal static class InjectedSourceExceptions
{
    private static readonly string[] CompositionRoots =
    [
        "Alexandria.Web/Program.cs",
        "Alexandria.Cli/Program.cs",
        "Alexandria.Inference/Program.cs",
    ];

    public static string FilePath =>
        Path.Combine(RepoLayout.Tests, "Alexandria.Core.Tests", "Architecture", "injected-source-exceptions.txt");

    public static IReadOnlyList<SourceException> Load() => Parse(File.ReadAllText(FilePath));

    public static IReadOnlyList<SourceException> Parse(string text)
    {
        var exceptions = new List<SourceException>();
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
            if (parts.Length != 3 || parts.Any(p => p.Length == 0))
            {
                throw new InvalidOperationException(
                    $"injected-source-exceptions.txt, line {number}: expected 'file | token | reason', each non-empty.");
            }

            exceptions.Add(new SourceException(parts[0], parts[1], parts[2]));
        }

        return exceptions;
    }

    /// <summary>True when the use is a composition root naming <c>TimeProvider.System</c>.</summary>
    public static bool IsCompositionRootUse(SourceUse use) =>
        use.Token == InjectedSourceScanner.TimeProviderSystem && CompositionRoots.Contains(use.File);

    /// <summary>The uses that no exception and no composition-root allowance covers.</summary>
    public static IReadOnlyList<SourceUse> Unexcused(IEnumerable<SourceUse> uses, IReadOnlyList<SourceException> exceptions) =>
        [.. uses.Where(u => !IsCompositionRootUse(u) && !exceptions.Any(e => e.File == u.File && e.Token == u.Token))];

    /// <summary>The exceptions that no longer match any use, so that the file does not collect dead lines.</summary>
    public static IReadOnlyList<SourceException> Stale(IEnumerable<SourceUse> uses, IReadOnlyList<SourceException> exceptions)
    {
        var list = uses.ToList();
        return [.. exceptions.Where(e => !list.Any(u => u.File == e.File && u.Token == e.Token))];
    }
}
