using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// A world as one implementation runs it, with a difference planted in what it reports (R2 of the review):
/// every action and observation passes through to the world beneath, and the functions given may change an
/// outcome or an observation on the way out. Nothing in the product or the reference model is touched; the
/// oracle's own tests use it to show that each comparison reports a difference planted where it looks.
/// </summary>
public sealed class PlantedWorld(ISimulation inner) : ISimulation, ISimulationObserver
{
    public ISimulation Inner { get; } = inner;

    /// <summary>Changes an action's outcome: given the action and its outcome, returns the outcome reported.</summary>
    public Func<SimulationAction, object?, object?>? Outcome { get; init; }

    public Func<SiteRef, ReplicatedState, ReplicatedState>? State { get; init; }

    public Func<SiteRef, ProjectionState, ProjectionState>? Recomputed { get; init; }

    public Func<SiteRef, DerivedDataState, DerivedDataState>? Derived { get; init; }

    public Func<SiteRef, ReplicationState, ReplicationState>? Replication { get; init; }

    public Func<SiteRef, ChangeLogState, ChangeLogState>? Log { get; init; }

    public Func<SiteRef, SiteReport, SiteReport>? Report { get; init; }

    public Func<SiteRef, ValueList<RowRemoval>, ValueList<RowRemoval>>? Removals { get; init; }

    public WorldSpec Spec => Inner.Spec;

    public ValueList<SiteRef> Sites => Inner.Sites;

    public EntityRef Administrator => Inner.Administrator;

    public EntityRef AdministratorOf(SiteRef site) => Inner.AdministratorOf(site);

    public EntityRef Jobs => Inner.Jobs;

    public ISimulationObserver Observe => this;

    public async Task<TResult> Act<TResult>(SimulationAction<TResult> action)
    {
        var result = await Inner.Act(action);
        return Outcome is null ? result : (TResult)Outcome(action, result)!;
    }

    /// <summary>Told the seed of every race run through this world (round eighteen, part seven: a plant that follows the schedule).</summary>
    public Action<ulong>? Raced { get; init; }

    public Task<RaceReport<TFirst, TSecond>> Race<TFirst, TSecond>(RaceSpec<TFirst, TSecond> spec)
    {
        Raced?.Invoke(spec.Seed);
        return Inner.Race(spec);
    }

    public ValueTask DisposeAsync() => Inner.DisposeAsync();

    async Task<ReplicatedState> ISimulationObserver.State(SiteRef site) =>
        State is null ? await Inner.Observe.State(site) : State(site, await Inner.Observe.State(site));

    async Task<ProjectionState> ISimulationObserver.RecomputedProjections(SiteRef site) =>
        Recomputed is null ? await Inner.Observe.RecomputedProjections(site) : Recomputed(site, await Inner.Observe.RecomputedProjections(site));

    async Task<DerivedDataState> ISimulationObserver.Derived(SiteRef site) =>
        Derived is null ? await Inner.Observe.Derived(site) : Derived(site, await Inner.Observe.Derived(site));

    async Task<ReplicationState> ISimulationObserver.Replication(SiteRef site) =>
        Replication is null ? await Inner.Observe.Replication(site) : Replication(site, await Inner.Observe.Replication(site));

    async Task<ChangeLogState> ISimulationObserver.Log(SiteRef site) =>
        Log is null ? await Inner.Observe.Log(site) : Log(site, await Inner.Observe.Log(site));

    async Task<SiteReport> ISimulationObserver.Report(SiteRef site) =>
        Report is null ? await Inner.Observe.Report(site) : Report(site, await Inner.Observe.Report(site));

    async Task<ValueList<RowRemoval>> ISimulationObserver.Removals(SiteRef site) =>
        Removals is null ? await Inner.Observe.Removals(site) : Removals(site, await Inner.Observe.Removals(site));

    Task<TextOccurrences> ISimulationObserver.FindText(TextScope scope, string marker) => Inner.Observe.FindText(scope, marker);

    Task<SeedContents> ISimulationObserver.Seed(SeedRef seed) => Inner.Observe.Seed(seed);

    Task<ReplicatedModelDescription> ISimulationObserver.Model() => Inner.Observe.Model();
}
