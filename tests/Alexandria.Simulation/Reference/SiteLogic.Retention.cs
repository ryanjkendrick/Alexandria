using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Reference;

// Stage 5, retention: the purge X-3 allows, the pruning of the change log (K-1), ages on both clocks (K-2),
// and the deregistration of a peer (K-4).

/// <summary>The purges one pass of the retention job has issued, each in a transaction of its own (X-4).</summary>
internal sealed class RetentionState
{
    public List<EntityRef> Issued { get; } = [];
}

internal sealed partial class SiteLogic
{
    private IEnumerable<KeyValuePair<SiteId, PeerRecord>> RegisteredPeers() => Store.Peers.Where(p => p.Value.Status != PeerStatus.Deregistered);

    /// <summary>K-2: an age must have passed on both clocks: the wall clock from the latest of the origin's CreatedAt, this site's StoredAt and the HLC's physical component, and the running time since this site stored the record.</summary>
    private bool AgedOnBothClocks(DateTimeOffset createdAt, DateTimeOffset storedAt, Hlc hlc, RunningTime storedRun)
    {
        var latest = new[] { createdAt, storedAt, DateTimeOffset.FromUnixTimeMilliseconds(hlc.PhysicalMilliseconds) }.Max();
        return Now - latest >= Context.Settings.MinimumAge && RunTime - storedRun >= Context.Settings.MinimumAge;
    }

    /// <summary>
    /// K-1: a peer has acknowledged the changes of its own current incarnation; for any other stream only the cursor the peer reports
    /// counts, while it counts (AcknowledgementCounts), and a retired stream is kept until the peer's cursor has reached its fence (I-7).
    /// </summary>
    private bool Acknowledged(KeyValuePair<SiteId, PeerRecord> peer, OriginStream stream, Sequence sequence)
    {
        var acknowledged = AcknowledgementCounts(peer.Key, peer.Value) && peer.Value.Acknowledged.TryGetValue(stream, out var watermark) ? watermark : Sequence.Zero;
        if (Store.Retired.TryGetValue(stream.Incarnation, out var retired))
        {
            return acknowledged >= retired.Fence;
        }

        return (stream.Site == peer.Key && Store.CurrentIncarnations.TryGetValue(peer.Key, out var current) && current.Incarnation == stream.Incarnation)
            || acknowledged >= sequence;
    }

    /// <summary>
    /// X-3: whether retention may purge a deleted page, document or project now: deleted and not delete-conflicted
    /// (a project with no unseen content), every registered peer's applied watermark past the latest delete record,
    /// the minimum age passed on both clocks, every peer current, and every peer on this site's rule version.
    /// </summary>
    private bool RetentionMayPurge(
        EntityRef entity, IEnumerable<ContentDeleteRecord>? contentDeletes, IEnumerable<ProjectDeleteRecord>? projectDeletes, Hlc? restoreHlc, List<ChangeRecord> buffered)
    {
        var inForce = (contentDeletes?.Select(d => (d.DeletedHlc, d.Origin, d.CreatedAt)) ?? projectDeletes!.Select(d => (d.DeletedHlc, d.Origin, d.CreatedAt)))
            .Where(d => restoreHlc is not { } restore || d.DeletedHlc > restore)
            .ToList();
        if (inForce.Count == 0)
        {
            return false;
        }

        var latest = inForce.OrderBy(d => d.DeletedHlc).Last();
        foreach (var peer in RegisteredPeers())
        {
            var passed = Acknowledged(peer, latest.Origin.Stream, latest.Origin.Sequence);
            var view = PeerViewOf(peer.Key, peer.Value, buffered);
            if (!passed || !view.IsCurrent || peer.Value.ReportedRules?.Current != Build.Rules.Current)
            {
                return false;
            }
        }

        if (!Store.Receipts.TryGetValue(latest.Origin, out var receipt))
        {
            return false;
        }

        return AgedOnBothClocks(latest.CreatedAt, receipt.Stored, latest.DeletedHlc, receipt.Run);
    }

    private EntityRef JobsActor(RegisterState rows) =>
        rows.Principals.Values.Where(p => p.DisplayName.Value == "Jobs").OrderBy(p => p.Origin).Select(p => p.Principal).FirstOrDefault();

    /// <summary>
    /// X-3, X-4: one step of the retention job: the next purge, in a transaction of its own with its audit event.
    /// A project is purged only once it holds nothing more: first one purge per page and document it holds.
    /// Content whose project is purged is never purged by retention (X-2). Returns the report when nothing more
    /// qualifies.
    /// </summary>
    public JobReport? RetentionStep(RetentionState state)
    {
        if (Store.Mode == SiteMode.Maintenance || IsFenced)
        {
            return new JobReport(SiteJob.Retention) { PurgesIssued = new ValueList<EntityRef>(state.Issued) };
        }

        var counted = Counted();
        var rows = Recomputation.Registers(counted, Store.BaseRows);
        var projections = Projections.Of(rows);
        var set = Recomputation.PurgeSet(counted.Where(r => r.Envelope.Operation == OperationKind.Purge), Store.BaseRows);
        var buffered = Buffered();

        EntityRef? next = null;
        foreach (var project in rows.Projects.Values.OrderBy(p => p.Origin))
        {
            var state0 = projections.Projects[project.Project.Id];
            if (state0.IsDeleted && !state0.HasUnseenContent && RetentionMayPurge(project.Project, null, project.Deletes, project.RestoreHlc, buffered))
            {
                var held = rows.Pages.Values.Where(p => p.ProjectId.Value == project.Project).OrderBy(p => p.Origin).Select(p => p.Page)
                    .Concat(rows.Documents.Values.Where(d => d.ProjectId.Value == project.Project).OrderBy(d => d.Origin).Select(d => d.Document))
                    .FirstOrDefault();
                next = held.Kind.Name is null ? project.Project : held;
                break;
            }
        }

        if (next is null)
        {
            foreach (var page in rows.Pages.Values.OrderBy(p => p.Origin))
            {
                var content = projections.Content[page.Page.Id];
                if (content.IsDeleted && !content.IsOrphaned && RetentionMayPurge(page.Page, page.Deletes, null, page.RestoreHlc, buffered))
                {
                    next = page.Page;
                    break;
                }
            }
        }

        if (next is null)
        {
            foreach (var document in rows.Documents.Values.OrderBy(d => d.Origin))
            {
                var content = projections.Content[document.Document.Id];
                if (content.IsDeleted && !content.IsOrphaned && RetentionMayPurge(document.Document, document.Deletes, null, document.RestoreHlc, buffered))
                {
                    next = document.Document;
                    break;
                }
            }
        }

        if (next is not { } entity)
        {
            return new JobReport(SiteJob.Retention) { PurgesIssued = new ValueList<EntityRef>(state.Issued) };
        }

        var tx = new Transaction(this, Stamp(), JobsActor(rows));
        PurgeEntity(tx, rows, set, entity, PurgeReason.Retention, null);
        AddAudit(tx, AuditClass.Administrative, AuditActions.RetentionPurge, entity);
        state.Issued.Add(entity);
        return null;
    }

    /// <summary>
    /// K-1, K-2: prunes the change rows every peer has acknowledged once the minimum age has passed on both clocks.
    /// What the pruned changes did is kept in the rows, so no register or projection changes (N-4); a change that
    /// waits in the buffer is never pruned.
    /// </summary>
    public JobReport PruneChangeLog()
    {
        var waiting = Buffered().ToHashSet();
        var peers = RegisteredPeers().ToList();
        var pruned = Store.Records
            .Where(r => !waiting.Contains(r) && !r.Deferred && !r.Awaiting)
            .Where(r => peers.All(p => Acknowledged(p, r.Stream, r.Envelope.Coordinates.Sequence)))
            .Where(r => AgedOnBothClocks(r.Envelope.CreatedAt, r.StoredAt, r.Envelope.Hlc, r.StoredRunTime))
            .ToList();
        if (pruned.Count != 0)
        {
            // K-3: the removals the rows still show are recorded before the changes that caused them are folded away.
            var removals = new List<RowRemoval>();
            Recomputation.Registers(Counted(), Store.BaseRows, removals);
            Store.RemovalLog.AddRange(removals.Where(r => !Store.RemovalLog.Contains(r)));
            Store.BaseRows = Rows();
            foreach (var record in pruned)
            {
                Store.Records.Remove(record);
            }
        }

        return new JobReport(SiteJob.ChangeLogPruning)
        {
            ChangesPruned = new ValueList<ChangeRef>(pruned
                .OrderBy(r => r.Stream).ThenBy(r => r.Envelope.Coordinates.Sequence)
                .Select(r => new ChangeRef(r.Envelope.Id, r.Envelope.Coordinates, r.Envelope.Hlc))),
        };
    }

    /// <summary>K-4: the age of the oldest change each registered peer is holding back.</summary>
    public ValueMap<SiteId, TimeSpan> OldestHeldBack()
    {
        var held = new Dictionary<SiteId, TimeSpan>();
        foreach (var peer in RegisteredPeers())
        {
            var oldest = Store.Records.Where(r => !Acknowledged(peer, r.Stream, r.Envelope.Coordinates.Sequence)).Select(r => r.Envelope.CreatedAt).DefaultIfEmpty(DateTimeOffset.MaxValue).Min();
            if (oldest != DateTimeOffset.MaxValue)
            {
                held[peer.Key] = Now > oldest ? Now - oldest : TimeSpan.Zero;
            }
        }

        return new ValueMap<SiteId, TimeSpan>(held);
    }

    /// <summary>K-4: deregistering a peer releases its holds. It reports how many of the peer's changes this site has not received, from the heads the peer last reported.</summary>
    private WriteOutcome<PeerResult> DeregisterPeer(ConfigurePeer write, SiteId peer)
    {
        if (!Store.Peers.TryGetValue(peer, out var record) || record.Status == PeerStatus.Deregistered)
        {
            return Refused<PeerResult>(RefusalKind.Invalid);
        }

        var unreceived = record.ReportedHeads
            .Where(h => h.Key.Site == peer)
            .Sum(h => Math.Max(0, h.Value.Value - Received(h.Key).Value));
        record.Status = PeerStatus.Deregistered;
        var tx = Begin(write.Actor);
        AddAudit(tx, AuditClass.Administrative, AuditActions.PeerChanged, new EntityRef(EntityKind.Site, new EntityId(peer.Value)));
        return tx.Done(new PeerResult(unreceived));
    }
}
