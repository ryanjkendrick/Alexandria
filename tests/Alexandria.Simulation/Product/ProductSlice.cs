using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Sites;
using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Product;

// The part of the contract that only the product answers (P1A-1): what the schema package adds to the
// product's own database and handlers, which the reference model has no counterpart of. Each member states
// what a specification test needs and nothing about how the product does it; the names of the product's own
// types and methods are the engineer's to choose. A member the product does not have yet throws
// SiteHostNotImplementedException, as the members of the site host do. Nothing a rule decides is decided here.

/// <summary>A file as a handler is given it: its name, and the hash, size and media type measured as it was uploaded (decision 115).</summary>
public sealed record UploadedFile(string FileName, ContentHash Hash, long SizeBytes, string MediaType);

/// <summary>One end of a chunk's location: the page (from 1; null where the format has none), the block and the offset in it, in UTF-16 code units.</summary>
public sealed record ChunkPlace(int? Page, string Block, int Offset);

/// <summary>A chunk with everything the data model stores of it (decision 109).</summary>
public sealed record DerivedChunk(string Text, ValueList<string> Heading, int LocationSchemeVersion, ChunkPlace Start, ChunkPlace End, int TokenCount);

/// <summary>An event of the index feed: its kind, by the data model's name for it, and what it is about.</summary>
public sealed record IndexEvent(string Kind, EntityRef Target);

/// <summary>What the product offers for the schema of the slice; see the note above.</summary>
public static class ProductSlice
{
    private const string Package = "P1A-1";

    // ---- The database -----------------------------------------------------------------------------

    /// <summary>Brings the store's database to the current schema by the checked-in migrations of its provider (decision 113).</summary>
    public static Task Migrate(EfSiteStore store, CancellationToken cancellationToken) => throw Missing(nameof(Migrate));

    /// <summary>The checked-in create script that the baseline migration of a provider (<see cref="SiteDatabaseProviders"/>) runs, as it is checked in (decision 113).</summary>
    public static string BaselineScript(string provider) => throw Missing(nameof(BaselineScript));

    /// <summary>
    /// A store that takes the time from <paramref name="time"/> wherever it waits or tries again: the queue of
    /// writers and the repeated checkpoint on SQLite (decision 112).
    /// </summary>
    public static EfSiteStore OpenStore(SiteDatabaseSettings settings, TimeProvider time) => throw Missing(nameof(OpenStore));

    /// <summary>
    /// Runs <paramref name="work"/> while it holds the store's queue of writers, having said that the holder is a
    /// backup, so that the bound of the writes waiting behind it does not run (decision 112).
    /// </summary>
    public static Task HoldQueueAsBackup(EfSiteStore store, Func<CancellationToken, Task> work, CancellationToken cancellationToken) =>
        throw Missing(nameof(HoldQueueAsBackup));

    /// <summary>
    /// Appends events to the index feed in one write transaction, in their order, by the one method that appends
    /// under the counter (decision 110), and commits it or rolls it back.
    /// </summary>
    public static Task AppendIndexEvents(EfSiteStore store, IReadOnlyList<IndexEvent> events, bool commit, CancellationToken cancellationToken) =>
        throw Missing(nameof(AppendIndexEvents));

    // ---- The running time -------------------------------------------------------------------------

    /// <summary>
    /// The call a host's timer makes (decision 116): stores the running-time counter in a transaction of its own
    /// where this process has stored nothing for five minutes, and otherwise does nothing.
    /// </summary>
    public static Task StoreRunningTime(SiteService site, CancellationToken cancellationToken) => throw Missing(nameof(StoreRunningTime));

    // ---- The handlers that take a file, and the lines a person writes about a version (decision 115) -------

    public static Task<LocalWriteOutcome<(EntityRef Document, EntityRef Version)>> CreateDocument(
        SiteService site, EntityRef actor, EntityId project, string title, UploadedFile file, string? comment, CancellationToken cancellationToken) =>
        throw Missing(nameof(CreateDocument));

    /// <summary>Adds a version of a document to its version <paramref name="parent"/>.</summary>
    public static Task<LocalWriteOutcome<EntityRef>> AddVersion(
        SiteService site, EntityRef actor, EntityId document, EntityId parent, UploadedFile file, string? comment, CancellationToken cancellationToken) =>
        throw Missing(nameof(AddVersion));

    public static Task<LocalWriteOutcome<EntityRef>> AddAttachment(
        SiteService site, EntityRef actor, EntityId page, UploadedFile file, CancellationToken cancellationToken) =>
        throw Missing(nameof(AddAttachment));

    /// <summary>Adds a revision of a page to its revision <paramref name="parent"/>, with the author's line about it, if any.</summary>
    public static Task<LocalWriteOutcome<EntityRef>> AddPageRevision(
        SiteService site, EntityRef actor, EntityId page, EntityId parent, string markdown, string? summary, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);
        return summary is null
            ? site.AddRevision(actor, new EntityRef(EntityKind.Page, page), parent, ValueSet<EntityId>.Empty, markdown, fileName: null, cancellationToken)
            : throw Missing(nameof(AddPageRevision));
    }

    // ---- Handlers whose request changes shape in this package, for tests that need them as they are ------------

    /// <summary>Sets the password of a principal's local credential and nothing else of it.</summary>
    public static Task<LocalWriteOutcome<bool>> SetPassword(
        SiteService site, EntityRef actor, EntityId principal, string password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);
        return site.SetCredential(actor, principal, new CredentialEdit(new FieldValue<string>(password), null, null, null), cancellationToken);
    }

    /// <summary>Publishes the generation of a source by extractor and chunker 1, as the contract's list of texts.</summary>
    public static Task<LocalWriteOutcome<GenerationPublication>> PublishGeneration(
        SiteService site, EntityRef actor, EntityRef source, EntityRef root, EntityId configuration, IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);
        return site.PublishGeneration(actor, source, root, 1, 1, configuration, texts, cancellationToken);
    }

    /// <summary>
    /// Expunges by the site's own handler, and says whether it committed and whether the checkpoint that follows
    /// its purges truncated the write-ahead log, which the handler's result carries (decisions 112 and 120).
    /// </summary>
    public static Task<(bool Committed, bool LogTruncated)> Expunge(
        SiteService site, EntityRef actor, IReadOnlyList<EntityRef> targets, string reason, CancellationToken cancellationToken) => throw Missing(nameof(Expunge));

    // ---- Derived data -----------------------------------------------------------------------------

    /// <summary>The output hash of a generation that holds these chunks, in this order (G-3; decision 109).</summary>
    public static ContentHash OutputHash(IReadOnlyList<DerivedChunk> chunks) => throw Missing(nameof(OutputHash));

    /// <summary>What the one shared function makes of a text of the contract, for the product's adapter and the model alike (decisions 109 and 120).</summary>
    public static DerivedChunk ChunkOf(string text) => throw Missing(nameof(ChunkOf));

    private static SiteHostNotImplementedException Missing(string member) => new($"{nameof(ProductSlice)}.{member}", Package);
}
