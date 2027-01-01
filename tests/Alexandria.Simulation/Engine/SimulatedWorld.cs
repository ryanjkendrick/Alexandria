using System.Globalization;
using System.Reflection;
using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Engine;

/// <summary>
/// A world of simulated sites driven through the site host. It builds instances, moves clocks,
/// moves bytes and chooses orders, all from the world's seed; everything a rule decides is asked of
/// the host. Specification tests use it only as <see cref="ISimulation"/>; <see cref="Trace"/> is
/// for the engine's own tests.
/// </summary>
public sealed partial class SimulatedWorld : ISimulation, ISimulationObserver
{
    private static readonly MethodInfo s_performWrite =
        typeof(SimulatedWorld).GetMethod(nameof(PerformWrite), BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static readonly MethodInfo s_interrupt =
        typeof(SimulatedWorld).GetMethod(nameof(Interrupt), BindingFlags.NonPublic | BindingFlags.Instance)!;

    private readonly ISiteProduct _product;
    private readonly ISiteDatabaseProvider _databases;
    private readonly TimeSpan _raceWatchdog;
    private readonly TimeSpan _threadedRaceWatchdog;
    private readonly SeededRandom _engineRandom;
    private readonly WorldInterleaving _interleaving = new();
    private readonly Lock _gate = new();
    private readonly List<Instance> _instances = [];
    private readonly List<Link> _links = [];
    private readonly List<Backup> _backups = [];
    private readonly List<HeldSeed> _seeds = [];
    private readonly List<string> _trace = [];
    private readonly WorldIdentifierCounter _identifierCounter = new();
    private SiteDirectory _directory = new([]);
    private DateTimeOffset _worldTime; // under _gate: a clock step of one action of a race and a restore of the other may meet
    private EntityRef? _administrator;
    private EntityRef? _administratorOfSecond; // where the second site is initialised by itself
    private EntityRef? _jobs;
    private int _acting;
    private bool _verifying;

    internal SimulatedWorld(ISiteProduct product, ISiteDatabaseProvider databases, WorldSpec spec, TimeSpan raceWatchdog, TimeSpan threadedRaceWatchdog)
    {
        _product = product;
        _databases = databases;
        _raceWatchdog = raceWatchdog;
        _threadedRaceWatchdog = threadedRaceWatchdog;
        Spec = spec;
        _engineRandom = new SeededRandom(SeededRandom.Derive(spec.Seed, "engine"));
        _worldTime = spec.Start;
    }

    public WorldSpec Spec { get; }

    public ValueList<SiteRef> Sites
    {
        get
        {
            lock (_gate)
            {
                return new ValueList<SiteRef>(Ordered(_instances).Select(i => i.Ref));
            }
        }
    }

    public EntityRef Administrator => _administrator ?? throw new InvalidOperationException("The world is not built.");

    public EntityRef AdministratorOf(SiteRef site) =>
        site.Name == Spec.Sites[1].Name && _administratorOfSecond is { } ofSecond ? ofSecond : Administrator;

    public EntityRef Jobs => _jobs ?? throw new InvalidOperationException("The world is not built.");

    public ISimulationObserver Observe => this;

    /// <summary>
    /// An instrument's hook, not part of the contract: awaited at the interleaving point every host
    /// passes immediately before it begins a transaction at any instance of this world (<see
    /// cref="IInterleaving.Yield"/>), outside a race only. It may only observe, through
    /// <see cref="Observe"/>; what it observes there is what every earlier transaction committed. The
    /// fuzzer's trace uses it to show what each transaction recorded, so that a change released from
    /// the buffer is shown in the transaction that released it (P0-17, round thirteen).
    /// </summary>
    public Func<ValueTask>? BeforeEachTransaction
    {
        get => _interleaving.Observer;
        set => _interleaving.Observer = value;
    }

    /// <summary>World time, from which a new instance's machine is set (see <see cref="ChangeClock"/>).</summary>
    private DateTimeOffset WorldTime
    {
        get
        {
            lock (_gate)
            {
                return _worldTime;
            }
        }
    }

    /// <summary>
    /// Every action, outcome and decision of the engine so far, formatted without regard to culture.
    /// Two worlds with the same seed and the same actions have equal traces.
    /// </summary>
    public IReadOnlyList<string> Trace
    {
        get
        {
            lock (_gate)
            {
                return [.. _trace];
            }
        }
    }

    public async Task<TResult> Act<TResult>(SimulationAction<TResult> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_verifying)
        {
            throw new InvalidOperationException("A race's Verify must only observe; it may not act.");
        }

        if (Interlocked.CompareExchange(ref _acting, 1, 0) != 0)
        {
            throw new InvalidOperationException(
                "The world runs one action at a time, in the order the test awaits them; use Race to run two together.");
        }

        try
        {
            return await Traced(action);
        }
        finally
        {
            Volatile.Write(ref _acting, 0);
        }
    }

    public async ValueTask DisposeAsync()
    {
        List<Instance> instances;
        List<Backup> backups;
        lock (_gate)
        {
            instances = [.. _instances];
            backups = [.. _backups];
            _instances.Clear();
            _backups.Clear();
        }

        // Everything is disposed even when something fails to dispose; the failures are thrown after.
        var failures = new List<Exception>();
        foreach (var disposable in instances.SelectMany(i => new IAsyncDisposable?[] { i.Host, i.Database })
            .Concat(backups.Select(b => b.Snapshot)))
        {
            try
            {
                if (disposable is not null)
                {
                    await disposable.DisposeAsync();
                }
            }
            catch (Exception e)
            {
                failures.Add(e);
            }
        }

        if (failures.Count == 1)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failures[0]);
        }

        if (failures.Count > 1)
        {
            throw new AggregateException("Disposing the world failed more than once.", failures);
        }
    }

    // ---- Building the world -----------------------------------------------------------------

    /// <summary>
    /// The first site is initialised with the bootstrap administrator and, with RegisterPeers,
    /// registers the second; the second is seeded from it and completes. Loading the seed registers
    /// the first at the second (the product's adoption does it), so the engine registers nothing
    /// there, and with RegisterPeers = false only the first site has no peer. The link is up while
    /// this happens and is then set as the spec says. The second site must end open. It then holds
    /// changes the first has not pulled (its adoption, its registration): the build does not settle,
    /// so that a world needs no exchange to exist. With SecondSiteInitialised the second site is
    /// initialised as the first is, and the engine registers nobody.
    /// </summary>
    internal async Task Build(CancellationToken cancellationToken)
    {
        var random = new SeededRandom(SeededRandom.Derive(Spec.Seed, "site identifiers"));
        var ids = Spec.Sites.Select(s => s.Id ?? new SiteId(random.NextGuid())).ToArray();
        if (ids[0] == ids[1])
        {
            throw new ArgumentException("The two sites of a world have different identifiers.");
        }

        _directory = new SiteDirectory(Spec.Sites.Select((s, i) => (s.Name, ids[i])));
        var (firstSpec, secondSpec) = (Spec.Sites[0], Spec.Sites[1]);
        var secondRef = new SiteRef(secondSpec.Name);

        var first = await CreateInstance(
            firstSpec.Name, Spec.Start + firstSpec.WallClockOffset, firstSpec.Build ?? SiteBuild.Current,
            await _databases.Create(), linksFrom: null);
        var bootstrap = await Bring(first, nameof(ISiteHost.Initialise), h => h.Initialise());
        _administrator = bootstrap.Administrator;
        _jobs = bootstrap.Jobs;
        Record($"initialised {first}: {Describe(bootstrap)}");
        if (Spec.SecondSiteInitialised)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var apart = await CreateInstance(
                secondSpec.Name, Spec.Start + secondSpec.WallClockOffset, secondSpec.Build ?? SiteBuild.Current,
                await _databases.Create(), linksFrom: null);
            var ofSecond = await Bring(apart, nameof(ISiteHost.Initialise), h => h.Initialise());
            _administratorOfSecond = ofSecond.Administrator;
            Record($"initialised {apart}: {Describe(ofSecond)}");
            SetLinkState(first.Ref, apart.Ref, Spec.Connected);
            Record($"world built: sites {_directory}, each initialised by itself, connected {Spec.Connected}");
            return;
        }

        if (Spec.RegisterPeers)
        {
            await Register(first, secondRef);
        }

        cancellationToken.ThrowIfCancellationRequested();
        SetLinkState(first.Ref, secondRef, isUp: true);
        var seed = await first.RequireHost.ExportSeed();
        var second = await CreateInstance(
            secondSpec.Name, Spec.Start + secondSpec.WallClockOffset, secondSpec.Build ?? SiteBuild.Current,
            await _databases.Create(), linksFrom: null);
        var report = await Bring(second, nameof(ISiteHost.LoadSeed), h => h.LoadSeed(seed, ChannelToPeer(second)));
        Record($"seeded {second}: {Describe(report)}");
        var step = nameof(ISiteHost.LoadSeed);
        if (report.Step == RestoreStep.Adopted)
        {
            // Nothing was written at the first site since its export, so the high-water mark is the
            // seed's own cursors and a replay would bring nothing: the restore is completed at once.
            report = await second.RequireHost.CompleteRestore();
            step = nameof(ISiteHost.CompleteRestore);
            Record($"completed {second}: {Describe(report)}");
        }

        if (report.Step != RestoreStep.Open)
        {
            throw new InvalidOperationException(
                $"{second} did not open while the world was built: {step} answered {report.Step}.");
        }

        SetLinkState(first.Ref, second.Ref, Spec.Connected);
        Record($"world built: sites {_directory}, connected {Spec.Connected}");
    }

    private async Task Register(Instance site, SiteRef peer)
    {
        var outcome = await site.RequireHost.Write(new ConfigurePeer(site.Ref, Administrator, peer, PeerAction.Register));
        Record($"{site} registered {peer}: {Describe(outcome)}");
        if (!outcome.IsCommitted)
        {
            throw new InvalidOperationException($"{site} refused to register {peer} while the world was built: {outcome.Refusal}.");
        }
    }

    /// <summary>
    /// Registers a new instance of a site and creates its host, not started: the procedure that
    /// brings it into being starts it (see <see cref="Bring{T}"/>). The database is the instance's from
    /// the start: if the instance cannot be registered, the database is disposed here, since the world's
    /// disposal would not find it.
    /// </summary>
    private async Task<Instance> CreateInstance(
        string name, DateTimeOffset wall, SiteBuild build, SiteDatabase database, Instance? linksFrom)
    {
        Instance instance;
        try
        {
            var siteSpec = Spec.Sites.First(s => s.Name == name);
            lock (_gate)
            {
                var number = _instances.Where(i => i.Ref.Name == name).Select(i => i.Ref.Instance).DefaultIfEmpty(0).Max() + 1;
                var reference = new SiteRef(name, number);
                var clock = new MachineClock(wall, NewBoot(), siteSpec.OperatingSystemSynchronised);
                instance = new Instance(reference, _directory.IdOf(reference), clock, database, build, new InstanceInterleaving(_interleaving));
                _instances.Add(instance);
            }
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }

        if (linksFrom is not null)
        {
            CopyLinks(linksFrom.Ref, instance.Ref);
        }

        IRandomSource random = new SeededRandom(SeededRandom.Derive(Spec.Seed, "instance " + name, instance.Ref.Instance));
        if (Spec.OrderedIdentifiers)
        {
            random = new WorldOrderedRandomSource(random, _identifierCounter, Spec.OrderedIncarnationsFall);
        }

        var sources = new SiteSources(
            instance.Clock.WallClock,
            instance.Clock,
            instance.Clock,
            Spec.OrderedIdentifiers
                ? new WorldOrderedIdentifierSource(instance.Clock.WallClock, random, _identifierCounter, Spec.OrderedIdentifiersFall)
                : new Version7IdentifierSource(instance.Clock.WallClock, random),
            random);
        var context = new SiteHostContext(
            instance.Ref, instance.Site, _directory, database, sources, build, Spec.Settings, instance.Interleaving);
        instance.Host = _product.CreateHost(context);
        Record($"created {instance}: {instance.Clock}, build {Describe(build.Rules)}");
        return instance;
    }

    /// <summary>
    /// Runs the procedure that brings a new instance into being and starts its service
    /// (initialising, loading a seed, restoring a backup). The instance counts as running from the
    /// moment it is called, so that it can reach its peer; if the procedure fails, it does not.
    /// </summary>
    private async Task<T> Bring<T>(Instance instance, string procedure, Func<ISiteHost, Task<T>> run)
    {
        instance.IsRunning = true;
        try
        {
            var result = await run(instance.RequireHost);
            Record($"started {instance} by {procedure}: {instance.Clock}");
            return result;
        }
        catch
        {
            instance.IsRunning = false;
            throw;
        }
    }

    private BootId NewBoot() => new(_engineRandom.NextGuid());

    // ---- Performing actions -----------------------------------------------------------------

    private async Task<TResult> Traced<TResult>(SimulationAction<TResult> action)
    {
        Record($"act {Describe(action)}");
        try
        {
            var result = await Perform(action);
            Record($"=> {Describe(result)}");
            return result;
        }
        catch (SiteHostNotImplementedException e)
        {
            Record($"not implemented: {e.Member}");
            throw Missing(e);
        }
    }

    private async Task<TResult> Perform<TResult>(SimulationAction<TResult> action)
    {
        if (WrittenType(action.GetType()) is { } written)
        {
            return await (Task<TResult>)s_performWrite.MakeGenericMethod(written).Invoke(this, [action])!;
        }

        if (action.GetType() is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(Interrupted<>))
        {
            return await (Task<TResult>)s_interrupt.MakeGenericMethod(type.GetGenericArguments()).Invoke(this, [action])!;
        }

        object result = action switch
        {
            RunJob a => await RunJob(a),
            SetBuild a => await SetBuild(a),
            ChangeClock a => await ChangeClock(a),
            SetLink a => SetLink(a),
            Pull a => await Pull(a),
            Settle a => await Settle(a),
            DeliverForged a => await DeliverForged(a),
            ForgeInLog a => await ForgeInLog(a),
            ForgeHeldChunks a => await ForgeHeldChunks(a),
            ForgeServedChunks a => await ForgeServedChunks(a),
            ForgeSeed a => await ForgeSeed(a),
            TakeBackup a => await TakeBackup(a),
            PutBack a => await PutBack(a),
            RestoreBackup a => await RestoreBackup(a),
            EnableReplication a => await EnableReplication(a),
            CompleteRestore a => await CompleteRestore(a),
            ExportSeed a => await ExportSeed(a),
            SeedSite a => await SeedSite(a),
            StopInstance a => await StopInstance(a),
            StoreRunningTime a => await StoreRunningTime(a),
            StartInstance a => await StartInstance(a),
            _ => throw new NotSupportedException($"The engine does not know the action {action.GetType().Name}."),
        };
        return (TResult)result;
    }

    private static Type? WrittenType(Type type)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(SiteWrite<>))
            {
                return t.GetGenericArguments()[0];
            }
        }

        return null;
    }

    private async Task<WriteOutcome<T>> PerformWrite<T>(SiteWrite<T> write)
    {
        var instance = Get(write.Site);
        if (!instance.IsRunning)
        {
            var stopped = new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.Stopped };
            return new WriteOutcome<T>(default, stopped, ValueList<ChangeRef>.Empty);
        }

        return await instance.RequireHost.Write(write);
    }

    private async Task<JobReport> RunJob(RunJob run) => await RequireRunning(run.Site, nameof(RunJob)).RequireHost.RunJob(run.Job);

    /// <summary>
    /// Sets an instance's build. When the two actions of a race run on two threads, two builds set at one
    /// instance are set one at a time under its <see cref="Lifecycle"/>, so that the engine's record of the
    /// build and the host's are set in the same order (the review of P0-19, part 1, note 16).
    /// </summary>
    private async Task<Done> SetBuild(SetBuild set)
    {
        var instance = RequireRunning(set.Site, nameof(SetBuild));
        using (await Lifecycle(instance))
        {
            await instance.RequireHost.SetBuild(set.Build);
            instance.Build = set.Build;
            var unknown = string.Join(", ", set.Build.UnknownChangeTypes.Select(t => t.ToString()));
            Record($"recorded the build of {instance}: {Describe(set.Build.Rules)}, unknown [{unknown}]");
        }

        return default;
    }

    private async Task<Done> StoreRunningTime(StoreRunningTime store)
    {
        await RequireRunning(store.Site, nameof(StoreRunningTime)).RequireHost.StoreRunningTime();
        return default;
    }

    private async Task<Done> StopInstance(StopInstance stop)
    {
        await StopHost(Get(stop.Site));
        return default;
    }

    private async Task<Done> StartInstance(StartInstance start)
    {
        await StartHost(Get(start.Site));
        return default;
    }

    private async Task StopHost(Instance instance)
    {
        using (await Lifecycle(instance))
        {
            await StopHeld(instance);
        }
    }

    private async Task StartHost(Instance instance)
    {
        using (await Lifecycle(instance))
        {
            await StartHeld(instance);
        }
    }

    /// <summary>Stops a running instance; the caller holds its <see cref="Lifecycle"/>.</summary>
    private async Task StopHeld(Instance instance)
    {
        if (instance.IsRunning)
        {
            await instance.RequireHost.Stop();
            instance.IsRunning = false;
            Record($"stopped {instance}");
        }
    }

    /// <summary>Starts a stopped instance; the caller holds its <see cref="Lifecycle"/>.</summary>
    private async Task StartHeld(Instance instance)
    {
        if (!instance.IsRunning)
        {
            instance.IsStarting = true;
            try
            {
                await instance.RequireHost.Start();
                instance.IsRunning = true;
            }
            finally
            {
                instance.IsStarting = false;
            }

            Record($"started {instance}: {instance.Clock}");
        }
    }

    /// <summary>
    /// Makes a change of whether <paramref name="instance"/> runs, or of its build, one at a time, when the two
    /// actions of a race run on two threads (engine.md, "Races on two threads"): otherwise both could find it
    /// running and both stop it, or one start it while the other stops it. A host may wait for its turn inside
    /// Stop, Start or SetBuild (before a transaction) while it holds the lock; an action that must wait for the
    /// lock tells the scheduler so (<see cref="ThreadedParticipant.Blocking"/>), which then gives the holder its
    /// turn. Under the cooperative scheduler one action runs at a time and nothing is taken, as before.
    /// </summary>
    private async Task<IDisposable?> Lifecycle(Instance instance)
    {
        if (!_databases.RunsWritersConcurrently)
        {
            return null;
        }

        if (!instance.Lifecycle.Wait(0))
        {
            using (ThreadedParticipant.Current?.Blocking($"the lifecycle of {instance}, which the other action holds"))
            {
                await instance.Lifecycle.WaitAsync();
            }
        }

        return new Release(instance.Lifecycle);
    }

    private sealed class Release(SemaphoreSlim held) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                held.Release();
            }
        }
    }

    // ---- Observations -----------------------------------------------------------------------

    public Task<ReplicatedState> State(SiteRef site) => Read(site, h => h.State());

    public Task<ProjectionState> RecomputedProjections(SiteRef site) => Read(site, h => h.RecomputedProjections());

    public Task<DerivedDataState> Derived(SiteRef site) => Read(site, h => h.Derived());

    public Task<ReplicationState> Replication(SiteRef site) => Read(site, h => h.Replication());

    public Task<ChangeLogState> Log(SiteRef site) => Read(site, h => h.Log());

    public Task<SiteReport> Report(SiteRef site) => Read(site, h => h.Report());

    public Task<ValueList<RowRemoval>> Removals(SiteRef site) => Read(site, h => h.Removals());

    public async Task<TextOccurrences> FindText(TextScope scope, string marker)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(marker);
        try
        {
            switch (scope)
            {
                case TextScope.Site site:
                    return await _product.FindText(Get(site.Instance).Database, marker);
                case TextScope.SeedExport seed:
                    return await _product.FindText(GetSeed(seed.Seed).File, marker);
                case TextScope.Backup backup:
                    // The backup is searched in a fresh copy, so that searching changes nothing.
                    var copy = await _databases.Restore(GetBackup(backup.Taken).Snapshot);
                    await using (copy)
                    {
                        return await _product.FindText(copy, marker);
                    }

                default:
                    throw new NotSupportedException($"The engine does not know the scope {scope.GetType().Name}.");
            }
        }
        catch (SiteHostNotImplementedException e)
        {
            throw Missing(e);
        }
    }

    public async Task<SeedContents> Seed(SeedRef seed)
    {
        try
        {
            return await _product.DescribeSeed(GetSeed(seed).File);
        }
        catch (SiteHostNotImplementedException e)
        {
            throw Missing(e);
        }
    }

    public async Task<ReplicatedModelDescription> Model()
    {
        try
        {
            return await _product.Model();
        }
        catch (SiteHostNotImplementedException e)
        {
            throw Missing(e);
        }
    }

    private async Task<T> Read<T>(SiteRef site, Func<ISiteHost, Task<T>> read)
    {
        try
        {
            return await read(Get(site).RequireHost);
        }
        catch (SiteHostNotImplementedException e)
        {
            throw Missing(e);
        }
    }

    // ---- Bookkeeping ------------------------------------------------------------------------

    internal static NotImplementedException Missing(SiteHostNotImplementedException e) =>
        new($"{e.Message} The simulation cannot run this until it does.", e);

    private Instance Get(SiteRef site)
    {
        ArgumentNullException.ThrowIfNull(site);
        lock (_gate)
        {
            return _instances.FirstOrDefault(i => i.Ref == site)
                ?? throw new ArgumentException($"There is no instance {site} in this world.", nameof(site));
        }
    }

    private Instance RequireRunning(SiteRef site, string action)
    {
        var instance = Get(site);
        return instance.IsRunning
            ? instance
            : throw new InvalidOperationException($"{action} at {site}: the instance is stopped. Start it first.");
    }

    private List<Instance> OrderedInstances()
    {
        lock (_gate)
        {
            return Ordered(_instances);
        }
    }

    private static List<Instance> Ordered(IEnumerable<Instance> instances) =>
        [.. instances.OrderBy(i => i.Ref.Name, StringComparer.Ordinal).ThenBy(i => i.Ref.Instance)];

    private Backup GetBackup(BackupRef backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        lock (_gate)
        {
            return _backups.FirstOrDefault(b => b.Ref == backup)
                ?? throw new ArgumentException($"There is no backup {backup} in this world.", nameof(backup));
        }
    }

    private HeldSeed GetSeed(SeedRef seed)
    {
        ArgumentNullException.ThrowIfNull(seed);
        lock (_gate)
        {
            return _seeds.FirstOrDefault(s => s.Ref == seed)
                ?? throw new ArgumentException($"There is no seed export {seed} in this world.", nameof(seed));
        }
    }

    private void Record(FormattableString entry)
    {
        var text = entry.ToString(CultureInfo.InvariantCulture);
        lock (_gate)
        {
            _trace.Add(text);
        }
    }

    /// <summary>A value as text, the same whatever the culture of the machine.</summary>
    private static string Describe(object? value)
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            return value switch
            {
                null => "null",
                _ when value.GetType() is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(WriteOutcome<>) =>
                    DescribeOutcome(value, type),
                _ => value.ToString() ?? "null",
            };
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    // A refused WriteOutcome cannot print itself: its Value throws, by the contract's design.
    private static string DescribeOutcome(object outcome, Type type)
    {
        object? Member(string name) => type.GetProperty(name)!.GetValue(outcome);
        return $"WriteOutcome {{ Result = {Member("Result")}, Refusal = {Member("Refusal")}, Changes = {Member("Changes")}, Hlc = {Member("Hlc")} }}";
    }
}
