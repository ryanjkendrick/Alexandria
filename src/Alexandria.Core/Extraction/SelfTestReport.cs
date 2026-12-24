using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Alexandria.Core.Extraction;

/// <summary>
/// The report of a fixture extractor, written as the output of its job. The reader treats it as what it is,
/// bytes from a child that may have been taken over: the size is checked before anything is looked at, one
/// deviation from the form makes the whole of it no report, and no text of it is repeated unless it is
/// plain and short.
/// </summary>
/// <remarks>
/// Lines of printable ASCII, each ended by a line feed. The first is <c>alexandria-self-test 1 nonce</c>;
/// each other is <c>attempt verdict detail</c>, the attempt and the verdict by the names of their
/// enumerations, and the detail any words up to the limit, or a hyphen.
/// </remarks>
public static class SelfTestReport
{
    /// <summary>The largest report that is read.</summary>
    public const int LargestReport = 8 * 1024;

    /// <summary>The longest detail; a longer one is cut when it is written and refused when it is read.</summary>
    public const int LongestDetail = 160;

    private const string Heading = "alexandria-self-test 1 ";

    public static byte[] ToBytes(string nonce, IEnumerable<AttemptResult> results)
    {
        ArgumentException.ThrowIfNullOrEmpty(nonce);
        ArgumentNullException.ThrowIfNull(results);
        var text = new StringBuilder().Append(Heading).Append(nonce).Append('\n');
        foreach (var result in results)
        {
            text.Append(result.Attempt).Append(' ').Append(result.Verdict).Append(' ').Append(Plain(result.Detail)).Append('\n');
        }

        return Encoding.ASCII.GetBytes(text.ToString());
    }

    /// <summary>
    /// Reads a report that answers <paramref name="nonce"/> and speaks of nothing but
    /// <paramref name="expected"/>, each at most once. A child cannot say that an attempt does not apply. An attempt it leaves out is for the caller to miss.
    /// </summary>
    public static bool TryRead(
        ReadOnlySpan<byte> report,
        string nonce,
        IReadOnlyCollection<SandboxAttempt> expected,
        [NotNullWhen(true)] out IReadOnlyList<AttemptResult>? results)
    {
        ArgumentException.ThrowIfNullOrEmpty(nonce);
        ArgumentNullException.ThrowIfNull(expected);
        results = null;
        if (report.Length is 0 or > LargestReport || report[^1] != (byte)'\n' || HoldsOtherThanPrintable(report))
        {
            return false;
        }

        var lines = Encoding.ASCII.GetString(report[..^1]).Split('\n', expected.Count + 2);
        if (lines.Length > expected.Count + 1 || !string.Equals(lines[0], Heading + nonce, StringComparison.Ordinal))
        {
            return false;
        }

        var read = new List<AttemptResult>();
        foreach (var line in lines.Skip(1))
        {
            if (line.Split(' ', 3) is not [var attemptName, var verdictName, { Length: > 0 and <= LongestDetail } detail]
                || !TryName<SandboxAttempt>(attemptName, out var attempt)
                || !TryName<AttemptVerdict>(verdictName, out var verdict)
                || verdict == AttemptVerdict.NotApplicable
                || !expected.Contains(attempt)
                || read.Any(r => r.Attempt == attempt))
            {
                return false;
            }

            read.Add(new AttemptResult(attempt, verdict, detail));
        }

        results = read;
        return true;
    }

    // Enum.TryParse also accepts numbers, lists and any case; only the exact name is a name here.
    private static bool TryName<T>(string text, out T value)
        where T : struct, Enum =>
        Enum.TryParse(text, out value) && string.Equals(Enum.GetName(value), text, StringComparison.Ordinal);

    private static bool HoldsOtherThanPrintable(ReadOnlySpan<byte> report) =>
        report.ContainsAnyExcept(PrintableOrLineFeed);

    private static readonly System.Buffers.SearchValues<byte> PrintableOrLineFeed =
        System.Buffers.SearchValues.Create([(byte)'\n', .. Enumerable.Range(0x20, 0x7F - 0x20).Select(i => (byte)i)]);

    private static string Plain(string detail)
    {
        var plain = new string([.. detail.Take(LongestDetail).Select(c => c is >= ' ' and <= '~' ? c : '?')]).Trim();
        return plain.Length == 0 ? "-" : plain;
    }
}
