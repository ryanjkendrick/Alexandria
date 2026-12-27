using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// That each allowance of <see cref="ModelAhead"/> is what lets its history run clean, and how narrow it is, by faults planted in what a world reports: without the
/// instance of the peer that the clause is of, or beside the difference it covers, another is still reported. It goes when that list goes.
/// </summary>
public sealed class ModelAheadTests(ITestOutputHelper output)
{
    private static readonly SiteRef s_restored = new("A", 2);

    private static History Of(string name) => FixedSeedRuns.Histories.First(h => h.Name == name).History;

    /// <summary>A is restored isolated from a backup that knows B's second instance; that one is out of reach, and the older B#1 answers the enabling.</summary>
    private static History Enabling { get; } = new(146UL, true,
    [
        new TakeBackupStep(1, "B", "b1"),
        new RestoreBackupStep(2, "b1", true, false, false, false, null),
        new SettleStep(3, 20),
        new TakeBackupStep(4, "A", "b4"),
        new RestoreBackupStep(5, "b4", false, false, true, false, null),
        new LinkStep(6, "A", "B", false),
        new EnableReplicationStep(7, "A", false),
        new LinkStep(8, "A", "B", true),
        new ConvergeStep(9),
    ]);

    /// <summary>A restore whose mark the peer's only instance gave: no clause is met.</summary>
    private static History OnePeer { get; } = new(147UL, true,
    [
        new TakeBackupStep(1, "A", "b1"),
        new CreateLabelStep(2, "A", "l2", "two"),
        new SettleStep(3, 20),
        new RestoreBackupStep(4, "b1", true, true, true, false, null),
        new CompleteRestoreStep(5, "A"),
        new PullStep(6, "A", "B", "Everything", [], 0, 0L, null, false, null),
    ]);

    private async Task<RunReport> Run(History history, Func<ISimulation, PlantedWorld>? product = null, Func<ISimulation, PlantedWorld>? model = null, bool allow = true)
    {
        var report = await Oracle.Run(history, new OracleOptions
        {
            MaxFindings = 50,
            AllowModelAhead = allow,
            Comparisons = Comparisons.All & ~Comparisons.Ledger,
            Plant = (implementation, inner) => (implementation == Implementation.Product ? product : model)?.Invoke(inner) ?? inner,
        });
        output.WriteLine(report.Summary());
        return report;
    }

    public static TheoryData<string> Clauses => [.. ModelAhead.All.Select(c => c.Key)];

    private static (History History, int Step) Meeting(string clause) =>
        clause == ModelAhead.MarkOfAnOlderInstance.Key ? (Of("c138-older-instance-answers-first"), 14)
        : clause == ModelAhead.CompletionOnThatMark.Key ? (Of("i10-older-instance-not-asked-first"), 15)
        : clause == ModelAhead.EnabledByAnOlderInstance.Key ? (Enabling, 7)
        : clause == ModelAhead.StoppedByAnOlderInstance.Key ? (Of("i7-older-instance-shows-the-peers-own-stream-pruned"), 13)
        : (Of("i11-first-restore-retired-at-its-first-pull"), 16);

    [Theory]
    [MemberData(nameof(Clauses))]
    public async Task Each_clause_is_met_by_its_history_and_differs_where_it_is_not_allowed_for(string clause)
    {
        var (history, step) = Meeting(clause);
        var allowed = await Run(history);
        Assert.False(allowed.Failed, allowed.Summary());
        Assert.True(allowed.Coverage[clause] > 0, "the clause was not met");
        if (allowed.Parted is { } parted)
        {
            Assert.Equal((step, clause), (parted.Step, parted.Clause.Key));
        }

        var strict = await Run(history, allow: false);
        Assert.Contains(strict.Findings, f => f.Comparison == "product-model" && f.Step <= step);
    }

    private static Func<ISimulation, PlantedWorld> Shows(Func<ReplicationState, ReplicationState> change) =>
        inner => new PlantedWorld(inner) { Replication = (site, state) => site == s_restored ? change(state) : state };

    private static Func<ISimulation, PlantedWorld> Answers(Func<SimulationAction, object?, object?> change) => inner => new PlantedWorld(inner) { Outcome = change };

    /// <summary>The planted differences that no clause covers: the history, the step it is reported at, and what each world is made to say.</summary>
    private static readonly Dictionary<string, (Func<History> History, int Step, Func<ISimulation, PlantedWorld>? Product, Func<ISimulation, PlantedWorld>? Model)> s_wider = new(StringComparer.Ordinal)
    {
        ["a mark pending in the model whose giver is the peer's only instance"] = (() => OnePeer, 4, null,
            Shows(s => s with { HighWaterMark = ValueMap<OriginStream, Sequence>.Empty })),
        ["another field beside a mark an older instance gave"] = (() => Of("c138-older-instance-answers-first"), 14,
            Shows(s => s.HighWaterMark.Count > 0 ? s with { ReadOnly = null } : s), null),
        ["a completion on a mark the peer's only instance gave"] = (() => OnePeer, 5, null,
            Answers((a, o) => a is CompleteRestore && o is RestoreReport r ? r with { Step = r.Step == RestoreStep.Open ? RestoreStep.Replaying : RestoreStep.Open } : o)),
        ["another word of a completion on a mark an older instance gave"] = (() => Of("i10-older-instance-not-asked-first"), 11, null,
            Answers((a, o) => a is CompleteRestore && o is RestoreReport { Step: RestoreStep.Replaying } r ? r with { PeerCall = ExchangeResult.NotRegistered } : o)),
        ["an enabling an older instance answers of which the model says that the peer was out of reach"] = (() => Enabling, 7, null,
            Answers((a, o) => a is EnableReplication && o is RestoreReport { PeerCall: ExchangeResult.OlderInstanceAlone } r ? r with { PeerCall = ExchangeResult.Unreachable } : o)),
        ["a stop at pruned history on the word of the peer's current instance"] = (() => Of("i11-first-restore-retired-at-its-first-pull"), 16, null,
            Shows(s => s.RestoreStep == RestoreStep.PrunedHistory ? s with { RestoreStep = RestoreStep.Replaying } : s)),
        ["a pull out of reach at a restore that is not stopped"] = (() => OnePeer, 6,
            Answers((a, o) => a is Pull && o is DeliveryReport r ? r with { Result = ExchangeResult.Unreachable } : o), null),
        ["a pull refused in the model at a restore stopped at pruned history"] = (() => Of("i11-first-restore-retired-at-its-first-pull"), 16, null,
            Answers((a, o) => o is DeliveryReport r && r.Puller == s_restored ? r with { Result = ExchangeResult.RefusedDeregistered } : o)),
    };

    public static TheoryData<string> Wider => [.. s_wider.Keys];

    [Theory]
    [MemberData(nameof(Wider))]
    public async Task A_difference_no_clause_covers_is_still_reported(string planted)
    {
        var (history, step, product, model) = s_wider[planted];
        var clean = await Run(history());
        Assert.False(clean.Failed, "Without the plant the history must run clean: " + clean.Summary());
        var report = await Run(history(), product, model);
        Assert.Contains(report.Findings, f => f.Comparison == "product-model" && f.Step == step);
        Assert.Null(report.Parted);
    }
}
