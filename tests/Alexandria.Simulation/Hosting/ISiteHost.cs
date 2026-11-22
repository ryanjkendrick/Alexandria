namespace Alexandria.Simulation.Hosting;

// The site host: the one seam through which the harness engine reaches the product. The engine
// implements no rule; every member here is a product procedure or handler that Semantics.cs names,
// and it receives and returns the contract's own values. docs/implementation/engine.md lists the
// package expected to implement each member.
//
// Rules every implementation follows:
// - A member the product does not have yet throws SiteHostNotImplementedException. The engine
//   turns it into the NotImplementedException the contract's stand-in throws.
// - Time, identifiers and chance come only from SiteHostContext.Sources.
// - Before beginning any database transaction at its instance, the host awaits
//   SiteHostContext.Interleaving.Yield(), holding no open transaction at any instance at that
//   moment. This is how Race interleaves two actions at transaction boundaries.
// - Talking to another instance happens only through an IPeerChannel the engine passes in.
// - A host never shares a mutable object with another host: what crosses between instances is
//   bytes (ExchangeMessage, SeedFile) or the contract's immutable values.

/// <summary>
/// The product as the engine sees it: it makes one site host per instance, and answers the
/// questions that concern no running instance.
/// </summary>
public interface ISiteProduct
{
    /// <summary>
    /// A host for one instance, attached to its database and stopped. The engine starts it with
    /// <see cref="ISiteHost.Start"/>.
    /// </summary>
    ISiteHost CreateHost(SiteHostContext context);

    /// <summary><see cref="ISimulationObserver.Model"/>: read from the product's model and handlers.</summary>
    Task<ReplicatedModelDescription> Model();

    /// <summary><see cref="ISimulationObserver.Seed"/>: what a seed export contains.</summary>
    Task<SeedContents> DescribeSeed(SeedFile seed);

    /// <summary>
    /// <see cref="ISimulationObserver.FindText"/> in a database: an instance's own, or a fresh copy
    /// of a backup that the engine restores for the search and discards after it.
    /// </summary>
    Task<TextOccurrences> FindText(SiteDatabase database, string marker);

    /// <summary><see cref="ISimulationObserver.FindText"/> in a seed export.</summary>
    Task<TextOccurrences> FindText(SeedFile seed, string marker);
}

/// <summary>
/// One running instance of the product, on a database of its own. Observations may be called
/// whether the instance is running or stopped. Every other member but Start is called only while
/// it runs: the engine answers for a stopped instance itself (a write is refused as read-only, an
/// exchange is unreachable).
/// </summary>
public interface ISiteHost : IAsyncDisposable
{
    // ---- Lifecycle --------------------------------------------------------------------------

    /// <summary>
    /// Starts the service on its database, reading the clocks as they are now (T-5 judges the time
    /// here after a reboot, a restore or a seed). Called after creation and after every stop.
    /// </summary>
    Task Start();

    /// <summary>
    /// Stops the service, as a shutdown or a crash does. Also called after a pull returned
    /// <see cref="ExchangeResult.PullerStopped"/>, so it must accept a host that has crashed.
    /// </summary>
    Task Stop();

    /// <summary>
    /// Initialises the first site of a world on its empty database: its first incarnation and the
    /// bootstrap System Administrator, a local principal with a local credential that is not
    /// break-glass. Returns that principal and the principal background jobs act as.
    /// </summary>
    Task<SiteBootstrap> Initialise();

    // ---- Local actions ----------------------------------------------------------------------

    /// <summary>
    /// Every <see cref="SiteWrite{TResult}"/>, through the product's domain handlers. Its site
    /// references (a peer, an origin) are resolved with <see cref="SiteHostContext.Directory"/>.
    /// </summary>
    Task<WriteOutcome<T>> Write<T>(SiteWrite<T> write);

    /// <summary><see cref="Simulation.RunJob"/>: one pass of the job, to completion.</summary>
    Task<JobReport> RunJob(SiteJob job);

    /// <summary><see cref="Simulation.SetBuild"/>: the build this instance runs from now on.</summary>
    Task SetBuild(SiteBuild build);

    // ---- One pull exchange, puller side -----------------------------------------------------

    /// <summary>
    /// Opens a pull: sends the handshake request over the channel (acknowledgement, retired map
    /// with fences, versions), evaluates the answer (fence merge, self-fencing, the peer's clock,
    /// the refusals of P-9 and K-4) and returns the streams it selects (I-7), in its own order.
    /// A <see cref="ExchangeResult"/> other than <see cref="ExchangeResult.Completed"/> ends the
    /// exchange; <see cref="ExchangeResult.Unreachable"/> when the channel answered null.
    /// </summary>
    Task<PullHandshake> OpenPull(IPeerChannel responder);

    /// <summary>
    /// Asks the responder for the next changes of one stream, up to <see cref="StreamFetch.Through"/>
    /// and at most <see cref="StreamFetch.Limit"/>, and applies them as one batch in one
    /// transaction. The engine calls it repeatedly to move a stream and chooses the order across
    /// streams. It may be called again with a channel that delivers the earlier answers a second
    /// time (<see cref="Pull.DeliverTwice"/>).
    /// </summary>
    Task<BatchOutcome> PullChanges(IPeerChannel responder, StreamFetch fetch);

    /// <summary>The last part of an exchange: the chunk sets the puller asks for under G-8.</summary>
    Task<ChunkSetOutcome> PullChunkSets(IPeerChannel responder);

    // ---- Responder side and forged deliveries -----------------------------------------------

    /// <summary>
    /// Answers one request from another instance: a handshake, a batch, chunk sets, or a call made
    /// by an adoption or a check. A stale instance fences itself here (I-8).
    /// </summary>
    Task<ExchangeMessage> Respond(ExchangeMessage request);

    /// <summary>
    /// <see cref="DeliverForged"/>: builds the forgery from the original change and admits and
    /// judges it like any received change, moving no cursor.
    /// </summary>
    Task<BatchOutcome> ReceiveForged(ChangeEnvelope original, Forgery forgery);

    // ---- Restore and seed (the engine loads the database; these are the product's steps) ----

    /// <summary>
    /// Steps 2 to 4 of a restore on a database the engine loaded from a backup: adoption (merging
    /// the peer's HLCs first when it answers, I-6), with <see cref="Simulation.RestoreBackup.Rejoin"/>
    /// the pruned-history check, and capturing the high-water mark. Returns
    /// <see cref="RestoreStep.Adopted"/> when the replay is next; the engine then replays with a
    /// pull from the peer and calls <see cref="CompleteRestore"/>, unless the action stops before
    /// the replay. The host reads <c>Rejoin</c>, <c>KeepSiteCredentials</c>,
    /// <c>OpenDegradedIfUnreachable</c>, and <c>StopBeforeReplay</c> where it changes where the host
    /// stops (an isolated restore opens isolated unless it stops); <c>Backup</c>,
    /// <c>ReplaceInstance</c> and <c>WallClockOffset</c> are the engine's.
    /// </summary>
    Task<RestoreReport> RestoreBackup(RestoreBackup restore, IPeerChannel peer);

    /// <summary>
    /// <see cref="Simulation.EnableReplication"/> after an isolated restore, up to the replay, as
    /// <see cref="RestoreBackup"/> returns.
    /// </summary>
    Task<RestoreReport> EnableReplication(EnableReplication enable, IPeerChannel peer);

    /// <summary>Step 5: the open check (<see cref="Simulation.CompleteRestore"/>).</summary>
    Task<RestoreReport> CompleteRestore();

    /// <summary><see cref="Simulation.ExportSeed"/>: replicated rows and starting cursors, as bytes.</summary>
    Task<SeedFile> ExportSeed();

    /// <summary>
    /// Loads a seed into this instance's empty database and adopts, up to the replay, as
    /// <see cref="RestoreBackup"/> returns.
    /// </summary>
    Task<RestoreReport> LoadSeed(SeedFile seed, IPeerChannel peer);

    // ---- Observations (ISimulationObserver, for this instance) ------------------------------

    Task<ReplicatedState> State();

    Task<ProjectionState> RecomputedProjections();

    Task<DerivedDataState> Derived();

    /// <summary>The engine also reads <see cref="ReplicationState.Mode"/> and the peers for reachability and Settle.</summary>
    Task<ReplicationState> Replication();

    Task<ChangeLogState> Log();

    Task<SiteReport> Report();

    Task<ValueList<RowRemoval>> Removals();
}

/// <summary>Everything an instance is given when its host is created.</summary>
/// <param name="Instance">Which instance this is.</param>
/// <param name="Site">Its site's identifier.</param>
/// <param name="Directory">The identifiers of the world's sites, to resolve a <see cref="SiteRef"/>.</param>
/// <param name="Database">The database this instance runs on.</param>
/// <param name="Sources">Its machine's clocks, identifiers and chance (principle 10).</param>
/// <param name="Build">The build it runs at creation.</param>
/// <param name="Settings">The configured bounds of the world.</param>
/// <param name="Interleaving">Awaited before every transaction (see the top of this file).</param>
public sealed record SiteHostContext(
    SiteRef Instance,
    SiteId Site,
    SiteDirectory Directory,
    SiteDatabase Database,
    SiteSources Sources,
    SiteBuild Build,
    ReplicationSettings Settings,
    IInterleaving Interleaving);

/// <summary>The injected sources of <c>Alexandria.Core</c> for one instance's machine.</summary>
public sealed record SiteSources(
    TimeProvider WallClock,
    IMonotonicClock Monotonic,
    IClockSynchronisation Synchronisation,
    IIdentifierSource Identifiers,
    IRandomSource Random);

/// <summary>
/// The world's sites by name, in the order the world spec gives them. Phase 0 worlds have two,
/// fixed at creation. Names compare ordinally, never by culture.
/// </summary>
public sealed class SiteDirectory
{
    private readonly (string Name, SiteId Id)[] _sites;

    public SiteDirectory(IEnumerable<(string Name, SiteId Id)> sites)
    {
        ArgumentNullException.ThrowIfNull(sites);
        _sites = [.. sites];
    }

    public IReadOnlyList<string> Names => [.. _sites.Select(s => s.Name)];

    public IReadOnlyList<SiteId> Ids => [.. _sites.Select(s => s.Id)];

    public SiteId IdOf(string name) =>
        _sites.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal)) is { Name: not null } found
            ? found.Id
            : throw new ArgumentException($"There is no site named {name} in this world.", nameof(name));

    public SiteId IdOf(SiteRef site)
    {
        ArgumentNullException.ThrowIfNull(site);
        return IdOf(site.Name);
    }

    public string NameOf(SiteId site) =>
        _sites.FirstOrDefault(s => s.Id == site) is { Name: not null } found
            ? found.Name
            : throw new ArgumentException($"There is no site {site} in this world.", nameof(site));

    public override string ToString() => string.Join(", ", _sites.Select(s => $"{s.Name} = {s.Id}"));
}

/// <summary>
/// Where an action stops and lets the other action of a race run. Outside a race, and on a
/// provider whose writers run concurrently, it returns at once.
/// </summary>
public interface IInterleaving
{
    /// <summary>
    /// Awaited immediately before the instance begins a database transaction, while the calling
    /// action holds no open transaction at any instance. A synchronous caller may block on it.
    /// </summary>
    ValueTask Yield();
}

/// <summary>A connection from one instance to another, through which bytes move.</summary>
public interface IPeerChannel
{
    /// <summary>The instance at the other end.</summary>
    SiteRef Peer { get; }

    /// <summary>
    /// Delivers a request and returns the answer, or null when the peer cannot be reached now (the
    /// link is down, either instance is stopped, or the peer is in maintenance or opened isolated).
    /// </summary>
    Task<ExchangeMessage?> Send(ExchangeMessage request);
}

/// <summary>Bytes that move between instances. The content is copied on construction.</summary>
public sealed class ExchangeMessage
{
    private readonly byte[] _content;

    public ExchangeMessage(ReadOnlySpan<byte> content) => _content = content.ToArray();

    public ReadOnlyMemory<byte> Content => _content;

    public override string ToString() => $"{_content.Length} bytes";
}

/// <summary>A seed export as the product wrote it. The content is copied on construction.</summary>
public sealed class SeedFile
{
    private readonly byte[] _content;

    public SeedFile(ReadOnlySpan<byte> content) => _content = content.ToArray();

    public ReadOnlyMemory<byte> Content => _content;

    public override string ToString() => $"seed of {_content.Length} bytes";
}

/// <summary>What <see cref="ISiteHost.Initialise"/> created.</summary>
public sealed record SiteBootstrap(EntityRef Administrator, EntityRef Jobs);

/// <summary>
/// The evaluated handshake of a pull. <see cref="Streams"/> is the puller's selection (I-7): each
/// stream it will take, from what it holds to the responder's head or the fence of a retired
/// incarnation.
/// </summary>
public sealed record PullHandshake(ExchangeResult Result)
{
    public ValueList<StreamExtent> Streams { get; init; } = ValueList<StreamExtent>.Empty;

    /// <summary>See <see cref="DeliveryReport.ResponderFenced"/>.</summary>
    public bool ResponderFenced { get; init; }

    /// <summary>See <see cref="DeliveryReport.PullerFenced"/>.</summary>
    public bool PullerFenced { get; init; }

    /// <summary>Buffered changes that left the buffer while the handshake was evaluated.</summary>
    public ValueList<DeliveredChange> FromBuffer { get; init; } = ValueList<DeliveredChange>.Empty;
}

/// <summary>One selected stream: the puller holds it through <see cref="After"/> and takes it through <see cref="Through"/>.</summary>
public sealed record StreamExtent(OriginStream Stream, Sequence After, Sequence Through);

/// <summary>
/// One batch to ask for: the next changes of <see cref="Stream"/>, none above <see cref="Through"/>,
/// at most <see cref="Limit"/> (null is the product's default batch limit).
/// </summary>
public sealed record StreamFetch(OriginStream Stream, Sequence Through)
{
    public int? Limit { get; init; }

    /// <summary>
    /// <see cref="Pull.StopAfterApplying"/>: stop the instance after applying this many changes of
    /// the batch (all of them, if it has fewer), before it commits, so that it rolls back. The host
    /// then returns <see cref="ExchangeResult.PullerStopped"/> with nothing delivered.
    /// </summary>
    public int? StopAfterApplying { get; init; }
}

/// <summary>
/// What one batch did: <see cref="ExchangeResult.Completed"/>, <see cref="ExchangeResult.Unreachable"/>
/// when the channel answered null, or <see cref="ExchangeResult.PullerStopped"/>.
/// </summary>
public sealed record BatchOutcome(ExchangeResult Result, ValueList<DeliveredChange> Delivered)
{
    public ValueList<DeliveredChange> FromBuffer { get; init; } = ValueList<DeliveredChange>.Empty;
}

/// <summary>The chunk sets a pull obtained under G-8.</summary>
public sealed record ChunkSetOutcome(ValueList<EntityRef> Obtained)
{
    public ValueList<DeliveredChange> FromBuffer { get; init; } = ValueList<DeliveredChange>.Empty;
}

/// <summary>
/// Thrown by a site host for a member the product does not implement yet. The engine turns it into
/// the <see cref="NotImplementedException"/> that the contract's stand-in throws, so that a test
/// using it stays honest about why it cannot run.
/// </summary>
public sealed class SiteHostNotImplementedException : Exception
{
    public SiteHostNotImplementedException(string member, string expectedFrom)
        : base($"The site host does not implement {member} yet (expected from {expectedFrom}).")
    {
        Member = member;
        ExpectedFrom = expectedFrom;
    }

    public string Member { get; }

    public string ExpectedFrom { get; }
}
