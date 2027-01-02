using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;

namespace Alexandria.Replication.Sites;

/// <summary>
/// I-10: whether an instance has gone back, judged from what it is told of the streams of its own
/// site. Its peer has received more of the stream it writes under than it has written, which the
/// sequence alone shows; or it holds another change at the sequence it is told of, which only two
/// identifiers show: nothing is concluded of that where no identifier is given, nor where the
/// instance holds no change at that sequence (decision 96). It holds one where its log has the row, and
/// at the stream's log start, whose identifier it keeps though the row was pruned (K-1, decision 122):
/// every comparison of I-10 asks both (<see cref="HeldAt"/>). Of a stream of its own site that it does
/// not write under, a load's included, only the peer's current incarnation is heard, as this site
/// knows that incarnation once what the message says of incarnations is merged: an older instance
/// of the peer may hold what a lost instance of this site wrote after it went back, and would
/// otherwise stop every instance that replaces it (decision 97). Such an instance is asked for
/// nothing of that stream, and nothing of it is admitted from one, until the peer's current
/// incarnation has reported since the load, nor while less is held than that report gave; what an
/// older one shows has parted is reported by an alert (decision 98). The caller holds the exclusion
/// that allocates sequences, and has read the counter under it after the report arrived, so the
/// head it judges against counts every change the peer can have received.
/// </summary>
internal static class GoneBackCheck
{
    /// <summary>
    /// Whether a report of how far the peer has received the streams of this site, sent by the instance
    /// of <paramref name="peer"/> that writes under <paramref name="sender"/>, shows that this instance
    /// has gone back; and what else it shows of the sender (decision 98): whether the sender is the
    /// peer's current incarnation as this site knows it once the report is merged, or an instance it
    /// knows to be an older one; and, where it is an older one, the streams of this site that instance
    /// holds other changes of, each at the sequence it told of. A stream whose incarnation the sender does not
    /// know, which its report gives in <paramref name="unknown"/> (I-5), is compared as any other: that the
    /// sender holds no row of this site says nothing of what it has received (decision 154). Of two changes at
    /// one sequence nothing waits for another report (I-10; C-164).
    /// </summary>
    public static async Task<Verdict> Judge(
        ISiteReader reader,
        SiteCounter? counter,
        SiteId self,
        SiteId? peer,
        IncarnationId? sender,
        IReadOnlyList<ReportedIncarnation> reported,
        IReadOnlyList<ReceivedStream> unknown,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reported);
        ArgumentNullException.ThrowIfNull(unknown);
        var fromCurrent = await FromPeersCurrent(reader, peer, sender, reported, cancellationToken);
        var fromOlder = !fromCurrent && await KnownAsOlder(reader, peer, sender, cancellationToken);
        var olderWithoutRow = await OlderWithoutRow(reader, peer, sender, reported, cancellationToken);
        var parted = new List<(OriginStream, Sequence)>();
        var told = reported.Select(r => (r.Stream, r.Head, r.HeadChangeId)).Concat(unknown.Select(u => (u.Stream, u.Head, u.HeadChangeId)));
        foreach (var (stream, head, change) in told.Where(t => t.Stream.Site == self))
        {
            if (!await Differs(reader, counter, stream, head, change, cancellationToken))
            {
                continue;
            }

            if (counter?.Stream == stream || fromCurrent)
            {
                return new Verdict(true, fromCurrent, fromOlder, []) { OlderWithoutRow = olderWithoutRow };
            }

            if (fromOlder)
            {
                parted.Add((stream, head));
            }
        }

        return new Verdict(false, fromCurrent, fromOlder, parted) { OlderWithoutRow = olderWithoutRow };
    }

    /// <summary>
    /// What the comparison found: whether this instance has gone back; whether the sender is the
    /// peer's current incarnation, or one this site knows to be older; and the streams such an older
    /// one told of that have parted, each with the sequence told (I-10, decisions 97 and 98).
    /// </summary>
    public sealed record Verdict(bool GoneBack, bool FromCurrent, bool FromOlder, IReadOnlyList<(OriginStream Stream, Sequence At)> Parted)
    {
        /// <summary>
        /// At a site that does not hold the peer's <c>Site</c> row: whether what was kept until the row arrives
        /// shows the sender to be an older instance (<see cref="GoneBackCheck.OlderWithoutRow"/>); null where the
        /// row is held or no sender is named. It says no more than whether the peer is out of reach.
        /// </summary>
        public bool? OlderWithoutRow { get; init; }
    }

    /// <summary>
    /// Whether the peer, telling of <paramref name="stream"/> at <paramref name="at"/>, and naming
    /// the change there as <paramref name="named"/> where it can, shows that this instance does not
    /// hold what it holds: beyond its head where the stream is the one it writes under, by the sequence
    /// alone, or another change held at that sequence. A row above what this instance has received of the
    /// stream, as only a forged change stands, is none that it holds there. Who says it is for the caller to
    /// judge.
    /// </summary>
    public static async Task<bool> Differs(
        ISiteReader reader, SiteCounter? counter, OriginStream stream, Sequence at, ChangeId? named, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (at <= Sequence.Zero)
        {
            return false;
        }

        if (counter?.Stream == stream && at > counter.Head)
        {
            return true;
        }

        return named is { } id
            && (counter?.Stream == stream || (await reader.Cursor(stream, cancellationToken))?.ReceivedSequence >= at)
            && await HeldAt(reader, new Coordinates(stream.Site, stream.Incarnation, at), cancellationToken) is { } held
            && held != id;
    }

    /// <summary>
    /// The change this site holds at <paramref name="at"/>, as I-10 has it hold one: by its row, or at the
    /// stream's log start, which keeps the identifier of the last change pruned, or of the one a seed's
    /// starting cursor named (K-1). None anywhere else, nor where the seed named none: neither is evidence.
    /// The admission of a received change does not ask this: it reads the rows alone (D-7).
    /// </summary>
    public static async Task<ChangeId?> HeldAt(ISiteReader reader, Coordinates at, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (await reader.ChangeAt(at, cancellationToken) is { } row)
        {
            return row.Id;
        }

        return await reader.LogStart(at.Stream, cancellationToken) is { } start && start.Sequence == at.Sequence ? start.ChangeId : null;
    }

    /// <summary>
    /// Whether a message of the peer, naming <paramref name="stream"/> at <paramref name="at"/> and the
    /// change there as <paramref name="named"/>, shows that this instance has gone back: of the stream
    /// it writes under, whichever instance of the peer sends it; of another stream of its own site,
    /// only where the sender is the peer's current incarnation as this site knows it, the message
    /// saying nothing of incarnations.
    /// </summary>
    public static async Task<bool> ShownOf(
        ISiteReader reader,
        SiteCounter? counter,
        SiteId peer,
        IncarnationId? sender,
        OriginStream stream,
        Sequence at,
        ChangeId? named,
        CancellationToken cancellationToken) =>
        await Differs(reader, counter, stream, at, named, cancellationToken)
        && (counter?.Stream == stream || await FromPeersCurrent(reader, peer, sender, [], cancellationToken));

    /// <summary>
    /// Whether <paramref name="sender"/> is the current incarnation of <paramref name="peer"/> as this
    /// site knows it once <paramref name="reported"/> is merged (I-5), judged without merging it, since
    /// the comparison comes before anything else of the exchange is merged. A site that does not hold
    /// the peer's row knows no incarnation of it (I-5): what exchanges have said of them is kept until
    /// the row arrives, and shows nothing until then. A message that names no sender, as an older
    /// build's, is from none. Neither is evidence of a stream this instance does not write under.
    /// </summary>
    public static async Task<bool> FromPeersCurrent(
        ISiteReader reader, SiteId? peer, IncarnationId? sender, IReadOnlyList<ReportedIncarnation> reported, CancellationToken cancellationToken)
    {
        if (peer is not { } site || sender is not { } incarnation
            || await reader.Find<SiteRow>(new EntityId(site.Value), cancellationToken) is not { } row)
        {
            return false;
        }

        // Only which incarnations are retired counts here, not their fences.
        var (incoming, retired) = IncarnationMerge.Incoming([.. reported.Where(r => r.Site == site)]);
        var outcome = IncarnationUpdate.Evaluate(
            new IncarnationCandidate(row.CurrentIncarnation, row.CurrentIncarnationHlc),
            row.RetiredIncarnations,
            incoming,
            retired,
            _ => Sequence.Zero);
        return outcome.Shown.Incarnation == incarnation && !outcome.Retired.ContainsKey(incarnation);
    }

    /// <summary>
    /// Whether <paramref name="sender"/> is an instance this site knows to be an older one of
    /// <paramref name="peer"/> (decision 98): it holds the peer's row, and the sender is not the
    /// peer's current incarnation once its report is merged. A message that names no sender is from
    /// none, and a site that does not hold the peer's row knows none of its incarnations.
    /// </summary>
    public static async Task<bool> FromPeersOlder(
        ISiteReader reader, SiteId? peer, IncarnationId? sender, IReadOnlyList<ReportedIncarnation> reported, CancellationToken cancellationToken) =>
        !await FromPeersCurrent(reader, peer, sender, reported, cancellationToken) && await KnownAsOlder(reader, peer, sender, cancellationToken);

    private static async Task<bool> KnownAsOlder(ISiteReader reader, SiteId? peer, IncarnationId? sender, CancellationToken cancellationToken) =>
        peer is { } site && sender is not null && await reader.Find<SiteRow>(new EntityId(site.Value), cancellationToken) is not null;

    /// <summary>
    /// At a site that does not hold the <c>Site</c> row of <paramref name="peer"/> (I-6, I-7, K-1; decisions 148 and
    /// 150): whether <paramref name="sender"/> is an older instance of it by what answers and requests have said of
    /// its incarnations, which is kept until the row arrives, merged in the order it came with
    /// <paramref name="reported"/> as the last of it (I-5). Asked for two things alone: what such an instance has
    /// pruned stops no restore, and its answer leaves the peer out of reach. To everything else no instance is known
    /// there to be older. Null where the row is held, where no sender is named, and where nothing said so far names
    /// any incarnation of the peer.
    /// </summary>
    public static async Task<bool?> OlderWithoutRow(
        ISiteReader reader, SiteId? peer, IncarnationId? sender, IReadOnlyList<ReportedIncarnation> reported, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(reported);
        if (peer is not { } site || sender is not { } incarnation
            || await reader.Find<SiteRow>(new EntityId(site.Value), cancellationToken) is not null)
        {
            return null;
        }

        var kept = (await reader.PendingIncarnations(cancellationToken)).Where(p => p.Site == site).OrderBy(p => p.Number).Select(IncarnationMerge.Reported);
        IncarnationCandidate? current = null;
        var retired = ValueMap<IncarnationId, Sequence>.Empty;
        foreach (var report in kept.Append([.. reported.Where(r => r.Site == site)]))
        {
            // Only which incarnations are retired counts here, not their fences.
            var (incoming, incomingRetired) = IncarnationMerge.Incoming(report);
            if (current is null && incoming is null)
            {
                retired = new ValueMap<IncarnationId, Sequence>(retired.Concat(incomingRetired).DistinctBy(r => r.Key));
                continue;
            }

            var outcome = IncarnationUpdate.Evaluate(current, retired, incoming, incomingRetired, _ => Sequence.Zero);
            (current, retired) = (outcome.ShownIsCurrent ? outcome.Shown : null, outcome.Retired);
        }

        return current is { } shown || retired.Count != 0
            ? retired.ContainsKey(incarnation) || (current is { } c && c.Incarnation != incarnation)
            : null;
    }

    /// <summary>
    /// I-7, for the pruned-history check of a restore: whether <paramref name="sender"/> is an older instance of the peer, by the
    /// peer's row (<see cref="FromPeersOlder"/>) or, where that is not held, by what is kept until it arrives
    /// (<see cref="OlderWithoutRow"/>).
    /// </summary>
    public static async Task<bool> OlderToARestore(
        ISiteReader reader, SiteId? peer, IncarnationId? sender, IReadOnlyList<ReportedIncarnation> reported, CancellationToken cancellationToken) =>
        await OlderWithoutRow(reader, peer, sender, reported, cancellationToken) ?? await FromPeersOlder(reader, peer, sender, reported, cancellationToken);

    /// <summary>
    /// I-10 (decision 98): whether this instance asks nothing of <paramref name="sender"/>, and admits
    /// nothing from it, of <paramref name="stream"/>: a stream of its own site that it does not write
    /// under, the sender an instance it knows to be an older one of its peer, and either no report of
    /// the peer's current incarnation heard since the load, by the incarnation it knows as current now,
    /// or less of the stream received here than that report gave.
    /// </summary>
    public static async Task<bool> Withheld(
        ISiteReader reader,
        SiteCounter? counter,
        SiteId self,
        SiteId? peer,
        IncarnationId? sender,
        IReadOnlyList<ReportedIncarnation> reported,
        OriginStream stream,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (stream.Site != self || counter?.Stream == stream || !await FromPeersOlder(reader, peer, sender, reported, cancellationToken))
        {
            return false;
        }

        var state = await reader.State(cancellationToken);
        if (!await ReportCounts(reader, state, self, cancellationToken))
        {
            return true;
        }

        var received = (await reader.Cursor(stream, cancellationToken))?.ReceivedSequence ?? Sequence.Zero;
        return received < state!.PeerReportedHeads.GetValueOrDefault(stream, Sequence.Zero);
    }

    /// <summary>
    /// Of <paramref name="streams"/>, those this instance would ask of <paramref name="sender"/>, by
    /// <see cref="Withheld"/>: what an older instance of the peer has pruned of a stream it is not
    /// asked for is no pruned history, since the peer's current incarnation may serve it (decision 100).
    /// </summary>
    public static async Task<IReadOnlyList<OriginStream>> Asked(
        ISiteReader reader,
        SiteCounter? counter,
        SiteId self,
        SiteId? peer,
        IncarnationId? sender,
        IReadOnlyList<ReportedIncarnation> reported,
        IReadOnlyList<OriginStream> streams,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(streams);
        var asked = new List<OriginStream>(streams.Count);
        foreach (var stream in streams)
        {
            if (!await Withheld(reader, counter, self, peer, sender, reported, stream, cancellationToken))
            {
                asked.Add(stream);
            }
        }

        return asked;
    }

    /// <summary>
    /// Whether the report kept on the state counts (decision 98): one was heard since the load, and
    /// the incarnation that gave it is still the current one of the site it belongs to, as this site
    /// knows it, so that a newer incarnation of the peer has to report for itself.
    /// </summary>
    public static async Task<bool> ReportCounts(ISiteReader reader, SiteStateRow? state, SiteId self, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return ReportsPeer(await reader.Sites(cancellationToken), state, self) is not null;
    }

    /// <summary>The site whose current incarnation, as <paramref name="sites"/> hold it, gave the report kept on the state; null where the report does not count (<see cref="ReportCounts"/>).</summary>
    public static SiteId? ReportsPeer(IEnumerable<SiteRow> sites, SiteStateRow? state, SiteId self) =>
        state?.PeerReportedBy is { } by ? sites.FirstOrDefault(s => s.Id != self && s.IsCurrent(by))?.Id : null;

    /// <summary>
    /// I-7 (decision 106): the changes the current incarnation of <paramref name="exporter"/>, as this
    /// site knows it, last named as waiting for a missing dependency there; none where the kept report
    /// is another's, so that a newer incarnation of the exporter has to name them itself.
    /// </summary>
    public static async Task<IReadOnlySet<WaitingChange>> NamedWaitingBy(ISiteReader reader, SiteStateRow state, SiteId? exporter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(state);
        return state.PeerReportedBy is { } by
            && (await reader.Sites(cancellationToken)).Any(s => s.Id == exporter && s.IsCurrent(by))
            ? state.PeerReportedWaiting.ToHashSet()
            : new HashSet<WaitingChange>();
    }

    /// <summary>
    /// The state with what a message of the peer was found to be (decision 98): a report of the peer's
    /// current incarnation is kept, with whose it is, and the peer is in reach again; an answer of an
    /// instance known to be older leaves the peer out of reach until the current one reports. With
    /// the report are kept the changes it names as waiting for a missing dependency at the peer, of
    /// every stream it tells of, those of an incarnation the peer does not know included (decision 106); and
    /// of the heads it gives of this site's streams, those of such an incarnation are kept with the others
    /// and marked (decision 154). Where the peer's row is not held no report is the current incarnation's, and
    /// the last answer decides whether the peer is out of reach (decision 148).
    /// </summary>
    public static SiteStateRow Heard(
        SiteStateRow state,
        SiteId self,
        IncarnationId? sender,
        Verdict verdict,
        IReadOnlyList<ReportedIncarnation> reported,
        IReadOnlyList<ReceivedStream> unknown)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(verdict);
        ArgumentNullException.ThrowIfNull(reported);
        ArgumentNullException.ThrowIfNull(unknown);
        if (verdict.FromCurrent)
        {
            var heads = new Dictionary<OriginStream, Sequence>();
            foreach (var report in reported.Where(r => r.Site == self))
            {
                heads[report.Stream] = heads.TryGetValue(report.Stream, out var known) && known > report.Head ? known : report.Head;
            }

            var notKnown = unknown.Where(u => u.Stream.Site == self && !heads.ContainsKey(u.Stream)).ToList();
            foreach (var told in notKnown)
            {
                heads[told.Stream] = told.Head;
            }

            var waiting = reported.SelectMany(r => r.Waiting.Select(w => At(r.Stream, w)))
                .Concat(unknown.SelectMany(u => u.Waiting.Select(w => At(u.Stream, w))));
            return state with
            {
                PeerReportedBy = sender,
                PeerReportedHeads = new ValueMap<OriginStream, Sequence>(heads),
                PeerReportedWaiting = new ValueList<WaitingChange>(waiting.OrderBy(w => w.Coordinates)),
                PeerReportedUnknown = new ValueSet<OriginStream>(notKnown.Select(u => u.Stream)),
                OlderPeerAnswered = false,
            };
        }

        return state with { OlderPeerAnswered = verdict.FromOlder || (verdict.OlderWithoutRow ?? state.OlderPeerAnswered) };

        static WaitingChange At(OriginStream stream, NamedChange named) =>
            new(new Coordinates(stream.Site, stream.Incarnation, named.Sequence), named.Id);
    }

    /// <summary>
    /// The state with a stream an older instance of <paramref name="peer"/> told of, in an exchange,
    /// as parted (I-10, decision 98): one for each stream, at the lowest sequence told.
    /// </summary>
    public static SiteStateRow Parted(SiteStateRow state, SiteId peer, OriginStream stream, Sequence at)
    {
        ArgumentNullException.ThrowIfNull(state);
        var held = state.PartedStreams.FirstOrDefault(p => p.Stream == stream);
        if (held is not null && held.Sequence <= at)
        {
            return state;
        }

        return state with
        {
            PartedStreams = new ValueList<PartedStream>(state.PartedStreams.Where(p => p.Stream != stream).Append(new PartedStream(peer, stream, at)).OrderBy(p => p.Stream)),
        };
    }

    /// <summary>
    /// Writes what an exchange heard from the peer (decision 98): the report or the answer of
    /// <see cref="Heard"/>, and every stream an older instance told of as parted. Flushed, so that
    /// what the exchange reads of the state later sees it.
    /// </summary>
    public static async Task Record(
        ISiteWriter writer,
        SiteId self,
        SiteId peer,
        IncarnationId? sender,
        Verdict verdict,
        IReadOnlyList<ReportedIncarnation> reported,
        IReadOnlyList<ReceivedStream> unknown,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(verdict);
        if (await writer.State(cancellationToken) is not { } state)
        {
            return;
        }

        var next = Heard(state, self, sender, verdict, reported, unknown);
        foreach (var (stream, at) in verdict.Parted)
        {
            next = Parted(next, peer, stream, at);
        }

        if (next != state)
        {
            await writer.Put(next, cancellationToken);
            await writer.Flush(cancellationToken);
        }
    }

    /// <summary>
    /// I-10, I-2 (decision 104): what an older instance of the peer alone has received of a retired
    /// stream of this site and cannot offer. Where the sender, known to be an older instance, reports
    /// that it has received more of a stream whose incarnation it does not know (I-5) than the fence
    /// this site holds of it once the exchange is merged, the alert of a parted stream names the peer,
    /// the stream and the first sequence above the fence; nothing above the fence is admitted, as
    /// ever. Not before the peer's current incarnation has reported since the load, since the fence
    /// may still rise with that report; a showing made before it is not kept. An older instance that
    /// knows the incarnation reports it among the incarnations it knows, retired with the fence it
    /// raised to what it has received (I-3), which the merge takes, and is not read here. Another change
    /// held at the sequence told waits for nothing: <see cref="Judge"/> finds it.
    /// </summary>
    public static async Task RecordAboveFence(
        ISiteWriter writer, SiteId self, SiteId peer, Verdict verdict, IReadOnlyList<ReceivedStream> unknown, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(verdict);
        ArgumentNullException.ThrowIfNull(unknown);
        if (!verdict.FromOlder || !unknown.Any(u => u.Stream.Site == self))
        {
            return;
        }

        await writer.Flush(cancellationToken);
        if (await writer.State(cancellationToken) is not { } state
            || !await ReportCounts(writer, state, self, cancellationToken)
            || (await writer.Sites(cancellationToken)).FirstOrDefault(s => s.Id == self) is not { } own)
        {
            return;
        }

        var next = state;
        foreach (var report in unknown.Where(u => u.Stream.Site == self))
        {
            if (own.RetiredIncarnations.TryGetValue(report.Stream.Incarnation, out var fence) && report.Head > fence)
            {
                next = Parted(next, peer, report.Stream, new Sequence(fence.Value + 1));
            }
        }

        if (next != state)
        {
            await writer.Put(next, cancellationToken);
            await writer.Flush(cancellationToken);
        }
    }

    /// <summary>
    /// Stops this instance for good (I-10), as <see cref="Stopped"/> says. Nothing else is changed.
    /// </summary>
    public static async Task Stop(ISiteWriter writer, SiteId peer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (await writer.State(cancellationToken) is { } state)
        {
            await writer.Put(await Stopped(writer, state, peer, cancellationToken), cancellationToken);
        }
    }

    /// <summary>
    /// The state of an instance that stops for good (I-10), for the caller to write: it says that the
    /// instance has gone back, and names the peer that showed it. With it ends the alert of a refusal, as
    /// not registered or as deregistered, on the peers' rows, written here, or on the state (K-4, decision
    /// 143): whichever instance of the peer showed it and whichever side asked, since no registration helps
    /// this instance any more. The fence of a refusal as deregistered stands. Every stop goes through here.
    /// </summary>
    public static async Task<SiteStateRow> Stopped(ISiteWriter writer, SiteStateRow state, SiteId? peer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(state);
        foreach (var row in (await writer.Peers(cancellationToken)).Where(p => p.LastError is PeerError.NotRegistered or PeerError.Deregistered))
        {
            await writer.Put(row with { LastError = null }, cancellationToken);
        }

        return state with { GoneBack = true, GoneBackPeer = peer, LastAnsweredDeregisteredWithoutPeerRow = false };
    }
}
