using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Alexandria.Core;

/// <summary>
/// Forms the identifier of a row that two sites can create independently (N-2): a version-8 UUID
/// holding the first 122 bits of the SHA-256 of the row's canonical inputs (ruling M17). The 128
/// bits are, from the most significant: hash bits 0 to 47, the version 8, hash bits 48 to 59, the
/// variant bits 10, hash bits 60 to 121. The canonical encoding of each kind of row's inputs is
/// defined with that row, not here; this is the one place the identifier is formed from them.
/// </summary>
public static class DerivedIdentifier
{
    private const int UsedBits = 122;

    /// <summary>The derived identifier of the given canonical inputs.</summary>
    public static EntityId Of(ReadOnlySpan<byte> canonicalInputs)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(canonicalInputs, hash);
        return FromSha256(hash);
    }

    /// <summary>The derived identifier for an already computed SHA-256 value.</summary>
    public static EntityId FromSha256(ReadOnlySpan<byte> sha256)
    {
        if (sha256.Length != SHA256.HashSizeInBytes)
        {
            throw new ArgumentException("A SHA-256 value is 32 bytes.", nameof(sha256));
        }

        var bits = BinaryPrimitives.ReadUInt128BigEndian(sha256[..16]) >> (128 - UsedBits);
        var a = bits >> 74;
        var b = (bits >> 62) & 0xFFF;
        var c = bits & ((UInt128.One << 62) - 1);
        var uuid = (a << 80) | ((UInt128)0x8 << 76) | (b << 64) | ((UInt128)0x2 << 62) | c;

        Span<byte> bytes = stackalloc byte[16];
        BinaryPrimitives.WriteUInt128BigEndian(bytes, uuid);
        return new EntityId(new Guid(bytes, bigEndian: true));
    }
}
