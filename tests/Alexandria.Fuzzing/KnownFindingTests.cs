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
        ["d143-a-refused-fresh-adoption-of-a-restore-stopped-before-its-replay"] = new(
            "I-6, decision 143 (1): a completion whose fresh adoption is refused answers that the restore replays. Both sides answer that. The product then shows the step Replaying, and the model shows Adopted again, the step of a restore stopped before its replay, which a completion otherwise leaves behind. The model is read as at fault. Where the restore was not stopped the two agree (d143-a-completion-whose-fresh-adoption-is-refused, in the fixed set).",
            ["Replication differs at Replication.RestoreStep"],
            new History(8132UL, false,
            [
                new CreateProjectStep(1, "A", "p1", "ops"),
                new SettleStep(2, 20),
                new TakeBackupStep(3, "A", "b3"),
                new RestoreBackupStep(4, "b3", true, false, false, false, 60L),
                new SettleStep(5, 20),
                new StopInstanceStep(6, "B"),
                new RestoreBackupStep(7, "b3", true, true, false, true, null),
                new StartInstanceStep(8, "B"),
                new ClockChangeStep(9, "A", "Reboot", 0L, false, 7200L),
                new CompleteRestoreStep(10, "A"),
                new ConvergeStep(11),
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
