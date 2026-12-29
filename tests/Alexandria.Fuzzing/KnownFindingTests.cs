using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// Histories that find something today for a reason that is known. Each is recorded with what it finds and why
/// (docs/implementation/fuzzer.md, "Seeds 105,001 to 105,600"). A test fails only where a history finds something else than what is recorded; once a history is clean it says so, and belongs in the fixed set.
/// Nothing is excused for them: no other run knows of them. Where the model already does what the rules ask and the product does not, the history says what each shows, and the
/// model finds nothing of its own.
/// </summary>
public sealed class KnownFindingTests(ITestOutputHelper output)
{
    private const string Removed = "a committed change not received, its row removed where it was held";

    /// <summary>What is recorded of a history. With <paramref name="Parted"/>, the product is behind the model: the step at which the two part, and what each shows there.</summary>
    private sealed record Known(string Reason, string[] Signatures, History History, Parting? Parted = null);

    private sealed record Parting(int Step, Func<WorldRun, StepResult, Task<string>> Fact, string Product, string Model);

    private static readonly Dictionary<string, Known> s_known = new(StringComparer.Ordinal)
    {
        ["s105422-two-histories-joined-past-a-pruned-stream"] = new(
            "C-195 (I-10, K-1): a site with no peer registered, put back, writes another change at the sequence its peer was seeded to, and prunes it before the first exchange. The model compares it at the log start and stops as gone back; the product keeps no log start yet and goes on. Taken out by: decision 122, part A, step 2, when this history belongs in the fixed set.",
            ["Product sites differ after settling at Registers.Labels", "Product: " + Removed],
            new History(105422UL, true,
            [
                new TakeBackupStep(17, "A", "b17"),
                new CreateLabelStep(18, "A", "l18", "after 18"),
                new ExportSeedStep(19, "A", "e19"),
                new SeedSiteStep(20, "e19", "B", false, null),
                new PutBackStep(21, "b17"),
                new CreatePrincipalStep(40, "A", "u40", "LocalGroup", "Sam", null),
                new ClockChangeStep(51, null, "Elapse", 7862400L, false, 0L),
                new RunJobStep(59, "A", SiteJob.ChangeLogPruning),
                new ConvergeStep(61),
            ])
            {
                Unregistered = true,
            },
            new Parting(61, Facts.All(Facts.Instances(), Facts.AlertsNaming("A#1")),
                "A Open, B Stopped, B#2 Open; no alert",
                "A Stopped, A#2 Open, B Stopped, B#2 Open; alerts GoneBack naming B")),
    };

    public static TheoryData<string> Names => [.. s_known.Keys];

    [Theory]
    [MemberData(nameof(Names))]
    public async Task A_known_finding_is_found_as_recorded_or_not_at_all(string name)
    {
        var known = s_known[name];
        var report = await Oracle.Run(known.History, new OracleOptions { Comparisons = Comparisons.All, MaxFindings = 50, Excuses = KnownDisagreements.All, Watch = known.Parted is { } at ? new Dictionary<int, Func<WorldRun, StepResult, Task<string>>> { [at.Step] = at.Fact } : null });
        foreach (var line in report.Facts.Values.SelectMany(f => f))
        {
            output.WriteLine(line);
        }

        // Where the two part, every difference of product and model is of that one step, and the facts say what it is. The model's fact is held whatever the product does.
        var other = report.Findings.Where(f => !known.Signatures.Contains(f.Signature, StringComparer.Ordinal)
            && !(f.Comparison == "product-model" && f.Step == known.Parted?.Step)).ToList();
        if (known.Parted is { } parted)
        {
            Assert.Equal([report.Failed ? "product: " + parted.Product : "product: " + parted.Model, "model: " + parted.Model], report.Facts[parted.Step]);
        }

        Assert.True(other.Count == 0, $"{name} finds something not recorded for it: {report.Summary()}");
        output.WriteLine(report.Failed
            ? $"{name}: found as recorded ({report.Findings.Count}). {known.Reason}"
            : $"{name}: clean now; move it to the fixed set.");
    }
}
