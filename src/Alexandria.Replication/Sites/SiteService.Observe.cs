using Alexandria.Core;
using Alexandria.Core.Clocks;
using Alexandria.Core.Retention;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Derived;
using Alexandria.Replication.Protocol;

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
                var fenced = await IncarnationMerge.IsFenced(reader, counter, _environment.Site, cancellationToken);
                var readOnly = ReadOnlyNow(counter, state, peers, fenced);
                var clocks = new ClockObservation(
                    now.WallClock,
                    clock.CurrentBoot,
                    clock.SinceBootIncludingSuspend,
                    clock.SinceBootAwake,
                    RunTimeOf(counter),
                    _environment.Synchronisation.IsSynchronised,
                    counter?.CorroboratedWallClock,
                    counter?.CorroboratedBootClock);
                var retention = await RetentionFacts.Read(reader, now.WallClock, RunTimeOf(counter), cancellationToken);
                return new ReplicationObservation(_environment.Site, IsRunning, state?.Mode ?? ServiceMode.Maintenance, counter?.Incarnation, clocks)
                {
                    ReadOnly = readOnly,
                    LastHlc = counter?.LastHlc,
                    Incarnations = await KnownIncarnations(reader, cancellationToken),
                    Cursors = await reader.Cursors(cancellationToken),
                    LogStarts = await reader.LogStarts(cancellationToken),
                    Peers = peers,
                    CurrentPeers = IsRunning
                        ? retention.Peers.Where(p => retention.IsCurrent(p, _environment.FreshnessWindow)).Select(p => p.Site).ToHashSet()
                        : new HashSet<SiteId>(),
                    Buffer = await BufferOf(reader, cancellationToken),
                    RestorePhase = state?.RestorePhase,
                    PrunedHistory = state?.PrunedHistory ?? false,
                    GoneBack = state?.GoneBack ?? false,
                    HighWaterMark = state is not null && !await MarkIsPending(reader, state, null, [], cancellationToken)
                        ? state.HighWaterMark
                        : ValueMap<OriginStream, Sequence>.Empty,
                    Alerts = [.. RefusalAlerts(counter, state, peers, readOnly)],
                };
            },
            cancellationToken);

    /// <summary>
    /// The alerts and dashboard figures: those of the guard (T-5), or the alert of an instance that
    /// fenced itself, which stands for good (I-8); one for every change rejected,
    /// whichever rule turned it away (D-7); one for each peer that refused this site as not
    /// registered in the last exchange with it (K-4); one while changes are buffered as unknown
    /// (D-9); one per origin while changes of it are deferred for skew (T-4); one for each override
    /// run here while its consequence stands (T-6); the two conditions of the drift alert, each
    /// computed now with its figure and never latched, and the figure of the first always (T-8);
    /// the lag of every stream of which something is applied, zero when its applied
    /// watermark has reached the head the peer last reported and otherwise the wall clock less the
    /// creation time of the change at the watermark, never negative (T-7), and none for a stream of
    /// a deregistered site, whose last report is not read (K-4); from the rule
    /// versions the peers last reported, one alert per peer below this build's minimum and whether
    /// the claim of equal projections is suspended (P-9); and the conversations flagged for a
    /// further request, each with the request that flags it (X-8); and the alerts of G-3 and G-8.
    /// </summary>
    public Task<SiteReportObservation> ObserveReport(CancellationToken cancellationToken = default) =>
        _store.Read(
            async reader =>
            {
                var counter = await reader.Counter(cancellationToken);
                var state = await reader.State(cancellationToken);
                var peers = await reader.Peers(cancellationToken);
                var cursors = await reader.Cursors(cancellationToken);
                var fenced = await IncarnationMerge.IsFenced(reader, counter, _environment.Site, cancellationToken);
                var alerts = new List<SiteAlert>();
                var readOnlyCause = ReadOnlyNow(counter, state, peers, fenced);
                var readOnly = SiteRules.AlertOf(readOnlyCause);
                alerts.AddRange(RefusalAlerts(counter, state, peers, readOnlyCause).Select(kind => new SiteAlert(kind)));

                // I-10: the alert of an instance that has gone back stands for good, adopted or not,
                // and names the peer whose report or answer showed it.
                if (state?.GoneBack == true)
                {
                    alerts.Add(new SiteAlert(SiteAlertKind.GoneBack) { Origin = state.GoneBackPeer });

                    // I-8: so does the alert of an instance that fenced itself, though its writes are now
                    // refused first for having gone back (finding 159).
                    if (fenced && readOnly != SiteAlertKind.SelfFenced)
                    {
                        alerts.Add(new SiteAlert(SiteAlertKind.SelfFenced));
                    }
                }

                // I-10 (decision 98): the alert of each stream of this site an older instance of the peer
                // showed has parted stands for good, one per stream.
                alerts.AddRange((state?.PartedStreams ?? ValueList<PartedStream>.Empty).Select(p => new SiteAlert(SiteAlertKind.StreamParted)
                {
                    Origin = p.Peer,
                    Position = new Coordinates(p.Stream.Site, p.Stream.Incarnation, p.Sequence),
                }));

                // The guard's own alert stands at an instance whose writes are refused first for
                // something else, in maintenance for its replay or fenced, as at any other (T-5;
                // decision 51, the fuzzer's 97).
                if (ClockAlert(counter, peers, state) is { } clock && clock != readOnly)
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
                var sites = await reader.Sites(cancellationToken);
                alerts.AddRange(PrunedHistoryAlerts(cursors, sites, counter, state, peers));
                alerts.AddRange(OwnChangesLackedAlerts(cursors, sites, counter, state, peers));
                var buffer = await BufferOf(reader, cancellationToken);
                var unknown = buffer.Where(b => b.Entry.Reason == BufferReason.UnknownOperation).ToList();
                if (unknown.Count != 0)
                {
                    alerts.Add(new SiteAlert(SiteAlertKind.BufferedUnknown)
                    {
                        Changes = [.. unknown.Select(b => new ChangeKey(b.Entry.ChangeId, b.Entry.Coordinates, b.Hlc))],
                    });
                }

                alerts.AddRange(buffer.Where(b => b.Entry.Reason == BufferReason.ClockSkew)
                    .GroupBy(b => b.Entry.OriginSite)
                    .OrderBy(g => g.Key)
                    .Select(g => new SiteAlert(SiteAlertKind.ClockSkewDeferred)
                    {
                        Origin = g.Key,
                        Changes = [.. g.Select(b => new ChangeKey(b.Entry.ChangeId, b.Entry.Coordinates, b.Hlc))],
                    }));

                // D-10, after the alerts of the purges waiting in the buffer, which a stub or a
                // redaction those purges account for is reported in.
                await LostHistory.Report(reader, buffer, state?.OpenedOver ?? ValueList<ChangeId>.Empty, RunTimeOf(counter), _environment.LostHistoryBound, alerts, cancellationToken);

                // K-1: a row kept for an embedding set waiting under step 9 of D-4, which no other
                // report covers.
                var now = _environment.Now();
                var wall = now.WallClock;
                var retention = await RetentionFacts.Read(reader, wall, RunTimeOf(counter), cancellationToken);
                await Pruning.ReportHolds(reader, buffer, retention, _environment.MinimumAge, alerts, cancellationToken);
                alerts.AddRange(await SkewAcceptedAlerts(reader, wall, cancellationToken));
                var ahead = Drift.HlcAheadOfWallClock(counter?.LastHlc, wall);
                if (Drift.Raises(ahead, _environment.SkewBound))
                {
                    alerts.Add(new SiteAlert(SiteAlertKind.HlcAheadOfWallClock) { Origin = counter?.ClockAheadOrigin ?? _environment.Site, Figure = ahead });
                }

                var parted = Drift.WallClockParting(counter?.LastCorroboration, now);
                if (Drift.Raises(parted, _environment.SkewBound))
                {
                    alerts.Add(new SiteAlert(SiteAlertKind.WallClockParted) { Figure = parted });
                }

                // T-7, K-4 (decision 50): no lag for a stream of a deregistered site, which is not a
                // peer and from which nothing more is pulled; nor is its last report read.
                var deregistered = peers.Where(p => !p.IsPeer).Select(p => p.Site).ToHashSet();
                var heads = peers.Where(p => p.IsPeer).SelectMany(p => p.LastReportedHeads).GroupBy(h => h.Key).ToDictionary(g => g.Key, g => g.Max(h => h.Value));
                var lag = new Dictionary<OriginStream, TimeSpan>();
                foreach (var cursor in cursors)
                {
                    if (cursor.AppliedWatermark == Sequence.Zero || deregistered.Contains(cursor.Stream.Site))
                    {
                        continue;
                    }

                    var caughtUp = heads.TryGetValue(cursor.Stream, out var head) && cursor.AppliedWatermark >= head;
                    var behind = cursor.AppliedCreatedAt is { } createdAt ? wall - createdAt : TimeSpan.Zero;
                    lag[cursor.Stream] = caughtUp || behind < TimeSpan.Zero ? TimeSpan.Zero : behind;
                }

                // P-9: the versions each registered peer last reported, against this build's.
                var rules = _build.Rules;
                alerts.AddRange(peers
                    .Where(p => p.IsPeer && p.LastReportedRuleVersion is { } version && version < rules.MinimumCompatible.Value)
                    .Select(p => new SiteAlert(SiteAlertKind.PeerBelowMinimumRuleVersion) { Origin = p.Site }));
                var differ = peers.Any(p => p.IsPeer && p.LastReportedRuleVersion is { } version && version != rules.Current.Value);

                alerts.AddRange(await DerivedAlerts(reader, cancellationToken));
                return new SiteReportObservation(alerts)
                {
                    Lag = new ValueMap<OriginStream, TimeSpan>(lag),
                    HlcAheadOfWallClock = ahead,
                    ProjectionsMayDiffer = differ,
                    ConversationFlags = await ConversationRequests.Flags(reader, cancellationToken),
                    OldestHeldBackByPeer = await OldestHeldBack(reader, wall, RunTimeOf(counter), cancellationToken),
                };
            },
            cancellationToken);

    /// <summary>
    /// K-4's figure for the dashboard (decision 47): per registered peer, the age on the wall clock,
    /// never negative, of the oldest change row in any stream that the peer has not acknowledged by
    /// K-1's rule (its own current stream counted as acknowledged, a report counted only while tied to
    /// both current incarnations), whatever else may also be keeping the row. The age is K-2's
    /// wall-clock age of the row (decision 48): the wall clock less the latest of its origin's
    /// creation time, its HLC's physical time and this site's storing of it, so that a copy just
    /// stored is not old, whatever its own times say. The oldest is taken among every row above the
    /// acknowledgement, a row beyond a gap and one stored out of sequence order included; a peer that
    /// has acknowledged every row held is absent.
    /// </summary>
    private static async Task<ValueMap<SiteId, TimeSpan>> OldestHeldBack(ISiteReader reader, DateTimeOffset wall, RunningTime runTime, CancellationToken cancellationToken)
    {
        const int Batch = 500;
        var facts = await RetentionFacts.Read(reader, wall, runTime, cancellationToken);
        var streams = await reader.LowestChanges(cancellationToken);
        var oldest = new Dictionary<SiteId, TimeSpan>();
        foreach (var peer in facts.Peers)
        {
            foreach (var stream in streams.Keys)
            {
                if (facts.Acknowledged(peer, new Coordinates(stream.Site, stream.Incarnation, new Sequence(long.MaxValue))))
                {
                    // Every row of it acknowledged: the peer's own current stream, which it holds.
                    continue;
                }

                var after = facts.ReportedApplied(peer, stream) ?? Sequence.Zero;
                DateTimeOffset? latestFirst = null;
                while (true)
                {
                    var rows = await reader.ChangesOfStream(stream, after, new Sequence(long.MaxValue), Batch, cancellationToken);
                    foreach (var row in rows.Where(r => !facts.Acknowledged(peer, r.Coordinates)))
                    {
                        var latest = new RecordTimes(row.StoredAt, row.StoredRunTime) { CreatedAt = row.CreatedAt, Hlc = row.Hlc }.LatestWallClock;
                        latestFirst = latestFirst is { } known && known <= latest ? known : latest;
                    }

                    if (rows.Count < Batch)
                    {
                        break;
                    }

                    after = rows[^1].Sequence;
                }

                if (latestFirst is not { } since)
                {
                    continue;
                }

                var age = wall - since;
                age = age < TimeSpan.Zero ? TimeSpan.Zero : age;
                oldest[peer.Site] = oldest.TryGetValue(peer.Site, out var held) && held > age ? held : age;
            }
        }

        return new ValueMap<SiteId, TimeSpan>(oldest);
    }

    /// <summary>
    /// The alerts of derived data, each naming the source of a generation that is its source's
    /// lexically active one: two publications of it with different output hashes met here (G-3); and
    /// this site derived it with another hash, does not hold its chunks, and its peer could not supply
    /// them under the recorded hash (G-8).
    /// </summary>
    private static async Task<IReadOnlyList<SiteAlert>> DerivedAlerts(ISiteReader reader, CancellationToken cancellationToken)
    {
        var alerts = new List<SiteAlert>();
        var configuration = await DerivedFacts.ActiveConfiguration(new ReaderReads(reader, cancellationToken));
        foreach (var record in await reader.GenerationStores(cancellationToken))
        {
            var differed = record.OutputDiffered;
            var unsupplied = !record.ChunksPresent && record.PeerLacksChunks && record.DerivedHash is not null;
            if ((!differed && !unsupplied)
                || await reader.Find<DerivationGenerationRow>(record.GenerationId, cancellationToken) is not { } row
                || DerivedFacts.LexicallyActive(await reader.GenerationsOf(row.Source, cancellationToken), configuration)?.Id != row.Id)
            {
                continue;
            }

            if (differed)
            {
                alerts.Add(new SiteAlert(SiteAlertKind.GenerationOutputDiffers) { Subjects = [row.Source] });
            }

            if (unsupplied && record.DerivedHash != row.OutputHash)
            {
                alerts.Add(new SiteAlert(SiteAlertKind.NoChunksWithRecordedHash) { Subjects = [row.Source] });
            }
        }

        return alerts;
    }

    /// <summary>
    /// Restore step 3 (<see cref="SiteAlertKind.PrunedHistory"/>), naming the peer whose history was
    /// pruned on every path that raises it (decision 51, the fuzzer's 96): while a restore or a
    /// <c>replication enable</c> stands stopped at the pruned-history check, which asked the site's
    /// peer, one alert for each registered peer (phase 0 has the one it asked); and one for each
    /// peer whose last report shows a stream it cannot serve from where this site holds it. Such a
    /// stream is never selected from that peer, so it cannot advance from it; the rest of the
    /// exchange goes on. What the site needs is judged now, against what it holds and the fences it
    /// knows: of a retired incarnation's stream it needs nothing above the fence its rows hold,
    /// whatever head the report gives, since a change above it is rejected (I-2, I-7; decision 84),
    /// and the need begins when that fence rises. The same is judged of where an older instance of
    /// the peer serves the stream it writes under from, kept on the peer's row beside that report
    /// (K-1, decision 102).
    /// </summary>
    private static List<SiteAlert> PrunedHistoryAlerts(
        IReadOnlyList<ReplicationCursorRow> cursors,
        IReadOnlyList<SiteRow> sites,
        SiteCounter? counter,
        SiteStateRow? state,
        IReadOnlyList<ReplicationPeerRow> peers)
    {
        var alerts = new List<SiteAlert>();
        var named = new HashSet<SiteId>();
        if (state?.PrunedHistory == true)
        {
            // The peer that answered, as the stop recorded it, a restore that holds no row of it
            // included (the fuzzer's e68); a stop that recorded none names each registered peer.
            var answered = state.PrunedHistoryPeer is { } peerThatAnswered ? [peerThatAnswered] : peers.Where(p => p.IsPeer).Select(p => p.Site).ToList();
            foreach (var peer in answered)
            {
                alerts.Add(new SiteAlert(SiteAlertKind.PrunedHistory) { Origin = peer });
                named.Add(peer);
            }

            if (named.Count == 0)
            {
                alerts.Add(new SiteAlert(SiteAlertKind.PrunedHistory));
            }
        }

        var held = cursors.ToDictionary(c => c.Stream, c => c.ReceivedSequence);
        var fences = sites
            .SelectMany(s => s.RetiredIncarnations.Select(r => KeyValuePair.Create(new OriginStream(s.Id, r.Key), r.Value)))
            .ToDictionary();
        Sequence Needed(OriginStream stream, Sequence head) =>
            fences.TryGetValue(stream, out var fence) && fence < head ? fence : head;
        foreach (var peer in peers.Where(p => p.IsPeer && !named.Contains(p.Site)))
        {
            var unservable = peer.LastReportedIncarnations.Any(i =>
                i.Stream != counter?.Stream
                && PrunedHistoryCheck.CannotServe(Needed(i.Stream, i.Head), i.Lowest, held.GetValueOrDefault(i.Stream, Sequence.Zero)));

            // K-1 (decision 102): where an older instance of the peer serves the stream it writes
            // under from, kept beside that report; the site needs that stream no further than the
            // fence it knows now, and knows no fence of an incarnation it does not know as retired.
            unservable = unservable || peer.OlderInstancesServeFrom.Any(e =>
                new OriginStream(peer.Site, e.Key) is var stream
                && fences.TryGetValue(stream, out var fence)
                && PrunedHistoryCheck.CannotServe(fence, e.Value, held.GetValueOrDefault(stream, Sequence.Zero)));
            if (unservable)
            {
                alerts.Add(new SiteAlert(SiteAlertKind.PrunedHistory) { Origin = peer.Site });
            }
        }

        return alerts;
    }

    /// <summary>
    /// I-10 (decision 154): the changes of its own site that this site lacks and that no exchange with its peer can bring:
    /// one alert for each retired stream of this site of which the peer's current incarnation has received more than
    /// this site, and whose incarnation it does not know, so that it sets no fence and serves nothing of the stream. Each names the
    /// peer, the stream and the first sequence lacked. They stand while that report counts, and none is read of a peer
    /// that is deregistered (K-4). They are raised once the site is open: an instance that stops as gone back keeps
    /// those it had raised, and one that stops before it has opened shows none (decision 162).
    /// </summary>
    private static IEnumerable<SiteAlert> OwnChangesLackedAlerts(
        IReadOnlyList<ReplicationCursorRow> cursors,
        IReadOnlyList<SiteRow> sites,
        SiteCounter? counter,
        SiteStateRow? state,
        IReadOnlyList<ReplicationPeerRow> peers)
    {
        if (state is null or { Mode: ServiceMode.Maintenance }
            || GoneBackCheck.ReportsPeer(sites, state, state.Site) is not { } peer
            || peers.Any(p => p.Site == peer && !p.IsPeer))
        {
            yield break;
        }

        foreach (var stream in state.PeerReportedUnknown.Where(s => s != counter?.Stream))
        {
            var received = cursors.FirstOrDefault(c => c.Stream == stream)?.ReceivedSequence ?? Sequence.Zero;
            if (received < state.PeerReportedHeads.GetValueOrDefault(stream, Sequence.Zero))
            {
                yield return new SiteAlert(SiteAlertKind.OwnChangesLacked)
                {
                    Origin = peer,
                    Position = new Coordinates(stream.Site, stream.Incarnation, new Sequence(received.Value + 1)),
                };
            }
        }
    }

    /// <summary>
    /// One alert for each override run here whose consequence stands (T-6): until the wall clock has
    /// passed the HLC of its audit event, stamped above every change it accepted, the clock it carried
    /// this site to is ahead of the wall clock. It reads the audit event's row, kept whatever is pruned
    /// of the log (decision 47). It names the origin whose stream it accepted, the audit event's target.
    /// </summary>
    private async Task<IEnumerable<SiteAlert>> SkewAcceptedAlerts(ISiteReader reader, DateTimeOffset wallClock, CancellationToken cancellationToken)
    {
        var wall = HlcClock.PhysicalOf(wallClock);
        return (await reader.AuditEvents(AuditActions.SkewAccepted, _environment.Site, cancellationToken))
            .Where(a => a.Hlc.PhysicalMilliseconds >= wall)
            .Select(a => new SiteAlert(SiteAlertKind.SkewAccepted)
            {
                Origin = a.TargetId is { } origin ? new SiteId(origin.Value) : null,
                Subjects = a.TargetId is { } site ? [new EntityRef(EntityKind.Site, site)] : [],
            });
    }

    /// <summary>Every replicated row this site holds, table by table, each in key order.</summary>
    public Task<IReadOnlyList<ReplicatedRow>> ObserveRows(CancellationToken cancellationToken = default) =>
        _store.Read(r => r.ReplicatedRows(cancellationToken), cancellationToken);

    /// <summary>
    /// Every change row this site stores, by origin, incarnation and sequence, each with the form it
    /// is stored in: a stub (X-2, X-5, X-8); a message in the redacted form of an expunge, as its
    /// stored payload says (X-7); a message whose citation has a purged source or root, its quoted
    /// text blank (X-5), which X-5 makes exactly the state of the purge set here; or whole.
    /// </summary>
    public Task<IReadOnlyList<LoggedChange>> ObserveLog(CancellationToken cancellationToken = default) =>
        _store.Read(
            async reader =>
            {
                var purged = (await reader.All<PurgedEntityRow>(cancellationToken)).Select(p => p.EntityId).ToHashSet();
                return (IReadOnlyList<LoggedChange>)[.. (await reader.Changes(cancellationToken)).Select(row => new LoggedChange(
                    row,
                    row.IsStub ? StoredChangeForm.Stub
                    : PurgeForms.IsRedacted(row.ToEnvelope()) ? StoredChangeForm.Redacted
                    : PurgeForms.CitesPurged(row.ToEnvelope(), purged) ? StoredChangeForm.QuotedTextBlanked
                    : StoredChangeForm.Whole))];
            },
            cancellationToken);

    /// <summary>
    /// The content whose project is purged (X-2): orphaned, shown to System Administrators until one
    /// moves it to a project or expunges it.
    /// </summary>
    public Task<IReadOnlyList<EntityRef>> ObserveOrphans(CancellationToken cancellationToken = default) =>
        _store.Read(
            async reader =>
            {
                var purged = (await reader.All<PurgedEntityRow>(cancellationToken)).Select(p => p.EntityId).ToHashSet();
                var pages = (await reader.All<PageRow>(cancellationToken)).Where(p => purged.Contains(p.ProjectId)).Select(p => p.Entity);
                var documents = (await reader.All<DocumentRow>(cancellationToken)).Where(d => purged.Contains(d.ProjectId)).Select(d => d.Entity);
                return (IReadOnlyList<EntityRef>)[.. pages.Concat(documents).Order()];
            },
            cancellationToken);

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

    /// <summary>
    /// The alerts of the reason a write now would be refused, and beside it the alert of a refusal
    /// as deregistered (K-4): an alert states a condition, not the reason a write is refused, so that
    /// one stands at an instance that has an incarnation and is not in maintenance for as long as its
    /// peer's last answer was that refusal, whatever else refuses its writes; an instance already
    /// retired shows it beside its own (decision 57, the fuzzer's 145). An instance in maintenance
    /// shows none until it opens, as K-4 has it. The fence of that refusal outlives the alert: a
    /// later refusal of another kind ends the alert and leaves the site read-only (decision 59, the
    /// fuzzer's n134).
    /// </summary>
    private static IEnumerable<SiteAlertKind> RefusalAlerts(SiteCounter? counter, SiteStateRow? state, IReadOnlyList<ReplicationPeerRow> peers, ReadOnlyCause? readOnly)
    {
        if (readOnly != ReadOnlyCause.DeregisteredByPeer && SiteRules.AlertOf(readOnly) is { } refusing)
        {
            yield return refusing;
        }

        if (counter?.Incarnation is not null && state?.Mode != ServiceMode.Maintenance && SiteRules.LastAnsweredDeregistered(peers, state))
        {
            yield return SiteAlertKind.DeregisteredByPeer;
        }
    }

    /// <summary>
    /// Why a write now would be refused for the site as a whole, if it would: fenced for good (I-8),
    /// in maintenance, fenced by a peer's deregistered refusal (K-4), or by the clock guard (T-5), in
    /// the order a write is refused.
    /// </summary>
    private ReadOnlyCause? ReadOnlyNow(SiteCounter? counter, SiteStateRow? state, IReadOnlyList<ReplicationPeerRow> peers, bool fenced)
    {
        if (state?.GoneBack == true && counter?.Incarnation is not null)
        {
            return ReadOnlyCause.GoneBack;
        }

        if (fenced)
        {
            return ReadOnlyCause.IncarnationRetired;
        }

        if (state?.Mode == ServiceMode.Maintenance)
        {
            return ReadOnlyCause.Maintenance;
        }

        if (counter?.Incarnation is null)
        {
            return null;
        }

        if (SiteRules.IsDeregistered(peers, state))
        {
            return ReadOnlyCause.DeregisteredByPeer;
        }

        var decision = Stamp.Decide(
            counter, _environment.Now(), _environment.SkewBound, () => _environment.Synchronisation.IsSynchronised, SiteRules.HasPeer(peers, state));
        return decision.Refusal is { } refusal ? SiteRules.RefusalOf(refusal).ReadOnly : null;
    }

    /// <summary>
    /// The alert of the clock guard now (T-5), at any instance that has an incarnation, whatever else
    /// refuses its writes: a jump, a time awaiting corroboration, or the logical counter exhausted.
    /// </summary>
    private SiteAlertKind? ClockAlert(SiteCounter? counter, IReadOnlyList<ReplicationPeerRow> peers, SiteStateRow? state)
    {
        if (counter?.Incarnation is null)
        {
            return null;
        }

        var decision = Stamp.Decide(
            counter, _environment.Now(), _environment.SkewBound, () => _environment.Synchronisation.IsSynchronised, SiteRules.HasPeer(peers, state));
        return decision.Refusal is { } refusal ? SiteRules.AlertOf(SiteRules.RefusalOf(refusal).ReadOnly) : null;
    }

    /// <summary>
    /// Every incarnation this site knows, from the site rows it holds: each site's current one with
    /// its adoption HLC, and the retired ones with their fences, each with how far this site holds
    /// its stream (its own counter for its own current incarnation, its received cursor otherwise)
    /// and the lowest sequence of it this site can serve (restore step 3): its first change row of
    /// the stream, or the sequence after what it holds where it holds no row of it. Each head comes
    /// with the identifier of the change there (I-10): for its own current stream, the change its log
    /// holds at its head, where it is not pruned; for any other, the one kept with the cursor.
    /// </summary>
    private static async Task<IReadOnlyList<IncarnationReport>> KnownIncarnations(ISiteReader reader, CancellationToken cancellationToken)
    {
        var counter = await reader.Counter(cancellationToken);
        var cursors = (await reader.Cursors(cancellationToken)).ToDictionary(c => c.Stream);
        Sequence HeadOf(OriginStream stream) =>
            counter?.Stream == stream ? counter.Head : cursors.GetValueOrDefault(stream)?.ReceivedSequence ?? Sequence.Zero;
        var ownHeadChange = counter?.Stream is { } own && counter.Head > Sequence.Zero
            ? (await reader.ChangeAt(new Coordinates(own.Site, own.Incarnation, counter.Head), cancellationToken))?.Id
            : null;
        ChangeId? HeadChangeOf(OriginStream stream) =>
            counter?.Stream == stream ? ownHeadChange : cursors.GetValueOrDefault(stream)?.ReceivedChangeId;

        // Pruning (K-1) removes a prefix of each stream and nothing above it, so the first row held
        // is where the stream can be served from, up to its head; a row held beyond the head, such as
        // a forged change, is no part of the stream (restore step 3).
        var firstRows = await reader.LowestChanges(cancellationToken);
        Sequence LowestOf(OriginStream stream) =>
            firstRows.TryGetValue(stream, out var first) && first <= HeadOf(stream) ? first : new Sequence(HeadOf(stream).Value + 1);

        var known = new List<IncarnationReport>();
        foreach (var row in await reader.Sites(cancellationToken))
        {
            var current = new OriginStream(row.Id, row.CurrentIncarnation);
            if (!row.RetiredIncarnations.ContainsKey(row.CurrentIncarnation))
            {
                known.Add(new IncarnationReport(row.Id, row.CurrentIncarnation, true, HeadOf(current))
                {
                    AdoptionHlc = row.CurrentIncarnationHlc,
                    Lowest = LowestOf(current),
                    HeadChangeId = HeadChangeOf(current),
                });
            }

            foreach (var (incarnation, fence) in row.RetiredIncarnations)
            {
                var stream = new OriginStream(row.Id, incarnation);
                known.Add(new IncarnationReport(row.Id, incarnation, false, HeadOf(stream)) { Fence = fence, Lowest = LowestOf(stream), HeadChangeId = HeadChangeOf(stream) });
            }
        }

        return [.. known.OrderBy(i => i.Stream)];
    }

    /// <summary>
    /// I-10, I-5 (decision 104): how far this site has received every stream it holds changes of whose
    /// incarnation it does not know, as of a site whose row it does not hold yet, with the identifier
    /// kept with the cursor. A report of how far a side has received gives these beside the
    /// incarnations it knows; what a site shows of the incarnations it knows does not.
    /// </summary>
    private static async Task<IReadOnlyList<ReceivedStream>> UnknownStreams(ISiteReader reader, CancellationToken cancellationToken)
    {
        var known = new HashSet<OriginStream>();
        foreach (var row in await reader.Sites(cancellationToken))
        {
            known.Add(new OriginStream(row.Id, row.CurrentIncarnation));
            known.UnionWith(row.RetiredIncarnations.Keys.Select(i => new OriginStream(row.Id, i)));
        }

        var own = (await reader.Counter(cancellationToken))?.Stream;
        return
        [
            .. (await reader.Cursors(cancellationToken))
                .Where(c => c.ReceivedSequence > Sequence.Zero && c.Stream != own && !known.Contains(c.Stream))
                .OrderBy(c => c.Stream)
                .Select(c => new ReceivedStream(c.Stream, c.ReceivedSequence) { HeadChangeId = c.ReceivedChangeId }),
        ];
    }
}
