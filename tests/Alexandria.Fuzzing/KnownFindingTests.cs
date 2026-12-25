using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// Histories that find something today for a reason that is known. Each is recorded with what it finds and why
/// (docs/implementation/fuzzer.md, "Seeds 105,001 to 105,600", "Seeds 106,001 to 106,600" and "Phase 1A: the fields of P1A-1"). A test fails only where a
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
        ["s106393-a-creation-replayed-over-later-writes"] = new(
            "D-7: a creation whose row is present with the same origin coordinates is a replay, and only the coordinates are compared. The model asks whether a register still holds the creation's HLC for the four kinds whose view shows no origin, and records it as superseded.",
            ["outcome differs at delivered", "Log differs at #32"],
            new History(106393UL, true,
            [
                new CreateProjectStep(1, "A", "p1", "ops"),
                new CreatePrincipalStep(2, "A", "u2", "LocalUser", "Sam", null),
                new CreateModelProfileStep(3, "A", "f3", "chat", ModelRole.Chat, ModelBackend.Builtin, "model-0", null),
                new CreateChunkingConfigurationStep(4, "A", "k4", 0),
                new CreateChunkingConfigurationStep(5, "A", "k5", 1),
                new SetBuildStep(6, "B", "Unknown:Label.Create"),
                new CreateLabelStep(7, "A", "l7", "waits at B"),
                new SetCredentialStep(8, "A", "u2", null, null, null, null) { SignInName = "sam.k" },
                new SetCredentialStep(9, "A", "u2", "pw9", false, true, true) { SignInName = "pat" },
                new SetProfileAccessStep(10, "A", "f3", true),
                new SetProfileAccessStep(11, "A", "f3", false),
                new SetActiveConfigurationStep(12, "A", "k4"),
                new SetActiveConfigurationStep(13, "A", "k5"),
                new SetProjectPolicyStep(14, "A", "p1", true, "f3"),
                new SetProjectPolicyStep(15, "A", "p1", false, ""),
                new SettleStep(16, 20),
                new ExportSeedStep(17, "B", "e17"),
                new SeedSiteStep(18, "e17", "A", true, null),
                new PullStep(19, "A", "B", "Everything", [], 0, 0L, null, false, null),
            ]))
        {
            Is = OnlyTheModelCallsAReplaySuperseded,
        },
        ["s106242-the-rule-version-an-older-instance-reports"] = new(
            "K-1, X-3, P-9: a report of the peer, its rule version included, is kept only from the incarnation the site knows as the peer's current one once it has merged what the request says. The model also keeps the version by what it knew before the merge.",
            ["Replication differs at Replication.Peers"],
            new History(106242UL, true,
            [
                new TakeBackupStep(3, "B", "b3"),
                new TakeBackupStep(4, "A", "b4"),
                new RestoreBackupStep(5, "b4", true, false, false, false, null),
                new PullStep(6, "A#1", "B", "Everything", [], 0, 0L, null, false, null),
                new PutBackStep(7, "b3"),
                new PullStep(8, "A#1", "B", "Everything", [], 0, 0L, null, false, null),
            ]))
        {
            Is = OnlyTheModelKeepsTheRules,
        },
        ["s106516-a-purge-released-after-the-change-it-names"] = new(
            "D-5, X-2: a buffer judged again is taken by site, incarnation and sequence, and a change is a no-op only when what it names is in the purge set as it is judged. The model counts a purge released with the change before the change, though it comes after it.",
            ["outcome differs at released", "Log differs at #23", "Removals differs at Removals"],
            new History(106516UL, true,
            [
                new CreateProjectStep(1, "B", "p1", "ops"),
                new SetBuildStep(3, "A", "Unknown:PageRevision.AddRevision"),
                new SetBuildStep(4, "B", "Removal:Page:2"),
                new CreatePageStep(5, "B", "g5", "r5", "p1", null, "purged"),
                new SettleStep(6, 20),
                new ExpungeStep(7, "B", ["g5"]),
                new SettleStep(8, 20),
                new SetBuildStep(9, "A", "Removal:Page:2"),
                new SettleStep(10, 20),
            ]))
        {
            Is = OnlyTheModelPurgesTheRevisionFirst,
        },
    };

    /// <summary>Whether every line of the model holds <paramref name="model"/> and, that alone read as <paramref name="product"/>, is the product's line.</summary>
    private static bool OnlyDiffersIn(Finding f, string model, string product) =>
        f.Model.Count > 0 && f.Model.All(l => l.Contains(model, StringComparison.Ordinal))
        && f.Product.SequenceEqual(f.Model.Select(l => l.Replace(model, product, StringComparison.Ordinal)), StringComparer.Ordinal);

    /// <summary>The signature names every register of every revision, so the lines are held to the one field: the model's blank read as decision 134 has it gives the product's lines.</summary>
    private static bool OnlyTheModelsMediaTypeIsBlank(Finding f) =>
        OnlyDiffersIn(f, "MediaType=\" \"", "MediaType=\"application/octet-stream\"");

    /// <summary>The disposition alone, and of a creation of the four kinds alone.</summary>
    private static bool OnlyTheModelCallsAReplaySuperseded(Finding f) =>
        OnlyDiffersIn(f, "Kind=Superseded,", "Kind=Replayed,")
        && f.Model.All(l => new[] { "LocalCredential", "ModelProfileAccess", "Setting", "ProjectModelPolicy" }.Any(k => l.Contains($"{k}.Create", StringComparison.Ordinal)));

    /// <summary>The version alone, of a peer of which neither side holds anything else that was reported.</summary>
    private static bool OnlyTheModelKeepsTheRules(Finding f) =>
        OnlyDiffersIn(f, "ReportedRules=RuleVersions{Current=RuleVersion{Value=1}, MinimumCompatible=RuleVersion{Value=1}}", "ReportedRules=null")
        && f.Model.All(l => l.Contains("AcknowledgedWatermarks={}, IsCurrent=false, LastSuccessAt=null,", StringComparison.Ordinal) && l.Contains("ReportedHeads={},", StringComparison.Ordinal));

    /// <summary>The disposition alone, of the one revision; and of the removals, the one row more that the product removed.</summary>
    private static bool OnlyTheModelPurgesTheRevisionFirst(Finding f)
    {
        const string Revision = "RowRemoval{Cause=Purge, PurgedEntity=Page:#24, Row=PageRevision:#25, Table=\"-\"}";
        return f.Signature == "Removals differs at Removals"
            ? f.Product.Count == 1 && f.Product[0].Contains(Revision, StringComparison.Ordinal)
                && f.Model.SequenceEqual([f.Product[0].Replace(", " + Revision, string.Empty, StringComparison.Ordinal)], StringComparer.Ordinal)
            : OnlyDiffersIn(f, "Kind=NoOpPurged,", "Kind=Applied,") && f.Model.All(l => l.Contains("PageRevision.AddRevision", StringComparison.Ordinal));
    }

    [Fact]
    public void The_findings_of_the_first_seeds_that_name_fields_cover_no_other_difference()
    {
        static Finding Of(string signature, string product, string model) => new("product-model", signature, 1, "x") { Product = [product], Model = [model] };
        static string Change(string type, string kind) => $"Disposition=ChangeDisposition{{DiscardStep=null, Kind={kind}, Rejection=null}}, Type={type}";
        const string Delivered = "outcome differs at delivered";
        Assert.True(OnlyTheModelCallsAReplaySuperseded(Of(Delivered, Change("Setting.Create", "Replayed"), Change("Setting.Create", "Superseded"))));
        Assert.False(OnlyTheModelCallsAReplaySuperseded(Of(Delivered, Change("Setting.Update", "Replayed"), Change("Setting.Update", "Superseded"))));
        Assert.False(OnlyTheModelCallsAReplaySuperseded(Of(Delivered, Change("Principal.Create", "Replayed"), Change("Principal.Create", "Superseded"))));
        Assert.False(OnlyTheModelCallsAReplaySuperseded(Of(Delivered, Change("Setting.Create", "Applied"), Change("Setting.Create", "Superseded"))));
        Assert.False(OnlyTheModelCallsAReplaySuperseded(Of(Delivered, Change("Setting.Create", "Superseded"), Change("Setting.Create", "Replayed"))));

        static string Peer(string rules, string heads = "{}", string success = "null") =>
            $"PeerView{{AcknowledgedWatermarks={{}}, IsCurrent=false, LastSuccessAt={success}, Peer=siteA, ReportedHeads={heads}, ReportedRules={rules}, Status=Enabled}}";
        const string Rules = "RuleVersions{Current=RuleVersion{Value=1}, MinimumCompatible=RuleVersion{Value=1}}";
        const string Peers = "Replication differs at Replication.Peers";
        Assert.True(OnlyTheModelKeepsTheRules(Of(Peers, Peer("null"), Peer(Rules))));
        Assert.False(OnlyTheModelKeepsTheRules(Of(Peers, Peer(Rules), Peer("null"))));
        Assert.False(OnlyTheModelKeepsTheRules(Of(Peers, Peer("null"), Peer(Rules, heads: "{siteA/#1=>7}"))));
        Assert.False(OnlyTheModelKeepsTheRules(Of(Peers, Peer("null", success: "x"), Peer(Rules, success: "x"))));

        const string Released = "outcome differs at released";
        Assert.True(OnlyTheModelPurgesTheRevisionFirst(Of(Released, Change("PageRevision.AddRevision", "Applied"), Change("PageRevision.AddRevision", "NoOpPurged"))));
        Assert.False(OnlyTheModelPurgesTheRevisionFirst(Of(Released, Change("PageRevision.AddRevision", "NoOpPurged"), Change("PageRevision.AddRevision", "Applied"))));
        Assert.False(OnlyTheModelPurgesTheRevisionFirst(Of(Released, Change("Page.Update", "Applied"), Change("Page.Update", "NoOpPurged"))));
        static string Removals(string more) => $"Removals = [RowRemoval{{Cause=Purge, PurgedEntity=Page:#24, Row=Page:#24, Table=\"-\"}}{more}]";
        const string Revision = ", RowRemoval{Cause=Purge, PurgedEntity=Page:#24, Row=PageRevision:#25, Table=\"-\"}";
        const string Other = ", RowRemoval{Cause=Purge, PurgedEntity=Page:#24, Row=Attachment:#26, Table=\"-\"}";
        Assert.True(OnlyTheModelPurgesTheRevisionFirst(Of("Removals differs at Removals", Removals(Revision), Removals(string.Empty))));
        Assert.False(OnlyTheModelPurgesTheRevisionFirst(Of("Removals differs at Removals", Removals(string.Empty), Removals(Revision))));
        Assert.False(OnlyTheModelPurgesTheRevisionFirst(Of("Removals differs at Removals", Removals(Revision + Other), Removals(string.Empty))));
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
