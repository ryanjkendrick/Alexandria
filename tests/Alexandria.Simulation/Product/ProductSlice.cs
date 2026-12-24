using System.Security.Cryptography;
using System.Text;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Infrastructure.Persistence.Migrations;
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

/// <summary>
/// What an expunge, or a request for a principal's conversations, says of the checkpoint tried after its last transaction (decisions 112, 121 and 123). It has
/// three values because a truth value would claim, where there is no write-ahead log of SQLite's, what nobody
/// can: that nothing is left, or that something is.
/// </summary>
public enum CheckpointResult
{
    /// <summary>The log was truncated, and nothing of what was purged is left in it.</summary>
    Truncated,

    /// <summary>Something stood in the way; the checkpoint is tried again.</summary>
    Blocked,

    /// <summary>There is no such log: on PostgreSQL, and on a database in memory.</summary>
    NotApplicable,
}

/// <summary>What the product offers for the schema of the slice; see the note above.</summary>
public static class ProductSlice
{
    // ---- The database -----------------------------------------------------------------------------

    /// <summary>
    /// Brings the store's database to the current schema by the checked-in migrations of its provider (decision
    /// 113), as a host or the command does before it opens a site. A database that has tables and no history of
    /// migrations is refused with <see cref="InvalidOperationException"/>, which says so, and is left as it was
    /// (decision 123).
    /// </summary>
    public static Task Migrate(EfSiteStore store, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store.Migrate(cancellationToken);
    }

    /// <summary>The checked-in create script that the baseline migration of a provider (<see cref="SiteDatabaseProviders"/>) runs, as it is checked in (decision 113).</summary>
    public static string BaselineScript(string provider) => SiteMigrations.BaselineScript(provider);

    /// <summary>
    /// A store that takes the time from <paramref name="time"/> wherever it waits or tries again: the queue of
    /// writers and the repeated checkpoint on SQLite (decision 112).
    /// </summary>
    public static EfSiteStore OpenStore(SiteDatabaseSettings settings, TimeProvider time) => new(settings, time);

    /// <summary>
    /// Runs <paramref name="work"/> while it holds the store's queue of writers, having said that the holder is a
    /// backup, so that the bound of the writes waiting behind it does not run (decision 112).
    /// </summary>
    public static Task HoldQueueAsBackup(EfSiteStore store, Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store.HoldWritersForBackup(work, cancellationToken);
    }

    /// <summary>
    /// Whether the store's server flushes a commit to the disk, as the check at the start finds it: false where a
    /// PostgreSQL server runs with <c>fsync</c> off, which is not supported (decision 122); true on SQLite, whose
    /// setting is the connection's own. What the start does with the answer is not asked here.
    /// </summary>
    public static Task<bool> ServerCommitsDurably(EfSiteStore store, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store.CommitsDurably(cancellationToken);
    }

    /// <summary>
    /// Appends events to the index feed in one write transaction of the site, in their order, by the one method
    /// that appends under the counter (decision 110), and commits it or rolls it back. It is the service's and not
    /// the store's, because a site-local write stores the running time as every other does (K-2; decision 116).
    /// </summary>
    public static Task AppendIndexEvents(SiteService site, IReadOnlyList<IndexEvent> events, bool commit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(events);
        return commit ? site.AppendIndexEvents(events.Select(Fed), cancellationToken) : RolledBack();

        // The product's append commits unless it fails, so this one fails after its last event.
        async Task RolledBack()
        {
            try
            {
                await site.AppendIndexEvents(events.Select(Fed).Concat(Enumerable.Range(0, 1).Select<int, IndexFeedEvent>(_ => throw new AppendRolledBackException())), cancellationToken);
            }
            catch (AppendRolledBackException)
            {
                return;
            }

            throw new InvalidOperationException("The append was expected to fail with its events.");
        }

        static IndexFeedEvent Fed(IndexEvent one) => new(Enum.Parse<IndexChangeKind>(one.Kind), one.Target);
    }

    private sealed class AppendRolledBackException : Exception;

    // ---- The running time -------------------------------------------------------------------------

    /// <summary>
    /// The call a host's timer makes (decision 116): stores the running-time counter in a transaction of its own
    /// where this process has stored nothing for five minutes, and otherwise does nothing.
    /// </summary>
    public static Task StoreRunningTime(SiteService site, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);
        return site.StoreRunningTime(cancellationToken);
    }

    // ---- The handlers that take a file, and the lines a person writes about a version (decision 115) -------

    public static Task<LocalWriteOutcome<(EntityRef Document, EntityRef Version)>> CreateDocument(
        SiteService site, EntityRef actor, EntityId project, string title, UploadedFile file, string? comment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(file);
        return site.CreateDocument(actor, project, title, file.FileName, UploadOf(file), "/", comment, cancellationToken);
    }

    /// <summary>Adds a version of a document to its version <paramref name="parent"/>.</summary>
    public static Task<LocalWriteOutcome<EntityRef>> AddVersion(
        SiteService site, EntityRef actor, EntityId document, EntityId parent, UploadedFile file, string? comment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(file);
        return site.AddVersion(
            actor, new EntityRef(EntityKind.Document, document), parent, ValueSet<EntityId>.Empty, file.FileName, UploadOf(file), comment, cancellationToken: cancellationToken);
    }

    public static Task<LocalWriteOutcome<EntityRef>> AddAttachment(
        SiteService site, EntityRef actor, EntityId page, UploadedFile file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(file);
        return site.AddAttachment(actor, page, file.FileName, UploadOf(file), cancellationToken);
    }

    /// <summary>The file whose bytes are a text of the contract as UTF-8, measured as an upload measures them; null, which every handler refuses, for no text.</summary>
    public static FileUpload FileOf(string? content, string? mediaType = null)
    {
        if (content is null)
        {
            return null!;
        }

        var bytes = Encoding.UTF8.GetBytes(content);
        return new FileUpload(ContentHash.FromBytes(SHA256.HashData(bytes)), bytes.Length, mediaType);
    }

    private static FileUpload UploadOf(UploadedFile file) => new(file.Hash, file.SizeBytes, file.MediaType);

    /// <summary>Adds a revision of a page to its revision <paramref name="parent"/>, with the author's line about it, if any.</summary>
    public static Task<LocalWriteOutcome<EntityRef>> AddPageRevision(
        SiteService site, EntityRef actor, EntityId page, EntityId parent, string markdown, string? summary, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);
        return site.AddRevision(actor, new EntityRef(EntityKind.Page, page), parent, ValueSet<EntityId>.Empty, markdown, summary, cancellationToken);
    }

    /// <summary>Gives a principal's local credential a sign-in name, or none, and changes nothing else of it (P-10; decision 108).</summary>
    public static Task<LocalWriteOutcome<bool>> SetSignInName(
        SiteService site, EntityRef actor, EntityId principal, string? name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);
        return site.SetCredential(actor, principal, new CredentialEdit(null, null, null, null, new FieldValue<string?>(name)), cancellationToken);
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
    /// Expunges by the site's own handler, and says whether it committed and what became of the checkpoint that
    /// follows its last transaction, which the handler's result carries (decisions 112, 120 and 121). It
    /// and <see cref="ExpungeConversationsOf"/> report one, and no other handler does (decision 123).
    /// </summary>
    public static async Task<(bool Committed, CheckpointResult Checkpoint)> Expunge(
        SiteService site, EntityRef actor, IReadOnlyList<EntityRef> targets, string reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);
        return Reported(await site.Expunge(actor, targets, reason, cancellationToken));
    }

    /// <summary>Purges every conversation of a principal that a request names (X-8) by the site's own handler, and says what <see cref="Expunge"/> says.</summary>
    public static async Task<(bool Committed, CheckpointResult Checkpoint)> ExpungeConversationsOf(
        SiteService site, EntityRef actor, ConversationRequest request, string reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);
        return Reported(await site.ExpungeConversationsOf(actor, request, reason, cancellationToken));
    }

    private static (bool Committed, CheckpointResult Checkpoint) Reported<T>(LocalWriteOutcome<T> outcome) =>
        (outcome.IsCommitted, outcome.LogTruncation switch
        {
            LogTruncation.Truncated => CheckpointResult.Truncated,
            LogTruncation.Blocked => CheckpointResult.Blocked,
            LogTruncation.NotApplicable => CheckpointResult.NotApplicable,
            _ => throw new InvalidOperationException("The command purged nothing, and so says nothing of the log."),
        });

    // ---- Derived data -----------------------------------------------------------------------------

    /// <summary>Publishes the generation of a source by extractor and chunker 1, with everything its chunks hold (decision 109).</summary>
    public static Task<LocalWriteOutcome<GenerationPublication>> PublishChunks(
        SiteService site, EntityRef actor, EntityRef source, EntityRef root, EntityId configuration, IReadOnlyList<DerivedChunk> chunks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);
        return site.PublishGeneration(actor, source, root, 1, 1, configuration, [.. chunks.Select(ContentOf)], cancellationToken);
    }

    /// <summary>The chunks of a generation as the rows of <c>Chunk</c> hold them at this store, each field from its column, in ordinal order; none where it holds none.</summary>
    public static Task<IReadOnlyList<DerivedChunk>> StoredChunks(EfSiteStore store, EntityId generation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store.Read<IReadOnlyList<DerivedChunk>>(
            async reader => [.. (await reader.ChunksOf(generation, cancellationToken)).OrderBy(c => c.Ordinal).Select(c => ChunkOf(c.Content))], cancellationToken);
    }

    /// <summary>
    /// Writes the row of <c>IngestionState</c> of a source, with an extraction by the data model's name for it, as
    /// the pipeline of P1A-9 will: this package makes the table, and nothing in it writes a row.
    /// </summary>
    public static Task PutIngestionState(EfSiteStore store, EntityRef source, string extraction, CancellationToken cancellationToken) =>
        throw new SiteHostNotImplementedException($"{nameof(ProductSlice)}.{nameof(PutIngestionState)}", "P1A-9");

    /// <summary>The output hash of a generation that holds these chunks, in this order (G-3; decision 109).</summary>
    public static ContentHash OutputHash(IReadOnlyList<DerivedChunk> chunks) => GenerationOutput.OfChunks(chunks.Select(ContentOf));

    /// <summary>What the one shared function makes of a text of the contract, for the product's adapter and the model alike (decisions 109 and 120).</summary>
    public static DerivedChunk ChunkOf(string text) => ChunkOf(ChunkContent.OfText(text));

    private static ChunkContent ContentOf(DerivedChunk chunk) =>
        new(chunk.Text, chunk.Heading, new ChunkLocation(chunk.LocationSchemeVersion, PointOf(chunk.Start), PointOf(chunk.End)), chunk.TokenCount);

    private static ChunkPoint PointOf(ChunkPlace place) => new(place.Page, place.Block, place.Offset);

    private static DerivedChunk ChunkOf(ChunkContent chunk) =>
        new(chunk.Text, chunk.Heading, chunk.Location.LocationSchemeVersion, PlaceOf(chunk.Location.Start), PlaceOf(chunk.Location.End), chunk.TokenCount);

    private static ChunkPlace PlaceOf(ChunkPoint point) => new(point.Page, point.Block, point.Offset);
}
