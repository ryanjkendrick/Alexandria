using System.Globalization;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// R2 of the review: an oracle that compares nothing must not pass. For each comparison the oracle makes, a short
/// history with a difference planted in what the model's world reports (<see cref="PlantedWorld"/>; nothing in the
/// product or the reference model is touched), which the named comparison must report by its kind and signature.
/// Without the plant the same history runs clean, so each test fails when its comparison is switched off.
/// </summary>
public sealed class PlantTests(ITestOutputHelper output)
{
    /// <summary>Two sites, a project and two pages at A, settled; a label at A arms the plants; a convergence point.</summary>
    private static History Plain(params Step[] before) => new(3UL, false,
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        new CreatePageStep(2, "A", "g2", "r2", "p1", null, "text 2"),
        new CreatePageStep(3, "A", "g3", "r3", "p1", null, "text 3"),
        new SettleStep(4, 20),
        .. before,
        new CreateLabelStep(20, "A", "l20", "planted"),
        new ConvergeStep(21),
    ]);

    /// <summary>Plants in the model's world only, armed once the model has created the label (or from the start).</summary>
    private sealed class Plant
    {
        public bool Armed { get; set; }

        public Func<SimulationAction, object?, object?>? Outcome { get; init; }

        public Func<SiteRef, ReplicatedState, ReplicatedState>? State { get; init; }

        public Func<SiteRef, ProjectionState, ProjectionState>? Recomputed { get; init; }

        public Func<SiteRef, DerivedDataState, DerivedDataState>? Derived { get; init; }

        public Func<SiteRef, ReplicationState, ReplicationState>? Replication { get; init; }

        public Func<SiteRef, ChangeLogState, ChangeLogState>? Log { get; init; }

        public Func<SiteRef, SiteReport, SiteReport>? Report { get; init; }

        public Func<SiteRef, ValueList<RowRemoval>, ValueList<RowRemoval>>? Removals { get; init; }

        public ISimulation Wrap(Implementation implementation, ISimulation inner) => implementation != Implementation.Model ? inner : new PlantedWorld(inner)
        {
            Outcome = (action, result) =>
            {
                Armed |= action is CreateLabel;
                return Armed && Outcome is not null ? Outcome(action, result) : result;
            },
            State = (site, value) => Armed && State is not null ? State(site, value) : value,
            Recomputed = (site, value) => Armed && Recomputed is not null ? Recomputed(site, value) : value,
            Derived = (site, value) => Armed && Derived is not null ? Derived(site, value) : value,
            Replication = (site, value) => Armed && Replication is not null ? Replication(site, value) : value,
            Log = (site, value) => Armed && Log is not null ? Log(site, value) : value,
            Report = (site, value) => Armed && Report is not null ? Report(site, value) : value,
            Removals = (site, value) => Armed && Removals is not null ? Removals(site, value) : value,
        };
    }

    private async Task<RunReport> Run(History history, Plant? plant, IReadOnlyList<KnownDisagreement>? excuses = null)
    {
        // P1A-0: the ledger reads every instance after each action, and a plant that counts the oracle's readings would count its
        // readings too; the ledger has planted tests of its own (LedgerTests), so these run every other comparison.
        var report = await Oracle.Run(history, new OracleOptions { MaxFindings = 50, Plant = plant is null ? null : plant.Wrap, Comparisons = Comparisons.All & ~Comparisons.Ledger, Excuses = excuses ?? KnownDisagreements.All });
        output.WriteLine(report.Summary());
        foreach (var finding in report.Findings)
        {
            output.WriteLine(finding.ToString());
        }

        return report;
    }

    private async Task AssertReported(History history, Plant plant, string comparison, string signature, IReadOnlyList<KnownDisagreement>? excuses = null)
    {
        var clean = await Run(history, null, excuses);
        Assert.False(clean.Failed, "Without the plant the history must run clean: " + clean.Summary());
        var planted = await Run(history, plant, excuses);
        Assert.Contains(planted.Findings, f => f.Comparison == comparison && f.Signature.StartsWith(signature, StringComparison.Ordinal));
    }

    /// <summary>A record cloned with one property set, for an outcome whose type argument the plant does not know.</summary>
    private static object With(object value, string property, object? to)
    {
        var copy = value.GetType().GetMethod("<Clone>$")!.Invoke(value, null)!;
        value.GetType().GetProperty(property)!.SetValue(copy, to);
        return copy;
    }

    /// <summary>A purge's envelope naming another entity, its root moved with it where it locked itself.</summary>
    private static ChangeEnvelope Naming(ChangeEnvelope e, EntityId entity) =>
        new(e.Id, e.Coordinates, e.Hlc, e.CreatedAt, e.EntityType, entity, e.PurgeScope, e.Operation, e.Payload, e.Dependencies, e.ActorId, e.BlobHashes, e.IsStub,
            e.RevisionGraph, e.RemovalVersion, e.PurgeRoot is { } root && root.Id == e.EntityId ? new EntityRef(root.Kind, entity) : e.PurgeRoot, e.PurgedRevision);

    /// <summary>An envelope under another identifier, everything else kept.</summary>
    private static ChangeEnvelope Identified(ChangeEnvelope e, ChangeId id) =>
        new(id, e.Coordinates, e.Hlc, e.CreatedAt, e.EntityType, e.EntityId, e.PurgeScope, e.Operation, e.Payload, e.Dependencies, e.ActorId, e.BlobHashes, e.IsStub,
            e.RevisionGraph, e.RemovalVersion, e.PurgeRoot, e.PurgedRevision);

    private static bool IsWrite(object? outcome) => outcome?.GetType() is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(WriteOutcome<>);

    private static readonly SiteId Elsewhere = new(Guid.Parse("00000000-0000-0000-0000-0000000000aa"));

    private static readonly IncarnationId ElsewhereIncarnation = new(Guid.Parse("019b76da-0000-7000-8000-0000000000aa"));

    [Fact]
    public Task An_outcome_planted_is_reported_by_the_comparison_of_outcomes() =>
        AssertReported(Plain(), new Plant { Outcome = (action, result) => action is CreateLabel && IsWrite(result) ? With(result!, "Hlc", null) : result },
            "product-model", "outcome differs at");

    [Fact]
    public Task A_state_planted_is_reported_by_the_comparison_of_state() =>
        AssertReported(Plain(), new Plant { State = (site, state) => state with { Registers = state.Registers with { Labels = ValueMap<EntityId, LabelView>.Empty } } },
            "product-model", "State differs at");

    [Fact]
    public Task A_report_planted_is_reported_by_the_comparison_of_reports() =>
        AssertReported(Plain(), new Plant { Report = (site, report) => report with { Alerts = new ValueList<Alert>([.. report.Alerts, new Alert(AlertKind.SkewAccepted, true)]) } },
            "product-model", "Report differs at");

    [Fact]
    public Task A_replication_state_planted_is_reported_by_the_comparison_of_replication() =>
        AssertReported(Plain(), new Plant { Replication = (site, state) => state with { Clocks = state.Clocks with { WallClock = state.Clocks.WallClock.AddSeconds(1) } } },
            "product-model", "Replication differs at");

    [Fact]
    public Task A_log_planted_is_reported_by_the_comparison_of_logs() =>
        AssertReported(Plain(), new Plant { Log = (site, log) => site.Name == "B" ? log with { Changes = new ValueList<StoredChange>([.. log.Changes.SkipLast(1)]) } : log },
            "product-model", "Log differs at");

    [Fact]
    public Task Derived_rows_planted_are_reported_by_the_comparison_of_derived_rows() =>
        AssertReported(Plain(), new Plant
        {
            Derived = (site, derived) => derived with
            {
                Generations = new ValueMap<EntityId, HeldGeneration>([.. derived.Generations,
                    KeyValuePair.Create(new EntityId(Guid.Parse("019b76da-0000-7000-8000-0000000000bb")),
                        new HeldGeneration(new EntityRef(EntityKind.Page, new EntityId(Guid.Parse("019b76da-0000-7000-8000-0000000000bc"))), true, false))]),
            },
        },
            "product-model", "Derived differs at");

    [Fact]
    public Task A_removal_planted_is_reported_by_the_comparison_of_removals() =>
        AssertReported(Plain(), new Plant { Removals = (site, removals) => new ValueList<RowRemoval>([.. removals, new RowRemoval("planted", RemovalKind.DerivedRows)]) },
            "product-model", "Removals differs at");

    [Fact]
    public Task A_recomputation_planted_is_reported_by_the_comparison_of_projections() =>
        AssertReported(Plain(), new Plant { Recomputed = (site, projections) => projections with { Projects = ValueMap<EntityId, ProjectProjection>.Empty } },
            "incremental", "Model projections differ from their recomputation");

    [Fact]
    public Task One_site_planted_apart_is_reported_by_the_comparison_of_sites() =>
        AssertReported(Plain(), new Plant { State = (site, state) => site.Name == "B" ? state with { Registers = state.Registers with { Labels = ValueMap<EntityId, LabelView>.Empty } } : state },
            "site-site", "Model sites differ after settling");

    /// <summary>
    /// Ruling V5 of the second review: while one open instance holds changes for skew on an acceptance the counter
    /// cannot stamp, only the pairs that include it are left out of the comparison of sites. A is backed up and restored
    /// isolated beside, so A#1, A#2 and B are open; in the model's world B's acceptance of the skew is reported refused
    /// for the counter and B shows a change held for skew at a wall clock that stands still, and A#2 shows no pages.
    /// A#1 is retired once A#2's adoption reaches it, so the plant also shows A#1 as not retired, to leave three open
    /// instances (two sites hold no pair without the one holding skew). The comparison of A#1 and A#2 reports the
    /// difference; before the ruling the whole comparison was left out.
    /// </summary>
    [Fact]
    public Task Two_sites_planted_apart_beside_one_holding_skew_are_reported_by_the_comparison_of_sites()
    {
        var pinned = new DateTimeOffset(2026, 1, 1, 1, 0, 0, TimeSpan.Zero);
        var history = new History(3UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePageStep(2, "A", "g2", "r2", "p1", null, "text 2"),
            new CreatePageStep(3, "A", "g3", "r3", "p1", null, "text 3"),
            new SettleStep(4, 20),
            new TakeBackupStep(5, "A", "b5"),
            new RestoreBackupStep(6, "b5", false, false, false, false, null),
            new CompleteRestoreStep(7, "A"),
            new CreateLabelStep(20, "B", "l20", "planted"),
            new AcceptSkewStep(21, "B", "A"),
            new ConvergeStep(22),
        ]);
        return AssertReported(history, new Plant
        {
            Outcome = (action, result) => action is AcceptSkew { Site.Name: "B" }
                ? new WriteOutcome<Done>(default, new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.LogicalCounterExhausted }, ValueList<ChangeRef>.Empty)
                : result,
            Replication = (site, state) => site == new SiteRef("A", 1) ? state with { ReadOnly = null } : site.Name != "B" ? state : state with
            {
                Clocks = state.Clocks with { WallClock = pinned },
                Buffer = new ValueList<BufferEntry>([.. state.Buffer, new BufferEntry(
                    new ChangeRef(new ChangeId(Guid.Parse("019b76da-0000-7000-8000-0000000000cd")), new Coordinates(Elsewhere, ElsewhereIncarnation, new Sequence(1)), new Hlc(1000, 0, Elsewhere, ElsewhereIncarnation)),
                    new ChangeType(EntityKind.Page, OperationKind.Update), BufferReason.ClockSkew, pinned, default)]),
            },
            State = (site, state) => site == new SiteRef("A", 2) ? state with { Registers = state.Registers with { Pages = ValueMap<EntityId, PageView>.Empty } } : state,
        },
            "site-site", "Model sites differ after settling");
    }

    /// <summary>
    /// Ruling F7 (round eighteen): the convergence point replays a newest instance from an older open instance of its
    /// peer, and the comparison of sites must still report two open instances of one site that differ once everything
    /// has been exchanged. The history is seed 1013's, reduced (the fixed history replays-waiting-older-peer-open): at
    /// rest A#2 and B#3 are open and B and B#2 are retired. In the model's world B is shown not retired and without its
    /// pages, so that two open instances of B differ after the convergence point; the label at A (refused, A#2 is in
    /// maintenance) arms the plant.
    /// </summary>
    [Fact]
    public async Task Two_open_instances_of_one_site_planted_apart_after_an_older_peer_replay_are_reported_by_the_comparison_of_sites()
    {
        var history = new History(1013UL, true,
        [
            new TakeBackupStep(4, "A", "b4"),
            new CreateProjectStep(5, "A", "p5", "ops-2"),
            new SettleStep(6, 20),
            new CreatePageStep(7, "B", "g7", "r7", "p5", null, "late 7"),
            new RestoreBackupStep(9, "b4", true, true, true, false, null),
            new TakeBackupStep(12, "B", "b12"),
            new RestoreBackupStep(14, "b12", true, false, false, true, null),
            new TakeBackupStep(53, "B", "b53"),
            new RestoreBackupStep(54, "b53", true, false, true, false, null),
            new StartInstanceStep(62, "B#2"),
            new AddRevisionStep(66, "B#2", "r66", "g7", "r7", [], false, "edit 66"),
            new CreateLabelStep(67, "A", "l67", "planted"),
            new ConvergeStep(69),
        ]);
        var plant = new Plant
        {
            Replication = (site, state) => site == new SiteRef("B", 1) ? state with { ReadOnly = null } : state,
            State = (site, state) => site == new SiteRef("B", 1) ? state with { Registers = state.Registers with { Pages = ValueMap<EntityId, PageView>.Empty } } : state,
        };

        var clean = await Run(history, null);
        Assert.False(clean.Failed, "Without the plant the history must run clean: " + clean.Summary());
        Assert.True(clean.Coverage["Convergence F7: a newest instance replayed from an older instance of its peer"] > 0, "the convergence point no longer replays from an older instance");
        var planted = await Run(history, plant);
        Assert.Contains(planted.Findings, f => f.Comparison == "site-site" && f.Signature.StartsWith("Model sites differ after settling", StringComparison.Ordinal)
            && f.Detail.Contains("B only:", StringComparison.Ordinal));
    }

    /// <summary>
    /// Round eighteen (decision 73, excuse E11 narrowed): an instance that has adopted no incarnation shows none as its
    /// current one, and that alone of its replication state is compared beside its restore step. The fixed history
    /// <c>m46-pruned</c> leaves A#2 stopped by the pruned-history check; in the model's world it is planted as showing an
    /// incarnation. Without the comparison E11 leaves the plant out and the history runs clean.
    /// </summary>
    [Fact]
    public Task An_incarnation_planted_at_an_instance_that_adopted_none_is_reported_by_the_comparison_of_replication() =>
        AssertReported(FixedSeedRuns.Histories.Single(h => h.Name == "m46-pruned").History, new Plant
        {
            Armed = true,
            Replication = (site, state) => state.RestoreStep == RestoreStep.PrunedHistory ? state with { CurrentIncarnation = ElsewhereIncarnation } : state,
        },
            "product-model", "Replication differs at");

    [Fact]
    public Task A_change_planted_in_the_buffer_at_rest_is_reported_by_the_invariant() =>
        AssertReported(Plain(), new Plant
        {
            Replication = (site, state) => site.Name != "A" ? state : state with
            {
                Buffer = new ValueList<BufferEntry>([.. state.Buffer, new BufferEntry(
                    new ChangeRef(new ChangeId(Guid.Parse("019b76da-0000-7000-8000-0000000000cc")), new Coordinates(Elsewhere, ElsewhereIncarnation, new Sequence(1)), new Hlc(1000, 0, Elsewhere, ElsewhereIncarnation)),
                    new ChangeType(EntityKind.Page, OperationKind.Update), BufferReason.UnknownOperation, state.Clocks.WallClock, default)]),
            },
        },
            "invariant", "Model buffered at rest for UnknownOperation");

    /// <summary>P1A-0 (I-10): an instance shown gone back where nothing was put back.</summary>
    [Fact]
    public Task An_instance_planted_as_gone_back_with_no_put_back_is_reported_by_the_invariant() =>
        AssertReported(Plain(), new Plant { Replication = (site, state) => site.Name == "A" ? state with { Mode = SiteMode.GoneBack } : state },
            "invariant", "Model I-10 an instance gone back with no put back in its past");

    /// <summary>P1A-0 (I-10): A shown holding, at the coordinates of the label it wrote, which B holds too, a change of another identifier.</summary>
    [Fact]
    public Task Another_change_planted_in_a_peer_at_the_coordinates_of_an_own_change_is_reported_by_the_invariant() =>
        AssertReported(Plain(), new Plant
        {
            Log = (site, log) => site.Name != "A" ? log : log with
            {
                Changes = new ValueList<StoredChange>([.. log.Changes.Select(c => c.Envelope.EntityType != EntityKind.Label ? c
                    : c with { Envelope = Identified(c.Envelope, new ChangeId(Guid.Parse("019b76da-0000-7000-8000-0000000000dd"))) })]),
            },
        },
            "invariant", "Model I-10 an open instance holds in its own stream another change than its peer");

    [Fact]
    public Task A_restore_planted_as_left_replaying_is_reported_by_the_invariant() =>
        AssertReported(Plain(), new Plant { Replication = (site, state) => site.Name == "A" ? state with { Mode = SiteMode.Maintenance, RestoreStep = RestoreStep.Replaying } : state },
            "invariant", "Model a restore left replaying");

    /// <summary>
    /// Round eighteen, part nine: seed 1085 reduced. B is restored isolated and stopped before its replay, then stopped; A
    /// is restored rejoining, which the executor's check of finding 63 lets through while B#2 is stopped; the convergence
    /// point starts B#2, and A#2 and B#2 wait on each other (finding 63).
    /// </summary>
    private static History F63PastTheExecutor() => new(1085UL, true,
    [
        new TakeBackupStep(8, "B", "b8"),
        new RestoreBackupStep(12, "b8", false, true, true, false, null),
        new StopInstanceStep(36, "B"),
        new TakeBackupStep(38, "A", "b38"),
        new RestoreBackupStep(43, "b38", true, true, true, false, null),
        new ConvergeStep(52),
    ]);

    /// <summary>
    /// Round eighteen, part nine (seed 1085): a restore left replaying beside its peer's isolated restore, whose enable at
    /// the convergence point was not answered, is excused by the invariant and counted under a key of its own, in both
    /// worlds.
    /// </summary>
    [Fact]
    public async Task A_restore_left_replaying_beside_its_peers_unanswered_isolated_restore_is_excused()
    {
        var report = await Run(F63PastTheExecutor(), null);
        Assert.False(report.Failed, "Finding 63's shape must be excused: " + report.Summary());
        Assert.Null(report.CrossStopped);
        Assert.True(report.Coverage[Oracle.F63AtRest] > 0, "the excuse was not counted");
    }

    /// <summary>
    /// Round eighteen, part nine: the same history with the model's B#2 shown open, not opened isolated: A#2 left replaying
    /// beside an open peer is still reported.
    /// </summary>
    [Fact]
    public Task A_restore_left_replaying_beside_an_open_peer_is_still_reported_by_the_invariant() =>
        AssertReported(F63PastTheExecutor(), new Plant
        {
            Armed = true,
            Replication = (site, state) => site == new SiteRef("B", 2) && state.Mode == SiteMode.OpenIsolated ? state with { Mode = SiteMode.Open } : state,
        },
            "invariant", "Model a restore left replaying");

    /// <summary>
    /// Round eighteen, part ten (ruling F-1): seed 1300 reduced, to its convergence point. B#4, restored from a backup the
    /// pruned-history check stops, adopts no incarnation and holds changes for skew; the convergence point's acceptance of
    /// the skew there is refused as not adopted in both worlds (I-9).
    /// </summary>
    private static History SkewHeldAtAnInstanceThatAdoptedNone() => new(1300UL, false,
    [
        new ClockChangeStep(1, null, "Elapse", 1L, false, 0L),
        new CreateProjectStep(2, "A", "p2", "ops"),
        new SettleStep(3, 20),
        new CreatePageStep(4, "B", "g4", "r4", "p2", null, "text 4"),
        new ClockChangeStep(5, "A", "Elapse", 3600L, false, 0L),
        new ClockChangeStep(6, null, "Elapse", 7862400L, false, 0L),
        new SettleStep(7, 20),
        new RunJobStep(8, "A", SiteJob.Retention),
        new SetActiveConfigurationStep(21, "A", "k20"),
        new CreateEmbeddingSpaceStep(22, "A", "s22", ModelBackend.Builtin, "model-0", 8),
        new CreateModelProfileStep(23, "A", "f23", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s22"),
        new SetMemberStep(24, "A", "m24", "ProjectModelPolicyEntry", "p2", "f23", null, true, null),
        new SetEmbeddingRoleStep(25, "A", "s22", "f23", EmbeddingSpaceRole.Active),
        new SettleStep(26, 20),
        new SetEmbeddingRoleStep(27, "B", "s22", "f23", EmbeddingSpaceRole.Active),
        new PullStep(28, "A", "B", "Everything", [], 0, 0L, 2, false, 1),
        new ExpungeStep(29, "A", ["r4"]),
        new TakeBackupStep(30, "B", "b30"),
        new CreatePageStep(31, "B", "g31", "r31", "p2", null, "before 31"),
        new RestoreBackupStep(32, "b30", true, true, false, true, null),
        new PublishEmbeddingsStep(41, "A", "r38", "g38", "n40", "s22", false, 0),
        new PullStep(42, "B", "A", "InOrder", ["c41.0", "c40.0"], 0, 0L, null, false, null),
        new SettleStep(43, 20),
        new TakeBackupStep(87, "B", "b87"),
        new ClockChangeStep(88, null, "Elapse", 60L, false, 0L),
        new CreatePageStep(89, "B", "g89", "r89", "p2", null, "after the backup 89"),
        new SettleStep(90, 20),
        new ExportSeedStep(91, "A", "e91"),
        new SeedSiteStep(92, "e91", "B", false, null),
        new PullStep(93, "B", "A", "Everything", [], 0, 0L, null, false, null),
        new CompleteRestoreStep(94, "B"),
        new ClockChangeStep(95, null, "Elapse", 7862400L, false, 0L),
        new SettleStep(96, 20),
        new RunJobStep(97, "A", SiteJob.Retention),
        new RunJobStep(98, "B", SiteJob.Retention),
        new RunJobStep(99, "A", SiteJob.ChangeLogPruning),
        new SettleStep(116, 20),
        new LinkStep(117, "A", "B", false),
        new ExpungeStep(118, "A", ["g112"]),
        new AddMessageStep(119, "B", "x119", "c115", MessageRole.Assistant, "cites 119", [], ["r112|g112|n114|0"], null, null),
        new LinkStep(120, "A", "B", true),
        new SettleStep(121, 20),
        new SetProfileAccessStep(122, "B", "f23", true),
        new RestoreBackupStep(123, "b30", true, true, true, true, null),
        new CreatePageStep(150, "B", "g150", "r150", "p148", null, "shape 150"),
        new CreatePageStep(151, "B", "g151", "r151", "p148", null, "shape 151"),
        new SettleStep(152, 20),
        new TakeBackupStep(153, "B", "b153"),
        new RestoreBackupStep(154, "b153", true, false, false, true, null),
        new PullStep(155, "A", "B", "Everything", [], 0, 0L, null, false, null),
        new RaceStep(158, new PullStep(156, "B#5", "A", "Everything", [], 0, 0L, null, false, null), new ExpungeStep(157, "B#5", ["p148"]), 1, 995L),
        new ExpungeStep(159, "B", ["p148"]),
        new SettleStep(160, 20),
        new ConvergeStep(161),
    ]);

    /// <summary>
    /// Round eighteen, part ten (ruling F-1): skew held at rest by an instance that adopted no incarnation, whose acceptance at
    /// the convergence point was refused as not adopted, is excused in both worlds and counted under its own key.
    /// </summary>
    [Fact]
    public async Task Skew_held_at_an_instance_that_adopted_none_and_was_refused_as_not_adopted_is_excused()
    {
        var report = await Run(SkewHeldAtAnInstanceThatAdoptedNone(), null);
        Assert.False(report.Failed, "Seed 1300's shape must be excused: " + report.Summary());
        Assert.True(report.Coverage[Oracle.SkewHeldNotAdopted] > 0, "the excuse was not counted");
    }

    /// <summary>The model's acceptances of the skew answered otherwise than as the worlds answer them in seed 1300.</summary>
    private static Plant SkewAcceptance(Refusal? refusal) => new()
    {
        Armed = true,
        Outcome = (action, result) => action is AcceptSkew && result is WriteOutcome<Done> outcome && outcome.Refusal is { Kind: RefusalKind.NotAdopted }
            ? outcome with { Refusal = refusal }
            : result,
    };

    /// <summary>Round eighteen, part ten (ruling F-1): the same shape where the acceptance was refused for another reason is still reported.</summary>
    [Fact]
    public Task Skew_held_at_an_instance_that_adopted_none_whose_acceptance_was_refused_otherwise_is_still_reported() =>
        AssertReported(SkewHeldAtAnInstanceThatAdoptedNone(), SkewAcceptance(new Refusal(RefusalKind.Invalid)), "invariant", "Model buffered at rest for ClockSkew");

    /// <summary>
    /// Round eighteen, part ten (ruling F-2): seed 1345 reduced. At the convergence point A#2's mark needs a stream of B that
    /// B#2, the newest instance of B that answers, does not hold and B (#1), open and fenced as retired, does. A label at A
    /// before the convergence point (refused there, A#2 being in maintenance in both worlds) arms a plant.
    /// </summary>
    private static History ReplayedFromAnInstanceThatHoldsNothingItNeeds(bool label) => new(1345UL, true,
    [
        new TakeBackupStep(139, "B", "b139"),
        new CreatePageStep(140, "B", "g140", "r140", "p2", null, "before 140"),
        new RestoreBackupStep(141, "b139", true, true, false, true, null),
        new AddRevisionStep(142, "B#1", "r142", "g140", "r140", [], true, "stale 142"),
        new PullStep(143, "A", "B#1", "Everything", [], 0, 0L, null, false, null),
        new CompleteRestoreStep(144, "B"),
        new SettleStep(145, 20),
        new PublishEmbeddingsStep(146, "A", "r81", "g81", "n105", "s7", false, 2),
        new TakeBackupStep(147, "B", "b147"),
        new ClockChangeStep(148, null, "Elapse", 3600L, false, 0L),
        new CreatePageStep(149, "B", "g149", "r149", "p43", null, "after the backup 149"),
        new SettleStep(150, 20),
        new RestoreBackupStep(151, "b147", true, true, true, false, null),
        new PullStep(152, "B", "A", "Everything", [], 0, 0L, null, false, null),
        new PublishGenerationStep(163, "A", "n163", "r142", "g140", 2, 1, "k5", ["chunk one", "other two"]),
        new AddMessageStep(164, "B", "x164", "c134", MessageRole.User, "message 164", ["r142|g140"], ["r81|g81|n105|0"], null, "u51"),
        new ConvergeStep(165),
        new TakeBackupStep(169, "A", "b169"),
        new CreateProjectStep(170, "A", "p170", "docs"),
        new SettleStep(171, 20),
        new CreatePageStep(172, "B", "g172", "r172", "p170", null, "late 172"),
        new SettleStep(173, 20),
        new RestoreBackupStep(174, "b169", true, true, true, false, null),
        new PullStep(175, "A", "B", "InOrder", ["c172.0", "c170.0"], 0, 0L, 1, false, null),
        new CompleteRestoreStep(176, "A"),
        new StartInstanceStep(177, "B#2"),
        new SetBuildStep(187, "A", "Unknown:Page.Purge"),
        new CreatePageStep(188, "B", "g188", "r188", "p2", null, "shape 188"),
        new TakeBackupStep(189, "B", "b189"),
        new RestoreBackupStep(190, "b189", true, false, true, false, null),
        new SettleStep(219, 20),
        new PublishGenerationStep(220, "A", "n220", "r203", "g203", 1, 1, "k5", ["chunk zed"]),
        .. label ? new Step[] { new CreateLabelStep(221, "A", "l221", "planted") } : [],
        new SettleStep(224, 20),
        new ConvergeStep(225),
    ]);

    /// <summary>
    /// Round eighteen, part ten (ruling F-2): the convergence point replays A#2 from the newest instance of B that answers and
    /// holds what its mark needs, so seed 1345's shape settles and is compared to its end.
    /// </summary>
    [Fact]
    public async Task A_restore_is_replayed_from_the_newest_answering_instance_that_holds_what_its_mark_needs()
    {
        var report = await Run(ReplayedFromAnInstanceThatHoldsNothingItNeeds(false), null);
        Assert.False(report.Failed, "Seed 1345's shape must settle: " + report.Summary());
        Assert.Null(report.CrossStopped);
    }

    /// <summary>
    /// Round eighteen, part ten (ruling F-2): the same shape with the model's A#2 shown still replaying after the convergence
    /// point, beside an answering instance of B that holds what its mark needs, is still reported.
    /// </summary>
    [Fact]
    public Task A_restore_left_replaying_beside_an_answering_holder_is_still_reported() =>
        AssertReported(ReplayedFromAnInstanceThatHoldsNothingItNeeds(true), new Plant
        {
            Replication = (site, state) => site == new SiteRef("A", 2) ? state with { Mode = SiteMode.Maintenance, RestoreStep = RestoreStep.Replaying } : state,
        },
            "invariant", "Model a restore left replaying");

    /// <summary>
    /// Round eighteen, part ten (ruling F-3): seed 1347 reduced, to its convergence point. Both sites' newest instances replay
    /// under decision 57's limit and A's only other instance is stopped, so no instance of A answers; two older open instances
    /// of B are never told they are retired. With <paramref name="label"/>, a label at A before the convergence point
    /// (refused, A#2 being in maintenance in both worlds) arms a plant.
    /// </summary>
    private static History OlderInstancesWithNoPeerAnswering(bool label) => new(1347UL, true,
    [
        new CreateProjectStep(31, "B", "p31", "ops"),
        new CreatePageStep(32, "B", "g32", "r32", "p31", null, "shape 32"),
        new CreatePageStep(33, "B", "g33", "r33", "p31", null, "shape 33"),
        new CreatePageStep(34, "B", "g34", "r34", "p31", null, "shape 34"),
        new SettleStep(35, 20),
        new TakeBackupStep(36, "B", "b36"),
        new RestoreBackupStep(37, "b36", true, false, false, true, null),
        new PullStep(38, "A", "B", "Everything", [], 0, 0L, null, false, null),
        new RaceStep(41, new PullStep(39, "B#1", "A", "Everything", [], 0, 0L, null, false, null), new ExpungeStep(40, "B#1", ["p31"]), 2, 237L),
        new ExpungeStep(42, "B", ["p31"]),
        new SettleStep(43, 20),
        new RestoreEntityStep(44, "A", "g33"),
        new PullStep(45, "A", "B", "RandomOrder", [], 0, 53L, 2, false, null),
        new SetProjectPolicyStep(46, "B", "p5", false, "f25"),
        new TakeBackupStep(47, "B", "b47"),
        new ExportSeedStep(51, "A", "e51"),
        new SeedSiteStep(52, "e51", "B", true, null),
        new PullStep(53, "B", "A", "Everything", [], 0, 0L, null, false, null),
        new TakeBackupStep(61, "B", "b61"),
        new CreatePageStep(62, "B", "g62", "r62", "p31", null, "before 62"),
        new RestoreBackupStep(63, "b61", true, true, false, true, null),
        new AddRevisionStep(64, "B#3", "r64", "g62", "r62", [], true, "stale 64"),
        new PullStep(65, "A", "B#3", "Everything", [], 0, 0L, null, false, null),
        new CompleteRestoreStep(66, "B"),
        new SettleStep(67, 20),
        new TakeBackupStep(68, "B", "b68"),
        new ClockChangeStep(69, null, "Elapse", 60L, false, 0L),
        new CreatePageStep(70, "B", "g70", "r70", "p5", null, "after the backup 70"),
        new SettleStep(71, 20),
        new RestoreBackupStep(72, "b68", true, true, false, true, null),
        new PullStep(73, "B", "A", "Everything", [], 0, 0L, null, false, null),
        new CompleteRestoreStep(74, "B"),
        new ClockChangeStep(75, null, "Elapse", 7862400L, false, 0L),
        new RunJobStep(79, "B", SiteJob.ChangeLogPruning),
        new RunJobStep(80, "A", SiteJob.ChangeLogPruning),
        new TakeBackupStep(81, "A", "b81"),
        new CreateProjectStep(82, "A", "p82", "docs"),
        new SettleStep(83, 20),
        new CreatePageStep(84, "B", "g84", "r84", "p82", null, "late 84"),
        new SettleStep(85, 20),
        new RestoreBackupStep(86, "b81", true, true, true, false, null),
        new PullStep(87, "A", "B", "InOrder", ["c84.0", "c82.0"], 0, 0L, null, false, null),
        new CompleteRestoreStep(88, "A"),
        new PullStep(89, "B", "A", "Everything", [], 0, 0L, null, false, null),
        new RestoreEntityStep(90, "A", "g8"),
        new PullStep(91, "B", "A", "RandomOrder", [], 0, 498L, 3, false, null),
        new ForgeStep(92, "A", "c33.0", "Extra"),
        new SetBuildStep(93, "A", "Unknown:Page.Purge"),
        new CreatePageStep(94, "B", "g94", "r94", "p2", null, "shape 94"),
        new TakeBackupStep(95, "B", "b95"),
        new RestoreBackupStep(96, "b95", true, false, true, false, null),
        new AddRevisionStep(97, "B", "r97", "g94", "r94", [], true, "after the restore 97"),
        new PullStep(98, "A", "B", "InOrder", ["c97.0"], 0, 0L, null, false, null),
        new ExpungeStep(99, "B", ["g94"]),
        new PullStep(100, "A", "B", "InOrder", ["c99.0"], 0, 0L, null, false, null),
        new ClockChangeStep(101, null, "Elapse", 2678400L, false, 0L),
        new SetBuildStep(102, "A", "Current"),
        new SettleStep(103, 20),
        .. label ? new Step[] { new CreateLabelStep(104, "A", "l104", "planted"), new ConvergeStep(105) } : [new ConvergeStep(104)],
    ])
    { Unregistered = true };

    /// <summary>
    /// Round eighteen, part ten (ruling F-3): an older instance, while no instance of the other site answers, is left out of
    /// the comparison of sites in both worlds and counted under its own key.
    /// </summary>
    [Fact]
    public async Task An_older_instance_while_no_instance_of_the_other_site_answers_is_left_out_of_the_comparison_of_sites()
    {
        var report = await Run(OlderInstancesWithNoPeerAnswering(false), null);
        Assert.False(report.Failed, "Seed 1347's shape must be left out: " + report.Summary());
        Assert.True(report.Coverage[Oracle.OlderWithNoPeerAnswering] > 0, "the exclusion was not counted");
    }

    /// <summary>
    /// Round eighteen, part ten (ruling F-3): the same shape with an instance of A answering: once the convergence point has
    /// settled for the third time (its last action here), the model's A#2 is shown open, so that it answers, and B (#1) is
    /// shown without its pages; the older instances of B are compared, and the difference is found.
    /// </summary>
    [Fact]
    public async Task An_older_instance_beside_an_answering_instance_of_the_other_site_is_still_compared()
    {
        var settles = 0;
        var answering = false;
        var history = OlderInstancesWithNoPeerAnswering(true);
        var plant = new Plant
        {
            Outcome = (action, result) =>
            {
                answering |= action is Settle && ++settles >= 3;
                return result;
            },
            Replication = (site, state) => answering && site == new SiteRef("A", 2) ? state with { Mode = SiteMode.Open, RestoreStep = null } : state,
            State = (site, state) => answering && site == new SiteRef("B", 1) ? state with { Registers = state.Registers with { Pages = ValueMap<EntityId, PageView>.Empty } } : state,
        };
        var clean = await Run(history, null);
        Assert.False(clean.Failed, "Without the plant the history must run clean: " + clean.Summary());
        Assert.True(clean.Coverage[Oracle.OlderWithNoPeerAnswering] > 0, "the exclusion was not counted");
        var planted = await Run(history, plant);
        Assert.Contains(planted.Findings, f => f.Comparison == "site-site" && f.Signature.StartsWith("Model sites differ after settling", StringComparison.Ordinal)
            && f.Detail.Contains("B only:", StringComparison.Ordinal));
    }

    /// <summary>Round eighteen, part ten (ruling F-1): the same shape where the acceptance was not refused is still reported.</summary>
    [Fact]
    public Task Skew_held_at_an_instance_that_adopted_none_whose_acceptance_was_not_refused_is_still_reported() =>
        AssertReported(SkewHeldAtAnInstanceThatAdoptedNone(), SkewAcceptance(null), "invariant", "Model buffered at rest for ClockSkew");

    /// <summary>
    /// Round eighteen, part nine: made from seed 1213. A project with a page is expunged at B; a message drawing on the page is
    /// then written at B, stored redacted, and another that draws on nothing; a second write of the other's creation is forged
    /// to B and rejected in both worlds. (Of the redacted one, as the seed had it: <c>KnownFindingTests</c>.)
    /// </summary>
    private static History ForgedSecondWriteBesideARedactedMessage() => new(1213UL, false,
    [
        new CreatePrincipalStep(16, "B", "u16", "LocalUser", "Reader", null),
        new ClockChangeStep(19, null, "Elapse", 2592000L, false, 0L),
        new CreateConversationStep(20, "B", "c20", ConversationKind.General, "u16"),
        new CreateProjectStep(25, "B", "p25", "docs"),
        new CreatePageStep(27, "B", "g27", "r27", "p25", null, "shape 27"),
        new ExpungeStep(32, "B", ["p25"]),
        new AddMessageStep(36, "B", "x36", "c20", MessageRole.Assistant, "message 36", ["r27|g27"], [], null, "u16"),
        new AddMessageStep(37, "B", "x37", "c20", MessageRole.User, "message 37", [], [], null, "u16"),
        new ForgeStep(46, "B", "c37.0", "Second"),
    ]);

    private static bool IsForgedMessage(StoredChange c) => c.Envelope.EntityType == EntityKind.Message && c.Envelope.Coordinates.Sequence.Value > 1_000_000;

    /// <summary>
    /// The held form of a forged second write was left out of the comparison of its log line from round eighteen, part nine
    /// (seed 1213), while the product's adapter gave it a payload of no kind. It is compared like any other.
    /// </summary>
    [Fact]
    public Task The_held_form_of_a_forged_second_write_planted_is_reported_by_the_comparison_of_logs() =>
        AssertReported(ForgedSecondWriteBesideARedactedMessage(), new Plant
        {
            Armed = true,
            Log = (site, log) => log with { Changes = new ValueList<StoredChange>([.. log.Changes.Select(c => IsForgedMessage(c) ? c with { Form = c.Form == StoredForm.Redacted ? StoredForm.Whole : StoredForm.Redacted } : c)]) },
        },
            "product-model", "Log differs at");

    /// <summary>Round eighteen, part nine: anything else of a forged second write's log line (here its stored time) is still compared.</summary>
    [Fact]
    public Task Anything_else_of_a_forged_second_writes_log_line_planted_is_reported_by_the_comparison_of_logs() =>
        AssertReported(ForgedSecondWriteBesideARedactedMessage(), new Plant
        {
            Armed = true,
            Log = (site, log) => log with { Changes = new ValueList<StoredChange>([.. log.Changes.Select(c => IsForgedMessage(c) ? c with { StoredAt = c.StoredAt.AddSeconds(1) } : c)]) },
        },
            "product-model", "Log differs at");

    /// <summary>Round eighteen, part nine: the held form of a message's change that no forgery delivered is still compared.</summary>
    [Fact]
    public Task The_held_form_of_another_change_of_a_message_planted_is_reported_by_the_comparison_of_logs() =>
        AssertReported(ForgedSecondWriteBesideARedactedMessage(), new Plant
        {
            Armed = true,
            Log = (site, log) => log with
            {
                Changes = new ValueList<StoredChange>([.. log.Changes.Select(c => c.Envelope.EntityType == EntityKind.Message && !IsForgedMessage(c) && c.Form == StoredForm.Redacted ? c with { Form = StoredForm.Whole } : c)]),
            },
        },
            "product-model", "Log differs at");

    [Fact]
    public Task A_gap_planted_in_a_stream_is_reported_by_the_invariant() =>
        AssertReported(Plain(), new Plant
        {
            Log = (site, log) =>
            {
                var stream = log.Changes.GroupBy(c => c.Envelope.Coordinates.Stream).FirstOrDefault(g => g.Count() >= 3);
                if (stream is null)
                {
                    return log;
                }

                var second = stream.OrderBy(c => c.Envelope.Coordinates.Sequence.Value).ElementAt(1);
                return log with { Changes = new ValueList<StoredChange>([.. log.Changes.Where(c => c != second)]) };
            },
        },
            "invariant", "Model T-1 a stream stored with a gap");

    [Fact]
    public Task A_refused_write_planted_with_an_hlc_is_reported_by_the_invariant() =>
        AssertReported(Plain(), new Plant { Outcome = (action, result) => action is CreateLabel && IsWrite(result) ? With(result!, "Refusal", new Refusal(RefusalKind.Invalid)) : result },
            "invariant", "Model a refused write shows an HLC");

    [Fact]
    public Task A_retention_planted_to_purge_what_was_not_due_is_reported_by_the_invariant() =>
        AssertReported(Plain(new RunJobStep(5, "A", SiteJob.Retention)), new Plant
        {
            Outcome = (action, result) => result is JobReport { Job: SiteJob.Retention } job
                ? job with { PurgesIssued = new ValueList<EntityRef>([new EntityRef(EntityKind.Page, new EntityId(Guid.Parse("019b76da-0000-7000-8000-0000000000dd")))]) }
                : result,
            Armed = true,
        },
            "invariant", "Model X-3 retention purged what was not due");

    /// <summary>
    /// Round fifteen (M9, decision 62): X-7 fixes the order of an expunge's purges in full, each class in the order
    /// named. The model's outcome of an expunge naming two pages reports its two purges swapped, its log untouched;
    /// compared by the kinds of the purges alone, as before, the two would read alike.
    /// </summary>
    [Fact]
    public Task An_expunge_of_named_entities_planted_in_another_order_is_reported_by_the_comparison_of_outcomes() =>
        AssertReported(Plain(new ExpungeStep(5, "A", ["g2", "g3"])), new Plant
        {
            Outcome = (action, result) =>
            {
                if (action is not Expunge || result is not WriteOutcome<ExpungeResult> { Result: { } purged } outcome || outcome.Changes.Count < 2 || purged.Purged.Count < 2)
                {
                    return result;
                }

                static ValueList<T> Swapped<T>(ValueList<T> list) => new([list[1], list[0], .. list.Skip(2)]);
                return outcome with { Result = new ExpungeResult(Swapped(purged.Purged)), Changes = Swapped(outcome.Changes) };
            },
            Armed = true,
        },
            "product-model", "outcome differs at");

    /// <summary>Round fifteen (M9): the invariant holds the order of named entities too; here two named pages swapped in the log.</summary>
    [Fact]
    public Task An_expunge_of_named_entities_planted_out_of_order_is_reported_by_the_invariant() =>
        AssertReported(Plain(new ExpungeStep(5, "A", ["g2", "g3"])), new Plant
        {
            Log = (site, log) =>
            {
                var pages = log.Changes.Where(c => c.Envelope.Operation == OperationKind.Purge && c.Envelope.EntityType == EntityKind.Page)
                    .OrderBy(c => c.Envelope.Coordinates.Sequence.Value).ToList();
                if (site.Name != "A" || pages.Count != 2)
                {
                    return log;
                }

                var (first, second) = (pages[0], pages[1]);
                return log with
                {
                    Changes = new ValueList<StoredChange>([.. log.Changes.Select(c =>
                        c == first ? c with { Envelope = Naming(c.Envelope, second.Envelope.EntityId) }
                        : c == second ? c with { Envelope = Naming(c.Envelope, first.Envelope.EntityId) }
                        : c)]),
                };
            },
            Armed = true,
        },
            "invariant", "Model X-4 an expunge purged out of order");

    [Fact]
    public Task An_expunge_planted_out_of_order_is_reported_by_the_invariant() =>
        AssertReported(Plain(new ExpungeStep(5, "A", ["p1"])), new Plant
        {
            // The two page purges at A swap the pages they name, so the later purge names the lower page.
            Log = (site, log) =>
            {
                var pages = log.Changes.Where(c => c.Envelope.Operation == OperationKind.Purge && c.Envelope.EntityType == EntityKind.Page)
                    .OrderBy(c => c.Envelope.Coordinates.Sequence.Value).ToList();
                if (site.Name != "A" || pages.Count != 2)
                {
                    return log;
                }

                var (first, second) = (pages[0], pages[1]);
                return log with
                {
                    Changes = new ValueList<StoredChange>([.. log.Changes.Select(c =>
                        c == first ? c with { Envelope = Naming(c.Envelope, second.Envelope.EntityId) }
                        : c == second ? c with { Envelope = Naming(c.Envelope, first.Envelope.EntityId) }
                        : c)]),
                };
            },
            Armed = true,
        },
            "invariant", "Model X-4 an expunge purged out of order");

    /// <summary>
    /// Round fifteen (ruling F2, seed 151 reduced): two configurations, no active one, and a generation of one revision under
    /// each with the same versions, so P-8 falls to <c>ConfigId</c>. The lexically active generation is not compared across the
    /// worlds there (each derives its configurations' identifiers its own way, N-2), so the history runs clean; a model that
    /// chooses the other generation of the tie is reported by the invariant that holds each world to its own identifiers.
    /// </summary>
    [Fact]
    public Task A_tie_of_P8_decided_against_the_worlds_own_identifiers_is_reported_by_the_invariant() =>
        AssertReported(new History(151UL, true,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new CreateChunkingConfigurationStep(22, "A", "k22", 0),
            new CreateEmbeddingSpaceStep(24, "A", "s24", ModelBackend.Builtin, "model-0", 8),
            new CreateModelProfileStep(25, "A", "f25", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s24"),
            new CreatePageStep(45, "B", "g45", "r45", "p2", null, "shape 45"),
            new SettleStep(46, 20),
            new PublishGenerationStep(47, "B", "n47", "r45", "g45", 1, 1, "k22", ["chunk one", "chunk two"]),
            new CreateChunkingConfigurationStep(48, "A", "k48", 2),
            new PublishGenerationStep(50, "A", "n50", "r45", "g45", 1, 1, "k48", ["chunk one", "chunk four"]),
            new SettleStep(74, 20),
            new ConvergeStep(75),
        ]), new Plant
        {
            State = (site, state) =>
            {
                var ties = Oracle.ConfigurationTies(state);
                return state with
                {
                    Projections = state.Projections with
                    {
                        Sources = new ValueMap<EntityId, SourceProjection>(state.Projections.Sources.Select(s =>
                            KeyValuePair.Create(s.Key, ties.TryGetValue(s.Key, out var named)
                                ? s.Value with { LexicallyActiveGeneration = state.Registers.Generations.Values.First(g => g.Source.Id == s.Key && g.Generation != named).Generation }
                                : s.Value))),
                    },
                };
            },
            Armed = true,
        },
            "invariant", "Model P-8 chose against its own configuration identifiers");

    /// <summary>
    /// Round fifteen (ruling F1): the worlds mint identifiers of one millisecond in the order the history gives, so the
    /// order of a project's pages in an expunge (X-4) is compared across the worlds in full, and decision 52's allowance
    /// (that content compared by kind alone) is gone. Here the model's outcome lists the project's two pages swapped.
    /// </summary>
    [Fact]
    public Task An_expunge_outcome_planted_with_a_projects_pages_swapped_is_reported_by_the_comparison_of_outcomes() =>
        AssertReported(Plain(new ExpungeStep(5, "A", ["p1"])), new Plant
        {
            Outcome = (action, result) =>
            {
                if (action is not Expunge || result is not WriteOutcome<ExpungeResult> { Result: { } expunged } outcome)
                {
                    return result;
                }

                var pages = expunged.Purged.Where(e => e.Kind == EntityKind.Page).ToList();
                return pages.Count != 2 ? result : outcome with
                {
                    Result = new ExpungeResult(new ValueList<EntityRef>([.. expunged.Purged.Select(e => e == pages[0] ? pages[1] : e == pages[1] ? pages[0] : e)])),
                };
            },
            Armed = true,
        },
            "product-model", "outcome differs at");

    /// <summary>
    /// Round eighteen, part seven: a race of two writes at two sites (a revision at B, an expunge of a page at A), whose
    /// outcomes do not depend on the schedule. The plant hides the model's pages in its state once a race has run in its
    /// world under a seed <paramref name="plantedFor"/> names: a difference of state after a race whose outcomes agree.
    /// </summary>
    private async Task<RunReport> RunRacePlanted(Func<ulong, bool>? plantedFor)
    {
        var history = Plain(new RaceStep(7, new AddRevisionStep(5, "B", "r5", "g2", "r2", [], false, "raced 5"), new ExpungeStep(6, "A", ["g3"]), 1, 307L));
        Func<Implementation, ISimulation, ISimulation>? plant = plantedFor is null ? null : (implementation, inner) =>
        {
            if (implementation != Implementation.Model)
            {
                return inner;
            }

            ulong? raced = null;
            return new PlantedWorld(inner)
            {
                Raced = seed => raced = seed,
                State = (site, state) => raced is { } seed && plantedFor(seed)
                    ? state with { Registers = state.Registers with { Pages = ValueMap<EntityId, PageView>.Empty } }
                    : state,
            };
        };
        var report = await Oracle.Run(history, new OracleOptions { MaxFindings = 50, Plant = plant });
        output.WriteLine(report.Summary());
        foreach (var finding in report.Findings)
        {
            output.WriteLine(finding.ToString());
        }

        return report;
    }

    /// <summary>
    /// Round eighteen, part seven: a state after a race that differs at the step's seed, where the outcomes agree, and that
    /// another schedule of the model does not give, is settled: the model's world is replayed and the history goes on
    /// compared to its end. The plant follows the step's own seed only.
    /// </summary>
    [Fact]
    public async Task A_race_state_planted_at_the_steps_seed_only_is_settled_by_another_schedule()
    {
        var clean = await RunRacePlanted(null);
        Assert.False(clean.Failed, "Without the plant the history must run clean: " + clean.Summary());
        Assert.Equal(0, clean.RaceStatesReplayed);
        Assert.Equal(0, clean.RacesReplayed);
        var planted = await RunRacePlanted(seed => seed == 307UL);
        Assert.False(planted.Failed, "A state another schedule gives must be settled: " + planted.Summary());
        Assert.Null(planted.CrossStopped);
        Assert.Equal(1, planted.RaceStatesReplayed);
        Assert.Equal(1, planted.RaceStatesSettled);
        Assert.Equal(0, planted.RacesReplayed);
    }

    /// <summary>
    /// Round eighteen, part seven: a state after a race that differs under every schedule of the model is still reported, by
    /// a finding of its own kind that shows the difference met at the step's seed, and the history ends there.
    /// </summary>
    [Fact]
    public async Task A_race_state_planted_under_every_schedule_is_reported()
    {
        var planted = await RunRacePlanted(_ => true);
        var finding = Assert.Single(planted.Findings);
        Assert.Equal("race", finding.Comparison);
        Assert.Equal("a race state the model did not produce in 9 schedules (10 distinct order(s) of 10, all of them)", finding.Signature);
        Assert.Contains("State differs at", finding.Detail, StringComparison.Ordinal);
        Assert.NotEmpty(finding.Product);
        Assert.Equal(1, planted.RaceStatesReplayed);
        Assert.Equal(0, planted.RaceStatesSettled);
        Assert.Equal(9, planted.RaceStateSchedulesTried);
    }

    private static EntityRef Chunk(int n) => new(new EntityKind("Chunk"), new EntityId(Guid.Parse(string.Create(CultureInfo.InvariantCulture, $"019b76da-0000-7000-8000-0000000001{n:D2}"))));

    private static RowRemoval Removal(RemovalKind cause, int chunk) => new("planted", cause) { Row = Chunk(chunk) };

    /// <summary>
    /// Round eighteen, part nine (seeds 1161 and 1199): items planted in both worlds' records of removals at A once each
    /// world has created the label, the product's and the model's each of their own, with identifiers no step pairs.
    /// </summary>
    private async Task<RunReport> RunRemovalsPlanted(RowRemoval[] product, RowRemoval[] model)
    {
        Func<Implementation, ISimulation, ISimulation> plant = (implementation, inner) =>
        {
            var armed = false;
            var planted = implementation == Implementation.Model ? model : product;
            return new PlantedWorld(inner)
            {
                Outcome = (action, result) =>
                {
                    armed |= action is CreateLabel;
                    return result;
                },
                Removals = (site, removals) => armed && site.Name == "A" ? new ValueList<RowRemoval>([.. removals, .. planted]) : removals,
            };
        };
        var report = await Oracle.Run(Plain(), new OracleOptions { MaxFindings = 50, Plant = plant });
        output.WriteLine(report.Summary());
        foreach (var finding in report.Findings)
        {
            output.WriteLine(finding.ToString());
        }

        return report;
    }

    /// <summary>
    /// Round eighteen, part nine (seed 1199's shape): one chunk removed as a derived row and again under a purge, and a
    /// second chunk removed under the purge. The two worlds hold the same multiset, and each world's identifiers sort
    /// the two purges' chunks the other way (the product's first removed chunk sorts below its second, the model's
    /// above), so ordering items alike under "?" by raw identifiers named them <c>?1, ?2</c> in one world and
    /// <c>?2, ?1</c> in the other. They compare equal.
    /// </summary>
    [Fact]
    public async Task One_record_of_removals_in_two_orders_of_unpaired_identifiers_compares_equal()
    {
        var report = await RunRemovalsPlanted(
            [Removal(RemovalKind.DerivedRows, 1), Removal(RemovalKind.Purge, 1), Removal(RemovalKind.Purge, 2)],
            [Removal(RemovalKind.DerivedRows, 4), Removal(RemovalKind.Purge, 4), Removal(RemovalKind.Purge, 3)]);
        Assert.False(report.Failed, "The same multiset must compare equal: " + report.Summary());
        Assert.Null(report.CrossStopped);
    }

    /// <summary>
    /// Round eighteen, part nine (the lead's check of seed 1216 after M67): three chunks removed alike as derived rows, the
    /// third of them removed again under a purge beside a chunk removed there only. Ordered by raw identifiers, the three
    /// alike took their names in each world's own order, and the repeated one was <c>?3</c> in one world and <c>?2</c> in the
    /// other. The same multiset in both worlds compares equal.
    /// </summary>
    [Fact]
    public async Task A_record_of_removals_where_one_of_three_alike_repeats_compares_equal()
    {
        var report = await RunRemovalsPlanted(
            [Removal(RemovalKind.DerivedRows, 1), Removal(RemovalKind.DerivedRows, 2), Removal(RemovalKind.DerivedRows, 3), Removal(RemovalKind.Purge, 3), Removal(RemovalKind.Purge, 4)],
            [Removal(RemovalKind.DerivedRows, 7), Removal(RemovalKind.DerivedRows, 5), Removal(RemovalKind.DerivedRows, 6), Removal(RemovalKind.Purge, 5), Removal(RemovalKind.Purge, 8)]);
        Assert.False(report.Failed, "The same multiset must compare equal: " + report.Summary());
        Assert.Null(report.CrossStopped);
    }

    /// <summary>
    /// Round eighteen, part nine: the same shape where the purge in the other world removes again no chunk removed as a
    /// derived row (its two purged chunks removed there only) is still reported.
    /// </summary>
    [Fact]
    public async Task A_record_of_removals_whose_repeat_falls_where_the_other_world_repeats_nothing_is_reported()
    {
        var report = await RunRemovalsPlanted(
            [Removal(RemovalKind.DerivedRows, 1), Removal(RemovalKind.DerivedRows, 2), Removal(RemovalKind.DerivedRows, 3), Removal(RemovalKind.Purge, 3), Removal(RemovalKind.Purge, 4)],
            [Removal(RemovalKind.DerivedRows, 7), Removal(RemovalKind.DerivedRows, 5), Removal(RemovalKind.DerivedRows, 6), Removal(RemovalKind.Purge, 9), Removal(RemovalKind.Purge, 8)]);
        Assert.Contains(report.Findings, f => f.Comparison == "product-model" && f.Signature.StartsWith("Removals differs at", StringComparison.Ordinal));
    }

    /// <summary>
    /// Round eighteen, part nine: records that differ only in which unpaired identifier repeats (the derived row's chunk
    /// purged again, against a chunk purged that was not removed before) are still reported.
    /// </summary>
    [Fact]
    public async Task Records_of_removals_that_differ_in_which_unpaired_identifier_repeats_are_reported()
    {
        var report = await RunRemovalsPlanted(
            [Removal(RemovalKind.DerivedRows, 1), Removal(RemovalKind.Purge, 1), Removal(RemovalKind.Purge, 2)],
            [Removal(RemovalKind.DerivedRows, 4), Removal(RemovalKind.Purge, 3), Removal(RemovalKind.Purge, 5)]);
        Assert.Contains(report.Findings, f => f.Comparison == "product-model" && f.Signature.StartsWith("Removals differs at", StringComparison.Ordinal));
    }

    /// <summary>
    /// Round fifteen (ruling F5): R5's exception is gone. A pull that brings two incarnations of one site, B#1's page from
    /// the backup B#2 was restored from and B#2's own, is compared on what became of every change, as any exchange is;
    /// here the model's outcome records the last change it delivered as superseded. The exception compared such an
    /// exchange only on which changes it brought where the two worlds ordered the incarnations differently by their own
    /// identifiers, which a plant on what a world reports cannot make; that they no longer do is held by the instrument
    /// test of ordered incarnations.
    /// </summary>
    [Fact]
    public Task A_pull_of_two_incarnations_planted_with_another_disposition_is_reported_by_the_comparison_of_outcomes() =>
        AssertReported(Plain(
            new CreatePageStep(5, "B", "g5", "r5", "p1", null, "text 5"),
            new TakeBackupStep(6, "B", "b6"),
            new RestoreBackupStep(7, "b6", true, false, false, false, null),
            new CompleteRestoreStep(8, "B"),
            new CreatePageStep(9, "B", "g9", "r9", "p1", null, "text 9"),
            new PullStep(10, "A", "B", "Everything", [], 0, 0L, null, false, null)), new Plant
            {
                Outcome = (action, result) => action is Pull { Puller.Name: "A" } && result is DeliveryReport report
                    && report.Delivered.Select(d => d.Change.Coordinates.Incarnation).Distinct().Count() > 1
                        ? report with
                        {
                            Delivered = new ValueList<DeliveredChange>([.. report.Delivered.SkipLast(1),
                            report.Delivered[^1] with { Disposition = new ChangeDisposition(DispositionKind.Superseded) }]),
                        }
                        : result,
                Armed = true,
            },
            "product-model", "outcome differs at");

    /// <summary>
    /// Round eighteen, part ten (ruling F-4): seed 1466 reduced. Two generations of one source tie on everything but the
    /// configuration identifier (no active configuration, equal versions); 91 days later a chunk collection at A, where each
    /// world collects the generation its own identifiers leave inactive.
    /// </summary>
    private static History CollectionOfATiedSource() => new(1466UL, false,
    [
        new CreateProjectStep(2, "A", "p2", "ops"),
        new CreateChunkingConfigurationStep(19, "A", "k19", 0),
        new CreatePageStep(60, "A", "g60", "r60", "p2", null, "shape 60"),
        new PublishGenerationStep(62, "A", "n62", "r60", "g60", 1, 1, "k19", ["chunk one", "chunk two"]),
        new CreateChunkingConfigurationStep(63, "A", "k63", 2),
        new SettleStep(64, 20),
        new PublishGenerationStep(65, "B", "n65", "r60", "g60", 1, 1, "k63", ["chunk one", "chunk four"]),
        new SettleStep(112, 20),
        new ClockChangeStep(113, null, "Elapse", 7862400L, false, 0L),
        new RunJobStep(114, "A", SiteJob.ChunkCollection),
    ]);

    /// <summary>Round eighteen, part ten (ruling F-4): the collection of one of a source's tied generations is not compared, and is counted.</summary>
    [Fact]
    public async Task The_collection_of_a_generation_of_a_source_tied_on_configuration_identifiers_is_not_compared()
    {
        var report = await Run(CollectionOfATiedSource(), null);
        Assert.False(report.Failed, "Seed 1466's shape must be clean: " + report.Summary());
        Assert.True(report.Coverage["Excluded: P-8 decided by configuration identifiers each implementation derives its own way"] > 0, "the exclusion was not counted");
    }

    /// <summary>
    /// Round eighteen, part ten (ruling F-4): the 1466 shape with the model's collection shown collecting, instead of the
    /// generation it collected, the other of the two (the one its own P-8 names lexically active): reported by the
    /// invariant that holds each world to its own identifiers.
    /// </summary>
    [Fact]
    public Task A_world_that_collects_the_generation_its_own_identifiers_name_active_is_reported()
    {
        var published = new List<EntityRef>();
        return AssertReported(CollectionOfATiedSource(), new Plant
        {
            Armed = true,
            Outcome = (action, result) =>
            {
                if (result is WriteOutcome<GenerationPublished> { IsCommitted: true } publication)
                {
                    published.Add(publication.Value.Generation);
                }

                return result is JobReport { GenerationsCollected.Count: 1 } job
                    ? job with { GenerationsCollected = new ValueList<EntityRef>(published.Where(g => g != job.GenerationsCollected[0])) }
                    : result;
            },
        },
            "invariant", "Model collected the generation its own P-8 names lexically active");
    }

    /// <summary>Round eighteen, part ten (ruling F-4): the shape with no tie (the second generation at a higher extractor version).</summary>
    private static History CollectionOfAnUntiedSource() => new(1466UL, false,
    [
        new CreateProjectStep(2, "A", "p2", "ops"),
        new CreateChunkingConfigurationStep(19, "A", "k19", 0),
        new CreatePageStep(60, "A", "g60", "r60", "p2", null, "shape 60"),
        new PublishGenerationStep(62, "A", "n62", "r60", "g60", 1, 1, "k19", ["chunk one", "chunk two"]),
        new CreateChunkingConfigurationStep(63, "A", "k63", 2),
        new SettleStep(64, 20),
        new PublishGenerationStep(65, "B", "n65", "r60", "g60", 2, 1, "k63", ["chunk one", "chunk four"]),
        new SettleStep(112, 20),
        new ClockChangeStep(113, null, "Elapse", 7862400L, false, 0L),
        new RunJobStep(114, "A", SiteJob.ChunkCollection),
    ]);

    /// <summary>Round eighteen, part ten (ruling F-4): at a source with no tie, a difference in what collection collected is still reported.</summary>
    [Fact]
    public Task A_difference_in_what_collection_collected_at_a_source_with_no_tie_is_still_reported() =>
        AssertReported(CollectionOfAnUntiedSource(), new Plant
        {
            Armed = true,
            Outcome = (action, result) => result is JobReport { GenerationsCollected.Count: > 0 } job ? job with { GenerationsCollected = ValueList<EntityRef>.Empty } : result,
        },
            "product-model", "outcome differs at outcome.GenerationsCollected");

    /// <summary>
    /// Round eighteen, part twelve (ruling F-6, seed 1466): the 1466 shape followed by the steps given, ending at the last of
    /// them, where every instance's record of removals and derived rows is compared.
    /// </summary>
    private static History CollectionOfATiedSourceThen(params Step[] then) => CollectionOfATiedSource() with
    {
        Steps = [.. CollectionOfATiedSource().Steps, .. then],
    };

    /// <summary>
    /// Ruling F-6: the model shown collecting nothing at the tied source, and its record of removals at A shown without the
    /// removals of chunks that collection wrote (<paramref name="keep"/> of them kept), as the product's collection of a tied
    /// generation stands against a model that collected none of them (seed 1466 at A#5).
    /// </summary>
    private static Plant OnlyTheProductCollects(int keep = 0) => new()
    {
        Armed = true,
        Outcome = (action, result) => result is JobReport { Job: SiteJob.ChunkCollection, GenerationsCollected.Count: > 0 } job
            ? job with { GenerationsCollected = ValueList<EntityRef>.Empty }
            : result,
        Removals = (site, removals) =>
        {
            if (site.Name != "A")
            {
                return removals;
            }

            var chunks = removals.Where(r => r.Cause == RemovalKind.DerivedRows && r.Row is { } row && row.Kind == EntityKind.Chunk).Skip(keep).ToHashSet();
            return new ValueList<RowRemoval>(removals.Where(r => !chunks.Contains(r)));
        },
    };

    /// <summary>
    /// Ruling F-6: the removals of the chunks of a tied generation that only one world's collection removed are left out of
    /// the comparison of the record of removals at that instance, and counted.
    /// </summary>
    [Fact]
    public async Task The_removals_of_a_tied_generation_only_one_worlds_collection_removed_are_not_compared()
    {
        var report = await Run(CollectionOfATiedSource(), OnlyTheProductCollects());
        Assert.False(report.Failed, "The record of removals must compare without the tied generation's rows: " + report.Summary());
        Assert.True(report.Coverage[Oracle.TiedRemovals] > 0, "the exclusion was not counted");
    }

    /// <summary>
    /// Ruling F-6, no wider: the same plant with one of the model's two chunk removals kept, which no tied collection of the
    /// model's explains, is still reported.
    /// </summary>
    [Fact]
    public async Task A_removal_beside_those_of_a_tied_collection_is_still_reported()
    {
        var report = await Run(CollectionOfATiedSource(), OnlyTheProductCollects(keep: 1));
        Assert.Contains(report.Findings, f => f.Comparison == "product-model" && f.Signature.StartsWith("Removals differs at", StringComparison.Ordinal));
    }

    /// <summary>
    /// Ruling F-6: an instance restored from a backup taken after the collection inherits what F-4 knows of the tie: each
    /// world's restored instance holds the chunks its own identifiers kept, and that is not compared (seed 1466 at A#6).
    /// </summary>
    [Fact]
    public async Task An_instance_restored_from_a_backup_taken_after_a_tied_collection_inherits_the_exclusion()
    {
        var report = await Run(CollectionOfATiedSourceThen(
            new TakeBackupStep(115, "A", "b115"),
            new RestoreBackupStep(116, "b115", true, false, true, false, null)), null);
        Assert.False(report.Failed, "The restored instance must compare without the tied generations' chunks: " + report.Summary());
    }

    /// <summary>Ruling F-6: the same for an instance seeded from an export taken after the collection.</summary>
    [Fact]
    public async Task An_instance_seeded_from_an_export_taken_after_a_tied_collection_inherits_the_exclusion()
    {
        var report = await Run(CollectionOfATiedSourceThen(
            new ExportSeedStep(115, "A", "e115"),
            new SeedSiteStep(116, "e115", "B", false, null)), null);
        Assert.False(report.Failed, "The seeded instance must compare without the tied generations' chunks: " + report.Summary());
    }

    /// <summary>
    /// Seed 100282 reduced (G-6, F-4): two generations of one source, at configurations that tie on everything but their identifiers
    /// (<paramref name="tied"/>), or the second at a higher extractor version, which settles it; a seed exported from A, and B seeded.
    /// A seed carries the chunks of the active generation only, which each world's P-8 names its own way where they tie.
    /// </summary>
    private static History SeedExportedWhereGenerationsMayTie(bool tied) => new(100282UL, true,
    [
        new CreateProjectStep(2, "A", "p2", "ops"),
        new CreateChunkingConfigurationStep(7, "A", "k7", 0),
        new CreatePageStep(21, "A", "g21", "r21", "p2", null, "shape 21"),
        new PublishGenerationStep(23, "A", "n23", "r21", "g21", 1, 1, "k7", ["chunk one", "chunk two"]),
        new CreateChunkingConfigurationStep(24, "A", "k24", 2),
        new PublishGenerationStep(26, "A", "n26", "r21", "g21", tied ? 1 : 2, 1, "k24", ["chunk one", "chunk four"]),
        new ExportSeedStep(74, "A", "e74"),
        new SeedSiteStep(75, "e74", "B", true, null),
    ]);

    /// <summary>
    /// Seed 100282 (rule F-4): an instance seeded from an export taken where a source's generations tie holds the chunks of the
    /// generation each world's own P-8 named active, though no collection ran: the exclusion passes from the exporter to the
    /// seeded instance, and is counted.
    /// </summary>
    [Fact]
    public async Task An_instance_seeded_from_an_export_taken_where_generations_tie_inherits_the_exclusion_though_nothing_was_collected()
    {
        var report = await Run(SeedExportedWhereGenerationsMayTie(tied: true), null);
        Assert.False(report.Failed, "The seeded instance must compare without the tied generations' chunks: " + report.Summary());
        Assert.True(report.Coverage["Excluded: P-8 decided by configuration identifiers each implementation derives its own way"] > 0, "the exclusion was not counted");
    }

    /// <summary>Seed 100282, no wider: where the generations do not tie, the chunks of a seeded instance are compared and a difference is reported.</summary>
    [Fact]
    public Task Chunks_that_differ_at_an_instance_seeded_where_generations_do_not_tie_are_still_reported() =>
        AssertReported(SeedExportedWhereGenerationsMayTie(tied: false), new Plant
        {
            Armed = true,
            Derived = (site, derived) => site is { Name: "B", Instance: > 1 }
                ? derived with { Generations = new ValueMap<EntityId, HeldGeneration>(derived.Generations.Select(g => KeyValuePair.Create(g.Key, new HeldGeneration(g.Value.Generation, false, false)))) }
                : derived,
        },
            "product-model", "Derived differs at");

    /// <summary>
    /// Ruling F-6: the record of removals an instance restored from such a backup inherits is compared without the removals F-6
    /// left out at the instance the backup was taken of.
    /// </summary>
    [Fact]
    public async Task A_restored_instance_inherits_the_removals_left_out_where_its_backup_was_taken()
    {
        var report = await Run(CollectionOfATiedSourceThen(
            new TakeBackupStep(115, "A", "b115"),
            new RestoreBackupStep(116, "b115", true, false, true, false, null)), OnlyTheProductCollects());
        Assert.False(report.Failed, "The inherited record of removals must compare without the tied generation's rows: " + report.Summary());
    }

    /// <summary>
    /// Ruling F-6, no wider: an instance restored from a backup taken before the collection inherits nothing of it; its chunks
    /// of the tied source, shown collected in the model only, are still reported.
    /// </summary>
    [Fact]
    public Task An_instance_restored_from_a_backup_taken_before_a_tied_collection_is_compared_in_full() =>
        AssertReported(new History(1466UL, false,
            [
                .. CollectionOfATiedSource().Steps.Where(s => s.Id < 114),
                new TakeBackupStep(1131, "A", "b1131"),
                .. CollectionOfATiedSource().Steps.Where(s => s.Id >= 114),
                new RestoreBackupStep(116, "b1131", true, false, true, false, null),
            ]), new Plant
            {
                Armed = true,
                Derived = (site, derived) => site is { Name: "A", Instance: > 1 }
                    ? derived with { Generations = new ValueMap<EntityId, HeldGeneration>(derived.Generations.Select(g => KeyValuePair.Create(g.Key, new HeldGeneration(g.Value.Generation, false, false)))) }
                    : derived,
            },
            "product-model", "Derived differs at");

    /// <summary>
    /// Seed 100366 reduced: A restored and left in maintenance, B put back and written to so that the instance put back is gone back,
    /// and B#2, an older instance of B from a restore whose peer was out of reach. With <paramref name="answering"/> B is restored
    /// again beside, opening degraded (B#4), after the put back, so that an instance of B runs and answers.
    /// </summary>
    private static History RestoreBesideAPeerGoneBack(bool answering)
    {
        var history = FixedSeedRuns.Histories.Single(h => h.Name == "i6-restore-again-beside-a-peer-that-answers-nobody").History;
        return answering
            ? history with { Steps = [.. history.Steps.Where(s => s.Id < 162), new RestoreBackupStep(1161, "b78", true, false, false, true, null), .. history.Steps.Where(s => s.Id >= 162)] }
            : history;
    }

    /// <summary>
    /// Seed 100366 (I-6): the restore in maintenance beside a peer gone back is restored again where no other instance of the peer
    /// answers, though one runs in maintenance, and the point counts it.
    /// </summary>
    [Fact]
    public async Task A_restore_in_maintenance_beside_a_peer_gone_back_and_an_instance_that_answers_nobody_is_restored_again()
    {
        var report = await Run(RestoreBesideAPeerGoneBack(answering: false), null);
        Assert.False(report.Failed, "Seed 100366's shape must be clean: " + report.Summary());
        Assert.True(report.Coverage[Oracle.RestoredAgainKey] > 0, "the restore was not made again");
    }

    /// <summary>Seed 100366, no wider: where another instance of the peer answers, the restore is replayed from it and not made again.</summary>
    [Fact]
    public async Task A_restore_in_maintenance_beside_a_peer_gone_back_and_an_older_instance_that_answers_is_restored_again()
    {
        // Decision 146 (1): the instance that answers is an older one of the peer, and gives no mark. Until that decision its answer opened the restore, and none was made again.
        var report = await Run(RestoreBesideAPeerGoneBack(answering: true), null);
        Assert.False(report.Failed, "The history must be clean: " + report.Summary());
        Assert.True(report.Coverage[Oracle.RestoredAgainKey] > 0, "the restore was not made again");
    }

    /// <summary>Both worlds planted alike, every comparison but the ledger's.</summary>
    private async Task<RunReport> RunPlantedAlike(History history, Func<ISimulation, PlantedWorld>? plant)
    {
        var report = await Oracle.Run(history, new OracleOptions
        {
            MaxFindings = 50,
            Plant = plant is null ? null : (_, inner) => plant(inner),
            Comparisons = Comparisons.All & ~Comparisons.Ledger,
        });
        output.WriteLine(report.Summary());
        foreach (var finding in report.Findings)
        {
            output.WriteLine(finding.ToString());
        }

        return report;
    }

    private static History Fixed(string name) => FixedSeedRuns.Histories.Single(h => h.Name == name).History;

    /// <summary>
    /// Decision 98 (seed 101,234): the convergence point replays A's restore from the instance of B it does not know as older, and
    /// it opens (counted). With A#2 shown knowing no current incarnation of B, the point takes B's newest instance by number again,
    /// an older one, and the restore left replaying is reported in both worlds.
    /// </summary>
    [Fact]
    public async Task A_replay_from_the_peers_current_instance_opens_the_restore_and_without_it_the_restore_left_replaying_is_reported()
    {
        var history = Fixed("s101234-replay-from-the-current-instance-not-the-newest-numbered");
        var clean = await RunPlantedAlike(history, null);
        Assert.False(clean.Failed, clean.Summary());
        Assert.True(clean.Coverage[Oracle.CurrentChosenOverAnOlderKey] > 0, "the replay did not pass over the older instance");

        var planted = await RunPlantedAlike(history, inner => new PlantedWorld(inner)
        {
            Replication = (site, state) => site != new SiteRef("A", 2) ? state : state with
            {
                Incarnations = new ValueList<KnownIncarnation>([.. state.Incarnations.Where(i => i.Site == state.Site || !i.IsCurrent)]),
            },
        });
        Assert.Contains(planted.Findings, f => f.Comparison == "invariant" && f.Signature.Contains("a restore left replaying", StringComparison.Ordinal));
        Assert.Equal(0, planted.Coverage[Oracle.CurrentChosenOverAnOlderKey]);
    }

    /// <summary>
    /// I-6 and I-10 (seed 101,429): A's newest, open isolated beside B gone back, is restored again degraded (counted), and nothing
    /// is held at rest. With it shown open, the point leaves it as it is, and what it holds as unknown is reported in both worlds.
    /// </summary>
    [Fact]
    public async Task An_isolated_restore_beside_a_peer_gone_back_is_restored_again_and_without_it_what_it_holds_is_reported()
    {
        var history = Fixed("s101429-isolated-restore-beside-a-peer-gone-back");
        var clean = await RunPlantedAlike(history, null);
        Assert.False(clean.Failed, clean.Summary());
        Assert.True(clean.Coverage[Oracle.RestoredAgainIsolatedKey] > 0, "the isolated restore was not made again");

        var planted = await RunPlantedAlike(history, inner => new PlantedWorld(inner)
        {
            Replication = (_, state) => state.Mode != SiteMode.OpenIsolated ? state : state with { Mode = SiteMode.Open },
        });
        Assert.Contains(planted.Findings, f => f.Comparison == "invariant" && f.Signature.Contains("buffered at rest", StringComparison.Ordinal));
        Assert.Equal(0, planted.Coverage[Oracle.RestoredAgainIsolatedKey]);
    }

    /// <summary>I-1: a world whose second site is initialised by itself has an administrator of each site, and a planted world names the same ones.</summary>
    [Theory]
    [InlineData(Implementation.Product)]
    [InlineData(Implementation.Model)]
    public async Task A_planted_world_names_the_administrator_of_each_site(Implementation implementation)
    {
        var spec = WorldRun.SpecFor(new History(1UL, false, [])) with { SecondSiteInitialised = true };
        await using var world = await WorldRun.FactoryFor(implementation).CreateAsync(spec, TestContext.Current.CancellationToken);
        ISimulation planted = new PlantedWorld(world);
        var (first, second) = (new SiteRef("A", 1), new SiteRef("B", 1));
        Assert.Equal(world.Administrator, planted.AdministratorOf(first));
        Assert.Equal(world.AdministratorOf(second), planted.AdministratorOf(second));
        Assert.NotEqual(planted.AdministratorOf(first), planted.AdministratorOf(second));
    }

    /// <summary>Decisions 57 and 98: seed 100,091 reduced (the fixed history), two restores waiting on each other beside an older B#1.</summary>
    private static History TwoRestoresBesideAnOlderPeer() =>
        FixedSeedRuns.Histories.Single(h => h.Name == "s100091-two-restores-beside-an-older-peer-instance").History;

    /// <summary>What is excused in that history while the model is ahead of the product. Taken out by: decision 122, part B, step 2b.</summary>
    private static IReadOnlyList<KnownDisagreement> ExcusedBesideAnOlderPeer => FixedSeedRuns.ExcusesOf("s100091-two-restores-beside-an-older-peer-instance");

    /// <summary>Decision 98: an older instance of the peer that A#2 knows as older is no way out of decision 57's limit; counted.</summary>
    [Fact]
    public async Task Two_restores_waiting_on_each_other_beside_an_instance_known_as_an_older_one_of_the_peer_are_excused_and_counted()
    {
        var report = await Run(TwoRestoresBesideAnOlderPeer(), null, ExcusedBesideAnOlderPeer);
        Assert.False(report.Failed, "Seed 100091's shape must be excused: " + report.Summary());
        Assert.True(report.Coverage[Oracle.Decision57BesideOlderKey] > 0, "the excuse beside an older instance was not counted");
    }

    /// <summary>
    /// Decision 98, no wider: the model's A#2 shown knowing no current incarnation of B, so that B#1, which answers and holds what
    /// its mark needs, is not known as older: a way out, and A#2 left replaying is still reported.
    /// </summary>
    [Fact]
    public Task Two_restores_waiting_on_each_other_beside_an_instance_not_known_as_older_are_still_reported() =>
        AssertReported(TwoRestoresBesideAnOlderPeer(), new Plant
        {
            Armed = true,
            Replication = (site, state) => site != new SiteRef("A", 2) ? state : state with
            {
                Incarnations = new ValueList<KnownIncarnation>([.. state.Incarnations.Where(i => i.Site == state.Site || !i.IsCurrent)]),
            },
        },
            "invariant", "Model a restore left replaying", ExcusedBesideAnOlderPeer);

    /// <summary>
    /// Round eighteen, part twelve (ruling F-8): seed 1970 reduced. An export of A; a convergence point; B seeded from it
    /// (B#2, its clock 120 s ahead); a backup of A restored as A#2, rejoining, stopped before its replay; B seeded again from
    /// the same export (B#3), adopting at the same HLC, B#2 stopped; a convergence point. A#2's request names B#2's
    /// incarnation, the higher of the tie, as B's current, so B#3 fences itself (I-8); only the stopped B#2 holds what A#2's
    /// mark needs. <paramref name="startHolder"/> starts B#2 before the last convergence point.
    /// </summary>
    private static History RetiredPeerWhoseCurrentNoneHolds(bool startHolder = false) => new(1970UL, true,
    [
        new ExportSeedStep(84, "A", "e84"),
        new ConvergeStep(103),
        new SeedSiteStep(118, "e84", "B", false, 120),
        new TakeBackupStep(121, "A", "b121"),
        new RestoreBackupStep(126, "b121", true, true, true, false, null),
        new SeedSiteStep(158, "e84", "B", true, null),
        .. (startHolder ? new Step[] { new StartInstanceStep(160, "B#2") } : []),
        new ConvergeStep(162),
    ]);

    /// <summary>Ruling F-8: seed 1970's shape is excused at the convergence point and counted.</summary>
    [Fact]
    public async Task A_restore_left_replaying_whose_peers_current_incarnation_no_running_instance_holds_is_excused()
    {
        var report = await Run(RetiredPeerWhoseCurrentNoneHolds(), null);
        Assert.False(report.Failed, "Seed 1970's shape must be excused: " + report.Summary());
        Assert.True(report.Coverage[Oracle.RetiredPeerHolderGoneKey] > 0, "the excuse was not counted");
    }

    /// <summary>Ruling F-8: the same shape with the holder started before the convergence point completes, and counts nothing.</summary>
    [Fact]
    public async Task The_same_restore_with_its_holder_started_completes_and_counts_nothing()
    {
        var report = await Run(RetiredPeerWhoseCurrentNoneHolds(startHolder: true), null);
        Assert.False(report.Failed, "With the holder started the history must run clean: " + report.Summary());
        Assert.Equal(0, report.Coverage[Oracle.RetiredPeerHolderGoneKey]);
    }

    /// <summary>Ruling F-8, no wider: the model's newest B shown not retired, A#2 left replaying beside it is still reported.</summary>
    [Fact]
    public Task A_restore_left_replaying_beside_a_newest_peer_instance_not_retired_is_still_reported() =>
        AssertReported(RetiredPeerWhoseCurrentNoneHolds(), new Plant
        {
            Armed = true,
            Replication = (site, state) => site == new SiteRef("B", 3) && state.ReadOnly is ReadOnlyReason.IncarnationRetired ? state with { ReadOnly = null } : state,
        },
            "invariant", "Model a restore left replaying");

    /// <summary>
    /// Ruling F-8, no wider: the model's stopped B#2, which holds what A#2's mark needs, shown running and open under another
    /// incarnation (so the current incarnation is still no running instance's): an open holder in reach, and A#2 left
    /// replaying beside it is still reported though the newest instance of B is retired.
    /// </summary>
    [Fact]
    public Task A_restore_left_replaying_beside_an_open_holder_in_reach_is_still_reported_though_the_newest_peer_is_retired() =>
        AssertReported(RetiredPeerWhoseCurrentNoneHolds(), new Plant
        {
            Armed = true,
            Replication = (site, state) => site == new SiteRef("B", 2) && state.Mode == SiteMode.Stopped ? state with { Mode = SiteMode.Open, CurrentIncarnation = ElsewhereIncarnation } : state,
        },
            "invariant", "Model a restore left replaying");

    /// <summary>
    /// Round eighteen, part thirteen (ruling F-9): seed 2631 reduced. A page written at A three hours ahead; B pulls it and
    /// holds it for skew; a copy forged at the logical counter's top; a backup of B restored rejoining as B#2, which replays
    /// from A and holds what its mark still needs of A's stream for skew; each acceptance of the skew there is refused because
    /// the logical counter cannot stamp (T-5), and its wall clock does not move.
    /// </summary>
    private static History ReplayHeldForTheCounter() => new(2631UL, false,
    [
        new CreateProjectStep(2, "A", "p2", "ops"),
        new ConvergeStep(120),
        new ClockChangeStep(121, "A", "Elapse", 10800, false, 0),
        new CreatePageStep(127, "A", "g127", "r127", "p2", null, "shape 127"),
        new PullStep(128, "B", "A", "Through", ["c127.0"], 0, 0L, null, false, null),
        new ForgeStep(129, "B", "c127.0", "MaximalCounter"),
        new TakeBackupStep(136, "B", "b136"),
        new RestoreBackupStep(138, "b136", true, false, false, true, null),
        new ConvergeStep(143),
    ]);

    private static readonly SiteRef RestoredB = new("B", 2);

    /// <summary>Ruling F-9: seed 2631's shape is excused at the convergence point and counted.</summary>
    [Fact]
    public async Task A_restore_left_replaying_whose_mark_needs_only_what_it_holds_for_skew_under_the_counter_is_excused()
    {
        var report = await Run(ReplayHeldForTheCounter(), null);
        Assert.False(report.Failed, "Seed 2631's shape must be excused: " + report.Summary());
        Assert.True(report.Coverage[Oracle.ReplayHeldForCounterKey] > 0, "the excuse was not counted");
    }

    /// <summary>Decision 102 (3), D-10: seed 101,109's shape is excused at the convergence point and counted.</summary>
    [Fact]
    public async Task A_restore_left_replaying_whose_mark_needs_only_changes_waiting_for_lost_dependencies_is_excused()
    {
        var history = FixedSeedRuns.Histories.Single(h => h.Name == "s101109-restore-held-by-lost-history").History;
        var report = await Run(history, null);
        Assert.False(report.Failed, "Seed 101,109's shape must be excused: " + report.Summary());
        Assert.True(report.Coverage[Oracle.ReplayHeldForLostDependencyKey] > 0, "the excuse was not counted");
    }

    /// <summary>
    /// Decision 102 (3), no wider: the dependency present somewhere in reach. The model's A#3 shown waiting, in each buffered
    /// change, for an entity that B holds applied (the first one its log shows applied) is reported again.
    /// </summary>
    [Fact]
    public Task A_restore_left_replaying_whose_missing_dependency_an_instance_in_reach_holds_is_still_reported()
    {
        EntityRef? held = null;
        return AssertReported(FixedSeedRuns.Histories.Single(h => h.Name == "s101109-restore-held-by-lost-history").History, new Plant
        {
            Armed = true,
            Log = (site, log) =>
            {
                if (site.Name == "B" && held is null && log.Changes.FirstOrDefault(r => r.Disposition is { Kind: DispositionKind.Applied }) is { } row)
                {
                    held = new EntityRef(row.Envelope.EntityType, row.Envelope.EntityId);
                }

                return log;
            },
            Replication = (site, state) => site == new SiteRef("A", 3) && held is { } entity && state.RestoreStep == RestoreStep.Replaying
                ? state with
                {
                    Buffer = new ValueList<BufferEntry>([.. state.Buffer.Select(b => b.Reason is BufferReason.MissingDependencies
                        ? b with { MissingDependencies = new ValueSet<EntityRef>([entity]) } : b)]),
                }
                : state,
        },
            "invariant", "Model a restore left replaying");
    }

    /// <summary>
    /// Decision 106 (I-7, C-145): a seed kept closed over changes its exporter holds waiting too is a finding in the world it
    /// happens in, whatever the other world does: the model's A#3, which opened so, shown still replaying.
    /// </summary>
    [Fact]
    public Task A_seed_left_replaying_over_changes_its_exporter_holds_waiting_too_is_reported() =>
        AssertReported(SeedOpensOverLostHistory(), new Plant { Armed = true, Replication = (site, state) => KeptClosed(site, state) },
            "invariant", "Model a restore left replaying");

    /// <summary>Decision 106, no wider (C-147): the same seed, its exporter shown holding the changes for skew, may not open and is excused.</summary>
    [Fact]
    public async Task A_seed_left_replaying_over_a_change_its_exporter_holds_for_skew_is_excused()
    {
        var report = await Run(SeedOpensOverLostHistory(), new Plant
        {
            Armed = true,
            Replication = (site, state) => site.Name == "B" ? state with
            {
                Buffer = new ValueList<BufferEntry>([.. state.Buffer.Select(b => b with { Reason = BufferReason.ClockSkew })]),
            } : KeptClosed(site, state),
        });
        Assert.DoesNotContain(report.Findings, f => f.Signature.StartsWith("Model a restore left replaying", StringComparison.Ordinal));

        // The model's own counts are not in the report: that the check ran over the planted model is shown by what it says of B.
        Assert.Contains(report.Findings, f => f.Signature.StartsWith("Model buffered at rest for ClockSkew", StringComparison.Ordinal));
    }

    private static History SeedOpensOverLostHistory() =>
        FixedSeedRuns.Histories.Single(h => h.Name == "s101109-seed-opens-over-lost-history").History;

    private static ReplicationState KeptClosed(SiteRef site, ReplicationState state) =>
        site == new SiteRef("A", 3) && state.Mode == SiteMode.Open && state.Buffer.Count > 0
            ? state with { Mode = SiteMode.Maintenance, RestoreStep = RestoreStep.Replaying, ReadOnly = ReadOnlyReason.Maintenance }
            : state;

    /// <summary>
    /// Ruling F-9, no wider: the model's B#2 shown with a mark one above what it has received of a stream, which no buffer
    /// holds, is still reported.
    /// </summary>
    [Fact]
    public Task A_restore_left_replaying_whose_mark_needs_what_it_has_not_received_is_still_reported() =>
        AssertReported(ReplayHeldForTheCounter(), new Plant
        {
            Armed = true,
            Replication = (site, state) => site == RestoredB && state.RestoreStep == RestoreStep.Replaying
                ? state with { HighWaterMark = new ValueMap<OriginStream, Sequence>(state.HighWaterMark.Select(m => state.Cursors.TryGetValue(m.Key, out var c) && c.Applied < m.Value ? KeyValuePair.Create(m.Key, new Sequence(m.Value.Value + 1)) : m)) }
                : state,
        },
            "invariant", "Model a restore left replaying");

    /// <summary>
    /// Ruling F-9, no wider: the model's B#2 shown holding the lowest change its mark needs as unknown rather than for skew is
    /// still reported.
    /// </summary>
    [Fact]
    public Task A_restore_left_replaying_whose_mark_needs_a_change_held_for_another_reason_is_still_reported() =>
        AssertReported(ReplayHeldForTheCounter(), new Plant
        {
            Armed = true,
            Replication = (site, state) =>
            {
                if (site != RestoredB || state.RestoreStep != RestoreStep.Replaying)
                {
                    return state;
                }

                var lowest = state.Buffer.Where(b => b.Reason is BufferReason.ClockSkew).OrderBy(b => b.Change.Coordinates).FirstOrDefault();
                return lowest is null ? state : state with { Buffer = new ValueList<BufferEntry>(state.Buffer.Select(b => b == lowest ? b with { Reason = BufferReason.UnknownOperation } : b)) };
            },
        },
            "invariant", "Model a restore left replaying");

    /// <summary>
    /// Ruling F-9, no wider: the model's acceptances of the skew at B#2 shown refused for maintenance rather than for the
    /// logical counter; the restore left replaying is still reported.
    /// </summary>
    [Fact]
    public Task A_restore_left_replaying_whose_acceptance_was_refused_for_another_reason_is_still_reported() =>
        AssertReported(ReplayHeldForTheCounter(), new Plant
        {
            Armed = true,
            Outcome = (action, result) => action is AcceptSkew { Site: var site } && site == RestoredB
                && result is WriteOutcome<Done> { Refusal: { ReadOnlyReason: ReadOnlyReason.LogicalCounterExhausted } refusal } refused
                ? refused with { Refusal = refusal with { ReadOnlyReason = ReadOnlyReason.Maintenance } }
                : result,
        },
            "invariant", "Model a restore left replaying");

    /// <summary>
    /// Ruling F-9, no wider: the model's B#2 shown with its wall clock a second later in every reading after each refusal but
    /// the one the world takes as the refusal's own; the restore left replaying is still reported.
    /// </summary>
    [Fact]
    public Task A_restore_left_replaying_whose_wall_clock_has_moved_since_the_refusal_is_still_reported()
    {
        var refused = false;
        var refusalReading = false;
        return AssertReported(ReplayHeldForTheCounter(), new Plant
        {
            Armed = true,
            Outcome = (action, result) =>
            {
                if (action is AcceptSkew { Site: var site } && site == RestoredB && result is WriteOutcome<Done> { Refusal.ReadOnlyReason: ReadOnlyReason.LogicalCounterExhausted })
                {
                    refused = true;
                    refusalReading = true;
                }

                return result;
            },
            Replication = (site, state) =>
            {
                if (site != RestoredB || !refused)
                {
                    return state;
                }

                if (refusalReading)
                {
                    refusalReading = false;
                    return state;
                }

                return state with { Clocks = state.Clocks with { WallClock = state.Clocks.WallClock.AddSeconds(1) } };
            },
        },
            "invariant", "Model a restore left replaying");
    }

    /// <summary>
    /// Round eighteen, part thirteen c (ruling F-10): seed 2718 reduced. A backup of A restored isolated over A as A#2 and
    /// left open so, the sites never registered; 91 days pass and A#2 prunes its own stream with no peer to wait for (K-4); the
    /// same backup restored rejoining beside it as A#3; a convergence point. A#2's enable adopts an incarnation above A#3's, which fences A#3 as retired;
    /// B meets pruned history and is seeded. Before the ruling the seed was exported from A#3, the newest, which lacks
    /// what A#2 holds.
    /// Since decision 98 an isolated restore whose rows hold no row of its peer waits for it (K-4) and prunes nothing, so the
    /// rows hold B deregistered (11), A#2 prunes with no peer to wait for, and then registers B again (25); A#3 asks nothing of B, so
    /// it registers B too and B hears of A#3 (37, 38) before A#2 is enabled at the convergence point and adopts afresh above it.
    /// Step 17 was an enabling, which K-2 refuses at a restore that has adopted and waits; the simulator replayed it all the same. A completion opens A#2 isolated now.
    /// </summary>
    private static History SeedBesideARetiredNewest() => new(2718UL, false,
    [
        new ConfigurePeerStep(11, "A", "B", PeerAction.Deregister),
        new TakeBackupStep(12, "A", "b12"),
        new RestoreBackupStep(16, "b12", false, true, true, false, null),
        new CompleteRestoreStep(17, "A"),
        new ClockChangeStep(20, null, "Elapse", 7862400, false, 0),
        new RunJobStep(24, "A", SiteJob.ChangeLogPruning),
        // K-4: B never pulled, so it acknowledged nothing: the 7 changes of A's start with the deregistration (8), and the 2 A#2 wrote, all pruned at 24.
        new ConfigurePeerStep(25, "A", "B", PeerAction.Register) { PrunedChanges = 10 },
        new RestoreBackupStep(36, "b12", true, false, false, false, null),
        new ConfigurePeerStep(37, "A", "B", PeerAction.Register),
        new PullStep(38, "B", "A", "Everything", [], 0, 0L, null, false, null),
        new ConvergeStep(70),
    ]);

    /// <summary>Ruling F-10: seed 2718's shape is seeded from the instance that answers and is not retired, comes to rest agreeing, and is counted.</summary>
    [Fact]
    public async Task A_site_is_seeded_from_its_peers_instance_that_answers_and_is_not_retired()
    {
        var report = await Run(SeedBesideARetiredNewest(), null);
        Assert.False(report.Failed, "Seed 2718's shape must come to rest with the sites agreeing: " + report.Summary());
        Assert.True(report.Coverage[Oracle.SeedFromOtherThanNewestKey] > 0, "the choice was not counted");
        Assert.True(report.ModelCoverage[Oracle.SeedFromOtherThanNewestKey] > 0, "the model's choice was not counted");
    }

    /// <summary>
    /// Ruling F-10, as before where there is none: the model's A#2 shown fenced as retired once B has met pruned history, so
    /// that no instance of A answers unfenced; the model's world seeds B from the newest instance, as before the ruling,
    /// and counts nothing, while the product's world, unplanted, seeds from A#2 and counts it.
    /// </summary>
    [Fact]
    public async Task With_no_instance_of_the_peer_that_answers_unfenced_a_site_is_seeded_from_the_newest_as_before()
    {
        var pruned = false;
        var report = await Run(SeedBesideARetiredNewest(), new Plant
        {
            Armed = true,
            Report = (site, report) =>
            {
                pruned |= site.Name == "B" && report.Alerts.Any(a => a.IsActive && a.Kind == AlertKind.PrunedHistory);
                return report;
            },
            Replication = (site, state) => pruned && site == new SiteRef("A", 2) ? state with { ReadOnly = ReadOnlyReason.IncarnationRetired } : state,
        });
        Assert.True(pruned, "B never met pruned history");
        Assert.Equal(0, report.ModelCoverage[Oracle.SeedFromOtherThanNewestKey]);
        Assert.True(report.Coverage[Oracle.SeedFromOtherThanNewestKey] > 0, "the product's choice was not counted");
    }

    /// <summary>
    /// Round eighteen, part fourteen b (ruling F-11): seed 3454 reduced. The 1466 shape (two generations of r33 tied on
    /// configuration identifier), then a revision r44 that supersedes r33; 91 days later a chunk collection at A, where both
    /// worlds collect both generations of the source no longer current (G-6).
    /// </summary>
    private static History CollectionOfATiedSourceNoLongerCurrent() => new(3454UL, false,
    [
        new CreateProjectStep(2, "A", "p2", "ops"),
        new CreateChunkingConfigurationStep(4, "A", "k4", 0),
        new CreatePageStep(33, "A", "g33", "r33", "p2", null, "shape 33"),
        new PublishGenerationStep(35, "A", "n35", "r33", "g33", 1, 1, "k4", ["chunk one", "chunk two"]),
        new CreateChunkingConfigurationStep(36, "A", "k36", 2),
        new SettleStep(37, 20),
        new PublishGenerationStep(38, "B", "n38", "r33", "g33", 1, 1, "k36", ["chunk one", "chunk four"]),
        new AddRevisionStep(44, "A", "r44", "g33", "r33", [], false, "edit 44"),
        new SettleStep(85, 20),
        new ClockChangeStep(97, null, "Elapse", 7862400L, false, 0L),
        new RunJobStep(98, "A", SiteJob.ChunkCollection),
    ]);

    /// <summary>Ruling F-11: the collection of a tied generation of a source no longer current is not reported.</summary>
    [Fact]
    public async Task The_collection_of_a_tied_generation_of_a_source_no_longer_current_is_not_reported()
    {
        var report = await Run(CollectionOfATiedSourceNoLongerCurrent(), null);
        Assert.False(report.Failed, "Seed 3454's shape must be clean: " + report.Summary());
    }

    /// <summary>
    /// Ruling F-11, no wider: the same history with the model's projections shown, once its chunk collection has run,
    /// holding every source current; its collection of the generation its own P-8 names lexically active is reported, as
    /// at a current source.
    /// </summary>
    [Fact]
    public Task The_collection_of_a_tied_generation_of_a_source_shown_current_is_still_reported()
    {
        var collected = false;
        return AssertReported(CollectionOfATiedSourceNoLongerCurrent(), new Plant
        {
            Armed = true,
            Outcome = (action, result) =>
            {
                collected |= result is JobReport { Job: SiteJob.ChunkCollection };
                return result;
            },
            State = (site, state) => !collected ? state : state with
            {
                Projections = state.Projections with
                {
                    Sources = new ValueMap<EntityId, SourceProjection>(state.Projections.Sources.Select(s => KeyValuePair.Create(s.Key, s.Value with { IsCurrent = true }))),
                },
            },
        },
            "invariant", "Model collected the generation its own P-8 names lexically active");
    }

    /// <summary>
    /// Round eighteen, part fourteen b (ruling F-12): seed 3393 reduced. A runs removal version 2 for pages and expunges a
    /// page; B is backed up and writes; 91 days pass and A prunes; the backup is restored rejoining, degraded, as B#2,
    /// which meets pruned history and holds A's purge as unknown; a backup of B restored isolated beside it; a convergence
    /// point, which seeds B's newest instance and never reaches B#2.
    /// </summary>
    private static History UnknownAtAnOlderInstanceStoppedAtPrunedHistory() => new(3393UL, true,
    [
        new CreateProjectStep(2, "A", "p2", "ops"),
        new SetBuildStep(4, "A", "Removal:Page:2"),
        new CreatePageStep(25, "A", "g25", "r25", "p2", null, "shape 25"),
        new ExpungeStep(29, "A", ["g25"]),
        new SettleStep(43, 20),
        new CreateProjectStep(44, "B", "p44", "dev"),
        new TakeBackupStep(54, "B", "b54"),
        new CreatePageStep(56, "B", "g56", "r56", "p44", null, "after the backup 56"),
        new SettleStep(57, 20),
        new ClockChangeStep(62, null, "Elapse", 7862400L, false, 0L),
        new RunJobStep(71, "A", SiteJob.ChangeLogPruning),
        new RestoreBackupStep(77, "b54", true, false, false, true, 120L),
        new TakeBackupStep(100, "B", "b100"),
        new RestoreBackupStep(102, "b100", false, false, false, true, null),
        new ConvergeStep(146),
    ]);

    private static readonly SiteRef OlderB = new("B", 2);

    /// <summary>Ruling F-12: seed 3393's shape is left out at rest and counted.</summary>
    [Fact]
    public async Task An_unknown_operation_held_by_an_older_instance_stopped_at_pruned_history_is_left_out()
    {
        var report = await Run(UnknownAtAnOlderInstanceStoppedAtPrunedHistory(), null);
        Assert.False(report.Failed, "Seed 3393's shape must be clean: " + report.Summary());
        Assert.True(report.Coverage[Oracle.UnknownAtOlderPrunedKey] > 0, "the exclusion was not counted");
    }

    /// <summary>Ruling F-12, no wider: the model's B#2 shown replaying rather than stopped at pruned history is still reported.</summary>
    [Fact]
    public Task An_unknown_operation_held_by_an_older_instance_not_stopped_at_pruned_history_is_still_reported() =>
        AssertReported(UnknownAtAnOlderInstanceStoppedAtPrunedHistory(), new Plant
        {
            Armed = true,
            Replication = (site, state) => site == OlderB && state.RestoreStep == RestoreStep.PrunedHistory ? state with { RestoreStep = RestoreStep.Replaying } : state,
        },
            "invariant", "Model buffered at rest for UnknownOperation");

    /// <summary>
    /// Ruling F-12, no wider: the model's newest instance of B shown holding what B#2 holds as unknown; the newest is still
    /// reported.
    /// </summary>
    [Fact]
    public Task An_unknown_operation_held_by_the_newest_instance_is_still_reported()
    {
        var held = ValueList<BufferEntry>.Empty;
        return AssertReported(UnknownAtAnOlderInstanceStoppedAtPrunedHistory(), new Plant
        {
            Armed = true,
            Replication = (site, state) =>
            {
                if (site == OlderB)
                {
                    held = new ValueList<BufferEntry>(state.Buffer.Where(b => b.Reason is BufferReason.UnknownOperation));
                    return state;
                }

                return site == new SiteRef("B", 4) && held.Count > 0 && state.Buffer.Count == 0 ? state with { Buffer = held } : state;
            },
        },
            "invariant", "Model buffered at rest for UnknownOperation");
    }

    /// <summary>
    /// Round eighteen, part fourteen b (ruling F-13): seed 3755 reduced. B restarts two hours ahead; a backup of A restored
    /// over A, rejoining, stopped before the replay; a conversation at B; A's wall clock jumps 61 seconds; a convergence
    /// point. A#2 shows read-only maintenance, not a jumped clock, at the first put-right pass; before the ruling the clocks
    /// were then set to its jumped time, the replay corroborated it there, and once open it refused every acceptance of
    /// B's skew for the jump, holding B's conversation at rest.
    /// </summary>
    private static History JumpedClockInMaintenance() => new(3755UL, true,
    [
        new ClockChangeStep(5, "B", "Restart", 7200L, false, 0L),
        new TakeBackupStep(12, "A", "b12"),
        new RestoreBackupStep(17, "b12", true, true, true, false, null),
        new CreateConversationStep(69, "B", "c69", ConversationKind.Documents, null),
        new ClockChangeStep(70, "A", "Jump", 61L, false, 0L),
        new ConvergeStep(74),
    ]);

    /// <summary>Ruling F-13: seed 3755's shape has A#2's clock put right in maintenance, comes to rest agreeing, and is counted.</summary>
    [Fact]
    public async Task A_jumped_clock_at_an_instance_in_maintenance_is_put_right_at_a_convergence_point()
    {
        var report = await Run(JumpedClockInMaintenance(), null);
        Assert.False(report.Failed, "Seed 3755's shape must come to rest with the sites agreeing: " + report.Summary());
        Assert.True(report.Coverage[Oracle.PutRightInMaintenanceKey] > 0, "the put-right was not counted");
        Assert.True(report.ModelCoverage[Oracle.PutRightInMaintenanceKey] > 0, "the model's put-right was not counted");
    }

    /// <summary>
    /// Seed 102,598 reduced (T-5; the ruling after decision 103). A's wall clock jumps 90 seconds; B reboots 90 seconds ahead and
    /// is seeded from A; B's clock in A's pull corroborates A's jumped time, which T-5 lets move the corroborated reading and
    /// not the second reference; B expunges a page. Before the ruling the convergence point put A's clock right from that
    /// reading, to the jumped time: A stayed refusing writes, could not register B again, and never had the expunge.
    /// </summary>
    private static History JumpedClockCorroboratedByItsPeer() => new(102598UL, false,
    [
        new CreateProjectStep(2, "A", "p2", "ops"),
        new ClockChangeStep(8, "B", "Reboot", 0L, true, 90L),
        new ClockChangeStep(15, "A", "Jump", 90L, false, 0L),
        new ExportSeedStep(37, "A", "e37"),
        new SeedSiteStep(38, "e37", "B", false, null),
        new CreatePageStep(49, "B", "g49", "r49", "p2", null, "shape 49"),
        new PullStep(55, "A", "B", "Everything", [], 0, 0L, null, false, null),
        new ExpungeStep(57, "B", ["g49"]),
        new ConvergeStep(58),
    ])
    { Unregistered = true };

    /// <summary>
    /// Seed 102,598: the put-right is what brings A to rest agreeing. The model's A shown refusing nothing for its clock, the
    /// convergence point leaves its clock as it is, and the sites are reported apart.
    /// </summary>
    [Fact]
    public async Task A_jumped_clock_left_as_it_is_is_reported()
    {
        await AssertReported(JumpedClockCorroboratedByItsPeer(), new Plant
        {
            Armed = true,
            Replication = (site, state) => site.Name == "A" && state.ReadOnly == ReadOnlyReason.ClockJumped ? state with { ReadOnly = null } : state,
        },
            "site-site", "Model sites differ");
    }

    /// <summary>
    /// Round eighteen, part fourteen b (ruling F-14): seed 3439's step 109 made small. B disables its peer A; A deregisters B;
    /// B's pull meets the refusal and fences B (K-4); A registers B again and writes a page; a convergence point. B cannot
    /// enable A while fenced, and a disabled peer is not pulled from in a settle, so before the ruling B never had the page.
    /// </summary>
    private static History FencedWithItsPeerDisabled() => new(3439UL, false,
    [
        new CreateProjectStep(2, "A", "p2", "ops"),
        new SettleStep(3, 20),
        new ConfigurePeerStep(4, "B", "A", PeerAction.Disable),
        new ConfigurePeerStep(5, "A", "B", PeerAction.Deregister),
        new PullStep(6, "B", "A", "Everything", [], 0, 0L, null, false, null),
        new ConfigurePeerStep(7, "A", "B", PeerAction.Register),
        new CreatePageStep(8, "A", "g8", "r8", "p2", null, "text 8"),
        new ConvergeStep(9),
    ]);

    /// <summary>Ruling F-14: a site fenced as deregistered with its peer disabled is pulled for explicitly, comes to rest agreeing, and is counted.</summary>
    [Fact]
    public async Task A_site_fenced_as_deregistered_whose_peer_is_disabled_is_pulled_for_and_enables_it()
    {
        var report = await Run(FencedWithItsPeerDisabled(), null);
        Assert.False(report.Failed, "The fenced site must come to rest agreeing: " + report.Summary());
        Assert.True(report.Coverage[Oracle.FencedWithPeerNotEnabledKey] > 0, "the pull was not counted");
        Assert.True(report.ModelCoverage[Oracle.FencedWithPeerNotEnabledKey] > 0, "the model's pull was not counted");
    }

    /// <summary>
    /// Ruling F-14, no wider: the model's B shown fenced for another reason (its clock jumped) rather than as deregistered;
    /// no explicit pull is made for it, and the site it leaves apart is reported.
    /// </summary>
    [Fact]
    public Task A_site_fenced_for_another_reason_with_its_peer_disabled_is_not_pulled_for() =>
        AssertReported(FencedWithItsPeerDisabled(), new Plant
        {
            Armed = true,
            Replication = (site, state) => site.Name == "B" && state.ReadOnly is ReadOnlyReason.DeregisteredByPeer ? state with { ReadOnly = ReadOnlyReason.ClockJumped } : state,
        },
            "site-site", "Model sites differ after settling");

    /// <summary>
    /// Round twenty (ruling F-15): seed 5025 reduced. A's page reaches B and is forged there at the largest logical counter;
    /// B runs a build that does not know a page's purge; A creates a page and expunges it; B pulls, and the purge waits as
    /// unknown; B is backed up and restored isolated beside itself, and B#2's adoption is refused for the exhausted counter; a
    /// convergence point, which sets the builds current and the clocks to the earliest, where B#2's completion is refused
    /// again for the counter and it keeps the purge.
    /// </summary>
    private static History UnknownHeldWhereTheCounterRefusedTheAdoption() => new(5025UL, true,
    [
        new CreateProjectStep(2, "A", "p2", "ops"),
        new CreatePageStep(67, "A", "g67", "r67", "p2", null, "shape 67"),
        new PullStep(68, "B", "A", "Through", ["c67.0"], 0, 0L, null, false, null),
        new ForgeStep(69, "B", "c67.0", "MaximalCounter"),
        new SetBuildStep(111, "B", "Unknown:Page.Purge"),
        new CreatePageStep(112, "A", "g112", "r112", "p2", null, "shape 112"),
        new ExpungeStep(115, "A", ["g112"]),
        new PullStep(116, "B", "A", "InOrder", ["c113.0", "c114.0", "c115.0"], 0, 0L, null, false, null),
        new TakeBackupStep(121, "B", "b121"),
        new RestoreBackupStep(123, "b121", false, false, false, true, null),
        new ConvergeStep(131),
    ]);

    /// <summary>The model's reports of B#2's adoption refused for the exhausted counter, each answered as <paramref name="answer"/> says.</summary>
    private static Plant CounterRefusalAnswered(Func<RestoreReport, RestoreReport> answer) => new()
    {
        Armed = true,
        Outcome = (action, result) => result is RestoreReport report && report.Instance == RestoredB
            && report.Refusal is { ReadOnlyReason: ReadOnlyReason.LogicalCounterExhausted } ? answer(report) : result,
    };

    /// <summary>Ruling F-15: seed 5025's shape is left out at rest and counted, in both worlds.</summary>
    [Fact]
    public async Task An_unknown_operation_held_by_an_instance_whose_adoption_the_counter_refused_is_left_out()
    {
        var report = await Run(UnknownHeldWhereTheCounterRefusedTheAdoption(), null);
        Assert.False(report.Failed, "Seed 5025's shape must be clean: " + report.Summary());
        Assert.True(report.Coverage[Oracle.UnknownHeldCounterRefusedKey] > 0, "the exclusion was not counted");
        Assert.True(report.ModelCoverage[Oracle.UnknownHeldCounterRefusedKey] > 0, "the model's exclusion was not counted");
    }

    /// <summary>Ruling F-15, no wider: the model's B#2 shown adopting where the counter refused it; what it holds as unknown is reported.</summary>
    [Fact]
    public Task An_unknown_operation_held_by_an_instance_shown_adopted_is_still_reported() =>
        AssertReported(UnknownHeldWhereTheCounterRefusedTheAdoption(),
            CounterRefusalAnswered(report => report with { Refusal = null, Incarnation = ElsewhereIncarnation }),
            "invariant", "Model buffered at rest for UnknownOperation");

    /// <summary>
    /// Ruling F-15, no wider: the model's B#2 shown not adopted for another reason than the exhausted counter (its time
    /// uncorroborated); what it holds as unknown is reported.
    /// </summary>
    [Fact]
    public Task An_unknown_operation_held_by_an_instance_not_adopted_for_another_reason_is_still_reported() =>
        AssertReported(UnknownHeldWhereTheCounterRefusedTheAdoption(),
            CounterRefusalAnswered(report => report with { Refusal = new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.ClockUncorroborated } }),
            "invariant", "Model buffered at rest for UnknownOperation");

    /// <summary>
    /// Round twenty (seed 4546 reduced, decision 83): A's page reaches B and is forged there at the largest logical counter;
    /// B is backed up and restored rejoining, beside, degraded, and B#2's adoption is refused for the exhausted counter; two
    /// hours later B's service restarts, and the start adopts.
    /// </summary>
    private static History AdoptedAtAStart() => new(4546UL, false,
    [
        new CreateProjectStep(2, "A", "p2", "ops"),
        new ClockChangeStep(17, "A", "Elapse", 61L, false, 0L),
        new CreatePageStep(66, "A", "g66", "r66", "p2", null, "shape 66"),
        new PullStep(67, "B", "A", "Through", ["c66.0"], 0, 0L, null, false, null),
        new ForgeStep(68, "B", "c66.0", "MaximalCounter"),
        new ClockChangeStep(70, null, "Elapse", 1L, false, 0L),
        new SettleStep(72, 20),
        new TakeBackupStep(89, "B", "b89"),
        new RestoreBackupStep(91, "b89", true, false, false, true, null),
        new ClockChangeStep(96, "B", "Restart", 7200L, false, 0L),
    ]);

    /// <summary>
    /// Round twenty: the world's record of adoption sees an adoption at a start of the service, so the instance is compared
    /// in full from then on and not under E11. The model's B#2, once it shows a current incarnation, shown a second ahead:
    /// the comparison of replication reports it at the restart. With the record set only from restore reports, E11 left
    /// out all but the instance's restore step and current incarnation, and this went unseen.
    /// </summary>
    [Fact]
    public async Task An_instance_adopted_at_a_start_is_compared_in_full()
    {
        var clean = await Run(AdoptedAtAStart(), null);
        Assert.False(clean.Failed, "Seed 4546's shape must be clean: " + clean.Summary());
        Assert.True(clean.Coverage[Oracle.AdoptedAtAStartKey] > 0, "the adoption at the start was not counted");
        Assert.True(clean.ModelCoverage[Oracle.AdoptedAtAStartKey] > 0, "the model's adoption at the start was not counted");
        var planted = await Run(AdoptedAtAStart(), new Plant
        {
            Armed = true,
            Replication = (site, state) => site == RestoredB && state.CurrentIncarnation != default ? state with { Clocks = state.Clocks with { WallClock = state.Clocks.WallClock.AddSeconds(1) } } : state,
        });
        Assert.Contains(planted.Findings, f => f.Comparison == "product-model" && f.Step == 96 && f.Signature.StartsWith("Replication differs at", StringComparison.Ordinal));
    }

    /// <summary>
    /// Round eighteen, part twelve (ruling F-7): seed 1973 reduced. A document at A; A restored beside itself as A#2 from a
    /// backup, rejoining, stopped before the replay; B deletes the document; a convergence point; a copy of B's delete forged at
    /// other coordinates to A#2, which applies it and stores a second delete record no stream holds; a convergence point.
    /// </summary>
    private static History ForgedCopyOfADelete() => new(1973UL, false,
    [
        new CreateProjectStep(2, "A", "p2", "ops"),
        new CreateDocumentStep(18, "A", "d18", "v18", "p2", "bytes 18"),
        new TakeBackupStep(24, "A", "b24"),
        new SettleStep(30, 20),
        new RestoreBackupStep(33, "b24", true, true, true, false, null),
        new DeleteStep(122, "B", "d18"),
        new ConvergeStep(128),
        new ForgeStep(129, "A#2", "c122.0", "Other"),
        new ConvergeStep(148),
    ]);

    /// <summary>
    /// Ruling F-7: a plant in the model's documents at <paramref name="name"/> once the forgery has been delivered, and the
    /// forgery's own delete record left as it is.
    /// </summary>
    private static Plant AfterTheForgery(string name, Func<DocumentView, DocumentView> change)
    {
        var forged = false;
        return new Plant
        {
            Armed = true,
            Outcome = (action, result) =>
            {
                forged |= action is DeliverForged;
                return result;
            },
            State = (site, state) => forged && site.Name == name && (name != "A" || site.Instance == 2)
                ? state with { Registers = state.Registers with { Documents = new ValueMap<EntityId, DocumentView>(state.Registers.Documents.Select(d => KeyValuePair.Create(d.Key, change(d.Value)))) } }
                : state,
        };
    }

    /// <summary>Ruling F-7: the delete record a forgery at other coordinates left at A#2 is not compared site against site, and is counted.</summary>
    [Fact]
    public async Task A_delete_record_at_the_coordinates_of_a_forgery_at_other_coordinates_is_not_compared_site_against_site()
    {
        var report = await Run(ForgedCopyOfADelete(), null);
        Assert.False(report.Failed, "Seed 1973's shape must be clean: " + report.Summary());
        Assert.True(report.Coverage[Oracle.ForgedDeletes] > 0, "the exclusion was not counted");
    }

    /// <summary>Ruling F-7, no wider: a delete record missing at one site that no forgery explains is still reported.</summary>
    [Fact]
    public async Task A_delete_record_missing_at_one_site_that_no_forgery_explains_is_still_reported()
    {
        var report = await Run(ForgedCopyOfADelete(), AfterTheForgery("B", d => d with { Deletes = ValueSet<ContentDeleteRecord>.Empty }));
        Assert.Contains(report.Findings, f => f.Comparison == "site-site" && f.Signature.StartsWith("Model sites differ after settling at Registers.Documents", StringComparison.Ordinal));
    }

    /// <summary>Ruling F-7, no wider: another register of the document that holds the forged delete record, differing, is still reported.</summary>
    [Fact]
    public async Task Another_register_of_a_document_holding_a_forged_delete_record_is_still_compared()
    {
        var report = await Run(ForgedCopyOfADelete(), AfterTheForgery("A", d => d with { Title = d.Title with { Value = d.Title.Value + " planted" } }));
        Assert.Contains(report.Findings, f => f.Comparison == "site-site" && f.Signature.StartsWith("Model sites differ after settling at Registers.Documents", StringComparison.Ordinal));
    }

    /// <summary>
    /// Round eighteen, part ten (ruling F-5): seed 1876 reduced. A page deleted at A and at B at the same HLC; A's delete wins
    /// the tie and was stored at day 0, B's arrived at day 91; retention at A at day 91 purges the page, as both worlds age
    /// from the winning delete.
    /// </summary>
    private static History TwoDeletesAtOneHlc() => new(1876UL, false,
    [
        new CreateProjectStep(2, "A", "p2", "ops"),
        new SettleStep(3, 20),
        new CreatePageStep(4, "B", "g4", "r4", "p2", null, "text 4"),
        new SettleStep(14, 20),
        new DeleteStep(21, "A", "g4"),
        new DeleteStep(26, "B", "g4"),
        new ClockChangeStep(27, null, "Elapse", 7862400L, false, 0L),
        new SettleStep(28, 20),
        new RunJobStep(30, "A", SiteJob.Retention),
    ]);

    /// <summary>Round eighteen, part ten (ruling F-5): the age check takes the latest delete by the order of the writes, not the row stored last.</summary>
    [Fact]
    public async Task A_purge_aged_from_the_latest_delete_by_the_order_of_the_writes_is_not_accused()
    {
        var report = await Run(TwoDeletesAtOneHlc(), null);
        Assert.False(report.Failed, "Seed 1876's shape must not be accused: " + report.Summary());
    }

    /// <summary>
    /// Round eighteen, part ten (ruling F-5): the same history with the model's log shown holding the latest delete (by the
    /// order of the writes) stored a day before the run, and the other delete of the page stored at day 0, old enough: the
    /// purge is accused.
    /// </summary>
    [Fact]
    public Task A_purge_before_the_minimum_age_of_the_latest_delete_is_accused_beside_an_older_delete() =>
        AssertReported(TwoDeletesAtOneHlc(), new Plant
        {
            Armed = true,
            Log = (site, log) =>
            {
                var deletes = log.Changes.Where(c => c.Envelope.Operation == OperationKind.Delete && c.Envelope.EntityType == EntityKind.Page).ToList();
                if (deletes.Count < 2)
                {
                    return log;
                }

                var latest = deletes.MaxBy(c => c.Envelope.Hlc)!;
                var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                return log with
                {
                    Changes = new ValueList<StoredChange>(log.Changes.Select(c => !deletes.Contains(c) ? c
                        : c == latest ? c with { StoredAt = start.AddDays(90), StoredRunTime = new RunningTime(TimeSpan.FromDays(90)) }
                        : c with { StoredAt = start, StoredRunTime = new RunningTime(TimeSpan.Zero) })),
                };
            },
        },
            "invariant", "Model X-3 retention purged before the minimum age");

    /// <summary>
    /// K-1, a site prunes beside a registered peer: B's first instance has pulled all but A's last label, B#2 is restored to rejoin and has pulled everything, and A knows both. A prunes (9) its
    /// own changes, those of B#1 and those of B#2 it holds, all acknowledged but the label (8), which B#2 has not pulled.
    /// </summary>
    private static History PrunedBesideAPeer() => new(8188UL, false,
    [
        new SettleStep(1, 20),
        new CreateLabelStep(2, "B", "l2", "of the first instance"),
        new TakeBackupStep(3, "B", "b3"),
        new RestoreBackupStep(4, "b3", true, false, true, false, null),
        new SettleStep(5, 20),
        new ClockChangeStep(6, null, "Elapse", 7862400L, false, 0L),
        new SettleStep(7, 20),
        new CreateLabelStep(8, "A", "l8", "not pulled"),
        new RunJobStep(9, "A", SiteJob.ChangeLogPruning),
        new ConvergeStep(10),
    ]);

    /// <summary>
    /// K-1: "A change row is pruned only when every peer has acknowledged it". No difference shows it where both sides prune too far alike, so the harness holds it itself (step 3 of decision
    /// 122's part A). Each plant takes one of the rule's conditions away from what the model's world shows, or adds a change to what it says it pruned; without a plant the same run is clean and
    /// judged in both worlds.
    /// </summary>
    [Theory]
    [InlineData("a change that the peer has not pulled")]
    [InlineData("the peer acknowledged less of the site's own stream")]
    [InlineData("the peer's cursor of its retired stream is below the fence")]
    [InlineData("a newer instance of the peer is known, which has not reported")]
    [InlineData("the site holds no row of the peer's site")]
    public async Task Pruning_planted_past_what_a_registered_peer_acknowledged_is_reported_by_the_invariant(string plant)
    {
        var clean = await Run(PrunedBesideAPeer(), null);
        Assert.False(clean.Failed, clean.Summary());
        Assert.True(clean.Coverage[Oracle.PrunedBesideAPeerKey] > 0 && clean.ModelCoverage[Oracle.PrunedBesideAPeerKey] > 0, "no pruning beside a registered peer was judged");

        var label = default(ChangeRef?);
        static ValueMap<OriginStream, Sequence> Less(ValueMap<OriginStream, Sequence> at, Func<OriginStream, bool> of) =>
            new(at.Select(kv => of(kv.Key) ? new KeyValuePair<OriginStream, Sequence>(kv.Key, new Sequence(kv.Value.Value - 1)) : kv));
        ReplicationState Shown(SiteRef site, ReplicationState state)
        {
            if (site.Name != "A" || state.Peers.FirstOrDefault() is not { } peer)
            {
                return state;
            }

            var current = state.Incarnations.FirstOrDefault(i => i.Site == peer.Peer && i.IsCurrent)?.Incarnation;
            return plant switch
            {
                "the peer acknowledged less of the site's own stream" =>
                    state with { Peers = new ValueList<PeerView>([peer with { AcknowledgedWatermarks = Less(peer.AcknowledgedWatermarks, s => s.Site == state.Site) }]) },
                "the peer's cursor of its retired stream is below the fence" =>
                    state with { Peers = new ValueList<PeerView>([peer with { AcknowledgedWatermarks = Less(peer.AcknowledgedWatermarks, s => s.Site == peer.Peer && s.Incarnation != current) }]) },
                "a newer instance of the peer is known, which has not reported" =>
                    state with
                    {
                        Incarnations = new ValueList<KnownIncarnation>(state.Incarnations.Select(i => i.Site == peer.Peer && i.IsCurrent ? i with { IsCurrent = false, Fence = new Sequence(1) } : i)
                            .Append(new KnownIncarnation(peer.Peer, ElsewhereIncarnation, true))),
                    },
                _ => state,
            };
        }

        var planted = await Run(PrunedBesideAPeer(), new Plant
        {
            Armed = true,
            Outcome = (action, result) =>
            {
                if (action is CreateLabel { Site.Name: "A" } && result is WriteOutcome<EntityRef> { Changes: var logged })
                {
                    label = logged.Last();
                }

                return plant == "a change that the peer has not pulled" && result is JobReport { Job: SiteJob.ChangeLogPruning, ChangesPruned: var pruned } job
                    ? job with { ChangesPruned = new ValueList<ChangeRef>([.. pruned, label!.Value]) } : result;
            },
            Replication = Shown,
            State = (site, state) => plant == "the site holds no row of the peer's site" && site.Name == "A"
                ? state with { Registers = state.Registers with { SiteRows = new(state.Registers.SiteRows.Where(row => row.Key != new SiteId(Guid.Parse("00000000-0000-0000-0000-000000000001")))) } } : state,
        });
        var found = Assert.Single(planted.Findings, f => f.Signature == "Model K-1 pruned what a registered peer had not acknowledged");
        Assert.Equal("invariant", found.Comparison);
    }

    /// <summary>
    /// K-1: "a restored site counts no acknowledgement its loaded rows record, and waits for the peer's next report". A's label is acknowledged when A is backed up; A#2, opened degraded with B out
    /// of reach, prunes what it holds of B's (9). Said to have pruned the label as well, it is accused.
    /// </summary>
    [Fact]
    public async Task Pruning_planted_on_what_a_restored_sites_loaded_rows_record_is_reported_by_the_invariant()
    {
        var history = new History(8189UL, false,
        [
            new SettleStep(1, 20),
            new CreateLabelStep(2, "A", "l2", "acknowledged before the backup"),
            new SettleStep(3, 20),
            new TakeBackupStep(4, "A", "b4"),
            new LinkStep(5, "A", "B", false),
            new RestoreBackupStep(6, "b4", true, false, true, true, null),
            new CompleteRestoreStep(7, "A"),
            new ClockChangeStep(8, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(9, "A", SiteJob.ChangeLogPruning),
            new LinkStep(10, "A", "B", true),
            new ConvergeStep(11),
        ]);
        var clean = await Run(history, null);
        Assert.False(clean.Failed, clean.Summary());
        Assert.True(clean.ModelCoverage[Oracle.PrunedBesideAPeerKey] > 0, "no pruning beside a registered peer was judged");

        var label = default(ChangeRef?);
        var planted = await Run(history, new Plant
        {
            Armed = true,
            Outcome = (action, result) =>
            {
                if (action is CreateLabel && result is WriteOutcome<EntityRef> { Changes: var logged })
                {
                    label = logged.Last();
                }

                return result is JobReport { Job: SiteJob.ChangeLogPruning, ChangesPruned: var pruned } job ? job with { ChangesPruned = new ValueList<ChangeRef>([.. pruned, label!.Value]) } : result;
            },
        });
        Assert.Contains(planted.Findings, f => f.Signature == "Model K-1 pruned what a registered peer had not acknowledged" && f.Detail.EndsWith("counts for nothing", StringComparison.Ordinal));
    }

    /// <summary>X-3, retention beside a registered peer: a page deleted at A itself, B has pulled the delete and is current, and A purges the page 91 days on (8).</summary>
    private static History PurgedBesideAPeer() => new(8190UL, false,
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        new CreatePageStep(2, "A", "g2", "r2", "p1", null, "text"),
        new SettleStep(3, 20),
        new DeleteStep(4, "A", "g2"),
        new SettleStep(5, 20),
        new ClockChangeStep(6, null, "Elapse", 7862400L, false, 0L),
        new SettleStep(7, 20),
        new RunJobStep(8, "A", SiteJob.Retention),
        new ConvergeStep(9),
    ]);

    /// <summary>
    /// X-3: "every peer's applied watermark has passed its latest delete record (K-4)". Where both sides purge alike without it no difference shows it, so the harness holds it itself. Each plant takes
    /// what shows that the peer has seen the delete away from what the model's world shows before the run; without a plant the same run is clean and judged in both worlds.
    /// </summary>
    [Theory]
    [InlineData("the peer acknowledged less of the site's own stream")]
    [InlineData("a newer instance of the peer is known, which has not reported")]
    [InlineData("the site holds no row of the peer's site")]
    public async Task A_purge_planted_past_what_a_registered_peer_acknowledged_is_reported_by_the_invariant(string plant)
    {
        var clean = await Run(PurgedBesideAPeer(), null);
        Assert.False(clean.Failed, clean.Summary());
        Assert.True(clean.Coverage[Oracle.PurgedBesideAPeerKey] == 1 && clean.ModelCoverage[Oracle.PurgedBesideAPeerKey] == 1, "the purge beside a registered peer was not judged");

        var planted = await Run(PurgedBesideAPeer(), new Plant
        {
            Armed = true,
            Replication = (site, state) => site.Name != "A" || state.Peers.FirstOrDefault() is not { } peer ? state : plant switch
            {
                "the peer acknowledged less of the site's own stream" =>
                    state with { Peers = new ValueList<PeerView>([peer with { AcknowledgedWatermarks = new(peer.AcknowledgedWatermarks.Where(w => w.Key.Site != state.Site)) }]) },
                "a newer instance of the peer is known, which has not reported" =>
                    state with
                    {
                        Incarnations = new ValueList<KnownIncarnation>(state.Incarnations.Select(i => i.Site == peer.Peer && i.IsCurrent ? i with { IsCurrent = false, Fence = new Sequence(1) } : i)
                            .Append(new KnownIncarnation(peer.Peer, ElsewhereIncarnation, true))),
                    },
                _ => state,
            },
            State = (site, state) => plant == "the site holds no row of the peer's site" && site.Name == "A"
                ? state with { Registers = state.Registers with { SiteRows = new(state.Registers.SiteRows.Where(row => row.Key != new SiteId(Guid.Parse("00000000-0000-0000-0000-000000000001")))) } } : state,
        });
        var found = Assert.Single(planted.Findings, f => f.Signature == "Model X-3 retention purged on a delete a registered peer had not acknowledged");
        Assert.Equal(("invariant", 8), (found.Comparison, found.Step));
    }

    /// <summary>
    /// X-3 (decision 166): "No applied watermark passes a delete record whose coordinates are no part of their stream as this site holds it", be the stream the site's own, its peer's beside the delete
    /// it was made from, or its peer's alone. In the three histories retention purges nothing; said to have purged the page, the site is accused, whichever stream the record claims.
    /// </summary>
    [Theory]
    [InlineData("x3-a-second-copy-of-a-delete-at-the-site-that-wrote-it")]
    [InlineData("x3-a-second-copy-of-a-delete-at-the-site-that-received-it")]
    [InlineData("x3-a-forged-delete-alone-the-latest-in-the-stream-of-the-peer")]
    public async Task A_purge_planted_on_a_delete_that_is_no_part_of_its_stream_is_reported_by_the_invariant(string name)
    {
        var page = default(EntityRef?);
        var planted = await Run(Fixed(name), new Plant
        {
            Armed = true,
            Outcome = (action, result) =>
            {
                if (action is CreatePage && result is WriteOutcome<PageCreated> { Result: { } created })
                {
                    page = created.Page;
                }

                return result is JobReport { Job: SiteJob.Retention, PurgesIssued.Count: 0 } job ? job with { PurgesIssued = new ValueList<EntityRef>([page!.Value]) } : result;
            },
        });
        var found = Assert.Single(planted.Findings, f => f.Signature == "Model X-3 retention purged on a delete a registered peer had not acknowledged");
        Assert.Equal(("invariant", 9), (found.Comparison, found.Step));
    }

    private static readonly SiteRef OlderA = new("A", 2);

    /// <summary>Seed 107,156, no wider: with <paramref name="shown"/> in the model's world, what A#2 (and not only the newest, A#3) holds is reported.</summary>
    private async Task AssertHeldByTheOlderIsReported(Func<SiteRef, ReplicationState, ReplicationState> shown, BufferReason reason = BufferReason.UnknownOperation)
    {
        var planted = await Run(Fixed("s107156-an-older-restore-left-replaying"), new Plant { Armed = true, Replication = shown });
        Assert.Contains(planted.Findings, f => f.Signature.StartsWith($"Model buffered at rest for {reason}", StringComparison.Ordinal) && f.Detail.StartsWith("A#2 still holds", StringComparison.Ordinal));
    }

    /// <summary>Seed 107,156 as it is: A#2 and A#3 replaying, B#2 replaying, nobody answering; left out at rest and counted in both worlds.</summary>
    [Fact]
    public async Task An_unknown_operation_held_by_an_older_instance_left_replaying_is_left_out()
    {
        var report = await Run(Fixed("s107156-an-older-restore-left-replaying"), null);
        Assert.False(report.Failed, "Seed 107,156's shape must be clean: " + report.Summary());
        Assert.True(report.Coverage[Oracle.UnknownAtOlderReplayingKey] > 0, "the exclusion was not counted");
        Assert.True(report.ModelCoverage[Oracle.UnknownAtOlderReplayingKey] > 0, "the model's exclusion was not counted");
    }

    [Fact]
    public Task An_unknown_operation_held_by_an_older_instance_that_is_open_is_still_reported() =>
        AssertHeldByTheOlderIsReported((site, state) => site == OlderA && state.Mode == SiteMode.Maintenance ? state with { Mode = SiteMode.Open, RestoreStep = RestoreStep.Open, ReadOnly = null } : state);

    [Fact]
    public Task An_unknown_operation_held_by_an_older_instance_that_is_not_replaying_is_still_reported() =>
        AssertHeldByTheOlderIsReported((site, state) => site == OlderA && state.RestoreStep == RestoreStep.Replaying ? state with { RestoreStep = RestoreStep.Adopted } : state);

    /// <summary>The peer's newest instance shown open, so that it answers.</summary>
    [Fact]
    public Task An_unknown_operation_held_by_an_older_instance_whose_peer_answers_is_still_reported() =>
        AssertHeldByTheOlderIsReported((site, state) => site == new SiteRef("B", 2) && state.Mode == SiteMode.Maintenance ? state with { Mode = SiteMode.Open, RestoreStep = RestoreStep.Open, ReadOnly = null } : state);

    /// <summary>The peer's newest instance is replaying as it is, and its older one, which the restore knows as retired, shown open: it answers all the same.</summary>
    [Fact]
    public Task An_unknown_operation_held_by_an_older_instance_an_older_peer_answers_is_still_reported() =>
        AssertHeldByTheOlderIsReported((site, state) => site == new SiteRef("B", 1) && state.Mode == SiteMode.Stopped ? state with { Mode = SiteMode.Open, ReadOnly = null } : state);

    /// <summary>What the same instance holds for skew is not left out: the skew can be accepted while it replays (T-6).</summary>
    [Fact]
    public Task A_change_held_for_skew_by_an_older_instance_left_replaying_is_still_reported() =>
        AssertHeldByTheOlderIsReported((site, state) => site != OlderA ? state
            : state with { Buffer = new ValueList<BufferEntry>(state.Buffer.Select(b => b with { Reason = BufferReason.ClockSkew })) }, BufferReason.ClockSkew);

    /// <summary>
    /// Seed 106,817: the reboot is what lets A accept the skew. The model's A#2 shown refusing its writes for no reason once it is open,
    /// its machine is not rebooted, its writes go on being refused, and the change held for skew is reported.
    /// </summary>
    [Fact]
    public Task An_instance_not_shown_refusing_for_a_jumped_clock_is_not_rebooted_and_its_skew_is_reported() =>
        AssertReported(Fixed("s106817-a-jumped-clock-behind-maintenance"), new Plant
        {
            Armed = true,
            Replication = (site, state) => state.ReadOnly == ReadOnlyReason.ClockJumped ? state with { ReadOnly = null } : state,
        },
            "invariant", "Model buffered at rest for ClockSkew");

    /// <summary>
    /// Seed 106,817, no wider: a clock that is ahead of the true time is no reason to reboot. Here A's machine is 100 seconds ahead of it when
    /// its restore is left in maintenance: the clock is put right (ruling F-13), nothing refuses, and no machine is rebooted.
    /// </summary>
    [Fact]
    public async Task A_clock_ahead_of_the_true_time_in_maintenance_is_put_right_and_not_rebooted()
    {
        var report = await Run(new History(106817UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new ClockChangeStep(3, null, "Elapse", 3600L, false, 0L),
            new TakeBackupStep(4, "A", "b4"),
            new RestoreBackupStep(5, "b4", true, true, true, false, null),
            new ClockChangeStep(6, "A", "Jump", 100L, false, 0L),
            new ConvergeStep(7),
        ]), null);
        Assert.False(report.Failed, report.Summary());
        Assert.True(report.Coverage[Oracle.PutRightInMaintenanceKey] > 0, "the clock was not put right");
        Assert.Equal(0, report.Coverage[Oracle.RebootedOnceOpenKey] + report.Coverage[Oracle.RebootedAtTheTrueTimeKey]);
    }

    /// <summary>Seed 107,463 (I-10): the exporter of a seed, gone back, is restored from the backup it was put back to, and the seed opens.</summary>
    [Fact]
    public async Task A_seed_beside_its_exporter_gone_back_opens_once_that_is_restored()
    {
        var report = await Run(Fixed("s107463-a-seed-beside-its-exporter-gone-back"), null);
        Assert.False(report.Failed, report.Summary());
        Assert.True(report.Coverage[Oracle.GoneBackRestoredForASeedKey] > 0, "the exporter was not restored");
        Assert.Equal(0, report.Coverage[Oracle.SeedLeftKey]);
    }

    /// <summary>No wider: the restore excuses nothing. The model's seed shown replaying still, once its exporter was restored, is reported.</summary>
    [Fact]
    public Task A_seed_left_replaying_after_its_exporter_was_restored_is_still_reported() =>
        AssertReported(Fixed("s107463-a-seed-beside-its-exporter-gone-back"), new Plant
        {
            Armed = true,
            Replication = (site, state) => site == new SiteRef("A", 2) && state.Mode is SiteMode.Open or SiteMode.OpenDegraded
                ? state with { Mode = SiteMode.Maintenance, RestoreStep = RestoreStep.Replaying } : state,
        },
            "invariant", "Model a restore left replaying");

    /// <summary>
    /// Seed 108,057 (I-10): the step excuses nothing. The model's seed shown replaying still, once the site it waits for was restored again,
    /// is reported.
    /// </summary>
    [Fact]
    public Task A_seed_left_replaying_after_its_peer_was_restored_again_beside_one_gone_back_is_still_reported() =>
        AssertReported(Fixed("s108057-a-replay-waiting-for-a-current-incarnation-stopped-behind-one-gone-back"), new Plant
        {
            Armed = true,
            Replication = (site, state) => site == new SiteRef("B", 3) && state.Mode is SiteMode.Open or SiteMode.OpenDegraded
                ? state with { Mode = SiteMode.Maintenance, RestoreStep = RestoreStep.Replaying } : state,
        },
            "invariant", "Model a restore left replaying");

    /// <summary>Seed 107,497 (finding 63's shape): the isolated restore stands behind the peer's retired newest instance; excused and counted in both worlds.</summary>
    [Fact]
    public async Task A_restore_left_replaying_beside_an_isolated_restore_behind_a_retired_newest_is_excused()
    {
        var report = await Run(Fixed("s107497-an-isolated-restore-behind-a-retired-newest"), null);
        Assert.False(report.Failed, report.Summary());
        Assert.True(report.Coverage[Oracle.F63BehindARetiredNewestKey] > 0, "the excuse was not counted");
        Assert.True(report.ModelCoverage[Oracle.F63BehindARetiredNewestKey] > 0, "the model's excuse was not counted");
    }

    /// <summary>
    /// Seed 107,497, no wider: reported still with the peer's newest shown not retired, and with the restore shown to know no current incarnation of
    /// its peer, so that what answers it is no older instance to it.
    /// </summary>
    [Theory]
    [InlineData("the newest not retired")]
    [InlineData("no instance known as older")]
    public Task A_restore_left_replaying_is_reported_where_the_shape_of_seed_107497_does_not_hold(string shown) =>
        AssertReported(Fixed("s107497-an-isolated-restore-behind-a-retired-newest"), new Plant
        {
            Armed = true,
            Replication = (site, state) => shown switch
            {
                "the newest not retired" when site == new SiteRef("B", 3) && state.ReadOnly == ReadOnlyReason.IncarnationRetired => state with { ReadOnly = null },
                "no instance known as older" when site == new SiteRef("A", 2) =>
                    state with { Incarnations = new ValueList<KnownIncarnation>(state.Incarnations.Select(i => i.Site == state.Site ? i : i with { IsCurrent = false })) },
                _ => state,
            },
        },
            "invariant", "Model a restore left replaying");

    /// <summary>
    /// Seed 107,497 with the model's isolated restore shown open: finding 63's excuse, which is for an isolated one, is not given, and ruling F-8's is.
    /// The restore knows that instance as an older one, whose answer brings its mark no nearer whether it is open or isolated (decision 146 (1)).
    /// Until that decision the open instance was a way out, and the restore was reported.
    /// </summary>
    [Fact]
    public async Task A_restore_left_replaying_beside_an_open_older_instance_behind_a_retired_newest_is_left_to_ruling_f8()
    {
        var history = Fixed("s107497-an-isolated-restore-behind-a-retired-newest");
        var clean = await Run(history, null);
        Assert.False(clean.Failed, clean.Summary());
        var planted = await Run(history, new Plant
        {
            Armed = true,
            Replication = (site, state) => site == new SiteRef("B", 2) && state.Mode == SiteMode.OpenIsolated ? state with { Mode = SiteMode.Open } : state,
        });
        Assert.DoesNotContain(planted.Findings, f => f.Comparison == "invariant");
        // The planted mode is itself a difference, at step 4: what the model reaches from there is counted apart.
        Assert.Equal(0, planted.ModelCoverage[Oracle.F63BehindARetiredNewestKey] + planted.UncomparedModelCoverage[Oracle.F63BehindARetiredNewestKey]);
        Assert.Equal(0, clean.ModelCoverage[Oracle.RetiredPeerHolderGoneKey]);
        Assert.True(planted.UncomparedModelCoverage[Oracle.RetiredPeerHolderGoneKey] > 0, "the ruling's excuse was not counted");
    }

    /// <summary>
    /// Seed 110,343, no wider (I-10): an instance gone back beside another of its site that was put back is still a finding where it shows nothing received of
    /// the stream that one writes: then nothing it holds can be another change than the one the peer tells of.
    /// </summary>
    [Fact]
    public Task An_instance_gone_back_that_holds_nothing_of_the_put_back_instances_stream_is_still_reported() =>
        AssertReported(Fixed("s110343-gone-back-by-another-instance-put-back"), new Plant
        {
            Armed = true,
            Replication = (site, state) => site != new SiteRef("B", 1) || state.Mode != SiteMode.GoneBack ? state : state with
            {
                Cursors = new ValueMap<OriginStream, StreamCursor>(state.Cursors.Where(c => c.Key.Site != state.Site || c.Key.Incarnation == state.CurrentIncarnation)),
            },
        },
            "invariant", "Model I-10 an instance gone back with no put back in its past");

    /// <summary>
    /// Seed 110,343, no wider (I-10): the same where the instance shows received of that stream only the adoption, which both histories share, so that it
    /// holds no other change at one sequence; and where it shows that it knows a later incarnation of the peer than the one that writes there now, or that
    /// instance shows itself retired, so that an older one would have shown it: "of a stream of its own site that the instance does not write under,
    /// only the peer's current incarnation shows it".
    /// </summary>
    [Theory]
    [InlineData("only what the two histories share")]
    [InlineData("a later incarnation of the peer known")]
    [InlineData("the peer retired before")]
    public Task An_instance_gone_back_without_what_I_10_asks_of_anothers_stream_is_still_reported(string plant) =>
        AssertReported(Fixed("s110343-gone-back-by-another-instance-put-back"), new Plant
        {
            Armed = true,
            Replication = (site, state) => (plant, site) switch
            {
                ("only what the two histories share", { Name: "B", Instance: 1 }) when state.Mode == SiteMode.GoneBack => state with
                {
                    Cursors = new ValueMap<OriginStream, StreamCursor>(state.Cursors.Select(c => c.Key.Site != state.Site ? c
                        : KeyValuePair.Create(c.Key, new StreamCursor(new Sequence(Math.Min(1, c.Value.Received.Value)), new Sequence(Math.Min(1, c.Value.Applied.Value)))))),
                },
                ("a later incarnation of the peer known", { Name: "B", Instance: 1 }) when state.Mode == SiteMode.GoneBack => state with
                {
                    Incarnations = new ValueList<KnownIncarnation>(state.Incarnations.Select(i => i.Site == state.Site || i.AdoptionHlc is not { } hlc ? i
                        : i with { AdoptionHlc = new Hlc(hlc.PhysicalMilliseconds + 86_400_000, hlc.Logical, hlc.Site, hlc.Incarnation) })),
                },
                ("the peer retired before", { Name: "A", Instance: 2 }) => state with { ReadOnly = ReadOnlyReason.IncarnationRetired },
                _ => state,
            },
        },
            "invariant", "Model I-10 an instance gone back with no put back in its past");

    /// <summary>
    /// Seed 110,230, no wider (D-2, D-10): the restore's change waits for a project that its own rows are shown to hold, as after a creation received above the
    /// mark. It is then kept waiting wrongly, whoever holds the change applied, and the restore left replaying is a finding.
    /// </summary>
    [Fact]
    public Task A_restore_left_replaying_whose_missing_dependency_it_holds_itself_is_still_reported()
    {
        EntityRef? missing = null;
        ProjectView? project = null;
        var converging = false;
        return AssertReported(Fixed("s110230-restore-held-the-waiting-change-applied-elsewhere"), new Plant
        {
            Armed = true,
            Outcome = (action, outcome) =>
            {
                converging |= action is CompleteRestore { Site: { Name: "B", Instance: 3 } };
                return outcome;
            },
            Replication = (site, state) =>
            {
                missing ??= site == new SiteRef("B", 3) ? state.Buffer.SelectMany(b => b.MissingDependencies).Where(e => e.Kind == EntityKind.Project).Select(e => (EntityRef?)e).FirstOrDefault() : null;
                return state;
            },
            State = (site, state) =>
            {
                project ??= site == new SiteRef("A", 1) ? state.Registers.Projects.Values.FirstOrDefault() : null;
                return !converging || site != new SiteRef("B", 3) || missing is not { } held || project is null ? state : state with
                {
                    Registers = state.Registers with { Projects = new ValueMap<EntityId, ProjectView>(state.Registers.Projects.Append(KeyValuePair.Create(held.Id, project))) },
                };
            },
        },
            "invariant", "Model a restore left replaying");
    }

    /// <summary>
    /// Seed 110,227, no wider (I-5, I-6, K-4): a repeated restore retired in its turn is followed by a seed only where its loaded rows hold the peer deregistered and
    /// the incarnation that retired it was adopted later than its own. Otherwise it is repeated as before, and the site is found without a current instance.
    /// </summary>
    [Theory]
    [InlineData("no peer deregistered")]
    [InlineData("retired by an earlier adoption")]
    public Task A_repeated_restore_retired_for_another_reason_is_not_replaced_by_a_seed(string plant) =>
        AssertReported(Fixed("s110227-restored-below-what-the-peer-knows"), new Plant
        {
            Armed = true,
            Replication = (site, state) => (plant, site) switch
            {
                ("no peer deregistered", { Name: "B", Instance: >= 4 }) when state.Peers.All(p => p.Status == PeerStatus.Deregistered) => state with { Peers = ValueList<PeerView>.Empty },
                ("retired by an earlier adoption", { Name: "B", Instance: >= 4 }) when state.ReadOnly is ReadOnlyReason.IncarnationRetired => state with
                {
                    Incarnations = new ValueList<KnownIncarnation>(state.Incarnations.Select(i => i.Site == state.Site && i.IsCurrent ? i with { AdoptionHlc = default(Hlc) } : i)),
                },
                _ => state,
            },
        },
            "site-site", "Model sites differ after settling");
}
