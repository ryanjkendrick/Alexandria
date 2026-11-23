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

    /// <summary>For every stream of which this site holds change rows, the lowest sequence it holds, in one query.</summary>
    Task<IReadOnlyDictionary<OriginStream, Sequence>> LowestChanges(CancellationToken cancellationToken);

    Task<IReadOnlyList<ReplicationPeerRow>> Peers(CancellationToken cancellationToken);

    Task<IReadOnlyList<ReplicationCursorRow>> Cursors(CancellationToken cancellationToken);

    /// <summary>The cursor of one stream, if this site keeps one.</summary>
    Task<ReplicationCursorRow?> Cursor(OriginStream stream, CancellationToken cancellationToken);

    Task<IReadOnlyList<SiteRow>> Sites(CancellationToken cancellationToken);

    /// <summary>Every replicated row of every replicated table, each table in key order (a seed's content).</summary>
    Task<IReadOnlyList<ReplicatedRow>> ReplicatedRows(CancellationToken cancellationToken);

    /// <summary>The row of a replicated table with the given key (an entity identifier), if this site holds it.</summary>
    Task<T?> Find<T>(EntityId key, CancellationToken cancellationToken)
        where T : ReplicatedRow;

    /// <summary>Every row of one replicated table, in key order.</summary>
    Task<IReadOnlyList<T>> All<T>(CancellationToken cancellationToken)
        where T : ReplicatedRow;

    /// <summary>Every buffered change, by stream and sequence.</summary>
    Task<IReadOnlyList<BufferedChangeRow>> Buffer(CancellationToken cancellationToken);

    /// <summary>The buffered changes that wait for an entity, through the index of what they wait for.</summary>
    Task<IReadOnlyList<ChangeId>> WaitingFor(EntityRef dependency, CancellationToken cancellationToken);

    /// <summary>The lowest sequence of a stream held in the buffer, if any is.</summary>
    Task<Sequence?> LowestBuffered(OriginStream stream, CancellationToken cancellationToken);

    /// <summary>Every change this site rejected, in the order of their coordinates.</summary>
    Task<IReadOnlyList<RejectedChangeRow>> Rejections(CancellationToken cancellationToken);

    /// <summary>The record of the rejection of one change, if this site rejected it.</summary>
    Task<RejectedChangeRow?> Rejection(ChangeId change, CancellationToken cancellationToken);

    /// <summary>Every removal of a replicated row recorded at this site, in the order recorded.</summary>
    Task<IReadOnlyList<RowRemovalRow>> Removals(CancellationToken cancellationToken);

    /// <summary>
    /// The audit events with one action recorded by one site, read by a query on both, never by
    /// loading the table: for the alerts an audited action raises where it was taken (T-6).
    /// </summary>
    Task<IReadOnlyList<AuditEventRow>> AuditEvents(string action, SiteId site, CancellationToken cancellationToken);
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

    Task Put(SiteStateRow state, CancellationToken cancellationToken);

    /// <summary>Holds a change in the buffer, or replaces its entry, with the index of what it waits for.</summary>
    Task Put(BufferedChangeRow buffered, CancellationToken cancellationToken);

    /// <summary>Lets a change leave the buffer, with its index entries.</summary>
    Task Unbuffer(ChangeId change, CancellationToken cancellationToken);

    /// <summary>Records a rejection, or replaces the record of the same change.</summary>
    Task Put(RejectedChangeRow rejection, CancellationToken cancellationToken);

    /// <summary>Removes the record of the rejection of a change, if there is one.</summary>
    Task RemoveRejection(ChangeId change, CancellationToken cancellationToken);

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

/// <summary>One site's database as the product's procedures see it.</summary>
public interface ISiteStore
{
    /// <summary>Creates the schema in an empty database.</summary>
    Task CreateSchema(CancellationToken cancellationToken);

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
