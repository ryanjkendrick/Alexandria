using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// Histories that find something today for a reason that is known, reduced from the hosted survey of seeds 105,001 to 105,600. Each
/// is recorded with what it finds and why (docs/implementation/fuzzer.md, "Seeds 105,001 to 105,600"). A test fails only where a
/// history finds something else than what is recorded; once a history is clean it says so, and belongs in the fixed set.
/// </summary>
public sealed class KnownFindingTests(ITestOutputHelper output)
{
    private const string NotReceived = "a committed change not received while an instance that answers holds it";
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
        ["s105131-a-credential-for-a-group"] = new(
            "No rule says whether a group may have a credential: the product refuses it as invalid, the model writes it. The two creations are one principal, a group (N-2).",
            ["outcome differs at outcome.Changes", "State differs at State.Registers.Credentials", "Replication differs at Replication.LastHlc", "Log differs at ?1"],
            new History(105131UL, true,
            [
                new CreatePrincipalStep(15, "B", "u15", "DirectoryGroup", "Sam", "ext0"),
                new CreatePrincipalStep(16, "B", "u16", "DirectoryUser", "Pat", "ext0"),
                new SetCredentialStep(81, "B", "u16", null, null, false, null),
            ])),
        ["s105382-gone-back-to-before-the-current-incarnation"] = new(
            "The fuzzer's convergence point: B#2 is put back to before its current incarnation and stops as gone back, B#3 is retired, and the point does not replace B#2, so site B has no current instance to report to A's restore (I-10).",
            ["Product: " + NotReceived, "Model: " + NotReceived],
            new History(105382UL, true,
            [
                new TakeBackupStep(4, "B", "b4"),
                new RestoreBackupStep(5, "b4", false, false, true, true, null),
                new TakeBackupStep(6, "B", "b6"),
                new CreateLabelStep(7, "B", "l7", "isolated 7"),
                new ClockChangeStep(8, null, "Elapse", 10L, false, 0L),
                new RestoreBackupStep(9, "b4", true, false, false, true, null),
                new SettleStep(12, 20),
                new EnableReplicationStep(14, "B#2", false),
                new SettleStep(15, 20),
                new PutBackStep(16, "b6"),
                new EnableReplicationStep(17, "B#2", false),
                new TakeBackupStep(19, "A", "b18"),
                new CreateLabelStep(20, "A", "l19", "after 19"),
                new SettleStep(21, 20),
                new RestoreBackupStep(22, "b18", true, true, true, false, null),
                new ConvergeStep(25),
            ])),
        ["s105038-the-newest-fenced-beside-a-restore-left-to-f8"] = new(
            "The fuzzer's ledger: B#3 is retired and its only peer is a restore that ruling F-8 leaves replaying, so nobody can give B#3 anything, and what B#1 wrote is judged as owed to it.",
            ["Product: " + NotReceived, "Model: " + NotReceived],
            new History(105038UL, false,
            [
                new TakeBackupStep(4, "B", "b4"),
                new CreateLabelStep(7, "B", "l7", "beside 7"),
                new RestoreBackupStep(9, "b4", true, false, false, true, null),
                new TakeBackupStep(12, "A", "b12"),
                new RestoreBackupStep(15, "b12", true, true, true, false, null),
                new RestoreBackupStep(16, "b4", true, false, true, true, null),
                new ConvergeStep(17),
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
