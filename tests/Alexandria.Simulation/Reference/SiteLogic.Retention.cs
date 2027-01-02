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
    private bool AgedOnBothClocks(DateTimeOffset createdAt, DateTimeOffset storedAt, Hlc hlc, RunningTime storedRun, TimeSpan? period = null)
    {
        var age = period ?? Context.Settings.MinimumAge;
        var latest = new[] { createdAt, storedAt, DateTimeOffset.FromUnixTimeMilliseconds(hlc.PhysicalMilliseconds) }.Max();
        return Now - latest >= age && RunTime - storedRun >= age;
    }

    /// <summary>K-3 (b): the period after which an activity audit event is removed: two years, the default of the security design.</summary>
    private static readonly TimeSpan AuditPeriod = TimeSpan.FromDays(730);

    /// <summary>
    /// K-3 (b), K-2, K-4: removes the activity audit events every registered peer has acknowledged once the period has passed on both clocks.
    /// Administrative events are never removed. The removal is this site's own: nothing replicates it.
    /// </summary>
    private void RemoveActivityAudit()
    {
        var peers = RegisteredPeers().ToList();
        foreach (var audit in Rows().AuditEvents.Values.Where(a => a.Class == AuditClass.Activity).OrderBy(a => a.Hlc).ToList())
        {
            if (!Store.AuditStored.TryGetValue(audit.Origin, out var stored)
                || !AgedOnBothClocks(stored.CreatedAt, stored.Stored, audit.Hlc, stored.Run, AuditPeriod)
                || !peers.All(p => HasAcknowledged(p, audit.Origin.Stream, audit.Origin.Sequence)))
            {
                continue;
            }

            Store.RemovedAudit.Add(audit.AuditEvent.Id);
            Store.AuditStored.Remove(audit.Origin);
            Store.RemovalLog.Add(new RowRemoval("AuditEvent", RemovalKind.ActivityAuditRetention) { Row = audit.AuditEvent });
        }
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
            // K-1, decision 55 (128): the hold until the peer's cursor has reached the fence is for a retired incarnation of the peer, which the peer replays from these rows. A site's own retired
            // stream is replayed by the site from its peer: of it a site prunes what the peer's current incarnation reports applied, once aged.
            var fenceHeld = retired.Site == peer.Key;
            return acknowledged >= sequence && (!fenceHeld || acknowledged >= retired.Fence); // a row beyond what the peer holds is not acknowledged, a forged one included.
        }

        return (stream.Site == peer.Key && Store.CurrentIncarnations.TryGetValue(peer.Key, out var current) && current.Incarnation == stream.Incarnation)
            || acknowledged >= sequence;
    }

    /// <summary>
    /// K-1: whether a peer has acknowledged a row: the peer's own current stream counts, and otherwise the cursor the peer reports while the report counts.
    /// A retired stream's fence is a further reason to keep the row (<see cref="Acknowledged"/>), not part of the acknowledgement.
    /// </summary>
    private bool HasAcknowledged(KeyValuePair<SiteId, PeerRecord> peer, OriginStream stream, Sequence sequence) =>
        (stream.Site == peer.Key && Store.CurrentIncarnations.TryGetValue(peer.Key, out var current) && current.Incarnation == stream.Incarnation)
        || (AcknowledgementCounts(peer.Key, peer.Value) && peer.Value.Acknowledged.TryGetValue(stream, out var watermark) && watermark >= sequence);

    /// <summary>
    /// X-3: whether retention may purge a deleted page, document or project now: deleted and not delete-conflicted
    /// (a project with no unseen content), every registered peer's applied watermark past the latest delete record,
    /// the minimum age passed on both clocks, every peer current, and every peer on this site's rule version.
    /// Decision 166: "Where several delete records of the entity share the highest HLC, which no origin writes (T-3), each of them is its latest": both are asked of each, by its own times.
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

        var highest = inForce.Max(d => d.DeletedHlc);
        var latest = inForce.Where(d => d.DeletedHlc == highest).ToList();
        foreach (var peer in RegisteredPeers())
        {
            // Decision 103: the acknowledgement alone. K-1's hold of a peer's retired stream until its cursor has reached the fence keeps rows; it is no condition of X-3.
            // Decision 166: "No applied watermark passes a delete record whose coordinates are no part of their stream as this site holds it (D-5)", the peer's own current stream included: nothing
            // shows that the peer has seen it. That is asked here alone: "what is pruned from the log stays as K-1 has it".
            var passed = latest.All(d => d.Origin.Sequence <= Received(d.Origin.Stream) && HasAcknowledged(peer, d.Origin.Stream, d.Origin.Sequence));
            var view = PeerViewOf(peer.Key, peer.Value, buffered);
            if (!passed || !view.IsCurrent || peer.Value.ReportedRules?.Current != Build.Rules.Current)
            {
                return false;
            }
        }

        return latest.All(d => Store.Receipts.TryGetValue(d.Origin, out var receipt) && AgedOnBothClocks(d.CreatedAt, receipt.Stored, d.DeletedHlc, receipt.Run));
    }

    private EntityRef JobsActor(RegisterState rows) =>
        rows.Principals.Values.Where(p => p.DisplayName.Value == "Jobs").OrderBy(p => p.Origin).Select(p => p.Principal).FirstOrDefault();

    /// <summary>
    /// X-3, X-4: one step of the retention job: the next purge, in a transaction of its own with its audit event.
    /// Deleted pages come first, then deleted documents, then deleted projects, each kind by identifier (decision 78).
    /// A project is purged only once it holds nothing more: first one purge per page and document it holds.
    /// Content whose project is purged is never purged by retention (X-2). Returns the report when nothing more
    /// qualifies.
    /// </summary>
    public JobReport? RetentionStep(RetentionState state)
    {
        // I-10: a site that has gone back purges nothing. K-4 (decision 91): nor does a restore that has yet to register the peer it was pointed at, which is not a site
        // with no peer until that peer has answered.
        if (Store.Mode == SiteMode.Maintenance || IsFenced || HasGoneBack || Store.PeerToRegister is not null)
        {
            return new JobReport(SiteJob.Retention) { PurgesIssued = new ValueList<EntityRef>(state.Issued) };
        }

        var counted = Counted();
        var rows = Recomputation.Registers(counted, Store.BaseRows, Store.BaseHidden);
        var projections = Projections.Of(rows);
        var set = Recomputation.PurgeSet(counted.Where(r => r.Envelope.Operation == OperationKind.Purge), Store.BaseRows);
        var buffered = Buffered();

        // X-3 (decision 78, M72): a run issues its purges in a fixed order, deleted pages, then deleted documents, then deleted projects, each kind in ascending order of
        // identifier, and a project as X-4 says, its pages and documents before itself. The step is taken again after each purge, so the order is over what is due then.
        EntityRef? next = null;
        foreach (var page in rows.Pages.Values.OrderBy(p => p.Page.Id, IdentifierOrder.Entities))
        {
            var content = projections.Content[page.Page.Id];
            if (content.IsDeleted && !content.IsOrphaned && RetentionMayPurge(page.Page, page.Deletes, null, page.RestoreHlc, buffered))
            {
                next = page.Page;
                break;
            }
        }

        if (next is null)
        {
            foreach (var document in rows.Documents.Values.OrderBy(d => d.Document.Id, IdentifierOrder.Entities))
            {
                var content = projections.Content[document.Document.Id];
                if (content.IsDeleted && !content.IsOrphaned && RetentionMayPurge(document.Document, document.Deletes, null, document.RestoreHlc, buffered))
                {
                    next = document.Document;
                    break;
                }
            }
        }

        if (next is null)
        {
            foreach (var project in rows.Projects.Values.OrderBy(p => p.Project.Id, IdentifierOrder.Entities))
            {
                var state0 = projections.Projects[project.Project.Id];
                if (state0.IsDeleted && !state0.HasUnseenContent && RetentionMayPurge(project.Project, null, project.Deletes, project.RestoreHlc, buffered))
                {
                    var held = rows.Pages.Values.Where(p => p.ProjectId.Value == project.Project).OrderBy(p => p.Page.Id, IdentifierOrder.Entities).Select(p => p.Page)
                        .Concat(rows.Documents.Values.Where(d => d.ProjectId.Value == project.Project).OrderBy(d => d.Document.Id, IdentifierOrder.Entities).Select(d => d.Document))
                        .FirstOrDefault();
                    next = held.Kind.Name is null ? project.Project : held;
                    break;
                }
            }
        }

        if (next is not { } entity)
        {
            RemoveActivityAudit(); // K-3 (b): after its purges, never at a site in maintenance (decision 46).
            return new JobReport(SiteJob.Retention) { PurgesIssued = new ValueList<EntityRef>(state.Issued) };
        }

        if (ReadOnlyRefusal() is not null)
        {
            // T-5, K-4 (finding n27): a purge is a write, and retention makes none while the site's writes are refused (a clock that jumped, the peer's refusal as deregistered).
            return new JobReport(SiteJob.Retention) { PurgesIssued = new ValueList<EntityRef>(state.Issued) };
        }

        var tx = new Transaction(this, Stamp(), JobsActor(rows)) { PaysAcceptance = true }; // T-5, decisions 65 and 66.
        PurgeEntity(tx, rows, set, entity, PurgeReason.Retention, null);
        AddAudit(tx, AuditClass.Administrative, AuditActions.RetentionPurge, entity);
        state.Issued.Add(entity);
        foreach (var deregistered in Store.Peers.Values.Where(p => p.Status == PeerStatus.Deregistered))
        {
            deregistered.PurgedSinceDeregistered++; // K-4: what registering such a peer again must acknowledge.
        }
        return null;
    }

    /// <summary>K-1, K-2: every registered peer has acknowledged the change and the minimum age has passed on both clocks.</summary>
    private bool AcknowledgedAndAged(ChangeRecord r, List<KeyValuePair<SiteId, PeerRecord>> peers) =>
        peers.All(p => Acknowledged(p, r.Stream, r.Envelope.Coordinates.Sequence))
        && AgedOnBothClocks(r.Envelope.CreatedAt, r.StoredAt, r.Envelope.Hlc, r.StoredRunTime);

    /// <summary>K-1: the rows an embedding set waits in under step 9 of D-4 that pruning would take but for the set: acknowledged by every peer and past the minimum age.</summary>
    private List<ChangeRecord> HeldForEmbeddingSets()
    {
        var peers = RegisteredPeers().ToList();
        return [.. Store.Records.Where(r => r.Awaiting && !r.Deferred && !Recomputation.IsUnknown(r, Build) && AcknowledgedAndAged(r, peers)).OrderBy(r => r.Stream).ThenBy(r => r.Envelope.Coordinates.Sequence)];
    }

    /// <summary>
    /// K-1, K-2: prunes the change rows every peer has acknowledged once the minimum age has passed on both clocks, taking each
    /// stream from its start and stopping at the first row it keeps, so that a site holds each stream without a gap from its lowest
    /// row to its head. A row is kept, whatever its age, while its change waits in the buffer, while it is a stub no purge accounts
    /// for, and while it is a message's creation in the redacted form that no expunge accounts for (D-10). What the pruned changes did
    /// is kept in the rows, so no register or projection changes (N-4).
    /// </summary>
    public JobReport PruneChangeLog()
    {
        // K-1: a site in maintenance prunes nothing, as it purges nothing by retention (X-3) and removes no audit event (K-3): the jobs that remove wait until it has opened.
        // I-10: a site that has gone back prunes nothing. K-4 (decision 91): nor does a restore that has yet to register the peer it was pointed at.
        if (Store.Mode == SiteMode.Maintenance || HasGoneBack || Store.PeerToRegister is not null)
        {
            return new JobReport(SiteJob.ChangeLogPruning) { ChangesPruned = ValueList<ChangeRef>.Empty };
        }

        var waiting = Buffered().ToHashSet();
        var peers = RegisteredPeers().ToList();
        var purged = PurgedNow();
        var expunged = ExpungedNow();
        var redacted = RedactedMessages().Where(m => m.Creation is not null && !m.Sources.Concat(m.Roots).Any(expunged.Contains)).Select(m => m.Creation!).ToHashSet();
        var pruned = new List<ChangeRecord>();
        foreach (var stream in Store.Records.Select(r => r.Stream).Distinct().OrderBy(s => s))
        {
            foreach (var record in Store.Records.Where(r => r.Stream == stream).OrderBy(r => r.Envelope.Coordinates.Sequence))
            {
                var kept = waiting.Contains(record) || record.Deferred || record.Awaiting
                    || ((record.Form == StoredForm.Stub || record.Envelope.IsStub) && !record.Envelope.PurgeScope.Entities.Any(purged.Contains))
                    || redacted.Contains(record);
                if (kept || !AcknowledgedAndAged(record, peers))
                {
                    break;
                }

                pruned.Add(record);
            }
        }

        foreach (var record in pruned.Where(r => r.Envelope.EntityType == EntityKind.Principal && r.Envelope.Payload is not null && Payload.Has(r.Body, "Provider")))
        {
            Store.DirectoryPrincipals.Add(record.Envelope.EntityId);
        }

        if (pruned.Count != 0)
        {
            // D-7, decision 55: one alert stands for each rejected change, read from what the site recorded at the rejection: pruning the row does not end it.
            foreach (var record in pruned.Where(r => r.Disposition is { Kind: DispositionKind.Rejected }))
            {
                Store.PrunedRejections.Add(new AdmissionRejection(new ChangeRef(record.Envelope.Id, record.Envelope.Coordinates, record.Envelope.Hlc), record.Envelope.Entity));
            }

            // G-3, decision 55 (125): what the alert of differing publications reads is kept before the rows it reads are folded away.
            foreach (var group in Counted().Where(r => r.Envelope.Operation == OperationKind.PublishGeneration).GroupBy(r => r.Envelope.EntityId))
            {
                if (group.Select(r => Payload.Str(r.Body, "OutputHash")).Distinct().Count() > 1)
                {
                    Store.ContestedGenerations.Add(group.Key);
                }
            }

            // X-8 (round fourteen, F-36): what a flag reads of a message or audit event row is kept before the change it was read from is folded away.
            KeepWhatFlagsRead(pruned);

            // K-3: the removals the rows still show are recorded before the changes that caused them are folded away.
            var removals = new List<RowRemoval>();
            var gone = new List<RemovedRow>();
            Recomputation.Registers(Counted(), Store.BaseRows, Store.BaseHidden, removals, gone);
            Store.RemovalLog.AddRange(removals.Where(r => !Store.RemovalLog.Contains(r)));
            Remember(gone);
            var rows = Rows();
            Store.BaseHidden = HiddenNow(Counted(), rows); // N-4 (round fourteen, M12): what the views do not show is kept as the rows are.
            Store.BaseRows = rows;
            foreach (var record in pruned)
            {
                Store.Records.Remove(record);
            }

            // K-1 (decision 122): "The transaction that prunes writes it with the rows it removes", for each stream, the copies of the peer's among them. What is no part of its
            // stream (a forgery, a row above what the site has received: I-7, decision 126) starts no log.
            foreach (var last in pruned.Where(r => !r.Forged && IsServed(r)).GroupBy(r => r.Stream).Select(s => s.MaxBy(r => r.Envelope.Coordinates.Sequence)!))
            {
                StartLogAt(last.Stream, last.Envelope.Coordinates.Sequence, last.Envelope.Id);
            }
        }

        return new JobReport(SiteJob.ChangeLogPruning)
        {
            ChangesPruned = new ValueList<ChangeRef>(pruned
                .OrderBy(r => r.Stream).ThenBy(r => r.Envelope.Coordinates.Sequence)
                .Select(r => new ChangeRef(r.Envelope.Id, r.Envelope.Coordinates, r.Envelope.Hlc))),
        };
    }

    /// <summary>K-1 (decision 122): the log start of a stream, which "never falls while the database runs on".</summary>
    private void StartLogAt(OriginStream stream, Sequence sequence, ChangeId? change)
    {
        if (!Store.LogStarts.TryGetValue(stream, out var held) || held.Sequence < sequence)
        {
            Store.LogStarts[stream] = new LogStart(sequence, change);
        }
    }

    /// <summary>
    /// K-4 (decisions 122 and 152): "the number of changes of this site's own streams that lie at or below their log starts (K-1) and above what the peer last acknowledged",
    /// over the retired streams too. The acknowledgement is taken as the peer's row gives it, whichever incarnation of this site recorded it, unlike in K-1. It counts for nothing
    /// where the instance of the peer that gave it is no longer the peer's current one as this site knows it, nor where this site holds no row of the peer's site and so knows none
    /// to be current; a stream for which none counts "is counted from its first change". Whether the row is held is looked at now, when the request is judged.
    /// </summary>
    private long PrunedUnacknowledged(SiteId peer, PeerRecord record)
    {
        var counts = record.AcknowledgedBy is { } by && Rows().SiteRows.ContainsKey(peer) && Store.CurrentIncarnations.TryGetValue(peer, out var current) && current.Incarnation == by;
        return Store.LogStarts.Where(s => s.Key.Site == Site)
            .Sum(s => Math.Max(0, s.Value.Sequence.Value - (counts && record.Acknowledged.TryGetValue(s.Key, out var acknowledged) ? acknowledged.Value : 0)));
    }

    /// <summary>
    /// K-4 (decision 153): whether this site has itself deregistered <paramref name="peer"/> and not registered it again. A refusal of that peer's, as deregistered or as not
    /// registered, that is recorded only now "records nothing": the site works without that peer by its own choice, and under a fence it could not register it again.
    /// </summary>
    public bool HasDeregistered(SiteId peer) => Store.Peers.TryGetValue(peer, out var record) && record.Status == PeerStatus.Deregistered;

    /// <summary>K-4: the age of the oldest change each registered peer is holding back.</summary>
    public ValueMap<SiteId, TimeSpan> OldestHeldBack()
    {
        var held = new Dictionary<SiteId, TimeSpan>();
        foreach (var peer in RegisteredPeers())
        {
            // K-2: the age of a row is the wall clock less the latest of its creation time, its HLC's physical time and this site's storing of it.
            var ages = Store.Records.Where(r => !HasAcknowledged(peer, r.Stream, r.Envelope.Coordinates.Sequence))
                .Select(r => Now - new[] { r.Envelope.CreatedAt, r.StoredAt, DateTimeOffset.FromUnixTimeMilliseconds(r.Envelope.Hlc.PhysicalMilliseconds) }.Max()).ToList();
            if (ages.Count != 0)
            {
                held[peer.Key] = ages.Max() > TimeSpan.Zero ? ages.Max() : TimeSpan.Zero;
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
        record.PurgedSinceDeregistered = 0; // K-4: the purges a registration again must acknowledge are counted from here.
        var tx = Begin(write.Actor);
        AddAudit(tx, AuditClass.Administrative, AuditActions.PeerChanged, new EntityRef(EntityKind.Site, new EntityId(peer.Value)));
        return tx.Done(new PeerResult(unreceived));
    }
}
