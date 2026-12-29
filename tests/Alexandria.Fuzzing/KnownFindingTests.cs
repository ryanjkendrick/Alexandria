using System.Globalization;
using Alexandria.Core;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// Histories that find something today for a reason that is known. Each is recorded with what it finds and why
/// (docs/implementation/fuzzer.md, "Seeds 105,001 to 105,600"). A test fails only where a history finds something else than what is recorded; once a history is clean it says so, and belongs in the fixed set.
/// Nothing is excused for them: no other run knows of them. Where the model already does what the rules ask and the product does not, the history says what each shows and which observations
/// differ, and the model finds nothing of its own.
/// </summary>
public sealed class KnownFindingTests(ITestOutputHelper output)
{
    private const string Removed = "a committed change not received, its row removed where it was held";

    /// <summary>What is recorded of a history. With <paramref name="Parted"/>, the product is behind the model: the step at which the two part, and what each shows there.</summary>
    private sealed record Known(string Reason, string[] Signatures, History History, Parting? Parted = null);

    /// <summary>
    /// The differences are all there are of product and model: each with the instance it is at and how many lines the product alone and the model alone have. A line more on either side, or a
    /// difference of anything else, is not what is recorded; another value in a line that differs anyway is passed over, but for what the fact says.
    /// </summary>
    private sealed record Parting(int Step, Func<WorldRun, StepResult, Task<string>> Fact, string Product, string Model, string[] Differences);

    private static string Shown(Finding difference) => string.Create(CultureInfo.InvariantCulture,
        $"{(difference.Detail.Split('\n')[0].TrimEnd() is ['a', 't', ' ', .., ':'] at ? at + " " : string.Empty)}{difference.Signature}, {difference.Product.Count} and {difference.Model.Count}");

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
                "A Stopped, A#2 Open, B Stopped, B#2 Open; alerts GoneBack naming B",
                [
                    "outcome differs at delivered, 10 and 20",
                    "at A: State differs at State.Registers.AuditEvents, 3 and 0",
                    "at A: Report differs at Report.Alerts, 3 and 3",
                    "at A: Replication differs at Replication.Clocks.LastCorroboratedSinceBoot, 7 and 6",
                    "at A: Log differs at #22, 3 and 0",
                    "at B#2: State differs at State.Registers.AuditEvents, 2 and 3",
                    "at B#2: Report differs at Report.Lag, 0 and 1",
                    "at B#2: Replication differs at Replication.Cursors, 4 and 6",
                    "at B#2: Log differs at #29, 1 and 3",
                    "instances differ, 0 and 0",
                ])),
    };

    public static TheoryData<string> Names => [.. s_known.Keys];

    private static Task<RunReport> Run(Known known, Func<Implementation, ISimulation, ISimulation>? plant = null) => Oracle.Run(known.History, new OracleOptions
    {
        Comparisons = Comparisons.All,
        MaxFindings = 50,
        Excuses = KnownDisagreements.All,
        Watch = known.Parted is { } at ? new Dictionary<int, Func<WorldRun, StepResult, Task<string>>> { [at.Step] = at.Fact } : null,
        Plant = plant,
    });

    /// <summary>What a run found that is not recorded for the history, and what is recorded and not found where the two parted.</summary>
    private static List<string> NotAsRecorded(Known known, RunReport report)
    {
        var other = report.Findings.Where(f => f.Comparison != "product-model" && !known.Signatures.Contains(f.Signature, StringComparer.Ordinal)).Select(f => f.ToString()).ToList();
        var differences = report.Findings.Where(f => f.Comparison == "product-model").Select(f => $"step {f.Step}: {Shown(f)}").ToList();
        var recorded = report.Failed && known.Parted is { } parted ? parted.Differences.Select(d => $"step {parted.Step}: {d}").ToList() : [];
        other.AddRange(differences.Except(recorded).Select(d => "not recorded: " + d));
        other.AddRange(recorded.Except(differences).Select(d => "recorded and not found: " + d));
        return other;
    }

    /// <summary>
    /// The allowance of a history whose sides part is for what is recorded of the parting: one alert more at the model's A, which the facts do not ask for, is something else. This test goes
    /// with the parting it is made of. Taken out by: decision 122, part A, step 2.
    /// </summary>
    [Fact]
    public async Task A_difference_beside_the_recorded_parting_is_not_passed()
    {
        var known = s_known["s105422-two-histories-joined-past-a-pruned-stream"];
        var report = await Run(known, (implementation, inner) => implementation != Implementation.Model ? inner : new PlantedWorld(inner)
        {
            Report = (_, shown) => shown.Alerts.Any(a => a.Kind == AlertKind.GoneBack) ? shown with { Alerts = new ValueList<Alert>([.. shown.Alerts, new Alert(AlertKind.SkewAccepted, true)]) } : shown,
        });
        var other = NotAsRecorded(known, report);
        output.WriteLine(string.Join(Environment.NewLine, other));
        Assert.Equal(["not recorded: step 61: at A: Report differs at Report.Alerts, 3 and 4", "recorded and not found: step 61: at A: Report differs at Report.Alerts, 3 and 3"], other);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public async Task A_known_finding_is_found_as_recorded_or_not_at_all(string name)
    {
        var known = s_known[name];
        var report = await Run(known);
        foreach (var line in report.Facts.Values.SelectMany(f => f))
        {
            output.WriteLine(line);
        }

        // Where the two part, the facts say what each side shows there. The model's fact is held whatever the product does.
        var other = NotAsRecorded(known, report);
        if (known.Parted is { } parted)
        {
            Assert.Equal([report.Failed ? "product: " + parted.Product : "product: " + parted.Model, "model: " + parted.Model], report.Facts[parted.Step]);
        }

        Assert.True(other.Count == 0, $"{name} is not found as recorded:{Environment.NewLine}{string.Join(Environment.NewLine, other)}{Environment.NewLine}{report.Summary()}");
        output.WriteLine(report.Failed
            ? $"{name}: found as recorded ({report.Findings.Count}). {known.Reason}"
            : $"{name}: clean now; move it to the fixed set.");
    }
}
