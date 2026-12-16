using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;

namespace Alexandria.Replication.Sites;

/// <summary>
/// I-10: whether an instance has gone back, judged from what it is told of the streams of its own
/// site. Its peer has received more of the stream it writes under than it has written, or it holds
/// another change at the sequence it is told of. Nothing is concluded where no identifier is given,
/// nor where the instance holds no row at that sequence: neither is evidence. The caller holds the
/// exclusion that allocates sequences, and has read the counter under it after the report arrived,
/// so the head it judges against counts every change the peer can have received.
/// </summary>
internal static class GoneBackCheck
{
    /// <summary>Whether a report of how far the peer has received the streams of this site shows that this instance has gone back.</summary>
    public static async Task<bool> Shown(
        ISiteReader reader, SiteCounter? counter, SiteId self, IEnumerable<ReportedIncarnation> reported, CancellationToken cancellationToken)
    {
        foreach (var report in reported.Where(r => r.Site == self))
        {
            if (report.HeadChangeId is { } named && await Differs(reader, counter, report.Stream, report.Head, named, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="named"/>, given by the peer as the change at <paramref name="at"/> of
    /// <paramref name="stream"/>, is not what this instance holds there: beyond its head where the
    /// stream is the one it writes under, or another change in its log at that sequence.
    /// </summary>
    public static async Task<bool> Differs(
        ISiteReader reader, SiteCounter? counter, OriginStream stream, Sequence at, ChangeId named, CancellationToken cancellationToken)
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

        return await reader.ChangeAt(new Coordinates(stream.Site, stream.Incarnation, at), cancellationToken) is { } held && held.Id != named;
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
