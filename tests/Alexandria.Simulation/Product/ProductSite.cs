using System.Text.Json;
using System.Text.Json.Nodes;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Seeds;
using Alexandria.Replication.Sites;
using Alexandria.Simulation.Hosting;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Simulation.Product;

// The product behind the site host. Each implemented member calls one product procedure of
// Alexandria.Replication and maps the contract's values to and from it; nothing a rule decides is
// decided here. A member the product does not have yet throws SiteHostNotImplementedException naming
// the package expected to provide it (see docs/implementation/engine.md). The host is split by the
// parts of the seam: this file holds the product, the life of an instance, restores and seeds;
// the others hold the writes, the exchange and the observations.

/// <summary>The product as the engine reaches it.</summary>
public sealed class ProductSite : ISiteProduct
{
    /// <summary>
    /// Interceptors added, before the harness's own, to the store of every instance this product hosts,
    /// for the engine's own tests on PostgreSQL. The changes of the proofs of P0-19 are added to every store
    /// by <see cref="SettingsOf"/> (<see cref="Mutations"/>). A run of the suite adds none, and the product
    /// never sees where they come from.
    /// </summary>
    public Func<SiteHostContext, IReadOnlyList<IInterceptor>>? Mutation { get; init; }

    public ISiteHost CreateHost(SiteHostContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new ProductSiteHost(context, Mutation?.Invoke(context) ?? []);
    }

    /// <summary>
    /// The replicated model as the product's EF Core model maps it, with the role declared for each
    /// column where it is mapped, the change types its handlers register with their rows of the X-9
    /// table, and the removals of replicated rows its handlers declare: those of the purges (X-5),
    /// each a removal by purge; those of derived rows replaced under G-3 and D-4 or removed by the
    /// jobs of G-5 and G-6, each a removal of derived rows; and the activity audit events the
    /// retention job removes (K-3). A table is named by the kind of row it holds.
    /// </summary>
    public Task<ReplicatedModelDescription> Model() => Task.FromResult(new ReplicatedModelDescription(
        new ValueList<TableDescription>(SiteModel.Describe().Select(ProductSiteHost.Map)),
        new ValueList<ChangeTypeDescription>(ChangeRules.All.Select(r => new ChangeTypeDescription(r.Type, ProductSiteHost.Map(r.Scope)))),
        new ValueList<RowRemovalDescription>(ChangeRules.All.SelectMany(r => r.RemovesRowsOf.Select(kind =>
                new RowRemovalDescription(r.Type.ToString(), kind.Name, RemovalKind.Purge)))
            .Concat(ChangeRules.All.SelectMany(r => r.ReplacesDerivedRowsOf.Select(kind =>
                new RowRemovalDescription(r.Type.ToString(), kind.Name, RemovalKind.DerivedRows))))
            .Concat(SiteService.JobRemovals.Select(r => new RowRemovalDescription(r.Job, r.Kind.Name, ProductSiteHost.Map(r.Cause)))))));

    /// <summary>The seed's replicated rows as registers, read as the product reads its own rows, and its starting cursors.</summary>
    public Task<SeedContents> DescribeSeed(SeedFile seed)
    {
        ArgumentNullException.ThrowIfNull(seed);
        var document = SeedDocument.FromBytes(seed.Content.Span);
        var cursors = new ValueMap<OriginStream, Sequence>(document.StartingCursors.Select(c => KeyValuePair.Create(c.Stream, c.Sequence)));
        return Task.FromResult(new SeedContents(ProductSiteHost.RegistersOf([.. document.Rows.All()]), cursors));
    }

    /// <summary>
    /// Every place an instance's database, or a copy of a backup, holds the marker: any column of any
    /// row of any table, change payloads among them, as the product's storage finds it.
    /// </summary>
    public async Task<TextOccurrences> FindText(SiteDatabase database, string marker)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentException.ThrowIfNullOrEmpty(marker);
        var store = new EfSiteStore(SettingsOf(database));
        var found = await store.FindText(marker, CancellationToken.None);
        return new TextOccurrences(new ValueList<TextOccurrence>(found.Select(f => new TextOccurrence($"{f.Table}.{f.Column}")
        {
            Row = f.Row,
            Change = f.Change is { } change ? new ChangeRef(change.Id, change.Coordinates, change.Hlc) : null,
        })));
    }

    /// <summary>
    /// Every place a seed holds the marker: any text in any column of any of its rows, at any depth
    /// of a column that holds a collection. A seed carries no change log.
    /// </summary>
    public Task<TextOccurrences> FindText(SeedFile seed, string marker)
    {
        ArgumentNullException.ThrowIfNull(seed);
        ArgumentException.ThrowIfNullOrEmpty(marker);
        var document = SeedDocument.FromBytes(seed.Content.Span);
        var found = new List<TextOccurrence>();
        foreach (var row in document.Rows.All().Where(r => r is not null))
        {
            var table = row.GetType().Name is var name && name.EndsWith("Row", StringComparison.Ordinal) ? name[..^3] : row.GetType().Name;
            if (JsonNode.Parse(JsonSerializer.Serialize(row, row.GetType(), CoreJson.Options)) is not JsonObject columns)
            {
                continue;
            }

            foreach (var (column, value) in columns)
            {
                if (Holds(value, marker))
                {
                    found.Add(new TextOccurrence($"{table}.{column}") { Row = row.Entity });
                }
            }
        }

        return Task.FromResult(new TextOccurrences(new ValueList<TextOccurrence>(found)));
    }

    /// <summary>
    /// The seed with other chunks in the rows of one generation, each at its ordinal: a null chunk is a null in the
    /// place of its row.
    /// </summary>
    public Task<SeedFile> ForgeSeed(SeedFile seed, EntityRef generation, ValueList<ChunkContent> chunks, ContentHash? recordedHash)
    {
        ArgumentNullException.ThrowIfNull(seed);
        ArgumentNullException.ThrowIfNull(chunks);
        var document = SeedDocument.FromBytes(seed.Content.Span);
        var carried = document.Rows.Chunks.Count(c => c?.GenerationId == generation.Id);
        if (carried == 0 || carried != chunks.Count)
        {
            throw new InvalidOperationException($"The seed carries {carried} chunks of {generation}, and the forgery names {chunks.Count}.");
        }

        var forged = document with
        {
            Rows = document.Rows with
            {
                Chunks = [.. document.Rows.Chunks.Select(c => c?.GenerationId != generation.Id ? c! : ProductSiteHost.WithContent(c, chunks[c.Ordinal])!)],
                Generations = [.. document.Rows.Generations.Select(g => g.Id == generation.Id && recordedHash is { } hash ? g with { OutputHash = hash } : g)],
            },
        };
        return Task.FromResult(new SeedFile(forged.ToBytes()));
    }

    private static bool Holds(JsonNode? node, string marker) => node switch
    {
        JsonObject o => o.Any(p => Holds(p.Value, marker)),
        JsonArray a => a.Any(e => Holds(e, marker)),
        JsonValue v => v.TryGetValue<string>(out var text) && text.Contains(marker, StringComparison.Ordinal),
        _ => false,
    };

    internal static SiteHostNotImplementedException Missing(string member, string package) => new(member, package);

    /// <summary>
    /// The settings a site runs with on a harness database: the product's provider for it and its
    /// connection string, and every other setting at the product's default (the row lock, and on
    /// PostgreSQL the timeouts and keepalives of P0-18). The product's own tests build their stores
    /// with it, so that they run on whichever database the run uses. Its interceptors record every
    /// statement sent to the database (<see cref="SiteDatabase.Executed"/>), for the guard on ordering
    /// that a run on PostgreSQL checks at disposal, and check that every writer's transaction takes the
    /// counter before it sends anything else (<see cref="WriterOrderGuard"/>): a caller adds interceptors
    /// of its own to them, never in place of them. <paramref name="checkWriterOrder"/> is false only for the
    /// allocator's own tests, whose transactions write before the counter on purpose to test
    /// <c>ISiteTransaction.Prepare</c>, which no transaction of the product uses (decision 56).
    /// </summary>
    public static SiteDatabaseSettings SettingsOf(SiteDatabase database, bool checkWriterOrder = true)
    {
        ArgumentNullException.ThrowIfNull(database);
        var provider = ProductSiteHost.ProviderOf(database);
        var settings = new SiteDatabaseSettings(provider, database.ConnectionString)
        {
            // A change a run makes from test code comes first, as a change to the product would.
            Interceptors = checkWriterOrder && Mutations.ChecksWriterOrder
                ? [.. Mutations.ForThisRun(), new StatementRecorder(database), .. new WriterOrderGuard(database).Interceptors, .. StatementInventory.For(provider)]
                : [.. Mutations.ForThisRun(), new StatementRecorder(database), .. StatementInventory.For(provider)],
        };
        if (settings.Provider == SiteDatabaseProviders.PostgreSql)
        {
            // The store connects with the timeouts added to the string, one string for writers and one
            // for readers, and pools each: the provider closes those pools before it copies or drops.
            database.ConnectsWith(SiteDatabaseProviders.PostgreSqlConnection(settings, forWriters: true));
            database.ConnectsWith(SiteDatabaseProviders.PostgreSqlConnection(settings, forWriters: false));
        }

        return settings;
    }
}

/// <summary>
/// One instance of the product: the composition root of one <see cref="SiteService"/> on the
/// instance's database, with the machine's sources and the race scheduler's interceptor.
/// </summary>
public sealed partial class ProductSiteHost : ISiteHost
{
    private readonly SiteService _site;
    private readonly EfSiteStore _store;

    // Both may be set by the two actions of a race on two threads (engine.md, "For P0-19"); each is
    // published to every thread at once, and each action reads one whole value.
    private volatile SiteBuild _build;

    /// <summary>
    /// The link to the peer, as a service keeps its configured peer, which reaches whichever instance
    /// of the peer site answers there now: the one a restore, a seed or <c>replication enable</c> was
    /// given, then the one of each later exchange that reached its responder. Completing the restore
    /// and starting the service use it to attempt a refused or interrupted adoption again, and to ask
    /// for a mark left pending while the peer was out of reach. A link bound for good to the instance
    /// a restore met would ask an instance its peer site has since replaced, and the pending mark
    /// would never be captured although the peer answers every exchange (the fuzzer's 132).
    /// </summary>
    private volatile IPeerLink? _peer;

    /// <summary>The peer's instance answered an exchange over this channel: it is where the peer site answers now.</summary>
    private void Reached(IPeerChannel responder) => _peer = LinkTo(responder);

    public ProductSiteHost(SiteHostContext context)
        : this(context, [])
    {
    }

    /// <summary>A host whose store also carries <paramref name="mutation"/>, before the harness's own interceptors.</summary>
    public ProductSiteHost(SiteHostContext context, IReadOnlyList<IInterceptor> mutation)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(mutation);
        Context = context;
        var settings = ProductSite.SettingsOf(context.Database);
        var database = settings with
        {
            // A change from test code comes first, as a change to the product would: the harness's own
            // interceptors see the statements it sends, not the ones the product made.
            Interceptors =
            [
                .. mutation,
                .. settings.Interceptors,
                new InterleavingInterceptor(context.Interleaving, context.Instance),
                new ExclusionInterceptor(context.Interleaving, context.Instance),
            ],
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
            MinimumAge = context.Settings.MinimumAge,
            EmbeddingGracePeriod = context.Settings.EmbeddingGracePeriod,
            OriginUnreachableTimeout = context.Settings.OriginUnreachableTimeout,
            FreshnessWindow = context.Settings.FreshnessWindow,
            LostHistoryBound = context.Settings.LostHistoryBound,

            // A mechanism, not a rule: the harness hashes passwords cheaply so that its worlds run fast.
            PasswordIterations = 1_000,
        };
        _store = new EfSiteStore(database);
        _site = new SiteService(environment, _store);
        _build = context.Build;
        _site.SetBuild(BuildOf(context.Build));
    }

    public SiteHostContext Context { get; }

    // ---- Lifecycle --------------------------------------------------------------------------

    public Task Start() => _site.Start(_peer);

    public Task Stop() => _site.Stop();

    public Task StoreRunningTime() => ProductSlice.StoreRunningTime(_site, CancellationToken.None);

    /// <summary>
    /// The site on a new database, whose schema is made here from the model in place of the program that hosts
    /// a site, which migrates before it opens one: the product's own procedure makes none (decision 123).
    /// </summary>
    public async Task<SiteBootstrap> Initialise()
    {
        await _store.CreateSchema(CancellationToken.None);
        var bootstrap = await _site.Initialise();
        return new SiteBootstrap(bootstrap.Administrator, bootstrap.Jobs);
    }

    /// <summary>
    /// One pass of a job: retention, which issues the purges X-3 allows and removes the activity audit
    /// events K-3 allows; the pruning of the change log (K-1); chunk collection (G-6); and the
    /// embedding reconciler (G-5, G-7).
    /// </summary>
    public async Task<JobReport> RunJob(SiteJob job)
    {
        switch (job)
        {
            case SiteJob.Retention:
                var retention = await _site.RunRetention();
                return new JobReport(job) { PurgesIssued = new ValueList<EntityRef>(retention.Purged) };
            case SiteJob.ChangeLogPruning:
                var pruning = await _site.PruneChangeLog();
                return new JobReport(job) { ChangesPruned = new ValueList<ChangeRef>(pruning.Pruned.Select(c => new ChangeRef(c.Id, c.Coordinates, c.Hlc))) };
            case SiteJob.ChunkCollection:
                var collected = await _site.CollectChunks();
                return new JobReport(job) { GenerationsCollected = new ValueList<EntityRef>(collected.Collected) };
            case SiteJob.EmbeddingReconciler:
                var reconciled = await _site.ReconcileEmbeddings();
                return new JobReport(job)
                {
                    VectorsRemoved = new ValueList<SourceInSpace>(reconciled.VectorsRemoved.Select(Map)),
                    QueuedForLocalEmbedding = new ValueList<SourceInSpace>(reconciled.Queued.Select(Map)),
                };
            default:
                throw new ArgumentOutOfRangeException(nameof(job), job, "The host knows no such job.");
        }
    }

    internal static SourceInSpace Map(SourceSpace pair) => new(pair.Source, new EntityRef(EntityKind.EmbeddingSpace, pair.Space));

    /// <summary>
    /// The build this instance runs from now on: its rule versions, the change types it does not
    /// know and its removal versions (D-9); a build that raises the rule version runs the
    /// re-projection step as it is set (P-9).
    /// </summary>
    public async Task SetBuild(SiteBuild build)
    {
        ArgumentNullException.ThrowIfNull(build);
        await _site.Upgrade(BuildOf(build));
        _build = build;
    }

    // ---- Restore and seed -------------------------------------------------------------------

    /// <summary>
    /// Steps 1 to 4 on the database the engine restored: the product's load, adoption and, for an
    /// isolated restore that does not stop, its opening. <c>KeepSiteCredentials</c> is read by the
    /// site-local security reset of phase 1A, which phase 0 does not run.
    /// </summary>
    public async Task<RestoreReport> RestoreBackup(RestoreBackup restore, IPeerChannel peer)
    {
        ArgumentNullException.ThrowIfNull(restore);
        ArgumentNullException.ThrowIfNull(peer);
        _peer = LinkTo(peer);
        var options = new RestoreOptions(restore.Rejoin, restore.OpenDegradedIfUnreachable, restore.StopBeforeReplay) { Peer = PeerOf(peer) };
        return Map(await _site.RestoreBackup(options, _peer));
    }

    public async Task<RestoreReport> EnableReplication(EnableReplication enable, IPeerChannel peer)
    {
        ArgumentNullException.ThrowIfNull(enable);
        ArgumentNullException.ThrowIfNull(peer);
        _peer = LinkTo(peer);
        return Map(await _site.EnableReplication(_peer));
    }

    public async Task<RestoreReport> CompleteRestore() => Map(await _site.CompleteRestore(_peer));

    /// <summary>
    /// The product refuses an export at an instance that has adopted no incarnation (decision 49). The
    /// contract's export answers a seed and has no refusal to carry, so that refusal reaches the test
    /// as an error naming it until the contract gives the export one.
    /// </summary>
    public async Task<SeedFile> ExportSeed() =>
        await _site.ExportSeed() is { Seed: { } seed }
            ? new SeedFile(seed)
            : throw new InvalidOperationException("The product refused the seed export as not adopted (I-9): the contract's ExportSeed has no refusal to carry it.");

    /// <summary>The load of a seed into a new database, whose schema is made as <see cref="Initialise"/> makes it.</summary>
    public async Task<RestoreReport> LoadSeed(SeedFile seed, IPeerChannel peer)
    {
        ArgumentNullException.ThrowIfNull(seed);
        ArgumentNullException.ThrowIfNull(peer);
        await _store.CreateSchema(CancellationToken.None);
        _peer = LinkTo(peer);
        return Map(await _site.LoadSeed(seed.Content.ToArray(), _peer));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static BuildProfile BuildOf(SiteBuild build) =>
        new(build.Rules) { UnknownChangeTypes = build.UnknownChangeTypes, RemovalVersions = build.RemovalVersions };

    internal static string ProviderOf(SiteDatabase database) => database.Provider switch
    {
        SiteDatabase.Sqlite => SiteDatabaseProviders.Sqlite,
        SiteDatabase.PostgreSql => SiteDatabaseProviders.PostgreSql,
        var other => throw new NotSupportedException($"The product site host has no mapping for the database provider '{other}' yet."),
    };

    /// <summary>
    /// A restore's progress as the contract reports it. By the lead's ruling an adoption refused
    /// after a load reports the step <see cref="RestoreStep.Replaying"/> with its refusal, as does a
    /// restore that learned during its replay that its incarnation is retired (I-8). A refused
    /// <c>replication enable</c> reports where the site stands, with the refusal. A state machine
    /// stopped at step 3 reports <see cref="RestoreStep.PrunedHistory"/>, with no refusal: the
    /// contract has no refusal of that kind, and the step says it. One that found it has gone back
    /// reports <see cref="RestoreStep.GoneBack"/>, with the refusal its writes now meet (I-10).
    /// </summary>
    private RestoreReport Map(RestoreProgress progress) =>
        new(
            Context.Instance,
            progress.GoneBack ? RestoreStep.GoneBack : progress.PrunedHistory ? RestoreStep.PrunedHistory : Map(progress.Phase, progress.Mode))
        {
            Incarnation = progress.Phase == RestorePhase.Loaded ? null : progress.Incarnation,
            Refusal = progress.Refusal is { } refusal ? Map(refusal) : null,
            PeerCall = progress.PeerCall switch
            {
                null => null,
                PeerCallFailure.Unreachable => ExchangeResult.Unreachable,
                PeerCallFailure.NotRegistered => ExchangeResult.NotRegistered,
                PeerCallFailure.OlderInstanceAlone => ExchangeResult.OlderInstanceAlone,
                var other => throw new ArgumentOutOfRangeException(nameof(progress), other, null),
            },
            ChunkSetsAtFault = progress.ChunkSetsAtFault,
        };

    internal static RestoreStep Map(RestorePhase phase, ServiceMode mode) => phase switch
    {
        RestorePhase.Loaded => RestoreStep.Replaying,
        RestorePhase.Adopted => RestoreStep.Adopted,
        RestorePhase.Replaying => RestoreStep.Replaying,
        RestorePhase.Open => mode switch
        {
            ServiceMode.OpenIsolated => RestoreStep.OpenIsolated,
            ServiceMode.OpenDegraded => RestoreStep.OpenDegraded,
            _ => RestoreStep.Open,
        },
        _ => throw new ArgumentOutOfRangeException(nameof(phase), phase, null),
    };

    private static SiteHostNotImplementedException Missing(string member, string package) => ProductSite.Missing(member, package);

    private ChannelLink LinkTo(IPeerChannel channel) => new(channel, PeerOf(channel));

    /// <summary>The engine's channel as the product's link to its peer: bytes out, bytes or nothing back.</summary>
    private sealed class ChannelLink(IPeerChannel channel, SiteId peer) : IPeerLink
    {
        public SiteId? Site => peer;

        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) =>
            (await channel.Send(new ExchangeMessage(request)))?.Content.ToArray();
    }
}
