using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Alexandria.Core.Extraction;

/// <summary>
/// The command line of the <c>extract</c> entry point: the verb and the scratch directory, and nothing else,
/// since not every way of starting a child can pass more. The names of the files in the directory are the
/// rest of what a parent and its child agree on.
/// </summary>
public static class ExtractCommandLine
{
    /// <summary>The verb that selects the entry point.</summary>
    public const string Verb = "extract";

    /// <summary>The copy of the input, in the scratch directory.</summary>
    public const string InputFile = "input";

    /// <summary>Says which extractor to run on which format; see <see cref="ExtractorSelection"/>.</summary>
    public const string SelectionFile = "selection";

    /// <summary>The output the parent reads after the child has gone, in the scratch directory.</summary>
    public const string OutputFile = "output";

    /// <summary>The child's standard output, where a sandbox directs it to a file.</summary>
    public const string StandardOutputFile = "stdout";

    /// <summary>The child's standard error, where a sandbox directs it to a file.</summary>
    public const string StandardErrorFile = "stderr";

    private const string ScratchOption = "--scratch";

    /// <summary>
    /// The arguments of a job, the verb included, without the program's own leading arguments.
    /// <paramref name="scratchDirectory"/> is the directory as the child sees it.
    /// </summary>
    public static IReadOnlyList<string> For(string scratchDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scratchDirectory);
        return [Verb, ScratchOption, scratchDirectory];
    }

    /// <summary>Reads what <see cref="For"/> writes, and nothing else.</summary>
    public static bool TryParse(IReadOnlyList<string> arguments, [NotNullWhen(true)] out string? scratchDirectory)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        scratchDirectory = arguments is [Verb, ScratchOption, var scratch] && Path.IsPathFullyQualified(scratch) ? scratch : null;
        return scratchDirectory is not null;
    }
}

/// <summary>
/// Which extractor a job runs, and the format hint it is given. The parent writes it in a small file beside
/// the input. Both are plain tokens, checked where the job is made and again by the child.
/// </summary>
public sealed record ExtractorSelection
{
    /// <summary>The largest file that is read as a selection.</summary>
    public const int LargestFile = 2 * (LongestToken + 1);

    private const int LongestToken = 40;

    public ExtractorSelection(string extractor, string format)
    {
        ThrowIfNotAToken(extractor, nameof(extractor));
        ThrowIfNotAToken(format, nameof(format));
        Extractor = extractor;
        Format = format;
    }

    public string Extractor { get; }

    public string Format { get; }

    /// <summary>The file: the two tokens, each ended by a line feed.</summary>
    public byte[] ToBytes() => Encoding.ASCII.GetBytes($"{Extractor}\n{Format}\n");

    /// <summary>Reads what <see cref="ToBytes"/> writes, and nothing else.</summary>
    public static bool TryRead(ReadOnlySpan<byte> file, [NotNullWhen(true)] out ExtractorSelection? selection)
    {
        selection = null;
        if (file.Length > LargestFile
            || Encoding.Latin1.GetString(file).Split('\n') is not [var extractor, var format, ""]
            || !IsToken(extractor)
            || !IsToken(format))
        {
            return false;
        }

        selection = new ExtractorSelection(extractor, format);
        return true;
    }

    /// <summary>Lower-case letters, digits and hyphens, at most forty, not starting with a hyphen.</summary>
    public static bool IsToken([NotNullWhen(true)] string? value) =>
        value is { Length: > 0 and <= LongestToken }
        && value[0] != '-'
        && value.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');

    private static void ThrowIfNotAToken(string value, string parameter)
    {
        if (!IsToken(value))
        {
            throw new ArgumentException("Lower-case letters, digits and hyphens only, at most forty, not starting with a hyphen.", parameter);
        }
    }
}
