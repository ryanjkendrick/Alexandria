using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;

namespace Alexandria.Replication.Sites;

/// <summary>
/// I-10: whether an instance has gone back, judged from what it is told of the streams of its own
/// site. Its peer has received more of the stream it writes under than it has written, which the
/// sequence alone shows; or it holds another change at the sequence it is told of, which only two
/// identifiers show: nothing is concluded of that where no identifier is given, nor where the
/// instance holds no row at that sequence (decision 96). Of a stream of its own site that it does
/// not write under, a load's included, only the peer's current incarnation is heard, as this site
/// knows that incarnation once what the message says of incarnations is merged: an older instance
/// of the peer may hold what a lost instance of this site wrote after it went back, and would
/// otherwise stop every instance that replaces it (decision 97). The caller holds the exclusion
/// that allocates sequences, and has read the counter under it after the report arrived, so the
/// head it judges against counts every change the peer can have received.
/// </summary>
internal static class GoneBackCheck
{
    /// <summary>
    /// Whether a report of how far the peer has received the streams of this site, sent by the
    /// instance of <paramref name="peer"/> that writes under <paramref name="sender"/>, shows that this
    /// instance has gone back. The report is the one the message gives of every incarnation it
    /// knows, so it also says what the sender is.
    /// </summary>
    public static async Task<bool> Shown(
        ISiteReader reader,
        SiteCounter? counter,
        SiteId self,
        SiteId? peer,
        IncarnationId? sender,
        IReadOnlyList<ReportedIncarnation> reported,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reported);
        bool? fromCurrent = null;
        foreach (var report in reported.Where(r => r.Site == self))
        {
            if (counter?.Stream != report.Stream)
            {
                fromCurrent ??= await FromPeersCurrent(reader, peer, sender, reported, cancellationToken);
                if (fromCurrent == false)
                {
                    continue;
                }
            }

            if (await Differs(reader, counter, report.Stream, report.Head, report.HeadChangeId, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the peer, telling of <paramref name="stream"/> at <paramref name="at"/>, and naming
    /// the change there as <paramref name="named"/> where it can, shows that this instance does not
    /// hold what it holds: beyond its head where the stream is the one it writes under, by the sequence
    /// alone, or another change in its log at that sequence. Who says it is for the caller to judge.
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
            && await reader.ChangeAt(new Coordinates(stream.Site, stream.Incarnation, at), cancellationToken) is { } held
            && held.Id != id;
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
    /// the comparison comes before anything else of the exchange is merged. Where this site holds the
    /// peer's row the report is evaluated against it. Where it holds none yet, it knows the peer's
    /// incarnations from what exchanges have said of them, kept until the row arrives, and from this
    /// report: the row is the first change of the peer's first incarnation, which every later one
    /// adopts above (I-6), so evaluating those reports in the order they came is what the merge will
    /// show. A site that has heard of no incarnation of the peer at all knows none to be current,
    /// and a message that names no sender, as an older build's, is from none: neither is evidence of
    /// a stream this instance does not write under.
    /// </summary>
    public static async Task<bool> FromPeersCurrent(
        ISiteReader reader, SiteId? peer, IncarnationId? sender, IReadOnlyList<ReportedIncarnation> reported, CancellationToken cancellationToken)
    {
        if (peer is not { } site || sender is not { } incarnation)
        {
            return false;
        }

        var reports = new List<IReadOnlyList<ReportedIncarnation>>();
        IncarnationCandidate? shown = null;
        var retired = ValueMap<IncarnationId, Sequence>.Empty;
        if (await reader.Find<SiteRow>(new EntityId(site.Value), cancellationToken) is { } row)
        {
            shown = new IncarnationCandidate(row.CurrentIncarnation, row.CurrentIncarnationHlc);
            retired = row.RetiredIncarnations;
        }
        else
        {
            reports.AddRange((await reader.PendingIncarnations(cancellationToken))
                .Where(p => p.Site == site)
                .OrderBy(p => p.Number)
                .Select(IncarnationMerge.Reported));
        }

        var ofPeer = reported.Where(r => r.Site == site).ToList();
        if (ofPeer.Count != 0)
        {
            reports.Add(ofPeer);
        }

        foreach (var report in reports)
        {
            var (incoming, incomingRetired) = IncarnationMerge.Incoming(report);
            if (shown is null && incoming is null)
            {
                // Only which incarnations are retired counts here, not their fences.
                retired = new ValueMap<IncarnationId, Sequence>(retired.Concat(incomingRetired).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.First().Value));
                continue;
            }

            var outcome = IncarnationUpdate.Evaluate(shown, retired, incoming, incomingRetired, _ => Sequence.Zero);
            shown = outcome.Shown;
            retired = outcome.Retired;
        }

        return shown?.Incarnation == incarnation && !retired.ContainsKey(incarnation);
    }

    /// <summary>
    /// Stops this instance for good (I-10): its state says it has gone back, and names the peer that
    /// showed it. Nothing else is changed.
    /// </summary>
    public static async Task Stop(ISiteWriter writer, SiteId peer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (await writer.State(cancellationToken) is { } state)
        {
            await writer.Put(state with { GoneBack = true, GoneBackPeer = peer }, cancellationToken);
        }
    }
}
