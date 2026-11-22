using System.Text;
using System.Text.RegularExpressions;

namespace Alexandria.Core.Tests.Architecture;

/// <summary>One use of a source that must be injected.</summary>
internal sealed record SourceUse(string File, int Line, string Token);

/// <summary>
/// Finds direct uses of the wall clock, a stopwatch or tick count, a new identifier or a random
/// source in C# source text. Comments and string literals are ignored. Code reaches these through
/// an injected abstraction so that the simulation can drive them.
/// </summary>
internal static class InjectedSourceScanner
{
    public const string TimeProviderSystem = "TimeProvider.System";

    private static readonly (string Token, Regex Pattern)[] Patterns =
    [
        ("DateTime.Now", Word(@"DateTime\s*\.\s*Now")),
        ("DateTime.UtcNow", Word(@"DateTime\s*\.\s*UtcNow")),
        ("DateTimeOffset.Now", Word(@"DateTimeOffset\s*\.\s*Now")),
        ("DateTimeOffset.UtcNow", Word(@"DateTimeOffset\s*\.\s*UtcNow")),
        ("Stopwatch", Word(@"Stopwatch")),
        ("Environment.TickCount", Word(@"Environment\s*\.\s*TickCount(64)?")),
        ("Guid.NewGuid", Word(@"Guid\s*\.\s*NewGuid")),
        ("Guid.CreateVersion7", Word(@"Guid\s*\.\s*CreateVersion7")),
        ("Random.Shared", Word(@"Random\s*\.\s*Shared")),
        ("new Random", Word(@"new\s+Random")),
        ("RandomNumberGenerator", Word(@"RandomNumberGenerator")),
        (TimeProviderSystem, Word(@"TimeProvider\s*\.\s*System")),
    ];

    /// <summary>Every banned use in <paramref name="source"/>.</summary>
    public static IReadOnlyList<SourceUse> Scan(string file, string source)
    {
        var uses = new List<SourceUse>();
        var lines = StripCommentsAndStrings(source).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            foreach (var (token, pattern) in Patterns)
            {
                if (pattern.IsMatch(lines[i]))
                {
                    uses.Add(new SourceUse(file, i + 1, token));
                }
            }
        }

        return uses;
    }

    /// <summary>
    /// Replaces comments and the contents of string and character literals with spaces, keeping
    /// line breaks so that line numbers still match.
    /// </summary>
    public static string StripCommentsAndStrings(string source)
    {
        var output = new StringBuilder(source.Length);
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];
            var next = i + 1 < source.Length ? source[i + 1] : '\0';

            if (c == '/' && next == '/')
            {
                while (i < source.Length && source[i] != '\n')
                {
                    output.Append(' ');
                    i++;
                }
            }
            else if (c == '/' && next == '*')
            {
                i = Blank(source, output, i, "*/");
            }
            else if (c == '"' && source.AsSpan(i).StartsWith("\"\"\""))
            {
                var quotes = 0;
                while (i + quotes < source.Length && source[i + quotes] == '"')
                {
                    quotes++;
                }

                i = Blank(source, output, i, new string('"', quotes));
            }
            else if (c == '$' && next == '"' && !source.AsSpan(i + 1).StartsWith("\"\"\""))
            {
                // Interpolated string: its holes hold code, so its text stays visible to the scan.
                output.Append("$\"");
                i += 2;
                while (i < source.Length && source[i] != '"' && source[i] != '\n')
                {
                    var escaped = source[i] == '\\' && i + 1 < source.Length && source[i + 1] != '\n';
                    output.Append(source, i, escaped ? 2 : 1);
                    i += escaped ? 2 : 1;
                }

                if (i < source.Length && source[i] == '"')
                {
                    output.Append('"');
                    i++;
                }
            }
            else if (c == '@' && next == '"' || c == '$' && next == '@' || c == '@' && next == '$')
            {
                // Verbatim string, possibly interpolated: "" is an escaped quote.
                var start = source.IndexOf('"', i);
                output.Append(' ', start - i + 1);
                i = start + 1;
                while (i < source.Length)
                {
                    if (source[i] == '"' && i + 1 < source.Length && source[i + 1] == '"')
                    {
                        output.Append("  ");
                        i += 2;
                    }
                    else if (source[i] == '"')
                    {
                        output.Append(' ');
                        i++;
                        break;
                    }
                    else
                    {
                        output.Append(source[i] == '\n' ? '\n' : ' ');
                        i++;
                    }
                }
            }
            else if (c is '"' or '\'')
            {
                output.Append(' ');
                i++;
                while (i < source.Length && source[i] != c && source[i] != '\n')
                {
                    var escaped = source[i] == '\\' && i + 1 < source.Length && source[i + 1] != '\n';
                    output.Append(' ', escaped ? 2 : 1);
                    i += escaped ? 2 : 1;
                }

                if (i < source.Length && source[i] == c)
                {
                    output.Append(' ');
                    i++;
                }
            }
            else
            {
                output.Append(c);
                i++;
            }
        }

        return output.ToString();
    }

    private static int Blank(string source, StringBuilder output, int index, string terminator)
    {
        var end = source.IndexOf(terminator, index + terminator.Length, StringComparison.Ordinal);
        var stop = end < 0 ? source.Length : end + terminator.Length;
        for (var i = index; i < stop; i++)
        {
            output.Append(source[i] == '\n' ? '\n' : ' ');
        }

        return stop;
    }

    private static Regex Word(string pattern) => new($@"(?<!\w){pattern}\b", RegexOptions.Compiled);
}
