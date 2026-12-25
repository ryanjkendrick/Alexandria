using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// Histories that find something today for a reason that is known. Each is recorded with what it finds and why
/// (docs/implementation/fuzzer.md, "Seeds 105,001 to 105,600", "The model follows the range 106,001" and "Phase 1A: the fields of P1A-1"). A test fails only where a
/// history finds something else than what is recorded; once a history is clean it says so, and belongs in the fixed set.
/// Nothing is excused for them: no other run knows of them.
/// </summary>
public sealed class KnownFindingTests(ITestOutputHelper output)
{
    private const string Removed = "a committed change not received, its row removed where it was held";

    private sealed record Known(string Reason, string[] Signatures, History History)
    {
        /// <summary>Whether a finding of a recorded signature is the recorded one, where the signature says less than what is known.</summary>
        public Func<Finding, bool> Is { get; init; } = _ => true;
    }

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
        ["d134-blank-media-type"] = new(
            "Decision 134: a blank media type is not given, and is stored as application/octet-stream. The product does so; the model stores the blank.",
            ["State differs at State.Registers.Revisions"],
            new History(8103UL, true,
            [
                new ClockChangeStep(1, null, "Elapse", 1L, false, 0L),
                new CreateProjectStep(2, "A", "p2", "ops"),
                new CreateDocumentStep(3, "A", "d3", "v3", "p2", "bytes 3") { MediaType = " " },
                new ConvergeStep(4),
            ]))
        {
            Is = OnlyTheModelsMediaTypeIsBlank,
        },
        ["d5-a-change-waiting-beside-a-purge-released-with-what-it-waits-for"] = new(
            "D-5: a change that waits for one still in the buffer is judged at the end of the transaction, after every change the judging released. The model judges it as soon as what it waits for has left the buffer, ahead of a purge released after that.",
            ["outcome differs at released"],
            new History(8106UL, true,
            [
                new CreateProjectStep(1, "A", "p1", "ops"),
                new SettleStep(2, 20),
                new TakeBackupStep(3, "A", "b3"),
                new CreatePageStep(4, "B", "g4", "r4", "p1", null, "first"),
                new PullStep(5, "A", "B", "Everything", [], 0, 0L, null, false, null),
                new AddRevisionStep(6, "A", "r6", "g4", "r4", [], false, "more"),
                new PullStep(7, "B", "A", "Everything", [], 0, 0L, null, false, null),
                new RestoreBackupStep(8, "b3", true, true, true, false, null),
                new SetBuildStep(9, "A", "Unknown:Page.Create"),
                new PullStep(10, "A", "B", "Everything", [], 0, 0L, null, false, null),
                new ClockChangeStep(11, "B", "Elapse", 600L, false, 0L),
                new ExpungeStep(12, "B", ["g4"]),
                new PullStep(13, "A", "B", "Everything", [], 0, 0L, null, false, null),
                new SetBuildStep(14, "A", "Current"),
                new ClockChangeStep(15, "A", "Elapse", 600L, false, 0L),
                new PullStep(16, "A", "B", "Handshake", [], 0, 0L, null, false, null),
                new SettleStep(17, 20),
            ]))
        {
            Is = OnlyTheModelJudgesTheRevisionBeforeThePurge,
        },
    };

    /// <summary>Whether every line of the model holds <paramref name="model"/> and, that alone read as <paramref name="product"/>, is the product's line.</summary>
    private static bool OnlyDiffersIn(Finding f, string model, string product) =>
        f.Model.Count > 0 && f.Model.All(l => l.Contains(model, StringComparison.Ordinal))
        && f.Product.SequenceEqual(f.Model.Select(l => l.Replace(model, product, StringComparison.Ordinal)), StringComparer.Ordinal);

    /// <summary>The signature names every register of every revision, so the lines are held to the one field: the model's blank read as decision 134 has it gives the product's lines.</summary>
    private static bool OnlyTheModelsMediaTypeIsBlank(Finding f) =>
        OnlyDiffersIn(f, "MediaType=\" \"", "MediaType=\"application/octet-stream\"");

    /// <summary>The disposition alone, of the revision that waits.</summary>
    private static bool OnlyTheModelJudgesTheRevisionBeforeThePurge(Finding f) =>
        OnlyDiffersIn(f, "Kind=Applied,", "Kind=NoOpPurged,") && f.Model.All(l => l.Contains("PageRevision.AddRevision", StringComparison.Ordinal));

    [Fact]
    public void The_revision_judged_before_the_purge_covers_no_other_difference()
    {
        static Finding Of(string type, string product, string model) => new("product-model", "outcome differs at released", 1, "x")
        {
            Product = [$"Disposition=ChangeDisposition{{DiscardStep=null, Kind={product}, Rejection=null}}, Type={type}"],
            Model = [$"Disposition=ChangeDisposition{{DiscardStep=null, Kind={model}, Rejection=null}}, Type={type}"],
        };
        Assert.True(OnlyTheModelJudgesTheRevisionBeforeThePurge(Of("PageRevision.AddRevision", "NoOpPurged", "Applied")));
        Assert.False(OnlyTheModelJudgesTheRevisionBeforeThePurge(Of("PageRevision.AddRevision", "Applied", "NoOpPurged")));
        Assert.False(OnlyTheModelJudgesTheRevisionBeforeThePurge(Of("PageRevision.AddRevision", "Superseded", "Applied")));
        Assert.False(OnlyTheModelJudgesTheRevisionBeforeThePurge(Of("Page.Create", "NoOpPurged", "Applied")));
    }

    [Fact]
    public void The_blank_media_type_covers_no_other_difference_of_a_revision()
    {
        static Finding Of(string product, string model) => new("product-model", "State differs at State.Registers.Revisions", 3, "x") { Product = [product], Model = [model] };
        Assert.True(OnlyTheModelsMediaTypeIsBlank(Of("R{MediaType=\"application/octet-stream\", SizeBytes=7}", "R{MediaType=\" \", SizeBytes=7}")));
        Assert.False(OnlyTheModelsMediaTypeIsBlank(Of("R{MediaType=\"application/octet-stream\", SizeBytes=8}", "R{MediaType=\" \", SizeBytes=7}")));
        Assert.False(OnlyTheModelsMediaTypeIsBlank(Of("R{MediaType=\"text/plain\", SizeBytes=7}", "R{MediaType=\" \", SizeBytes=7}")));
        Assert.False(OnlyTheModelsMediaTypeIsBlank(Of("R{MediaType=\" \", SizeBytes=7}", "R{MediaType=\"application/octet-stream\", SizeBytes=7}")));
    }

    public static TheoryData<string> Names => [.. s_known.Keys];

    [Theory]
    [MemberData(nameof(Names))]
    public async Task A_known_finding_is_found_as_recorded_or_not_at_all(string name)
    {
        var known = s_known[name];
        var report = await Oracle.Run(known.History, new OracleOptions { Comparisons = Comparisons.All, MaxFindings = 50, Excuses = KnownDisagreements.All });
        var other = report.Findings.Where(f => !known.Signatures.Contains(f.Signature, StringComparer.Ordinal) || !known.Is(f)).ToList();
        Assert.True(other.Count == 0, $"{name} finds something not recorded for it: {report.Summary()}");
        output.WriteLine(report.Failed
            ? $"{name}: found as recorded ({report.Findings.Count}). {known.Reason}"
            : $"{name}: clean now; move it to the fixed set.");
    }
}
