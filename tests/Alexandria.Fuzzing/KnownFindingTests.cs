using System.Globalization;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// Histories that find something today for a reason that is known. Each is recorded with what it finds and why
/// (docs/implementation/fuzzer.md, "Seeds 105,001 to 105,600"). The test fails only where a history finds something else than what is recorded; once a history is clean it says so, and belongs in the fixed set.
/// Nothing is excused for them: no other run knows of them. Each states too what the rules give at the step it was built for; which side shows it is written out and fails nothing.
/// Two are reduced from the hosted survey of seeds 109,001 to 109,600, each with a neighbour in the fixed set ("Seeds 109,001 to 109,600: two with findings, traced").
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
        // Seed 109,077 (N-2, N-3, D-7, R-1; decision 170 (1)). B holds the creation of a setting for skew (T-4) when a forged copy of it, at other coordinates, reaches it and is applied. Of two creations of
        // one row with one site and one HLC "the one with the lowest coordinates wins, by incarnation and then by sequence, whichever came first", so the creation moves the coordinates
        // that B's row records, and is recorded "as applied where it changes the coordinates that the row records".
        ["n3-a-forged-copy-of-a-setting-before-its-creation"] = new(
            "The model: where the two creations share the site and the HLC, its judgement finds that neither comes first and records a replay, though the row it works out then records the lower coordinates.",
            ["outcome differs at released"],
            new History(12257UL, true,
            [
                new CreateChunkingConfigurationStep(1, "A", "k1", 0),
                new SettleStep(2, 20),
                new ClockChangeStep(3, "A", "Elapse", 7200L, false, 0L),
                new SetActiveConfigurationStep(4, "A", "k1"),
                new PullStep(5, "B", "A", "Everything", [], 0, 0L, null, false, null),
                new ClockChangeStep(6, "B", "Elapse", 7200L, false, 0L),
                new ForgeStep(7, "B", "c4.0", "Other"),
                new PullStep(8, "B", "A", "Everything", [], 0, 0L, null, false, null),
                new ConvergeStep(9),
            ]))
        {
            Facts = [(5, Fuzzing.Facts.Buffer("B"), "buffer Setting.Create ClockSkew"),
                (7, Fuzzing.Facts.Outcome("B"), "pull Completed: Setting.Create Applied"),
                (8, Fuzzing.Facts.Outcome("B"), "pull Completed: ; from the buffer Setting.Create Applied")],
        },

        // Seed 109,412 (I-10, I-7, K-1). A has B's first label. B is put back and gives its sequence to another, then writes a third. A is restored beside itself and takes those two, and B is
        // seeded from it before the older instance of A has met B again. The seed brings B's former stream as a log start at the third label, one above what the older instance has received: "a
        // side that has received a stream only to below the other's log start lacks changes that were pruned, and the alert of pruned history shows that. It does not show whether the two
        // histories had parted as well, which nothing left can show". What the older instance alone holds "is looked for, and carried over by hand".
        ["i10-parted-below-the-log-start-a-seed-brought"] = new(
            "The ledger: it knows a parting below the log start only where the writer itself pruned past it, and not where the instance that replaced the writer was seeded above it.",
            ["Product: " + NotReceived, "Model: " + NotReceived],
            new History(12259UL, false, [.. FixedSeedRuns.PutBackAndSeeded(third: true)]))
        {
            Facts = [(14, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A#1")),
                "A Open, read-only IncarnationRetired, A#2 Open, B Stopped, B#2 Open; alerts PrunedHistory naming B, SelfFenced naming none")],
        },
    };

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

            var asRuled = known.Facts.All(f => report.Facts.GetValueOrDefault(f.Step) is { } got && got.SequenceEqual(["product: " + f.Wanted, "model: " + f.Wanted]));
            output.WriteLine(report.Failed
                ? string.Create(CultureInfo.InvariantCulture, $"{name}: found as recorded ({report.Findings.Count}). {known.Reason}")
                : asRuled ? $"{name}: clean now; move it to the fixed set." : $"{name}: the sides agree, and not on what the rules give.");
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
