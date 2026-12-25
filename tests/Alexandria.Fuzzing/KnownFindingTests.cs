using System.Text.RegularExpressions;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// Histories that find something today for a reason that is known. Each is recorded with what it finds and why
/// (docs/implementation/fuzzer.md, "Seeds 105,001 to 105,600", "The model follows the range 106,001", "What a judging of the buffer still differs in" and "Phase 1A: the fields of P1A-1"). A test fails only where a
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

    /// <summary>
    /// Every line that differs where the product takes the change of A's older incarnation, 100 seconds ahead, and the model leaves it for skew:
    /// that change released and its label, the clock it moves and what the health report says of that, and the change in the model's buffer.
    /// </summary>
    private static readonly Dictionary<string, (string[] Product, string[] Model)> s_triedAgainForSkew = new(StringComparer.Ordinal)
    {
        ["outcome differs at released"] = (
            ["released DeliveredChange{Buffered=null, Change=ch(# siteA/#1#9 1767225770000.0@siteA/#1), Disposition=ChangeDisposition{DiscardStep=null, Kind=Applied, Rejection=null}, MovedClock=true, Type=Label.Create}"],
            []),
        ["State differs at State.Registers.Labels"] = (
            ["State.Registers.Labels[#] = LabelView{Label=Label:#, Name=\"label 5\", Origin=siteA/#1#9}"],
            []),
        ["Report differs at Report.Alerts"] = (
            [
                "Report.Alerts[] = Alert{Changes=[], Figure=00:01:40, IsActive=true, Kind=HlcAheadOfWallClock, Origin=siteA, Position=null, Subjects=[]}",
                "Report.HlcAheadOfWallClock = 00:01:40",
                "Report.Lag[siteA/#1] = 00:00:00",
            ],
            [
                "Report.Alerts[] = Alert{Changes=[ch(# siteA/#1#9 1767225770000.0@siteA/#1)], Figure=null, IsActive=true, Kind=ClockSkewDeferred, Origin=siteA, Position=null, Subjects=[]}",
                "Report.HlcAheadOfWallClock = 00:00:50",
                "Report.Lag[siteA/#1] = 00:01:10",
            ]),
        ["Replication differs at Replication.Buffer"] = (
            [
                "Replication.Buffer = []",
                "Replication.Cursors[siteA/#1] = StreamCursor{Applied=9, Received=9}",
                "Replication.LastHlc = 1767225770000.0@siteA/#1",
            ],
            [
                "Replication.Buffer[] = BufferEntry{Change=ch(# siteA/#1#9 1767225770000.0@siteA/#1), MissingDependencies=[], Reason=ClockSkew, ReceivedAt=2026-01-01T00:00:00.0000000, ReceivedRunTime=rt00:00:00, Type=Label.Create}",
                "Replication.Cursors[siteA/#1] = StreamCursor{Applied=8, Received=9}",
                "Replication.LastHlc = 1767225720000.0@siteB/#3",
            ]),
    };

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
            "X-4 and decision 139: a purge released from the buffer bounds the judging, in a transaction of its own. What waited for something released before it is judged at the end of the part before it, so the revision is applied and then removed, as the model has it. The product judges the whole buffer in one transaction, the purge in it, and finds the page purged when the revision's turn comes.",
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
            Is = OnlyTheProductJudgesTheRevisionAfterThePurge,
        },
        ["d138-a-change-held-for-skew-tried-again-in-the-same-handshake"] = new(
            "Decision 138: each change has one turn at a judging of the buffer, and one that the skew check holds at its turn stays held until the buffer is judged for skew again, though the clock has moved meanwhile. The product goes over the buffer again while anything leaves it, and takes the change once a later one has moved its clock.",
            [.. s_triedAgainForSkew.Keys],
            new History(8109UL, true,
            [
                new CreateProjectStep(1, "A", "p1", "ops"),
                new SettleStep(2, 20),
                new TakeBackupStep(3, "A", "b3"),
                new ClockChangeStep(4, "A", "Elapse", 170L, false, 0L),
                new CreateLabelStep(5, "A", "l5", "label 5"),
                new ClockChangeStep(6, "B", "Elapse", 120L, false, 0L),
                new CreateLabelStep(7, "B", "l7", "label 7"),
                new PullStep(8, "B", "A", "Everything", [], 0, 0L, null, false, null),
                new ClockChangeStep(9, "A", "Jump", -170L, false, 0L),
                new RestoreBackupStep(10, "b3", true, true, true, false, null),
                new PullStep(11, "A", "B", "Everything", [], 0, 0L, null, false, null),
                new ClockChangeStep(12, "A", "Elapse", 70L, false, 0L),
                new PullStep(13, "A", "B", "Handshake", [], 0, 0L, null, false, null),
                new SettleStep(14, 20),
            ]))
        {
            Is = OnlyTheProductTriesTheChangeAgain,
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
    private static bool OnlyTheProductJudgesTheRevisionAfterThePurge(Finding f) =>
        OnlyDiffersIn(f, "Kind=Applied,", "Kind=NoOpPurged,") && f.Model.All(l => l.Contains("PageRevision.AddRevision", StringComparison.Ordinal));

    [Fact]
    public void The_revision_judged_after_the_purge_covers_no_other_difference()
    {
        static Finding Of(string type, string product, string model) => new("product-model", "outcome differs at released", 1, "x")
        {
            Product = [$"Disposition=ChangeDisposition{{DiscardStep=null, Kind={product}, Rejection=null}}, Type={type}"],
            Model = [$"Disposition=ChangeDisposition{{DiscardStep=null, Kind={model}, Rejection=null}}, Type={type}"],
        };
        Assert.True(OnlyTheProductJudgesTheRevisionAfterThePurge(Of("PageRevision.AddRevision", "NoOpPurged", "Applied")));
        Assert.False(OnlyTheProductJudgesTheRevisionAfterThePurge(Of("PageRevision.AddRevision", "Applied", "NoOpPurged")));
        Assert.False(OnlyTheProductJudgesTheRevisionAfterThePurge(Of("PageRevision.AddRevision", "Superseded", "Applied")));
        Assert.False(OnlyTheProductJudgesTheRevisionAfterThePurge(Of("Page.Create", "NoOpPurged", "Applied")));
    }

    /// <summary>Every line is pinned; only the numbers a run gives to changes and entities in the order it meets them are not.</summary>
    private static bool OnlyTheProductTriesTheChangeAgain(Finding f) =>
        s_triedAgainForSkew.TryGetValue(f.Signature, out var lines)
        && f.Product.Select(Unnumbered).SequenceEqual(lines.Product, StringComparer.Ordinal)
        && f.Model.Select(Unnumbered).SequenceEqual(lines.Model, StringComparer.Ordinal);

    private static string Unnumbered(string line) => Regex.Replace(line, @"(?<=ch\(|Label:|\[)#\d+", "#", RegexOptions.CultureInvariant);

    [Fact]
    public void The_change_tried_again_for_skew_covers_no_other_difference()
    {
        foreach (var (signature, lines) in s_triedAgainForSkew)
        {
            var recorded = new Finding("product-model", signature, 13, "x") { Product = lines.Product, Model = lines.Model };
            Assert.True(OnlyTheProductTriesTheChangeAgain(recorded));
            Assert.False(OnlyTheProductTriesTheChangeAgain(recorded with { Product = lines.Model, Model = lines.Product }), "the sides the other way round");
            Assert.False(OnlyTheProductTriesTheChangeAgain(recorded with { Product = [.. lines.Product, "another line"] }), "a line more");
            Assert.False(OnlyTheProductTriesTheChangeAgain(recorded with { Product = [.. lines.Product.Select(OfTheOtherChange)], Model = [.. lines.Model.Select(OfTheOtherChange)] }), "another change or figure");
            Assert.False(OnlyTheProductTriesTheChangeAgain(recorded with { Signature = "State differs at State.Registers.Pages" }));
        }

        static string OfTheOtherChange(string line) => line.Replace("#1#9", "#1#8", StringComparison.Ordinal).Replace("Applied=9", "Applied=7", StringComparison.Ordinal);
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
