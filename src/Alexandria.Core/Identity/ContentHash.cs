using System.Buffers.Binary;
using System.Globalization;

namespace Alexandria.Core;

/// <summary>
/// A SHA-256 value: a blob's address (<c>BlobHashes</c>, K-5) or a generation's output hash
/// (G-1, G-3, D-4). Only the value is held here; computing it is not a property of this type.
/// </summary>
public readonly record struct ContentHash : IComparable<ContentHash>
{
    public const int Length = 32;

    private readonly ulong _a;
    private readonly ulong _b;
    private readonly ulong _c;
    private readonly ulong _d;

    private ContentHash(ulong a, ulong b, ulong c, ulong d)
    {
        _a = a;
        _b = b;
        _c = c;
        _d = d;
    }

    public static ContentHash FromBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != Length)
        {
            throw new ArgumentException($"A content hash is exactly {Length} bytes.", nameof(bytes));
        }

        return new ContentHash(
            BinaryPrimitives.ReadUInt64BigEndian(bytes[..8]),
            BinaryPrimitives.ReadUInt64BigEndian(bytes[8..16]),
            BinaryPrimitives.ReadUInt64BigEndian(bytes[16..24]),
            BinaryPrimitives.ReadUInt64BigEndian(bytes[24..]));
    }

    /// <summary>Parses 64 hexadecimal digits, in either case.</summary>
    public static ContentHash Parse(string hex)
    {
        ArgumentNullException.ThrowIfNull(hex);
        if (hex.Length != Length * 2)
        {
            throw new FormatException($"A content hash is {Length * 2} hexadecimal digits.");
        }

        return FromBytes(Convert.FromHexString(hex));
    }

    public byte[] ToBytes()
    {
        var bytes = new byte[Length];
        BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(0, 8), _a);
        BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(8, 8), _b);
        BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(16, 8), _c);
        BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(24, 8), _d);
        return bytes;
    }

    public int CompareTo(ContentHash other)
    {
        var result = _a.CompareTo(other._a);
        if (result == 0)
        {
            result = _b.CompareTo(other._b);
        }

        if (result == 0)
        {
            result = _c.CompareTo(other._c);
        }

        return result != 0 ? result : _d.CompareTo(other._d);
    }

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{_a:x16}{_b:x16}{_c:x16}{_d:x16}");
}
