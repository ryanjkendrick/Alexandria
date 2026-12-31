using System.Linq.Expressions;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Microsoft.EntityFrameworkCore;

namespace Alexandria.Infrastructure.Persistence;

/// <summary>
/// The persistence ports over one <see cref="SiteDbContext"/>: reads without tracking, and writes
/// that are kept until the context saves inside its transaction. <see cref="Flush"/> saves what has
/// been written so far, inside the transaction, so that the reads that follow see it.
/// </summary>
internal sealed class SiteDataAccess(SiteDbContext context) : ISiteWriter
{
    /// <summary>Whether a purge was written through this: its record, new or merged, which every purge writes (X-1).</summary>
    public bool AppliedPurge { get; private set; }

    public Task<SiteCounter?> Counter(CancellationToken cancellationToken) =>
        context.Set<SiteCounter>().AsNoTracking().SingleOrDefaultAsync(cancellationToken);

    public Task<SiteStateRow?> State(CancellationToken cancellationToken) =>
        context.Set<SiteStateRow>().AsNoTracking().SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<ChangeRow>> Changes(CancellationToken cancellationToken)
    {
        var rows = await context.Set<ChangeRow>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Coordinates)];
    }

    public Task<ChangeRow?> ChangeAt(Coordinates coordinates, CancellationToken cancellationToken) =>
        context.Set<ChangeRow>().AsNoTracking().SingleOrDefaultAsync(
            c => c.OriginSite == coordinates.Origin && c.OriginIncarnation == coordinates.Incarnation && c.Sequence == coordinates.Sequence,
            cancellationToken);

    public Task<ChangeRow?> ChangeById(ChangeId id, CancellationToken cancellationToken) =>
        context.Set<ChangeRow>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, cancellationToken);

    public async Task<IReadOnlyList<ChangeRow>> ChangesOfStream(
        OriginStream stream, Sequence after, Sequence through, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        return await context.Set<ChangeRow>().AsNoTracking()
            .Where(c => c.OriginSite == stream.Site && c.OriginIncarnation == stream.Incarnation)
            .Where(c => c.Sequence > after && c.Sequence <= through)
            .OrderBy(c => c.Sequence)
            .Take(limit)
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Steps through the index on the stream's coordinates (origin, incarnation, sequence) from one stream to the
    /// next: the first row of the index, then the first row of the same origin with a greater incarnation, or
    /// failing that the first row of a greater origin. Each step is one probe of the index, and the row it finds
    /// is the next stream's lowest; so the cost is a probe for each stream and each origin, where grouping the
    /// whole log read every entry of the index (P0-19, part 3: under the counter in the responder's handshake;
    /// the puller's request, pruning, the report and the incarnation answer read it outside the counter).
    /// Both providers keep identifiers, as the product writes them, in the rules' order (<c>GuidOrder</c>):
    /// PostgreSQL compares a uuid's bytes in RFC 9562 order, and SQLite compares the upper-case canonical text the
    /// product stores, which orders the same. So each step meets a stream after the last in that order, and the
    /// walk checks it: a step that does not advance (an identifier stored in another text form on SQLite compares
    /// after its own value as bound, and would be met again for ever) fails at once rather than walking without
    /// end. What the walk returns, the set of streams, asks no rule's question of the order (P0-19, part 3).
    /// </summary>
    public async Task<IReadOnlyDictionary<OriginStream, Sequence>> LowestChanges(CancellationToken cancellationToken)
    {
        var changes = context.Set<ChangeRow>().AsNoTracking();
        var lowest = new Dictionary<OriginStream, Sequence>();
        OriginStream? last = null;
        var row = await changes
            .OrderBy(c => c.OriginSite).ThenBy(c => c.OriginIncarnation).ThenBy(c => c.Sequence)
            .Select(c => new { c.OriginSite, c.OriginIncarnation, c.Sequence })
            .FirstOrDefaultAsync(cancellationToken);
        while (row is not null)
        {
            var stream = new OriginStream(row.OriginSite, row.OriginIncarnation);
            if (last is { } previous && stream.CompareTo(previous) <= 0)
            {
                throw new InvalidOperationException(
                    $"The walk of the change log's index for each stream's lowest sequence stepped from stream {previous} to stream {stream}, "
                    + "which is not after it in the order of identifiers (GuidOrder): the database orders a stored identifier otherwise "
                    + "than the product writes it.");
            }

            lowest[stream] = row.Sequence;
            last = stream;
            var (site, incarnation) = (row.OriginSite, row.OriginIncarnation);
            row = await changes
                .Where(c => c.OriginSite == site && c.OriginIncarnation > incarnation)
                .OrderBy(c => c.OriginIncarnation).ThenBy(c => c.Sequence)
                .Select(c => new { c.OriginSite, c.OriginIncarnation, c.Sequence })
                .FirstOrDefaultAsync(cancellationToken)
                ?? await changes
                    .Where(c => c.OriginSite > site)
                    .OrderBy(c => c.OriginSite).ThenBy(c => c.OriginIncarnation).ThenBy(c => c.Sequence)
                    .Select(c => new { c.OriginSite, c.OriginIncarnation, c.Sequence })
                    .FirstOrDefaultAsync(cancellationToken);
        }

        return lowest;
    }

    public async Task<IReadOnlyList<ReplicationPeerRow>> Peers(CancellationToken cancellationToken)
    {
        var rows = await context.Set<ReplicationPeerRow>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Site)];
    }

    public async Task<IReadOnlyList<ReplicationCursorRow>> Cursors(CancellationToken cancellationToken)
    {
        var rows = await context.Set<ReplicationCursorRow>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Stream)];
    }

    public Task<ReplicationCursorRow?> Cursor(OriginStream stream, CancellationToken cancellationToken) =>
        context.Set<ReplicationCursorRow>().AsNoTracking().SingleOrDefaultAsync(
            c => c.OriginSite == stream.Site && c.OriginIncarnation == stream.Incarnation, cancellationToken);

    public async Task<IReadOnlyList<ChangeLogStartRow>> LogStarts(CancellationToken cancellationToken)
    {
        var rows = await context.Set<ChangeLogStartRow>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Stream)];
    }

    public Task<ChangeLogStartRow?> LogStart(OriginStream stream, CancellationToken cancellationToken) =>
        context.Set<ChangeLogStartRow>().AsNoTracking().SingleOrDefaultAsync(
            s => s.OriginSite == stream.Site && s.OriginIncarnation == stream.Incarnation, cancellationToken);

    public async Task<IReadOnlyList<SiteRow>> Sites(CancellationToken cancellationToken)
    {
        var rows = await context.Set<SiteRow>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Id)];
    }

    public async Task<IReadOnlyList<ReplicatedRow>> ReplicatedRows(CancellationToken cancellationToken)
    {
        var rows = new List<ReplicatedRow>();
        foreach (var type in SiteDbContext.ReplicatedRowTypes)
        {
            rows.AddRange(await AllOf(type, cancellationToken));
        }

        return rows;
    }

    public Task<T?> Find<T>(EntityId key, CancellationToken cancellationToken)
        where T : ReplicatedRow =>
        context.Set<T>().AsNoTracking().SingleOrDefaultAsync(KeyIs<T>(key), cancellationToken);

    public async Task<IReadOnlyList<T>> All<T>(CancellationToken cancellationToken)
        where T : ReplicatedRow
    {
        var rows = await context.Set<T>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Entity)];
    }

    public async Task<IReadOnlyList<BufferedChangeRow>> Buffer(CancellationToken cancellationToken)
    {
        var rows = await context.Set<BufferedChangeRow>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Coordinates)];
    }

    public async Task<IReadOnlyList<BufferedChangeRow>> BufferedOf(OriginStream stream, BufferReason reason, CancellationToken cancellationToken)
    {
        var rows = await context.Set<BufferedChangeRow>().AsNoTracking()
            .Where(b => b.OriginSite == stream.Site && b.OriginIncarnation == stream.Incarnation && b.Reason == reason)
            .ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Coordinates)];
    }

    public async Task<IReadOnlyList<BufferedChangeRow>> BufferedOf(SiteId origin, BufferReason reason, CancellationToken cancellationToken)
    {
        var rows = await context.Set<BufferedChangeRow>().AsNoTracking()
            .Where(b => b.OriginSite == origin && b.Reason == reason)
            .ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Coordinates)];
    }

    public async Task<IReadOnlyList<BufferedChangeRow>> BufferedEntries(IReadOnlyCollection<ChangeId> changes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var rows = new List<BufferedChangeRow>();
        foreach (var keys in changes.Distinct().Chunk(KeysPerStatement))
        {
            var ids = keys.ToList();
            rows.AddRange(await context.Set<BufferedChangeRow>().AsNoTracking().Where(b => ids.Contains(b.ChangeId)).ToListAsync(cancellationToken));
        }

        return [.. rows.OrderBy(r => r.Coordinates)];
    }

    public async Task<IReadOnlyList<ChangeId>> WaitingFor(EntityRef dependency, CancellationToken cancellationToken) =>
        await context.Set<BufferedDependencyRow>().AsNoTracking()
            .Where(d => d.Dependency == dependency)
            .Select(d => d.ChangeId)
            .ToListAsync(cancellationToken);

    // Read in every transaction that touched the stream's buffer, so the database walks the stream's index from its
    // start to the first row of such a reason, and no other row is read.
    public Task<Sequence?> LowestBuffered(OriginStream stream, IReadOnlyCollection<BufferReason> reasons, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reasons);
        return context.Set<BufferedChangeRow>().AsNoTracking()
            .Where(b => b.OriginSite == stream.Site && b.OriginIncarnation == stream.Incarnation && reasons.Contains(b.Reason))
            .OrderBy(b => b.Sequence)
            .Select(b => (Sequence?)b.Sequence)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AuditEventRow>> AuditEvents(string action, SiteId site, CancellationToken cancellationToken)
    {
        var rows = await context.Set<AuditEventRow>().AsNoTracking()
            .Where(a => a.Action == action && a.SiteId == site)
            .ToListAsync(cancellationToken);
        return [.. rows.OrderBy(a => a.Id)];
    }

    public async Task<IReadOnlyList<AuditEventRow>> AuditEvents(string action, CancellationToken cancellationToken)
    {
        var rows = await context.Set<AuditEventRow>().AsNoTracking().Where(a => a.Action == action).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(a => a.Id)];
    }

    public async Task<IReadOnlyList<ConversationRow>> ConversationsOwnedBy(EntityId principal, CancellationToken cancellationToken)
    {
        var rows = await context.Set<ConversationRow>().AsNoTracking().Where(c => c.OwnerId == principal).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Id)];
    }

    public async Task<IReadOnlyList<MessageRow>> MessagesOf(EntityId conversation, CancellationToken cancellationToken)
    {
        var rows = await context.Set<MessageRow>().AsNoTracking().Where(m => m.ConversationId == conversation).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Id)];
    }

    public async Task<IReadOnlyList<PageRow>> PagesIn(EntityId project, CancellationToken cancellationToken)
    {
        var rows = await context.Set<PageRow>().AsNoTracking().Where(p => p.ProjectId == project).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Id)];
    }

    public async Task<IReadOnlyList<DocumentRow>> DocumentsIn(EntityId project, CancellationToken cancellationToken)
    {
        var rows = await context.Set<DocumentRow>().AsNoTracking().Where(d => d.ProjectId == project).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Id)];
    }

    public async Task<IReadOnlyList<PageRevisionRow>> RevisionsOf(EntityId page, CancellationToken cancellationToken)
    {
        var rows = await context.Set<PageRevisionRow>().AsNoTracking().Where(r => r.PageId == page).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Id)];
    }

    public Task<bool> IsSignInNameHeld(string name, EntityId except, CancellationToken cancellationToken) =>
        context.Set<LocalCredentialRow>().AsNoTracking().AnyAsync(c => c.SignInName == name && c.PrincipalId != except, cancellationToken);

    public async Task<IReadOnlyList<DocumentVersionRow>> VersionsOf(EntityId document, CancellationToken cancellationToken)
    {
        var rows = await context.Set<DocumentVersionRow>().AsNoTracking().Where(v => v.DocumentId == document).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Id)];
    }

    public async Task<IReadOnlyList<AttachmentRow>> AttachmentsOf(EntityId page, CancellationToken cancellationToken)
    {
        var rows = await context.Set<AttachmentRow>().AsNoTracking().Where(a => a.PageId == page).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Id)];
    }

    public async Task<IReadOnlyList<LabelAssignmentRow>> LabelAssignmentsOf(EntityRef target, CancellationToken cancellationToken)
    {
        var rows = await context.Set<LabelAssignmentRow>().AsNoTracking().Where(a => a.Target == target).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Id)];
    }

    public async Task<IReadOnlyList<ProjectMembershipRow>> MembershipsOf(EntityId project, CancellationToken cancellationToken)
    {
        var rows = await context.Set<ProjectMembershipRow>().AsNoTracking().Where(m => m.ProjectId == project).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Id)];
    }

    public async Task<IReadOnlyList<ProjectModelPolicyEntryRow>> PolicyEntriesOf(EntityId project, CancellationToken cancellationToken)
    {
        var rows = await context.Set<ProjectModelPolicyEntryRow>().AsNoTracking().Where(p => p.ProjectId == project).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Id)];
    }

    /// <summary>
    /// The scope is stored as a JSON array of entity references in the form of <see cref="CoreJson"/>,
    /// so the reference with its quotes is matched whole: one entity's text is never part of another's.
    /// </summary>
    public async Task<IReadOnlyList<ChangeRow>> ChangesInScope(EntityRef entity, CancellationToken cancellationToken)
    {
        var quoted = CoreJson.Serialize(entity);
        var rows = await context.Set<ChangeRow>().AsNoTracking().Where(c => c.PurgeScope.Contains(quoted)).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Coordinates)];
    }

    public async Task<IReadOnlyList<ChangeRow>> MessageChangesNaming(EntityRef entity, CancellationToken cancellationToken)
    {
        var quoted = CoreJson.Serialize(entity);
        var message = EntityKind.Message;
        var rows = await context.Set<ChangeRow>().AsNoTracking()
            .Where(c => c.EntityType == message && c.Payload != null && c.Payload.Contains(quoted))
            .ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Coordinates)];
    }

    public Task<BufferedChangeRow?> BufferedEntry(ChangeId change, CancellationToken cancellationToken) =>
        context.Set<BufferedChangeRow>().AsNoTracking().SingleOrDefaultAsync(b => b.ChangeId == change, cancellationToken);

    public async Task<IReadOnlyList<RowRemovalRow>> RemovalsOf(EntityRef row, CancellationToken cancellationToken) =>
        await context.Set<RowRemovalRow>().AsNoTracking().Where(r => r.Row == row).OrderBy(r => r.Number).ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<EntityId, PageProjected>> PagesProjected(IReadOnlyCollection<EntityId>? pages, CancellationToken cancellationToken)
    {
        var found = new Dictionary<EntityId, PageProjected>();
        foreach (var batch in Named(pages))
        {
            var query = context.Set<PageRow>().AsNoTracking();
            if (batch is { } id)
            {
                query = query.Where(p => p.Id == id);
            }

            var rows = await query
                .Select(p => new
                {
                    p.Id,
                    Parent = EF.Property<EntityId?>(p, ProjectedColumns.ParentPageId),
                    Displaced = EF.Property<bool>(p, ProjectedColumns.IsDisplaced),
                    Deleted = EF.Property<bool>(p, ProjectedColumns.IsDeleted),
                    Conflicted = EF.Property<bool>(p, ProjectedColumns.IsDeleteConflicted),
                })
                .ToListAsync(cancellationToken);
            foreach (var row in rows)
            {
                found[row.Id] = new PageProjected(row.Parent, row.Displaced, row.Deleted, row.Conflicted);
            }
        }

        return found;
    }

    public async Task<IReadOnlyDictionary<EntityId, DocumentProjected>> DocumentsProjected(IReadOnlyCollection<EntityId>? documents, CancellationToken cancellationToken)
    {
        var found = new Dictionary<EntityId, DocumentProjected>();
        foreach (var batch in Named(documents))
        {
            var query = context.Set<DocumentRow>().AsNoTracking();
            if (batch is { } id)
            {
                query = query.Where(d => d.Id == id);
            }

            var rows = await query
                .Select(d => new
                {
                    d.Id,
                    Deleted = EF.Property<bool>(d, ProjectedColumns.IsDeleted),
                    Conflicted = EF.Property<bool>(d, ProjectedColumns.IsDeleteConflicted),
                })
                .ToListAsync(cancellationToken);
            foreach (var row in rows)
            {
                found[row.Id] = new DocumentProjected(row.Deleted, row.Conflicted);
            }
        }

        return found;
    }

    public async Task<IReadOnlyDictionary<EntityId, ProjectProjected>> ProjectsProjected(IReadOnlyCollection<EntityId>? projects, CancellationToken cancellationToken)
    {
        var found = new Dictionary<EntityId, ProjectProjected>();
        foreach (var batch in Named(projects))
        {
            var query = context.Set<ProjectRow>().AsNoTracking();
            if (batch is { } id)
            {
                query = query.Where(p => p.Id == id);
            }

            var rows = await query
                .Select(p => new
                {
                    p.Id,
                    Key = EF.Property<string?>(p, ProjectedColumns.Key),
                    Deleted = EF.Property<bool>(p, ProjectedColumns.IsDeleted),
                    Unseen = EF.Property<bool>(p, ProjectedColumns.HasUnseenContent),
                })
                .ToListAsync(cancellationToken);
            foreach (var row in rows)
            {
                found[row.Id] = new ProjectProjected(row.Key, row.Deleted, row.Unseen);
            }
        }

        return found;
    }

    public async Task<IReadOnlyList<DerivationGenerationRow>> GenerationsOf(EntityRef source, CancellationToken cancellationToken)
    {
        var rows = await context.Set<DerivationGenerationRow>().AsNoTracking().Where(g => g.Source == source).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Id)];
    }

    public async Task<IReadOnlyList<DerivationGenerationRow>> GenerationsUnder(EntityRef root, CancellationToken cancellationToken)
    {
        var rows = await context.Set<DerivationGenerationRow>().AsNoTracking().Where(g => g.SourceRoot == root).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Id)];
    }

    public async Task<IReadOnlyList<ChunkRow>> ChunksOf(EntityId generation, CancellationToken cancellationToken)
    {
        var rows = await context.Set<ChunkRow>().AsNoTracking().Where(c => c.GenerationId == generation).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Ordinal)];
    }

    public async Task<IReadOnlyList<EmbeddingRow>> EmbeddingsOf(EntityId generation, CancellationToken cancellationToken)
    {
        var rows = await context.Set<EmbeddingRow>().AsNoTracking().Where(v => v.GenerationId == generation).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Id)];
    }

    public Task<GenerationStoreRow?> GenerationStore(EntityId generation, CancellationToken cancellationToken) =>
        context.Set<GenerationStoreRow>().AsNoTracking().SingleOrDefaultAsync(g => g.GenerationId == generation, cancellationToken);

    public async Task<IReadOnlyList<GenerationStoreRow>> GenerationStores(CancellationToken cancellationToken)
    {
        var rows = await context.Set<GenerationStoreRow>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.GenerationId)];
    }

    public async Task<IReadOnlyList<EmbeddingSpaceStateRow>> SpaceRoles(CancellationToken cancellationToken)
    {
        var rows = await context.Set<EmbeddingSpaceStateRow>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.SpaceId)];
    }

    public async Task<IReadOnlyList<DueEmbeddingRow>> DueEmbeddings(CancellationToken cancellationToken)
    {
        var rows = await context.Set<DueEmbeddingRow>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Source).ThenBy(r => r.SpaceId)];
    }

    public Task<ReceiptRow?> Receipt(ReceiptKind kind, string key, CancellationToken cancellationToken) =>
        context.Set<ReceiptRow>().AsNoTracking().SingleOrDefaultAsync(r => r.Kind == kind && r.Key == key, cancellationToken);

    public async Task<IReadOnlyList<ChangeRow>> Stubs(CancellationToken cancellationToken)
    {
        var rows = await context.Set<ChangeRow>().AsNoTracking().Where(c => c.IsStub).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Coordinates)];
    }

    public async Task<IReadOnlyList<MessageRow>> RedactedMessages(CancellationToken cancellationToken)
    {
        var rows = await context.Set<MessageRow>().AsNoTracking().Where(m => m.IsRedacted).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Id)];
    }

    /// <summary>
    /// The receipts of audit events stored by <paramref name="notAfter"/>, in one statement on the receipt's
    /// key, whose first column is the kind; then their events, by their identifiers, at most
    /// <see cref="KeysPerStatement"/> in a statement. A receipt's key is the text of its event's identifier
    /// (<see cref="ReceiptKeys.Audit"/>), which no join of the two tables can compare on both providers
    /// without SQL of its own, so the receipt is matched to its event here, by that text exactly.
    /// </summary>
    public async Task<IReadOnlyList<AuditEventReceipt>> AuditEventsStoredBy(AuditClass auditClass, DateTimeOffset notAfter, CancellationToken cancellationToken)
    {
        var kind = ReceiptKind.AuditEvent;
        var receipts = await context.Set<ReceiptRow>().AsNoTracking()
            .Where(r => r.Kind == kind && r.StoredAt <= notAfter)
            .ToListAsync(cancellationToken);
        var byEvent = new Dictionary<EntityId, ReceiptRow>();
        foreach (var receipt in receipts)
        {
            if (Guid.TryParse(receipt.Key, out var id) && ReceiptKeys.Audit(new EntityId(id)) == receipt.Key)
            {
                byEvent[new EntityId(id)] = receipt;
            }
        }

        var found = new List<AuditEventReceipt>();
        foreach (var keys in byEvent.Keys.Chunk(KeysPerStatement))
        {
            var ids = keys.ToList();
            var events = await context.Set<AuditEventRow>().AsNoTracking()
                .Where(a => ids.Contains(a.Id) && a.Class == auditClass && a.CreatedAt <= notAfter)
                .ToListAsync(cancellationToken);
            found.AddRange(events.Select(e => new AuditEventReceipt(e, byEvent[e.Id])));
        }

        return [.. found.OrderBy(f => f.Event.Id)];
    }

    /// <summary>The most identifiers one statement that reads rows by a list of them names.</summary>
    internal const int KeysPerStatement = 500;

    public async Task Receive(ReceiptRow receipt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var tracked = context.ChangeTracker.Entries<ReceiptRow>()
            .Any(e => e.State != EntityState.Deleted && e.Entity.Kind == receipt.Kind && e.Entity.Key == receipt.Key);
        if (!tracked && !await context.Set<ReceiptRow>().AsNoTracking().AnyAsync(r => r.Kind == receipt.Kind && r.Key == receipt.Key, cancellationToken))
        {
            context.Add(receipt);
        }
    }

    public void AddIndexChange(IndexChangeRow change) => context.Add(change);

    public void AddReceipts(IEnumerable<ReceiptRow> receipts)
    {
        ArgumentNullException.ThrowIfNull(receipts);
        foreach (var receipt in receipts)
        {
            context.Add(receipt);
        }
    }

    /// <summary>
    /// On PostgreSQL, <c>statement_timeout</c> and <c>idle_in_transaction_session_timeout</c> set to none
    /// for the rest of the transaction (<c>set_config</c> with <c>is_local</c>, as <c>SET LOCAL</c>), so
    /// that the connection's own values return when it ends and a pooled connection hands on nothing.
    /// <c>lock_timeout</c> is not touched. Under the single committer, which runs several transactions in
    /// one database transaction, <see cref="PutBackLimits"/> sets them back as the part that asked commits.
    /// On SQLite there are no such limits, and nothing is sent. On both, a database that holds a counter
    /// is refused first: an empty site is the one state in which a seed load runs.
    /// </summary>
    public async Task LiftStatementAndIdleLimits(CancellationToken cancellationToken)
    {
        if (await context.Set<SiteCounter>().AsNoTracking().AnyAsync(cancellationToken))
        {
            throw new InvalidOperationException(
                "The statement and idle limits are lifted only for a seed load, into a database that holds no counter; this one holds one.");
        }

        if (context.Database.IsNpgsql())
        {
            await WriterLimits.Lift(context.Database, cancellationToken);
            _limitsLifted = true;
        }
    }

    /// <summary>
    /// Sets the limits that <see cref="LiftStatementAndIdleLimits"/> lifted back to the connection's own,
    /// for the rest of the database transaction (<c>SET LOCAL ... TO DEFAULT</c>, the value the connection
    /// was opened with), when this writer lifted them: the single committer calls it as a part commits, so
    /// that the parts after it in the same database transaction keep the writer's limits. A part rolled
    /// back to its savepoint has its lift undone by the server; the call after a later part then only sets
    /// the defaults again.
    /// </summary>
    internal async Task PutBackLimits(CancellationToken cancellationToken)
    {
        if (!_limitsLifted)
        {
            return;
        }

        await WriterLimits.PutBack(context.Database, cancellationToken);
        _limitsLifted = false;
    }

    private bool _limitsLifted;

    /// <summary>
    /// Forgets the receipts of one kind named, one statement for each <see cref="KeysPerStatement"/> of
    /// them; a receipt this context tracks under one of the keys is no longer tracked.
    /// </summary>
    public async Task ForgetReceipts(ReceiptKind kind, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count == 0)
        {
            return;
        }

        var named = keys.ToHashSet(StringComparer.Ordinal);
        foreach (var entry in context.ChangeTracker.Entries<ReceiptRow>().Where(e => e.Entity.Kind == kind && named.Contains(e.Entity.Key)).ToList())
        {
            entry.State = EntityState.Detached;
        }

        foreach (var chunk in named.Chunk(KeysPerStatement))
        {
            var some = chunk.ToList();
            await context.Set<ReceiptRow>().Where(r => r.Kind == kind && some.Contains(r.Key)).ExecuteDeleteAsync(cancellationToken);
        }
    }

    public async Task ForgetReceipt(ReceiptKind kind, string key, CancellationToken cancellationToken)
    {
        foreach (var entry in context.ChangeTracker.Entries<ReceiptRow>().Where(e => e.Entity.Kind == kind && e.Entity.Key == key).ToList())
        {
            entry.State = EntityState.Detached;
        }

        await context.Set<ReceiptRow>().Where(r => r.Kind == kind && r.Key == key).ExecuteDeleteAsync(cancellationToken);
    }

    public async Task PruneChanges(OriginStream stream, Sequence through, ChangeLogStartRow? start, CancellationToken cancellationToken)
    {
        // Saved with the transaction whose statements below remove the rows, so that neither is there
        // without the other (K-1).
        if (start is not null)
        {
            if (start.Stream != stream || start.Sequence > through)
            {
                throw new ArgumentException($"The log of stream {stream} pruned through {through} does not start at {start.Sequence} of {start.Stream}.", nameof(start));
            }

            if (await LogStart(stream, cancellationToken) is not { } held || held.Sequence <= start.Sequence)
            {
                await Put(start, cancellationToken);
            }
        }

        foreach (var entry in context.ChangeTracker.Entries<ChangeRow>()
            .Where(e => e.Entity.OriginSite == stream.Site && e.Entity.OriginIncarnation == stream.Incarnation && e.Entity.Sequence <= through)
            .ToList())
        {
            entry.State = EntityState.Detached;
        }

        // A log that has gone unpruned for long holds millions of rows below the line, and one statement
        // that deletes them all can run past the writer connections' statement timeout and be ended with
        // the whole transaction. So the prefix is removed in statements of bounded size, each ending at
        // the sequence of the PruneStatementRows-th row that is left; the result is the same rows gone.
        // Each statement also starts after the sequence the one before ended at: on PostgreSQL the rows
        // this transaction has deleted stay in the index until it ends, and a statement with no lower
        // bound would read all of them again, so that the whole would cost the square of its size.
        var below = context.Set<ChangeRow>()
            .Where(c => c.OriginSite == stream.Site && c.OriginIncarnation == stream.Incarnation && c.Sequence <= through);
        var after = Sequence.Zero;
        while (true)
        {
            var left = below.Where(c => c.Sequence > after);
            var edge = await left.OrderBy(c => c.Sequence).Skip(PruneStatementRows - 1).Take(1).Select(c => c.Sequence).ToListAsync(cancellationToken);
            if (edge.Count == 0)
            {
                await left.ExecuteDeleteAsync(cancellationToken);
                return;
            }

            var upTo = edge[0];
            await left.Where(c => c.Sequence <= upTo).ExecuteDeleteAsync(cancellationToken);
            after = upTo;
        }
    }

    /// <summary>The most rows of the change log one statement of <see cref="PruneChanges"/> removes.</summary>
    internal const int PruneStatementRows = 10_000;

    public async Task<IReadOnlyList<RejectedChangeRow>> Rejections(CancellationToken cancellationToken)
    {
        var rows = await context.Set<RejectedChangeRow>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Coordinates).ThenBy(r => r.ChangeId)];
    }

    public async Task<IReadOnlyList<PendingIncarnationsRow>> PendingIncarnations(CancellationToken cancellationToken)
    {
        var rows = await context.Set<PendingIncarnationsRow>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Site).ThenBy(r => r.Number)];
    }

    public Task<RejectedChangeRow?> Rejection(ChangeId change, CancellationToken cancellationToken) =>
        context.Set<RejectedChangeRow>().AsNoTracking().SingleOrDefaultAsync(r => r.ChangeId == change, cancellationToken);

    public async Task<IReadOnlyList<RowRemovalRow>> Removals(CancellationToken cancellationToken) =>
        await context.Set<RowRemovalRow>().AsNoTracking().OrderBy(r => r.Number).ToListAsync(cancellationToken);

    public void AddChange(ChangeRow change) => context.Add(change);

    public void ReplaceChange(ChangeRow change)
    {
        ArgumentNullException.ThrowIfNull(change);
        Detach(change);
        context.Update(change);
    }

    public void Add(ReplicatedRow row)
    {
        AppliedPurge |= row is PurgedEntityRow;
        context.Add((object)row);
    }

    /// <summary>
    /// Replaces a row's registers, sets and history with the record's, and nothing else: the
    /// projected columns, which the record does not hold, keep what the projections stored (P-1).
    /// A row this context already tracks takes the record's values in place, so that what it has
    /// not saved yet is kept: an insert stays an insert, and projected values stored on it stay.
    /// A row removed in the same unsaved work cannot be replaced.
    /// </summary>
    public void Replace(ReplicatedRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        AppliedPurge |= row is PurgedEntityRow;
        if (Tracked(row) is { } tracked)
        {
            if (tracked.State == EntityState.Deleted)
            {
                throw new InvalidOperationException($"{row.Entity} is removed in this transaction's unsaved work and cannot be replaced.");
            }

            foreach (var property in tracked.Properties)
            {
                if (!property.Metadata.IsShadowProperty() && !property.Metadata.IsPrimaryKey())
                {
                    property.CurrentValue = property.Metadata.PropertyInfo!.GetValue(row);
                }
            }

            return;
        }

        var entry = context.Attach((object)row);
        foreach (var property in entry.Properties)
        {
            if (!property.Metadata.IsShadowProperty() && !property.Metadata.IsPrimaryKey())
            {
                property.IsModified = true;
            }
        }
    }

    /// <summary>
    /// Removes a row through the tracked entity, so that the save records the removal with its cause
    /// (K-3) and loses nothing else of the unsaved work: a row this context already tracks is marked
    /// removed in place, as <see cref="Replace"/> writes one in place; a row added in this unsaved
    /// work and never saved is simply not inserted, since no stored row is removed; and a row removed
    /// already keeps the cause first declared for it.
    /// </summary>
    public void Remove(ReplicatedRow row, RemovalCause cause, EntityRef? purgedEntity)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (Tracked(row) is { } tracked)
        {
            switch (tracked.State)
            {
                case EntityState.Deleted:
                    return;
                case EntityState.Added:
                    tracked.State = EntityState.Detached;
                    return;
                default:
                    tracked.State = EntityState.Deleted;
                    context.DeclareRemoval((ReplicatedRow)tracked.Entity, cause, purgedEntity);
                    return;
            }
        }

        context.Remove((object)row);
        context.DeclareRemoval(row, cause, purgedEntity);
    }

    public Task Put(ReplicationPeerRow peer, CancellationToken cancellationToken) =>
        Upsert(peer, p => p.Site == peer.Site, cancellationToken);

    public Task Put(ReplicationCursorRow cursor, CancellationToken cancellationToken) =>
        Upsert(cursor, c => c.OriginSite == cursor.OriginSite && c.OriginIncarnation == cursor.OriginIncarnation, cancellationToken);

    public Task Put(ChangeLogStartRow start, CancellationToken cancellationToken) =>
        Upsert(start, s => s.OriginSite == start.OriginSite && s.OriginIncarnation == start.OriginIncarnation, cancellationToken);

    public Task Put(SiteStateRow state, CancellationToken cancellationToken) =>
        Upsert(state, s => s.Site == state.Site, cancellationToken);

    public async Task Put(BufferedChangeRow buffered, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(buffered);
        await Unbuffer(buffered.ChangeId, cancellationToken);
        context.Add(buffered);
        foreach (var dependency in buffered.MissingDependencies)
        {
            context.Add(new BufferedDependencyRow { ChangeId = buffered.ChangeId, Dependency = dependency });
        }
    }

    public async Task Unbuffer(ChangeId change, CancellationToken cancellationToken)
    {
        foreach (var entry in context.ChangeTracker.Entries<BufferedChangeRow>().Where(e => e.Entity.ChangeId == change).ToList())
        {
            entry.State = EntityState.Detached;
        }

        foreach (var entry in context.ChangeTracker.Entries<BufferedDependencyRow>().Where(e => e.Entity.ChangeId == change).ToList())
        {
            entry.State = EntityState.Detached;
        }

        await context.Set<BufferedDependencyRow>().Where(d => d.ChangeId == change).ExecuteDeleteAsync(cancellationToken);
        await context.Set<BufferedChangeRow>().Where(b => b.ChangeId == change).ExecuteDeleteAsync(cancellationToken);
    }

    public Task Put(RejectedChangeRow rejection, CancellationToken cancellationToken) =>
        Upsert(rejection, r => r.ChangeId == rejection.ChangeId, cancellationToken);

    public Task Put(PendingIncarnationsRow pending, CancellationToken cancellationToken) =>
        Upsert(pending, p => p.Site == pending.Site && p.Number == pending.Number, cancellationToken);

    public async Task RemovePendingIncarnations(SiteId site, CancellationToken cancellationToken)
    {
        foreach (var entry in context.ChangeTracker.Entries<PendingIncarnationsRow>().Where(e => e.Entity.Site == site).ToList())
        {
            entry.State = EntityState.Detached;
        }

        await context.Set<PendingIncarnationsRow>().Where(p => p.Site == site).ExecuteDeleteAsync(cancellationToken);
    }

    public async Task RemoveRejection(ChangeId change, CancellationToken cancellationToken)
    {
        foreach (var entry in context.ChangeTracker.Entries<RejectedChangeRow>().Where(e => e.Entity.ChangeId == change).ToList())
        {
            entry.State = EntityState.Detached;
        }

        await context.Set<RejectedChangeRow>().Where(r => r.ChangeId == change).ExecuteDeleteAsync(cancellationToken);
    }

    public Task Put(GenerationStoreRow store, CancellationToken cancellationToken) =>
        Upsert(store, g => g.GenerationId == store.GenerationId, cancellationToken);

    public async Task ForgetGeneration(EntityId generation, CancellationToken cancellationToken)
    {
        foreach (var entry in context.ChangeTracker.Entries<GenerationStoreRow>().Where(e => e.Entity.GenerationId == generation).ToList())
        {
            entry.State = EntityState.Detached;
        }

        await context.Set<GenerationStoreRow>().Where(g => g.GenerationId == generation).ExecuteDeleteAsync(cancellationToken);
    }

    public Task Put(EmbeddingSpaceStateRow role, CancellationToken cancellationToken) =>
        Upsert(role, s => s.SpaceId == role.SpaceId, cancellationToken);

    public async Task SetDueEmbeddings(IReadOnlyCollection<DueEmbeddingRow> due, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(due);
        foreach (var entry in context.ChangeTracker.Entries<DueEmbeddingRow>().ToList())
        {
            entry.State = EntityState.Detached;
        }

        await context.Set<DueEmbeddingRow>().ExecuteDeleteAsync(cancellationToken);
        foreach (var row in due)
        {
            context.Add(row);
        }
    }

    public async Task RemoveDueEmbedding(EntityRef source, EntityId? space, CancellationToken cancellationToken)
    {
        foreach (var entry in context.ChangeTracker.Entries<DueEmbeddingRow>()
            .Where(e => e.Entity.Source == source && (space == null || e.Entity.SpaceId == space)).ToList())
        {
            entry.State = EntityState.Detached;
        }

        var rows = context.Set<DueEmbeddingRow>().Where(d => d.Source == source);
        if (space is { } named)
        {
            rows = rows.Where(d => d.SpaceId == named);
        }

        await rows.ExecuteDeleteAsync(cancellationToken);
    }

    public Task Store(EntityId page, PageProjected projected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(projected);
        return StoreProjected<PageRow>(
            page,
            [
                (ProjectedColumns.ParentPageId, projected.ParentPageId),
                (ProjectedColumns.IsDisplaced, projected.IsDisplaced),
                (ProjectedColumns.IsDeleted, projected.IsDeleted),
                (ProjectedColumns.IsDeleteConflicted, projected.IsDeleteConflicted),
            ],
            cancellationToken);
    }

    public Task Store(EntityId document, DocumentProjected projected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(projected);
        return StoreProjected<DocumentRow>(
            document,
            [(ProjectedColumns.IsDeleted, projected.IsDeleted), (ProjectedColumns.IsDeleteConflicted, projected.IsDeleteConflicted)],
            cancellationToken);
    }

    public Task Store(EntityId project, ProjectProjected projected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(projected);
        return StoreProjected<ProjectRow>(
            project,
            [
                (ProjectedColumns.Key, projected.Key),
                (ProjectedColumns.IsDeleted, projected.IsDeleted),
                (ProjectedColumns.HasUnseenContent, projected.HasUnseenContent),
            ],
            cancellationToken);
    }

    public async Task ReadToStore(
        IReadOnlyCollection<EntityId> pages, IReadOnlyCollection<EntityId> documents, IReadOnlyCollection<EntityId> projects, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(projects);
        // Read with tracking, KeysPerStatement keys in a statement; a row tracked already stays as it is
        // tracked (a query does not overwrite a tracked row).
        foreach (var chunk in pages.Distinct().Chunk(KeysPerStatement))
        {
            var some = chunk.ToList();
            await context.Set<PageRow>().Where(r => some.Contains(r.Id)).LoadAsync(cancellationToken);
        }

        foreach (var chunk in documents.Distinct().Chunk(KeysPerStatement))
        {
            var some = chunk.ToList();
            await context.Set<DocumentRow>().Where(r => some.Contains(r.Id)).LoadAsync(cancellationToken);
        }

        foreach (var chunk in projects.Distinct().Chunk(KeysPerStatement))
        {
            var some = chunk.ToList();
            await context.Set<ProjectRow>().Where(r => some.Contains(r.Id)).LoadAsync(cancellationToken);
        }
    }

    public async Task Flush(CancellationToken cancellationToken)
    {
        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();
    }

    /// <summary>Saves the counter as the transaction ends: an insert for the first, an update after.</summary>
    public void PutCounter(SiteCounter counter, bool exists)
    {
        Detach(counter);
        if (exists)
        {
            context.Update(counter);
        }
        else
        {
            context.Add(counter);
        }
    }

    /// <summary>The keys to read projected values of, one at a time; or, when none are named, every row at once (null).</summary>
    private static IEnumerable<EntityId?> Named(IReadOnlyCollection<EntityId>? keys) =>
        keys is null ? [null] : keys.Distinct().Select(k => (EntityId?)k);

    /// <summary>
    /// Writes projected columns of one row through its tracked entity, the one already tracked in
    /// this context or the row read now with tracking, so that the save writes those columns and no
    /// other: never a bulk write (K-3), and never a register. The tracked row is found by its key in
    /// the context's map of tracked rows (<c>Find</c>), which reads the database only when it is not
    /// there; a search of every tracked entry, as each store once made, costs the square of the rows
    /// stored in one transaction (P0-19, part 3: a re-projection or a seed load stores thousands).
    /// </summary>
    private async Task StoreProjected<T>(EntityId key, IReadOnlyList<(string Column, object? Value)> values, CancellationToken cancellationToken)
        where T : ReplicatedRow
    {
        var row = await context.Set<T>().FindAsync([key], cancellationToken)
            ?? throw new InvalidOperationException($"There is no {typeof(T).Name} {key} to store projections on.");
        var entry = context.Entry(row);

        foreach (var (column, value) in values)
        {
            var property = entry.Property(column);
            if (!Equals(property.CurrentValue, value))
            {
                property.CurrentValue = value;
            }
        }
    }

    private async Task<IEnumerable<ReplicatedRow>> AllOf(Type type, CancellationToken cancellationToken)
    {
        var method = typeof(SiteDataAccess).GetMethod(nameof(All))!.MakeGenericMethod(type);
        var task = (Task)method.Invoke(this, [cancellationToken])!;
        await task;
        return (IEnumerable<ReplicatedRow>)task.GetType().GetProperty(nameof(Task<int>.Result))!.GetValue(task)!;
    }

    /// <summary>
    /// The predicate that a row's key, an entity identifier or a site's, is the given one. The key is
    /// a captured variable, so that the query is parameterised and compiled once per table.
    /// </summary>
    private Expression<Func<T, bool>> KeyIs<T>(EntityId key)
        where T : class
    {
        var entityType = context.Model.FindEntityType(typeof(T))
            ?? throw new InvalidOperationException($"{typeof(T).Name} is not in the model.");
        var keyProperty = entityType.FindPrimaryKey()!.Properties.Single();
        var name = keyProperty.Name;
        if (keyProperty.ClrType == typeof(SiteId))
        {
            var site = new SiteId(key.Value);
            return row => EF.Property<SiteId>(row, name) == site;
        }

        return row => EF.Property<EntityId>(row, name) == key;
    }

    private async Task Upsert<T>(T row, Expression<Func<T, bool>> sameKey, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(row);
        var tracked = Detach(row);
        var stored = tracked == EntityState.Modified || tracked == EntityState.Unchanged
            || (tracked != EntityState.Added && await context.Set<T>().AsNoTracking().AnyAsync(sameKey, cancellationToken));
        if (stored)
        {
            context.Update(row);
        }
        else
        {
            context.Add(row);
        }
    }

    /// <summary>Stops tracking another instance with the same key, and says in what state it was.</summary>
    private EntityState? Detach(object row)
    {
        if (Tracked(row) is not { } entry)
        {
            return null;
        }

        var state = entry.State;
        entry.State = EntityState.Detached;
        return state;
    }

    /// <summary>
    /// The entry this context tracks for another instance with the same key, if any: found by the key in
    /// the context's map of tracked rows, which reads nothing from the database. A search of every
    /// tracked entry, as this once made, costs the square of the rows removed in one transaction
    /// (P0-19, part 3: activity audit retention removes tens of thousands). Changes are not detected
    /// first: what a caller asks of the entry is its state as added, deleted or neither, which no change
    /// to a property alters.
    /// </summary>
    private Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry? Tracked(object row)
    {
        var entityType = context.Model.FindEntityType(row.GetType())
            ?? throw new InvalidOperationException($"{row.GetType().Name} is not in the model.");
        var key = entityType.FindPrimaryKey()!;
        var values = key.Properties.Select(p => p.PropertyInfo!.GetValue(row)).ToArray();
        var detecting = context.ChangeTracker.AutoDetectChangesEnabled;
        context.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            var find = FindTracked.GetOrAdd(entityType.ClrType, type => FindTrackedOf.MakeGenericMethod(type));
            return (Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry?)find.Invoke(this, [values]);
        }
        finally
        {
            context.ChangeTracker.AutoDetectChangesEnabled = detecting;
        }
    }

    private static readonly System.Reflection.MethodInfo FindTrackedOf =
        typeof(SiteDataAccess).GetMethod(nameof(TrackedByKey), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, System.Reflection.MethodInfo> FindTracked = new();

    private Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry? TrackedByKey<T>(object?[] values)
        where T : class =>
        context.Set<T>().Local.FindEntryUntyped(values);
}
