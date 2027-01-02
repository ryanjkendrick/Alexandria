using Alexandria.Core;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// What registering a peer again has to acknowledge (K-4, decisions 122 and 152), counted by the harness itself from the
/// words of the rule and from what an instance shows of its log, its cursors and its peer: never from the number a
/// refusal gives, and never from the log starts an instance shows. A side that counts another number therefore refuses
/// a registration that the harness gives this one with, and the other side registers: that is a difference. Kept for
/// each world by itself, so that nothing one world shows is given to the other.
/// </summary>
public sealed class RegisteredAgain(WorldRun world)
{
    private readonly Dictionary<SiteRef, Kept> _instances = [];
    private readonly Dictionary<BackupRef, Kept> _backups = [];

    /// <summary>What each instance showed of its peer before the action under way, where that is one whose own pulls are not reported.</summary>
    private readonly Dictionary<SiteRef, (IncarnationId? Current, ValueMap<OriginStream, Sequence>? Acknowledged)> _before = [];

    /// <summary>What an instance's database holds that the contract does not show, and a backup of it holds too.</summary>
    private sealed record Kept
    {
        /// <summary>The incarnation of the peer whose report gave the acknowledgement the peer's row holds.</summary>
        public IncarnationId? AcknowledgedBy { get; init; }

        /// <summary>The incarnation of this site that recorded it: K-1 counts it only while that one is current, and K-4's number whichever it was.</summary>
        public IncarnationId? AcknowledgedTo { get; init; }

        /// <summary>The entities retention purged here since the peer was deregistered (decision 91).</summary>
        public long Purged { get; init; }

        /// <summary>The highest sequence pruned of the stream the instance writes under, for where it holds no row of it.</summary>
        public Dictionary<OriginStream, long> PrunedTo { get; init; } = [];
    }

    private Kept Of(SiteRef site) => _instances.GetValueOrDefault(site) ?? new Kept();

    /// <summary>
    /// Before an action, or the two of a race: what the instances show of their peer, where the action replays by pulls of its own (a restore, a seed, an enabling). Its report does not name
    /// those pulls. A completion only calls, and what it leaves to replay is pulled by steps. So too before a race that deregisters the peer, of which a pull may have been answered once
    /// before it is refused.
    /// </summary>
    public async Task Before(params SimulationAction[] actions)
    {
        _before.Clear();
        if (actions.Any(a => a is RestoreBackup or SeedSite or EnableReplication) || (actions.Length > 1 && actions.Any(a => a is ConfigurePeer { Action: PeerAction.Deregister })))
        {
            foreach (var site in world.Sim.Sites)
            {
                var state = await world.Observe.Replication(site);
                _before[site] = (CurrentOther(state), state.Peers.FirstOrDefault()?.AcknowledgedWatermarks);
            }
        }
    }

    /// <summary>The incarnation of the peer's site that is current as the site knows it; none where it holds no row of that site.</summary>
    private static IncarnationId? CurrentOther(ReplicationState state) => state.Incarnations.FirstOrDefault(i => i.Site != state.Site && i.IsCurrent)?.Incarnation;

    /// <summary>
    /// After a race: what its two actions changed of the above, whichever ran first, and not in the order the race is written in. A registration or a deregistration is taken before the other
    /// action. A pull that was answered was not refused, so it came after the registration beside it; beside a deregistration it came before, and that takes no acknowledgement away. Which
    /// purges retention issued after a deregistration, their sequences tell. Of two instances of the peer that report at once to a site without the row of their site nothing tells the last.
    /// </summary>
    public async Task AfterRace((SimulationAction Action, object? Outcome) first, (SimulationAction Action, object? Outcome) second)
    {
        if (second.Action is ConfigurePeer && first.Action is not ConfigurePeer)
        {
            (first, second) = (second, first);
        }

        await After(first.Action, first.Outcome);
        await After(second.Action, second.Outcome, first.Outcome is WriteOutcome<PeerResult> { Refusal: null } configured && first.Action is ConfigurePeer { Action: PeerAction.Deregister }
            ? configured.Changes.Max(c => c.Coordinates.Sequence.Value) : null);
    }

    /// <summary>After an action: what it changed of the above. In a race with a deregistration, <paramref name="deregisteredAt"/> is the sequence of that.</summary>
    public async Task After(SimulationAction action, object? outcome, long? deregisteredAt = null)
    {
        switch (action)
        {
            case TakeBackup taken when outcome is BackupRef backup:
                _backups[backup] = Of(taken.Site);
                break;
            case PutBack put:
                _instances[put.Backup.Site] = _backups.GetValueOrDefault(put.Backup) ?? new Kept();
                break;
            case RestoreBackup restore when outcome is RestoreReport report && report.Instance != restore.Backup.Site:
                _instances[report.Instance] = _backups.GetValueOrDefault(restore.Backup) ?? new Kept();
                break;
            case ConfigurePeer { Action: PeerAction.Register or PeerAction.Deregister } configure when outcome is WriteOutcome<PeerResult> { Refusal: null }:
                // A registration again starts the peer with no report, and a deregistration counts the purges from there.
                var was = Of(configure.Site);
                _instances[configure.Site] = configure.Action == PeerAction.Register ? was with { AcknowledgedBy = null, AcknowledgedTo = null, Purged = 0 } : was with { Purged = 0 };
                break;
            case RunJob { Job: SiteJob.Retention } run when outcome is JobReport { PurgesIssued.Count: > 0 } job && await DeregisteredPeer(run.Site) is not null:
                var issued = job.PurgesIssued.Count;
                if (deregisteredAt is { } from)
                {
                    var writer = await world.Observe.Replication(run.Site);
                    var stream = new OriginStream(writer.Site, writer.CurrentIncarnation);
                    var after = (await world.Observe.Log(run.Site)).Changes.Select(c => c.Envelope)
                        .Where(e => e.Operation == OperationKind.Purge && e.Coordinates.Stream == stream && e.Coordinates.Sequence.Value > from).Select(e => e.Entity).ToHashSet();
                    issued = job.PurgesIssued.Count(after.Contains);
                }

                _instances[run.Site] = Of(run.Site) with { Purged = Of(run.Site).Purged + issued };
                break;
            case RunJob { Job: SiteJob.ChangeLogPruning } run when outcome is JobReport { ChangesPruned.Count: > 0 } job:
                var state = await world.Observe.Replication(run.Site);
                var own = new OriginStream(state.Site, state.CurrentIncarnation);
                var pruned = job.ChangesPruned.Where(c => c.Coordinates.Stream == own).Select(c => c.Coordinates.Sequence.Value).Order().ToList();
                if (pruned.Count > 0)
                {
                    // Seed 108,407: a forged change that names the instance's own stream at a sequence far above it is logged there and pruned with the rest, and is none of the stream:
                    // the run without a gap, from the last it had pruned, ends below it.
                    var last = Of(run.Site).PrunedTo.GetValueOrDefault(own, pruned[0] - 1);
                    foreach (var sequence in pruned)
                    {
                        last = sequence == last + 1 ? sequence : last;
                    }

                    _instances[run.Site] = Of(run.Site) with { PrunedTo = new(Of(run.Site).PrunedTo) { [own] = last } };
                }

                break;
        }

        foreach (var exchange in outcome switch { DeliveryReport one => [one], ValueList<DeliveryReport> several => several, _ => (IEnumerable<DeliveryReport>)[] })
        {
            await Reported(exchange);
            if (exchange.Result == ExchangeResult.RefusedDeregistered)
            {
                await ReportedUnseen(exchange.Puller);
            }
        }

        if (action is RestoreBackup or SeedSite or EnableReplication && outcome is RestoreReport replay)
        {
            await ReportedUnseen(replay.Instance);
        }
    }

    /// <summary>
    /// K-1, for the pulls a restore, a seed or an enabling made itself (seeds 107,949, 108,031, 108,109 and 108,226), and for a pull refused as deregistered in a race with the deregistration,
    /// whose first request may have been answered before: the instance has reported to each instance of the peer that has learnt of
    /// its incarnation in the action, which only a request of its own tells it there, or whose row of the peer shows another acknowledgement than before. Where neither has changed, it has
    /// asked at most for the incarnations, and that call reports nothing.
    /// </summary>
    private async Task ReportedUnseen(SiteRef puller)
    {
        var by = (await world.Observe.Replication(puller)).CurrentIncarnation;
        foreach (var (site, before) in _before.Where(b => b.Key.Name != puller.Name))
        {
            var state = await world.Observe.Replication(site);
            var current = CurrentOther(state);
            if (state.Peers.FirstOrDefault() is { } peer && (current is null || current == by)
                && (current != before.Current || (before.Acknowledged is { } acknowledged && !acknowledged.Equals(peer.AcknowledgedWatermarks))))
            {
                _instances[site] = Of(site) with { AcknowledgedBy = by, AcknowledgedTo = state.CurrentIncarnation };
            }
        }
    }

    /// <summary>
    /// K-1: "its applied watermark, reported on every pull": the puller acknowledges, where the responder knows it as its site's current instance, and where it knows none of that site yet:
    /// "it keeps the report, and counts no acknowledgement from it until the row arrives", which <see cref="Pruned"/> looks at when it is asked.
    /// </summary>
    private async Task Reported(DeliveryReport exchange)
    {
        if (exchange.Result is ExchangeResult.Unreachable or ExchangeResult.NotRegistered or ExchangeResult.RefusedDeregistered)
        {
            return;
        }

        var puller = await world.Observe.Replication(exchange.Puller);
        var responder = await world.Observe.Replication(exchange.Responder);
        // P-9: a request refused for the rule version records "nothing else of what it reports"; where the puller refused the answer instead, the responder had recorded the report. The one
        // result stands for both, and which site refused is told by their versions: the responder did where the puller's lies below its minimum.
        if (exchange.Result == ExchangeResult.RefusedRuleVersion && puller.Build.Rules.Current < responder.Build.Rules.MinimumCompatible)
        {
            return;
        }

        var current = responder.Incarnations.FirstOrDefault(i => i.Site == puller.Site && i.IsCurrent);
        if (responder.Peers.Any(p => p.Peer == puller.Site) && (current is null || current.Incarnation == puller.CurrentIncarnation))
        {
            _instances[exchange.Responder] = Of(exchange.Responder) with { AcknowledgedBy = puller.CurrentIncarnation, AcknowledgedTo = responder.CurrentIncarnation };
        }
    }

    /// <summary>What a site shows of its peer just before it prunes, and whether what the peer last acknowledged counts for pruning (K-1).</summary>
    public sealed record BeforePruning(ReplicationState State, PeerView Peer, bool Counts);

    /// <summary>
    /// K-1, before a pruning run: a site whose peer is registered, disabled or not. Null where it has none, or has deregistered it: then only the age conditions apply (K-4).
    /// The acknowledgement counts while the instance that gave it is the peer's current one as this site knows it, while the incarnation of this site that recorded it is current, and at a
    /// site that holds the row of the peer's site.
    /// </summary>
    public async Task<BeforePruning?> OfPruning(SiteRef site)
    {
        var state = await world.Observe.Replication(site);
        if (state.Peers.FirstOrDefault(p => p.Status != PeerStatus.Deregistered) is not { } peer)
        {
            return null;
        }

        var kept = Of(site);
        var counts = kept.AcknowledgedBy is { } by && kept.AcknowledgedTo == state.CurrentIncarnation
            && state.Incarnations.Any(i => i.Site == peer.Peer && i.IsCurrent && i.Incarnation == by)
            && (await world.Observe.State(site)).Registers.SiteRows.ContainsKey(peer.Peer);
        return new BeforePruning(state, peer, counts);
    }

    /// <summary>
    /// K-1: "A change row is pruned only when every peer has acknowledged it (its applied watermark, reported on every pull)", which of the changes pruned was not. A change of the incarnation the
    /// site knows as the peer's current one is acknowledged by that peer; one of a retired incarnation of the peer is kept as well until the peer's cursor for that stream has reached the fence. A
    /// change forged at coordinates its origin never reached is no part of a stream.
    /// </summary>
    public static IEnumerable<ChangeRef> NotAcknowledged(BeforePruning before, JobReport job)
    {
        foreach (var change in job.ChangesPruned.Where(c => c.Coordinates.Sequence.Value <= 1_000_000))
        {
            var stream = change.Coordinates.Stream;
            var known = before.State.Incarnations.FirstOrDefault(i => i.Site == stream.Site && i.Incarnation == stream.Incarnation);
            if (stream.Site == before.Peer.Peer && known is { IsCurrent: true })
            {
                continue;
            }

            var acknowledged = before.Counts ? before.Peer.AcknowledgedWatermarks.GetValueOrDefault(stream).Value : 0;
            var fence = stream.Site == before.Peer.Peer && known is { Fence: { } at } ? at.Value : 0;
            if (acknowledged < Math.Max(change.Coordinates.Sequence.Value, fence))
            {
                yield return change;
            }
        }
    }

    /// <summary>What a site shows of its peer just before retention runs (<see cref="BeforePruning"/>), and how far the stream it writes under has been written.</summary>
    public sealed record BeforeRetention(BeforePruning Beside, long Written);

    /// <summary>
    /// X-3, before a retention run: a site whose peer is registered, disabled or not. Null where it has none, or has deregistered it: then only the age counts (K-4).
    /// How far its own stream is written is told by its rows without a gap from the last it pruned, and not by a row that lies above a gap.
    /// </summary>
    public async Task<BeforeRetention?> OfRetention(SiteRef site)
    {
        if (await OfPruning(site) is not { } beside)
        {
            return null;
        }

        var own = new OriginStream(beside.State.Site, beside.State.CurrentIncarnation);
        var rows = (await world.Observe.Log(site)).Changes.Select(c => c.Envelope.Coordinates).Where(c => c.Stream == own).Select(c => c.Sequence.Value).ToHashSet();
        var written = Of(site).PrunedTo.GetValueOrDefault(own);
        while (rows.Contains(written + 1))
        {
            written++;
        }

        return new BeforeRetention(beside, written);
    }

    /// <summary>
    /// X-3 (decision 166): "every peer's applied watermark has to have passed each", which of an entity's latest delete records the peer has not shown to have seen. "No applied watermark passes a
    /// delete record whose coordinates are no part of their stream as this site holds it (D-5)": for the stream it writes under, what it has written; for any other, what it has received. Of the rest,
    /// a change of the incarnation the site knows as the peer's current one is acknowledged by that peer, and any other by its last acknowledgement, while that counts (K-1). The fence of a retired
    /// stream of the peer holds rows back from pruning and is no condition here (decision 103).
    /// </summary>
    public static IEnumerable<Coordinates> NotPassed(BeforeRetention before, IEnumerable<Coordinates> latest)
    {
        var (state, peer, counts) = before.Beside;
        foreach (var record in latest)
        {
            var stream = record.Stream;
            var reached = stream == new OriginStream(state.Site, state.CurrentIncarnation) ? before.Written
                : state.Cursors.TryGetValue(stream, out var cursor) ? cursor.Received.Value : 0;
            var written = stream.Site == peer.Peer && state.Incarnations.Any(i => i.Site == stream.Site && i.Incarnation == stream.Incarnation && i.IsCurrent);
            var acknowledged = counts ? peer.AcknowledgedWatermarks.GetValueOrDefault(stream).Value : 0;
            if (record.Sequence.Value > reached || (!written && record.Sequence.Value > acknowledged))
            {
                yield return record;
            }
        }
    }

    private async Task<PeerView?> DeregisteredPeer(SiteRef site) =>
        (await world.Observe.Replication(site)).Peers.FirstOrDefault(p => p.Status == PeerStatus.Deregistered);

    /// <summary>The entities retention purged at the site since it deregistered its peer; none where it has not deregistered it.</summary>
    public async Task<long> Purged(SiteRef site) => await DeregisteredPeer(site) is null ? 0 : Of(site).Purged;

    /// <summary>
    /// K-4: "the number of changes of this site's own streams that lie at or below their log starts (K-1) and above what the peer last acknowledged".
    /// The retired streams are counted too; the acknowledgement is taken as the peer's row gives it, and counts for nothing where the instance that
    /// gave it is no longer the peer's current one as this site knows it, nor where the site holds no row of the peer's site. A stream of which none
    /// counts is counted from its first change. A first registration is asked nothing.
    /// </summary>
    public async Task<long> Pruned(SiteRef site)
    {
        if (await DeregisteredPeer(site) is not { } peer)
        {
            return 0;
        }

        var kept = Of(site);
        var state = await world.Observe.Replication(site);
        var counts = kept.AcknowledgedBy is { } by
            && state.Incarnations.Any(i => i.Site == peer.Peer && i.IsCurrent && i.Incarnation == by)
            && (await world.Observe.State(site)).Registers.SiteRows.ContainsKey(peer.Peer);
        var held = (await world.Observe.Log(site)).Changes
            .Where(c => c.Envelope.Coordinates.Origin == state.Site)
            .GroupBy(c => c.Envelope.Coordinates.Stream)
            .ToDictionary(g => g.Key, g => g.Select(c => c.Envelope.Coordinates.Sequence.Value).Order().ToList());
        var own = new OriginStream(state.Site, state.CurrentIncarnation);
        long number = 0;
        foreach (var stream in state.Cursors.Keys.Where(s => s.Site == state.Site).Append(own).Concat(held.Keys).Distinct())
        {
            // K-1: "Pruning takes each stream from its start". Of the stream the instance writes under, the log start is the last it pruned. Of one it does not write under it holds the rows
            // without a gap up to what it has received, a rejected change among them (decision 126): below its lowest row lies the log start, and where it holds none it is all it has
            // received. A forged row above what it has received is no part of the stream.
            long start;
            if (stream == own)
            {
                start = kept.PrunedTo.GetValueOrDefault(own);
            }
            else
            {
                var received = state.Cursors.TryGetValue(stream, out var cursor) ? cursor.Received.Value : 0;
                start = held.GetValueOrDefault(stream)?.FirstOrDefault(s => s <= received) is > 0 and var lowest ? lowest - 1 : received;
            }

            var acknowledged = counts ? peer.AcknowledgedWatermarks.GetValueOrDefault(stream).Value : 0;
            number += Math.Max(0, start - acknowledged);
        }

        return number;
    }
}
