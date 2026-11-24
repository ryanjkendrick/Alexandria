using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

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
    /// The full SHA-256 of a generation's chunks, in ordinal order: for each, its ordinal as a 32-bit
    /// big-endian integer and its text in strict UTF-8 preceded by its length as a 32-bit big-endian
    /// count of bytes, so that no two different chunk lists give the same bytes. Phase 0 has no
    /// location beyond the ordinal. An empty list is zero bytes, so its hash is
    /// <see cref="EmptyOutputHash"/>.
    /// </summary>
    public static ContentHash Of(IEnumerable<string> chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        var bytes = new List<byte>();
        Span<byte> number = stackalloc byte[4];
        var ordinal = 0;
        foreach (var text in chunks)
        {
            ArgumentNullException.ThrowIfNull(text);
            var encoded = s_strictUtf8.GetBytes(text);
            BinaryPrimitives.WriteInt32BigEndian(number, ordinal++);
            bytes.AddRange(number);
            BinaryPrimitives.WriteInt32BigEndian(number, encoded.Length);
            bytes.AddRange(number);
            bytes.AddRange(encoded);
        }

        return ContentHash.FromBytes(SHA256.HashData([.. bytes]));
    }
}
