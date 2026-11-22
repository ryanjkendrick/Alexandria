using System.Buffers.Binary;
using System.Text;

namespace Alexandria.Core;

/// <summary>
/// The canonical bytes of a derived identifier's inputs (N-2): a tag for the kind of row, then each
/// input in a fixed order, every one preceded by its length as a 32-bit big-endian count of bytes,
/// so that no two different inputs give the same bytes. Text is UTF-8; an identifier is its 16
/// bytes in the big-endian layout of RFC 9562. Which inputs a kind of row has, and in what order, is
/// defined with that row; <see cref="DerivedIdentifier"/> forms the identifier from the bytes.
/// </summary>
public sealed class CanonicalInputs
{
    private readonly List<byte> _bytes = [];

    public CanonicalInputs(EntityKind tag)
    {
        Add(tag.Name);
    }

    public CanonicalInputs Add(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return Add(Encoding.UTF8.GetBytes(value));
    }

    public CanonicalInputs Add(Guid value)
    {
        Span<byte> bytes = stackalloc byte[16];
        value.TryWriteBytes(bytes, bigEndian: true, out _);
        return Add(bytes);
    }

    public CanonicalInputs Add(ReadOnlySpan<byte> value)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, value.Length);
        _bytes.AddRange(length);
        _bytes.AddRange(value);
        return this;
    }

    public byte[] ToArray() => [.. _bytes];

    /// <summary>The derived identifier of these inputs.</summary>
    public EntityId Identifier() => DerivedIdentifier.Of(ToArray());
}
