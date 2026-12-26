using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Alexandria.Core.Storage;

namespace Alexandria.Core;

/// <summary>
/// The output hash of a generation (G-1, G-3, G-8), and what it says without its chunks (ruling
/// Q12). A generation "has at least one chunk" (G-5) exactly when its output hash is not the hash
/// of the empty output. Every site holds the generation row, so every site decides it the same way,
/// whatever chunks it keeps (G-6), and nothing that is a count is replicated (R-6).
/// </summary>
public static class GenerationOutput
{
    private static readonly UTF8Encoding s_strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// The output hash of a generation with no chunks: the SHA-256 of the empty byte sequence. This
    /// commits the encoding of the output hash to hash an empty chunk list as zero bytes; an encoding
    /// that framed an empty list in any way would break G-5 at every site.
    /// </summary>
    public static ContentHash EmptyOutputHash { get; } =
        ContentHash.Parse("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");

    public static bool HasChunks(ContentHash outputHash) => outputHash != EmptyOutputHash;

    /// <summary>
    /// Whether the chunks may be stored under a row that records <paramref name="outputHash"/> (G-8): each
    /// has the form of G-3, no text in them is one that R-9 refuses, and they give that hash. Asked in that
    /// order, since a null, or a text with half a surrogate pair, has no hash.
    /// </summary>
    public static bool IsOf(ContentHash outputHash, IReadOnlyList<ChunkContent?> chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        return chunks.All(ChunkContent.IsWhole) && !chunks.Any(c => RefusedText.IsIn(c!)) && OfChunks(chunks!) == outputHash;
    }

    /// <summary>
    /// The full SHA-256 of a generation's chunks, in the bytes the data model gives (decision 109): for
    /// each chunk in ordinal order its ordinal, from 0; its text; the number of its headings and each of
    /// them; its location's scheme version; and the page (0 where there is none), the block and the offset
    /// of the location's start and then of its end. An integer is 32 bits, big-endian; a text is strict
    /// UTF-8 after its length in bytes, so that no two different lists give the same bytes. The count of
    /// tokens is left out, since it follows from the text and the configuration. An empty list is zero
    /// bytes, so its hash is <see cref="EmptyOutputHash"/>.
    /// </summary>
    public static ContentHash OfChunks(IEnumerable<ChunkContent> chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var ordinal = 0;
        foreach (var chunk in chunks)
        {
            ArgumentNullException.ThrowIfNull(chunk);
            Append(hash, ordinal++);
            Append(hash, chunk.Text);
            Append(hash, chunk.Heading.Count);
            foreach (var heading in chunk.Heading)
            {
                Append(hash, heading);
            }

            Append(hash, chunk.Location.LocationSchemeVersion);
            Append(hash, chunk.Location.Start);
            Append(hash, chunk.Location.End);
        }

        return ContentHash.FromBytes(hash.GetHashAndReset());
    }

    /// <summary>
    /// The hash of chunks that a database holds, whatever became of them there: null where a null stands in
    /// them or a text is one that R-9 refuses, which have no hash that a site takes.
    /// </summary>
    public static ContentHash? OfHeld(IReadOnlyList<ChunkContent> chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        return chunks.All(c => c is { Text: not null, Heading: not null, Location: { Start.Block: not null, End.Block: not null } }
                && c.Heading.All(h => h is not null) && !RefusedText.IsIn(c))
            ? OfChunks(chunks)
            : null;
    }

    /// <summary>The output hash of the chunks that bare texts stand for (<see cref="ChunkContent.OfText"/>).</summary>
    public static ContentHash Of(IEnumerable<string> texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        return OfChunks(texts.Select(ChunkContent.OfText));
    }

    private static void Append(IncrementalHash hash, ChunkPoint point)
    {
        Append(hash, point.Page ?? 0);
        Append(hash, point.Block);
        Append(hash, point.Offset);
    }

    private static void Append(IncrementalHash hash, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var encoded = s_strictUtf8.GetBytes(text);
        Append(hash, encoded.Length);
        hash.AppendData(encoded);
    }

    private static void Append(IncrementalHash hash, int number)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, number);
        hash.AppendData(bytes);
    }
}
