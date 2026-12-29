using Alexandria.Core;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// Decision 122, part A, step 1: what is excused while the model is ahead of the product is no wider than it says. Each test alters what one side shows of a history that runs clean.
/// The tests of an allowance go with it. Taken out by: decision 122, part A, step 2.
/// </summary>
public sealed class LogStartAllowanceTests(ITestOutputHelper output)
{
    private const string Seeded = "i10-no-identifier";

    private const string Parted = "s100403-written-before-going-back-seeded";

    private const string PastPruned = "c142-retired-instance-pruned-its-own-stream";

    private async Task<RunReport> Run(string name, IReadOnlyList<KnownDisagreement> excuses, Implementation side = Implementation.Model,
        Func<SiteRef, ReplicationState, ReplicationState>? replication = null, Func<SiteRef, SiteReport, SiteReport>? report = null, Func<History, History>? changed = null)
    {
        var history = FixedSeedRuns.Histories.Single(h => h.Name == name).History;
        var run = await Oracle.Run(changed is null ? history : changed(history), new OracleOptions
        {
            MaxFindings = 50,
            Excuses = excuses,
            Watch = FixedSeedRuns.WatchOf(name),
            Comparisons = Comparisons.All & ~Comparisons.Ledger,
            Plant = (implementation, inner) => implementation != side ? inner : new PlantedWorld(inner)
            {
                Replication = (site, state) => replication is null ? state : replication(site, state),
                Report = (site, shown) => report is null ? shown : report(site, shown),
            },
        });
        output.WriteLine(run.Summary());
        return run;
    }

    private static ReplicationState Starts(ReplicationState state, Func<KeyValuePair<OriginStream, LogStart>, LogStart> altered) =>
        state with { LogStarts = new ValueMap<OriginStream, LogStart>(state.LogStarts.ToDictionary(s => s.Key, altered)) };

    private static bool FactsHold(string name, RunReport run)
    {
        var expected = FixedSeedRuns.Expected[name];
        return expected.Facts.All(f => run.Facts.GetValueOrDefault(f.Step) is { } got && got.SequenceEqual(["product: " + f.Wanted, "model: " + expected.OfTheModel(f.Step, f.Wanted)]));
    }

    /// <summary>With the allowance the history runs clean; without it, it finds the log starts and nothing else.</summary>
    [Fact]
    public async Task The_allowance_excuses_the_log_starts_and_they_are_all_there_is_to_excuse()
    {
        var with = await Run(Seeded, KnownDisagreements.All);
        Assert.False(with.Failed, with.Summary());
        Assert.True(FactsHold(Seeded, with));
        var without = await Run(Seeded, []);
        Assert.NotEmpty(without.Findings);
        Assert.All(without.Findings, f => Assert.StartsWith("Replication differs at Replication.LogStarts", f.Signature, StringComparison.Ordinal));
    }

    /// <summary>A neighbouring field of the same observation, wrong on either side where the log start is excused, is found.</summary>
    [Theory]
    [InlineData(Implementation.Model, "Cursors")]
    [InlineData(Implementation.Product, "Cursors")]
    [InlineData(Implementation.Model, "Peers")]
    public async Task A_neighbouring_field_is_not_excused(Implementation side, string field)
    {
        var run = await Run(Seeded, KnownDisagreements.All, side, (site, state) => site != new SiteRef("B", 2) ? state : field == "Cursors"
            ? state with { Cursors = new ValueMap<OriginStream, StreamCursor>(state.Cursors.ToDictionary(c => c.Key, c => c.Value with { Applied = new Sequence(c.Value.Applied.Value + 1) })) }
            : state with { Peers = new ValueList<PeerView>(state.Peers.Select(p => p with { IsCurrent = !p.IsCurrent })) });
        Assert.Contains(run.Findings, f => f.Comparison == "product-model" && f.Signature.StartsWith("Replication differs at Replication." + field, StringComparison.Ordinal));
    }

    /// <summary>A log start on the product's side is compared: one that is wrong, and one shown where another is missing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_log_start_the_product_shows_is_not_excused(bool wrong)
    {
        // The product given log starts of its own at the seeded site: each a sequence too high, or the first alone.
        var history = FixedSeedRuns.Histories.Single(h => h.Name == Seeded).History;
        var run = await Oracle.Run(history, new OracleOptions
        {
            MaxFindings = 50,
            Comparisons = Comparisons.ProductAgainstModel,
            Plant = (implementation, inner) => implementation != Implementation.Product ? inner : new PlantedWorld(inner)
            {
                Replication = (site, state) =>
                {
                    if (site != new SiteRef("B", 2))
                    {
                        return state;
                    }

                    var streams = state.Cursors.Keys.Where(s => state.Cursors[s].Received.Value > 0).Order().ToList();
                    return state with
                    {
                        LogStarts = new ValueMap<OriginStream, LogStart>(streams.Take(wrong ? streams.Count : 1)
                            .ToDictionary(s => s, s => new LogStart(new Sequence(state.Cursors[s].Received.Value + (wrong ? 1 : 0)), null))),
                    };
                },
            },
        });
        output.WriteLine(run.Summary());
        var finding = run.Findings.First(f => f.Comparison == "product-model");
        Assert.StartsWith("Replication differs at Replication.LogStarts", finding.Signature, StringComparison.Ordinal);
        Assert.Contains(finding.Model, l => l.StartsWith("Replication.LogStarts[", StringComparison.Ordinal));
    }

    /// <summary>A log start wrong in the model alone is excused by the comparison, and fails the history's stated fact: its sequence one off, another change named, none named, or none shown.</summary>
    [Theory]
    [InlineData("sequence")]
    [InlineData("change")]
    [InlineData("unnamed")]
    [InlineData("missing")]
    public async Task A_log_start_wrong_in_the_model_alone_fails_the_stated_fact(string wrong)
    {
        var run = await Run(Seeded, KnownDisagreements.All, Implementation.Model, (site, state) => wrong == "missing"
            ? state with { LogStarts = ValueMap<OriginStream, LogStart>.Empty }
            : Starts(state, s => wrong switch
            {
                "sequence" => s.Value with { Sequence = new Sequence(s.Value.Sequence.Value - 1) },
                "change" => s.Value with { Change = new ChangeId(Guid.Parse("019b76da-0000-7000-8000-0000000000bb")) },
                _ => s.Value with { Change = null },
            }));
        Assert.False(run.Failed, run.Summary());
        Assert.False(FactsHold(Seeded, run));
    }

    /// <summary>The alert excused in one history: found where its excuse is not given, where it says anything else, and where another stands beside it.</summary>
    [Fact]
    public async Task The_alert_excused_in_one_history_is_excused_there_alone_and_as_it_stands()
    {
        var own = FixedSeedRuns.ExcusesOf(Parted);
        Assert.Equal(KnownDisagreements.All.Count + 1, own.Count);
        Assert.False((await Run(Parted, own)).Failed);
        foreach (var run in new[]
        {
            await Run(Parted, KnownDisagreements.All),
            await Run(Parted, own, report: (_, shown) => shown with { Alerts = new ValueList<Alert>(shown.Alerts.Select(a => a.Kind == AlertKind.StreamParted ? a with { Position = null } : a)) }),
            await Run(Parted, own, report: (_, shown) => shown.Alerts.Any(a => a.Kind == AlertKind.StreamParted)
                ? shown with { Alerts = new ValueList<Alert>([.. shown.Alerts, new Alert(AlertKind.SkewAccepted, true)]) } : shown),
        })
        {
            Assert.Contains(run.Findings, f => f.Signature.StartsWith("Report differs at Report.Alerts", StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// The history of <c>k4-acknowledge</c> with A's log pruned after its retention run, so that a refusal for the purges gives both numbers (C-165). B acknowledged A's changes up to the
    /// project at the settling; pruned beyond it are the deregistration, the first page's two, its deletion, the second page's two, and the expunge's two.
    /// </summary>
    private static History BothAsked()
    {
        var history = FixedSeedRuns.Histories.Single(h => h.Name == "k4-acknowledge").History;
        return history with
        {
            Steps = [.. history.Steps.SelectMany(s => s is RunJobStep { Job: SiteJob.Retention } ? new[] { s, new RunJobStep(20, "A", SiteJob.ChangeLogPruning) }
                : [s is RegisterPeerStep again ? again with { PrunedChanges = 8 } : s])],
        };
    }

    /// <summary>A run of the history with every registration again in the one world answered as <paramref name="altered"/> says; the first request without the number only where told to.</summary>
    private async Task<RunReport> RunBothAsked(History history, IReadOnlyList<KnownDisagreement> excuses, Implementation side, Func<Refusal, Refusal?> altered, bool firstToo = false)
    {
        var run = await Oracle.Run(history, new OracleOptions
        {
            MaxFindings = 50,
            Excuses = excuses,
            Comparisons = Comparisons.All & ~Comparisons.Ledger,
            Plant = (implementation, inner) => implementation != side ? inner : new PlantedWorld(inner)
            {
                Outcome = (action, result) => action is ConfigurePeer { Action: PeerAction.Register } register && (firstToo || register.AcknowledgedPrunedChanges is not null)
                    && result is WriteOutcome<PeerResult> { Refusal: { Kind: RefusalKind.Unacknowledged } refusal } refused ? refused with { Refusal = altered(refusal) } : result,
            },
        });
        output.WriteLine(run.Summary());
        return run;
    }

    /// <summary>C-165: with the allowance the history runs clean to its end; without it, it finds the number of pruned changes in the refusal and nothing else there.</summary>
    [Fact]
    public async Task The_allowance_excuses_the_pruned_number_of_a_refusal_and_it_is_all_there_is_to_excuse()
    {
        var with = await RunBothAsked(BothAsked(), KnownDisagreements.All, Implementation.Model, r => r);
        Assert.False(with.Failed, with.Summary());
        Assert.Null(with.CrossStopped);
        Assert.Contains(KnownDisagreements.PrunedChangesOfTheModelAlone.Name, with.Excused.Keys);
        var without = await RunBothAsked(BothAsked(), [KnownDisagreements.LogStartsOfTheModelAlone], Implementation.Model, r => r);
        var finding = Assert.Single(without.Findings);
        Assert.Equal(10, finding.Step);
        Assert.Equal(["outcome.Refusal.PrunedChanges = null"], finding.Product);
        Assert.Equal(["outcome.Refusal.PrunedChanges = 8"], finding.Model);
    }

    /// <summary>Beside the number excused: a refusal on one side alone, another kind of refusal, another number of purges, and a number of pruned changes that the product gives and that differs, are found.</summary>
    [Theory]
    [InlineData(Implementation.Product, "none", "outcome.IsCommitted")]
    [InlineData(Implementation.Model, "none", "outcome.IsCommitted")]
    [InlineData(Implementation.Product, "kind", "outcome.Refusal.Kind")]
    [InlineData(Implementation.Model, "kind", "outcome.Refusal.Kind")]
    [InlineData(Implementation.Product, "purges", "outcome.Refusal.PurgedEntities")]
    [InlineData(Implementation.Model, "purges", "outcome.Refusal.PurgedEntities")]
    [InlineData(Implementation.Product, "pruned", "outcome.Refusal.PrunedChanges")]
    public async Task What_stands_beside_the_pruned_number_of_a_refusal_is_not_excused(Implementation side, string wrong, string member)
    {
        var run = await RunBothAsked(BothAsked(), KnownDisagreements.All, side, refusal => wrong switch
        {
            "none" => null,
            "kind" => refusal with { Kind = RefusalKind.Invalid },
            "purges" => refusal with { PurgedEntities = refusal.PurgedEntities + 1 },
            _ => refusal with { PrunedChanges = 7 },
        });
        var finding = run.Findings.First(f => f.Comparison == "product-model");
        Assert.Equal(10, finding.Step);
        Assert.Contains(finding.Product, l => l.StartsWith(member + " = ", StringComparison.Ordinal));
        Assert.Contains(finding.Model, l => l.StartsWith(member + " = ", StringComparison.Ordinal));
    }

    /// <summary>
    /// A number wrong in the model alone is excused by the comparison and found by the harness's count: by the request made first without the number, and in the refusal of the step itself,
    /// also where the harness counts none and makes no first request (<c>k4-acknowledge</c> as it is).
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task A_pruned_number_wrong_in_the_model_alone_is_found_by_the_count(bool pruned, bool firstToo)
    {
        var history = pruned ? BothAsked() : FixedSeedRuns.Histories.Single(h => h.Name == "k4-acknowledge").History;
        var run = await RunBothAsked(history, KnownDisagreements.All, Implementation.Model, refusal => refusal with { PrunedChanges = 7 }, firstToo || !pruned);
        Assert.DoesNotContain(run.Findings, f => f.Comparison == "product-model");
        Assert.Contains(run.Findings, f => f.Step == 10 && f.Signature.StartsWith("Model a refusal of a registration again gives another number", StringComparison.Ordinal));
        Assert.Equal(firstToo, run.Findings.Any(f => f.Step == 10 && f.Signature.StartsWith("Model a registration again without the number of pruned changes is not refused", StringComparison.Ordinal)));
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
        var history = FixedSeedRuns.Histories.Single(h => h.Name == PastPruned).History;
        var run = await Oracle.Run(history, new OracleOptions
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
    /// K-4: the number of pruned changes a registration again gives is the harness's own. Where a history states another, both the harness says so, for each side, and the side that
    /// keeps the rule refuses it: a wrong count on either side is a difference in the same way.
    /// </summary>
    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    public async Task A_wrong_number_of_pruned_changes_is_found(long number)
    {
        var run = await Run(PastPruned, KnownDisagreements.All, changed: history => history with
        {
            Steps = [.. history.Steps.Select(s => s is RegisterPeerStep { PrunedChanges: 5 } again ? again with { PrunedChanges = number } : s)],
        });
        foreach (var side in new[] { "Product", "Model" })
        {
            Assert.Contains(run.Findings, f => f.Comparison == "invariant" && f.Signature.StartsWith(side + " a registration again states another number", StringComparison.Ordinal));
        }

        Assert.Contains(run.Findings, f => f.Comparison == "product-model" && f.Step == 15 && f.Signature.StartsWith("outcome differs at", StringComparison.Ordinal));
    }
}
