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
    private readonly AsyncLocal<RunningTime?> _reading = new();
    private ProcessRunTime? _running;

    public SiteService(SiteEnvironment environment, ISiteStore store)
    {
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _transactions = new KeepingRunTime(this, store.Transactions);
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
    /// asking <paramref name="peer"/> when there is one; it stays loaded if it is refused again. One that
    /// has stopped, gone back or at pruned history, attempts nothing (I-7, I-9; decision 140). A build whose rule version differs from the one the stored projections were computed under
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

        if (counter is not null && state is { RestorePhase: RestorePhase.Loaded, GoneBack: false } && !StoppedAtPrunedHistory(state))
        {
            await Adopt(peer, peer?.Site, cancellationToken);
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
        await _transactions.Run(
            new CounterUpdate(c => c is null ? null : c with { RunTime = RunningTime.Greater(c.RunTime, runTime) }), cancellationToken);
    }

    /// <summary>
    /// Stores the running-time counter in a transaction of its own where this process has stored nothing for
    /// five minutes, exactly five included, and otherwise does nothing (K-2; decisions 116 and 120): the call
    /// a host's timer makes, more often than that. What another process of the site stored does not count for
    /// this one. A service that does not run stores nothing, nor does one that has adopted no incarnation.
    /// </summary>
    public async Task StoreRunningTime(CancellationToken cancellationToken = default)
    {
        if (_running is { } running && running.SinceStored() >= RunningTimeInterval)
        {
            await _transactions.Run(new CounterUpdate(c => c?.Incarnation is null ? null : c), cancellationToken);
        }
    }

    // ---- Local writes -----------------------------------------------------------------------

    /// <summary>Creates a project (<c>Project.Create</c>).</summary>
    public Task<LocalWriteOutcome<EntityRef>> CreateProject(
        EntityRef actor, string requestedKey, string name, CancellationToken cancellationToken = default) =>
        Run(new CreateProjectWrite(_environment, CurrentRunTime, actor.Id, requestedKey, name), cancellationToken);

    /// <summary>Registers a site as a peer, with its audit event (K-4).</summary>
    public Task<LocalWriteOutcome<long>> RegisterPeer(EntityRef actor, SiteId peer, CancellationToken cancellationToken = default) =>
        RegisterPeer(actor, peer, null, null, cancellationToken);

    /// <summary>
    /// Registers a site as a peer, with its audit event, acknowledging what a refusal gave of a peer this
    /// site deregistered (K-4): the number of purges its retention issued since, and the number of changes of
    /// its own streams that it has pruned and that peer never acknowledged.
    /// </summary>
    public Task<LocalWriteOutcome<long>> RegisterPeer(
        EntityRef actor, SiteId peer, long? acknowledgedPurges, long? acknowledgedPrunedChanges, CancellationToken cancellationToken = default) =>
        _transactions.Run(new RegisterPeerWrite(_environment, CurrentRunTime, actor.Id, peer, acknowledgedPurges, acknowledgedPrunedChanges), cancellationToken);

    // ---- Running time (K-2) -----------------------------------------------------------------

    /// <summary>
    /// The running-time counter now: inside a transaction, the one reading that transaction took
    /// (<see cref="KeepingRunTime"/>); outside one, this process's own, which is what was persisted when the
    /// service started, or a higher counter it has read since, plus the awake time elapsed since then, while
    /// it runs; never the wall clock.
    /// </summary>
    internal RunningTime CurrentRunTime() => _reading.Value ?? _running?.Now() ?? RunningTime.Zero;

    /// <summary>How long a process that runs may leave its running time unstored (K-2).</summary>
    private static readonly TimeSpan RunningTimeInterval = TimeSpan.FromMinutes(5);

    private RunningTime RunTimeOf(SiteCounter? counter) =>
        RunningTime.Greater(CurrentRunTime(), counter?.RunTime ?? RunningTime.Zero);

    private void StartRunning(RunningTime persisted) => _running = new ProcessRunTime(_environment.Monotonic, persisted);

    /// <summary>
    /// The running time this process measures (K-2): the reading it began from, and the awake time since;
    /// and at which reading it last stored one. Several transactions of the process may read and move it at once.
    /// </summary>
    private sealed class ProcessRunTime(IMonotonicClock clock, RunningTime persisted)
    {
        private readonly Lock _lock = new();
        private readonly BootId _boot = clock.CurrentBoot;
        private TimeSpan _awakeAtStart = clock.SinceBootAwake;
        private TimeSpan _awakeAtStore = clock.SinceBootAwake;
        private RunningTime _atStart = persisted;

        public RunningTime Now()
        {
            lock (_lock)
            {
                return new RunningTime(_atStart.Elapsed + Since(_awakeAtStart));
            }
        }

        /// <summary>
        /// What a transaction reads that found <paramref name="counter"/> under the lock: the greater of the
        /// two; where the counter is the greater, the process goes on measuring from it. With it, the awake time
        /// it was taken at, for <see cref="Stored"/>.
        /// </summary>
        public (RunningTime Reading, TimeSpan Awake) Reading(RunningTime counter)
        {
            lock (_lock)
            {
                var awake = clock.SinceBootAwake;
                var own = new RunningTime(_atStart.Elapsed + Since(_awakeAtStart));
                if (own >= counter)
                {
                    return (own, awake);
                }

                (_atStart, _awakeAtStart) = (counter, awake);
                return (counter, awake);
            }
        }

        /// <summary>
        /// Notes that a reading was stored. The interval runs from when it was taken, and not from the end of
        /// the transaction that stored it: what a long transaction took is not in the counter.
        /// </summary>
        public void Stored(TimeSpan awake)
        {
            lock (_lock)
            {
                _awakeAtStore = awake > _awakeAtStore ? awake : _awakeAtStore;
            }
        }

        public TimeSpan SinceStored()
        {
            lock (_lock)
            {
                return Since(_awakeAtStore);
            }
        }

        private TimeSpan Since(TimeSpan awake) =>
            clock.CurrentBoot == _boot && clock.SinceBootAwake > awake ? clock.SinceBootAwake - awake : TimeSpan.Zero;
    }

    /// <summary>
    /// The one place every transaction of this service takes its running time and ends (K-2; decision 116).
    /// Its one reading, taken as it is given the counter under the lock, is the greater of this process's
    /// own and that counter: another process of the site may have run for longer since this one started.
    /// Everything the transaction stores a reading in (a change's storing, a buffering, a holding, an
    /// inactivity, a receipt, a peer's last contact) takes that one, through <see cref="CurrentRunTime"/>;
    /// and so does the counter a committing transaction stores, which therefore never falls, and which no
    /// reading stored exceeds. A backup, a seed or a crash then never holds a reading above its own counter,
    /// and every age measured from one after a restore is exact. A transaction run while the service does not
    /// run reads the counter as it stands and stores the one it chose.
    /// </summary>
    private sealed class KeepingRunTime(SiteService site, ISequenceAllocator inner) : ISequenceAllocator
    {
        public async Task<T> Run<T>(ISiteTransaction<T> transaction, CancellationToken cancellationToken)
        {
            var running = site._running;
            var kept = new Kept<T>(site, running, transaction);
            var result = await inner.Run(kept, cancellationToken);
            if (kept.StoresCounter)
            {
                running?.Stored(kept.Awake);
            }

            return result;
        }

        private sealed class Kept<T>(SiteService site, ProcessRunTime? running, ISiteTransaction<T> transaction) : ISiteTransaction<T>
        {
            /// <summary>Whether the transaction ended with a counter to store, once it has run.</summary>
            public bool StoresCounter { get; private set; }

            /// <summary>The awake time at which the transaction took its reading.</summary>
            public TimeSpan Awake { get; private set; }

            public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => transaction.Prepare(writer, cancellationToken);

            public async Task<TransactionEnd<T>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
            {
                var stored = counter?.RunTime ?? RunningTime.Zero;
                (var reading, Awake) = running?.Reading(stored) ?? (stored, TimeSpan.Zero);

                // Seen by what this call awaits and by nothing outside it: it is gone as the call returns.
                site._reading.Value = reading;
                var end = await transaction.UnderExclusion(writer, counter, cancellationToken);
                if (!end.Commit || (end.Counter ?? counter) is not { } kept)
                {
                    return end;
                }

                StoresCounter = true;
                return running is not null && kept.RunTime < reading ? end with { Counter = kept with { RunTime = reading } } : end;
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
