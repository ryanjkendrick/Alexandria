using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// How narrow each allowance of <see cref="ModelAhead"/> is, by faults planted in what a world reports: beside a difference that is
/// expected until the product follows, one of another kind, at another instance or without the event that ends the alert is still reported. It goes when that list goes.
/// </summary>
public sealed class ModelAheadTests(ITestOutputHelper output)
{
    private const string Alerts = "Report differs at Report.Alerts";

    private static readonly Alert s_deregistered = new(AlertKind.DeregisteredByPeer, true);

    private static History Of(string name) => FixedSeedRuns.Histories.First(h => h.Name == name).History;

    private static History Enabling => Of("d142-the-alert-ended-by-an-enabling-refused-at-pruned-history");

    private static History Completion => Of("d142-the-alert-ended-by-an-answered-completion");

    private static History Load => Of("d143-the-alert-ended-by-a-load-that-adopts-nothing");

    private static History Stop => Of("d143-the-alert-ended-by-the-stop-as-gone-back");

    /// <summary>The alert of a refusal as not registered, kept at an isolated restore whose load's call A, which has registered B since, answers.</summary>
    private static History Call { get; } = new(142UL, true,
    [
        new RegisterPeerStep(1, "B", "A", "None"),
        new PullStep(2, "B", "A", "Everything", [], 0, 0L, null, false, null),
        new TakeBackupStep(3, "B", "b3"),
        new RegisterPeerStep(4, "A", "B", "None"),
        new RestoreBackupStep(5, "b3", false, false, true, false, null),
        new CreateLabelStep(6, "A", "l6", "six"),
    ])
    {
        Unregistered = true,
    };

    /// <summary>An isolated restore enabled while no link is up.</summary>
    private static History OutOfReach { get; } = new(143UL, true,
    [
        new TakeBackupStep(1, "B", "b1"),
        new RestoreBackupStep(2, "b1", false, false, true, false, null),
        new LinkStep(3, "A", "B", false),
        new EnableReplicationStep(4, "B", false),
    ]);

    private async Task<RunReport> Run(History history, Func<ISimulation, PlantedWorld>? product = null, Func<ISimulation, PlantedWorld>? model = null)
    {
        var report = await Oracle.Run(history, new OracleOptions
        {
            Comparisons = Comparisons.ProductAgainstModel,
            MaxFindings = 50,
            Plant = (implementation, inner) => (implementation == Implementation.Product ? product : model)?.Invoke(inner) ?? inner,
        });
        output.WriteLine(report.Summary());
        return report;
    }

    private static void AssertReported(RunReport report, string signature, int step) =>
        Assert.Contains(report.Findings, f => f.Comparison == "product-model" && f.Step == step && f.Signature.StartsWith(signature, StringComparison.Ordinal));

    private static Func<ISimulation, PlantedWorld> Reports(Func<SiteRef, SiteReport, SiteReport> report) => inner => new PlantedWorld(inner) { Report = report };

    private static Func<SiteRef, SiteReport, SiteReport> Each(string site, Func<Alert, Alert?> change) =>
        (at, report) => at.ToString() == site ? report with { Alerts = new(report.Alerts.Select(change).OfType<Alert>()) } : report;

    private static Func<SiteRef, SiteReport, SiteReport> Also(string site, Alert alert) =>
        (at, report) => at.ToString() != site || report.Alerts.Contains(alert) ? report : report with { Alerts = new([.. report.Alerts, alert]) };

    public static TheoryData<string> Clauses => [.. ModelAhead.All.Select(c => c.Key)];

    private static (History History, string Site, int Step) Meeting(string clause) =>
        clause == ModelAhead.DeregisteredPastEnabling.Key ? (Enabling, "B#2", 9)
        : clause == ModelAhead.DeregisteredPastCompletion.Key ? (Completion, "B#2", 11)
        : clause == ModelAhead.DeregisteredPastLoad.Key ? (Load, "B#2", 16)
        : clause == ModelAhead.RefusalPastTheStop.Key ? (Stop, "B", 9)
        : clause == ModelAhead.NotRegisteredPastCall.Key ? (Call, "B#2", 5)
        : (OutOfReach, "B#2", 4);

    [Theory]
    [MemberData(nameof(Clauses))]
    public async Task Each_clause_is_met_by_its_history_and_counted(string clause)
    {
        var report = await Run(Meeting(clause).History);
        Assert.False(report.Failed, report.Summary());
        Assert.True(report.Coverage[clause] > 0, "the clause was not met");
    }

    public static TheoryData<string, string> Wider
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var clause in ModelAhead.All.Where(c => c != ModelAhead.EnablingsCallNotSaid))
            {
                foreach (var planted in new[] { "a figure", "not active", "another origin", "another alert beside it" })
                {
                    data.Add(clause.Key, planted);
                }
            }

            return data;
        }
    }

    /// <summary>At the step at which the alert is allowed for, the same alert with a field that the contract does not give it, or another one beside it.</summary>
    [Theory]
    [MemberData(nameof(Wider))]
    public async Task Only_the_alert_of_the_refusal_as_the_contract_has_it_is_allowed_for(string clause, string planted)
    {
        var (history, site, step) = Meeting(clause);
        var refusals = new[] { AlertKind.DeregisteredByPeer, AlertKind.PeerNotRegistered };
        var ends = history.Steps.First(s => s.Id == step);
        var earlier = history.Steps.TakeWhile(s => s.Id < step).Count(s => s.GetType() == ends.GetType());
        var seen = 0;
        var report = await Run(history with { Steps = [.. history.Steps.TakeWhile(s => s.Id <= step)] }, inner => new PlantedWorld(inner)
        {
            // From the event on, so that no earlier step differs.
            Outcome = (action, result) =>
            {
                seen += (ends, action) is (EnableReplicationStep, EnableReplication) or (CompleteRestoreStep, CompleteRestore) or (RestoreBackupStep, RestoreBackup) or (PullStep, Pull) ? 1 : 0;
                return result;
            },
            Report = (at, shown) => seen <= earlier ? shown : planted == "another alert beside it"
                ? Also(site, new Alert(AlertKind.ClockJumped, true))(at, shown)
                : Each(site, a => !refusals.Contains(a.Kind) ? a : planted switch
                {
                    "a figure" => a with { Figure = TimeSpan.Zero },
                    "not active" => a with { IsActive = false },
                    _ => a with { Origin = a.Origin is null ? new SiteId(Guid.Parse("00000000-0000-0000-0000-0000000000ff")) : null },
                })(at, shown),
        });
        AssertReported(report, Alerts, step);
    }

    /// <summary>At an instance that made no call, and at one that did, before its peer answered.</summary>
    [Theory]
    [InlineData("A", 1)]
    [InlineData("B#2", 9)]
    public async Task An_alert_at_an_instance_whose_call_was_not_answered_is_reported(string site, int step) =>
        AssertReported(await Run(Completion, Reports(Also(site, s_deregistered)), Reports(Each(site, a => a.Kind == AlertKind.DeregisteredByPeer ? null : a))), Alerts, step);

    /// <summary>The alert the model still has is never allowed to be missing.</summary>
    [Fact]
    public async Task An_alert_that_the_product_lacks_is_reported() =>
        AssertReported(await Run(Completion, Reports(Each("B", a => a.Kind == AlertKind.DeregisteredByPeer ? null : a))), Alerts, 5);

    /// <summary>After the completion, B and A exchange at the convergence point: the product records that answer, so the alert is held to the rules again.</summary>
    [Fact]
    public async Task An_alert_kept_past_a_later_exchange_is_reported()
    {
        var completed = false;
        AssertReported(await Run(Completion, inner => new PlantedWorld(inner)
        {
            Outcome = (action, result) =>
            {
                completed |= action is CompleteRestore;
                return result;
            },
            Report = (at, shown) => completed ? Also("B#2", s_deregistered)(at, shown) : shown,
        }), Alerts, 12);
    }

    /// <summary>
    /// Decision 102 (2): where the answer to a pull of its own stops an instance as gone back, the product ends the alert of a refusal as deregistered. What the seeded fault
    /// K13-K4-the-refusal-alert-kept-past-the-gone-back-answer does is not taken for the clause on the stop.
    /// </summary>
    [Fact]
    public async Task The_alert_as_deregistered_kept_past_a_pull_that_shows_the_puller_gone_back_is_reported()
    {
        var pulls = 0;
        AssertReported(await Run(Of("k4-refusal-alert-ended-by-the-gone-back-answer"), inner => new PlantedWorld(inner)
        {
            Outcome = (action, result) =>
            {
                pulls += action is Pull ? 1 : 0;
                return result;
            },
            Report = (at, shown) => pulls > 1 ? Also("A", s_deregistered)(at, shown) : shown,
        }), Alerts, 10);
    }

    /// <summary>The load that adopts records the answer in the product already.</summary>
    [Fact]
    public async Task An_alert_kept_past_a_load_that_adopts_is_reported() =>
        AssertReported(await Run(new History(144UL, true,
        [
            new ConfigurePeerStep(1, "A", "B", PeerAction.Deregister),
            new PullStep(2, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new TakeBackupStep(3, "B", "b3"),
            new RegisterPeerStep(4, "A", "B", "None"),
            new RestoreBackupStep(5, "b3", false, false, true, false, null),
        ]), Reports(Also("B#2", s_deregistered))), Alerts, 5);

    /// <summary>
    /// The same enabling as the harness would see it had it been refused at a fresh adoption, which records nothing (K-2); had A refused the call as deregistered, or as
    /// not registered: with none of them has the alert ended, whatever the model shows.
    /// </summary>
    [Theory]
    [InlineData("refused at a fresh adoption")]
    [InlineData("refused as deregistered")]
    [InlineData("refused as not registered")]
    public async Task An_enabling_that_ends_nothing_is_not_taken_for_one_that_does(string shown)
    {
        object? Refused(SimulationAction action, object? result) => shown == "refused at a fresh adoption" && action is EnableReplication && result is RestoreReport report
            ? report with { Step = RestoreStep.OpenIsolated, Refusal = new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.ClockUncorroborated } } : result;
        ReplicationState Peers(SiteRef site, ReplicationState state) => site.Name != "A" || shown == "refused at a fresh adoption" ? state : state with
        {
            Peers = shown == "refused as not registered" ? ValueList<PeerView>.Empty : new(state.Peers.Select(p => p with { Status = PeerStatus.Deregistered })),
        };
        PlantedWorld Plant(ISimulation inner) => new(inner) { Outcome = Refused, Replication = Peers };
        AssertReported(await Run(Enabling, Plant, Plant), Alerts, 9);
    }

    /// <summary>K-1: an answer of an instance that is not the peer's current one says nothing of whether the current one has registered the site.</summary>
    [Fact]
    public async Task A_call_that_an_older_instance_answers_ends_no_refusal_as_not_registered()
    {
        static PlantedWorld Plant(ISimulation inner) => new(inner)
        {
            Replication = (site, state) => site.Name != "B" ? state : state with
            {
                Incarnations = new([.. state.Incarnations, .. state.Incarnations.Where(i => i.Site != state.Site && i.IsCurrent).Select(i => i with
                {
                    Incarnation = new IncarnationId(Guid.Parse("00000000-0000-0000-0000-0000000000ff")),
                    AdoptionHlc = new Hlc(i.AdoptionHlc!.Value.PhysicalMilliseconds + 1, 0, i.Site, new IncarnationId(Guid.Parse("00000000-0000-0000-0000-0000000000ff"))),
                })]),
            },
        };
        AssertReported(await Run(Call, Plant, Plant), Alerts, 5);
    }

    [Theory]
    [InlineData(null, false, 1)]
    [InlineData(ExchangeResult.Unreachable, false, 0)]
    [InlineData(ExchangeResult.NotRegistered, true, 0)]
    public async Task Only_an_enabling_that_does_not_say_why_its_peer_gave_no_answer_is_allowed_for(ExchangeResult? said, bool reported, int counted)
    {
        var report = await Run(OutOfReach, inner => new PlantedWorld(inner)
        {
            Outcome = (action, result) => action is EnableReplication && result is RestoreReport r ? r with { PeerCall = said } : result,
        });
        Assert.Equal(reported, report.Failed);
        Assert.Equal(counted, report.Coverage[ModelAhead.EnablingsCallNotSaid.Key]);
    }

    /// <summary>What the enabling came to is compared: another step, a refusal, and an answer that the model alone would claim of a call that was made.</summary>
    [Theory]
    [InlineData("another step")]
    [InlineData("a refusal")]
    [InlineData("the model says completed")]
    [InlineData("said of a restore")]
    public async Task What_an_enabling_came_to_is_compared(string planted)
    {
        var report = await Run(OutOfReach,
            planted is "another step" or "a refusal" ? inner => new PlantedWorld(inner)
            {
                Outcome = (action, result) => action is not EnableReplication || result is not RestoreReport r ? result
                    : planted == "a refusal" ? r with { Refusal = new Refusal(RefusalKind.Invalid) } : r with { Step = RestoreStep.OpenDegraded },
            } : null,
            planted.StartsWith("another", StringComparison.Ordinal) || planted == "a refusal" ? null : inner => new PlantedWorld(inner)
            {
                Outcome = (action, result) => result is not RestoreReport r ? result
                    : planted == "said of a restore" ? action is RestoreBackup ? r with { PeerCall = ExchangeResult.Unreachable } : r
                    : action is EnableReplication ? r with { PeerCall = ExchangeResult.Completed } : r,
            });
        AssertReported(report, "outcome differs", planted == "said of a restore" ? 2 : 4);
    }
}
