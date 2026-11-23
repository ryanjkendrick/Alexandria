using Alexandria.Core;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Sites;

// The observations. Each reads; none changes anything.
public sealed partial class SiteService
{
    /// <summary>
    /// Mode, clocks, the guard's judgement now, incarnations, cursors, peers, the buffer and the
    /// restore's progress. The guard is judged as a write would be judged now, without accepting
    /// anything: a refusal it would give is the site's read-only state, and raises its alert (T-5).
    /// </summary>
    public Task<ReplicationObservation> ObserveReplication(CancellationToken cancellationToken = default) =>
        _store.Read(
            async reader =>
            {
                var counter = await reader.Counter(cancellationToken);
                var state = await reader.State(cancellationToken);
                var peers = await reader.Peers(cancellationToken);
                var clock = _environment.Monotonic;
                var now = _environment.Now();
                var readOnly = ReadOnlyNow(counter, state, peers);
                var clocks = new ClockObservation(
                    now.WallClock,
                    clock.CurrentBoot,
                    clock.SinceBootIncludingSuspend,
                    clock.SinceBootAwake,
                    RunTimeOf(counter),
                    _environment.Synchronisation.IsSynchronised,
                    counter?.CorroboratedWallClock,
                    counter?.CorroboratedBootClock);
                return new ReplicationObservation(_environment.Site, IsRunning, state?.Mode ?? ServiceMode.Maintenance, counter?.Incarnation, clocks)
                {
                    ReadOnly = readOnly,
                    LastHlc = counter?.LastHlc,
                    Incarnations = await KnownIncarnations(reader, cancellationToken),
                    Cursors = await reader.Cursors(cancellationToken),
                    Peers = peers,
                    Buffer = await BufferOf(reader, cancellationToken),
                    RestorePhase = state?.RestorePhase,
                    HighWaterMark = state?.HighWaterMark ?? ValueMap<OriginStream, Sequence>.Empty,
                    Alerts = SiteRules.AlertOf(readOnly) is { } alert ? [alert] : [],
                };
            },
            cancellationToken);

    /// <summary>
    /// The alerts and dashboard figures: those of the guard (T-5); one for every change rejected,
    /// whichever rule turned it away (D-7); one for each peer that refused this site as not
    /// registered in the last exchange with it (K-4); one while changes are buffered as unknown
    /// (D-9); and the lag of every stream of which something is applied, zero when its applied
    /// watermark has reached the head the peer last reported and otherwise the wall clock less the
    /// creation time of the change at the watermark, never negative (T-7).
    /// </summary>
    public Task<SiteReportObservation> ObserveReport(CancellationToken cancellationToken = default) =>
        _store.Read(
            async reader =>
            {
                var counter = await reader.Counter(cancellationToken);
                var state = await reader.State(cancellationToken);
                var peers = await reader.Peers(cancellationToken);
                var alerts = new List<SiteAlert>();
                if (SiteRules.AlertOf(ReadOnlyNow(counter, state, peers)) is { } clock)
                {
                    alerts.Add(new SiteAlert(clock));
                }

                alerts.AddRange((await reader.Rejections(cancellationToken)).Select(r => new SiteAlert(SiteAlertKind.ChangeRejected)
                {
                    Origin = r.OriginSite,
                    Subjects = [new EntityRef(r.EntityType, r.EntityId)],
                    Changes = [new ChangeKey(r.ChangeId, r.Coordinates, r.Hlc)],
                }));
                alerts.AddRange(peers.Where(p => p.IsPeer && p.LastError == PeerError.NotRegistered)
                    .Select(p => new SiteAlert(SiteAlertKind.PeerNotRegistered) { Origin = p.Site }));
                var unknown = (await BufferOf(reader, cancellationToken)).Where(b => b.Entry.Reason == BufferReason.UnknownOperation).ToList();
                if (unknown.Count != 0)
                {
                    alerts.Add(new SiteAlert(SiteAlertKind.BufferedUnknown)
                    {
                        Changes = [.. unknown.Select(b => new ChangeKey(b.Entry.ChangeId, b.Entry.Coordinates, b.Hlc))],
                    });
                }

                var heads = peers.SelectMany(p => p.LastReportedHeads).GroupBy(h => h.Key).ToDictionary(g => g.Key, g => g.Max(h => h.Value));
                var wall = _environment.WallClock.GetUtcNow();
                var lag = new Dictionary<OriginStream, TimeSpan>();
                foreach (var cursor in await reader.Cursors(cancellationToken))
                {
                    if (cursor.AppliedWatermark == Sequence.Zero)
                    {
                        continue;
                    }

                    var caughtUp = heads.TryGetValue(cursor.Stream, out var head) && cursor.AppliedWatermark >= head;
                    var behind = cursor.AppliedCreatedAt is { } createdAt ? wall - createdAt : TimeSpan.Zero;
                    lag[cursor.Stream] = caughtUp || behind < TimeSpan.Zero ? TimeSpan.Zero : behind;
                }

                return new SiteReportObservation(alerts) { Lag = new ValueMap<OriginStream, TimeSpan>(lag) };
            },
            cancellationToken);

    /// <summary>Every replicated row this site holds, table by table, each in key order.</summary>
    public Task<IReadOnlyList<ReplicatedRow>> ObserveRows(CancellationToken cancellationToken = default) =>
        _store.Read(r => r.ReplicatedRows(cancellationToken), cancellationToken);

    /// <summary>Every change row this site stores, by origin, incarnation and sequence.</summary>
    public Task<IReadOnlyList<ChangeRow>> ObserveLog(CancellationToken cancellationToken = default) =>
        _store.Read(r => r.Changes(cancellationToken), cancellationToken);

    /// <summary>Every removal of a replicated row recorded at this site, with its cause (K-3).</summary>
    public Task<IReadOnlyList<RowRemovalRow>> ObserveRemovals(CancellationToken cancellationToken = default) =>
        _store.Read(r => r.Removals(cancellationToken), cancellationToken);

    private static async Task<IReadOnlyList<BufferedObservation>> BufferOf(ISiteReader reader, CancellationToken cancellationToken)
    {
        var buffered = new List<BufferedObservation>();
        foreach (var entry in await reader.Buffer(cancellationToken))
        {
            var change = await reader.ChangeById(entry.ChangeId, cancellationToken)
                ?? throw new InvalidOperationException($"The buffered change {entry.ChangeId} has no row in the log.");
            buffered.Add(new BufferedObservation(entry, change.Hlc, new ChangeType(change.EntityType, change.Operation)));
        }

        return buffered;
    }

    /// <summary>Why a write now would be refused for the site as a whole, if it would.</summary>
    private ReadOnlyCause? ReadOnlyNow(SiteCounter? counter, SiteStateRow? state, IReadOnlyList<ReplicationPeerRow> peers)
    {
        if (state?.Mode == ServiceMode.Maintenance)
        {
            return ReadOnlyCause.Maintenance;
        }

        if (counter?.Incarnation is null)
        {
            return null;
        }

        var decision = Stamp.Decide(
            counter, _environment.Now(), _environment.SkewBound, () => _environment.Synchronisation.IsSynchronised, peers.Any(p => p.IsPeer));
        return decision.Refusal is { } refusal ? SiteRules.RefusalOf(refusal).ReadOnly : null;
    }

    /// <summary>
    /// Every incarnation this site knows, from the site rows it holds: each site's current one with
    /// its adoption HLC, and the retired ones with their fences, each with how far this site holds
    /// its stream: its own counter for its own current incarnation, its received cursor otherwise.
    /// </summary>
    private static async Task<IReadOnlyList<IncarnationReport>> KnownIncarnations(ISiteReader reader, CancellationToken cancellationToken)
    {
        var counter = await reader.Counter(cancellationToken);
        var received = (await reader.Cursors(cancellationToken)).ToDictionary(c => c.Stream, c => c.ReceivedSequence);
        Sequence HeadOf(OriginStream stream) =>
            counter?.Stream == stream ? counter.Head : received.GetValueOrDefault(stream, Sequence.Zero);

        var known = new List<IncarnationReport>();
        foreach (var row in await reader.Sites(cancellationToken))
        {
            var current = new OriginStream(row.Id, row.CurrentIncarnation);
            if (!row.RetiredIncarnations.ContainsKey(row.CurrentIncarnation))
            {
                known.Add(new IncarnationReport(row.Id, row.CurrentIncarnation, true, HeadOf(current)) { AdoptionHlc = row.CurrentIncarnationHlc });
            }

            foreach (var (incarnation, fence) in row.RetiredIncarnations)
            {
                known.Add(new IncarnationReport(row.Id, incarnation, false, HeadOf(new OriginStream(row.Id, incarnation))) { Fence = fence });
            }
        }

        return [.. known.OrderBy(i => i.Stream)];
    }
}
