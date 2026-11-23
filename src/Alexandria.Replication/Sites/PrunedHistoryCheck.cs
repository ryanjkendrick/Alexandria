using Alexandria.Core;
using Alexandria.Replication.Protocol;

namespace Alexandria.Replication.Sites;

/// <summary>
/// Restore step 3, the pruned-history check, for what phase 0 has: each side of an exchange or of
/// the incarnation call reports, for every stream it holds, the lowest sequence from which it can
/// serve it: its first change row of the stream, or the sequence after what it holds where it
/// holds no row of it, as a seeded site holds a stream from its seed's starting cursor and no log
/// below it. A site that holds a stream to some sequence needs the changes after it; a peer that
/// holds more of the stream but can serve only from higher up cannot make the site coherent, and
/// a replay from it would apply changes across a gap. P0-16 extends the same report to pruning.
/// </summary>
internal static class PrunedHistoryCheck
{
    /// <summary>
    /// Whether a peer that holds a stream to <paramref name="head"/> and can serve it from
    /// <paramref name="lowest"/> cannot serve this site, which holds it to <paramref name="held"/>,
    /// the changes it needs. A report that says nothing of the lowest sequence is taken as serving all.
    /// </summary>
    public static bool CannotServe(Sequence head, Sequence? lowest, Sequence held) =>
        head > held && lowest is { } from && from.Value > held.Value + 1;

    /// <summary>
    /// The streams a peer's report cannot serve this site from where it holds them, by the received
    /// cursors it keeps; never the site's own current stream, which it holds whole.
    /// </summary>
    public static IReadOnlyList<OriginStream> Unservable(
        IEnumerable<ReportedIncarnation> reported, IReadOnlyDictionary<OriginStream, Sequence> held, OriginStream? own) =>
        [.. reported
            .Where(i => i.Stream != own && CannotServe(i.Head, i.Lowest, held.GetValueOrDefault(i.Stream, Sequence.Zero)))
            .Select(i => i.Stream)];
}
