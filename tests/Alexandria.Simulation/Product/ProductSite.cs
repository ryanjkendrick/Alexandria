using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;
using Alexandria.Simulation.Hosting;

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
    public ISiteHost CreateHost(SiteHostContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new ProductSiteHost(context);
    }

    /// <summary>
    /// The replicated model as the product's EF Core model maps it, with the role declared for each
    /// column where it is mapped, and the change types its handlers register with their rows of the
    /// X-9 table. No handler of this build removes a replicated row.
    /// </summary>
    public Task<ReplicatedModelDescription> Model() => Task.FromResult(new ReplicatedModelDescription(
        new ValueList<TableDescription>(SiteModel.Describe().Select(ProductSiteHost.Map)),
        new ValueList<ChangeTypeDescription>(ChangeRules.All.Select(r => new ChangeTypeDescription(r.Type, ProductSiteHost.Map(r.Scope)))),
        ValueList<RowRemovalDescription>.Empty));

    public Task<SeedContents> DescribeSeed(SeedFile seed) => throw Missing(nameof(DescribeSeed), "P0-11");

    public Task<TextOccurrences> FindText(SiteDatabase database, string marker) => throw Missing("FindText in a database", "P0-13");

    public Task<TextOccurrences> FindText(SeedFile seed, string marker) => throw Missing("FindText in a seed", "P0-11");

    internal static SiteHostNotImplementedException Missing(string member, string package) => new(member, package);
}

/// <summary>
/// One instance of the product: the composition root of one <see cref="SiteService"/> on the
/// instance's database, with the machine's sources and the race scheduler's interceptor.
/// </summary>
public sealed partial class ProductSiteHost : ISiteHost
{
    private readonly SiteService _site;
    private SiteBuild _build;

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

            // A mechanism, not a rule: the harness hashes passwords cheaply so that its worlds run fast.
            PasswordIterations = 1_000,
        };
        _site = new SiteService(environment, new EfSiteStore(database));
        _build = context.Build;
        _site.SetBuild(BuildOf(context.Build));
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

    public Task<JobReport> RunJob(SiteJob job) =>
        throw Missing($"{nameof(RunJob)}({job})", job is SiteJob.ChunkCollection or SiteJob.EmbeddingReconciler ? "P0-15" : "P0-16");

    /// <summary>The build this instance runs from now on: the change types it does not know and its removal versions (D-9).</summary>
    public Task SetBuild(SiteBuild build)
    {
        ArgumentNullException.ThrowIfNull(build);
        _site.SetBuild(BuildOf(build));
        _build = build;
        return Task.CompletedTask;
    }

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

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static BuildProfile BuildOf(SiteBuild build) =>
        new(build.Rules) { UnknownChangeTypes = build.UnknownChangeTypes, RemovalVersions = build.RemovalVersions };

    private static string ProviderOf(SiteDatabase database) => database.Provider switch
    {
        SiteDatabase.Sqlite => SiteDatabaseProviders.Sqlite,
        var other => throw new NotSupportedException($"The product site host has no mapping for the database provider '{other}' yet."),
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

    private static RestoreStep Map(RestorePhase phase) => phase switch
    {
        RestorePhase.Adopted => RestoreStep.Adopted,
        RestorePhase.Replaying => RestoreStep.Replaying,
        RestorePhase.Open => RestoreStep.Open,
        _ => throw new ArgumentOutOfRangeException(nameof(phase), phase, null),
    };

    private static SiteHostNotImplementedException Missing(string member, string package) => ProductSite.Missing(member, package);

    /// <summary>The engine's channel as the product's link to its peer: bytes out, bytes or nothing back.</summary>
    private sealed class ChannelLink(IPeerChannel channel) : IPeerLink
    {
        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) =>
            (await channel.Send(new ExchangeMessage(request)))?.Content.ToArray();
    }
}
