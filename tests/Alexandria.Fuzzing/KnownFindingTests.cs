using System.Globalization;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// Histories that find something today for a reason that is known. Each is recorded with what it finds and why
/// (docs/implementation/fuzzer.md, "Seeds 105,001 to 105,600"). The test fails only where a history finds something else than what is recorded; once a history is clean it says so, and belongs in the fixed set.
/// Nothing is excused for them: no other run knows of them. There is none since 105,422 joined the fixed set (decision 122, part A).
/// </summary>
public sealed class KnownFindingTests(ITestOutputHelper output)
{
    private sealed record Known(string Reason, string[] Signatures, History History);

    private static readonly Dictionary<string, Known> s_known = new(StringComparer.Ordinal);

    [Fact]
    public async Task Each_known_finding_is_found_as_recorded_or_not_at_all()
    {
        var other = new List<string>();
        foreach (var (name, known) in s_known)
        {
            var report = await Oracle.Run(known.History, new OracleOptions { Comparisons = Comparisons.All, MaxFindings = 50 });
            if (report.Findings.Any(f => !known.Signatures.Contains(f.Signature, StringComparer.Ordinal)))
            {
                other.Add($"{name} finds something not recorded for it: {report.Summary()}");
            }

            output.WriteLine(report.Failed
                ? string.Create(CultureInfo.InvariantCulture, $"{name}: found as recorded ({report.Findings.Count}). {known.Reason}")
                : $"{name}: clean now; move it to the fixed set.");
        }

        Assert.True(other.Count == 0, string.Join(Environment.NewLine, other));
    }
}
