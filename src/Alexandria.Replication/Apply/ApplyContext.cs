using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Derived;

namespace Alexandria.Replication.Apply;

/// <summary>
/// The rows the rules of derived data read, and what this site holds of them: everything D-4, G-3,
/// G-5, G-6 and G-7 decide from. The currency, liveness and lexically active generation of a
/// source are computed from these rows by the projection functions, never read as stored
/// projections, so a rule given them still reads rows only (P-1). What this site holds of a
/// generation and the role a space has here are site-local (R-7): D-4 reads them because its verdict
/// is about this site's derived rows, which are not claimed to converge (G-4, G-6).
/// </summary>
public interface IDerivedReads
{
    Task<T?> Find<T>(EntityId key)
        where T : ReplicatedRow;

    /// <summary>The revisions of a page, stub rows included (X-6).</summary>
    Task<IReadOnlyList<PageRevisionRow>> RevisionsOf(EntityId page);

    /// <summary>The versions of a document, stub rows included (X-6).</summary>
    Task<IReadOnlyList<DocumentVersionRow>> VersionsOf(EntityId document);

    Task<IReadOnlyList<AttachmentRow>> AttachmentsOf(EntityId page);

    Task<IReadOnlyList<ProjectModelPolicyEntryRow>> PolicyEntriesOf(EntityId project);

    /// <summary>Every model profile, which G-5 reads for the eligible profiles of a space.</summary>
    Task<IReadOnlyList<ModelProfileRow>> Profiles();

    /// <summary>The generation rows of one source.</summary>
    Task<IReadOnlyList<DerivationGenerationRow>> GenerationsOf(EntityRef source);

    /// <summary>The generation rows of the sources of one page or document.</summary>
    Task<IReadOnlyList<DerivationGenerationRow>> GenerationsUnder(EntityRef root);

    /// <summary>The chunks of a generation this site holds, in ordinal order.</summary>
    Task<IReadOnlyList<ChunkRow>> ChunksOf(EntityId generation);

    /// <summary>The vectors this site holds on a generation's chunks, in every space.</summary>
    Task<IReadOnlyList<EmbeddingRow>> EmbeddingsOf(EntityId generation);

    /// <summary>What this site holds of a generation (site-local).</summary>
    Task<GenerationStoreRow?> GenerationStore(EntityId generation);

    /// <summary>The role every space has at this site (site-local).</summary>
    Task<IReadOnlyList<EmbeddingSpaceStateRow>> SpaceRoles();
}

/// <summary>
/// What a change's own rule may do, and all it may read: rows. A rule reads and writes registers,
/// sets and history through row records, which have no projected member, and it is given nothing
/// that reads a projection; so no rule can make a register out of a projected value (P-1). A purge
/// also removes rows (X-5), which only a purge does among the rules (K-3); the rules of derived data
/// replace a losing text's chunks and vectors (G-3, G-4), which are derived rows (K-3), and keep this
/// site's record of what it holds of them (G-6, R-7).
/// </summary>
public interface IRuleContext : IDerivedReads
{
    /// <summary>Entities that came to exist in this transaction, for the buffer to be judged again by (D-1).</summary>
    HashSet<EntityRef> Arrived { get; }

    /// <summary>
    /// Sources a generation of which was published, embedded or collected at this site in this
    /// transaction: every embedding set waiting for a generation of one of them is judged again (D-4).
    /// </summary>
    HashSet<EntityRef> GenerationEvents { get; }

    /// <summary>
    /// The running time of the transaction (K-2), at which this site holds what it writes: G-7's grace
    /// period runs from it (decision 44).
    /// </summary>
    RunningTime RunTime { get; }

    void Add(ReplicatedRow row);

    void Replace(ReplicatedRow row);

    /// <summary>Removes a row the purge of <paramref name="purged"/> takes away (X-5), recorded with the purge as its cause (K-3).</summary>
    void Remove(ReplicatedRow row, EntityRef purged);

    /// <summary>Removes a derived row replaced under G-3 or D-4, recorded as a removal of derived rows (K-3).</summary>
    void RemoveDerived(ReplicatedRow row);

    /// <summary>Records what this site holds of a generation (site-local).</summary>
    Task Hold(GenerationStoreRow store);

    /// <summary>Forgets what this site held of a purged generation, and what it had queued for its source (X-5).</summary>
    Task Forget(EntityId generation, EntityRef source);

    /// <summary>
    /// Sites whose row this transaction applied where none was held: what exchanges said of their
    /// incarnations meanwhile is merged at the transaction's end, after every change it brings
    /// (I-5; decisions 58 and 86).
    /// </summary>
    HashSet<SiteId> SiteRowsArrived { get; }

    /// <summary>The label assignments of a page or document, whatever their register holds.</summary>
    Task<IReadOnlyList<LabelAssignmentRow>> LabelAssignmentsOf(EntityRef target);

    /// <summary>The memberships of a project, whatever their register holds.</summary>
    Task<IReadOnlyList<ProjectMembershipRow>> MembershipsOf(EntityId project);

    /// <summary>
    /// The messages one of whose prompt sources or citations has the entity as its source or its
    /// root: those a purge of the entity blanks (X-5) or, as an expunge, redacts (X-7).
    /// </summary>
    Task<IReadOnlyList<MessageRow>> MessagesNaming(EntityRef entity);

    /// <summary>The messages of a conversation, which its purge removes (X-8).</summary>
    Task<IReadOnlyList<MessageRow>> MessagesOf(EntityId conversation);

    /// <summary>How far this site holds a stream (I-5).</summary>
    Task<Sequence> Received(OriginStream stream);

    /// <summary>
    /// Keeps when this site first stored a delete record or an audit event, or first held a message
    /// redacted, at the transaction's clocks, unless it keeps that already (K-2): apart from the change
    /// row, which is pruned (K-1), and was stored when received, before any wait in the buffer. The receipt
    /// of an audit event is given its class (decision 115); the others have none.
    /// </summary>
    Task Received(ReceiptKind kind, string key, AuditClass? auditClass = null);

    /// <summary>Forgets the receipt of a record that a purge removed with its entity (X-5).</summary>
    Task ForgetReceipt(ReceiptKind kind, string key);
}

/// <summary>
/// One row a change wrote: as it stood before (null for a creation) and as it was written (null for
/// a removal, X-5); at least one of the two is present.
/// </summary>
public sealed record RowWrite(ReplicatedRow? Before, ReplicatedRow? After)
{
    /// <summary>The row as it is now, or as it was before it was removed.</summary>
    public ReplicatedRow Row => After ?? Before ?? throw new InvalidOperationException("A row write has a row before it or after it.");

    public bool IsRemoval => After is null;
}

/// <summary>
/// What a change's own rule works on, inside the transaction that applies it and under the
/// exclusion that allocates sequences, so that every read a decision makes is of a state no other
/// write can change before this one commits (T-2): the site's rows, its counter as it stands, the
/// entities that came to exist in this transaction, for the buffer to be judged again by, and the
/// rows each change wrote or removed, with what they held before, for the projections to be brought
/// up to date by (P-1).
/// </summary>
public sealed class ApplyContext : IRuleContext
{
    private readonly CancellationToken _cancellationToken;
    private readonly Dictionary<EntityRef, ReplicatedRow?> _read = [];
    private readonly List<RowWrite> _written = [];

    public ApplyContext(ISiteWriter data, SiteCounter counter, CancellationToken cancellationToken)
    {
        Data = data ?? throw new ArgumentNullException(nameof(data));
        Counter = counter ?? throw new ArgumentNullException(nameof(counter));
        _cancellationToken = cancellationToken;
    }

    public ISiteWriter Data { get; }

    /// <summary>The counter as the transaction will store it: its clock moves with every change judged (T-3).</summary>
    public SiteCounter Counter { get; set; }

    /// <summary>Entities that came to exist in this transaction, for the buffer to be judged again by (D-1).</summary>
    public HashSet<EntityRef> Arrived { get; } = [];

    /// <inheritdoc/>
    public HashSet<EntityRef> GenerationEvents { get; } = [];

    /// <summary>What the rows written so far could have changed of the activity of generations (G-6).</summary>
    public ActivityNotes Activity { get; } = new();

    /// <summary>The wall clock of the transaction; its creator sets it.</summary>
    public DateTimeOffset Now { get; set; }

    /// <summary>The running time of the transaction (K-2); its creator sets it.</summary>
    public RunningTime RunTime { get; set; }

    public CancellationToken CancellationToken => _cancellationToken;

    /// <summary>
    /// A row as the site holds it. The first read of each row since the writes were last taken is
    /// kept, so that a write to it can be paired with what it held before.
    /// </summary>
    public async Task<T?> Find<T>(EntityId key)
        where T : ReplicatedRow
    {
        var row = await Data.Find<T>(key, _cancellationToken);
        if (row is not null)
        {
            _read.TryAdd(row.Entity, row);
        }

        return row;
    }

    public void Add(ReplicatedRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        Data.Add(row);
        _written.Add(new RowWrite(null, row));
    }

    public void Replace(ReplicatedRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        Data.Replace(row);
        _written.Add(new RowWrite(_read.GetValueOrDefault(row.Entity), row));
    }

    /// <summary>
    /// Removes a row as its purge takes it away: the storage records the removal with the purge as
    /// its cause, and the removal reaches the projections as a written row does, with the row as it
    /// stood before (P-1).
    /// </summary>
    public void Remove(ReplicatedRow row, EntityRef purged)
    {
        ArgumentNullException.ThrowIfNull(row);
        Data.Remove(row, RemovalCause.Purge, purged);
        _written.Add(new RowWrite(_read.GetValueOrDefault(row.Entity) ?? row, null));
    }

    /// <summary>Removes a derived row replaced under G-3 or D-4 (K-3), and lets the projections and the activity of generations see it.</summary>
    public void RemoveDerived(ReplicatedRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        Data.Remove(row, RemovalCause.DerivedRows, null);
        _written.Add(new RowWrite(_read.GetValueOrDefault(row.Entity) ?? row, null));
    }

    public Task Hold(GenerationStoreRow store) => Data.Put(store, _cancellationToken);

    /// <inheritdoc/>
    public HashSet<SiteId> SiteRowsArrived { get; } = [];

    /// <summary>The sites among those whose row this transaction applied for which what was kept of their incarnations is merged (I-5).</summary>
    public HashSet<SiteId> SiteRowsMerged { get; } = [];

    public async Task Forget(EntityId generation, EntityRef source)
    {
        await Data.ForgetGeneration(generation, _cancellationToken);
        await Data.RemoveDueEmbedding(source, null, _cancellationToken);
    }

    public async Task<IReadOnlyList<ModelProfileRow>> Profiles() => await Data.All<ModelProfileRow>(_cancellationToken);

    public Task<IReadOnlyList<DerivationGenerationRow>> GenerationsOf(EntityRef source) => Kept(Data.GenerationsOf(source, _cancellationToken));

    public Task<IReadOnlyList<DerivationGenerationRow>> GenerationsUnder(EntityRef root) => Kept(Data.GenerationsUnder(root, _cancellationToken));

    public Task<IReadOnlyList<ChunkRow>> ChunksOf(EntityId generation) => Kept(Data.ChunksOf(generation, _cancellationToken));

    public Task<IReadOnlyList<EmbeddingRow>> EmbeddingsOf(EntityId generation) => Kept(Data.EmbeddingsOf(generation, _cancellationToken));

    public Task<GenerationStoreRow?> GenerationStore(EntityId generation) => Data.GenerationStore(generation, _cancellationToken);

    public Task<IReadOnlyList<EmbeddingSpaceStateRow>> SpaceRoles() => Data.SpaceRoles(_cancellationToken);

    public Task<IReadOnlyList<PageRevisionRow>> RevisionsOf(EntityId page) => Kept(Data.RevisionsOf(page, _cancellationToken));

    public Task<IReadOnlyList<DocumentVersionRow>> VersionsOf(EntityId document) => Kept(Data.VersionsOf(document, _cancellationToken));

    public Task<IReadOnlyList<AttachmentRow>> AttachmentsOf(EntityId page) => Kept(Data.AttachmentsOf(page, _cancellationToken));

    public Task<IReadOnlyList<LabelAssignmentRow>> LabelAssignmentsOf(EntityRef target) => Kept(Data.LabelAssignmentsOf(target, _cancellationToken));

    public Task<IReadOnlyList<ProjectMembershipRow>> MembershipsOf(EntityId project) => Kept(Data.MembershipsOf(project, _cancellationToken));

    public Task<IReadOnlyList<ProjectModelPolicyEntryRow>> PolicyEntriesOf(EntityId project) => Kept(Data.PolicyEntriesOf(project, _cancellationToken));

    /// <summary>
    /// The messages naming the entity as a prompt source or a citation. Messages are read whole and
    /// filtered here: a source is a member of a JSON column, which the storage does not index (a
    /// concern of P0-19 at scale).
    /// </summary>
    public async Task<IReadOnlyList<MessageRow>> MessagesNaming(EntityRef entity)
    {
        var all = await Data.All<MessageRow>(_cancellationToken);
        return await Kept(Task.FromResult<IReadOnlyList<MessageRow>>(
            [.. all.Where(m => Redaction.DrawsOn(m.PromptSources, entity) || m.Citations.Any(c => c.Source == entity || c.Root == entity))]));
    }

    public Task<IReadOnlyList<MessageRow>> MessagesOf(EntityId conversation) => Kept(Data.MessagesOf(conversation, _cancellationToken));

    /// <summary>The rows written or removed since this was last called, each with what it held before; and forgets them.</summary>
    public IReadOnlyList<RowWrite> TakeWritten()
    {
        var written = _written.ToList();
        _written.Clear();
        _read.Clear();
        return written;
    }

    /// <summary>
    /// The stream whose batch this transaction receives, if it receives one: its received cursor moves
    /// over what the transaction admits of it (D-5).
    /// </summary>
    public OriginStream? Fetched { get; set; }

    /// <summary>How far this transaction has admitted the fetched stream without a gap above its cursor, if past it.</summary>
    private Sequence? _admitted;

    /// <summary>
    /// Notes a change of the batch admitted (I-3): one that follows what the stream's received cursor
    /// and the changes admitted before it in this transaction hold, without a gap, counts as received
    /// from now on in this transaction, before the cursor itself moves at its end.
    /// </summary>
    public async Task Admitted(ChangeEnvelope change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (Fetched != change.Coordinates.Stream)
        {
            return;
        }

        var through = _admitted ?? (await Data.Cursor(change.Coordinates.Stream, _cancellationToken))?.ReceivedSequence ?? Sequence.Zero;
        if (change.Coordinates.Sequence.Value == through.Value + 1)
        {
            _admitted = change.Coordinates.Sequence;
        }
    }

    /// <summary>
    /// How far this site holds a stream: its own current one to its head, any other to its received
    /// cursor, counting what this transaction has admitted of it (I-3, decision 92). I-5 retires an
    /// incarnation with a fence of this.
    /// </summary>
    public async Task<Sequence> Received(OriginStream stream)
    {
        if (Counter.Stream == stream)
        {
            return Counter.Head;
        }

        var cursor = (await Data.Cursor(stream, _cancellationToken))?.ReceivedSequence ?? Sequence.Zero;
        return stream == Fetched && _admitted is { } admitted && admitted > cursor ? admitted : cursor;
    }

    public Task Received(ReceiptKind kind, string key, AuditClass? auditClass = null)
    {
        if (Now == default)
        {
            throw new InvalidOperationException("A transaction that applies rules sets its clocks first: a receipt needs them (K-2).");
        }

        return Data.Receive(new ReceiptRow { Kind = kind, Key = key, AuditClass = auditClass, StoredAt = Now, StoredRunTime = RunTime }, _cancellationToken);
    }

    public Task ForgetReceipt(ReceiptKind kind, string key) => Data.ForgetReceipt(kind, key, _cancellationToken);

    /// <summary>Rows read as a list, each kept as its first read, so that a write to it is paired with what it held.</summary>
    private async Task<IReadOnlyList<T>> Kept<T>(Task<IReadOnlyList<T>> read)
        where T : ReplicatedRow
    {
        var rows = await read;
        foreach (var row in rows)
        {
            _read.TryAdd(row.Entity, row);
        }

        return rows;
    }
}
