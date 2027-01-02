using System.Text.Json;
using Alexandria.Core;
using Alexandria.Core.Retention;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Changes;

namespace Alexandria.Replication.Sites;

/// <summary>
/// What retention reads (K-1 to K-4, X-3), read together in one transaction: the registered peers,
/// with what each last acknowledged and reported; the site rows, for which incarnation of each site
/// is current and which are retired with what fence; this site's applied watermarks and whether
/// anything holding a watermark waits in its buffer; its mode; and its clocks. Read under the
/// exclusion that allocates sequences by a job that removes or purges, and outside it by an
/// observation, which decides nothing.
/// </summary>
internal sealed class RetentionFacts
{
    private readonly IReadOnlyDictionary<SiteId, SiteRow> _sites;
    private readonly IReadOnlyDictionary<OriginStream, Sequence> _applied;

    /// <summary>How far this site holds each stream: its own head for the one it writes under, the received cursor for any other.</summary>
    private readonly IReadOnlyDictionary<OriginStream, Sequence> _held;

    private RetentionFacts(
        IReadOnlyList<ReplicationPeerRow> peers,
        IReadOnlyDictionary<SiteId, SiteRow> sites,
        IReadOnlyDictionary<OriginStream, Sequence> applied,
        IReadOnlyDictionary<OriginStream, Sequence> held,
        bool holdingBuffered,
        ServiceMode? mode,
        bool goneBack,
        OriginStream? ownStream,
        DateTimeOffset wallClock,
        RunningTime runningTime)
    {
        Peers = peers;
        _sites = sites;
        _applied = applied;
        _held = held;
        HoldingBuffered = holdingBuffered;
        Mode = mode;
        GoneBack = goneBack;
        OwnStream = ownStream;
        WallClock = wallClock;
        RunningTime = runningTime;
    }

    /// <summary>The peers that hold retention: every site registered here and not deregistered, enabled or not, reachable or not (K-4).</summary>
    public IReadOnlyList<ReplicationPeerRow> Peers { get; }

    /// <summary>Something waits in the buffer for a reason that holds its stream's applied watermark (D-5): every reason but step 9 of D-4.</summary>
    public bool HoldingBuffered { get; }

    public ServiceMode? Mode { get; }

    /// <summary>This instance has gone back (I-10): it takes part in no exchange, and treats no peer as current (X-3, decision 100).</summary>
    public bool GoneBack { get; }

    public OriginStream? OwnStream { get; }

    public DateTimeOffset WallClock { get; }

    public RunningTime RunningTime { get; }

    public static async Task<RetentionFacts> Read(ISiteReader reader, DateTimeOffset wallClock, RunningTime runningTime, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var counter = await reader.Counter(cancellationToken);
        var state = await reader.State(cancellationToken);
        var peers = (await reader.Peers(cancellationToken)).Where(p => p.IsPeer).ToList();
        var sites = (await reader.Sites(cancellationToken)).ToDictionary(s => s.Id);
        var cursors = await reader.Cursors(cancellationToken);
        var applied = cursors.ToDictionary(c => c.Stream, c => c.AppliedWatermark);
        var held = cursors.ToDictionary(c => c.Stream, c => c.ReceivedSequence);
        if (counter?.Stream is { } written)
        {
            held[written] = counter.Head;
        }

        var holding = (await reader.Buffer(cancellationToken)).Any(b => Watermarks.HoldingTheWatermark.Contains(b.Reason));
        return new RetentionFacts(peers, sites, applied, held, holding, state?.Mode, state?.GoneBack == true, counter?.Stream, wallClock, runningTime);
    }

    /// <summary>
    /// Whether <paramref name="peer"/> has acknowledged the change at <paramref name="coordinates"/>:
    /// its applied watermark for that stream, as it reported it in its last pull from this site, has
    /// reached it (K-1, X-3). The origin of a stream holds its own current stream, of which it keeps
    /// no cursor to report: a change of the incarnation this site knows as the peer's current one is
    /// acknowledged by the peer. Once that incarnation is known to be retired, the peer's report of
    /// its cursor for it is what counts, which after a restore of the peer may be lower: an
    /// acknowledgement can fall, and nothing here assumes it only rises. And a report counts only
    /// while the incarnation of the peer that made it is current (<see cref="ReportedApplied"/>).
    /// </summary>
    public bool Acknowledged(ReplicationPeerRow peer, Coordinates coordinates)
    {
        ArgumentNullException.ThrowIfNull(peer);
        var stream = coordinates.Stream;
        if (stream.Site == peer.Site && IsCurrentIncarnation(stream))
        {
            return true;
        }

        return ReportedApplied(peer, stream) is { } acknowledged && acknowledged >= coordinates.Sequence;
    }

    /// <summary>
    /// What <paramref name="peer"/> has acknowledged as applied of <paramref name="stream"/>, as K-1
    /// and X-3 count it: the watermark of its last report, only while the incarnation of the peer
    /// that made the report is the peer's current one as this site knows it, and the incarnation of
    /// this site that took it is this site's current one. Once the peer's is known to be retired, as
    /// after the peer was restored from a backup older than what it reported, or once this site has
    /// adopted another, as after a restore of this site, the peer has acknowledged nothing until it
    /// reports again; null then, and null for a stream the report does not name.
    /// </summary>
    public Sequence? ReportedApplied(ReplicationPeerRow peer, OriginStream stream)
    {
        ArgumentNullException.ThrowIfNull(peer);
        if (peer.WatermarksReportedBy is not { } reporter || !IsCurrentIncarnation(new OriginStream(peer.Site, reporter))
            || OwnStream is not { } own || peer.WatermarksRecordedUnder != own.Incarnation)
        {
            return null;
        }

        return peer.LastReportedWatermarks.TryGetValue(stream, out var applied) ? applied : null;
    }

    /// <summary>Every registered peer has acknowledged the change at <paramref name="coordinates"/>; true at a site with no peer (K-4).</summary>
    public bool AcknowledgedByEveryPeer(Coordinates coordinates) => Peers.All(p => Acknowledged(p, coordinates));

    /// <summary>
    /// X-3 (decision 166), for a purge alone: every registered peer has acknowledged the record at
    /// <paramref name="coordinates"/>, which no peer has where the record is no part of its stream as this site holds
    /// it: above the last sequence this site has written of its own, or above the received cursor of any other, as a
    /// forged change lies (D-5), one of a peer's own current stream included. True at a site with no peer, where the
    /// age alone decides (K-4). What is pruned is asked of <see cref="AcknowledgedByEveryPeer"/> (K-1).
    /// </summary>
    public bool AcknowledgedForAPurge(Coordinates coordinates) =>
        Peers.Count == 0
        || (coordinates.Sequence <= _held.GetValueOrDefault(coordinates.Stream, Sequence.Zero) && AcknowledgedByEveryPeer(coordinates));

    /// <summary>
    /// K-1: the fence of a retired incarnation of a registered peer, for a stream of it, which this
    /// site's copies are kept up to until the peer's cursor for the stream reaches it, because the
    /// peer replays its own retired streams from them. Null for any other stream.
    /// </summary>
    public (ReplicationPeerRow Peer, Sequence Fence)? RetiredStreamOfPeer(OriginStream stream)
    {
        var peer = Peers.FirstOrDefault(p => p.Site == stream.Site);
        return peer is not null && _sites.TryGetValue(stream.Site, out var row) && row.RetiredIncarnations.TryGetValue(stream.Incarnation, out var fence)
            ? (peer, fence)
            : null;
    }

    /// <summary>
    /// X-3: whether a registered peer is current: replication with it is enabled; this site takes
    /// part in exchanges (not opened isolated, not in maintenance); a pull from it completed within
    /// the freshness window, on both clocks of K-2, so that a wall clock set back or time spent
    /// switched off makes no stale pull look fresh, and by the incarnation now current here, so that
    /// a restored site counts no pull its loaded rows record (they record its backup's, and its
    /// running-time counter resumes at the backup's reading), and answered by the peer's incarnation
    /// that is current as this site knows it, so that once this site learns the incarnation that
    /// answered is retired, the peer is not current until its current one has answered a pull (the
    /// heads and rule versions are read only behind this check); this site's applied watermarks cover
    /// the head sequences it reported in that pull; and nothing waits in this site's buffer for a
    /// reason that holds a watermark, an embedding set waiting under step 9 of D-4 apart. In phase 0
    /// every buffered change came through this site's one peer.
    /// </summary>
    public bool IsCurrent(ReplicationPeerRow peer, TimeSpan freshnessWindow)
    {
        ArgumentNullException.ThrowIfNull(peer);
        if (!peer.IsPeer || !peer.IsEnabled || GoneBack || Mode is ServiceMode.OpenIsolated or ServiceMode.Maintenance or null || HoldingBuffered)
        {
            return false;
        }

        if (peer.LastSuccessAt is not { } at || peer.LastSuccessRunTime is not { } atRunTime
            || OwnStream is not { } own || peer.LastSuccessIncarnation != own.Incarnation
            || peer.LastSuccessAnsweredBy is not { } answeredBy || !IsCurrentIncarnation(new OriginStream(peer.Site, answeredBy)))
        {
            return false;
        }

        var wallAge = WallClock - at;
        if (wallAge < TimeSpan.Zero || wallAge > freshnessWindow || RunningTime - atRunTime > freshnessWindow)
        {
            return false;
        }

        return peer.LastReportedHeads.All(h => h.Key == OwnStream || _applied.GetValueOrDefault(h.Key, Sequence.Zero) >= h.Value);
    }

    /// <summary>
    /// The conditions of X-3 that do not depend on the entity: every registered peer is current, and
    /// reported in its last completed pull the rule version this site runs (P-9). At a site with no
    /// peer only the age conditions apply (K-4), so these hold.
    /// </summary>
    public bool PeersAllowPurges(TimeSpan freshnessWindow, BuildProfile build)
    {
        ArgumentNullException.ThrowIfNull(build);
        return Peers.All(p => IsCurrent(p, freshnessWindow) && p.LastReportedRuleVersion == build.Rules.Current.Value);
    }

    private bool IsCurrentIncarnation(OriginStream stream) =>
        _sites.TryGetValue(stream.Site, out var row)
        && row.CurrentIncarnation == stream.Incarnation
        && !row.RetiredIncarnations.ContainsKey(stream.Incarnation);
}

/// <summary>
/// What a change row is to pruning (K-1), and what still reads it once it is old. A row is pruned
/// only when every registered peer has acknowledged it and the minimum age has passed on both clocks
/// of K-2; a copy of a retired incarnation of a peer is kept besides until the peer's cursor for that
/// stream has reached the fence. And a row is kept whatever its age while something still reads it:
/// a change waiting in the buffer, which is judged again from its row (D-5, D-9, D-4, whether or not
/// it holds the watermark); a stub of which no entity of its scope is in the purge set, which the
/// report of D-10 reads; and the creation that a message's row records (N-3), in the redacted form,
/// that no expunge here accounts for, which the same report names. Pruning takes a prefix of each stream and stops at the first
/// row it keeps, so that what a site holds of a stream runs without a gap from its first row to its
/// head, which is where the pruned-history check says it can serve it from (restore step 3).
/// </summary>
internal static class Pruning
{
    public static async Task<bool> MayPrune(
        ISiteReader reader,
        ChangeRow row,
        RetentionFacts facts,
        TimeSpan minimumAge,
        IReadOnlySet<ChangeId> buffered,
        IReadOnlySet<EntityId> purged,
        IReadOnlySet<EntityId> expunged,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(facts);
        if (buffered.Contains(row.Id) || !facts.AcknowledgedByEveryPeer(row.Coordinates))
        {
            return false;
        }

        if (!RemovalAge.HasPassed(minimumAge, TimesOf(row), facts.WallClock, facts.RunningTime))
        {
            return false;
        }

        var envelope = row.ToEnvelope();
        return !LostHistory.UnaccountedStub(envelope, purged) && !await LostHistory.UnaccountedRedaction(reader, envelope, expunged, cancellationToken);
    }

    /// <summary>
    /// K-1's report of a hold that no other report covers: an embedding set waiting under step 9 of
    /// D-4 holds no watermark and raises no alert of D-10, yet its row is kept, and with it the rest
    /// of its stream. Once the row is acknowledged by every registered peer and past the minimum age
    /// on both clocks, so that pruning would otherwise take it, it is reported with the set and its
    /// source, until the set leaves the buffer. Every other reason a row is kept has its own report.
    /// </summary>
    public static async Task ReportHolds(
        ISiteReader reader, IReadOnlyList<BufferedObservation> buffer, RetentionFacts facts, TimeSpan minimumAge, List<SiteAlert> alerts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(alerts);
        foreach (var waiting in buffer.Where(b => b.Entry.Reason == BufferReason.AwaitingGeneration))
        {
            if (await reader.ChangeById(waiting.Entry.ChangeId, cancellationToken) is not { } row
                || !facts.AcknowledgedByEveryPeer(row.Coordinates)
                || !RemovalAge.HasPassed(minimumAge, TimesOf(row), facts.WallClock, facts.RunningTime))
            {
                continue;
            }

            // The set is named by its change; the subjects hold its source.
            var change = row.ToEnvelope();
            alerts.Add(new SiteAlert(SiteAlertKind.PruningHeldByWaitingSet)
            {
                Origin = row.OriginSite,
                Subjects = PayloadReader.CanRead<EmbeddingSetPayload>(change) ? [PayloadReader.Read<EmbeddingSetPayload>(change).Source] : [],
                Changes = [new ChangeKey(row.Id, row.Coordinates, row.Hlc)],
            });
        }
    }

    /// <summary>A change row's readings for K-2: its origin's creation time and HLC, and this site's storing on both clocks.</summary>
    private static RecordTimes TimesOf(ChangeRow row) => new(row.StoredAt, row.StoredRunTime) { CreatedAt = row.CreatedAt, Hlc = row.Hlc };
}

/// <summary>
/// The reports of D-10, all measured in this site's running time against the bound: a change waiting
/// for a missing dependency since longer than the bound is lost history, with the identifiers it
/// misses, unless what it waits for is named by a purge that waits as unknown (D-9), when it is
/// reported with that purge, or deferred for skew (T-4), when it joins that purge's alert; a delete
/// waiting for a head it observed is one such change. A stub of
/// which no entity of its purge scope is in the purge set, and a message held redacted of which no
/// prompt source, nor the page or document one belongs to, has an expunged purge row, are reported
/// once the bound has passed since the stub was stored, and since the message was applied here
/// redacted or, at a seeded site, loaded (K-2): a message that waited in the buffer first, for skew
/// or as unknown, was not held meanwhile. While a purge naming one of those entities waits in the
/// buffer, as unknown or for skew, they are reported with that purge instead. A change waiting as
/// unknown or for skew is reported as that, and an embedding set awaiting its generation not at all:
/// neither is lost history.
/// </summary>
internal static class LostHistory
{
    /// <summary>A stub of which no entity of its scope is in the purge set here (X-2, D-10).</summary>
    public static bool UnaccountedStub(ChangeEnvelope change, IReadOnlySet<EntityId> purged)
    {
        ArgumentNullException.ThrowIfNull(change);
        return change.IsStub && !change.PurgeScope.Entities.Any(e => purged.Contains(e.Id));
    }

    /// <summary>
    /// The creation that a message's row records (N-3), in the redacted form, of which no prompt source, nor
    /// the page or document one belongs to, has a purge row with the expunged flag here (X-7, D-10). A second
    /// creation of the message, at other coordinates, that came redacted is a second write, which redacted
    /// nothing: no report names it, and it holds no pruning (K-1; decision 145). The message's row is read
    /// only for a creation that everything else says is one.
    /// </summary>
    public static async Task<bool> UnaccountedRedaction(
        ISiteReader reader, ChangeEnvelope change, IReadOnlySet<EntityId> expunged, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(change);
        if (change.IsStub || change.EntityType != EntityKind.Message || change.Operation != OperationKind.Create
            || !PayloadReader.CanRead<MessagePayload>(change))
        {
            return false;
        }

        var payload = PayloadReader.Read<MessagePayload>(change);
        return payload.IsRedacted
            && !Redaction.DrawsOnAny(payload.PromptSources, e => expunged.Contains(e.Id))
            && await reader.Find<MessageRow>(change.EntityId, cancellationToken) is { } message
            && message.Origin == change.Coordinates;
    }

    /// <summary>The purges that wait in the buffer, as unknown (D-9) or for skew (T-4), by the entity each names.</summary>
    public static async Task<IReadOnlyList<(EntityId Entity, BufferedObservation Purge)>> WaitingPurges(
        ISiteReader reader, IReadOnlyList<BufferedObservation> buffer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(buffer);
        var waiting = new List<(EntityId Entity, BufferedObservation Purge)>();
        foreach (var entry in buffer.Where(b => b.Type.Operation == OperationKind.Purge && b.Entry.Reason is BufferReason.UnknownOperation or BufferReason.ClockSkew))
        {
            if (await reader.ChangeById(entry.Entry.ChangeId, cancellationToken) is { } purge)
            {
                waiting.Add((purge.EntityId, entry));
            }
        }

        return waiting;
    }

    /// <summary>
    /// The alerts of D-10, added to <paramref name="alerts"/>, whose alerts of buffered purges it may
    /// extend. The changes of <paramref name="openedOver"/>, which a seed opened over (I-7, decision
    /// 106), are reported as lost history without waiting for the bound, while no buffered purge names
    /// what they wait for.
    /// </summary>
    public static async Task Report(
        ISiteReader reader,
        IReadOnlyList<BufferedObservation> buffer,
        IReadOnlyCollection<ChangeId> openedOver,
        RunningTime now,
        TimeSpan bound,
        List<SiteAlert> alerts,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(openedOver);
        ArgumentNullException.ThrowIfNull(alerts);
        var purgeRows = await reader.All<PurgedEntityRow>(cancellationToken);
        var purged = purgeRows.Select(p => p.EntityId).ToHashSet();
        var expunged = purgeRows.Where(p => p.Expunged).Select(p => p.EntityId).ToHashSet();

        var waitingPurges = await WaitingPurges(reader, buffer, cancellationToken);

        bool Past(RunningTime since) => now - since > bound;
        static ChangeKey Key(BufferedObservation b) => new(b.Entry.ChangeId, b.Entry.Coordinates, b.Hlc);

        // One alert for each origin of the waiting changes, naming that origin, with the missing
        // identifiers those changes wait for, all of them, and the waiting changes; the alert of a
        // wait on a purge buffered as unknown holds each such purge too (decision 57, the fuzzer's
        // 141).
        var skewedPurges = waitingPurges.Where(p => p.Purge.Entry.Reason == BufferReason.ClockSkew).ToList();
        var waitingForUnknown = new ByOrigin();
        var lost = new ByOrigin();
        foreach (var waiting in buffer.Where(b => b.Entry.Reason == BufferReason.MissingDependencies))
        {
            // Only a report of lost history comes before the bound, of a change a seed opened over: one
            // that waits for an entity a buffered purge names is no lost history, and is reported with
            // that purge once the bound has passed since it began to wait, as any other is (D-10; the
            // lead's ruling on decision 106).
            var missing = waiting.Entry.MissingDependencies;
            var lostAtOnce = openedOver.Contains(waiting.Entry.ChangeId) && !waitingPurges.Any(p => missing.Any(m => m.Id == p.Entity));
            if (!lostAtOnce && !Past(waiting.Entry.BufferedRunTime))
            {
                continue;
            }

            var unknownPurges = waitingPurges
                .Where(p => p.Purge.Entry.Reason == BufferReason.UnknownOperation && missing.Any(m => m.Id == p.Entity))
                .Select(p => p.Purge)
                .ToList();
            if (unknownPurges.Count != 0)
            {
                waitingForUnknown.Add(waiting.Entry.OriginSite, missing, [Key(waiting), .. unknownPurges.Select(Key)]);
                continue;
            }

            // A purge deferred for skew settles the wait once the skew is accepted (T-6): the change
            // is reported with that purge, joined to its alert, as a stub it accounts for is.
            if (!WithWaitingPurge(alerts, skewedPurges, missing.Select(m => m.Id), Key(waiting)))
            {
                lost.Add(waiting.Entry.OriginSite, missing, [Key(waiting)]);
            }
        }

        waitingForUnknown.Report(SiteAlertKind.WaitingForUnknownPurge, alerts);
        lost.Report(SiteAlertKind.LostHistory, alerts);

        // One alert for each origin, holding every stub of that origin and the entities of their
        // scopes (decisions 54 and 55, the fuzzer's 122).
        var stubs = new ByOrigin();
        foreach (var stub in await reader.Stubs(cancellationToken))
        {
            var change = stub.ToEnvelope();
            if (!UnaccountedStub(change, purged) || !Past(stub.StoredRunTime))
            {
                continue;
            }

            var scope = change.PurgeScope.Entities;
            var key = new ChangeKey(stub.Id, stub.Coordinates, stub.Hlc);
            if (!WithWaitingPurge(alerts, waitingPurges, scope.Select(e => e.Id), key))
            {
                stubs.Add(stub.OriginSite, scope, [key]);
            }
        }

        stubs.Report(SiteAlertKind.StubWithoutPurge, alerts);

        // One alert for each origin of a message's creation, holding every such message of that
        // origin with its prompt sources (decision 55, the fuzzer's 135).
        var redactions = new ByOrigin();
        foreach (var message in await reader.RedactedMessages(cancellationToken))
        {
            if (Redaction.DrawsOnAny(message.PromptSources, e => expunged.Contains(e.Id)))
            {
                continue;
            }

            // Measured from when the message was applied here redacted, or, for one a seed carried,
            // from the import (K-2), as the receipt the rule or the import wrote says: not from the
            // storing of its change, which may have waited in the buffer first, for skew or as
            // unknown, and was not held meanwhile (decision 57, the fuzzer's 154). Every message held
            // redacted that no expunge here accounts for has a receipt: one with none was redacted by
            // an expunge applied here, whose purge row keeps its flag for good.
            var receipt = await reader.Receipt(ReceiptKind.RedactedMessage, ReceiptKeys.Message(message.Id), cancellationToken);
            if (receipt is null || !Past(receipt.StoredRunTime))
            {
                continue;
            }

            var row = await reader.ChangeAt(message.Origin, cancellationToken);

            // A purge of a source, or of the page or document one belongs to, would account for the
            // message; the report names the message and its prompt sources as the message names
            // them, not the page or document a source belongs to.
            var accountable = message.PromptSources.SelectMany(s => new[] { s.Source.Id, s.Root.Id }).Distinct();
            var sources = message.PromptSources.Select(s => s.Source).Distinct().ToList();
            var key = row is null ? (ChangeKey?)null : new ChangeKey(row.Id, row.Coordinates, row.Hlc);
            if (!WithWaitingPurge(alerts, waitingPurges, accountable, key, message.Entity))
            {
                redactions.Add(message.OriginSite, [message.Entity, .. sources], key is { } change ? [change] : []);
            }
        }

        redactions.Report(SiteAlertKind.RedactionWithoutExpunge, alerts);
    }

    /// <summary>What one kind of report of D-10 gathers for each origin: its subjects and its changes, each once, one alert for each origin in the order of their identifiers.</summary>
    private sealed class ByOrigin
    {
        private readonly SortedDictionary<SiteId, (List<EntityRef> Subjects, List<ChangeKey> Changes)> _origins = [];

        public void Add(SiteId origin, IEnumerable<EntityRef> subjects, IEnumerable<ChangeKey> changes)
        {
            if (!_origins.TryGetValue(origin, out var held))
            {
                held = ([], []);
                _origins[origin] = held;
            }

            foreach (var subject in subjects)
            {
                if (!held.Subjects.Contains(subject))
                {
                    held.Subjects.Add(subject);
                }
            }

            foreach (var change in changes)
            {
                if (!held.Changes.Contains(change))
                {
                    held.Changes.Add(change);
                }
            }
        }

        public void Report(SiteAlertKind kind, List<SiteAlert> alerts)
        {
            foreach (var (origin, held) in _origins)
            {
                alerts.Add(new SiteAlert(kind) { Origin = origin, Subjects = [.. held.Subjects], Changes = [.. held.Changes] });
            }
        }
    }

    /// <summary>
    /// Adds what is reported to the alert of a purge waiting in the buffer that names one of
    /// <paramref name="entities"/>, as unknown or for skew: its change, or, for a message a seed
    /// carried with no change row, the message itself; false when no such purge waits.
    /// </summary>
    private static bool WithWaitingPurge(
        List<SiteAlert> alerts,
        IReadOnlyList<(EntityId Entity, BufferedObservation Purge)> waitingPurges,
        IEnumerable<EntityId> entities,
        ChangeKey? reported,
        EntityRef? subject = null)
    {
        var named = entities.ToHashSet();
        var purge = waitingPurges.FirstOrDefault(p => named.Contains(p.Entity)).Purge;
        if (purge is null)
        {
            return false;
        }

        var kind = purge.Entry.Reason == BufferReason.UnknownOperation ? SiteAlertKind.BufferedUnknown : SiteAlertKind.ClockSkewDeferred;
        var index = alerts.FindIndex(a => a.Kind == kind && (kind == SiteAlertKind.BufferedUnknown || a.Origin == purge.Entry.OriginSite));
        if (index < 0)
        {
            return false;
        }

        if (reported is { } change && !alerts[index].Changes.Contains(change))
        {
            alerts[index] = alerts[index] with { Changes = [.. alerts[index].Changes, change] };
        }
        else if (reported is null && subject is { } entity && !alerts[index].Subjects.Contains(entity))
        {
            alerts[index] = alerts[index] with { Subjects = [.. alerts[index].Subjects, entity] };
        }

        return true;
    }
}

/// <summary>The principal background jobs act as: the one the first site's initialisation named in its audit event.</summary>
internal static class JobsPrincipal
{
    public static async Task<EntityId?> Of(ISiteReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        foreach (var initialised in await reader.AuditEvents(AuditActions.SiteInitialised, cancellationToken))
        {
            try
            {
                using var details = JsonDocument.Parse(initialised.Details);
                if (details.RootElement.ValueKind == JsonValueKind.Object
                    && details.RootElement.TryGetProperty("Jobs", out var jobs)
                    && jobs.ValueKind == JsonValueKind.String
                    && Guid.TryParse(jobs.GetString(), out var id))
                {
                    return new EntityId(id);
                }
            }
            catch (JsonException)
            {
                // An initialisation that names no principal for the jobs names none.
            }
        }

        return null;
    }
}
