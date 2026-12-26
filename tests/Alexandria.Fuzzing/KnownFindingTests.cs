using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// Histories that find something today for a reason that is known. Each is recorded with what it finds and why
/// (docs/implementation/fuzzer.md, "Seeds 105,001 to 105,600", "Seeds 107,801 to 108,400" and "The model ahead of the product, and the product caught up"). A test fails only where a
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
        ["x7-a-second-write-of-a-message-whose-source-is-expunged"] = new(
            "X-7, X-5: an expunge replaces the payload of a message's change by the redacted form, and a change that carries a citation of what is purged loses the quoted text. The model does so for every change of a message in the log. The product does so for creations only (PurgeForms.IsMessage), so a second write of a message, which it logs as rejected, keeps the message's text after the expunge of a source it drew on. Decision 144 (1) has ruled that the model is right: every change of a message, whatever became of it. The product's part of that decision ends this entry.",
            ["Log differs at ?1"],
            new History(8123UL, true,
            [
                new CreateProjectStep(1, "A", "p1", "ops"),
                new CreatePageStep(2, "A", "g2", "r2", "p1", null, "text 2"),
                new CreateConversationStep(3, "A", "c3", ConversationKind.General, null),
                new AddMessageStep(4, "A", "x4", "c3", MessageRole.Assistant, "message 4", ["r2|g2"], [], null, null),
                new SettleStep(5, 20),
                new ForgeStep(6, "B", "c4.0", "Second"),
                new ExpungeStep(7, "B", ["g2"]),
                new ConvergeStep(8),
            ]))
        {
            Is = OnlyTheProductKeepsASecondWriteWhole,
        },
        ["r5-a-second-write-of-a-redacted-message"] = new(
            "The contract on SecondWrite defines it for every creation of a row of user history. The product's adapter looks for a text to alter, and throws for a message created redacted, which has none (ProductSiteHost.WriteOther); the model gives it the other role. With an adapter that does the same, what is left is the difference of the history above it: the product takes the second write for whole, the model for redacted. The product's part of decision 144 is to mend both, the adapter with it.",
            ["product threw NotSupportedException", "Log differs at ?1"],
            new History(8124UL, true,
            [
                new CreateProjectStep(1, "A", "p1", "ops"),
                new CreatePageStep(2, "A", "g2", "r2", "p1", null, "text 2"),
                new CreateConversationStep(3, "A", "c3", ConversationKind.General, null),
                new ExpungeStep(4, "A", ["g2"]),
                new AddMessageStep(5, "A", "x5", "c3", MessageRole.Assistant, "message 5", ["r2|g2"], [], null, null),
                new SettleStep(6, 20),
                new ForgeStep(7, "B", "c5.0", "Second"),
                new ConvergeStep(8),
            ]))
        {
            Is = OnlyTheProductKeepsASecondWriteWhole,
        },
    };

    /// <summary>The held form alone, of the rejected second write of a message; or that the product's adapter could not forge it.</summary>
    private static bool OnlyTheProductKeepsASecondWriteWhole(Finding f) =>
        f.Comparison == "exception"
            ? f.Detail.Contains("DeliverForged{Forgery=SecondWrite{}", StringComparison.Ordinal) && f.Detail.Contains("The original has no Content", StringComparison.Ordinal)
            : OnlyDiffersIn(f, "] Redacted ", "] Whole ") && f.Model is [var only] && only.Contains(" Message.Update ", StringComparison.Ordinal) && only.Contains("Rejection=SecondWrite", StringComparison.Ordinal);

    [Fact]
    public void The_second_write_kept_whole_covers_no_other_difference()
    {
        static Finding Of(string type, string product, string model, string rejection) => new("product-model", "Log differs at ?1", 8, "x")
        {
            Product = [$"?1 {type} blobs [] {product} Rejection={rejection}"],
            Model = [$"?1 {type} blobs [] {model} Rejection={rejection}"],
        };
        Assert.True(OnlyTheProductKeepsASecondWriteWhole(Of("Message.Update", "Whole", "Redacted", "SecondWrite")));
        Assert.False(OnlyTheProductKeepsASecondWriteWhole(Of("Message.Update", "Redacted", "Whole", "SecondWrite")), "the sides the other way round");
        Assert.False(OnlyTheProductKeepsASecondWriteWhole(Of("Message.Update", "Stub", "Redacted", "SecondWrite")), "another form");
        Assert.False(OnlyTheProductKeepsASecondWriteWhole(Of("Message.Create", "Whole", "Redacted", "SecondWrite")), "another change");
        Assert.False(OnlyTheProductKeepsASecondWriteWhole(Of("Message.Update", "Whole", "Redacted", "Fault")), "another rejection");
        Assert.False(OnlyTheProductKeepsASecondWriteWhole(new Finding("exception", "product threw NotSupportedException", 7, "another")));
    }

    /// <summary>Whether every line of the model holds <paramref name="model"/> and, that alone read as <paramref name="product"/>, is the product's line.</summary>
    private static bool OnlyDiffersIn(Finding f, string model, string product) =>
        f.Model.Count > 0 && f.Model.All(l => l.Contains(model, StringComparison.Ordinal))
        && f.Product.SequenceEqual(f.Model.Select(l => l.Replace(model, product, StringComparison.Ordinal)), StringComparer.Ordinal);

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
