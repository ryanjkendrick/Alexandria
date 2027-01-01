using Alexandria.Core;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// Decision 122, part B, step 1: what is excused while the model is ahead of the product is no wider than it says. The whole class goes with the allowances.
/// Taken out by: decision 122, part B, step 2.
/// </summary>
public sealed class ModelAheadAllowanceTests(ITestOutputHelper output)
{
    private const string OlderReport = "s100091-two-restores-beside-an-older-peer-instance";

    private const string LoweredMark = "s105038-the-newest-fenced-beside-a-restore-left-to-f8";

    private const string Parted = "d146-a-peer-registered-in-the-exchange-that-lifts-the-fence";

    private const string View = "Replication.Peers[] = PeerView{AcknowledgedWatermarks={siteA/#1=>7}, IsCurrent=false, LastSuccessAt=2026-01-01T00:00:00.0000000, Peer=siteB, ReportedHeads={siteA/#1=>7}, "
        + "ReportedRules=RuleVersions{Current=RuleVersion{Value=1}, MinimumCompatible=RuleVersion{Value=1}}, Status=Enabled}";

    private const string Heads = "LastSuccessAt=2026-01-01T00:00:00.0000000, Peer=siteB, ReportedHeads={siteA/#1=>7}";

    private const string NoHeads = "LastSuccessAt=null, Peer=siteB, ReportedHeads={}";

    private const string Rules = "RuleVersions{Current=RuleVersion{Value=1}, MinimumCompatible=RuleVersion{Value=1}}";

    private async Task<RunReport> Run(string name, IReadOnlyList<KnownDisagreement> excuses, Parting? parting, Implementation side = Implementation.Model,
        Func<SiteRef, ReplicationState, ReplicationState>? replication = null)
    {
        var run = await Oracle.Run(FixedSeedRuns.Histories.Single(h => h.Name == name).History, new OracleOptions
        {
            MaxFindings = 50,
            Excuses = excuses,
            Parting = parting,
            Comparisons = Comparisons.ProductAgainstModel,
            Plant = replication is null ? null : (implementation, inner) => implementation != side ? inner : new PlantedWorld(inner) { Replication = replication },
        });
        output.WriteLine(run.Summary());
        return run;
    }

    private static ReplicationState Peers(ReplicationState state, Func<PeerView, PeerView> altered) => state with { Peers = new ValueList<PeerView>(state.Peers.Select(altered)) };

    /// <summary>With its allowances each history runs clean to its end; without them it shows, at its last step and at A#2 alone, the members they cover and nothing else.</summary>
    [Theory]
    [InlineData(OlderReport, 75, "Replication.Peers[]")]
    [InlineData(LoweredMark, 17, "Replication.HighWaterMark[siteB/#22]", "Replication.Peers[]")]
    public async Task The_allowances_cover_all_there_is_to_excuse(string name, int step, params string[] members)
    {
        var with = await Run(name, FixedSeedRuns.ExcusesOf(name), null);
        Assert.False(with.Failed, with.Summary());
        Assert.Null(with.CrossStopped);
        var finding = Assert.Single((await Run(name, KnownDisagreements.All, null)).Findings);
        Assert.Equal(step, finding.Step);
        Assert.StartsWith("at A#2:", finding.Detail, StringComparison.Ordinal);
        Assert.Equal(members, finding.Product.Select(l => l.Split(" = ")[0]));
        Assert.Equal(members, finding.Model.Select(l => l.Split(" = ")[0]));
    }

    /// <summary>A neighbouring member of the same observation, wrong on either side, is found beside what is excused.</summary>
    [Theory]
    [InlineData(OlderReport, Implementation.Model)]
    [InlineData(OlderReport, Implementation.Product)]
    [InlineData(LoweredMark, Implementation.Model)]
    [InlineData(LoweredMark, Implementation.Product)]
    public async Task A_neighbouring_member_is_not_excused(string name, Implementation side)
    {
        foreach (var altered in new Func<ReplicationState, ReplicationState>[]
        {
            s => Peers(s, p => p with { IsCurrent = !p.IsCurrent }),
            s => Peers(s, p => p with { Status = PeerStatus.Disabled }),
            s => Peers(s, p => p with { AcknowledgedWatermarks = new ValueMap<OriginStream, Sequence>(p.AcknowledgedWatermarks.ToDictionary(a => a.Key, a => new Sequence(a.Value.Value + 1))) }),
            s => s with { Cursors = new ValueMap<OriginStream, StreamCursor>(s.Cursors.ToDictionary(c => c.Key, c => c.Value with { Applied = new Sequence(c.Value.Applied.Value + 1) })) },
        })
        {
            var run = await Run(name, FixedSeedRuns.ExcusesOf(name), null, side, (site, state) => site == new SiteRef("A", 2) ? altered(state) : state);
            Assert.Contains(run.Findings, f => f.Signature.StartsWith("Replication differs at Replication.", StringComparison.Ordinal));
        }
    }

    /// <summary>A report that the product shows and the model never had is excused, whichever part of it; one that the model shows too, or that the product dropped, is not.</summary>
    [Fact]
    public void Only_a_report_that_the_model_dropped_is_excused()
    {
        var pair = KnownDisagreements.ReportOfAnOlderInstanceKept.Pair!;
        var noAcknowledgement = View.Replace("{siteA/#1=>7}, IsCurrent", "{}, IsCurrent", StringComparison.Ordinal);
        var noSuccess = View.Replace(Heads, NoHeads, StringComparison.Ordinal);
        var noRules = View.Replace(Rules, "null", StringComparison.Ordinal);
        foreach (var dropped in new[] { noAcknowledgement, noSuccess, noAcknowledgement.Replace(Heads, NoHeads, StringComparison.Ordinal) })
        {
            Assert.NotEqual(View, dropped);
            Assert.True(pair(View, dropped), dropped);
            Assert.False(pair(dropped, View), "the product dropped it: " + dropped);
        }

        // Decision 162 (5): the rule versions last heard stay.
        Assert.False(pair(View, noRules));

        // Where the acknowledgement goes the last pull counts no more, so the peer may be current in the product alone (the row of RegisteredAgainTests); not in the model alone, nor where the
        // acknowledgement is the same. A success dropped at a peer that either calls current would be another difference.
        static string Current(string view) => view.Replace("IsCurrent=false", "IsCurrent=true", StringComparison.Ordinal);
        Assert.True(pair(Current(View), Current(noAcknowledgement)));
        Assert.True(pair(Current(View), noAcknowledgement));
        Assert.False(pair(View, Current(noAcknowledgement)));
        Assert.False(pair(Current(View), View));
        Assert.False(pair(Current(View), Current(noSuccess)));
        Assert.False(pair(Current(View), noSuccess));
        Assert.False(pair(View, View));
        foreach (var (from, to) in new[]
        {
            ("{siteA/#1=>7}, IsCurrent", "{siteA/#1=>6}, IsCurrent"), ("ReportedHeads={siteA/#1=>7}", "ReportedHeads={siteA/#1=>6}"), ("ReportedHeads={siteA/#1=>7}", "ReportedHeads={}"),
            ("LastSuccessAt=2026-01-01T00:00:00.0000000", "LastSuccessAt=null"), ("Current=RuleVersion{Value=1}", "Current=RuleVersion{Value=2}"),
            ("IsCurrent=false", "IsCurrent=true"), ("Peer=siteB", "Peer=siteA"), ("Status=Enabled", "Status=Disabled"),
        })
        {
            var other = View.Replace(from, to, StringComparison.Ordinal);
            Assert.NotEqual(View, other);
            Assert.False(pair(View, other), other);
        }
    }

    /// <summary>
    /// Decision 163: A has pulled; (11) it starts on a build of another rule version and (12) on its own again; (13) retention, over a page deleted for longer than the minimum age that B has
    /// acknowledged; (14) a pull; (15) retention again.
    /// </summary>
    private static History PurgeAfterAnotherRuleVersion() => new(1UL, true,
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        new CreatePageStep(2, "A", "g2", "r2", "p1", null, "text"),
        new SettleStep(3, 20),
        new DeleteStep(4, "A", "g2"),
        new SettleStep(5, 20),
        new ClockChangeStep(6, null, "Elapse", 7862400L, false, 0L),
        new SettleStep(7, 20),
        new SetBuildStep(11, "A", "Rules:2:1"),
        new SetBuildStep(12, "A", "Current"),
        new RunJobStep(13, "A", SiteJob.Retention),
        new PullStep(14, "A", "B", "Everything", [], 0, 0L, null, false, null),
        new RunJobStep(15, "A", SiteJob.Retention),
    ]);

    private async Task<RunReport> RunPurge(IReadOnlyList<KnownDisagreement> excuses, IReadOnlyCollection<int> leftOut, Implementation side = Implementation.Model,
        Func<SiteRef, ReplicationState, ReplicationState>? replication = null, Action<SimulationAction>? seen = null)
    {
        var history = PurgeAfterAnotherRuleVersion();
        var run = await Oracle.Run(history with { Steps = [.. history.Steps.Where(s => !leftOut.Contains(s.Id))] }, new OracleOptions
        {
            MaxFindings = 50,
            Excuses = excuses,
            Comparisons = Comparisons.ProductAgainstModel,
            Watch = new Dictionary<int, Func<WorldRun, StepResult, Task<string>>> { [13] = Facts.Outcome("A"), [15] = Facts.Outcome("A") },
            Plant = replication is null ? null : (implementation, inner) => implementation != side ? inner : new PlantedWorld(inner)
            {
                Replication = replication,
                Outcome = (action, result) =>
                {
                    seen?.Invoke(action);
                    return result;
                },
            },
        });
        output.WriteLine(run.Summary());
        foreach (var fact in run.Facts.SelectMany(f => f.Value.Select(v => $"{f.Key}: {v}")))
        {
            output.WriteLine(fact);
        }

        return run;
    }

    /// <summary>A peer that the product alone calls current is excused from the start on another rule version to the next pull, and there alone: the history without its retention runs is clean to its end.</summary>
    [Fact]
    public async Task A_pull_under_another_rule_version_is_excused_until_the_next_pull_and_there_alone()
    {
        var with = await RunPurge(KnownDisagreements.All, [13, 15]);
        Assert.False(with.Failed, with.Summary());
        Assert.Null(with.CrossStopped);
        Assert.Equal(2, with.Excused[KnownDisagreements.PullUnderAnotherRuleVersionCounted.Name]);

        var without = await RunPurge([], [13, 15]);
        Assert.Equal(11, Assert.Single(without.Findings).Step);

        // The same difference planted at every step: found at the first step at which a pull counts, before any change of build; and at the step after the pull that follows one.
        ReplicationState NotCurrent(SiteRef site, ReplicationState state) => site == new SiteRef("A", 1) ? Peers(state, p => p with { IsCurrent = false }) : state;
        Assert.Equal(3, (await RunPurge(KnownDisagreements.All, [13, 15], Implementation.Model, NotCurrent)).Findings[0].Step);
        var ran = false;
        var after = await RunPurge(KnownDisagreements.All, [13], Implementation.Model, (site, state) => ran ? NotCurrent(site, state) : state, action => ran |= action is RunJob);
        Assert.Equal(15, after.Findings[0].Step);
    }

    /// <summary>X-3: what follows from it is no part of the allowance: the product purges where the model does not, and the two are found to differ there. With a pull between, both purge.</summary>
    [Fact]
    public async Task A_purge_after_another_rule_version_is_found()
    {
        var run = await RunPurge(KnownDisagreements.All, []);
        Assert.Equal(13, run.Findings[0].Step);
        Assert.StartsWith("outcome", run.Findings[0].Signature, StringComparison.Ordinal);
        Assert.Equal(["product: job Retention: 1 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued", "model: job Retention: 0 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued"], run.Facts[13]);

        var pulled = await RunPurge(KnownDisagreements.All, [13]);
        Assert.False(pulled.Failed, pulled.Summary());
        Assert.Null(pulled.CrossStopped);
        Assert.Equal(["product: job Retention: 1 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued", "model: job Retention: 1 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued"], pulled.Facts[15]);
    }

    /// <summary>A mark is excused only where both sides show one of the same stream and the product's is the lower.</summary>
    [Theory]
    [InlineData("Replication.HighWaterMark[siteB/#22] = 0", "Replication.HighWaterMark[siteB/#22] = 2", true)]
    [InlineData("Replication.HighWaterMark[siteB/#22] = 2", "Replication.HighWaterMark[siteB/#22] = 0", false)]
    [InlineData("Replication.HighWaterMark[siteB/#22] = 0", "Replication.HighWaterMark[siteB/#3] = 2", false)]
    [InlineData("Replication.HighWaterMark = {}", "Replication.HighWaterMark[siteB/#22] = 2", false)]
    public void Only_a_mark_lower_in_the_product_is_excused(string product, string model, bool excused) =>
        Assert.Equal(excused, KnownDisagreements.MarkLoweredWithoutTheRow.Pair!(product, model));

    /// <summary>
    /// The parting is excused as it stands, at its step: not where it is not given, nor where the product registers no peer as it lifts the fence (seeded fault K22), nor where the model lifts
    /// the fence too, nor where another member differs beside it.
    /// </summary>
    [Fact]
    public async Task The_parting_is_excused_only_as_it_stands()
    {
        var parting = FixedSeedRuns.PartingOf(Parted)!;
        var with = await Run(Parted, KnownDisagreements.All, parting);
        Assert.False(with.Failed, with.Summary());
        Assert.Equal($"step 9 ({parting.Name})", with.CrossStopped);

        var second = new SiteRef("A", 2);
        foreach (var run in new[]
        {
            await Run(Parted, KnownDisagreements.All, null),
            await Run(Parted, KnownDisagreements.All, parting, Implementation.Product, (site, s) => site == second && s.ReadOnly is null ? s with { Peers = ValueList<PeerView>.Empty } : s),
            await Run(Parted, KnownDisagreements.All, parting, Implementation.Model, (site, s) => site == second && s.Peers.Count == 0 && s.ReadOnly is not null ? s with { ReadOnly = null } : s),
            await Run(Parted, KnownDisagreements.All, parting, Implementation.Product, (site, s) => site == second && s.ReadOnly is null ? s with { Buffer = s.Buffer, RestoreStep = null } : s),
        })
        {
            Assert.Contains(run.Findings, f => f.Comparison == "product-model");
        }
    }
}
