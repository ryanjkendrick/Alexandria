using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Product;

// The product behind the site host. Nothing is implemented yet: every member throws
// SiteHostNotImplementedException naming the package expected to provide it (see
// docs/implementation/engine.md). Packages P0-8 to P0-16 replace these bodies with calls into
// Alexandria.Replication and Alexandria.Infrastructure; none of them may decide anything a rule
// decides here, which is the product's to do.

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

/// <summary>One instance of the product.</summary>
public sealed class ProductSiteHost(SiteHostContext context) : ISiteHost
{
    public SiteHostContext Context { get; } = context;

    public Task Start() => throw Missing(nameof(Start), "P0-8");

    public Task Stop() => throw Missing(nameof(Stop), "P0-8");

    public Task<SiteBootstrap> Initialise() => throw Missing(nameof(Initialise), "P0-8");

    public Task<WriteOutcome<T>> Write<T>(SiteWrite<T> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        throw Missing($"{nameof(Write)}({write.GetType().Name})", PackageOf(write));
    }

    public Task<JobReport> RunJob(SiteJob job) =>
        throw Missing($"{nameof(RunJob)}({job})", job is SiteJob.ChunkCollection or SiteJob.EmbeddingReconciler ? "P0-15" : "P0-16");

    public Task SetBuild(SiteBuild build) => throw Missing(nameof(SetBuild), "P0-9");

    public Task<PullHandshake> OpenPull(IPeerChannel responder) => throw Missing(nameof(OpenPull), "P0-9");

    public Task<BatchOutcome> PullChanges(IPeerChannel responder, StreamFetch fetch) => throw Missing(nameof(PullChanges), "P0-9");

    public Task<ChunkSetOutcome> PullChunkSets(IPeerChannel responder) => throw Missing(nameof(PullChunkSets), "P0-9");

    public Task<DeliveryReport> PullEverything(IPeerChannel responder) => throw Missing(nameof(PullEverything), "P0-9");

    public Task<ExchangeMessage> Respond(SiteId caller, ExchangeMessage request) => throw Missing(nameof(Respond), "P0-9");

    public Task<BatchOutcome> ReceiveForged(ChangeEnvelope original, Forgery forgery) => throw Missing(nameof(ReceiveForged), "P0-9");

    public Task<RestoreReport> RestoreBackup(RestoreBackup restore, IPeerChannel peer) => throw Missing(nameof(RestoreBackup), "P0-11");

    public Task<RestoreReport> EnableReplication(EnableReplication enable, IPeerChannel peer) => throw Missing(nameof(EnableReplication), "P0-11");

    public Task<RestoreReport> CompleteRestore() => throw Missing(nameof(CompleteRestore), "P0-11");

    public Task<SeedFile> ExportSeed() => throw Missing(nameof(ExportSeed), "P0-11");

    public Task<RestoreReport> LoadSeed(SeedFile seed, IPeerChannel peer) => throw Missing(nameof(LoadSeed), "P0-11");

    public Task<ReplicatedState> State() => throw Missing(nameof(State), "P0-9");

    public Task<ProjectionState> RecomputedProjections() => throw Missing(nameof(RecomputedProjections), "P0-12");

    public Task<DerivedDataState> Derived() => throw Missing(nameof(Derived), "P0-15");

    public Task<ReplicationState> Replication() => throw Missing(nameof(Replication), "P0-8");

    public Task<ChangeLogState> Log() => throw Missing(nameof(Log), "P0-8");

    public Task<SiteReport> Report() => throw Missing(nameof(Report), "P0-8");

    public Task<ValueList<RowRemoval>> Removals() => throw Missing(nameof(Removals), "P0-13");

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>The package expected to provide a write's handler, as engine.md lists it.</summary>
    private static string PackageOf<T>(SiteWrite<T> write) => write switch
    {
        CreateProject or CreatePage or UpdatePage or ConfigurePeer => "P0-8",
        AcceptSkew => "P0-10",
        Expunge => "P0-13",
        DeleteConversation or DismissConversationFlag => "P0-14",
        CreateChunkingConfiguration or CreateEmbeddingSpace or SetEmbeddingRole or PublishGeneration or PublishEmbeddings => "P0-15",
        _ => "P0-9",
    };

    private static SiteHostNotImplementedException Missing(string member, string package) => ProductSite.Missing(member, package);
}
