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
        ["d146-a-pull-that-stops-its-puller-while-it-wants-chunks"] = new(
            "The product's. I-9, I-7, G-8, decision 146 (6) (c): what is left out of an exchange because its handshake stopped the restore at pruned history \"does not turn a completed handshake into a peer out of reach\", and the exchange answers as that handshake did. B's restore wants a chunk set; the product rightly asks for none, but answers that the peer is out of reach. The model answers completed.",
            ["outcome differs at exchange"],
            new History(8143UL, false,
            [
                new CreateProjectStep(1, "A", "p1", "ops"),
                new CreateChunkingConfigurationStep(2, "A", "k2", 0),
                new CreatePageStep(3, "A", "g3", "r3", "p1", null, "shape 3"),
                new PublishGenerationStep(4, "A", "n4", "r3", "g3", 1, 1, "k2", ["chunk ex"]),
                new AddRevisionStep(5, "A", "r5", "g3", "r3", [], true, "edit 5"),
                new SettleStep(6, 20),
                new ClockChangeStep(7, null, "Elapse", 7862400L, false, 0L),
                new RunJobStep(8, "B", SiteJob.ChunkCollection),
                new PublishGenerationStep(9, "B", "n9", "r3", "g3", 1, 1, "k2", ["chunk zed"]),
                new TakeBackupStep(10, "B", "b10"),
                new CreateLabelStep(11, "A", "l11", "after 11"),
                new ClockChangeStep(12, null, "Elapse", 7862400L, false, 0L),
                new SettleStep(13, 20),
                new RunJobStep(14, "A", SiteJob.ChangeLogPruning),
                new LinkStep(15, "A", "B", false),
                new RestoreBackupStep(16, "b10", true, false, false, false, null),
                new LinkStep(17, "A", "B", true),
                new PullStep(18, "B", "A", "Everything", [], 0, 0L, null, false, null),
            ])),
    };

    public static TheoryData<string> Names => [.. s_known.Keys];

    [Theory]
    [MemberData(nameof(Names))]
    public async Task A_known_finding_is_found_as_recorded_or_not_at_all(string name)
    {
        var known = s_known[name];
        var report = await Oracle.Run(known.History, new OracleOptions { Comparisons = Comparisons.All, MaxFindings = 50, Excuses = KnownDisagreements.All, AllowModelAhead = false });
        var other = report.Findings.Where(f => !known.Signatures.Contains(f.Signature, StringComparer.Ordinal)).ToList();
        Assert.True(other.Count == 0, $"{name} finds something not recorded for it: {report.Summary()}");
        output.WriteLine(report.Failed
            ? $"{name}: found as recorded ({report.Findings.Count}). {known.Reason}"
            : $"{name}: clean now; move it to the fixed set.");
    }
}
