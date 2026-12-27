using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// Histories that find something today for a reason that is known. Each is recorded with what it finds and why
/// (docs/implementation/fuzzer.md, "Seeds 105,001 to 105,600"). A test fails only where a history finds something else than what is recorded; once a history is clean it says so, and belongs in the fixed set.
/// Nothing is excused for them: no other run knows of them.
/// </summary>
public sealed class KnownFindingTests(ITestOutputHelper output)
{
    private const string Removed = "a committed change not received, its row removed where it was held";

    private sealed record Known(string Reason, string[] Signatures, History History);

    private static readonly Dictionary<string, Known> s_known = new(StringComparer.Ordinal)
    {
        ["s105422-two-histories-joined-past-a-pruned-stream"] = new(
            "I-10 before decision 122: a site with no peer registered, put back, writes another change at the sequence its peer was seeded to, and prunes it before the first exchange. No log start is kept yet, on either side.",
            ["Product sites differ after settling at Registers.Labels", "Model sites differ after settling at Registers.Labels", "Product: " + Removed, "Model: " + Removed],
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
            }),
        ["d147-gone-back-after-the-last-batch-of-another-pull"] = new(
            "I-9, I-10, decision 147 (3): a pull that has brought all there is, its instance found gone back by another pull before it ends, is answered as out of reach. The product does so. "
            + "The reference model has the same rule, and no turn between a pull's last batch and its end where no chunk set is wanted, so none of its schedules shows it. The model's to mend.",
            ["a race outcome the model did not produce in 56 schedules (56 distinct order(s) of 56, all of them)"],
            new History(8163UL, false,
            [
                new CreateProjectStep(1, "A", "p1", "ops"),
                new SettleStep(2, 20),
                new CreateLabelStep(3, "B", "l3", "of the older incarnation"),
                new TakeBackupStep(4, "B", "b4"),
                new RestoreBackupStep(5, "b4", true, true, false, false, null),
                new CompleteRestoreStep(6, "B"),
                new TakeBackupStep(7, "A", "b7"),
                new CreateLabelStep(8, "A", "l8", "received by the older B"),
                new PullStep(9, "B#1", "A", "Everything", [], 0, 0L, null, false, null),
                new PutBackStep(10, "b7"),
                new CreateLabelStep(11, "B", "l11", "of the current incarnation"),
                new RaceStep(14, new PullStep(12, "A", "B", "Everything", [], 0, 0L, null, false, null), new PullStep(13, "A", "B#1", "Everything", [], 0, 0L, null, false, null), 1, 17L),
                new ConvergeStep(15),
            ])),
    };

    public static TheoryData<string> Names => [.. s_known.Keys];

    [Theory]
    [MemberData(nameof(Names))]
    public async Task A_known_finding_is_found_as_recorded_or_not_at_all(string name)
    {
        var known = s_known[name];
        var report = await Oracle.Run(known.History, new OracleOptions { Comparisons = Comparisons.All, MaxFindings = 50, Excuses = KnownDisagreements.All });
        var other = report.Findings.Where(f => !known.Signatures.Contains(f.Signature, StringComparer.Ordinal)).ToList();
        Assert.True(other.Count == 0, $"{name} finds something not recorded for it: {report.Summary()}");
        output.WriteLine(report.Failed
            ? $"{name}: found as recorded ({report.Findings.Count}). {known.Reason}"
            : $"{name}: clean now; move it to the fixed set.");
    }
}
