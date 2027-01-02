using Alexandria.Core;
using System.Globalization;
using System.Text;
using Alexandria.Simulation;
using Alexandria.Simulation.Hosting;
using Microsoft.Data.Sqlite;

namespace Alexandria.Replication.Tests.Engine;

/// <summary>
/// A fake product for the engine's own tests. It records what it is asked in a journal and answers
/// from a script; it models no rule. It is never used by a specification test.
/// </summary>
internal sealed class FakeSite : ISiteProduct
{
    private readonly Lock _gate = new();
    private readonly List<string> _journal = [];
    private readonly List<FakeSiteHost> _hosts = [];

    /// <summary>Applied to every host when it is created, before it starts.</summary>
    public Action<FakeSiteHost>? OnCreate { get; init; }

    public IReadOnlyList<string> Journal
    {
        get
        {
            lock (_gate)
            {
                return [.. _journal];
            }
        }
    }

    public FakeSiteHost this[SiteRef site]
    {
        get
        {
            lock (_gate)
            {
                return _hosts.Last(h => h.Context.Instance == site);
            }
        }
    }

    public void Note(FormattableString entry)
    {
        var text = entry.ToString(CultureInfo.InvariantCulture);
        lock (_gate)
        {
            _journal.Add(text);
        }
    }

    /// <summary>The journal entries that contain a fragment.</summary>
    public List<string> Entries(string fragment) => [.. Journal.Where(e => e.Contains(fragment, StringComparison.Ordinal))];

    public ISiteHost CreateHost(SiteHostContext context)
    {
        var host = new FakeSiteHost(this, context);
        OnCreate?.Invoke(host);
        lock (_gate)
        {
            _hosts.Add(host);
        }

        return host;
    }

    public Task<ReplicatedModelDescription> Model() =>
        Task.FromResult(new ReplicatedModelDescription(
            ValueList<TableDescription>.Empty, ValueList<ChangeTypeDescription>.Empty, ValueList<RowRemovalDescription>.Empty));

    public Task<SeedContents> DescribeSeed(SeedFile seed) =>
        Task.FromResult(new SeedContents(new RegisterState(), ValueMap<OriginStream, Sequence>.Empty));

    public async Task<TextOccurrences> FindText(SiteDatabase database, string marker)
    {
        var found = new List<TextOccurrence>();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var create = connection.CreateCommand();
        create.CommandText = FakeSiteHost.CreateNotes;
        await create.ExecuteNonQueryAsync();
        await using var query = connection.CreateCommand();
        query.CommandText = "SELECT text FROM notes WHERE instr(text, $marker) > 0 ORDER BY rowid";
        query.Parameters.AddWithValue("$marker", marker);
        await using var reader = await query.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            found.Add(new TextOccurrence("notes: " + reader.GetString(0)));
        }

        return new TextOccurrences(new ValueList<TextOccurrence>(found));
    }

    public Task<TextOccurrences> FindText(SeedFile seed, string marker) =>
        Task.FromResult(new TextOccurrences(Encoding.UTF8.GetString(seed.Content.Span).Contains(marker, StringComparison.Ordinal)
            ? new ValueList<TextOccurrence>([new TextOccurrence("seed")])
            : ValueList<TextOccurrence>.Empty));
}

/// <summary>One fake instance. Every member notes its call; the properties script its answers.</summary>
internal sealed class FakeSiteHost : ISiteHost
{
    public const string CreateNotes = "CREATE TABLE IF NOT EXISTS notes (text TEXT NOT NULL)";

    private readonly FakeSite _site;
    private readonly Dictionary<OriginStream, long> _held = [];
    private readonly IncarnationId _incarnation;
    private long _sequence;
    private SiteBuild _build;

    public FakeSiteHost(FakeSite site, SiteHostContext context)
    {
        _site = site;
        Context = context;
        _build = context.Build;
        _incarnation = IncarnationId.NewRandom(context.Sources.Random);
    }

    public SiteHostContext Context { get; }

    public SiteRef Me => Context.Instance;

    public bool IsRunning { get; private set; }

    /// <summary>The mode <see cref="Replication"/> reports while running.</summary>
    public SiteMode Mode { get; set; } = SiteMode.Open;

    /// <summary>The restore step <see cref="Replication"/> reports.</summary>
    public RestoreStep? Step { get; set; }

    /// <summary>What a batch comes to where it is not completed; null lets it deliver.</summary>
    public ExchangeResult? BatchResult { get; set; }

    /// <summary>What the chunk-set step comes to; null leaves the outcome's default, as a host that does not say it.</summary>
    public ExchangeResult? ChunkSetResult { get; set; }

    /// <summary>The peers reported as enabled; null is every other site.</summary>
    public IReadOnlyList<SiteId>? EnabledPeers { get; set; }

    /// <summary>The streams <see cref="OpenPull"/> selects, given this host.</summary>
    public Func<FakeSiteHost, IReadOnlyList<StreamExtent>> Selection { get; set; } = _ => [];

    public Func<int, ExchangeResult> HandshakeResult { get; set; } = _ => ExchangeResult.Completed;

    /// <summary>Whether the handshake of the n-th pull (from 1) reports the responder fenced.</summary>
    public Func<int, bool> ResponderFenced { get; set; } = _ => false;

    public int TransactionsPerWrite { get; set; } = 1;

    public RestoreStep AdoptionStep { get; set; } = RestoreStep.Adopted;

    /// <summary>The refusal that an enabling reports beside <see cref="AdoptionStep"/>.</summary>
    public Refusal? EnablingRefusal { get; set; }

    public RestoreStep CompletionStep { get; set; } = RestoreStep.Open;

    /// <summary>Awaited at the start of every write, before its first yield.</summary>
    public Func<Task>? BeforeWrite { get; set; }

    /// <summary>Called when a write has committed a transaction, with its number from 1.</summary>
    public Action<int>? AfterTransaction { get; set; }

    public Hlc? LastHlc { get; set; }

    /// <summary>Called when a write has committed its last transaction.</summary>
    public Action? AfterWrite { get; set; }

    /// <summary>Misbehaviours a race must survive: two yields at once, a yield inside a transaction, a yield that lost its flow.</summary>
    public bool ParallelYields { get; set; }

    public bool YieldInsideTransaction { get; set; }

    public bool YieldWithoutFlow { get; set; }

    /// <summary>Replaces what a fetch delivers, given the fetch and what the host held: a host that ignores the bounds.</summary>
    public Func<StreamFetch, long, IReadOnlyList<DeliveredChange>?>? BatchOverride { get; set; }

    /// <summary>The calling site of every request this host answered.</summary>
    public List<SiteId> Callers { get; } = [];

    private bool _everStarted;

    /// <summary>Members that throw "not implemented".</summary>
    public HashSet<string> Missing { get; } = [];

    public List<StoredChange> LogEntries { get; } = [];

    public int Pulls { get; private set; }

    public long Held(OriginStream stream) => _held.GetValueOrDefault(stream);

    /// <summary>Whether a restart asks the peer that the instance was restored against, as a loaded instance that has not adopted does (T-5).</summary>
    public bool CallsItsPeerAtStart { get; set; }

    private IPeerChannel? _restoredAgainst;

    public async Task Start()
    {
        Check(nameof(Start));
        if (!_everStarted)
        {
            throw new InvalidOperationException($"{Me}: Start is for restarts; a new instance is started by its procedure.");
        }

        IsRunning = true;
        var clock = Context.Sources;
        Note($"{Me} start: wall {clock.WallClock.GetUtcNow():O}, boot {clock.Monotonic.CurrentBoot}, {clock.Monotonic.SinceBootIncludingSuspend.Ticks}/{clock.Monotonic.SinceBootAwake.Ticks}");
        if (CallsItsPeerAtStart && _restoredAgainst is { } peer)
        {
            var answered = await peer.Send(Message($"incarnations, from {Me}")) is not null;
            Note($"{Me} asks at its start, peer {peer.Peer} {(answered ? "answered" : "unreachable")}");
        }
    }

    /// <summary>The start that a procedure bringing the instance into being makes.</summary>
    private void StartIn(string procedure)
    {
        _everStarted = true;
        IsRunning = true;
        var clock = Context.Sources;
        Note($"{Me} starts in {procedure}: wall {clock.WallClock.GetUtcNow():O}, boot {clock.Monotonic.CurrentBoot}");
    }

    public async Task Stop()
    {
        Check(nameof(Stop));
        if (BeforeStop is { } before)
        {
            await before();
        }

        IsRunning = false;
        Note($"{Me} stop");
    }

    /// <summary>Awaited at the start of every <see cref="Stop"/>.</summary>
    public Func<Task>? BeforeStop { get; set; }

    public Task<SiteBootstrap> Initialise()
    {
        Check(nameof(Initialise));
        StartIn(nameof(Initialise));
        Note($"{Me} initialise");
        var administrator = new EntityRef(EntityKind.Principal, new EntityId(Context.Sources.Identifiers.NewVersion7()));
        var jobs = new EntityRef(EntityKind.Principal, new EntityId(new Guid("00000000-0000-4000-8000-000000000001")));
        return Task.FromResult(new SiteBootstrap(administrator, jobs));
    }

    public async Task<WriteOutcome<T>> Write<T>(SiteWrite<T> write)
    {
        Check(nameof(Write));
        if (BeforeWrite is { } before)
        {
            await before();
        }

        if (ParallelYields)
        {
            await Task.WhenAll(Context.Interleaving.Yield().AsTask(), Context.Interleaving.Yield().AsTask());
        }

        if (YieldWithoutFlow)
        {
            Task yielded;
            using (ExecutionContext.SuppressFlow())
            {
                yielded = Task.Run(() => Context.Interleaving.Yield().AsTask());
            }

            await yielded;
        }

        for (var transaction = 1; transaction <= TransactionsPerWrite; transaction++)
        {
            if (!YieldInsideTransaction)
            {
                await Context.Interleaving.Yield();
            }

            await using var connection = new SqliteConnection(Context.Database.ConnectionString);
            await connection.OpenAsync();
            await using var dbTransaction = await connection.BeginTransactionAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = CreateNotes + "; INSERT INTO notes (text) VALUES ($text)";
            command.Parameters.AddWithValue("$text", $"{Me} {write}");
            await command.ExecuteNonQueryAsync();
            if (YieldInsideTransaction)
            {
                await Context.Interleaving.Yield();
            }

            await dbTransaction.CommitAsync();
            Note($"{Me} {write.GetType().Name} transaction {transaction}: {write}");
            AfterTransaction?.Invoke(transaction);
        }

        AfterWrite?.Invoke();

        var hlc = new Hlc(Context.Sources.WallClock.GetUtcNow().ToUnixTimeMilliseconds(), 0, Context.Site, _incarnation);
        var change = new ChangeRef(
            new ChangeId(Context.Sources.Identifiers.NewVersion7()),
            new Coordinates(Context.Site, _incarnation, new Sequence(++_sequence)),
            hlc);
        return new WriteOutcome<T>(default, null, new ValueList<ChangeRef>([change])) { Hlc = hlc };
    }

    public Task<JobReport> RunJob(SiteJob job)
    {
        Check(nameof(RunJob));
        Note($"{Me} job {job}");
        return Task.FromResult(new JobReport(job));
    }

    public async Task SetBuild(SiteBuild build)
    {
        Check(nameof(SetBuild));
        _build = build;
        Note($"{Me} build {build.Rules.Current}");
        if (AfterSetBuild is { } after)
        {
            await after();
        }
    }

    /// <summary>Awaited once a <see cref="SetBuild"/> has set the build and before it returns, as a re-projection's transactions are.</summary>
    public Func<Task>? AfterSetBuild { get; set; }

    public async Task<PullHandshake> OpenPull(IPeerChannel responder)
    {
        Check(nameof(OpenPull));
        Pulls++;
        Note($"{Me} opens a pull from {responder.Peer}");
        if (await responder.Send(Message($"hello from {Me}")) is null)
        {
            return new PullHandshake(ExchangeResult.Unreachable);
        }

        var result = HandshakeResult(Pulls);
        if (result != ExchangeResult.Completed)
        {
            return new PullHandshake(result);
        }

        var streams = Selection(this);
        foreach (var extent in streams)
        {
            _held[extent.Stream] = extent.After.Value;
        }

        return new PullHandshake(ExchangeResult.Completed)
        {
            Streams = new ValueList<StreamExtent>(streams),
            ResponderFenced = ResponderFenced(Pulls),
        };
    }

    public async Task<BatchOutcome> PullChanges(IPeerChannel responder, StreamFetch fetch)
    {
        Check(nameof(PullChanges));
        var from = Held(fetch.Stream);
        var to = Math.Min(fetch.Through.Value, from + (fetch.Limit ?? 100));
        Note($"{Me} fetches {fetch.Stream.Site} {from}..{to}, limit {fetch.Limit}, stop {fetch.StopAfterApplying}");
        var answer = await responder.Send(Message($"batch {fetch.Stream.Site} {fetch.Stream.Incarnation} {from} {to}"));
        if (answer is null)
        {
            return new BatchOutcome(ExchangeResult.Unreachable, ValueList<DeliveredChange>.Empty);
        }

        if (BatchResult is { } result)
        {
            return new BatchOutcome(result, ValueList<DeliveredChange>.Empty);
        }

        if (fetch.StopAfterApplying is { } stop)
        {
            Note($"{Me} stops after applying {stop}");
            return new BatchOutcome(ExchangeResult.PullerStopped, ValueList<DeliveredChange>.Empty);
        }

        if (BatchOverride?.Invoke(fetch, from) is { } overridden)
        {
            return new BatchOutcome(ExchangeResult.Completed, new ValueList<DeliveredChange>(overridden));
        }

        // The batch is what the answer says, which is what a replayed answer makes visible.
        var parts = Encoding.UTF8.GetString(answer.Content.Span).Split(' ');
        var stream = new OriginStream(new SiteId(Guid.Parse(parts[1])), new IncarnationId(Guid.Parse(parts[2])));
        var (first, last) = (long.Parse(parts[3], CultureInfo.InvariantCulture), long.Parse(parts[4], CultureInfo.InvariantCulture));
        var delivered = new List<DeliveredChange>();
        for (var sequence = first + 1; sequence <= last; sequence++)
        {
            delivered.Add(Delivered(stream, sequence));
        }

        _held[stream] = Math.Max(Held(stream), last);
        return new BatchOutcome(ExchangeResult.Completed, new ValueList<DeliveredChange>(delivered));
    }

    public Task<ChunkSetOutcome> PullChunkSets(IPeerChannel responder)
    {
        Check(nameof(PullChunkSets));
        Note($"{Me} asks {responder.Peer} for chunk sets");
        var outcome = new ChunkSetOutcome(ValueList<EntityRef>.Empty);
        return Task.FromResult(ChunkSetResult is { } result ? outcome with { Result = result } : outcome);
    }

    /// <summary>The fake's own loop for everything, built from its steps, as the product's must be.</summary>
    public async Task<DeliveryReport> PullEverything(IPeerChannel responder)
    {
        Check(nameof(PullEverything));
        Note($"{Me} pulls everything from {responder.Peer}");
        var handshake = await OpenPull(responder);
        var delivered = new List<DeliveredChange>();
        DeliveryReport Report(ExchangeResult result) =>
            new(Me, responder.Peer, result, new ValueList<DeliveredChange>(delivered)) { ResponderFenced = handshake.ResponderFenced };
        if (handshake.Result != ExchangeResult.Completed)
        {
            return Report(handshake.Result);
        }

        foreach (var extent in handshake.Streams)
        {
            while (Held(extent.Stream) < extent.Through.Value)
            {
                var batch = await PullChanges(responder, new StreamFetch(extent.Stream, extent.Through));
                delivered.AddRange(batch.Delivered);
                if (batch.Result != ExchangeResult.Completed)
                {
                    return Report(batch.Result);
                }
            }
        }

        await PullChunkSets(responder);
        return Report(ExchangeResult.Completed);
    }

    public Task<ExchangeMessage> Respond(SiteId caller, ExchangeMessage request)
    {
        Check(nameof(Respond));
        Callers.Add(caller);
        Note($"{Me} answers '{Encoding.UTF8.GetString(request.Content.Span)}'");
        return Task.FromResult(new ExchangeMessage(request.Content.Span));
    }

    public Task<BatchOutcome> ReceiveForged(ChangeEnvelope original, Forgery forgery)
    {
        Check(nameof(ReceiveForged));
        Note($"{Me} receives a forgery {forgery.GetType().Name} of {original.Id}");
        var change = new DeliveredChange(new ChangeRef(original.Id, original.Coordinates, original.Hlc), original.Type)
        {
            Disposition = ChangeDisposition.Applied,
        };
        return Task.FromResult(new BatchOutcome(ExchangeResult.Completed, new ValueList<DeliveredChange>([change])));
    }

    public async Task<RestoreReport> RestoreBackup(RestoreBackup restore, IPeerChannel peer)
    {
        Check(nameof(RestoreBackup));
        StartIn(nameof(RestoreBackup));
        _restoredAgainst = peer;
        var answered = await peer.Send(Message($"incarnations, from {Me}")) is not null;
        Note($"{Me} restores, peer {peer.Peer} {(answered ? "answered" : "unreachable")}");
        return new RestoreReport(Me, AdoptionStep);
    }

    public async Task<RestoreReport> EnableReplication(EnableReplication enable, IPeerChannel peer)
    {
        Check(nameof(EnableReplication));
        var answered = await peer.Send(Message($"incarnations, from {Me}")) is not null;
        Note($"{Me} enables replication, peer {peer.Peer} {(answered ? "answered" : "unreachable")}");
        return new RestoreReport(Me, AdoptionStep) { Refusal = EnablingRefusal };
    }

    public Task<RestoreReport> CompleteRestore()
    {
        Check(nameof(CompleteRestore));
        Note($"{Me} completes");
        return Task.FromResult(new RestoreReport(Me, CompletionStep));
    }

    public Task<SeedFile> ExportSeed()
    {
        Check(nameof(ExportSeed));
        Note($"{Me} exports a seed");
        return Task.FromResult(new SeedFile(Encoding.UTF8.GetBytes($"seed exported at {Me}")));
    }

    public async Task<RestoreReport> LoadSeed(SeedFile seed, IPeerChannel peer)
    {
        Check(nameof(LoadSeed));
        StartIn(nameof(LoadSeed));
        var answered = await peer.Send(Message($"incarnations, from {Me}")) is not null;
        Note($"{Me} loads '{Encoding.UTF8.GetString(seed.Content.Span)}', peer {peer.Peer} {(answered ? "answered" : "unreachable")}");
        return new RestoreReport(Me, AdoptionStep);
    }

    public Task<ReplicatedState> State()
    {
        Check(nameof(State));
        return Task.FromResult(new ReplicatedState(new RegisterState(), new ProjectionState()));
    }

    public Task<ProjectionState> RecomputedProjections() => Task.FromResult(new ProjectionState());

    public Task<DerivedDataState> Derived() => Task.FromResult(new DerivedDataState());

    public Task<ReplicationState> Replication()
    {
        Check(nameof(Replication));
        var sources = Context.Sources;
        var clocks = new ClockReadings(
            sources.WallClock.GetUtcNow(),
            sources.Monotonic.CurrentBoot,
            sources.Monotonic.SinceBootIncludingSuspend,
            sources.Monotonic.SinceBootAwake,
            RunningTime.Zero,
            sources.Synchronisation.IsSynchronised);
        var peers = EnabledPeers ?? [.. Context.Directory.Ids.Where(s => s != Context.Site)];
        return Task.FromResult(new ReplicationState(
            Context.Site, Me, IsRunning ? Mode : SiteMode.Stopped, _incarnation, clocks, _build.Rules, _build)
        {
            Peers = new ValueList<PeerView>(peers.Select(p => new PeerView(p, PeerStatus.Enabled))),
            LastHlc = LastHlc,
            RestoreStep = Step,
        });
    }

    public Task<ChangeLogState> Log() => Task.FromResult(new ChangeLogState(new ValueList<StoredChange>(LogEntries)));

    public Task<SiteReport> Report() => Task.FromResult(new SiteReport(ValueList<Alert>.Empty));

    public Task<ValueList<RowRemoval>> Removals() => Task.FromResult(ValueList<RowRemoval>.Empty);

    public bool ThrowOnDispose { get; set; }

    public ValueTask DisposeAsync()
    {
        Note($"{Me} disposed");
        return ThrowOnDispose ? ValueTask.FromException(new InvalidOperationException($"{Me} failed to dispose")) : ValueTask.CompletedTask;
    }

    /// <summary>A delivered change at the given place in a stream, the same every time it is delivered.</summary>
    public static DeliveredChange Delivered(OriginStream stream, long sequence)
    {
        Span<byte> bytes = stackalloc byte[16];
        stream.Incarnation.Value.TryWriteBytes(bytes, bigEndian: true, out _);
        bytes[15] ^= (byte)sequence;
        bytes[14] ^= (byte)(sequence >> 8);
        var change = new ChangeRef(
            new ChangeId(new Guid(bytes, bigEndian: true)),
            new Coordinates(stream.Site, stream.Incarnation, new Sequence(sequence)),
            new Hlc(sequence, 0, stream.Site, stream.Incarnation));
        return new DeliveredChange(change, new ChangeType(EntityKind.Page, OperationKind.Update))
        {
            Disposition = ChangeDisposition.Applied,
        };
    }

    private void Check(string member)
    {
        if (Missing.Contains(member))
        {
            throw new SiteHostNotImplementedException(member, "a later package");
        }
    }

    private void Note(FormattableString entry) => _site.Note(entry);

    private static ExchangeMessage Message(FormattableString text) =>
        new(Encoding.UTF8.GetBytes(text.ToString(CultureInfo.InvariantCulture)));
}
