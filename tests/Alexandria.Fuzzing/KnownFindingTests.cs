using System.Globalization;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// Histories that find something today for a reason that is known. Each is recorded with what it finds and why
/// (docs/implementation/fuzzer.md, "Seeds 105,001 to 105,600"). The test fails only where a history finds something else than what is recorded; once a history is clean it says so, and belongs in the fixed set.
/// Nothing is excused for them: no other run knows of them. Each states too what the rules give at the step it was built for; which side shows it is written out and fails nothing.
/// Two are reduced from the hosted survey of seeds 109,001 to 109,600, each with a neighbour that is to find nothing ("Seeds 109,001 to 109,600: two with findings, traced").
/// </summary>
public sealed class KnownFindingTests(ITestOutputHelper output)
{
    private const string NotReceived = "a committed change not received while an instance that answers holds it";

    private sealed record Known(string Reason, string[] Signatures, History History)
    {
        /// <summary>What the rules give, in the form of <see cref="FixedSeedRuns.Expectation.Facts"/>: it goes with the history into the fixed set.</summary>
        public (int Step, Func<WorldRun, StepResult, Task<string>> Fact, string Wanted)[] Facts { get; init; } = [];
    }

    private static readonly Dictionary<string, Known> s_known = new(StringComparer.Ordinal)
    {
        // Seed 109,077 (N-3, D-7). A forged copy of the creation of a setting, at other coordinates, reaches B before the creation itself. A never has the copy, so its row records the
        // creation's own coordinates; "both sites therefore record the same coordinates, whichever creation each saw first", so the creation moves B's; and "a received creation that
        // changes them and nothing else has altered the row, and is recorded as applied".
        ["n3-a-forged-copy-of-a-setting-before-its-creation"] = new(
            "The model: where the two creations share the site and the HLC, its judgement finds that neither comes first and records a replay, though the row it works out then records the lower coordinates.",
            ["outcome differs at delivered", "Log differs at #22"],
            new History(12257UL, true,
            [
                new CreateChunkingConfigurationStep(1, "A", "k1", 0),
                new SettleStep(2, 20),
                new SetActiveConfigurationStep(3, "A", "k1"),
                new ForgeStep(4, "B", "c3.0", "Other"),
                new PullStep(5, "B", "A", "Everything", [], 0, 0L, null, false, null),
                new ConvergeStep(6),
            ]))
        {
            Facts = [(5, Fuzzing.Facts.Outcome("B"), "pull Completed: Setting.Create Applied")],
        },

        // The same of a label, whose view shows the coordinates it records. By the same sentences; to find nothing.
        ["n3-a-forged-copy-of-a-label-before-its-creation"] = new(
            "None: the neighbour of the history above.",
            [],
            new History(12258UL, true,
            [
                new SettleStep(1, 20),
                new CreateLabelStep(2, "A", "l2", "first"),
                new ForgeStep(3, "B", "c2.0", "Other"),
                new PullStep(4, "B", "A", "Everything", [], 0, 0L, null, false, null),
                new ConvergeStep(5),
            ]))
        {
            Facts = [(4, Fuzzing.Facts.Outcome("B"), "pull Completed: Label.Create Applied")],
        },

        // Seed 109,412 (I-10, I-7, K-1). A has B's first label. B is put back and gives its sequence to another, then writes a third. A is restored beside itself and takes those two, and B is
        // seeded from it before the older instance of A has met B again. The seed brings B's former stream as a log start at the third label, one above what the older instance has received: "a
        // side that has received a stream only to below the other's log start lacks changes that were pruned, and the alert of pruned history shows that. It does not show whether the two
        // histories had parted as well, which nothing left can show". What the older instance alone holds "is looked for, and carried over by hand".
        ["i10-parted-below-the-log-start-a-seed-brought"] = new(
            "The ledger: it knows a parting below the log start only where the writer itself pruned past it, and not where the instance that replaced the writer was seeded above it.",
            ["Product: " + NotReceived, "Model: " + NotReceived],
            new History(12259UL, false, [.. PutBackAndSeeded(third: true)]))
        {
            Facts = [(14, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A#1")),
                "A Open, read-only IncarnationRetired, A#2 Open, B Stopped, B#2 Open; alerts PrunedHistory naming B, SelfFenced naming none")],
        },

        // The same without the third label. The seed's log start is at the very sequence the older instance has received, where "an instance holds a change", with another
        // identifier: B is told of a stream that parted, goes on, and raises the alert that names the peer, the stream and the sequence (I-10, decision 98). To find nothing.
        ["i10-parted-at-the-log-start-a-seed-brought"] = new(
            "None: the neighbour of the history above.",
            [],
            new History(12260UL, false, [.. PutBackAndSeeded(third: false)]))
        {
            Facts = [(14, Fuzzing.Facts.AlertsNaming("B"), "alerts StreamParted naming A")],
        },
    };

    private static IEnumerable<Step> PutBackAndSeeded(bool third) =>
    [
        new SettleStep(1, 20),
        new TakeBackupStep(2, "A", "b2"),
        new TakeBackupStep(3, "B", "b3"),
        new CreateLabelStep(4, "B", "l4", "first"),
        new PullStep(5, "A", "B", "Everything", [], 0, 0L, null, false, null),
        new PutBackStep(6, "b3"),
        new CreateLabelStep(7, "B", "l7", "second"),
        .. third ? [new CreateLabelStep(8, "B", "l8", "third")] : Array.Empty<Step>(),
        new RestoreBackupStep(9, "b2", true, false, false, false, null),
        new PullStep(10, "A", "B", "Everything", [], 0, 0L, null, false, null),
        new CompleteRestoreStep(11, "A"),
        new ExportSeedStep(12, "A", "e12"),
        new SeedSiteStep(13, "e12", "B", false, null),
        new ConvergeStep(14),
    ];

    [Fact]
    public async Task Each_known_finding_is_found_as_recorded_or_not_at_all()
    {
        var other = new List<string>();
        foreach (var (name, known) in s_known)
        {
            var report = await Oracle.Run(known.History, new OracleOptions { Comparisons = Comparisons.All, MaxFindings = 50, Watch = known.Facts.ToDictionary(f => f.Step, f => f.Fact) });
            if (report.Findings.Any(f => !known.Signatures.Contains(f.Signature, StringComparer.Ordinal)))
            {
                other.Add($"{name} finds something not recorded for it: {report.Summary()}");
            }

            output.WriteLine(report.Failed
                ? string.Create(CultureInfo.InvariantCulture, $"{name}: found as recorded ({report.Findings.Count}). {known.Reason}")
                : $"{name}: clean now; move it to the fixed set.");
            foreach (var (step, _, wanted) in known.Facts)
            {
                output.WriteLine($"  step {step}: wanted {wanted}");
                foreach (var line in report.Facts.GetValueOrDefault(step) ?? [])
                {
                    output.WriteLine($"    {line}");
                }
            }
        }

        Assert.True(other.Count == 0, string.Join(Environment.NewLine, other));
    }
}
