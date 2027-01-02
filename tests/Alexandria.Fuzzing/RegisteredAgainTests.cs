using Alexandria.Core;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// The number of pruned changes a registration again has to acknowledge (K-4, decisions 122 and 152), as the harness counts it for itself (<see cref="RegisteredAgain"/>), against numbers
/// counted by hand from the rules.
/// </summary>
public sealed class RegisteredAgainTests(ITestOutputHelper output)
{
    /// <summary>The histories, each with the step that registers the peer again; the number it has to give is stated there, with the reason.</summary>
    private static readonly Dictionary<string, (int Step, History History)> s_counted = new(StringComparer.Ordinal)
    {
        // K-1: a site that holds no row yet for the peer's site "keeps the report, and counts no acknowledgement from it until the row arrives"; K-4 looks at the row when the request is judged.
        // A holds no row of B's site before it first pulls from B (4). B, seeded from A, has A registered from the start. Its second request (3) reports A's 6 changes
        // of its start and the registration of B, the 7th, which the first (2) brought it.
        ["an acknowledgement given before the row of the peer's site came"] = (8, new History(1UL, true,
        [
            new ConfigurePeerStep(1, "A", "B", PeerAction.Register),
            Pull(2, "B", "A"),
            Pull(3, "B", "A"),
            Pull(4, "A", "B"),
            new ConfigurePeerStep(5, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(6, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(7, "A", SiteJob.ChangeLogPruning),
            // The deregistration.
            new RegisterPeerStep(8, "A", "B", "None") { PrunedChanges = 1 },
        ])
        { Unregistered = true }),

        // K-4: "it counts for nothing ... at a site that holds no row of the peer's site". The same without A's pull.
        ["an acknowledgement at a site without the row of the peer's site"] = (8, new History(1UL, true,
        [
            new ConfigurePeerStep(1, "A", "B", PeerAction.Register),
            Pull(2, "B", "A"),
            Pull(3, "B", "A"),
            new ConfigurePeerStep(5, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(6, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(7, "A", SiteJob.ChangeLogPruning),
            // A's 7 and the deregistration.
            new RegisterPeerStep(8, "A", "B", "None") { PrunedChanges = 8 },
        ])
        { Unregistered = true }),

        // K-1: "A report kept from an instance that the row shows to be an older one is dropped". The same, but B is restored before A's pull, which brings the row and B#2 as B's current instance.
        ["an acknowledgement the row shows to be an older instance's"] = (8, new History(1UL, true,
        [
            new ConfigurePeerStep(1, "A", "B", PeerAction.Register),
            Pull(2, "B", "A"),
            Pull(3, "B", "A"),
            new TakeBackupStep(9, "B", "b9"),
            new LinkStep(10, "A", "B", false),
            new RestoreBackupStep(11, "b9", true, false, true, true, null),
            new LinkStep(12, "A", "B#2", true),
            Pull(4, "A", "B#2"),
            new ConfigurePeerStep(5, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(6, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(7, "A", SiteJob.ChangeLogPruning),
            // A's 7 and the deregistration.
            new RegisterPeerStep(8, "A", "B", "None") { PrunedChanges = 8 },
        ])
        { Unregistered = true }),

        // P-9: a request refused for the rule version records the peer's rule versions "and nothing else of what it reports". A has heard from B#1 (1) and learns of B#2 by its own pull (6), so
        // that B#1's acknowledgement counts for nothing. B#2's one request (8) is refused by A, whose build accepts version 2 and above: B#2 has acknowledged nothing.
        ["a request refused for the rule version reports nothing"] = (12, new History(2UL, true,
        [
            .. LearnsOfANewIncarnation(),
            new SetBuildStep(7, "A", "Rules:2:2"),
            Pull(8, "B#2", "A"),
            new SetBuildStep(13, "A", "Current"),
            new ConfigurePeerStep(9, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(10, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(11, "A", SiteJob.ChangeLogPruning),
            // A's 7 changes of its start and the deregistration.
            new RegisterPeerStep(12, "A", "B", "None") { PrunedChanges = 8 },
        ])),

        // P-9: "A site that finds its own version below the minimum that a request gives answers it as any other request, and records what it reports; the site that asked refuses the answer".
        // The same, but the build that accepts version 2 and above is B#2's: the pull ends in the same refusal, and A has B#2's report.
        ["an answer refused for the rule version leaves the report"] = (12, new History(2UL, true,
        [
            .. LearnsOfANewIncarnation(),
            new SetBuildStep(7, "B#2", "Rules:2:2"),
            Pull(8, "B#2", "A"),
            new SetBuildStep(13, "B#2", "Current"),
            new ConfigurePeerStep(9, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(10, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(11, "A", SiteJob.ChangeLogPruning),
            // The deregistration.
            new RegisterPeerStep(12, "A", "B", "None") { PrunedChanges = 1 },
        ])),

        // Decision 126, C-167: a rejected change is acknowledged, served and pruned as any other, so one that is still held is not pruned. B has acknowledged A#1's 7 changes of its start (1).
        // A#1's 8th creates a project (2); its 9th is, in its log, a second creation of that project by another change (4, 5), a fault to whoever receives it (D-7). The backup A#2 is restored
        // from holds the 8th and not the 9th, which A#2 is given by B 91 days later (11) and rejects. It then prunes the 8 of A#1's stream that it has held for 91 days, and the 2 changes of
        // its own adoption; the 9th it has held for none.
        ["a rejected change that is the lowest held of a retired stream"] = (14, new History(3UL, true,
        [
            new SettleStep(1, 20),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new TakeBackupStep(3, "A", "b3"),
            new CreateProjectStep(4, "A", "p4", "ops-2"),
            new ForgeInLogStep(5, "A", "c4.0", "c2.0"),
            Pull(6, "B", "A"),
            new LinkStep(7, "A", "B", false),
            new RestoreBackupStep(8, "b3", true, false, true, true, null),
            new ClockChangeStep(9, null, "Elapse", 7862400L, false, 0L),
            new LinkStep(10, "A#2", "B", true),
            Pull(11, "A#2", "B"),
            new ConfigurePeerStep(12, "A#2", "B", PeerAction.Deregister),
            new RunJobStep(13, "A#2", SiteJob.ChangeLogPruning),
            // The project, and the 2 of the adoption.
            new RegisterPeerStep(14, "A#2", "B", "None") { PrunedChanges = 3 },
        ])),

        // K-1: a watermark is "reported on every pull", and a restore replays by pulls, which are no steps of the history. B#2 is restored from a backup with A's 7 changes of its start: its replay
        // reports them, as B's current instance, and brings it the label, A's 8th (3), which it reports to nobody.
        ["a restore that replays has reported"] = (20, new History(4UL, true,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "B", "b2"),
            new CreateLabelStep(3, "A", "l3", "not acknowledged"),
            new RestoreBackupStep(4, "b2", true, false, true, false, null),
            new ConfigurePeerStep(17, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(18, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(19, "A", SiteJob.ChangeLogPruning),
            // The label and the deregistration.
            new RegisterPeerStep(20, "A", "B", "None") { PrunedChanges = 2 },
        ])),

        // The same of a seed, exported before the label is written.
        ["a seed that replays has reported"] = (20, new History(5UL, true,
        [
            new SettleStep(1, 20),
            new ExportSeedStep(2, "A", "e2"),
            new CreateLabelStep(3, "A", "l3", "not acknowledged"),
            new SeedSiteStep(4, "e2", "B", false, null),
            new ConfigurePeerStep(17, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(18, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(19, "A", SiteJob.ChangeLogPruning),
            // The label and the deregistration.
            new RegisterPeerStep(20, "A", "B", "None") { PrunedChanges = 2 },
        ])),

        // The same of an isolated restore, which replays once it is enabled.
        ["a restore enabled later has reported"] = (20, new History(6UL, true,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "B", "b2"),
            new CreateLabelStep(3, "A", "l3", "not acknowledged"),
            new RestoreBackupStep(4, "b2", false, false, true, false, null),
            new EnableReplicationStep(5, "B#2", false),
            new ConfigurePeerStep(17, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(18, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(19, "A", SiteJob.ChangeLogPruning),
            // The label and the deregistration.
            new RegisterPeerStep(20, "A", "B", "None") { PrunedChanges = 2 },
        ])),

        // A restore stopped before its replay, and its completion, ask A for its incarnations and pull nothing: a call reports no watermark. A knows B#1 as B's current instance still, and its
        // acknowledgement of the 7 counts.
        ["a restore that only asks has not reported"] = (20, new History(7UL, true,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "B", "b2"),
            new CreateLabelStep(3, "A", "l3", "not acknowledged"),
            new RestoreBackupStep(4, "b2", true, true, true, false, null),
            new CompleteRestoreStep(5, "B#2"),
            new ConfigurePeerStep(17, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(18, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(19, "A", SiteJob.ChangeLogPruning),
            // The label and the deregistration.
            new RegisterPeerStep(20, "A", "B", "None") { PrunedChanges = 2 },
        ])),

        // B#2 opened degraded, out of A's reach. A learns of it by a pull of its own (6), so that B#1's acknowledgement counts for nothing. B#2 is open and has nothing to enable (7).
        ["an enabling that pulls nothing reports nothing"] = (20, new History(8UL, true,
        [
            .. LearnsOfANewIncarnation(),
            new EnableReplicationStep(7, "B#2", false),
            new ConfigurePeerStep(17, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(18, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(19, "A", SiteJob.ChangeLogPruning),
            // A's 7 changes of its start and the deregistration.
            new RegisterPeerStep(20, "A", "B", "None") { PrunedChanges = 8 },
        ])),

        // K-1, the row coming after the report, with a restore: A holds no row of B's site when B#2's replay reports to it (11), and gets it by its own pull (4), with B#2 as B's current instance.
        ["a restore that has reported to a site without the row"] = (20, new History(9UL, true,
        [
            new ConfigurePeerStep(1, "A", "B", PeerAction.Register),
            Pull(2, "B", "A"),
            Pull(3, "B", "A"),
            new TakeBackupStep(10, "B", "b10"),
            new RestoreBackupStep(11, "b10", true, false, true, false, null),
            Pull(4, "A", "B#2"),
            new ConfigurePeerStep(17, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(18, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(19, "A", SiteJob.ChangeLogPruning),
            // The deregistration.
            new RegisterPeerStep(20, "A", "B", "None") { PrunedChanges = 1 },
        ])
        { Unregistered = true }),
    };

    /// <summary>A registration again past 5 pruned changes, at step 15.</summary>
    private static readonly History s_pastPruned = FixedSeedRuns.Histories.Single(h => h.Name == "c142-retired-instance-pruned-its-own-stream").History;

    private static PullStep Pull(int id, string puller, string responder) => new(id, puller, responder, "Everything", [], 0, 0L, null, false, null);

    /// <summary>B is restored out of A's reach and opens degraded, so that no request of B#2 has reached A when A learns of its incarnation by a pull of its own.</summary>
    private static Step[] LearnsOfANewIncarnation() =>
    [
        new SettleStep(1, 20),
        new TakeBackupStep(2, "B", "b2"),
        new LinkStep(3, "A", "B", false),
        new RestoreBackupStep(4, "b2", true, false, true, true, null),
        new LinkStep(5, "A", "B#2", true),
        Pull(6, "A", "B#2"),
    ];

    public static TheoryData<string> Names => [.. s_counted.Keys];

    /// <summary>The number the rules give is the harness's count, in both worlds, and the model's: the history finds nothing.</summary>
    [Theory]
    [MemberData(nameof(Names))]
    public async Task The_count_is_the_number_the_rules_give(string name)
    {
        var (step, history) = s_counted[name];
        // K-1: "A report kept from an instance that the row shows to be an older one is dropped": the product keeps the acknowledgement until then. Taken out by: decision 122, part B, step 2b.
        var ahead = name == "an acknowledgement the row shows to be an older instance's";
        var run = await Oracle.Run(history, new OracleOptions
        {
            MaxFindings = 50,
            Excuses = ahead ? [.. KnownDisagreements.All, .. new[] { 4, 5, 6, 7 }.Select(s => KnownDisagreements.AcknowledgementOfAnOlderInstanceKept.At(s, "A", 1))] : KnownDisagreements.All,
        });
        Assert.Equal(ahead, run.Excused.ContainsKey(KnownDisagreements.AcknowledgementOfAnOlderInstanceKept.Name));
        output.WriteLine(run.Summary());
        foreach (var asked in run.RegisteredPastPruned)
        {
            output.WriteLine(asked.ToString());
        }

        Assert.False(run.Failed, run.Summary());
        Assert.Null(run.CrossStopped);
        var stated = history.Steps.OfType<RegisterPeerStep>().Single(s => s.Id == step).PrunedChanges;
        Assert.Equal([(step, stated!.Value)], run.RegisteredPastPruned.Select(r => (r.Step, r.Counted)));
    }

    /// <summary>
    /// What the product showed at a watched step. A step leaves nothing only where the history ended at it or before it: an action threw, a race stalled, or no schedule of the model gave the product's race.
    /// Each of these is a finding, and the test then fails with what the run found.
    /// </summary>
    private static string ShownByTheProduct(RunReport run, int step, int seed)
    {
        Assert.True(run.Facts.TryGetValue(step, out var shown), $"seed {seed}: step {step} showed nothing, since the history ended before its facts are taken. {run.Summary()}");
        return shown[0];
    }

    /// <summary>
    /// A race runs in either order, whichever it is written in. B, whose pull runs beside its registration again at A, is refused or has acknowledged A's 7 changes of its start; so once A has
    /// deregistered it once more and pruned all it wrote, the number is 10 (the 7, the two deregistrations and the registration between them) or 3.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_count_after_a_pull_beside_a_registration_is_that_of_the_order_they_ran_in(bool pullFirst)
    {
        var pull = Pull(3, "B", "A");
        var register = new ConfigurePeerStep(4, "A", "B", PeerAction.Register);
        var seen = new HashSet<long>();
        for (var seed = 1; seed <= 8; seed++)
        {
            var run = await Oracle.Run(new History(10UL, true,
            [
                new SettleStep(1, 20),
                new ConfigurePeerStep(2, "A", "B", PeerAction.Deregister),
                new RaceStep(5, pullFirst ? pull : register, pullFirst ? register : pull, 1, seed),
                new ConfigurePeerStep(6, "A", "B", PeerAction.Deregister),
                new ClockChangeStep(7, null, "Elapse", 7862400L, false, 0L),
                new RunJobStep(8, "A", SiteJob.ChangeLogPruning),
                new ConfigurePeerStep(9, "A", "B", PeerAction.Register),
            ]), new OracleOptions
            {
                MaxFindings = 50,
                Watch = new Dictionary<int, Func<WorldRun, StepResult, Task<string>>>
                {
                    [5] = (_, result) => Task.FromResult(new[] { ((RaceOutcome)result.Outcome!).Runs[0].First, ((RaceOutcome)result.Outcome).Runs[0].Second }.OfType<DeliveryReport>().Single().Result.ToString()),
                },
            });
            var fact = ShownByTheProduct(run, 5, seed);
            var answered = fact == "product: Completed";
            output.WriteLine($"seed {seed}, {fact}, {string.Join(", ", run.RegisteredPastPruned)}");
            Assert.False(run.Failed, run.Summary());
            Assert.Null(run.CrossStopped);
            Assert.Equal([answered ? 3L : 10L], run.RegisteredPastPruned.Select(r => r.Counted));
            seen.Add(answered ? 3 : 10);
        }

        Assert.Equal(2, seen.Count);
    }

    /// <summary>
    /// A pull beside the deregistration of its puller may be refused at a later request than its first, which reported (K-1). B#2, which A knows as B's current instance and has not heard from,
    /// reports 8 of A's changes, one more than B#1 did; pruned are those, a label and the deregistration. The number is 2 where A has heard it, and 10 where not.
    /// </summary>
    [Fact]
    public async Task A_pull_refused_after_its_first_request_has_reported()
    {
        var seen = new HashSet<(string, long)>();
        for (var seed = 1; seed <= 12; seed++)
        {
            var run = await Oracle.Run(new History(12UL, true,
            [
                new SettleStep(1, 20),
                new CreateLabelStep(2, "A", "l2", "reported by the restored instance"),
                Pull(3, "B", "A"),
                new TakeBackupStep(4, "B", "b4"),
                new LinkStep(5, "A", "B", false),
                new RestoreBackupStep(6, "b4", true, false, true, true, null),
                new LinkStep(7, "A", "B#2", true),
                Pull(8, "A", "B#2"),
                new CreateLabelStep(15, "A", "l15", "for a request after the first"),
                new RaceStep(11, Pull(9, "B#2", "A"), new ConfigurePeerStep(10, "A", "B", PeerAction.Deregister), 1, seed),
                new ClockChangeStep(12, null, "Elapse", 7862400L, false, 0L),
                new RunJobStep(13, "A", SiteJob.ChangeLogPruning),
                new ConfigurePeerStep(14, "A", "B", PeerAction.Register),
            ]), new OracleOptions
            {
                MaxFindings = 50,
                Watch = new Dictionary<int, Func<WorldRun, StepResult, Task<string>>>
                {
                    [11] = (_, result) => Task.FromResult(((DeliveryReport)((RaceOutcome)result.Outcome!).Runs[0].First!).Result.ToString()),
                },
            });
            var fact = ShownByTheProduct(run, 11, seed);
            output.WriteLine($"seed {seed}, {fact}, {string.Join(", ", run.RegisteredPastPruned)}");
            Assert.False(run.Failed, run.Summary());
            seen.Add((fact, Assert.Single(run.RegisteredPastPruned).Counted));
        }

        Assert.Contains(("product: RefusedDeregistered", 2L), seen);
        Assert.Contains(("product: RefusedDeregistered", 10L), seen);
    }

    /// <summary>The same of the purges: retention run beside the deregistration of the peer has issued its purge before it, where it is not asked about, or after, where it is (K-4, decision 91).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_purges_beside_a_deregistration_are_counted_from_it(bool retentionFirst)
    {
        var retention = new RunJobStep(8, "A", SiteJob.Retention);
        var deregister = new ConfigurePeerStep(9, "A", "B", PeerAction.Deregister);
        var seen = new HashSet<string>();
        for (var seed = 1; seed <= 8; seed++)
        {
            var run = await Oracle.Run(new History(11UL, true,
            [
                new CreateProjectStep(1, "A", "p1", "ops"),
                new CreatePageStep(2, "A", "g2", "r2", "p1", null, "purged by retention"),
                new DeleteStep(3, "A", "g2"),
                new SettleStep(4, 20),
                new ClockChangeStep(5, null, "Elapse", 7862400L, false, 0L),
                new SettleStep(6, 20),
                new RaceStep(10, retentionFirst ? retention : deregister, retentionFirst ? deregister : retention, 1, seed),
                new RegisterPeerStep(11, "A", "B", "None"),
            ]), new OracleOptions
            {
                MaxFindings = 50,
                Watch = new Dictionary<int, Func<WorldRun, StepResult, Task<string>>>
                {
                    [10] = async (world, _) => (await world.RegisteredAgain.Purged(world.Site("A")!)).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    [11] = Facts.Outcome("A"),
                },
            });
            var (counted, registered) = (ShownByTheProduct(run, 10, seed), ShownByTheProduct(run, 11, seed));
            output.WriteLine($"seed {seed}: {counted}; {registered}");
            Assert.False(run.Failed, run.Summary());
            Assert.Equal(counted == "product: 1" ? "product: refused Unacknowledged (1 purged), nothing logged" : "product: committed: PeerChanged", registered);
            seen.Add(counted);
        }

        Assert.Equal(["product: 0", "product: 1"], seen.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// K-4: a side that asks for nothing, or gives another number, where changes were pruned that the peer may lack would take the right number all the same. It is found by the request made
    /// first without the number.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData(4L)]
    public async Task A_side_that_asks_for_nothing_or_for_another_number_is_found(long? shown)
    {
        var run = await Oracle.Run(s_pastPruned, new OracleOptions
        {
            MaxFindings = 50,
            Comparisons = Comparisons.All & ~Comparisons.Ledger,
            Plant = (implementation, inner) => implementation != Implementation.Model ? inner : new PlantedWorld(inner)
            {
                Outcome = (action, result) => action is ConfigurePeer { Action: PeerAction.Register, AcknowledgedPrunedChanges: null } && result is WriteOutcome<PeerResult> { Refusal: { PrunedChanges: 5 } refusal } asked
                    ? asked with { Refusal = shown is null ? null : refusal with { PrunedChanges = shown } } : result,
            },
        });
        output.WriteLine(run.Summary());
        var finding = Assert.Single(run.Findings);
        Assert.StartsWith("Model a registration again without the number of pruned changes is not refused", finding.Signature, StringComparison.Ordinal);
        Assert.Equal(15, finding.Step);
    }

    /// <summary>
    /// K-4: the number of pruned changes a registration again gives is the harness's own. Where a history states another, the harness says so for each side, and both sides
    /// refuse it.
    /// </summary>
    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    public async Task A_wrong_number_of_pruned_changes_is_found(long number)
    {
        var history = s_pastPruned with { Steps = [.. s_pastPruned.Steps.Select(s => s is RegisterPeerStep { PrunedChanges: 5 } again ? again with { PrunedChanges = number } : s)] };
        var run = await Oracle.Run(history, new OracleOptions { MaxFindings = 50, Excuses = KnownDisagreements.All, Comparisons = Comparisons.All & ~Comparisons.Ledger });
        output.WriteLine(run.Summary());
        foreach (var side in new[] { "Product", "Model" })
        {
            Assert.Contains(run.Findings, f => f.Comparison == "invariant" && f.Signature.StartsWith(side + " a registration again states another number", StringComparison.Ordinal));
        }

        // Both sides refuse it, so they do not differ.
        Assert.DoesNotContain(run.Findings, f => f.Comparison == "product-model");
    }
}
