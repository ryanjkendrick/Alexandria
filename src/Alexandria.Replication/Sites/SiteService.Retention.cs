using Alexandria.Core;
using Alexandria.Core.Retention;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Changes;

namespace Alexandria.Replication.Sites;

/// <summary>What one pass of the pruning of the change log removed (K-1), in the order pruned.</summary>
public sealed record PruningResult(IReadOnlyList<ChangeKey> Pruned);

/// <summary>
/// What one pass of retention did: the purges it issued, in order (X-3, X-4), with the changes they
/// logged, and how many activity audit events it removed (K-3). A pass the site stopped part way,
/// having turned read-only between two of its transactions, keeps what it committed and says why.
/// </summary>
public sealed record RetentionResult(IReadOnlyList<EntityRef> Purged, IReadOnlyList<ChangeEnvelope> Changes, int ActivityEventsRemoved)
{
    public WriteRefusal? StoppedBy { get; init; }
}

// Retention (K-1 to K-4, X-3): the pruning of the change log, the retention job that issues the
// purges X-3 allows and removes the activity audit events K-3 allows, and the deregistration of a
// peer, which releases its holds. Every decision is read under the exclusion that allocates
// sequences, in the transaction that acts on it.
public sealed partial class SiteService
{
    /// <summary>
    /// One pass of the pruning of the change log (K-1): of each stream this site holds rows of, the
    /// longest prefix of rows each of which every registered peer has acknowledged, past the minimum
    /// age on both clocks of K-2, and read by nothing any more (see <see cref="Pruning"/>); for a
    /// retired incarnation of a peer, nothing until the peer's cursor for it has reached the fence. A
    /// stream's prefix is pruned by transactions of at most
    /// <see cref="SiteEnvironment.PruneTransactionRows"/> rows each, one after another; each judges
    /// the stream from its first row, from the facts as they stand in it, so that a prefix removed
    /// part way is still a prefix, and each writes with the rows it removes where the stream's log starts
    /// from then on (decision 122). A site in maintenance, or one that has adopted no incarnation,
    /// prunes nothing. Registers, sets and projections are rows, and pruning leaves them as they are.
    /// </summary>
    public async Task<PruningResult> PruneChangeLog(CancellationToken cancellationToken = default)
    {
        var streams = await _store.Read(r => r.LowestChanges(cancellationToken), cancellationToken);
        var pruned = new List<ChangeKey>();
        foreach (var stream in streams.Keys.Order())
        {
            bool more;
            do
            {
                var part = await _transactions.Run(new PruneStream(this, stream), cancellationToken);
                pruned.AddRange(part.Pruned);
                more = part.More;
            }
            while (more);
        }

        // K-2 (decision 58): a job that runs to its end commits and stores the counter, a pass with
        // no stream to look at included.
        if (streams.Count == 0)
        {
            await _transactions.Run(new CounterUpdate(c => c?.Incarnation is null ? null : c), cancellationToken);
        }

        return new PruningResult(pruned);
    }

    /// <summary>
    /// Whether the site's state stops it removing anything by retention: in maintenance (K-1); gone
    /// back, for good (I-10); or with a peer its restore has yet to register, until it does (K-4).
    /// </summary>
    internal static bool RemovesNothing(SiteStateRow? state) =>
        state is { Mode: ServiceMode.Maintenance } or { GoneBack: true } or { PeerToRegister: not null };

    /// <summary>
    /// One pass of retention. First the purges X-3 allows, each a transaction of its own that decides
    /// under the exclusion what to purge and issues it through the purge write, with the reason
    /// retention, by the principal background jobs act as, and an administrative audit event (X-4):
    /// a deleted page or document, or of a deleted project its pages and documents one by one and
    /// then the project. The pass ends when nothing more may be purged, or when the site refuses a
    /// write, keeping what it committed, which is final (X-7). Then the activity audit events past the
    /// configured period on both clocks that every peer has acknowledged (K-3), by transactions of at
    /// most <see cref="SiteEnvironment.ActivityAuditTransactionEvents"/> events each, one after another,
    /// each judging from the facts as they stand in it.
    /// </summary>
    public async Task<RetentionResult> RunRetention(CancellationToken cancellationToken = default)
    {
        var purged = new List<EntityRef>();
        var changes = new List<ChangeEnvelope>();
        WriteRefusal? stopped = null;
        while (true)
        {
            var step = await Run(new RetentionPurgeWrite(_environment, CurrentRunTime, _build), cancellationToken);
            if (step.Refusal is { } refusal)
            {
                stopped = refusal;
                break;
            }

            if (step.Result is not { } entity)
            {
                break;
            }

            purged.Add(entity);
            changes.AddRange(step.Changes);
        }

        var removed = 0;
        bool more;
        do
        {
            var part = await _transactions.Run(new ActivityAuditRetention(this), cancellationToken);
            removed += part.Removed;
            more = part.More;
        }
        while (more);

        return new RetentionResult(purged, changes, removed) { StoppedBy = stopped };
    }

    /// <summary>
    /// Deregisters a peer (K-4): an explicit, audited operation that releases its holds on the
    /// change log (K-1) and on retention (X-3). Its result is how many of the peer's changes this
    /// site has not received, counted from the heads the peer last reported for its own streams (a
    /// site cannot count what it never heard of); they are lost unless the peer is registered again
    /// while the pruned-history check still passes. From then on this site answers the peer with the
    /// deregistered refusal and pulls nothing more from it. A site that is not a peer is invalid.
    /// </summary>
    public Task<LocalWriteOutcome<long>> DeregisterPeer(EntityRef actor, SiteId peer, CancellationToken cancellationToken = default) =>
        Run(new DeregisterPeerWrite(_environment, CurrentRunTime, actor.Id, peer), cancellationToken);

    /// <summary>What one transaction of pruning removed of a stream, and whether the next row of the stream may be pruned too.</summary>
    private sealed record PrunedPart(IReadOnlyList<ChangeKey> Pruned, bool More)
    {
        public static PrunedPart None { get; } = new([], false);
    }

    /// <summary>
    /// The prunable prefix of one stream, at most <see cref="SiteEnvironment.PruneTransactionRows"/> rows
    /// of it, in a transaction under the exclusion. It says there is more when it stopped at that bound
    /// and the next row may be pruned by the facts it read: the next transaction judges that row again.
    /// </summary>
    private sealed class PruneStream(SiteService site, OriginStream stream) : ISiteTransaction<PrunedPart>
    {
        private const int Batch = 500;

        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<PrunedPart>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            // An instance that has adopted no incarnation runs no job (I-9). One in maintenance prunes
            // nothing, and its pass runs to its end and commits, storing the counter (K-2; decision
            // 58), as every pass that finds nothing to prune does.
            if (counter?.Incarnation is null)
            {
                return TransactionEnd<PrunedPart>.RolledBack(PrunedPart.None);
            }

            if (RemovesNothing(await writer.State(cancellationToken)))
            {
                return TransactionEnd<PrunedPart>.Committed(PrunedPart.None, null);
            }

            var limit = site._environment.PruneTransactionRows;
            if (limit < 1)
            {
                throw new InvalidOperationException($"A transaction of pruning removes at least one row, not {limit}.");
            }

            var environment = site._environment;
            var facts = await RetentionFacts.Read(writer, environment.WallClock.GetUtcNow(), site.CurrentRunTime(), cancellationToken);

            // K-1: a copy of a retired incarnation of a peer is kept, all of it, until the peer's
            // cursor for that stream has reached the fence, because the peer replays its own retired
            // streams from it; a cursor its current incarnation reported.
            if (facts.RetiredStreamOfPeer(stream) is { } retired
                && !(facts.ReportedApplied(retired.Peer, stream) is { } cursor && cursor >= retired.Fence))
            {
                return TransactionEnd<PrunedPart>.Committed(PrunedPart.None, null);
            }

            var buffered = (await writer.Buffer(cancellationToken)).Select(b => b.ChangeId).ToHashSet();
            var purgeRows = await writer.All<PurgedEntityRow>(cancellationToken);
            var purged = purgeRows.Select(p => p.EntityId).ToHashSet();
            var expunged = purgeRows.Where(p => p.Expunged).Select(p => p.EntityId).ToHashSet();

            // From the stream's first row, as every transaction of the pass: what the ones before it
            // removed is gone, and a row stored below what they removed since is judged first.
            var pruned = new List<ChangeKey>();
            var after = Sequence.Zero;
            var last = Sequence.Zero;

            // K-1 (decision 122): the log starts above the last change of the stream that is removed. A
            // row held beyond the stream's head, such as a forged change, is no part of the stream.
            var head = stream == counter.Stream
                ? counter.Head
                : (await writer.Cursor(stream, cancellationToken))?.ReceivedSequence ?? Sequence.Zero;
            ChangeLogStartRow? start = null;
            var more = false;
            var batch = limit >= Batch ? Batch : limit + 1;
            while (true)
            {
                var rows = await writer.ChangesOfStream(stream, after, new Sequence(long.MaxValue), batch, cancellationToken);
                var stop = false;
                foreach (var row in rows)
                {
                    var mayPrune = await Pruning.MayPrune(writer, row, facts, environment.MinimumAge, buffered, purged, expunged, cancellationToken);
                    if (pruned.Count == limit)
                    {
                        more = mayPrune;
                        stop = true;
                        break;
                    }

                    if (!mayPrune)
                    {
                        stop = true;
                        break;
                    }

                    pruned.Add(new ChangeKey(row.Id, row.Coordinates, row.Hlc));
                    last = row.Sequence;
                    if (row.Sequence <= head)
                    {
                        start = new ChangeLogStartRow { OriginSite = stream.Site, OriginIncarnation = stream.Incarnation, Sequence = row.Sequence, ChangeId = row.Id };
                    }
                }

                if (stop || rows.Count < batch)
                {
                    break;
                }

                after = rows[^1].Sequence;
            }

            if (pruned.Count == 0)
            {
                return TransactionEnd<PrunedPart>.Committed(PrunedPart.None, null);
            }

            await writer.PruneChanges(stream, last, start, cancellationToken);
            return TransactionEnd<PrunedPart>.Committed(new PrunedPart(pruned, more), null);
        }
    }

    /// <summary>What one transaction of activity audit retention removed, and whether the next event it read may be removed too.</summary>
    private sealed record RemovedPart(int Removed, bool More)
    {
        public static RemovedPart None { get; } = new(0, false);
    }

    /// <summary>
    /// K-3: the activity audit events past the configured period on both clocks of K-2, measured from
    /// the event's creation time and HLC and this site's receipt of it, that every registered peer has
    /// acknowledged, removed at this site on its own schedule, each removal recorded as the retention
    /// of activity audit events. Administrative events are kept, among them the requests and
    /// dismissals the flags of X-8 are computed from. One transaction removes at most
    /// <see cref="SiteEnvironment.ActivityAuditTransactionEvents"/> of them, and says there is more when
    /// it stopped at that bound and the next event it read may be removed by the facts it read: the
    /// next transaction reads and judges again.
    /// </summary>
    private sealed class ActivityAuditRetention(SiteService site) : ISiteTransaction<RemovedPart>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<RemovedPart>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            if (counter?.Incarnation is null)
            {
                return TransactionEnd<RemovedPart>.RolledBack(RemovedPart.None);
            }

            if (RemovesNothing(await writer.State(cancellationToken)))
            {
                return TransactionEnd<RemovedPart>.Committed(RemovedPart.None, null);
            }

            var limit = site._environment.ActivityAuditTransactionEvents;
            if (limit < 1)
            {
                throw new InvalidOperationException($"A transaction of activity audit retention removes at least one event, not {limit}.");
            }

            var environment = site._environment;
            var facts = await RetentionFacts.Read(writer, environment.WallClock.GetUtcNow(), site.CurrentRunTime(), cancellationToken);
            // The period has passed on the wall clock only for an event created and received by now less
            // the period, since K-2 measures from the latest of its readings: only those, with their
            // receipts, are read (P0-19, part 3; reading every activity event and then the receipt of each
            // held the counter for half a minute at a million changes). The rest of the test, on the
            // running time, the HLC and the acknowledgements, is made here, as it was on every event.
            // A period longer than the calendar before now has passed for nothing.
            var period = environment.ActivityAuditPeriod;
            DateTimeOffset? notAfter = period < TimeSpan.Zero ? DateTimeOffset.MaxValue
                : facts.WallClock - DateTimeOffset.MinValue < period ? null
                : facts.WallClock - period;
            var stored = notAfter is { } by ? await writer.AuditEventsStoredBy(AuditClass.Activity, by, cancellationToken) : [];
            var forgotten = new List<string>();
            var more = false;
            foreach (var (audit, receipt) in stored)
            {
                if (!RemovalAge.HasPassed(
                        environment.ActivityAuditPeriod,
                        new RecordTimes(receipt.StoredAt, receipt.StoredRunTime) { CreatedAt = audit.CreatedAt, Hlc = audit.Hlc },
                        facts.WallClock,
                        facts.RunningTime)
                    || !facts.AcknowledgedByEveryPeer(audit.Origin))
                {
                    continue;
                }

                // At the bound, an event that may be removed is left to the next transaction.
                if (forgotten.Count == limit)
                {
                    more = true;
                    break;
                }

                writer.Remove(audit, RemovalCause.ActivityAuditRetention, null);
                forgotten.Add(ReceiptKeys.Audit(audit.Id));
            }

            // The receipts of the events removed are forgotten together, a statement for each chunk of
            // them rather than one for each event (P0-19, part 3): the same receipts are deleted.
            await writer.ForgetReceipts(ReceiptKind.AuditEvent, forgotten, cancellationToken);

            // K-2 (decision 58): each transaction of the pass commits, storing the counter, whether it
            // removed anything or not.
            return TransactionEnd<RemovedPart>.Committed(new RemovedPart(forgotten.Count, more), null);
        }
    }
}

/// <summary>
/// One purge of retention (X-3), a transaction of its own under the exclusion that decides what it
/// purges: after the site's own refusals and the clock guard, as any write, it reads every condition
/// of X-3 in the same transaction and purges the first entity they allow, or writes nothing. The
/// purge goes through the purge write of P0-13 without the expunged flag (reason retention, by the
/// principal background jobs act as), so that it meets an expunge of the same entity in either order
/// as X-1 merges them, and is followed in the same transaction by its administrative audit event.
/// A step that finds nothing to purge is not a write (T-5; decision 68): it keeps nothing, and a
/// time the site, having no peer, owes the acceptance of is accepted, with its event first, in the
/// first write that follows. A step that purges writes that event first in its purge.
/// </summary>
internal sealed class RetentionPurgeWrite(SiteEnvironment environment, Func<RunningTime> runTime, BuildProfile build)
    : LocalWrite<EntityRef?>(environment, runTime)
{
    private EntityRef? _target;
    private EntityRef? _for;
    private EntityId? _jobs;

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        var facts = await RetentionFacts.Read(reader, Environment.WallClock.GetUtcNow(), RunTime(), cancellationToken);
        if (!facts.PeersAllowPurges(Environment.FreshnessWindow, build) || SiteService.RemovesNothing(await reader.State(cancellationToken)))
        {
            return null;
        }

        (_target, _for) = await RetentionTargets.Next(reader, facts, Environment.MinimumAge, cancellationToken);
        _jobs = _target is null ? null : await JobsPrincipal.Of(reader, cancellationToken);
        return null;
    }

    protected override async Task<EntityRef?> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        if (_target is not { } target)
        {
            return null;
        }

        await writer.RecordPurge(target, new PurgePayload(PurgeReason.Retention, null), _jobs, build, target, null);

        // K-4: each purge retention issues is counted for every peer deregistered here, whose
        // registration again must acknowledge the count.
        foreach (var deregistered in (await writer.Data.Peers(cancellationToken)).Where(p => !p.IsPeer))
        {
            await writer.Data.Put(deregistered with { PurgedSinceDeregistered = deregistered.PurgedSinceDeregistered + 1 }, cancellationToken);
        }

        await writer.Audit(
            AuditClass.Administrative,
            AuditActions.RetentionPurge,
            _jobs,
            target,
            new { Purged = CoreJson.FormatEntity(target), For = _for is { } of ? CoreJson.FormatEntity(of) : null });
        return target;
    }

    protected override bool IsWrite => _target is not null;
}

/// <summary>
/// The entities X-3 allows retention to purge now, in a fixed order: deleted pages, then deleted
/// documents, then deleted projects, each in key order; of a project, its pages and documents one
/// by one while it holds any, then the project itself (X-4). Retention purges whole pages,
/// documents and projects and nothing else: never an attachment on its own, a revision, a version
/// or a conversation (X-3, X-6, X-8), and never content whose project is purged, which is orphaned
/// (X-2).
/// </summary>
internal static class RetentionTargets
{
    /// <summary>The next entity to purge, and the project it is purged for when it is a project's content; none when nothing may be.</summary>
    public static async Task<(EntityRef? Target, EntityRef? For)> Next(ISiteReader reader, RetentionFacts facts, TimeSpan minimumAge, CancellationToken cancellationToken)
    {
        var purged = (await reader.All<PurgedEntityRow>(cancellationToken)).Select(p => p.EntityId).ToHashSet();
        var pages = await reader.PagesProjected(null, cancellationToken);
        foreach (var page in await reader.All<PageRow>(cancellationToken))
        {
            if (pages.TryGetValue(page.Id, out var projected) && projected is { IsDeleted: true, IsDeleteConflicted: false }
                && !purged.Contains(page.ProjectId)
                && await Allows(reader, facts, page.Entity, page.Deletes.Select(d => (d.DeletedHlc, d.Origin, d.CreatedAt)), minimumAge, cancellationToken))
            {
                return (page.Entity, null);
            }
        }

        var documents = await reader.DocumentsProjected(null, cancellationToken);
        foreach (var document in await reader.All<DocumentRow>(cancellationToken))
        {
            if (documents.TryGetValue(document.Id, out var projected) && projected is { IsDeleted: true, IsDeleteConflicted: false }
                && !purged.Contains(document.ProjectId)
                && await Allows(reader, facts, document.Entity, document.Deletes.Select(d => (d.DeletedHlc, d.Origin, d.CreatedAt)), minimumAge, cancellationToken))
            {
                return (document.Entity, null);
            }
        }

        var projects = await reader.ProjectsProjected(null, cancellationToken);
        foreach (var project in await reader.All<ProjectRow>(cancellationToken))
        {
            if (!projects.TryGetValue(project.Id, out var projected) || projected is not { IsDeleted: true, HasUnseenContent: false }
                || !await Allows(reader, facts, project.Entity, project.Deletes.Select(d => (d.DeletedHlc, d.Origin, d.CreatedAt)), minimumAge, cancellationToken))
            {
                continue;
            }

            var content = (await reader.PagesIn(project.Id, cancellationToken)).Select(p => (EntityRef?)p.Entity).FirstOrDefault();
            content ??= (await reader.DocumentsIn(project.Id, cancellationToken)).Select(d => (EntityRef?)d.Entity).FirstOrDefault();
            return content is { } held ? (held, project.Entity) : (project.Entity, null);
        }

        return (null, null);
    }

    /// <summary>
    /// X-3 on an entity's delete records: its latest record, by HLC, has been acknowledged by every
    /// registered peer (K-4), and the minimum age has passed since it on both clocks of K-2, from the
    /// latest of the record's origin creation time, its HLC and this site's receipt of it, and from
    /// the running time of that receipt. Where several share the highest HLC, each of them is asked both,
    /// by its own times (decision 166). A record of which this site keeps no receipt is not judged
    /// old.
    /// </summary>
    private static async Task<bool> Allows(
        ISiteReader reader,
        RetentionFacts facts,
        EntityRef entity,
        IEnumerable<(Hlc DeletedHlc, Coordinates Origin, DateTimeOffset CreatedAt)> deletes,
        TimeSpan minimumAge,
        CancellationToken cancellationToken)
    {
        var records = deletes.ToList();
        if (records.Count == 0)
        {
            return false;
        }

        var highest = records.Max(d => d.DeletedHlc);
        foreach (var latest in records.Where(d => d.DeletedHlc == highest))
        {
            if (!facts.AcknowledgedForAPurge(latest.Origin)
                || await reader.Receipt(ReceiptKind.DeleteRecord, ReceiptKeys.Delete(entity, latest.Origin), cancellationToken) is not { } receipt)
            {
                return false;
            }

            var times = new RecordTimes(receipt.StoredAt, receipt.StoredRunTime) { CreatedAt = latest.CreatedAt, Hlc = latest.DeletedHlc };
            if (!RemovalAge.HasPassed(minimumAge, times, facts.WallClock, facts.RunningTime))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// Deregisters a peer (K-4): its row is kept, marked deregistered, so that it holds nothing and its
/// requests meet the deregistered refusal; with an administrative audit event. The result is the
/// number of the peer's changes this site has not received, from the heads the peer last reported
/// for streams of its own, each above what this site has received of it.
/// </summary>
internal sealed class DeregisterPeerWrite(SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, SiteId peer)
    : LocalWrite<long>(environment, runTime)
{
    private ReplicationPeerRow? _row;
    private long _unreceived;

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        _row = (await reader.Peers(cancellationToken)).FirstOrDefault(p => p.Site == peer);
        if (_row is not { IsPeer: true })
        {
            return WriteRefusal.Invalid;
        }

        var received = (await reader.Cursors(cancellationToken)).ToDictionary(c => c.Stream, c => c.ReceivedSequence);
        _unreceived = _row.LastReportedHeads
            .Where(h => h.Key.Site == peer)
            .Sum(h => Math.Max(0, h.Value.Value - received.GetValueOrDefault(h.Key, Sequence.Zero).Value));
        return null;
    }

    protected override async Task<long> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        await writer.Data.Put(_row! with { DeregisteredAt = writer.Stamp.WallClock, IsEnabled = false, PurgedSinceDeregistered = 0 }, cancellationToken);
        await writer.Audit(
            AuditClass.Administrative,
            AuditActions.PeerChanged,
            actor,
            new EntityRef(EntityKind.Site, new EntityId(peer.Value)),
            new { Peer = peer, Change = "Deregister", Unreceived = _unreceived });
        return _unreceived;
    }
}
