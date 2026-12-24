using System.Diagnostics.CodeAnalysis;
using Alexandria.Core.Extraction;

namespace Alexandria.Documents.Extraction;

/// <summary>What an extractor is given: the format hint, its input, its output, and the one directory it may use.</summary>
public sealed record ChildExtraction(string Format, string ScratchDirectory, Stream Input, Stream Output);

/// <summary>An extractor as the child runs it. It returns when the output is written, and throws when it cannot.</summary>
public delegate void ChildExtractor(ChildExtraction extraction);

/// <summary>The exit codes of the entry point. They explain an end to an administrator; the parent trusts none of them.</summary>
public static class ExtractExitCode
{
    public const int Done = 0;

    /// <summary>The arguments or the selection beside the input are not what a parent writes.</summary>
    public const int Usage = 64;

    /// <summary>No extractor has the name given.</summary>
    public const int UnknownExtractor = 65;

    /// <summary>The extractor gave up on the input.</summary>
    public const int Failed = 66;

    /// <summary>The managed heap reached its limit.</summary>
    public const int OutOfMemory = 67;
}

/// <summary>
/// The <c>extract</c> entry point: what the child runs, inside the sandbox of ADR-0015. It reads
/// beside the input which extractor to run, gives it the copy of the input and the output file, and ends.
/// </summary>
/// <remarks>
/// It loads no configuration, no data-protection keys and no database context, and it can not: this project
/// refers to nothing that has them. The program that offers the verb calls it before anything else runs. It
/// writes nothing of its own to the standard streams, and lets no exception reach the runtime, which would
/// print a message that may quote the document.
/// </remarks>
public static class ExtractCommand
{
    /// <summary>The extractors of the product, by name. The package that builds the first ones adds them here.</summary>
    public static IReadOnlyDictionary<string, ChildExtractor> ProductExtractors { get; } =
        new Dictionary<string, ChildExtractor>(StringComparer.Ordinal);

    /// <summary>True when the arguments of a program select this entry point.</summary>
    public static bool IsSelectedBy(IReadOnlyList<string> arguments) => arguments is [ExtractCommandLine.Verb, ..];

    /// <summary>Runs one extraction and returns the exit code.</summary>
    public static int Run(IReadOnlyList<string> arguments, IReadOnlyDictionary<string, ChildExtractor> extractors)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(extractors);
        if (!ExtractCommandLine.TryParse(arguments, out var scratch))
        {
            return ExtractExitCode.Usage;
        }

        try
        {
            if (!TryReadSelection(scratch, out var selection))
            {
                return ExtractExitCode.Usage;
            }

            if (!extractors.TryGetValue(selection.Extractor, out var extractor))
            {
                return ExtractExitCode.UnknownExtractor;
            }

            using var input = new FileStream(
                Path.Combine(scratch, ExtractCommandLine.InputFile), FileMode.Open, FileAccess.Read, FileShare.Read);
            using var output = new FileStream(
                Path.Combine(scratch, ExtractCommandLine.OutputFile), FileMode.Create, FileAccess.Write, FileShare.Read);
            extractor(new ChildExtraction(selection.Format, scratch, input, output));
            return ExtractExitCode.Done;
        }
        catch (OutOfMemoryException)
        {
            return ExtractExitCode.OutOfMemory;
        }
        catch (Exception)
        {
            return ExtractExitCode.Failed;
        }
    }

    private static bool TryReadSelection(string scratch, [NotNullWhen(true)] out ExtractorSelection? selection)
    {
        using var file = new FileStream(
            Path.Combine(scratch, ExtractCommandLine.SelectionFile), FileMode.Open, FileAccess.Read, FileShare.Read);
        var bytes = new byte[ExtractorSelection.LargestFile + 1];
        return ExtractorSelection.TryRead(bytes.AsSpan(0, file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false)), out selection);
    }
}
