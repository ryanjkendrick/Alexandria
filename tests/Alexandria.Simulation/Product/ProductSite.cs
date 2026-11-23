using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;
using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Product;

// The product behind the site host. Each implemented member calls one product procedure of
// Alexandria.Replication and maps the contract's values to and from it; nothing a rule decides is
// decided here. A member the product does not have yet throws SiteHostNotImplementedException naming
// the package expected to provide it (see docs/implementation/engine.md).

/// <summary>The product as the engine reaches it.</summary>
public sealed class ProductSite : ISiteProduct
{
    public ISiteHost CreateHost(SiteHostContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new ProductSiteHost(context);
    }

    public Task<ReplicatedModelDescription> Model() => throw Missing(nameof(Model), "P0-9");

    public Task<SeedContents> DescribeSeed(SeedFile seed) => throw Missing(nameof(DescribeSeed), "P0-11");

    public Task<TextOccurrences> FindText(SiteDatabase database, string marker) => throw Missing("FindText in a database", "P0-13");

    public Task<TextOccurrences> FindText(SeedFile seed, string marker) => throw Missing("FindText in a seed", "P0-11");

    internal static SiteHostNotImplementedException Missing(string member, string package) => new(member, package);
}

/// <summary>
/// One instance of the product: the composition root of one <see cref="SiteService"/> on the
/// instance's database, with the machine's sources and the race scheduler's interceptor.
/// </summary>
public sealed class ProductSiteHost : ISiteHost
{
    private readonly SiteService _site;

    public ProductSiteHost(SiteHostContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Context = context;
        var database = new SiteDatabaseSettings(ProviderOf(context.Database), context.Database.ConnectionString)
        {
            Interceptors = [new InterleavingInterceptor(context.Interleaving)],
        };
        var sources = context.Sources;
        var environment = new SiteEnvironment(
            context.Site,
            context.Directory.NameOf(context.Site),
            sources.WallClock,
            sources.Monotonic,
            sources.Synchronisation,
            sources.Identifiers,
            sources.Random)
        {
            SkewBound = context.Settings.SkewBound,
        };
        _site = new SiteService(environment, new EfSiteStore(database));
    }

    public SiteHostContext Context { get; }

    // ---- Lifecycle --------------------------------------------------------------------------

    public Task Start() => _site.Start();

    public Task Stop() => _site.Stop();

    public async Task<SiteBootstrap> Initialise()
    {
        var bootstrap = await _site.Initialise();
        return new SiteBootstrap(bootstrap.Administrator, bootstrap.Jobs);
    }

    // ---- Local actions ----------------------------------------------------------------------

    public async Task<WriteOutcome<T>> Write<T>(SiteWrite<T> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        object outcome = write switch
        {
            CreateProject create => Map(await _site.CreateProject(create.Actor, create.RequestedKey, create.Name), r => r),
            ConfigurePeer { Action: PeerAction.Register } peer =>
                Map(await _site.RegisterPeer(peer.Actor, Context.Directory.IdOf(peer.Peer)), unreceived => new PeerResult(unreceived)),
            ConfigurePeer peer => throw Missing($"{nameof(Write)}({nameof(ConfigurePeer)} {peer.Action})", peer.Action == PeerAction.Deregister ? "P0-16" : "P0-9"),
            _ => throw Missing($"{nameof(Write)}({write.GetType().Name})", PackageOf(write)),
        };
        return (WriteOutcome<T>)outcome;
    }

    public Task<JobReport> RunJob(SiteJob job) =>
        throw Missing($"{nameof(RunJob)}({job})", job is SiteJob.ChunkCollection or SiteJob.EmbeddingReconciler ? "P0-15" : "P0-16");

    public Task SetBuild(SiteBuild build) => throw Missing(nameof(SetBuild), "P0-9");

    // ---- Exchanges --------------------------------------------------------------------------

    public Task<PullHandshake> OpenPull(IPeerChannel responder) => throw Missing(nameof(OpenPull), "P0-9");

    public Task<BatchOutcome> PullChanges(IPeerChannel responder, StreamFetch fetch) => throw Missing(nameof(PullChanges), "P0-9");

    public Task<ChunkSetOutcome> PullChunkSets(IPeerChannel responder) => throw Missing(nameof(PullChunkSets), "P0-9");

    public Task<DeliveryReport> PullEverything(IPeerChannel responder) => throw Missing(nameof(PullEverything), "P0-9");

    public async Task<ExchangeMessage> Respond(SiteId caller, ExchangeMessage request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new ExchangeMessage(await _site.Respond(caller, request.Content.ToArray()));
    }

    public Task<BatchOutcome> ReceiveForged(ChangeEnvelope original, Forgery forgery) => throw Missing(nameof(ReceiveForged), "P0-9");

    // ---- Restore and seed -------------------------------------------------------------------

    public Task<RestoreReport> RestoreBackup(RestoreBackup restore, IPeerChannel peer) => throw Missing(nameof(RestoreBackup), "P0-11");

    public Task<RestoreReport> EnableReplication(EnableReplication enable, IPeerChannel peer) => throw Missing(nameof(EnableReplication), "P0-11");

    public async Task<RestoreReport> CompleteRestore() => Map(await _site.CompleteRestore());

    public async Task<SeedFile> ExportSeed() => new(await _site.ExportSeed());

    public async Task<RestoreReport> LoadSeed(SeedFile seed, IPeerChannel peer)
    {
        ArgumentNullException.ThrowIfNull(seed);
        ArgumentNullException.ThrowIfNull(peer);
        return Map(await _site.LoadSeed(seed.Content.ToArray(), new ChannelLink(peer)));
    }

    // ---- Observations -----------------------------------------------------------------------

    public Task<ReplicatedState> State() => throw Missing(nameof(State), "P0-9");

    public Task<ProjectionState> RecomputedProjections() => throw Missing(nameof(RecomputedProjections), "P0-12");

    public Task<DerivedDataState> Derived() => throw Missing(nameof(Derived), "P0-15");

    public async Task<ReplicationState> Replication()
    {
        var seen = await _site.ObserveReplication();
        var clocks = new ClockReadings(
            seen.Clocks.WallClock,
            seen.Clocks.Boot,
            seen.Clocks.SinceBootIncludingSuspend,
            seen.Clocks.SinceBootAwake,
            seen.Clocks.RunningTime,
            seen.Clocks.OperatingSystemSynchronised)
        {
            LastCorroboratedWallClock = seen.Clocks.LastCorroboratedWallClock,
            LastCorroboratedSinceBoot = seen.Clocks.LastCorroboratedSinceBoot,
        };
        var incarnation = seen.CurrentIncarnation
            ?? throw new InvalidOperationException($"{Context.Instance} has no incarnation yet: it is observed before its load adopted one.");
        return new ReplicationState(Context.Site, Context.Instance, seen.IsRunning ? Map(seen.Mode) : SiteMode.Stopped, incarnation, clocks, Context.Build.Rules, Context.Build)
        {
            ReadOnly = seen.IsRunning ? Map(seen.ReadOnly) : ReadOnlyReason.Stopped,
            LastHlc = seen.LastHlc,
            Incarnations = new ValueList<KnownIncarnation>(seen.Incarnations.Select(i =>
                new KnownIncarnation(i.Site, i.Incarnation, i.IsCurrent) { AdoptionHlc = i.AdoptionHlc, Fence = i.Fence })),
            Cursors = new ValueMap<OriginStream, StreamCursor>(seen.Cursors.Select(c =>
                KeyValuePair.Create(c.Stream, new StreamCursor(c.ReceivedSequence, c.AppliedWatermark)))),
            Peers = new ValueList<PeerView>(seen.Peers.Select(p =>
                new PeerView(p.Site, !p.IsPeer ? PeerStatus.Deregistered : p.IsEnabled ? PeerStatus.Enabled : PeerStatus.Disabled))),
            RestoreStep = seen.RestorePhase is { } phase && phase != RestorePhase.Loaded ? Map(phase) : null,
            HighWaterMark = seen.HighWaterMark,
        };
    }

    public async Task<ChangeLogState> Log()
    {
        var rows = await _site.ObserveLog();
        return new ChangeLogState(new ValueList<StoredChange>(rows.Select(r =>
            new StoredChange(r.ToEnvelope(), StoredForm.Whole, r.StoredAt, r.StoredRunTime))));
    }

    public async Task<SiteReport> Report()
    {
        var seen = await _site.ObserveReplication();
        return new SiteReport(new ValueList<Alert>(seen.Alerts.Select(a => new Alert(Map(a), IsActive: true))));
    }

    public Task<ValueList<RowRemoval>> Removals() => throw Missing(nameof(Removals), "P0-13");

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ---- Mapping between the contract and the product ---------------------------------------

    private static string ProviderOf(SiteDatabase database) => database.Provider switch
    {
        SiteDatabase.Sqlite => SiteDatabaseProviders.Sqlite,
        var other => throw new NotSupportedException($"The product site host has no mapping for the database provider '{other}' yet."),
    };

    private static WriteOutcome<TContract> Map<TProduct, TContract>(LocalWriteOutcome<TProduct> outcome, Func<TProduct, TContract> result)
    {
        if (outcome.Refusal is { } refusal)
        {
            return new WriteOutcome<TContract>(default, Map(refusal), ValueList<ChangeRef>.Empty);
        }

        var changes = new ValueList<ChangeRef>(outcome.Changes.Select(c => new ChangeRef(c.Id, c.Coordinates, c.Hlc)));
        return new WriteOutcome<TContract>(result(outcome.Result!), null, changes) { Hlc = outcome.Hlc };
    }

    private static Refusal Map(WriteRefusal refusal) => new(refusal.Kind switch
    {
        WriteRefusalKind.ReadOnly => RefusalKind.ReadOnly,
        WriteRefusalKind.NotAdopted => RefusalKind.NotAdopted,
        WriteRefusalKind.Purged => RefusalKind.Purged,
        WriteRefusalKind.Forbidden => RefusalKind.Forbidden,
        WriteRefusalKind.Invalid => RefusalKind.Invalid,
        _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal.Kind, null),
    })
    {
        ReadOnlyReason = Map(refusal.ReadOnly),
    };

    private static ReadOnlyReason? Map(ReadOnlyCause? cause) => cause switch
    {
        null => null,
        ReadOnlyCause.ClockJumped => ReadOnlyReason.ClockJumped,
        ReadOnlyCause.ClockUncorroborated => ReadOnlyReason.ClockUncorroborated,
        ReadOnlyCause.LogicalCounterExhausted => ReadOnlyReason.LogicalCounterExhausted,
        ReadOnlyCause.Maintenance => ReadOnlyReason.Maintenance,
        _ => throw new ArgumentOutOfRangeException(nameof(cause), cause, null),
    };

    private static SiteMode Map(ServiceMode mode) => mode switch
    {
        ServiceMode.Open => SiteMode.Open,
        ServiceMode.Maintenance => SiteMode.Maintenance,
        ServiceMode.OpenIsolated => SiteMode.OpenIsolated,
        ServiceMode.OpenDegraded => SiteMode.OpenDegraded,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
    };

    private static AlertKind Map(SiteAlertKind alert) => alert switch
    {
        SiteAlertKind.ClockJumped => AlertKind.ClockJumped,
        SiteAlertKind.ClockUncorroborated => AlertKind.ClockUncorroborated,
        SiteAlertKind.LogicalCounterExhausted => AlertKind.LogicalCounterExhausted,
        _ => throw new ArgumentOutOfRangeException(nameof(alert), alert, null),
    };

    private static RestoreStep Map(RestorePhase phase) => phase switch
    {
        RestorePhase.Adopted => RestoreStep.Adopted,
        RestorePhase.Replaying => RestoreStep.Replaying,
        RestorePhase.Open => RestoreStep.Open,
        _ => throw new ArgumentOutOfRangeException(nameof(phase), phase, null),
    };

    private RestoreReport Map(RestoreProgress progress)
    {
        if (progress.Refusal is { } refusal)
        {
            // The adoption was refused (T-5 or I-9): the state machine stopped before step 2 ended.
            return new RestoreReport(Context.Instance, RestoreStep.Replaying) { Refusal = Map(refusal) };
        }

        return new RestoreReport(Context.Instance, Map(progress.Phase)) { Incarnation = progress.Incarnation };
    }

    /// <summary>The package expected to provide a write's handler, as engine.md lists it.</summary>
    private static string PackageOf<T>(SiteWrite<T> write) => write switch
    {
        AcceptSkew => "P0-10",
        Expunge => "P0-13",
        DeleteConversation or DismissConversationFlag => "P0-14",
        CreateChunkingConfiguration or CreateEmbeddingSpace or SetEmbeddingRole or PublishGeneration or PublishEmbeddings => "P0-15",
        _ => "P0-9",
    };

    private static SiteHostNotImplementedException Missing(string member, string package) => ProductSite.Missing(member, package);

    /// <summary>The engine's channel as the product's link to its peer: bytes out, bytes or nothing back.</summary>
    private sealed class ChannelLink(IPeerChannel channel) : IPeerLink
    {
        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) =>
            (await channel.Send(new ExchangeMessage(request)))?.Content.ToArray();
    }
}
