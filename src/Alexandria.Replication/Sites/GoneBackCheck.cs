using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;

namespace Alexandria.Replication.Sites;

/// <summary>
/// I-10: whether an instance has gone back, judged from what it is told of the streams of its own
/// site. Its peer has received more of the stream it writes under than it has written, which the
/// sequence alone shows; or it holds another change at the sequence it is told of, which only two
/// identifiers show: nothing is concluded of that where no identifier is given, nor where the
/// instance holds no row at that sequence (decision 96). The caller holds the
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
    /// alone, or another change in its log at that sequence.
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
