using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;

namespace Alexandria.Replication.Sites;

/// <summary>
/// K-1: the word on pruning that a site keeps of its peer, from which the alert of pruned history is judged: the last
/// report or answer, with the instance that gave it, and beside it from where older instances of the peer serve the
/// stream that each writes under, where this site has not received every change below that. It lies on the peer's row
/// or, for a peer that this site never registered, on the state
/// (<see cref="SiteStateRow.LastReportedIncarnationsWithoutPeerRow"/>), and is the same in both.
/// <para>
/// What is kept is decided by what the site has received, and never by what it needs, since a fence may rise later and
/// the need with it; the need is judged when the alert is (I-7; decision 168). It acknowledges nothing, holds no
/// retention and stops no restore.
/// </para>
/// </summary>
internal sealed record PeerWord(PeerReport Last, ValueMap<IncarnationId, Sequence> OlderInstancesServeFrom)
{
    public static PeerWord None { get; } = new(PeerReport.None, ValueMap<IncarnationId, Sequence>.Empty);

    public static PeerWord Of(ReplicationPeerRow row) => new(row.LastReportedIncarnations, row.OlderInstancesServeFrom);

    public static PeerWord Of(UnregisteredPeerReport? kept) => kept is null ? None : new(kept.Last, kept.OlderInstancesServeFrom);

    /// <summary>
    /// Keeps what a message of <paramref name="peer"/> in an exchange says, whichever side asked, once what it says of
    /// incarnations is merged. <paramref name="reporter"/> is the incarnation the sending instance writes under, as its
    /// message names it; a message that names none is credited to none, and nothing of it is kept.
    /// </summary>
    public static async Task Keep(
        ISiteWriter writer, SiteId peer, IncarnationId? reporter, IReadOnlyList<ReportedIncarnation> reported, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(reported);
        await writer.Flush(cancellationToken);
        var site = await writer.Find<SiteRow>(new EntityId(peer.Value), cancellationToken);
        await Change(
            writer,
            peer,
            async word => (reporter is { } giver ? word.Saying(peer, site, giver, new ValueList<PeerIncarnation>(reported.Select(i => i.ToKept()))) : word)
                .NotYetReceived(peer, await ReceivedOf(writer, cancellationToken)),
            cancellationToken);
    }

    /// <summary>
    /// The word as a registration again leaves it (K-4): what older instances said of their own streams, and of the last
    /// report nothing but what its giver said of the stream it writes under, where this site has not received all that
    /// lies below it, and where that giver is known by now as an older instance, among whose words it goes, or may be one,
    /// the peer's <c>Site</c> row not being held, when it stays where it was until the next report (decisions 165 and 168).
    /// </summary>
    public static async Task<PeerWord> RegisteredAgain(ISiteReader reader, ReplicationPeerRow deregistered, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(deregistered);
        var peer = deregistered.Site;
        var site = await reader.Find<SiteRow>(new EntityId(peer.Value), cancellationToken);
        var received = await ReceivedOf(reader, cancellationToken);
        var word = Of(deregistered);
        if (site is not null)
        {
            return (word.MovedFromTheReport(peer, site) with { Last = PeerReport.None }).NotYetReceived(peer, received);
        }

        return word with
        {
            Last = word.Last is { GivenBy: { } giver } && word.Last.OfItsOwnStream(peer) is { Lowest: { } from } own && IsAbove(from, received(peer, giver))
                ? new PeerReport(giver, new ValueList<PeerIncarnation>([own]))
                : PeerReport.None,
        };
    }

    /// <summary>
    /// The <c>Site</c> row of <paramref name="peer"/> has arrived, and what was kept of its incarnations is merged into it
    /// (K-1, I-5; decision 162). What the row shows to come from an older instance of the peer is dropped, but for what
    /// that instance said of the stream it writes under, which is kept as an older instance's: its report; its
    /// acknowledgement, with who reported and who recorded it; and the pull it answered, with the heads. Where the
    /// acknowledgement is an older instance's the last pull counts no more for retention, whoever answered it, since the
    /// rule versions beside it may have come with that acknowledgement (X-3). A refusal by the peer names no sender, and
    /// stays, and so do the rule versions.
    /// </summary>
    public static async Task RowArrived(ISiteWriter writer, SiteRow site, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(site);
        await writer.Flush(cancellationToken);
        var received = await ReceivedOf(writer, cancellationToken);
        await Change(
            writer,
            site.Id,
            word => Task.FromResult(word.Last.GivenBy is { } giver && !site.IsCurrent(giver)
                ? (word.MovedFromTheReport(site.Id, site) with { Last = PeerReport.None }).NotYetReceived(site.Id, received)
                : word),
            cancellationToken);
        if ((await writer.Peers(cancellationToken)).FirstOrDefault(p => p.Site == site.Id) is not { } row)
        {
            return;
        }

        var next = row;
        if (row.WatermarksReportedBy is { } acknowledged && !site.IsCurrent(acknowledged))
        {
            next = next with
            {
                LastReportedWatermarks = ValueMap<OriginStream, Sequence>.Empty,
                WatermarksReportedBy = null,
                WatermarksRecordedUnder = null,
                LastSuccessIncarnation = null,
            };
        }

        if (row.LastSuccessAnsweredBy is { } answered && !site.IsCurrent(answered))
        {
            next = next with
            {
                LastSuccessAt = null,
                LastSuccessRunTime = null,
                LastSuccessIncarnation = null,
                LastSuccessAnsweredBy = null,
                LastReportedHeads = ValueMap<OriginStream, Sequence>.Empty,
            };
        }

        if (next != row)
        {
            await writer.Put(next, cancellationToken);
            await writer.Flush(cancellationToken);
        }
    }

    /// <summary>
    /// Whether the site needs changes of the peer's that the peer has pruned, by this word, judged now (I-7): against what the
    /// site holds and the fences it knows. Of a retired incarnation's stream it needs nothing above the fence its rows hold,
    /// whatever head the report gives, since a change above it is rejected (I-2, I-7; decision 84), and the need begins when
    /// that fence rises. Of an older instance's word the fence alone says how far the site needs the stream, and it knows none
    /// of an incarnation it does not know as retired.
    /// </summary>
    public bool ShowsPrunedHistory(
        SiteId peer, OriginStream? own, IReadOnlyDictionary<OriginStream, Sequence> received, IReadOnlyDictionary<OriginStream, Sequence> fences) =>
        Last.Incarnations.Any(i =>
            i.Stream != own
            && PrunedHistoryCheck.CannotServe(
                fences.TryGetValue(i.Stream, out var fence) && fence < i.Head ? fence : i.Head, i.Lowest, received.GetValueOrDefault(i.Stream, Sequence.Zero)))
        || OlderInstancesServeFrom.Any(e =>
            new OriginStream(peer, e.Key) is var stream
            && fences.TryGetValue(stream, out var fence)
            && PrunedHistoryCheck.CannotServe(fence, e.Value, received.GetValueOrDefault(stream, Sequence.Zero)));

    /// <summary>
    /// What is kept once <paramref name="giver"/> has reported <paramref name="reported"/>. The report of the peer's current
    /// incarnation replaces the last one, and what an instance before it said there of its own stream goes to what is kept of
    /// older instances; of a peer whose row is not held, whose incarnations are not known, the last report replaces whatever
    /// was kept. Of an older instance's report only what it says of its own stream is kept, in the place of what it said
    /// before, here and in the last report where that is still its own. A report that does not say from where its giver serves
    /// that stream is no later word on it, and leaves the word before it.
    /// </summary>
    private PeerWord Saying(SiteId peer, SiteRow? site, IncarnationId giver, ValueList<PeerIncarnation> reported)
    {
        var said = new PeerReport(giver, reported).OfItsOwnStream(peer);
        if (site is null || site.IsCurrent(giver))
        {
            if (said?.Lowest is null && Last.GivenBy == giver && Last.OfItsOwnStream(peer) is { Lowest: not null } before)
            {
                reported = With(reported, said is null ? before : said with { Lowest = before.Lowest });
            }

            return (site is null || Last.GivenBy == giver ? this : MovedFromTheReport(peer, site)) with { Last = new PeerReport(giver, reported) };
        }

        return said is { Lowest: { } from }
            ? new PeerWord(
                Last.GivenBy == giver ? Last with { Incarnations = With(Last.Incarnations, said) } : Last,
                Serving(giver, from))
            : this;
    }

    /// <summary>What the giver of the last report said there of its own stream, kept as an older instance's too, where <paramref name="site"/> shows it to be one.</summary>
    private PeerWord MovedFromTheReport(SiteId peer, SiteRow site) =>
        Last is { GivenBy: { } giver } && !site.IsCurrent(giver) && Last.OfItsOwnStream(peer)?.Lowest is { } from
            ? this with { OlderInstancesServeFrom = Serving(giver, from) }
            : this;

    private ValueMap<IncarnationId, Sequence> Serving(IncarnationId incarnation, Sequence from) =>
        new(OlderInstancesServeFrom.Where(e => e.Key != incarnation).Append(KeyValuePair.Create(incarnation, from)));

    /// <summary>Without what is kept of an older instance below whose word this site has received everything.</summary>
    private PeerWord NotYetReceived(SiteId peer, Func<SiteId, IncarnationId, Sequence> received) =>
        OlderInstancesServeFrom.All(e => IsAbove(e.Value, received(peer, e.Key)))
            ? this
            : this with { OlderInstancesServeFrom = new(OlderInstancesServeFrom.Where(e => IsAbove(e.Value, received(peer, e.Key)))) };

    private static bool IsAbove(Sequence from, Sequence received) => from.Value > received.Value + 1;

    /// <summary>A report with one entry in the place of the one it has of that stream, or after the others where it has none.</summary>
    private static ValueList<PeerIncarnation> With(ValueList<PeerIncarnation> reported, PeerIncarnation entry) =>
        reported.Any(i => i.Stream == entry.Stream)
            ? new(reported.Select(i => i.Stream == entry.Stream ? entry : i))
            : new(reported.Append(entry));

    private static async Task<Func<SiteId, IncarnationId, Sequence>> ReceivedOf(ISiteReader reader, CancellationToken cancellationToken)
    {
        var held = (await reader.Cursors(cancellationToken)).ToDictionary(c => c.Stream, c => c.ReceivedSequence);
        return (site, incarnation) => held.GetValueOrDefault(new OriginStream(site, incarnation), Sequence.Zero);
    }

    /// <summary>Changes the word of a peer where it lies: on its row, or on the state where no row of it is held.</summary>
    private static async Task Change(ISiteWriter writer, SiteId peer, Func<PeerWord, Task<PeerWord>> change, CancellationToken cancellationToken)
    {
        if ((await writer.Peers(cancellationToken)).FirstOrDefault(p => p.Site == peer) is { } row)
        {
            var next = await change(Of(row));
            if (next != Of(row))
            {
                await writer.Put(row with { LastReportedIncarnations = next.Last, OlderInstancesServeFrom = next.OlderInstancesServeFrom }, cancellationToken);
                await writer.Flush(cancellationToken);
            }
        }
        else if (await writer.State(cancellationToken) is { } state)
        {
            // One peer has a place on the state; phase 0 has one other site.
            var held = state.LastReportedIncarnationsWithoutPeerRow is { } kept && kept.Peer == peer ? Of(kept) : None;
            var next = await change(held);
            if (next != held)
            {
                await writer.Put(
                    state with { LastReportedIncarnationsWithoutPeerRow = next == None ? null : new UnregisteredPeerReport(peer, next.Last, next.OlderInstancesServeFrom) },
                    cancellationToken);
                await writer.Flush(cancellationToken);
            }
        }
    }
}
