namespace Alexandria.Simulation;

/// <summary>
/// The contract's placeholder implementation: every member throws. Specification tests compile
/// against the contract now and fail with this until package P0-5 provides the harness engine.
/// </summary>
public sealed class NotImplementedSimulationFactory : ISimulationFactory
{
    public Task<ISimulation> CreateAsync(WorldSpec spec, CancellationToken cancellationToken = default) =>
        throw NotImplementedSimulation.Missing();
}

/// <summary>A world whose every member throws "not implemented".</summary>
public sealed class NotImplementedSimulation : ISimulation, ISimulationObserver
{
    public WorldSpec Spec => throw Missing();

    public ValueList<SiteRef> Sites => throw Missing();

    public EntityRef Administrator => throw Missing();

    public EntityRef AdministratorOf(SiteRef site) => throw Missing();

    public EntityRef Jobs => throw Missing();

    public ISimulationObserver Observe => throw Missing();

    public Task<TResult> Act<TResult>(SimulationAction<TResult> action) => throw Missing();

    public Task<RaceReport<TFirst, TSecond>> Race<TFirst, TSecond>(RaceSpec<TFirst, TSecond> spec) => throw Missing();

    public Task<ReplicatedState> State(SiteRef site) => throw Missing();

    public Task<ProjectionState> RecomputedProjections(SiteRef site) => throw Missing();

    public Task<DerivedDataState> Derived(SiteRef site) => throw Missing();

    public Task<ReplicationState> Replication(SiteRef site) => throw Missing();

    public Task<ChangeLogState> Log(SiteRef site) => throw Missing();

    public Task<SiteReport> Report(SiteRef site) => throw Missing();

    public Task<ValueList<RowRemoval>> Removals(SiteRef site) => throw Missing();

    public Task<TextOccurrences> FindText(TextScope scope, string marker) => throw Missing();

    public Task<SeedContents> Seed(SeedRef seed) => throw Missing();

    public Task<ReplicatedModelDescription> Model() => throw Missing();

    public ValueTask DisposeAsync() => throw Missing();

    internal static NotImplementedException Missing() =>
        new("The simulation harness is not implemented yet (package P0-5).");
}
