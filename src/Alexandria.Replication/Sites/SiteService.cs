using Alexandria.Core;
using Alexandria.Core.Clocks;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;

namespace Alexandria.Replication.Sites;

/// <summary>
/// One instance of a site: the product procedures a composition root, a command or a transport
/// calls (decision 17). Every rule is decided here or in <c>Alexandria.Core</c>; persistence is
/// behind <see cref="ISiteStore"/>, and time, identifiers and chance come only from the
/// <see cref="SiteEnvironment"/>. This part holds the life of the service and the local writes;
/// the seed and the adoption, the responder and the observations are in the other parts.
/// </summary>
public sealed partial class SiteService
{
    private readonly SiteEnvironment _environment;
    private readonly ISiteStore _store;
    private readonly ISequenceAllocator _transactions;
    private RunningSince? _running;

    public SiteService(SiteEnvironment environment, ISiteStore store)
    {
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _transactions = new KeepingRunTime(store.Transactions, () => _running is null ? null : CurrentRunTime());
    }

    public SiteEnvironment Environment => _environment;

    /// <summary>Whether the service runs.</summary>
    public bool IsRunning => _running is not null;

    // ---- The life of the service ------------------------------------------------------------

    /// <summary>
    /// Starts the service and initialises the first site of a mesh on an empty database, in one
    /// transaction: its first incarnation (I-1), its own site row, and the bootstrap System
    /// Administrator, a local user with a local credential that is not break-glass (no password set
    /// yet) and the system role, the principal background jobs act as, and an administrative audit
    /// event recording the initialisation. Its first start corroborates its time (T-5).
    /// </summary>
    public async Task<SiteBootstrapResult> Initialise(CancellationToken cancellationToken = default)
    {
        await _store.CreateSchema(cancellationToken);
        StartRunning(RunningTime.Zero);
        return await _transactions.Run(new InitialiseTransaction(this), cancellationToken);
    }

    /// <summary>Starts the service again with no peer to ask; see <see cref="Start(IPeerLink?, CancellationToken)"/>.</summary>
    public Task Start(CancellationToken cancellationToken = default) => Start(null, cancellationToken);

    /// <summary>
    /// Starts the service again on the database it ran on, and judges the time (T-5): within the
    /// boot it stopped in, the elapsed-time evidence stands and nothing happens; after a reboot the
    /// guard accepts the time or leaves it awaiting corroboration. A site loaded by a restore or a
    /// seed and not adopted, its adoption refused or interrupted, attempts the adoption again,
    /// asking <paramref name="peer"/> when there is one; it stays loaded if it is refused again. A
    /// build whose rule version differs from the one the stored projections were computed under
    /// re-projects first (P-9).
    /// </summary>
    public async Task Start(IPeerLink? peer, CancellationToken cancellationToken = default)
    {
        var (counter, state) = await _store.Read(
            async r => (await r.Counter(cancellationToken), await r.State(cancellationToken)), cancellationToken);
        StartRunning(counter?.RunTime ?? RunningTime.Zero);

        // A release installed by a restart re-projects if its rule version is not the one the
        // stored projections were computed under (P-9).
        if (state is not null && state.ProjectionRuleVersion != _build.Rules.Current.Value)
        {
            await ReprojectIfNeeded(cancellationToken);
        }

        if (counter is not null && state is { RestorePhase: RestorePhase.Loaded, GoneBack: false })
        {
            await Adopt(peer, cancellationToken);
        }
        else if (counter?.Incarnation is not null)
        {
            if (state?.Mode != ServiceMode.Maintenance)
            {
                await _transactions.Run(new ClockAcceptanceWrite(_environment, CurrentRunTime), cancellationToken);
            }

            // An instance that may write nothing now, in maintenance for its replay or fenced, judges
            // the time it starts with all the same: one within the bound, or one the operating system
            // reports as synchronised, is accepted and corroborates, as at any other instance (T-5;
            // decision 50, the fuzzer's 80). Where the write above accepted it, this finds it accepted.
            await _transactions.Run(new SiteLocalClockAcceptance(_environment), cancellationToken);
        }
    }

    /// <summary>Stops the service, as a shutdown or a crash does, keeping the running time it reached (K-2).</summary>
    public async Task Stop(CancellationToken cancellationToken = default)
    {
        if (_running is null)
        {
            return;
        }

        var runTime = CurrentRunTime();
        _running = null;
        await _transactions.Run(new CounterUpdate(c => c is null ? null : c with { RunTime = runTime }), cancellationToken);
    }

    // ---- Local writes -----------------------------------------------------------------------

    /// <summary>Creates a project (<c>Project.Create</c>).</summary>
    public Task<LocalWriteOutcome<EntityRef>> CreateProject(
        EntityRef actor, string requestedKey, string name, CancellationToken cancellationToken = default) =>
        Run(new CreateProjectWrite(_environment, CurrentRunTime, actor.Id, requestedKey, name), cancellationToken);

    /// <summary>Registers a site as a peer, with its audit event (K-4).</summary>
    public Task<LocalWriteOutcome<long>> RegisterPeer(EntityRef actor, SiteId peer, CancellationToken cancellationToken = default) =>
        RegisterPeer(actor, peer, null, cancellationToken);

    /// <summary>
    /// Registers a site as a peer, with its audit event, acknowledging the number of purges this site's
    /// retention issued since it deregistered that peer, as a refusal gave it (K-4).
    /// </summary>
    public Task<LocalWriteOutcome<long>> RegisterPeer(EntityRef actor, SiteId peer, long? acknowledgedPurges, CancellationToken cancellationToken = default) =>
        _transactions.Run(new RegisterPeerWrite(_environment, CurrentRunTime, actor.Id, peer, acknowledgedPurges), cancellationToken);

    // ---- Running time (K-2) -----------------------------------------------------------------

    /// <summary>
    /// The running-time counter now: what was persisted when the service started, plus the awake
    /// time elapsed since, while it runs; never the wall clock.
    /// </summary>
    internal RunningTime CurrentRunTime() =>
        _running is { } running ? running.Now(_environment.Monotonic) : RunningTime.Zero;

    private RunningTime RunTimeOf(SiteCounter? counter) =>
        _running is not null ? CurrentRunTime() : counter?.RunTime ?? RunningTime.Zero;

    private void StartRunning(RunningTime persisted) =>
        _running = new RunningSince(_environment.Monotonic.CurrentBoot, _environment.Monotonic.SinceBootAwake, persisted);

    /// <summary>The awake reading when the service started and the running time it had then.</summary>
    private sealed record RunningSince(BootId Boot, TimeSpan AwakeAtStart, RunningTime AtStart)
    {
        public RunningTime Now(IMonotonicClock clock)
        {
            var awake = clock.CurrentBoot == Boot ? clock.SinceBootAwake - AwakeAtStart : TimeSpan.Zero;
            return new RunningTime(AtStart.Elapsed + (awake > TimeSpan.Zero ? awake : TimeSpan.Zero));
        }
    }

    /// <summary>
    /// The one place every transaction of this service ends: the counter a committing transaction
    /// stores carries at least the running time it ended at, so that no running-time reading the
    /// transaction stored (a change's storing, a buffering, a holding, an inactivity, a peer's last
    /// contact) exceeds the counter it stores (K-2). A backup, a seed or a crash then never holds a
    /// reading above its own counter, and every age measured from one after a restore is exact. A
    /// transaction run while the service does not run stores the counter it chose.
    /// </summary>
    private sealed class KeepingRunTime(ISequenceAllocator inner, Func<RunningTime?> now) : ISequenceAllocator
    {
        public Task<T> Run<T>(ISiteTransaction<T> transaction, CancellationToken cancellationToken) =>
            inner.Run(new Kept<T>(transaction, now), cancellationToken);

        private sealed class Kept<T>(ISiteTransaction<T> transaction, Func<RunningTime?> now) : ISiteTransaction<T>
        {
            public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => transaction.Prepare(writer, cancellationToken);

            public async Task<TransactionEnd<T>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
            {
                var end = await transaction.UnderExclusion(writer, counter, cancellationToken);
                return end.Commit && (end.Counter ?? counter) is { } kept && now() is { } reading && kept.RunTime < reading
                    ? end with { Counter = kept with { RunTime = reading } }
                    : end;
            }
        }
    }

    /// <summary>
    /// The guard's judgement of the time a start begins with, changing only the counter (T-5): a time
    /// the guard corroborates, within the bound or on the operating system's flag, is accepted and its
    /// readings kept; nothing else is written, so an instance that may not write takes it too. A site
    /// with no peer accepts its time only with an audit event, which a write records, so it is not
    /// accepted here.
    /// </summary>
    private sealed class SiteLocalClockAcceptance(SiteEnvironment environment) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            if (counter?.Incarnation is null)
            {
                return Task.FromResult(TransactionEnd<bool>.RolledBack(false));
            }

            var now = environment.Now();
            var verdict = ClockGuard.Judge(counter.Evidence, now, environment.SkewBound, () => environment.Synchronisation.IsSynchronised, hasPeer: true);
            return Task.FromResult(verdict.Corroborated is not null
                ? TransactionEnd<bool>.Committed(true, counter.Accepted(now))
                : TransactionEnd<bool>.RolledBack(false));
        }
    }

    /// <summary>A transaction that changes only the counter, under the exclusion.</summary>
    private sealed class CounterUpdate(Func<SiteCounter?, SiteCounter?> update) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken) =>
            Task.FromResult(update(counter) is { } updated
                ? TransactionEnd<bool>.Committed(true, updated)
                : TransactionEnd<bool>.RolledBack(false));
    }
}
