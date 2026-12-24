namespace Alexandria.Core.Storage;

/// <summary>
/// One end of a chunk's location: the page (from 1; null where the format has none), the block, and the
/// offset in that block's text, counted in UTF-16 code units from 0. A block's identifier is derived from
/// the structure of the source and holds no word of it.
/// </summary>
public sealed record ChunkPoint(int? Page, string Block, int Offset);

/// <summary>
/// Where a chunk stands in its source: where it starts, and the first position after it, under a version
/// of the scheme by which blocks are identified. Stored as one JSON value.
/// </summary>
public sealed record ChunkLocation(int LocationSchemeVersion, ChunkPoint Start, ChunkPoint End);

/// <summary>
/// Everything a chunk holds (decision 109): its text, its heading trail with the outermost first, its
/// location, and its count of tokens, which follows from the text and the configuration.
/// </summary>
public sealed record ChunkContent(string Text, ValueList<string> Heading, ChunkLocation Location, int TokenCount)
{
    /// <summary>
    /// The chunk that a bare text stands for: under no heading, in the scheme 0 that names no block, from
    /// the text's start to its end, its tokens not counted.
    /// </summary>
    public static ChunkContent OfText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new ChunkContent(
            text,
            ValueList<string>.Empty,
            new ChunkLocation(0, new ChunkPoint(null, string.Empty, 0), new ChunkPoint(null, string.Empty, text.Length)),
            0);
    }

    /// <summary>
    /// Whether a chunk has everything the data model gives it, in the form it gives, whoever made it: this
    /// site or a peer. A page is counted from 1, because the output hash writes 0 for none, and so gives a
    /// chunk with page 0 the hash of the one with no page. The hash does not cover the count of tokens, so
    /// here it is held only to be no negative number.
    /// </summary>
    public static bool IsWhole(ChunkContent? chunk) =>
        chunk is { Text: not null, Heading: not null, Location: { LocationSchemeVersion: >= 0 } location, TokenCount: >= 0 }
        && chunk.Heading.All(h => h is not null)
        && IsWhole(location.Start)
        && IsWhole(location.End);

    private static bool IsWhole(ChunkPoint? point) => point is { Page: null or >= 1, Block: not null, Offset: >= 0 };
}
