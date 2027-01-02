using Alexandria.Core;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// Decision 122, part B, step 1: what is excused while the model is ahead of the product is no wider than it says. The whole class goes with the allowances.
/// Taken out by: decision 122, part B, step 2b.
/// </summary>
public sealed class ModelAheadAllowanceTests(ITestOutputHelper output)
{
    private const string OlderReport = "s100091-two-restores-beside-an-older-peer-instance";

    private const string LoweredMark = "s105038-the-newest-fenced-beside-a-restore-left-to-f8";

    private const string Parted = "d146-a-peer-registered-in-the-exchange-that-lifts-the-fence";

    private const string NoPeer = "c162-pruned-history-at-a-site-that-has-registered-no-peer";

    private const string HoldsTheRow = "c162-pruned-history-at-a-site-that-holds-the-row-and-never-registered-its-peer";

    private const string RegisteredAgain = "c163-registered-again-without-the-row-of-the-peer";

    private const string LearnedToBeOlder = "c163-the-word-of-an-instance-learned-later-to-be-an-older-one";

    private const string BesideTheReport = "c163-registered-again-beside-an-older-word-that-the-report-showed-too";

    private const string BesideASeededPeer = "c163-a-peer-seeded-from-the-site-that-holds-an-older-word";

    private const string LaterWord = "c163-the-later-word-of-an-instance-learned-later-to-be-an-older-one";

    private const string StoppedAdopted = "k2-an-enabling-where-the-restore-stopped-at-pruned-history-after-its-adoption";

    private const string StoppedNotAdopted = "k2-an-enabling-where-the-restore-stopped-at-pruned-history-before-its-adoption";

    private const string CopyAtTheWriter = "x3-a-second-copy-of-a-delete-at-the-site-that-wrote-it";

    private const string CopyThatIsTheLatest = "x3-a-forged-delete-alone-the-latest-in-the-stream-of-the-peer";

    private const string CopyAtTheReceiver = "x3-a-second-copy-of-a-delete-at-the-site-that-received-it";

    private const string View = "Replication.Peers[] = PeerView{AcknowledgedWatermarks={siteA/#1=>7}, IsCurrent=false, LastSuccessAt=2026-01-01T00:00:00.0000000, Peer=siteB, ReportedHeads={siteA/#1=>7}, "
        + "ReportedRules=RuleVersions{Current=RuleVersion{Value=1}, MinimumCompatible=RuleVersion{Value=1}}, Status=Enabled}";

    private const string Heads = "LastSuccessAt=2026-01-01T00:00:00.0000000, Peer=siteB, ReportedHeads={siteA/#1=>7}";

    private const string NoHeads = "LastSuccessAt=null, Peer=siteB, ReportedHeads={}";

    private const string Rules = "RuleVersions{Current=RuleVersion{Value=1}, MinimumCompatible=RuleVersion{Value=1}}";

    private async Task<RunReport> Run(string name, IReadOnlyList<KnownDisagreement> excuses, Parting? parting, Implementation side = Implementation.Model,
        Func<SiteRef, ReplicationState, ReplicationState>? replication = null, Func<SimulationAction, object?, object?>? outcome = null, int? without = null)
    {
        var history = FixedSeedRuns.Histories.Single(h => h.Name == name).History;
        var run = await Oracle.Run(history with { Steps = [.. history.Steps.Where(s => s.Id != without)] }, new OracleOptions
        {
            MaxFindings = 50,
            Excuses = excuses,
            Parting = parting,
            Comparisons = Comparisons.ProductAgainstModel,
            Watch = FixedSeedRuns.WatchOf(name),
            Plant = replication is null && outcome is null ? null : (implementation, inner) => implementation != side ? inner : new PlantedWorld(inner)
            {
                Replication = replication ?? ((_, state) => state),
                Outcome = outcome ?? ((_, result) => result),
            },
        });
        output.WriteLine(run.Summary());
        return run;
    }

    private static ReplicationState Peers(ReplicationState state, Func<PeerView, PeerView> altered) => state with { Peers = new ValueList<PeerView>(state.Peers.Select(altered)) };

    /// <summary>With its allowances each history runs clean to its end; without them it shows, at the first step that has one and at one instance of A alone, the members they cover and nothing else.</summary>
    [Theory]
    [InlineData(OlderReport, 75, "A#2", "Replication.Peers[]")]
    [InlineData(NoPeer, 7, "A", "Report.Alerts")]
    [InlineData(HoldsTheRow, 8, "A", "Report.Alerts")]
    [InlineData(RegisteredAgain, 9, "A", "Report.Alerts")]
    [InlineData(LearnedToBeOlder, 17, "A#2", "Report.Alerts")]
    [InlineData(BesideTheReport, 13, "A", "Report.Alerts")]
    [InlineData(BesideASeededPeer, 13, "A", "Report.Alerts")]
    [InlineData(LaterWord, 18, "A#2", "Report.Alerts")]
    [InlineData(LoweredMark, 17, "A#2", "Replication.HighWaterMark[siteB/#22]", "Replication.Peers[]")]
    public async Task The_allowances_cover_all_there_is_to_excuse(string name, int step, string instance, params string[] members)
    {
        var with = await Run(name, FixedSeedRuns.ExcusesOf(name), null);
        Assert.False(with.Failed, with.Summary());
        Assert.Null(with.CrossStopped);
        var finding = Assert.Single((await Run(name, KnownDisagreements.All, null)).Findings);
        Assert.Equal(step, finding.Step);
        Assert.StartsWith($"at {instance}:", finding.Detail, StringComparison.Ordinal);
        Assert.Equal(members, finding.Product.Select(Member));
        Assert.Equal(members, finding.Model.Select(Member));

        // A list with nothing in it is shown without the brackets of its members.
        static string Member(string line) => line.Split(" = ")[0] is var member && member.StartsWith("Report.Alerts", StringComparison.Ordinal) ? member.TrimEnd('[', ']') : member;
    }

    /// <summary>
    /// K-2 (decision 165 (1)): with its allowance each of the two histories of an enabling is clean to its end, and without it shows a refusal in the answer of its last step and nothing else. A product
    /// that refuses for another reason, names an entity or a number, gives another step or another incarnation is found there beside the allowance, and so is one that is out of its step.
    /// </summary>
    [Theory]
    [InlineData(StoppedAdopted, 14)]
    [InlineData(StoppedNotAdopted, 11)]
    public async Task Only_a_refusal_as_invalid_beside_the_step_is_excused_of_an_enabling(string name, int step)
    {
        var with = await Run(name, FixedSeedRuns.ExcusesOf(name), null);
        Assert.False(with.Failed, with.Summary());
        Assert.Null(with.CrossStopped);
        var finding = Assert.Single((await Run(name, KnownDisagreements.All, null)).Findings);
        Assert.Equal((step, "outcome differs at outcome.Refusal.Entity"), (finding.Step, finding.Signature));
        Assert.Equal(5, finding.Product.Count);
        Assert.Equal(["outcome.Refusal = null"], finding.Model);

        foreach (var altered in new Func<RestoreReport, RestoreReport>[]
        {
            r => r with { Refusal = new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.Maintenance } },
            r => r with { Refusal = r.Refusal! with { PrunedChanges = 1 } },
            r => r with { Step = RestoreStep.Replaying },
            r => r with { Incarnation = r.Incarnation is null ? new IncarnationId(Guid.Parse("00000000-0000-7000-8000-0000000000aa")) : null },
        })
        {
            var run = await Run(name, FixedSeedRuns.ExcusesOf(name), null, Implementation.Product, outcome: (action, result) => action is EnableReplication && result is RestoreReport r ? altered(r) : result);
            Assert.Equal(step, run.Findings[0].Step);
            Assert.StartsWith("outcome differs", run.Findings[0].Signature, StringComparison.Ordinal);
        }

        Assert.Equal(step, (await Run(name, [KnownDisagreements.EnablingRefusedWherePrunedHistoryStopped.AtTheOutcomeOf(step - 1)], null)).Findings[0].Step);
        Assert.Equal(step, (await Run(name, [KnownDisagreements.EnablingRefusedWherePrunedHistoryStopped.At(step, "A", 2)], null)).Findings[0].Step);
    }

    /// <summary>
    /// What is given of the alert of pruned history is given at its step and its instance: moved a step or an instance aside it excuses nothing; and each name says one direction alone.
    /// </summary>
    [Theory]
    [InlineData(HoldsTheRow, 8)]
    [InlineData(RegisteredAgain, 9)]
    [InlineData(LearnedToBeOlder, 17)]
    [InlineData(BesideTheReport, 13)]
    [InlineData(BesideASeededPeer, 13)]
    [InlineData(LaterWord, 18)]
    public async Task The_word_on_pruning_is_excused_at_its_step_and_its_instance(string name, int step)
    {
        var first = FixedSeedRuns.ExcusesOf(name).Except(KnownDisagreements.All).First();
        Assert.Equal(step, first.Only!.Value.Step);
        foreach (var moved in new Func<KnownDisagreement, KnownDisagreement>[]
        {
            e => e.At(e.Only!.Value.Step - 1, "A", e.Only!.Value.Site!.Instance), e => e.At(e.Only!.Value.Step, "A", 3 - e.Only!.Value.Site!.Instance),
            e => (name == LaterWord ? KnownDisagreements.WordOfAnInstanceLearnedToBeOlder : KnownDisagreements.FirstWordOfAnOlderInstanceKept) with { Only = e.Only },
        })
        {
            var run = await Run(name, [moved(first)], null);
            Assert.Equal((step, "Report differs at Report.Alerts"), (run.Findings[0].Step, run.Findings[0].Signature));
            Assert.Empty(run.Excused);
        }
    }

    /// <summary>
    /// X-3 (decision 166): the purge beside a second copy is excused as it stands, at its step, and the two worlds are not compared after it. It is found where it is not given, and where one more member
    /// differs beside it. Without the copy both sides purge, and nothing is excused.
    /// </summary>
    [Theory]
    [InlineData(CopyAtTheWriter, "B")]
    [InlineData(CopyAtTheReceiver, "A")]
    [InlineData(CopyThatIsTheLatest, "A")]
    public async Task The_purge_beside_a_second_copy_is_excused_only_as_it_stands(string name, string holder)
    {
        var parting = FixedSeedRuns.PartingOf(name)!;
        var with = await Run(name, KnownDisagreements.All, parting);
        Assert.False(with.Failed, with.Summary());
        Assert.Equal($"step 9 ({parting.Name})", with.CrossStopped);

        var purged = false;
        ReplicationState Altered(SiteRef site, ReplicationState state) => site != new SiteRef(holder, 1) || !purged ? state
            : state with { Cursors = new ValueMap<OriginStream, StreamCursor>(state.Cursors.ToDictionary(c => c.Key, c => c.Value with { Applied = new Sequence(c.Value.Applied.Value + 1) })) };
        foreach (var run in new[]
        {
            await Run(name, KnownDisagreements.All, null),
            await Run(name, KnownDisagreements.All, parting with { Step = 8 }),
            await Run(name, KnownDisagreements.All, parting, Implementation.Product, Altered, (_, result) =>
            {
                purged |= result is JobReport { PurgesIssued.Count: > 0 };
                return result;
            }),
        })
        {
            Assert.Equal(9, run.Findings[0].Step);
        }

        var alone = await Run(name, KnownDisagreements.All, parting, without: 6);
        Assert.False(alone.Failed, alone.Summary());
        Assert.Null(alone.CrossStopped);
        Assert.Empty(alone.Excused);
        Assert.All(alone.Facts[9], f => Assert.Contains("1 purged", f, StringComparison.Ordinal));
    }

    /// <summary>
    /// What the allowance of a start on another rule version can hide, and where it is seen all the same: from the start to the next completed pull a product that shows its peer as current though its last
    /// pull is out of the window, or a change of it waits, differs by the one field that is excused there. The run is clean, and the fixed history's own fact tells it.
    /// </summary>
    [Theory]
    [InlineData("x3-a-start-on-another-rule-version-and-a-pull-too-long-ago", 11, 12)]
    [InlineData("x3-a-start-on-another-rule-version-and-a-change-that-waits", 12, 13)]
    public async Task What_the_allowance_of_a_start_hides_the_fact_of_a_fixed_history_shows(string name, params int[] steps)
    {
        var started = false;
        var run = await Run(name, KnownDisagreements.All, null, Implementation.Product,
            (site, state) => started && site == new SiteRef("A", 1) ? Peers(state, p => p with { IsCurrent = true }) : state,
            (action, result) =>
            {
                started = action is SetBuild || (started && action is not Alexandria.Simulation.Pull);
                return result;
            });
        Assert.False(run.Failed, run.Summary());
        Assert.Null(run.CrossStopped);
        Assert.True(run.Excused.ContainsKey(KnownDisagreements.PullUnderAnotherRuleVersionCounted.Name));
        Assert.All(steps, step =>
        {
            Assert.StartsWith("product: current B", run.Facts[step][0], StringComparison.Ordinal);
            Assert.StartsWith("model: no peer current", run.Facts[step][1], StringComparison.Ordinal);
            Assert.StartsWith("no peer current", FixedSeedRuns.Expected[name].Facts.Single(f => f.Step == step).Wanted, StringComparison.Ordinal);
        });
    }

    /// <summary>C-162, C-163: only the one alert, of a peer, at a site that the other side shows with no alert at all: the model's alone under three names, the product's alone under the fourth.</summary>
    [Fact]
    public void Only_the_alert_of_pruned_history_that_the_model_alone_raises_is_excused()
    {
        foreach (var other in new[] { KnownDisagreements.PrunedHistoryOnceRegisteredAgain, KnownDisagreements.WordOfAnInstanceLearnedToBeOlder })
        {
            Assert.Equal((KnownDisagreements.PrunedHistoryWithoutThePeer.Pair, default(Place)), (other.Pair, other.Only));
        }

        var first = KnownDisagreements.FirstWordOfAnOlderInstanceKept.Pair!;
        foreach (var (kind, excused) in new[] { ("PrunedHistory", true), ("LostHistory", false) })
        {
            var alert = $"Report.Alerts[] = Alert{{Changes=[], Figure=null, IsActive=true, Kind={kind}, Origin=siteB, Position=null, Subjects=[]}}";
            Assert.Equal(excused, first(alert, "Report.Alerts = []"));
            Assert.False(first("Report.Alerts = []", alert));
            Assert.False(first(alert, alert));
        }

        const string Alert = "Report.Alerts[] = Alert{Changes=[], Figure=null, IsActive=true, Kind=PrunedHistory, Origin=siteB, Position=null, Subjects=[]}";
        var pair = KnownDisagreements.PrunedHistoryWithoutThePeer.Pair!;
        Assert.True(pair("Report.Alerts = []", Alert));
        Assert.False(pair(Alert, "Report.Alerts = []"));
        Assert.False(pair(Alert, Alert));
        foreach (var other in new[] { "Kind=LostHistory", "Kind=GoneBack" })
        {
            Assert.False(pair("Report.Alerts = []", Alert.Replace("Kind=PrunedHistory", other, StringComparison.Ordinal)));
        }

        Assert.False(pair("Report.Alerts = []", Alert.Replace("Origin=siteB", "Origin=null", StringComparison.Ordinal)));
        Assert.False(pair("Report.Alerts = []", Alert.Replace("IsActive=true", "IsActive=false", StringComparison.Ordinal)));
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

    /// <summary>
    /// What a history is given by its name it is given at one step and one instance: the acknowledgement stays on both sides there, and a model that shows none of it at A#2 is found at the first step at
    /// which the product shows one; and the same excuse given one step or one instance aside excuses nothing, nor does one that no history has bound.
    /// </summary>
    [Theory]
    [InlineData(OlderReport)]
    [InlineData(LoweredMark)]
    public async Task What_is_given_by_name_is_given_at_its_step_and_its_instance(string name)
    {
        var second = new SiteRef("A", 2);
        var lost = await Run(name, FixedSeedRuns.ExcusesOf(name), null, Implementation.Model,
            (site, state) => site == second ? Peers(state, p => p with { AcknowledgedWatermarks = ValueMap<OriginStream, Sequence>.Empty }) : state);
        Assert.Equal("Replication differs at Replication.Peers", lost.Findings[0].Signature);

        var bound = FixedSeedRuns.ExcusesOf(name).Except(KnownDisagreements.All).ToList();
        Assert.NotEmpty(bound);
        Assert.All(bound, e => Assert.Equal(second, e.Only!.Value.Site));
        foreach (var moved in new Func<KnownDisagreement, KnownDisagreement>[]
        {
            e => e.At(e.Only!.Value.Step - 1, "A", 2), e => e.At(e.Only!.Value.Step, "A", 1), e => KnownDisagreements.Named(e.Name)[0],
        })
        {
            var run = await Run(name, [.. KnownDisagreements.All, .. bound.Select(moved)], null);
            Assert.Equal(bound[0].Only!.Value.Step, run.Findings[0].Step);
            Assert.All(bound, e => Assert.DoesNotContain(e.Name, run.Excused.Keys));
        }
    }

    /// <summary>
    /// A success that the product shows and the model never had is excused, and an acknowledgement, each by its own allowance and neither by the other's; one that the model shows too, or that the
    /// product dropped, is not.
    /// </summary>
    [Fact]
    public void Only_a_report_that_the_model_dropped_is_excused()
    {
        var (pair, acknowledged) = (KnownDisagreements.ReportOfAnOlderInstanceKept.Pair!, KnownDisagreements.AcknowledgementOfAnOlderInstanceKept.Pair!);
        var noAcknowledgement = View.Replace("{siteA/#1=>7}, IsCurrent", "{}, IsCurrent", StringComparison.Ordinal);
        var noSuccess = View.Replace(Heads, NoHeads, StringComparison.Ordinal);
        var neither = noAcknowledgement.Replace(Heads, NoHeads, StringComparison.Ordinal);
        Assert.Equal(4, new[] { View, noAcknowledgement, noSuccess, neither }.Distinct().Count());
        foreach (var (product, model, success, acknowledgement) in new[]
        {
            (View, noSuccess, true, false), (View, noAcknowledgement, false, true), (View, neither, false, false), (View, View, false, false),
            (noAcknowledgement, neither, true, false), (noSuccess, neither, false, true),
            (noSuccess, View, false, false), (noAcknowledgement, View, false, false), (neither, View, false, false),
        })
        {
            Assert.Equal((success, acknowledgement), (pair(product, model), acknowledged(product, model)));
        }

        // Decision 162 (5): the rule versions last heard stay.
        var noRules = View.Replace(Rules, "null", StringComparison.Ordinal);
        Assert.False(pair(View, noRules) || acknowledged(View, noRules));

        // Where the acknowledgement goes the last pull counts no more, so the peer may be current in the product alone (the row of RegisteredAgainTests); not in the model, nor where the
        // acknowledgement is the same. A success dropped at a peer that either calls current would be another difference.
        static string Current(string view) => view.Replace("IsCurrent=false", "IsCurrent=true", StringComparison.Ordinal);
        Assert.True(acknowledged(Current(View), noAcknowledgement));
        Assert.False(acknowledged(Current(View), Current(noAcknowledgement)));
        Assert.False(acknowledged(View, Current(noAcknowledgement)));
        Assert.False(acknowledged(Current(View), View));
        Assert.False(pair(Current(View), View));
        Assert.False(pair(Current(View), Current(noSuccess)));
        Assert.False(pair(Current(View), noSuccess));
        foreach (var (from, to) in new[]
        {
            ("{siteA/#1=>7}, IsCurrent", "{siteA/#1=>6}, IsCurrent"), ("ReportedHeads={siteA/#1=>7}", "ReportedHeads={siteA/#1=>6}"), ("ReportedHeads={siteA/#1=>7}", "ReportedHeads={}"),
            ("LastSuccessAt=2026-01-01T00:00:00.0000000", "LastSuccessAt=null"), ("Current=RuleVersion{Value=1}", "Current=RuleVersion{Value=2}"),
            ("IsCurrent=false", "IsCurrent=true"), ("Peer=siteB", "Peer=siteA"), ("Status=Enabled", "Status=Disabled"),
        })
        {
            var other = View.Replace(from, to, StringComparison.Ordinal);
            Assert.NotEqual(View, other);
            Assert.False(pair(View, other) || acknowledged(View, other), other);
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

    private static PullStep Pull(int id, string puller, string responder) => new(id, puller, responder, "Everything", [], 0, 0L, null, false, null);

    /// <summary>A project at A, settled: each side has pulled from the other.</summary>
    private static readonly Step[] s_settled = [new CreateProjectStep(1, "A", "p1", "ops"), new SettleStep(2, 20)];

    /// <summary>
    /// The histories in which a peer is not current for another reason than the pull that counts no more. In each the product is made to show A's peer as current from a pull on.
    /// </summary>
    private static readonly Dictionary<string, (int From, Step[] Steps)> s_notCurrentForAnotherReason = new(StringComparer.Ordinal)
    {
        // X-3: "nothing from it is buffered". B's clock is an hour ahead, so its label waits at A for skew; the pull that brings it (6) has completed.
        ["a change that waits"] = (6,
        [
            .. s_settled,
            new SetBuildStep(3, "A", "Rules:2:1"),
            new ClockChangeStep(4, "B", "Elapse", 3600L, false, 0L),
            new CreateLabelStep(5, "B", "l5", "waits"),
            Pull(6, "A", "B"),
            new CreateLabelStep(7, "A", "l7", "after"),
            Pull(8, "A", "B"),
        ]),

        // I-10, X-3 (decision 100): an instance that has gone back treats no peer as current. A is put back behind what B has of it, and the pull (8) shows it: no pull has completed since.
        ["an instance that has gone back"] = (8,
        [
            .. s_settled,
            new TakeBackupStep(3, "A", "b3"),
            new CreateLabelStep(4, "A", "l4", "lost"),
            Pull(5, "B", "A"),
            new SetBuildStep(6, "A", "Rules:2:1"),
            new PutBackStep(7, "b3"),
            Pull(8, "A", "B"),
            new CreateLabelStep(9, "B", "l9", "after"),
        ]),
    };

    public static TheoryData<string, bool> NotCurrentForAnotherReason => new(s_notCurrentForAnotherReason.Keys.SelectMany(k => new[] { (k, true), (k, false) }));

    /// <summary>
    /// The allowance ends with the next completed pull, and is not given where another rule decides: a product that shows its peer as current where a change waits or where it has gone back is found at
    /// the step that shows it, as it is without the change of build. The same history without the plant is clean.
    /// </summary>
    [Theory]
    [MemberData(nameof(NotCurrentForAnotherReason))]
    public async Task A_peer_that_is_not_current_for_another_reason_is_found(string name, bool changesBuild)
    {
        var (from, steps) = s_notCurrentForAnotherReason[name];
        var history = new History(1UL, true, [.. steps.Where(s => changesBuild || s is not SetBuildStep)]);
        async Task<RunReport> Run(bool planted)
        {
            var (pulls, at) = (0, steps.Where(s => s.Id <= from).Count(s => s is PullStep { Puller: "A" }));
            var run = await Oracle.Run(history, new OracleOptions
            {
                MaxFindings = 50,
                Comparisons = Comparisons.ProductAgainstModel,
                Plant = (implementation, inner) => !planted || implementation != Implementation.Product ? inner : new PlantedWorld(inner)
                {
                    Outcome = (action, result) =>
                    {
                        pulls += action is Alexandria.Simulation.Pull { Puller.Name: "A" } ? 1 : 0;
                        return result;
                    },
                    Replication = (site, state) => pulls >= at && site == new SiteRef("A", 1) ? Peers(state, p => p with { IsCurrent = true }) : state,
                },
            });
            output.WriteLine(run.Summary());
            return run;
        }

        var clean = await Run(planted: false);
        Assert.False(clean.Failed, clean.Summary());
        Assert.Null(clean.CrossStopped);
        Assert.Equal(changesBuild, clean.Excused.ContainsKey(KnownDisagreements.PullUnderAnotherRuleVersionCounted.Name));

        var found = (await Run(planted: true)).Findings[0];
        Assert.Equal(from, found.Step);
        Assert.Equal("Replication differs at Replication.Peers", found.Signature);
        Assert.Contains("IsCurrent=true", Assert.Single(found.Product), StringComparison.Ordinal);
        Assert.Contains("IsCurrent=false", Assert.Single(found.Model), StringComparison.Ordinal);
    }

    /// <summary>X-3: an instance that is open isolated treats no peer as current, and neither does one in maintenance, whatever rule version it starts on there: a product that does is found at that start.</summary>
    [Theory]
    [InlineData(SiteMode.OpenIsolated)]
    [InlineData(SiteMode.Maintenance)]
    public async Task A_peer_shown_as_current_where_no_peer_is_is_found(SiteMode mode)
    {
        var (second, started, seen) = (new SiteRef("A", 2), false, new List<SiteMode>());
        var run = await Oracle.Run(new History(1UL, true,
        [
            .. s_settled,
            new TakeBackupStep(3, "A", "b3"),
            new RestoreBackupStep(4, "b3", mode == SiteMode.Maintenance, mode == SiteMode.Maintenance, true, false, null),
            new SetBuildStep(5, "A#2", "Rules:2:1"),
        ]), new OracleOptions
        {
            MaxFindings = 50,
            Comparisons = Comparisons.ProductAgainstModel,
            Plant = (implementation, inner) => implementation != Implementation.Product ? inner : new PlantedWorld(inner)
            {
                Outcome = (action, result) =>
                {
                    started |= action is SetBuild;
                    return result;
                },
                Replication = (site, state) =>
                {
                    if (!started || site != second)
                    {
                        return state;
                    }

                    seen.Add(state.Mode);
                    return Peers(state, p => p with { IsCurrent = true });
                },
            },
        });
        output.WriteLine(run.Summary());
        Assert.All(seen, m => Assert.Equal(mode, m));
        Assert.Equal((5, "Replication differs at Replication.Peers"), (run.Findings[0].Step, run.Findings[0].Signature));
        Assert.Empty(run.Excused);
    }

    /// <summary>
    /// X-3: a pull counts only if the peer's current incarnation answered it. A knows B#2 as B's current instance (5) and starts on rule version 2 (6); the pull that B#1 answers then (7) completes and
    /// is no pull from the peer, so the last one is still that of B#2, and counts no more in the model. The next pull from B#2 (9) ends it.
    /// </summary>
    [Fact]
    public async Task A_pull_that_an_older_instance_answers_ends_nothing()
    {
        var run = await Oracle.Run(new History(1UL, true,
        [
            .. s_settled,
            new TakeBackupStep(3, "B", "b3"),
            new RestoreBackupStep(4, "b3", true, false, false, false, null),
            Pull(5, "A", "B#2"),
            new LinkStep(10, "A", "B#1", true),
            new SetBuildStep(6, "A", "Rules:2:1"),
            Pull(7, "A", "B#1"),
            new CreateLabelStep(8, "A", "l8", "after"),
            Pull(9, "A", "B#2"),
        ]), new OracleOptions { MaxFindings = 50, Comparisons = Comparisons.ProductAgainstModel, Watch = new Dictionary<int, Func<WorldRun, StepResult, Task<string>>> { [7] = Facts.Outcome("A") } });
        output.WriteLine(run.Summary());
        foreach (var fact in run.Facts.SelectMany(f => f.Value))
        {
            output.WriteLine(fact);
        }

        Assert.False(run.Failed, run.Summary());
        Assert.Null(run.CrossStopped);
        Assert.Equal(3, run.Excused[KnownDisagreements.PullUnderAnotherRuleVersionCounted.Name]);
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
