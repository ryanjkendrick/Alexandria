namespace Alexandria.Core.Storage;

// The persistence ports: what the product's procedures (Alexandria.Replication) need from a site's
// database, which Alexandria.Infrastructure implements with EF Core on either provider. Nothing here
// names a provider, a connection or an EF Core type. Later packages add rows and methods.

/// <summary>Reads of one site's database.</summary>
public interface ISiteReader
{
    Task<SiteCounter?> Counter(CancellationToken cancellationToken);

    Task<SiteStateRow?> State(CancellationToken cancellationToken);

    /// <summary>Every change row stored, by origin, incarnation and sequence.</summary>
    Task<IReadOnlyList<ChangeRow>> Changes(CancellationToken cancellationToken);

    /// <summary>The change row at the given coordinates, if this site stores one.</summary>
    Task<ChangeRow?> ChangeAt(Coordinates coordinates, CancellationToken cancellationToken);

    /// <summary>The change row with the given identifier, if this site stores one.</summary>
    Task<ChangeRow?> ChangeById(ChangeId id, CancellationToken cancellationToken);

    /// <summary>
    /// The change rows of one stream above <paramref name="after"/> and at most
    /// <paramref name="through"/>, in sequence order, at most <paramref name="limit"/> of them: read
    /// from the database in that range and order, never by loading the log.
    /// </summary>
    Task<IReadOnlyList<ChangeRow>> ChangesOfStream(
        OriginStream stream, Sequence after, Sequence through, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// For every stream of which this site holds change rows, the lowest sequence it holds: one probe of the
    /// index on the stream's coordinates for each stream and each origin, never a read of the whole log.
    /// </summary>
    Task<IReadOnlyDictionary<OriginStream, Sequence>> LowestChanges(CancellationToken cancellationToken);

    Task<IReadOnlyList<ReplicationPeerRow>> Peers(CancellationToken cancellationToken);

    Task<IReadOnlyList<ReplicationCursorRow>> Cursors(CancellationToken cancellationToken);

    /// <summary>The cursor of one stream, if this site keeps one.</summary>
    Task<ReplicationCursorRow?> Cursor(OriginStream stream, CancellationToken cancellationToken);

    /// <summary>Where this site's log of each stream starts (K-1), by stream; a stream it holds from its first change has none.</summary>
    Task<IReadOnlyList<ChangeLogStartRow>> LogStarts(CancellationToken cancellationToken);

    /// <summary>Where this site's log of one stream starts, if it does not hold the stream from its first change (K-1).</summary>
    Task<ChangeLogStartRow?> LogStart(OriginStream stream, CancellationToken cancellationToken);

    Task<IReadOnlyList<SiteRow>> Sites(CancellationToken cancellationToken);

    /// <summary>Every replicated row of every replicated table, each table in key order (a seed's content).</summary>
    Task<IReadOnlyList<ReplicatedRow>> ReplicatedRows(CancellationToken cancellationToken);

    /// <summary>The row of a replicated table with the given key (an entity identifier), if this site holds it.</summary>
    Task<T?> Find<T>(EntityId key, CancellationToken cancellationToken)
        where T : ReplicatedRow;

    /// <summary>
    /// Whether a local credential other than <paramref name="except"/>'s, enabled or not, holds the sign-in name,
    /// which is given in its stored form (P-10): one probe of the index on the names.
    /// </summary>
    Task<bool> IsSignInNameHeld(string name, EntityId except, CancellationToken cancellationToken);

    /// <summary>Every row of one replicated table, in key order.</summary>
    Task<IReadOnlyList<T>> All<T>(CancellationToken cancellationToken)
        where T : ReplicatedRow;

    /// <summary>Every buffered change, by stream and sequence.</summary>
    Task<IReadOnlyList<BufferedChangeRow>> Buffer(CancellationToken cancellationToken);

    /// <summary>
    /// The changes of one stream held in the buffer for one reason, by sequence: read by a query on the
    /// stream's coordinates, never by loading the buffer. They are the rows of <see cref="Buffer"/> of that
    /// stream and reason, in the same order.
    /// </summary>
    Task<IReadOnlyList<BufferedChangeRow>> BufferedOf(OriginStream stream, BufferReason reason, CancellationToken cancellationToken);

    /// <summary>The changes of every stream of one origin held in the buffer for one reason, by stream and sequence, as <see cref="BufferedOf(OriginStream, BufferReason, CancellationToken)"/>.</summary>
    Task<IReadOnlyList<BufferedChangeRow>> BufferedOf(SiteId origin, BufferReason reason, CancellationToken cancellationToken);

    /// <summary>
    /// The buffered entries of the changes named that are in the buffer, by stream and sequence: read by
    /// queries on their identifiers, never by loading the buffer.
    /// </summary>
    Task<IReadOnlyList<BufferedChangeRow>> BufferedEntries(IReadOnlyCollection<ChangeId> changes, CancellationToken cancellationToken);

    /// <summary>The buffered changes that wait for an entity, through the index of what they wait for.</summary>
    Task<IReadOnlyList<ChangeId>> WaitingFor(EntityRef dependency, CancellationToken cancellationToken);

    /// <summary>The lowest sequence of a stream held in the buffer for one of <paramref name="reasons"/>, if any is.</summary>
    Task<Sequence?> LowestBuffered(OriginStream stream, IReadOnlyCollection<BufferReason> reasons, CancellationToken cancellationToken);

    /// <summary>Every change this site rejected, in the order of their coordinates.</summary>
    Task<IReadOnlyList<RejectedChangeRow>> Rejections(CancellationToken cancellationToken);

    /// <summary>What exchanges said of the incarnations of sites whose rows were not held then (I-5; decision 58).</summary>
    Task<IReadOnlyList<PendingIncarnationsRow>> PendingIncarnations(CancellationToken cancellationToken);

    /// <summary>The record of the rejection of one change, if this site rejected it.</summary>
    Task<RejectedChangeRow?> Rejection(ChangeId change, CancellationToken cancellationToken);

    /// <summary>Every removal of a replicated row recorded at this site, in the order recorded.</summary>
    Task<IReadOnlyList<RowRemovalRow>> Removals(CancellationToken cancellationToken);

    /// <summary>
    /// The audit events with one action recorded by one site, read by a query on both, never by
    /// loading the table: for the alerts an audited action raises where it was taken (T-6).
    /// </summary>
    Task<IReadOnlyList<AuditEventRow>> AuditEvents(string action, SiteId site, CancellationToken cancellationToken);

    /// <summary>
    /// The audit events with one action, whichever site recorded them, read by a query on it, in
    /// key order: for what is computed from events of both sites, such as the flags of X-8.
    /// </summary>
    Task<IReadOnlyList<AuditEventRow>> AuditEvents(string action, CancellationToken cancellationToken);

    /// <summary>The conversations one principal owns, read by a query on the owner, in key order (X-8).</summary>
    Task<IReadOnlyList<ConversationRow>> ConversationsOwnedBy(EntityId principal, CancellationToken cancellationToken);

    /// <summary>The messages of one conversation, read by a query on it, in key order (X-8).</summary>
    Task<IReadOnlyList<MessageRow>> MessagesOf(EntityId conversation, CancellationToken cancellationToken);

    /// <summary>The pages whose <c>ProjectId</c> register holds the project, read by a query, in key order.</summary>
    Task<IReadOnlyList<PageRow>> PagesIn(EntityId project, CancellationToken cancellationToken);

    /// <summary>The documents whose <c>ProjectId</c> register holds the project, in key order.</summary>
    Task<IReadOnlyList<DocumentRow>> DocumentsIn(EntityId project, CancellationToken cancellationToken);

    /// <summary>The revisions of one page, the stub rows of purged ones included (X-6), in key order.</summary>
    Task<IReadOnlyList<PageRevisionRow>> RevisionsOf(EntityId page, CancellationToken cancellationToken);

    /// <summary>The versions of one document, the stub rows of purged ones included (X-6), in key order.</summary>
    Task<IReadOnlyList<DocumentVersionRow>> VersionsOf(EntityId document, CancellationToken cancellationToken);

    /// <summary>The attachments of one page, in key order.</summary>
    Task<IReadOnlyList<AttachmentRow>> AttachmentsOf(EntityId page, CancellationToken cancellationToken);

    /// <summary>The label assignments of one page or document, whatever their register holds, in key order.</summary>
    Task<IReadOnlyList<LabelAssignmentRow>> LabelAssignmentsOf(EntityRef target, CancellationToken cancellationToken);

    /// <summary>The memberships of one project, whatever their role register holds, in key order.</summary>
    Task<IReadOnlyList<ProjectMembershipRow>> MembershipsOf(EntityId project, CancellationToken cancellationToken);

    /// <summary>The model policy entries of one project, in key order.</summary>
    Task<IReadOnlyList<ProjectModelPolicyEntryRow>> PolicyEntriesOf(EntityId project, CancellationToken cancellationToken);

    /// <summary>
    /// The change rows whose purge scope holds the entity (X-9), purges excepted since their scope
    /// is empty, by origin, incarnation and sequence: read by a query, never by loading the log.
    /// </summary>
    Task<IReadOnlyList<ChangeRow>> ChangesInScope(EntityRef entity, CancellationToken cancellationToken);

    /// <summary>
    /// The change rows of messages whose payload names the entity, as a prompt source or a citation,
    /// by origin, incarnation and sequence: read by a query, never by loading the log.
    /// The payload is matched as text as a first filter, and the caller compares the sources and
    /// citations it reads as values. The text is an entity reference as <see cref="CoreJson"/> writes it: a
    /// message change is stored in that spelling whatever it came in, but for one that waits unread (D-9).
    /// </summary>
    Task<IReadOnlyList<ChangeRow>> MessageChangesNaming(EntityRef entity, CancellationToken cancellationToken);

    /// <summary>The buffered entry of one change, if it is buffered.</summary>
    Task<BufferedChangeRow?> BufferedEntry(ChangeId change, CancellationToken cancellationToken);

    /// <summary>The records of the removals of one row, in the order recorded.</summary>
    Task<IReadOnlyList<RowRemovalRow>> RemovalsOf(EntityRef row, CancellationToken cancellationToken);

    /// <summary>
    /// The projected values stored for pages (P-2, P-5): of the pages named, or of every page when
    /// none are named. A projection is read by the projections themselves, by the handlers that
    /// record what the site can see, and by observations; never by a change's rule (P-1).
    /// </summary>
    Task<IReadOnlyDictionary<EntityId, PageProjected>> PagesProjected(IReadOnlyCollection<EntityId>? pages, CancellationToken cancellationToken);

    /// <summary>The projected values stored for documents (P-5), as <see cref="PagesProjected"/>.</summary>
    Task<IReadOnlyDictionary<EntityId, DocumentProjected>> DocumentsProjected(IReadOnlyCollection<EntityId>? documents, CancellationToken cancellationToken);

    /// <summary>The projected values stored for projects (P-3, P-6), as <see cref="PagesProjected"/>.</summary>
    Task<IReadOnlyDictionary<EntityId, ProjectProjected>> ProjectsProjected(IReadOnlyCollection<EntityId>? projects, CancellationToken cancellationToken);

    // ---- Derived data (G-1 to G-8) --------------------------------------------------------------

    /// <summary>The generation rows of one source, read by a query on it, in key order.</summary>
    Task<IReadOnlyList<DerivationGenerationRow>> GenerationsOf(EntityRef source, CancellationToken cancellationToken);

    /// <summary>The generation rows of the sources of one page or document, read by a query on it, in key order.</summary>
    Task<IReadOnlyList<DerivationGenerationRow>> GenerationsUnder(EntityRef root, CancellationToken cancellationToken);

    /// <summary>The chunks of one generation this site holds, in ordinal order.</summary>
    Task<IReadOnlyList<ChunkRow>> ChunksOf(EntityId generation, CancellationToken cancellationToken);

    /// <summary>The vectors this site holds on the chunks of one generation, in every space, in key order.</summary>
    Task<IReadOnlyList<EmbeddingRow>> EmbeddingsOf(EntityId generation, CancellationToken cancellationToken);

    /// <summary>What this site holds of one generation (site-local), if it holds its row.</summary>
    Task<GenerationStoreRow?> GenerationStore(EntityId generation, CancellationToken cancellationToken);

    /// <summary>What this site holds of every generation, in key order.</summary>
    Task<IReadOnlyList<GenerationStoreRow>> GenerationStores(CancellationToken cancellationToken);

    /// <summary>The role every embedding space has at this site, with the profile it runs for it (site-local).</summary>
    Task<IReadOnlyList<EmbeddingSpaceStateRow>> SpaceRoles(CancellationToken cancellationToken);

    /// <summary>What the reconciler has queued for local embedding (site-local).</summary>
    Task<IReadOnlyList<DueEmbeddingRow>> DueEmbeddings(CancellationToken cancellationToken);

    // ---- Retention (K-1 to K-4, X-3, D-10) -------------------------------------------------------

    /// <summary>When this site stored a delete record or an audit event (K-2), if it keeps a receipt of it.</summary>
    Task<ReceiptRow?> Receipt(ReceiptKind kind, string key, CancellationToken cancellationToken);

    /// <summary>The stub change rows this site stores (X-2), by origin, incarnation and sequence: read by a query on the stub flag.</summary>
    Task<IReadOnlyList<ChangeRow>> Stubs(CancellationToken cancellationToken);

    /// <summary>The messages this site holds in the redacted form (X-7), read by a query on the flag, in key order.</summary>
    Task<IReadOnlyList<MessageRow>> RedactedMessages(CancellationToken cancellationToken);

    /// <summary>
    /// The audit events of one class of which this site keeps a receipt, each with its receipt, where
    /// both the receipt's storing and the event's creation time are at or before
    /// <paramref name="notAfter"/>, in key order (K-3): the receipts stored by then are read by one query,
    /// and their events by queries on their keys, never by loading the table. An event whose age on the
    /// wall clock cannot have passed is not read.
    /// </summary>
    Task<IReadOnlyList<AuditEventReceipt>> AuditEventsStoredBy(AuditClass auditClass, DateTimeOffset notAfter, CancellationToken cancellationToken);
}

/// <summary>An audit event and this site's receipt of it (K-2, K-3).</summary>
public sealed record AuditEventReceipt(AuditEventRow Event, ReceiptRow Receipt);

/// <summary>
/// The projected columns of a page as stored (P-2, P-5): its effective parent (null is its
/// project's root), whether it is displaced, deleted or delete-conflicted. Computed, never written
/// by a rule, and read by no rule (P-1).
/// </summary>
public sealed record PageProjected(EntityId? ParentPageId, bool IsDisplaced, bool IsDeleted, bool IsDeleteConflicted)
{
    /// <summary>What a page holds before its first projection, within the transaction that creates it.</summary>
    public static PageProjected None { get; } = new(null, false, false, false);
}

/// <summary>The projected columns of a document as stored (P-5).</summary>
public sealed record DocumentProjected(bool IsDeleted, bool IsDeleteConflicted)
{
    public static DocumentProjected None { get; } = new(false, false);
}

/// <summary>
/// The projected columns of a project as stored (P-3, P-6): its key in normalised form (null only
/// inside the transaction that creates it, before its projection), whether it is deleted, and
/// whether it has unseen content.
/// </summary>
public sealed record ProjectProjected(string? Key, bool IsDeleted, bool HasUnseenContent)
{
    public static ProjectProjected None { get; } = new(null, false, false);
}

/// <summary>
/// Reads and writes inside one transaction. Nothing is written until the transaction commits, and
/// a transaction that rolls back leaves nothing.
/// </summary>
public interface ISiteWriter : ISiteReader
{
    void AddChange(ChangeRow change);

    /// <summary>Replaces a stored change row with the same identifier, as its disposition is recorded.</summary>
    void ReplaceChange(ChangeRow change);

    /// <summary>Inserts a replicated row.</summary>
    void Add(ReplicatedRow row);

    /// <summary>Replaces an existing replicated row with the same key.</summary>
    void Replace(ReplicatedRow row);

    /// <summary>
    /// Removes a replicated row, declaring which removal of K-3 it is. The storage records every
    /// removal of a replicated row with its cause when the transaction saves, whoever removed it,
    /// so a removal made any other way is recorded too, as <see cref="RemovalCause.Other"/>.
    /// </summary>
    void Remove(ReplicatedRow row, RemovalCause cause, EntityRef? purgedEntity);

    Task Put(ReplicationPeerRow peer, CancellationToken cancellationToken);

    Task Put(ReplicationCursorRow cursor, CancellationToken cancellationToken);

    /// <summary>
    /// Writes where the log of a stream starts, as the load of a seed does for each starting cursor above
    /// zero (K-1). Pruning writes it with the rows it removes (<see cref="PruneChanges"/>).
    /// </summary>
    Task Put(ChangeLogStartRow start, CancellationToken cancellationToken);

    Task Put(SiteStateRow state, CancellationToken cancellationToken);

    /// <summary>Holds a change in the buffer, or replaces its entry, with the index of what it waits for.</summary>
    Task Put(BufferedChangeRow buffered, CancellationToken cancellationToken);

    /// <summary>Lets a change leave the buffer, with its index entries.</summary>
    Task Unbuffer(ChangeId change, CancellationToken cancellationToken);

    /// <summary>Records a rejection, or replaces the record of the same change.</summary>
    Task Put(RejectedChangeRow rejection, CancellationToken cancellationToken);

    /// <summary>Keeps one more report of what an exchange said of a site's incarnations while its row is not held.</summary>
    Task Put(PendingIncarnationsRow pending, CancellationToken cancellationToken);

    /// <summary>Forgets every report kept of a site's incarnations, once merged into its row.</summary>
    Task RemovePendingIncarnations(SiteId site, CancellationToken cancellationToken);

    /// <summary>
    /// Stores the projected columns of a page the site holds, through the tracked row and nothing
    /// else of it. Only the projections write these (P-1).
    /// </summary>
    Task Store(EntityId page, PageProjected projected, CancellationToken cancellationToken);

    /// <summary>Stores the projected columns of a document, as <see cref="Store(EntityId, PageProjected, CancellationToken)"/>.</summary>
    Task Store(EntityId document, DocumentProjected projected, CancellationToken cancellationToken);

    /// <summary>Stores the projected columns of a project, as <see cref="Store(EntityId, PageProjected, CancellationToken)"/>.</summary>
    Task Store(EntityId project, ProjectProjected projected, CancellationToken cancellationToken);

    /// <summary>Removes the record of the rejection of a change, if there is one.</summary>
    Task RemoveRejection(ChangeId change, CancellationToken cancellationToken);

    /// <summary>Records what this site holds of a generation, or replaces the record (site-local).</summary>
    Task Put(GenerationStoreRow store, CancellationToken cancellationToken);

    /// <summary>Forgets what this site held of a generation, as its row is purged (X-5; site-local).</summary>
    Task ForgetGeneration(EntityId generation, CancellationToken cancellationToken);

    /// <summary>Records the role an embedding space has at this site, or replaces it (site-local).</summary>
    Task Put(EmbeddingSpaceStateRow role, CancellationToken cancellationToken);

    /// <summary>Replaces what the reconciler has queued for local embedding with <paramref name="due"/> (site-local).</summary>
    Task SetDueEmbeddings(IReadOnlyCollection<DueEmbeddingRow> due, CancellationToken cancellationToken);

    /// <summary>Takes one source off the queue for local embedding, in one space or, with none named, in every space.</summary>
    Task RemoveDueEmbedding(EntityRef source, EntityId? space, CancellationToken cancellationToken);

    /// <summary>
    /// Records when this site stored a delete record or an audit event (K-2), unless it holds a
    /// receipt of it already: the first storing is kept, never replaced.
    /// </summary>
    Task Receive(ReceiptRow receipt, CancellationToken cancellationToken);

    /// <summary>Adds an event to the index feed (site-local), with the sequence its caller took from the counter under the exclusion.</summary>
    void AddIndexChange(IndexChangeRow change);

    /// <summary>
    /// Records receipts that the caller knows this site holds none of, each inserted with no read before
    /// it: a seed load, into an empty database. A receipt held already fails the transaction as it saves.
    /// </summary>
    void AddReceipts(IEnumerable<ReceiptRow> receipts);

    /// <summary>
    /// Asks that the rest of this transaction run with no statement limit and no limit on its time idle
    /// inside the transaction, where the database has them (PostgreSQL's writer connections); the limit on
    /// a wait for a lock stays. Only a seed load asks, into a database that holds no counter yet: a site
    /// with no counter has no incarnation, so no other writer of it gets past its own checks, and a large
    /// seed takes minutes. (On PostgreSQL there is then no counter row to lock: the load takes no
    /// exclusion, and two loads or an initialisation meet only at the commit.) Where the database holds a
    /// counter the call is refused, by throwing. The limits come back when this transaction ends, whether
    /// it commits or not; under the single committer, which runs several transactions in one database
    /// transaction, they are put back as the part that asked commits, so the parts after it keep the
    /// writer's limits.
    /// </summary>
    Task LiftStatementAndIdleLimits(CancellationToken cancellationToken);

    /// <summary>
    /// Forgets the receipts of one kind of records that are gone, as <see cref="ForgetReceipt"/> does for
    /// each, by a statement for each chunk of keys rather than one for each receipt.
    /// </summary>
    Task ForgetReceipts(ReceiptKind kind, IReadOnlyCollection<string> keys, CancellationToken cancellationToken);

    /// <summary>
    /// Reads the pages, documents and projects named, to have their projections stored next in this
    /// transaction (<see cref="Store(EntityId, PageProjected, CancellationToken)"/> and the others), by
    /// queries on their keys in chunks: each store then finds its row already read. Nothing is written.
    /// </summary>
    Task ReadToStore(
        IReadOnlyCollection<EntityId> pages, IReadOnlyCollection<EntityId> documents, IReadOnlyCollection<EntityId> projects, CancellationToken cancellationToken);

    /// <summary>Forgets the receipt of a record that is gone: an audit event removed, or the delete records of a purged entity.</summary>
    Task ForgetReceipt(ReceiptKind kind, string key, CancellationToken cancellationToken);

    /// <summary>
    /// Prunes the change rows of one stream at or below <paramref name="through"/> (K-1), and writes with
    /// them where the stream's log starts from then on: <paramref name="start"/>, the last change of the
    /// stream among them. A start above it that is held already stays, since a log start never falls. The
    /// log is neither replicated nor a set of replicated rows, so this records no removal of a replicated
    /// row (K-3); the caller has judged every row it removes, and gives no start only where none of them
    /// is a change of the stream.
    /// </summary>
    Task PruneChanges(OriginStream stream, Sequence through, ChangeLogStartRow? start, CancellationToken cancellationToken);

    /// <summary>Writes what the transaction has written so far, inside it, so that later reads see it.</summary>
    Task Flush(CancellationToken cancellationToken);
}

/// <summary>What a transaction keeps when it ends: its result, whether it commits, and the counter to store.</summary>
/// <param name="Result">What the transaction returns to its caller.</param>
/// <param name="Commit">False rolls the transaction back, keeping nothing.</param>
/// <param name="Counter">The counter to store when it commits; null leaves the counter as it was.</param>
public sealed record TransactionEnd<T>(T Result, bool Commit, SiteCounter? Counter)
{
    public static TransactionEnd<T> Committed(T result, SiteCounter? counter) => new(result, true, counter);

    public static TransactionEnd<T> RolledBack(T result) => new(result, false, null);
}

/// <summary>
/// One write transaction, in two parts: first, unstamped work that no decision reads; then, under
/// the exclusion that allocates sequences and the HLC (T-1, T-2), everything a decision reads,
/// every decision, and the stamped work, with nothing but local row writes until commit.
/// <para>
/// Read nothing in <see cref="Prepare"/> that decides whether or what the transaction writes. Before
/// the exclusion another transaction may still commit, and on PostgreSQL at read committed a read
/// made there can be stale by the time the transaction commits. Validation, refusals and every read
/// they need (a duplicate check, the site's state, its peers) belong in <see cref="UnderExclusion"/>.
/// <see cref="Prepare"/> is for bulky rows nothing yet refers to, written early so that the
/// exclusion is held as briefly as possible.
/// </para>
/// </summary>
public interface ISiteTransaction<T>
{
    /// <summary>Unstamped work that no decision reads, before the exclusion is taken.</summary>
    Task Prepare(ISiteWriter writer, CancellationToken cancellationToken);

    /// <summary>
    /// Under the exclusion, given the counter as it stands now (null before the site has one): the
    /// reads every decision needs, the decisions, the stamped writes, and how the transaction ends.
    /// </summary>
    Task<TransactionEnd<T>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken);
}

/// <summary>
/// The one exclusion under which a transaction takes its sequences and its HLC (<c>ISequenceAllocator</c>
/// of the data model). Either mechanism the plan names fits behind it: a row lock on the counter held
/// until commit, each transaction running its own parts; or a single committer that runs queued
/// transactions one after another, several in one database transaction. Every write is in a
/// transaction.
/// </summary>
public interface ISequenceAllocator
{
    Task<T> Run<T>(ISiteTransaction<T> transaction, CancellationToken cancellationToken);
}

/// <summary>
/// What became of an attempt to truncate a database's write-ahead log after a purge (decisions 112 and 123).
/// Three values, since a truth value would claim, where there is no such log, that nothing is left or that something is.
/// </summary>
public enum LogTruncation
{
    /// <summary>The log was truncated: nothing of what was purged is left in it.</summary>
    Truncated,

    /// <summary>Something stood in the way; it is tried again.</summary>
    Blocked,

    /// <summary>There is no such log: on PostgreSQL, and on a database in memory.</summary>
    NotApplicable,
}

/// <summary>One site's database as the product's procedures see it.</summary>
public interface ISiteStore
{
    /// <summary>
    /// Creates the schema in an empty database from the model, with no history of migrations: for tests and
    /// tools, which make many. The product never calls it: the host migrates before it opens a site (decision 123).
    /// </summary>
    Task CreateSchema(CancellationToken cancellationToken);

    /// <summary>
    /// Truncates the write-ahead log of a database that has one, so that nothing a purge removed is left in it
    /// (decision 112), once every transaction of the caller has ended. Where something stands in its way it gives
    /// up and says so, never by an exception. A store whose database has no such log answers that it does not
    /// apply; one that wraps another hands the question on.
    /// </summary>
    Task<LogTruncation> TruncateLog(CancellationToken cancellationToken);

    /// <summary>Reads outside any transaction, as observations do; each read sees what is committed then.</summary>
    Task<T> Read<T>(Func<ISiteReader, Task<T>> read, CancellationToken cancellationToken);

    /// <summary>
    /// Reads in one read transaction, all from one consistent snapshot (repeatable read on
    /// PostgreSQL): for what must not mix two moments, such as a seed export or an answer to a peer.
    /// It writes nothing.
    /// </summary>
    Task<T> ReadConsistent<T>(Func<ISiteReader, Task<T>> read, CancellationToken cancellationToken);

    /// <summary>The allocator every write transaction runs through.</summary>
    ISequenceAllocator Transactions { get; }
}
