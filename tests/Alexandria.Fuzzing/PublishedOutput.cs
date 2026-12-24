using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Alexandria.Core;

namespace Alexandria.Fuzzing;

/// <summary>
/// The output hash of a list of chunks a history publishes, computed here by neither the product's function nor the model's, so that
/// what rests on it (ruling F-6, <c>Oracle.ChunkCounts</c>) does not follow either of them where it is wrong.
/// </summary>
internal static class PublishedOutput
{
    /// <summary>
    /// The hash of data-model.md at DerivationGeneration (G-3, decision 109), and of decision 120 for a chunk given as a text alone:
    /// its ordinal, its text, no heading, location scheme 0; the start with no page, no block, offset 0; the end with no page, no
    /// block, the text's length.
    /// </summary>
    internal static ContentHash HashOf(IReadOnlyList<string> chunks)
    {
        var bytes = new List<byte>();
        for (var ordinal = 0; ordinal < chunks.Count; ordinal++)
        {
            Number(ordinal);
            Text(chunks[ordinal]);
            Number(0);
            Number(0);
            Number(0);
            Text(string.Empty);
            Number(0);
            Number(0);
            Text(string.Empty);
            Number(chunks[ordinal].Length);
        }

        return ContentHash.FromBytes(SHA256.HashData([.. bytes]));

        void Number(int number)
        {
            Span<byte> four = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(four, number);
            bytes.AddRange(four);
        }

        void Text(string text)
        {
            var encoded = Encoding.UTF8.GetBytes(text);
            Number(encoded.Length);
            bytes.AddRange(encoded);
        }
    }
}
