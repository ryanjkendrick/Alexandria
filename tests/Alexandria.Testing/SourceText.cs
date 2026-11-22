using System.Text;

namespace Alexandria.Testing;

/// <summary>Helpers for tests that scan C# source text.</summary>
public static class SourceText
{
    /// <summary>
    /// Replaces comments and the contents of string and character literals with spaces, keeping line
    /// breaks so that line numbers still match. The text of interpolated strings stays visible, since
    /// its holes hold code.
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
            else if ((c == '@' && next == '"') || (c == '$' && next == '@') || (c == '@' && next == '$'))
            {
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
}
