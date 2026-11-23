using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;

namespace Alexandria.Replication.Sites;

// The responder and the observations. Both read; neither changes anything.
public sealed partial class SiteService
{
    /// <summary>
    /// Answers one request from another site, known by its certificate as <paramref name="caller"/>.
    /// The caller is checked before the request is read: a site that was never registered here is
    /// refused as not registered whatever it sent, the read-only incarnation call included, and a
    /// deregistered one gets the distinct refusal (K-4). A request from a peer that cannot be read,
    /// or that this build does not answer, is refused as malformed. The answer is read in one read
    /// transaction. The exchange of package P0-9 adds the other requests.
    /// </summary>
    public async Task<byte[]> Respond(SiteId caller, byte[] request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var answer = await _store.ReadConsistent<ReplicationMessage>(
            async reader =>
            {
                var now = _environment.WallClock.GetUtcNow();
                var peer = (await reader.Peers(cancellationToken)).FirstOrDefault(p => p.Site == caller);
                if (peer is null)
                {
                    return new RefusedAnswer(now, RefusalReason.NotRegistered);
                }

                if (!peer.IsPeer)
                {
                    return new RefusedAnswer(now, RefusalReason.Deregistered);
                }

                return ReplicationMessage.TryFromBytes(request) switch
                {
                    IncarnationsRequest => new IncarnationsAnswer(
                        now,
                        [.. (await KnownIncarnations(reader, cancellationToken)).Select(i =>
                            new ReportedIncarnation(i.Site, i.Incarnation, i.IsCurrent, i.Head, i.AdoptionHlc, i.Fence))]),
                    _ => new RefusedAnswer(now, RefusalReason.Malformed),
                };
            },
            cancellationToken);
        return answer.ToBytes();
    }

    /// <summary>
    /// Mode, clocks, the guard's judgement now, incarnations, cursors, peers and the restore's
    /// progress. The guard is judged as a write would be judged now, without accepting anything:
    /// a refusal it would give is the site's read-only state, and raises its alert (T-5).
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
                    RestorePhase = state?.RestorePhase,
                    HighWaterMark = state?.HighWaterMark ?? ValueMap<OriginStream, Sequence>.Empty,
                    Alerts = SiteRules.AlertOf(readOnly) is { } alert ? [alert] : [],
                };
            },
            cancellationToken);

    /// <summary>Every change row this site stores, by origin, incarnation and sequence.</summary>
    public Task<IReadOnlyList<ChangeRow>> ObserveLog(CancellationToken cancellationToken = default) =>
        _store.Read(r => r.Changes(cancellationToken), cancellationToken);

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
            known.Add(new IncarnationReport(row.Id, row.CurrentIncarnation, true, HeadOf(current)) { AdoptionHlc = row.CurrentIncarnationHlc });
            foreach (var (incarnation, fence) in row.RetiredIncarnations)
            {
                known.Add(new IncarnationReport(row.Id, incarnation, false, HeadOf(new OriginStream(row.Id, incarnation))) { Fence = fence });
            }
        }

        return [.. known.OrderBy(i => i.Stream)];
    }
}
