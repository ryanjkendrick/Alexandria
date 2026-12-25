using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// Histories that find something today for a reason that is known. Each is recorded with what it finds and why
/// (docs/implementation/fuzzer.md, "Seeds 105,001 to 105,600" and "Phase 1A: the fields of P1A-1"). A test fails only where a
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
    };

    /// <summary>The signature names every register of every revision, so the lines are held to the one field: the model's blank read as decision 134 has it gives the product's lines.</summary>
    private static bool OnlyTheModelsMediaTypeIsBlank(Finding f) =>
        f.Model.Count > 0 && f.Model.All(l => l.Contains("MediaType=\" \"", StringComparison.Ordinal))
        && f.Product.SequenceEqual(f.Model.Select(l => l.Replace("MediaType=\" \"", "MediaType=\"application/octet-stream\"", StringComparison.Ordinal)), StringComparer.Ordinal);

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
