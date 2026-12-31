using System.Globalization;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;
using Alexandria.Simulation.Reference;
using ChunkContent = Alexandria.Core.Storage.ChunkContent;

namespace Alexandria.Fuzzing;

/// <summary>Which implementation a world runs.</summary>
public enum Implementation
{
    Product,
    Model,
}

/// <summary>What became of one step in one world: the contract's outcome, or why it was not performed.</summary>
public sealed record StepResult(object? Outcome, string? Skipped = null)
{
    /// <summary>The single action the step performed, when it performed one.</summary>
    public SimulationAction? Action { get; init; }

    /// <summary>An exception from the contract: the harness, or one of the implementations, broke.</summary>
    public Exception? Error { get; init; }

    public static StepResult Skip(string why) => new(null, why);
}

/// <summary>
/// One world running one history: the simulation and the symbol tables that turn the history's
/// symbols into this world's identifiers. Every step is turned into contract actions here; nothing
/// here decides anything a rule decides.
/// </summary>
public sealed class WorldRun : IAsyncDisposable
{
    /// <summary>The dependency a forgery of lost history names: an entity that never arrives anywhere.</summary>
    public static readonly EntityRef NeverArrives = new(EntityKind.Page, new EntityId(Guid.Parse("0000f022-0000-4000-8000-00000000d10a")));

    private readonly Dictionary<string, EntityRef> _entities = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ChangeRef> _changes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BackupRef> _backups = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SeedRef> _seeds = new(StringComparer.Ordinal);
    private readonly Dictionary<int, IReadOnlyList<ChangeRef>> _written = [];

    private WorldRun(Implementation implementation, ISimulation simulation)
    {
        Implementation = implementation;
        Sim = simulation;
        RegisteredAgain = new RegisteredAgain(this);
    }

    public Implementation Implementation { get; }

    public ISimulation Sim { get; }

    public ISimulationObserver Observe => Sim.Observe;

    public IReadOnlyDictionary<string, EntityRef> Entities => _entities;

    /// <summary>
    /// The highest removal version any instance has run for each kind in this world (D-9). A purge an
    /// instance issued under a higher version waits as unknown at every instance that runs a lower one,
    /// so the build a convergence point puts every instance on implements these.
    /// </summary>
    public Dictionary<EntityKind, RemovalVersion> HighestRemovalVersions { get; } = [];

    /// <summary>The build of a world at rest: the current one, with the highest removal versions run in it.</summary>
    public SiteBuild RestBuild => HighestRemovalVersions.Count == 0
        ? SiteBuild.Current
        : SiteBuild.Current with { RemovalVersions = new ValueMap<EntityKind, RemovalVersion>(HighestRemovalVersions) };

    /// <summary>
    /// How long one turn of a race may take before the engine fails the race as stalled. It decides only whether a race fails, never what happens in it. A turn takes some milliseconds, so the engine's 10 s
    /// are enough for a turn that runs; they are not where the machine holds the whole process for longer, and the history then ends at the race with a finding about the machine. So it is the bound the
    /// engine gives a race on two threads. A race that does stall, where an action waits for what the other holds, is still found, that much later.
    /// </summary>
    internal static readonly TimeSpan RaceTurnBound = SimulationEngine.DefaultThreadedRaceWatchdog;

    public static ISimulationFactory FactoryFor(Implementation implementation) => implementation switch
    {
        Implementation.Product => new SimulationEngine(new ProductSite(), new SqliteMemoryDatabaseProvider(), RaceTurnBound),
        _ => new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider(), RaceTurnBound),
    };

    public static WorldSpec SpecFor(History history)
    {
        var low = new SiteId(Guid.Parse("00000000-0000-0000-0000-000000000001"));
        var high = new SiteId(Guid.Parse("ffffffff-0000-0000-0000-000000000001"));
        var a = new SiteSpec("A") { Id = history.LowerSiteIsA ? low : high };
        var b = new SiteSpec("B") { Id = history.LowerSiteIsA ? high : low };
        return new WorldSpec(new ValueList<SiteSpec>([a, b]))
        {
            Seed = history.Seed,
            RegisterPeers = !history.Unregistered,
            OrderedIdentifiers = true,
            OrderedIncarnationsFall = IncarnationsFall(history.Seed),
            OrderedIdentifiersFall = IdentifiersFall(history)
        };
    }

    /// <summary>
    /// Ruling F5: whether a history's incarnations sort falling as they are adopted, drawn from its seed, the same in
    /// both worlds, so that over the seeds both orders are run.
    /// </summary>
    public static bool IncarnationsFall(ulong seed) => (new SeededRandom(SeededRandom.Derive(seed, "incarnation order")).NextUInt64() & 1) == 1;

    /// <summary>
    /// Ruling V1 of the second review: whether a history's identifiers of one millisecond sort falling as they are
    /// minted, drawn from its seed apart from <see cref="IncarnationsFall"/>, the same in both worlds, so that over the
    /// seeds both orders are run. The generator's draws do not read it.
    /// </summary>
    public static bool IdentifiersFall(ulong seed) => (new SeededRandom(SeededRandom.Derive(seed, "identifier order")).NextUInt64() & 1) == 1;

    /// <summary>A hand-built history may name its identifier order; otherwise it is drawn from the seed.</summary>
    public static bool IdentifiersFall(History history) => history.IdentifiersFall ?? IdentifiersFall(history.Seed);

    public static async Task<WorldRun> Create(Implementation implementation, History history, Func<Implementation, ISimulation, ISimulation>? plant = null, bool ledger = false)
    {
        var simulation = await FactoryFor(implementation).CreateAsync(SpecFor(history));
        var world = new WorldRun(implementation, plant is null ? simulation : plant(implementation, simulation));
        if (ledger)
        {
            world.Ledger = new Ledger(world);
            await world.Ledger.Start();
        }

        return world;
    }

    /// <summary>The harness's record of what was committed and where it went (P1A-0, part D), when the run keeps one.</summary>
    public Ledger? Ledger { get; private set; }

    public ValueTask DisposeAsync() => Sim.DisposeAsync();

    // ---- Resolution -----------------------------------------------------------------------------

    /// <summary>"A" is the newest instance of site A; "A#2" that instance.</summary>
    public SiteRef? Site(string? name)
    {
        if (name is null)
        {
            return null;
        }

        var sites = Sim.Sites;
        var hash = name.IndexOf('#', StringComparison.Ordinal);
        if (hash >= 0)
        {
            var wanted = new SiteRef(name[..hash], int.Parse(name[(hash + 1)..], CultureInfo.InvariantCulture));
            return sites.Contains(wanted) ? wanted : null;
        }

        return sites.Where(s => s.Name == name).OrderBy(s => s.Instance).LastOrDefault();
    }

    public EntityRef? Entity(string? symbol) => symbol is not null && _entities.TryGetValue(symbol, out var e) ? e : null;

    public ChangeRef? Change(string symbol) => _changes.TryGetValue(symbol, out var c) ? c : null;

    public IReadOnlyList<ChangeRef>? Written(int step) => _written.GetValueOrDefault(step);

    public async Task<bool> IsRunning(SiteRef site) => (await Observe.Replication(site)).Mode != SiteMode.Stopped;

    /// <summary>
    /// Ruling F7: how many times a convergence point replayed the newest instance of a site from an older instance
    /// of the other site, because the other site's newest was not in reach; the oracle counts and clears it after
    /// each convergence point.
    /// </summary>
    public int OlderPeerReplays { get; set; }

    /// <summary>
    /// Ruling F-10: how many times a convergence point seeded a site from an instance of the other site other than its
    /// newest, because the newest did not answer or was fenced as retired; the oracle counts and clears it after each
    /// convergence point.
    /// </summary>
    public int SeedsFromOtherThanNewest { get; set; }

    /// <summary>
    /// Decision 49 (seed 100,477): how many times a convergence point left a site showing pruned history unseeded because the
    /// other site's chosen exporter had adopted nothing; the oracle counts and clears it after each convergence point.
    /// </summary>
    public int PrunedLeftBesideUnadopted { get; set; }

    /// <summary>
    /// Seeds 103,300 and 103,347: how many times a convergence point seeded a site whose current instance, not its newest-numbered
    /// (fenced as retired), showed pruned history; the oracle counts and clears it after each convergence point.
    /// </summary>
    public int PrunedAtTheCurrentNotTheNewest { get; set; }

    /// <summary>
    /// Seed 103,091: how many times a convergence point restored again a site with no running instance not fenced as retired,
    /// whose current incarnation is a stopped instance's; the oracle counts and clears it after each convergence point.
    /// </summary>
    public int RestoredAgainWithoutCurrent { get; set; }

    /// <summary>Seed 108,057: the same beside an older instance gone back, for a peer's replay that waits; counted and cleared alike.</summary>
    public int RestoredAgainBesideAnOlderGoneBack { get; set; }

    /// <summary>
    /// Seed 104,509: how many machines a convergence point rebooted whose site refused writes for a jumped clock with its wall
    /// clock not ahead of the true time; the oracle counts and clears it after each convergence point.
    /// </summary>
    public int RebootedAtTheTrueTime { get; set; }

    /// <summary>Seed 106,817: the same after the first settle, where the instance was in maintenance until then; counted and cleared alike.</summary>
    public int RebootedOnceOpen { get; set; }

    /// <summary>
    /// Seed 104,295: how many times a convergence point seeded again such a site that no restore ever made; and seed 104,311: how
    /// many times it replaced a site's current instance, gone back behind a newest-numbered instance fenced as retired. The oracle
    /// counts and clears both after each convergence point.
    /// </summary>
    public int SeededAgainWithoutCurrent { get; set; }

    /// <summary>Of those, the sites whose restore was repeated at this convergence point and retired in its turn (seed 110,227).</summary>
    public int SeededAfterARestoreRetiredAgain { get; set; }

    public int GoneBackBehindARetiredReplaced { get; set; }

    /// <summary>Seed 105,382: the same for an instance put back to before the site's current incarnation; counted and cleared alike.</summary>
    public int GoneBackBeforeTheCurrentReplaced { get; set; }

    /// <summary>
    /// Seed 100,246: how many times a convergence point left a site with no current instance as it was, its peer's newest
    /// instance being a restore left replaying that ruling F-8 leaves as it is; counted and cleared after each convergence point.
    /// </summary>
    public int LeftToRetiredPeerHolderGone { get; set; }

    /// <summary>
    /// Seed 103,109: how many times D-10's excuse held a restore for a dependency whose only holders cannot serve it across a gap;
    /// the oracle counts and clears it where the excuse is counted.
    /// </summary>
    public int DependencyHeldOnlyPastAGap { get; set; }

    /// <summary>
    /// Seed 100,290: how many times a convergence point left an isolated newest instance as it was, beside a peer gone back, because
    /// an older instance of the peer answered its enabling; the oracle counts and clears it after each convergence point.
    /// </summary>
    public int IsolatedLeftBesideAnOlderPeer { get; set; }

    /// <summary>
    /// Decision 148 (6): how many times an enabling went on at an instance whose isolated load was given the acknowledgement of opening degraded, and how many times a completion there went on
    /// replaying and showed no mark, whether it found none or saw the one it found become pending. Every command counts, one of a convergence point among them; the oracle counts and clears both after each step.
    /// </summary>
    public int EnabledAfterAnAcknowledgedIsolatedLoad { get; set; }

    public int ReplaysOnTheAcknowledgementOfAnIsolatedLoad { get; set; }

    /// <summary>
    /// Ruling F-13: how many times a convergence point's first put-right pass set the wall clock of an instance in
    /// maintenance; the oracle counts and clears it after each convergence point.
    /// </summary>
    public int PutRightsInMaintenance { get; set; }

    // Seed 102,598 (T-5; the ruling after decision 103): the true time, as the harness itself made it. World time moves with a
    // clock step on every instance; an instance is ahead of it by what steps naming it let pass (elapse, suspend, a restart's or
    // a reboot's downtime) and by what it took from the instance it replaced. What moves the wall clock alone (a jump, a set,
    // a reboot's wall-clock error, a restore's or a seed's offset) moves no true time.
    private TimeSpan _worldElapsed;
    private readonly Dictionary<SiteRef, TimeSpan> _aheadOfWorld = [];

    /// <summary>
    /// The true time at an instance's machine, from the harness's own record of every clock step it performed and of the
    /// instance each new one replaced: what an operator who knows the true time would set its wall clock to (seed 102,598).
    /// </summary>
    public DateTimeOffset TrueTime(SiteRef site) => Sim.Spec.Start + _worldElapsed + _aheadOfWorld.GetValueOrDefault(site);

    private static TimeSpan Passed(ClockStep step) => step switch
    {
        ClockStep.Elapse e => e.Duration,
        ClockStep.Suspend s => s.Duration,
        ClockStep.RestartService r => r.Downtime,
        ClockStep.Reboot r => r.Downtime,
        _ => TimeSpan.Zero,
    };

    /// <summary>Follows the true time through an action performed: as the engine moves world time and each machine's clock.</summary>
    private void FollowTrueTime(SimulationAction action, object? result, SiteRef? replaced)
    {
        switch (action)
        {
            case ChangeClock { Site: null } change:
                _worldElapsed += Passed(change.Step);
                break;
            case ChangeClock { Site: { } site } change:
                _aheadOfWorld[site] = _aheadOfWorld.GetValueOrDefault(site) + Passed(change.Step);
                break;
            case RestoreBackup restore when result is RestoreReport report:
                // Replacing, the new instance takes the replaced one's machine clock, unless an offset from world time is given.
                _aheadOfWorld[report.Instance] = restore.WallClockOffset is null && replaced is { } r ? _aheadOfWorld.GetValueOrDefault(r) : TimeSpan.Zero;
                break;
            case SeedSite seed when result is RestoreReport report:
                _aheadOfWorld[report.Instance] = seed.WallClockOffset is null ? _aheadOfWorld.GetValueOrDefault(seed.Rebuild) : TimeSpan.Zero;
                break;
        }
    }

    /// <summary>
    /// Ruling F-14: how many times a convergence point pulled explicitly at a site fenced as deregistered whose row for its
    /// peer is held but not enabled; the oracle counts and clears it after each convergence point.
    /// </summary>
    public int FencedPullsWithPeerNotEnabled { get; set; }

    /// <summary>
    /// P1A-0 (I-10): how many times a convergence point replaced a site's newest instance that had gone back, by a seed from the
    /// other site; how many times it registered a peer again with the number of purges a refusal gave (K-4); and how many
    /// times it found no instance of the other site to seed such a site from. The oracle counts and clears them after each
    /// convergence point.
    /// </summary>
    public int GoneBackReplaced { get; set; }

    public int RegisteredWithPurgesAcknowledged { get; set; }

    public int GoneBackLeft { get; set; }

    /// <summary>For each site gone back left at a convergence point: the mode of the instance of its peer it would be seeded from.</summary>
    public List<string> GoneBackLeftBeside { get; } = [];

    /// <summary>P1A-0 (I-6, I-10): restores a convergence point made again, degraded, because every instance of the peer had gone back.</summary>
    public int RestoredAgainBesideGoneBack { get; set; }

    /// <summary>Decision 98: of those, the restores beside an older instance of the peer that answers (seed 100,356).</summary>
    public int RestoredAgainBesideAnOlderPeer { get; set; }

    /// <summary>Seed 101,429: of those, isolated restores whose enabling at the convergence point a peer gone back left unanswered.</summary>
    public int RestoredAgainIsolatedBesideGoneBack { get; set; }

    /// <summary>Decision 98 (seeds 100,086, 101,234): replays at the convergence point from the peer's current instance over an older one.</summary>
    public int CurrentChosenOverAnOlder { get; set; }

    /// <summary>Decision 98: replays at the convergence point that pulled the peer's newest instance before an older one.</summary>
    public int CurrentPulledBeforeAnOlder { get; set; }

    /// <summary>Seed 106,221: the same for the peer's current instance where its newest answers nobody; counted and cleared alike.</summary>
    public int CurrentBehindANewerPulled { get; set; }

    /// <summary>P1A-0 (I-10): seeds left replaying at a convergence point because every instance of the peer had gone back.</summary>
    public int SeedLeftBesideGoneBack { get; set; }

    /// <summary>Seed 107,463 (I-10): sites gone back restored at a convergence point from the backup they were put back to, for a seed that waits for them.</summary>
    public int GoneBackRestoredForASeed { get; set; }

    /// <summary>The backup this instance was last put back to, if it was.</summary>
    public BackupRef? PutBackTo(SiteRef site) => _putBackTo.TryGetValue(site, out var backup) ? backup : null;

    /// <summary>The restore that made this instance, if a restore made it.</summary>
    public RestoreBackup? RestoredBy(SiteRef site) => _restoredBy.GetValueOrDefault(site);

    /// <summary>Decision 106 (I-7): whether a seed made this instance, not a restore from a backup.</summary>
    public bool MadeBySeed(SiteRef site) => _madeBySeed.Contains(site);

    // ---- Steps ------------------------------------------------------------------------------------

    /// <summary>Performs one step (a race or a convergence is the oracle's) and records its symbols.</summary>
    public async Task<StepResult> Execute(Step step)
    {
        var action = await Build(step);
        if (action.Skipped is not null)
        {
            return StepResult.Skip(action.Skipped);
        }

        object? outcome;
        try
        {
            outcome = await Perform(action.Action!);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return new StepResult(null) { Action = action.Action, Error = e };
        }

        Record(step, outcome);
        if (action.Action is SetBuild { Build: var build })
        {
            foreach (var (kind, version) in build.RemovalVersions)
            {
                if (!HighestRemovalVersions.TryGetValue(kind, out var held) || version > held)
                {
                    HighestRemovalVersions[kind] = version;
                }
            }
        }

        return new StepResult(outcome) { Action = action.Action };
    }

    /// <summary>Decision 148 (6), I-6: an enabling, and a completion after it, of an instance that a load made which did not rejoin and was given the acknowledgement.</summary>
    private async Task NoteAcknowledgementOfAnIsolatedLoad(SimulationAction action, object? result)
    {
        if (result is not RestoreReport { Refusal: null } report || RestoredBy(report.Instance) is not { Rejoin: false, OpenDegradedIfUnreachable: true })
        {
            return;
        }

        if (action is EnableReplication && report.Step is RestoreStep.Adopted or RestoreStep.Replaying or RestoreStep.Open)
        {
            EnabledAfterAnAcknowledgedIsolatedLoad++;
        }
        else if (action is CompleteRestore && report.Step == RestoreStep.Replaying && (await Observe.Replication(report.Instance)).HighWaterMark.Count == 0)
        {
            ReplaysOnTheAcknowledgementOfAnIsolatedLoad++;
        }
    }

    /// <summary>Performs a contract action whatever its result type.</summary>
    public async Task<object?> Perform(SimulationAction action)
    {
        await RegisteredAgain.Before(action);
        var due = action is ConfigurePeer { Action: PeerAction.Register } asked ? await RegisteredAgain.Pruned(asked.Site) : 0;
        var resultType = ResultType(action.GetType());
        var method = typeof(WorldRun).GetMethod(nameof(Act), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .MakeGenericMethod(resultType);
        var task = (Task<object?>)method.Invoke(this, [action])!;
        var result = await task;
        // Round fifteen (the shape enable-not-adopted): a command refused outright (invalid, or not adopted) changes
        // nothing, so it leaves what is known of the instance's adoption as it was.
        // P1A-0 (I-10, decision 94): a restore that stops before its adoption because its loaded rows have gone back reports its
        // writes refused as not adopted; the restore ran, and the instance has adopted nothing.
        if (result is RestoreReport report && (report.Refusal is not { Kind: RefusalKind.Invalid or RefusalKind.NotAdopted } || report.Step == RestoreStep.GoneBack))
        {
            // Whether the instance has adopted an incarnation: ExportSeed is defined only then (decision 49).
            _adopted[report.Instance] = report.Incarnation is not null;

            // Decision 61 (T-5, l62): an adoption the logical counter cannot stamp is refused, and attempted
            // again at each completion; it can succeed only once the instance's clock has moved.
            if (report.Incarnation is null && report.Refusal is { ReadOnlyReason: ReadOnlyReason.LogicalCounterExhausted })
            {
                _counterRefusedAt[report.Instance] = (await Observe.Replication(report.Instance)).Clocks.WallClock;
            }
            else
            {
                _counterRefusedAt.Remove(report.Instance);
            }

            if (action is RestoreBackup restore)
            {
                _isolated[report.Instance] = !restore.Rejoin;
            }
            else if (action is SeedSite seed)
            {
                _seededFrom[report.Instance] = seed.Seed.Exporter;
            }
        }

        // Round twenty (seed 4546, decision 83): a start of the service attempts again the adoption of a loaded instance
        // whose adoption was refused, and reports nothing; an instance that has adopted there shows its incarnation as
        // current. Every start does it: a start of an instance, and a restart or a reboot, of one instance or of all.
        if (action is StartInstance or ChangeClock { Step: ClockStep.RestartService or ClockStep.Reboot })
        {
            await NoteAdoptionsAtAStart();
        }

        NoteLineage(action, result);
        await RegisteredAgain.After(action, result);
        await NoteAcknowledgementOfAnIsolatedLoad(action, result);

        // K-4 (decision 122): the number a refusal gives is the harness's count, or none where it counts none; and a request that gives another number registers nothing.
        if (action is ConfigurePeer { Action: PeerAction.Register, AcknowledgedPrunedChanges: var given } && due > 0 && given != due && result is WriteOutcome<PeerResult> { Refusal: null })
        {
            WrongNumbers.Add(string.Create(CultureInfo.InvariantCulture, $"registered with {given?.ToString(CultureInfo.InvariantCulture) ?? "no number"}, where {due} are counted"));
        }

        if (action is ConfigurePeer { Action: PeerAction.Register }
            && result is WriteOutcome<PeerResult> { Refusal: { Kind: RefusalKind.Unacknowledged } refused } && (refused.PrunedChanges ?? 0) != due)
        {
            WrongNumbers.Add(string.Create(CultureInfo.InvariantCulture, $"refused with {refused.PrunedChanges?.ToString(CultureInfo.InvariantCulture) ?? "no number"}, where {due} are counted"));
        }

        // K-4 (P1A-0): the number of purges an instance gave in refusing, the last time it was asked, to register a peer
        // again, for the step that acknowledges it (RegisterPeerStep); any other answer leaves no number to give.
        if (action is ConfigurePeer { Action: PeerAction.Register } register)
        {
            if (result is WriteOutcome<PeerResult> { Refusal: { Kind: RefusalKind.Unacknowledged, PurgedEntities: { } purged } })
            {
                _purgesShown[(register.Site, register.Peer.Name)] = purged;
            }
            else
            {
                _purgesShown.Remove((register.Site, register.Peer.Name));
            }
        }

        // Round fifteen (seed 91, M4, T-5): an acceptance of the skew whose audit event the logical counter cannot
        // stamp is refused read-only, and what waits for skew waits on until the instance's clock has moved.
        if (action is AcceptSkew accept && result is WriteOutcome<Done> accepted)
        {
            if (accepted.Refusal is { ReadOnlyReason: ReadOnlyReason.LogicalCounterExhausted })
            {
                _skewRefusedForCounterAt[accept.Site] = (await Observe.Replication(accept.Site)).Clocks.WallClock;
            }
            else if (accepted.IsCommitted)
            {
                _skewRefusedForCounterAt.Remove(accept.Site);
            }
        }

        return result;
    }

    private readonly Dictionary<(SiteRef Site, string Peer), long> _purgesShown = [];
    private readonly HashSet<SiteRef> _putBack = [];
    private readonly Dictionary<SiteRef, BackupRef> _putBackTo = [];
    private readonly Dictionary<SiteRef, SiteRef> _from = [];
    private readonly Dictionary<BackupRef, SiteRef> _backupOf = [];
    private readonly Dictionary<SeedRef, SiteRef> _seedOf = [];
    private readonly Dictionary<SiteRef, RestoreBackup> _restoredBy = [];
    private readonly HashSet<SiteRef> _madeBySeed = [];

    /// <summary>
    /// P1A-0 (I-10): where each instance came from. A put back marks its instance; a restored or seeded instance comes from the
    /// instance its backup or seed was taken of, whose put backs, earlier or later, are in its past too.
    /// </summary>
    internal void NoteLineage(SimulationAction action, object? result)
    {
        switch (action)
        {
            case PutBack put:
                _putBack.Add(put.Backup.Site);
                _putBackTo[put.Backup.Site] = put.Backup;
                break;
            case TakeBackup taken when result is BackupRef backup:
                _backupOf[backup] = taken.Site;
                break;
            case ExportSeed export when result is SeedRef seed:
                _seedOf[seed] = export.Exporter;
                break;
            case ForgeSeed forged when result is SeedRef altered && _seedOf.TryGetValue(forged.Seed, out var gave):
                _seedOf[altered] = gave;
                break;
            case RestoreBackup restore when result is RestoreReport report && report.Instance != restore.Backup.Site:
                _from.TryAdd(report.Instance, restore.Backup.Site);
                _restoredBy[report.Instance] = restore;
                break;
            case SeedSite seeded when result is RestoreReport report && _seedOf.TryGetValue(seeded.Seed, out var exporter):
                _from.TryAdd(report.Instance, exporter);
                if (report.Instance != seeded.Rebuild)
                {
                    _madeBySeed.Add(report.Instance);
                }

                break;
        }
    }

    /// <summary>
    /// P1A-0 (I-10): whether this instance, or an instance its artefact came from, was ever put back. An instance can go back only
    /// then: an instance started again without going back, a site just seeded and a restored site must never stop.
    /// </summary>
    public bool PutBackInItsPast(SiteRef site)
    {
        for (var at = (SiteRef?)site; at is { } s; at = _from.TryGetValue(s, out var parent) ? parent : null)
        {
            if (_putBack.Contains(s))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The instances that were ever put back in place.</summary>
    public IReadOnlySet<SiteRef> PutBackInstances => _putBack;

    /// <summary>The number of purges the instance last gave in refusing to register the peer again (K-4), if it gave one.</summary>
    public long? PurgesShown(SiteRef site, string peer) => _purgesShown.TryGetValue((site, peer), out var n) ? n : null;

    /// <summary>
    /// Round twenty (seed 4546, decision 83, T-5): of the instances recorded as not adopted, each running one that a start
    /// has adopted, which now shows a current incarnation, is recorded as adopted, and its refusal for the logical counter
    /// as over, as a completion that adopted would leave them.
    /// </summary>
    private async Task NoteAdoptionsAtAStart()
    {
        foreach (var site in _adopted.Where(a => !a.Value).Select(a => a.Key).ToList())
        {
            if (await IsRunning(site) && (await Observe.Replication(site)).CurrentIncarnation != default)
            {
                _adopted[site] = true;
                _counterRefusedAt.Remove(site);
                AdoptionsAtAStart++;
            }
        }
    }

    /// <summary>How many instances this world has seen adopt at a start of the service (round twenty, decision 83).</summary>
    public int AdoptionsAtAStart { get; private set; }

    private readonly Dictionary<SiteRef, DateTimeOffset> _skewRefusedForCounterAt = [];

    /// <summary>
    /// The wall clock at which this instance last had an acceptance of the skew refused because the logical counter
    /// could not stamp its audit event (T-5, round fourteen's M4), while no later acceptance there has committed.
    /// </summary>
    public DateTimeOffset? SkewRefusedForCounterAt(SiteRef site) => _skewRefusedForCounterAt.TryGetValue(site, out var at) ? at : null;

    private readonly Dictionary<SiteRef, bool> _adopted = [];
    private readonly Dictionary<SiteRef, bool> _isolated = [];
    private readonly Dictionary<SiteRef, SiteRef> _seededFrom = [];
    private readonly Dictionary<SiteRef, DateTimeOffset> _counterRefusedAt = [];

    /// <summary>
    /// The wall clock at which this instance's adoption was last refused because the logical counter could
    /// not stamp (decision 61, T-5), while no later completion has adopted; null otherwise.
    /// </summary>
    public DateTimeOffset? AdoptionRefusedForCounterAt(SiteRef site) => _counterRefusedAt.TryGetValue(site, out var at) ? at : null;

    /// <summary>The instance whose seed rebuilt this one, if a seed did.</summary>
    public SiteRef? SeededFrom(SiteRef site) => _seededFrom.TryGetValue(site, out var exporter) ? exporter : null;

    /// <summary>Whether an instance has adopted an incarnation; one the world built has.</summary>
    public bool HasAdopted(SiteRef site) => _adopted.GetValueOrDefault(site, true);

    /// <summary>Whether an instance was made by a restore or seed that was not rejoining (isolated).</summary>
    public bool IsIsolatedRestore(SiteRef site) => _isolated.GetValueOrDefault(site);

    private readonly HashSet<SiteRef> _enableLeftIsolated = [];

    /// <summary>
    /// Round eighteen, part nine (seed 1085): whether the last convergence point's latest enable of this instance left it
    /// opened isolated with no refusal, that is its call to the peer was not answered.
    /// </summary>
    public bool ConvergenceEnableLeftIsolated(SiteRef site) => _enableLeftIsolated.Contains(site);

    private readonly HashSet<SiteRef> _enabledAtConvergence = [];

    /// <summary>P1A-0 (seed 100,142): whether the last convergence point enabled this instance, whatever it answered.</summary>
    public bool ConvergenceEnabled(SiteRef site) => _enabledAtConvergence.Contains(site);

    /// <summary>Notes what a convergence point's enable of an instance left (<see cref="ConvergenceEnableLeftIsolated"/>).</summary>
    public void NoteConvergenceEnable(SiteRef site, bool leftIsolated)
    {
        _enabledAtConvergence.Add(site);
        if (leftIsolated)
        {
            _enableLeftIsolated.Add(site);
        }
        else
        {
            _enableLeftIsolated.Remove(site);
        }
    }

    private readonly HashSet<SiteRef> _skewRefusedNotAdopted = [];

    /// <summary>
    /// Round eighteen, part ten (ruling F-1, seed 1300): whether the last convergence point's latest acceptance of the skew
    /// at this instance was refused as not adopted (I-9), as the world answered it.
    /// </summary>
    public bool ConvergenceSkewRefusedNotAdopted(SiteRef site) => _skewRefusedNotAdopted.Contains(site);

    /// <summary>Notes what a convergence point's acceptance of the skew at an instance answered (<see cref="ConvergenceSkewRefusedNotAdopted"/>).</summary>
    public void NoteConvergenceSkew(SiteRef site, object? outcome)
    {
        if (outcome is WriteOutcome<Done> { Refusal.Kind: RefusalKind.NotAdopted })
        {
            _skewRefusedNotAdopted.Add(site);
        }
        else
        {
            _skewRefusedNotAdopted.Remove(site);
        }
    }

    /// <summary>Forgets the enables and acceptances of the convergence point before, as a new one begins.</summary>
    public void ClearConvergenceEnables()
    {
        _enableLeftIsolated.Clear();
        _enabledAtConvergence.Clear();
        _skewRefusedNotAdopted.Clear();
    }

    /// <summary>
    /// Exclusion F63 (decision 49): a restore that would leave two sites restored at once, one isolated and
    /// one rejoining, each waiting for the other (the backup document's known limit, for the restore tool of
    /// phase 1A). True when the other site's newest instance is still restoring (in maintenance or opened
    /// isolated) and one of the two restores is isolated.
    /// </summary>
    private async Task<bool> WouldWaitOnEachOther(SiteRef site, bool isolated)
    {
        if (Site(site.Name == "A" ? "B" : "A") is not { } other)
        {
            return false;
        }

        var mode = (await Observe.Replication(other)).Mode;
        if (mode is not (SiteMode.Maintenance or SiteMode.OpenIsolated))
        {
            return false;
        }

        return isolated || mode == SiteMode.OpenIsolated || _isolated.GetValueOrDefault(other);
    }

    /// <summary>
    /// Exclusion F73, with F63 (decision 50): a rejoining restore whose only peer is itself waiting to be
    /// seeded or restored, that is the other site's newest instance has adopted no incarnation or was
    /// refused by the pruned-history check. It takes part in no exchange, so the replay would wait for good.
    /// </summary>
    private async Task<bool> PeerWaitsToBeSeeded(SiteRef site)
    {
        if (Site(site.Name == "A" ? "B" : "A") is not { } other || !await IsRunning(other))
        {
            return false;
        }

        return !HasAdopted(other) || (await Observe.Replication(other)).RestoreStep == RestoreStep.PrunedHistory;
    }

    private async Task<object?> Act<T>(SimulationAction<T> action)
    {
        var replaced = action is RestoreBackup { ReplaceInstance: true } restore ? Site(restore.Backup.Site.Name) : null;
        var result = await Sim.Act(action);
        FollowTrueTime(action, result, replaced);
        if (Ledger is not null)
        {
            await Ledger.After(action, result);
        }

        return result;
    }

    public static Type ResultType(Type actionType)
    {
        for (var t = actionType; t is not null; t = t.BaseType)
        {
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(SimulationAction<>))
            {
                return t.GetGenericArguments()[0];
            }
        }

        throw new ArgumentException($"{actionType.Name} is not an action with a result.");
    }

    /// <summary>Records the symbols a step produced from its outcome.</summary>
    public void Record(Step step, object? outcome)
    {
        switch (outcome)
        {
            case WriteOutcome<EntityRef> w:
                RecordChanges(step.Id, w.Changes);
                if (w.IsCommitted && SymbolOf(step) is { } sym)
                {
                    _entities[sym] = w.Value;
                }

                break;
            case WriteOutcome<PageCreated> w:
                RecordChanges(step.Id, w.Changes);
                if (w.IsCommitted && step is CreatePageStep page)
                {
                    _entities[page.Sym] = w.Value.Page;
                    _entities[page.RevisionSym] = w.Value.Revision;
                }

                break;
            case WriteOutcome<DocumentCreated> w:
                RecordChanges(step.Id, w.Changes);
                if (w.IsCommitted && step is CreateDocumentStep document)
                {
                    _entities[document.Sym] = w.Value.Document;
                    _entities[document.VersionSym] = w.Value.Version;
                }

                break;
            case WriteOutcome<GenerationPublished> w:
                RecordChanges(step.Id, w.Changes);
                if (w.IsCommitted && step is PublishGenerationStep generation)
                {
                    _entities[generation.Sym] = w.Value.Generation;
                }

                break;
            case BackupRef backup when step is TakeBackupStep take:
                _backups[take.Sym] = backup;
                break;
            case SeedRef seed when step is ExportSeedStep export:
                _seeds[export.Sym] = seed;
                break;
            case SeedRef forged when step is ForgeSeedStep altered:
                _seeds[altered.Seed] = forged;
                break;
            default:
                if (outcome?.GetType() is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(WriteOutcome<>))
                {
                    RecordChanges(step.Id, (ValueList<ChangeRef>)type.GetProperty(nameof(WriteOutcome<Done>.Changes))!.GetValue(outcome)!);
                }

                break;
        }
    }

    private void RecordChanges(int step, ValueList<ChangeRef> changes)
    {
        _written[step] = changes;
        for (var i = 0; i < changes.Count; i++)
        {
            _changes[string.Create(CultureInfo.InvariantCulture, $"c{step}.{i}")] = changes[i];
        }
    }

    private static string? SymbolOf(Step step) => step switch
    {
        CreateProjectStep s => s.Sym,
        AddRevisionStep s => s.Sym,
        AddAttachmentStep s => s.Sym,
        CreateLabelStep s => s.Sym,
        CreatePrincipalStep s => s.Sym,
        SetMemberStep s => s.Sym,
        CreateModelProfileStep s => s.Sym,
        WriteAuditEventStep s => s.Sym,
        CreateChunkingConfigurationStep s => s.Sym,
        CreateEmbeddingSpaceStep s => s.Sym,
        CreateConversationStep s => s.Sym,
        AddMessageStep s => s.Sym,
        _ => null,
    };

    private sealed record Built(SimulationAction? Action, string? Skipped)
    {
        public static Built Of(SimulationAction action) => new(action, null);

        public static Built Skip(string why) => new(null, why);
    }

    /// <summary>The contract action a step stands for in this world, or why it cannot be built here.</summary>
    public async Task<(SimulationAction? Action, string? Skipped)> BuildAction(Step step)
    {
        var built = await Build(step);
        return (built.Action, built.Skipped);
    }

    private async Task<Built> Build(Step step)
    {
        var admin = Sim.Administrator;
        string? missing = null;

        SiteRef At(string name)
        {
            var site = Site(name);
            if (site is null)
            {
                missing ??= "no instance " + name;
                return new SiteRef(name);
            }

            return site;
        }

        EntityRef E(string symbol)
        {
            if (Entity(symbol) is { } e)
            {
                return e;
            }

            missing ??= "unresolved " + symbol;
            return default;
        }

        EntityRef? Opt(string? symbol) => symbol is null ? null : E(symbol);

        EntityRef ActorOr(string? symbol) => symbol is null ? admin : E(symbol);

        SimulationAction? action = step switch
        {
            CreateProjectStep s => new CreateProject(At(s.Site), admin, s.Key, "Project " + s.Key),
            UpdateProjectStep s => new UpdateProject(At(s.Site), admin, E(s.Project))
            {
                RequestedKey = s.Key is null ? Edit<string>.Unchanged : s.Key,
                Name = s.Name is null ? Edit<string>.Unchanged : s.Name,
                Visibility = s.Visibility is { } v ? v : Edit<ProjectVisibility>.Unchanged,
                IsArchived = s.Archived is { } a ? a : Edit<bool>.Unchanged,
            },
            CreatePageStep s => new CreatePage(At(s.Site), admin, E(s.Project), "Page " + s.Sym, s.Text) { RequestedParent = Opt(s.Parent) },
            UpdatePageStep s => new UpdatePage(At(s.Site), admin, E(s.Page))
            {
                Title = s.Title is null ? Edit<string>.Unchanged : s.Title,
                Position = s.Position is null ? Edit<string>.Unchanged : s.Position,
                RequestedParent = s.Parent is null ? Edit<EntityRef?>.Unchanged : Edit<EntityRef?>.To(s.Parent.Length == 0 ? null : E(s.Parent)),
            },
            CreateDocumentStep s => new CreateDocument(At(s.Site), admin, E(s.Project), "Document " + s.Sym, s.Sym + ".txt", s.Content) { Comment = s.Line, MediaType = s.MediaType },
            UpdateDocumentStep s => new UpdateDocument(At(s.Site), admin, E(s.Document))
            {
                Title = s.Title is null ? Edit<string>.Unchanged : s.Title,
                FolderPath = s.Folder is null ? Edit<string>.Unchanged : s.Folder,
            },
            MoveStep s => new Move(At(s.Site), admin, E(s.Target), E(s.Project)) { RequestedParent = Opt(s.Parent), WithDescendants = s.WithDescendants },
            AddRevisionStep s => new AddRevision(At(s.Site), admin, E(s.Target), E(s.Parent), s.Content)
            {
                MergedFrom = new ValueList<EntityRef>(s.MergedFrom.Select(E)),
                ThroughEditor = s.ThroughEditor,
                FileName = Entity(s.Target)?.Kind == EntityKind.Document ? s.Sym + ".txt" : null,
                Summary = Entity(s.Target)?.Kind == EntityKind.Page ? s.Line : null,
                Comment = Entity(s.Target)?.Kind == EntityKind.Document ? s.Line : null,
                MediaType = Entity(s.Target)?.Kind == EntityKind.Document ? s.MediaType : null,
            },
            AddAttachmentStep s => new AddAttachment(At(s.Site), admin, E(s.Page), s.Sym + ".bin", s.Content) { MediaType = s.MediaType },
            DeleteStep s => new Delete(At(s.Site), admin, E(s.Target)),
            RestoreEntityStep s => new Restore(At(s.Site), admin, E(s.Target)),
            CreateLabelStep s => new CreateLabel(At(s.Site), admin, s.Name),
            CreatePrincipalStep s => new CreatePrincipal(At(s.Site), admin, s.Kind switch
            {
                "LocalUser" => new PrincipalSpec.LocalUser(s.Name),
                "LocalGroup" => new PrincipalSpec.LocalGroup(s.Name),
                "DirectoryGroup" => new PrincipalSpec.DirectoryGroup("idp", "realm", s.ExternalId ?? s.Name, s.Name),
                _ => new PrincipalSpec.DirectoryUser("idp", "realm", s.ExternalId ?? s.Name, s.Name),
            }),
            UpdatePrincipalStep s => new UpdatePrincipal(At(s.Site), admin, E(s.Principal))
            {
                DisplayName = s.DisplayName is null ? Edit<string>.Unchanged : s.DisplayName,
                IsDisabled = s.Disabled is { } d ? d : Edit<bool>.Unchanged,
            },
            SetCredentialStep s => new SetCredential(At(s.Site), admin, E(s.Principal))
            {
                Password = s.Password is null ? Edit<string>.Unchanged : s.Password,
                IsEnabled = s.Enabled is { } en ? en : Edit<bool>.Unchanged,
                IsBreakGlass = s.BreakGlass is { } bg ? bg : Edit<bool>.Unchanged,
                MustChangePassword = s.MustChange is { } mc ? mc : Edit<bool>.Unchanged,
                SignInName = s.SignInName is null ? Edit<string?>.Unchanged : Edit<string?>.To(s.SignInName.Length == 0 ? null : s.SignInName),
            },
            SetMemberStep s => new SetMember(At(s.Site), admin, s.Relation switch
            {
                "ProjectMembership" => new Relation.ProjectMembership(E(s.Subject), E(s.Object!), s.Role ?? ProjectRole.None),
                "LocalGroupMembership" => new Relation.LocalGroupMembership(E(s.Subject), E(s.Object!), s.Flag),
                "LabelAssignment" => new Relation.LabelAssignment(E(s.Subject), E(s.Object!), s.Flag),
                "RoleAssignment" => new Relation.RoleAssignment(E(s.Subject), s.SystemRole ?? SystemRole.ProjectCreator, s.Flag),
                "ProjectModelPolicyEntry" => new Relation.ProjectModelPolicyEntry(E(s.Subject), E(s.Object!), s.Flag),
                _ => new Relation.ModelProfileAccessEntry(E(s.Subject), E(s.Object!), s.Flag),
            }),
            CreateModelProfileStep s => new CreateModelProfile(At(s.Site), admin, new ModelProfileSpec(s.Name, s.Role, s.Backend, s.Identity) { EmbeddingSpace = Opt(s.Space) }),
            UpdateModelProfileStep s => new UpdateModelProfile(At(s.Site), admin, E(s.Profile))
            {
                IsRetired = s.Retired is { } r ? r : Edit<bool>.Unchanged,
                IdentityVerified = s.Verified is { } ver ? ver : Edit<bool>.Unchanged,
            },
            SetProjectPolicyStep s => new SetPolicy(At(s.Site), admin, new Policy.ProjectModelPolicy(E(s.Project))
            {
                IsRestricted = s.Restricted is { } r ? r : Edit<bool>.Unchanged,
                DefaultProfile = s.DefaultProfile is null ? Edit<EntityRef?>.Unchanged : Edit<EntityRef?>.To(s.DefaultProfile.Length == 0 ? null : E(s.DefaultProfile)),
            }),
            SetProfileAccessStep s => new SetPolicy(At(s.Site), admin, new Policy.ModelProfileAccess(E(s.Profile), s.Restricted)),
            WriteAuditEventStep s => new WriteAuditEvent(At(s.Site), admin, s.Class, s.Action) { Target = Opt(s.Target) },
            CreateChunkingConfigurationStep s => new CreateChunkingConfiguration(At(s.Site), admin, new ChunkingSettings("cl100k", 200 + (100 * s.Variant), 400 + (100 * s.Variant), 20)),
            CreateEmbeddingSpaceStep s => new CreateEmbeddingSpace(At(s.Site), admin, new EmbeddingSpaceSpec(s.Backend, s.Identity, "cosine", s.Dimensions)),
            SetActiveConfigurationStep s => new SetGlobalSetting(At(s.Site), admin, SettingKeys.ActiveChunkingConfigurationId, E(s.Configuration).Id.ToString()),
            SetEmbeddingRoleStep s => new SetEmbeddingRole(At(s.Site), admin, E(s.Space), E(s.Profile), s.Role),
            PublishGenerationStep s => new PublishGeneration(At(s.Site), Sim.Jobs, E(s.Source), E(s.Root), s.Extractor, s.Chunker, E(s.Configuration), new ValueList<string>(s.Chunks)),
            PublishEmbeddingsStep s => new PublishEmbeddings(At(s.Site), Sim.Jobs, E(s.Source), E(s.Root), E(s.Generation), E(s.Space))
            {
                EmbeddedOutputHash = s.OtherHash ? GenerationOutput.Of(["another text " + s.Id.ToString(CultureInfo.InvariantCulture)]) : null,
                VectorSeed = s.VectorSeed,
            },
            CreateConversationStep s => new CreateConversation(At(s.Site), ActorOr(s.Owner), s.Kind),
            AddMessageStep s => new AddMessage(At(s.Site), ActorOr(s.Actor), E(s.Conversation), s.Role, s.Content)
            {
                InReplyTo = Opt(s.InReplyTo),
                PromptSources = new ValueList<PromptSource>(s.Sources.Select(x => x.Split('|')).Select(p => new PromptSource(E(p[0]), E(p[1])))),
                Citations = new ValueList<CitationSpec>(s.Citations.Select(x => x.Split('|')).Select(p =>
                    new CitationSpec(E(p[0]), E(p[1]), E(p[2]), int.Parse(p[3], CultureInfo.InvariantCulture), "quoted " + s.Sym))),
            },
            DeleteConversationStep s => new DeleteConversation(At(s.Site), ActorOr(s.Actor), E(s.Conversation)),
            ExpungeStep s => new Expunge(At(s.Site), admin, new ExpungeTarget.Entities(new ValueList<EntityRef>(s.Targets.Select(E))), "reason " + s.Id.ToString(CultureInfo.InvariantCulture)),
            ExpungeConversationsOfStep s => new Expunge(At(s.Site), admin, new ExpungeTarget.ConversationsOf(E(s.Principal))
            {
                Kind = s.Kind,
                ActiveFrom = s.FromDay is { } from ? Sim.Spec.Start.AddDays(from) : null,
                ActiveTo = s.ToDay is { } to ? Sim.Spec.Start.AddDays(to) : null,
            }, "conversations " + s.Id.ToString(CultureInfo.InvariantCulture)),
            DismissFlagStep s => await Dismiss(s, At(s.Site), E(s.Conversation)),
            ConfigurePeerStep s => new ConfigurePeer(At(s.Site), admin, At(s.Peer), s.Action),
            RegisterPeerStep s => RegisterOf(s, At(s.Site), At(s.Peer), ref missing),
            AcceptSkewStep s => new AcceptSkew(At(s.Site), admin, At(s.Origin)),
            RunJobStep s => new RunJob(At(s.Site), s.Job),
            SetBuildStep s => new SetBuild(At(s.Site), BuildOf(s.Build)),
            ClockChangeStep s => new ChangeClock(s.Site is null ? null : At(s.Site), ClockOf(s)),
            LinkStep s => new SetLink(At(s.A), At(s.B), s.Up),
            PullStep s => PullOf(s, At(s.Puller), At(s.Responder), ref missing),
            SettleStep s => new Settle { MaxRounds = s.MaxRounds },
            ForgeStep s => Change(s.Change) is { } original
                ? new DeliverForged(At(s.Receiver), original, s.Forgery switch
                {
                    "Reused" => new Forgery.ReusedCoordinates(),
                    "Other" => new Forgery.OtherCoordinates(),
                    "Second" => new Forgery.SecondWrite(),
                    "MaximalCounter" => new Forgery.MaximalCounter(),
                    "Scope" => new Forgery.OtherScope(PurgeScope.Empty),
                    "Identifier" => new Forgery.OtherIdentifier(NeverArrives.Id),
                    _ => new Forgery.ExtraDependency(NeverArrives),
                })
                : null,
            ForgeInLogStep s => Change(s.Change) is { } place && Change(s.Original) is { } content ? new ForgeInLog(At(s.Site), place, content, new Forgery.OtherCoordinates()) : null,
            TakeBackupStep s => new TakeBackup(At(s.Site)),
            PutBackStep s => _backups.TryGetValue(s.Backup, out var putBack) ? new PutBack(putBack) : null,
            RestoreBackupStep s => _backups.TryGetValue(s.Backup, out var backup)
                ? new RestoreBackup(backup)
                {
                    Rejoin = s.Rejoin,
                    StopBeforeReplay = s.Stop,
                    ReplaceInstance = s.Replace,
                    OpenDegradedIfUnreachable = s.Degraded,
                    WallClockOffset = s.OffsetSeconds is { } o ? TimeSpan.FromSeconds(o) : null,
                }
                : null,
            EnableReplicationStep s => new EnableReplication(At(s.Site)) { StopBeforeReplay = s.Stop },
            CompleteRestoreStep s => new CompleteRestore(At(s.Site)),
            ExportSeedStep s => new ExportSeed(At(s.Site)),
            ForgeSeedStep s => _seeds.TryGetValue(s.Seed, out var carried) ? new ForgeSeed(carried, E(s.Generation), new ValueList<ChunkContent>(s.Chunks.Select(ChunkContent.OfText))) : null,
            SeedSiteStep s => _seeds.TryGetValue(s.Seed, out var seed)
                ? new SeedSite(seed, At(s.Rebuild)) { StopBeforeReplay = s.Stop, WallClockOffset = s.OffsetSeconds is { } o ? TimeSpan.FromSeconds(o) : null }
                : null,
            StopInstanceStep s => new StopInstance(At(s.Site)),
            StartInstanceStep s => new StartInstance(At(s.Site)),
            _ => throw new NotSupportedException($"The world does not perform {step.GetType().Name} itself."),
        };

        if (missing is not null)
        {
            return Built.Skip(missing);
        }


        if (action is null)
        {
            return Built.Skip("unresolved reference");
        }

        if (await Guard(action) is { } why)
        {
            return Built.Skip(why);
        }

        return Built.Of(action is ConfigurePeer { Action: PeerAction.Register } register
            ? await WithPrunedChanges(register, step.Id, (step as ConfigurePeerStep)?.PrunedChanges ?? (step as RegisterPeerStep)?.PrunedChanges, (step as RegisterPeerStep)?.PrunedOff ?? 0) : action);
    }

    /// <summary>
    /// What the contract says a test must not ask (the harness would throw, which is no rule's
    /// answer): a job or a build on a stopped instance, a pull between instances of one site, a
    /// forgery of a change no instance holds, a seed rebuilding the site that exported it.
    /// </summary>
    private async Task<string?> Guard(SimulationAction action)
    {
        switch (action)
        {
            case RunJob run when !await IsRunning(run.Site):
                return "stopped " + run.Site;
            case SetBuild set when !await IsRunning(set.Site):
                return "stopped " + set.Site;
            case EnableReplication enable when !await IsRunning(enable.Site):
                return "stopped " + enable.Site;
            case CompleteRestore complete when !await IsRunning(complete.Site):
                return "stopped " + complete.Site;
            case ExportSeed export when !await IsRunning(export.Exporter):
                return "stopped " + export.Exporter;
            case ExportSeed export when (await Observe.Replication(export.Exporter)).Mode == SiteMode.GoneBack:
                // The contract on ExportSeed (I-10, decision 95): an instance that has gone back gives no seed.
                return "gone back " + export.Exporter;
            case ExportSeed export when !HasAdopted(export.Exporter) || (await Observe.Replication(export.Exporter)).RestoreStep == RestoreStep.PrunedHistory:
                // Decision 49: exporting a seed is defined only for an instance that has adopted an incarnation.
                return "not adopted " + export.Exporter;
            case RestoreBackup restore when await WouldWaitOnEachOther(restore.Backup.Site, !restore.Rejoin):
                return "excluded by F63: two restores would wait on each other";
            case RestoreBackup { Rejoin: true } restore when await PeerWaitsToBeSeeded(restore.Backup.Site):
                return "excluded by F73: a rejoining restore whose only peer waits to be seeded or restored";
            case DeliverForged { Forgery: Forgery.SecondWrite } second when !await IsCreationOfHistory(second.Original):
                // Decision 49: SecondWrite is defined only for a creation of a row of user history.
                return "not a creation of user history";
            case Pull pull when pull.Puller.Name == pull.Responder.Name:
                return "one site";
            case SetLink link when link.A.Name == link.B.Name:
                return "one site";
            case ConfigurePeer peer when peer.Peer.Name == peer.Site.Name:
                return "one site";
            case SeedSite seed when seed.Seed.Exporter.Name == seed.Rebuild.Name:
                return "seed of itself";
            case DeliverForged forged when !await AnyHolds(forged.Original):
                return "no instance holds the original";
            case DeliverForged { Forgery: Forgery.OtherCoordinates or Forgery.SecondWrite } forged when await HoldsTheMessageOf(forged.Receiver, forged.Original):
                // Decision 145: a seeded site holds the message and no copy of its creation. The row says which creation made it, so the forgery is judged as at one that has both,
                // and only there can it come redacted to a site that holds the message whole.
                return null;
            case DeliverForged forged when !(await Observe.Log(forged.Receiver)).Changes.Any(c => c.Envelope.Id == forged.Original.Id):
                // A forgery of a change its receiver has not received yet creates the row there under
                // the forged coordinates, and the genuine creation is then the fault: the two sites
                // differ by design of the attack. The fuzzer forges only changes the receiver holds.
                return "the receiver does not hold the original";
            case DeliverForged { Forgery: Forgery.ReusedCoordinates } reused when !HasAdopted(reused.Receiver)
                || (await Observe.Replication(reused.Receiver)).RestoreStep == RestoreStep.PrunedHistory:
                // E11: the cursors of an instance that has adopted no incarnation are not defined, so the guard below may not read them.
                return "not adopted " + reused.Receiver;
            case DeliverForged { Forgery: Forgery.ReusedCoordinates } reused when !await ReceivedThrough(reused.Receiver, reused.Original):
                // Decision 95: a forgery that reuses coordinates is defined only where the receiver has received the stream
                // through the original. Holding the row says so, but for a put back: checked against the cursor as well.
                return "the receiver has not received the stream through the original";
            default:
                return null;
        }
    }

    /// <summary>Whether the original is a message's creation and the receiver's row of the message records it as such (N-3).</summary>
    private async Task<bool> HoldsTheMessageOf(SiteRef receiver, ChangeRef original) =>
        (await Observe.State(receiver)).Registers.Messages.Values.Any(m => m.Origin == original.Coordinates);

    /// <summary>
    /// Decision 95: whether the receiver has received the original's stream through it: its writer, holding it in the stream it
    /// writes under, or a received cursor at or past it, with the change held there.
    /// </summary>
    private async Task<bool> ReceivedThrough(SiteRef receiver, ChangeRef original)
    {
        var state = await Observe.Replication(receiver);
        var stream = original.Coordinates.Stream;
        if (stream == new OriginStream(state.Site, state.CurrentIncarnation))
        {
            return true;
        }

        return state.Cursors.TryGetValue(stream, out var cursor) && cursor.Received >= original.Coordinates.Sequence;
    }

    /// <summary>The convergence point under way.</summary>
    public int ConvergingAt { get; set; }

    /// <summary>What registering a peer again has to acknowledge, by the harness's own count (K-4).</summary>
    public RegisteredAgain RegisteredAgain { get; }

    /// <summary>
    /// A registration again past pruned changes: its step (a convergence point's own among them), the number counted, the one the history states, and what is wrong, if anything, with the
    /// answer to the same request made first without the number.
    /// </summary>
    public sealed record PastPruned(int Step, long Counted, long? Stated, string? Unasked = null);

    /// <summary>The registrations again of this world that had changes to acknowledge, in the order they were asked. The oracle reads and clears them after each step.</summary>
    public List<PastPruned> RegisteredPastPruned { get; } = [];

    /// <summary>The refusals of a registration again whose number of pruned changes is not the harness's count, and the registrations that took another. The oracle reads and clears them after each step.</summary>
    public List<string> WrongNumbers { get; } = [];

    /// <summary>The registration with the number of changes pruned that the peer may lack: the one stated, or else the one counted (<see cref="RegisteredAgain"/>), <paramref name="off"/> beside it.</summary>
    public async Task<ConfigurePeer> WithPrunedChanges(ConfigurePeer register, int step, long? stated, long off = 0)
    {
        var counted = await RegisteredAgain.Pruned(register.Site);
        if (counted > 0 || stated is not null)
        {
            RegisteredPastPruned.Add(new PastPruned(step, counted, stated, counted > 0 ? await AskedForNothing(register, counted) : null));
        }

        return register with { AcknowledgedPrunedChanges = (stated ?? (counted > 0 ? counted : null)) + off };
    }

    /// <summary>
    /// K-4: "It is refused until the operator acknowledges that number". A site that counted none would take any number, so a right one given at once would hide it: the same request is made first
    /// without the number, and its refusal has to give the harness's count. A refusal of another kind comes before this one, and says nothing of it. The refused request changes nothing, which the
    /// comparison holds. It is not a step's: neither the ledger nor what the harness keeps of the world hears of it. It is asked of both sides, and is not
    /// made idle by the comparison: a side without the rule, or both, would take the right number and register, and nothing else would differ.
    /// </summary>
    private async Task<string?> AskedForNothing(ConfigurePeer register, long counted)
    {
        var refusal = (await Sim.Act(register with { AcknowledgedPrunedChanges = null })).Refusal;
        return refusal is null ? string.Create(CultureInfo.InvariantCulture, $"registered, where {counted} are counted")
            : refusal.Kind == RefusalKind.Unacknowledged && refusal.PrunedChanges != counted
                ? string.Create(CultureInfo.InvariantCulture, $"refused with {refusal.PrunedChanges?.ToString(CultureInfo.InvariantCulture) ?? "no number"}, where {counted} are counted")
            : null;
    }

    private ConfigurePeer? RegisterOf(RegisterPeerStep step, SiteRef site, SiteRef peer, ref string? missing)
    {
        long? acknowledged = null;
        if (step.Acknowledge != "None")
        {
            if (PurgesShown(site, peer.Name) is not { } shown)
            {
                missing ??= "no number of purges shown";
                return null;
            }

            acknowledged = step.Acknowledge switch
            {
                "Exact" => shown,
                "High" => shown + 1,
                _ => shown - 1,
            };
        }

        return new ConfigurePeer(site, Sim.Administrator, peer, PeerAction.Register) { AcknowledgedPurges = acknowledged };
    }

    /// <summary>The name of the site a backup was taken of, if the history took it.</summary>
    /// <summary>The symbol the history gave a backup, or null for one the world made itself.</summary>
    public string? BackupSym(BackupRef backup) => _backups.Where(b => b.Value == backup).Select(b => b.Key).FirstOrDefault();

    public string? BackupSite(string sym) => _backups.TryGetValue(sym, out var backup) ? backup.Site.Name : null;

    /// <summary>An instance refused by the pruned-history check, or loaded and not adopted (decision 51, finding 86).</summary>
    public async Task<bool> HasNoIncarnation(SiteRef site) =>
        await IsRunning(site) && (!HasAdopted(site) || (await Observe.Replication(site)).RestoreStep == RestoreStep.PrunedHistory);

    private async Task<bool> IsCreationOfHistory(ChangeRef change)
    {
        foreach (var site in Sim.Sites)
        {
            if ((await Observe.Log(site)).Changes.FirstOrDefault(c => c.Envelope.Id == change.Id) is { } stored)
            {
                var type = stored.Envelope.Type;
                return (type.Entity.IsRevisionKind && type.Operation == OperationKind.AddRevision)
                    || (type.Operation == OperationKind.Create && (type.Entity == EntityKind.Message || type.Entity == EntityKind.AuditEvent));
            }
        }

        return false;
    }

    private async Task<bool> AnyHolds(ChangeRef change)
    {
        foreach (var site in Sim.Sites)
        {
            if ((await Observe.Log(site)).Changes.Any(c => c.Envelope.Id == change.Id))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The entity a change wrote, read from the log of whichever instance holds it.</summary>
    public async Task<EntityRef?> EntityOfChange(ChangeRef change)
    {
        foreach (var site in Sim.Sites)
        {
            if ((await Observe.Log(site)).Changes.FirstOrDefault(c => c.Envelope.Id == change.Id) is { } stored)
            {
                return stored.Envelope.Entity;
            }
        }

        return null;
    }

    private async Task<SimulationAction?> Dismiss(DismissFlagStep step, SiteRef site, EntityRef conversation)
    {
        if (Written(step.Request) is not { Count: > 0 } changes || await EntityOfChange(changes[^1]) is not { } request)
        {
            return null;
        }

        return new DismissConversationFlag(site, Sim.Administrator, conversation, request);
    }

    private Pull? PullOf(PullStep step, SiteRef puller, SiteRef responder, ref string? missing)
    {
        PullSelection selection;
        switch (step.Selection)
        {
            case "Handshake":
                selection = new PullSelection.HandshakeOnly();
                break;
            case "Through" or "InOrder" or "Batch":
                var refs = new List<ChangeRef>();
                foreach (var symbol in step.Changes)
                {
                    if (Change(symbol) is { } change)
                    {
                        refs.Add(change);
                    }
                }

                if (refs.Count == 0)
                {
                    missing ??= "unresolved changes";
                    return null;
                }

                selection = step.Selection switch
                {
                    "Through" => new PullSelection.Through(refs[0]),
                    "InOrder" => new PullSelection.InOrder(new ValueList<ChangeRef>(refs)),
                    _ => new PullSelection.Batch(refs[0].Coordinates.Stream, Math.Max(1, step.Count)),
                };
                break;
            case "RandomOrder":
                selection = new PullSelection.RandomOrder((ulong)step.Seed);
                break;
            default:
                selection = new PullSelection.Everything();
                break;
        }

        return new Pull(puller, responder, selection) { BatchSize = step.BatchSize, DeliverTwice = step.Twice, StopAfterApplying = step.StopAfter };
    }

    private ClockStep ClockOf(ClockChangeStep step) => step.Kind switch
    {
        "Jump" => new ClockStep.JumpWallClock(TimeSpan.FromSeconds(step.Seconds)),
        "Set" => new ClockStep.SetWallClock(Sim.Spec.Start.AddSeconds(step.Seconds)),
        "Suspend" => new ClockStep.Suspend(TimeSpan.FromSeconds(step.Seconds)),
        "Restart" => new ClockStep.RestartService(TimeSpan.FromSeconds(step.Seconds)),
        "Reboot" => new ClockStep.Reboot(TimeSpan.FromSeconds(step.Seconds), step.Flag) { WallClockError = TimeSpan.FromSeconds(step.ErrorSeconds) },
        "OsFlag" => new ClockStep.SetOperatingSystemSynchronised(step.Flag),
        _ => new ClockStep.Elapse(TimeSpan.FromSeconds(step.Seconds)),
    };

    public static SiteBuild BuildOf(string build)
    {
        var parts = build.Split(':');
        return parts[0] switch
        {
            "Unknown" => SiteBuild.Current with
            {
                UnknownChangeTypes = new ValueSet<ChangeType>(parts[1].Split('+').Select(t => new ChangeType(new EntityKind(t.Split('.')[0]), new OperationKind(t.Split('.')[1])))),
            },
            "Removal" => SiteBuild.Current with
            {
                RemovalVersions = new ValueMap<EntityKind, RemovalVersion>([new(new EntityKind(parts[1]), new RemovalVersion(int.Parse(parts[2], CultureInfo.InvariantCulture)))]),
            },
            "Rules" => new SiteBuild(new RuleVersions(
                new RuleVersion(int.Parse(parts[1], CultureInfo.InvariantCulture)), new RuleVersion(int.Parse(parts[2], CultureInfo.InvariantCulture)))),
            _ => SiteBuild.Current,
        };
    }
}
