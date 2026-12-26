using System.Collections.Immutable;
using Alexandria.Core;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Apply;

/// <summary>
/// What one judging of the buffer has yet to do (D-5, X-4): the changes whose turn has not come, in the order a
/// pull takes them, and for each stream the lowest HLC that the skew check has held at its turn, with which it holds
/// what follows in the stream though the clock moves. A judging that releases a purge is several transactions, and each
/// takes this from the one before it, so that it goes on from there and gives no change a second turn. It is no
/// row: where the site stops in between, the next exchange judges what still waits.
/// </summary>
internal sealed record BufferTurns(IReadOnlyList<ChangeId> Remaining, ImmutableDictionary<OriginStream, Hlc> HeldForSkew)
{
    /// <summary>No turn to take, and nothing held.</summary>
    public static BufferTurns None { get; } = new([], ImmutableDictionary<OriginStream, Hlc>.Empty);

    public bool AreOver => Remaining.Count == 0;

    /// <summary>The turns of the changes given, which come in the order of the buffer.</summary>
    public static BufferTurns Of(IEnumerable<BufferedChangeRow> entries) =>
        None with { Remaining = [.. (entries ?? throw new ArgumentNullException(nameof(entries))).Select(e => e.ChangeId)] };
}
