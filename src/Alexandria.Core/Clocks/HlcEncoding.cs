using System.Buffers.Binary;

namespace Alexandria.Core.Clocks;

/// <summary>
/// The stored form of an HLC: 42 bytes, big-endian, in the order the HLC compares (6 bytes of
/// physical milliseconds, 4 of logical counter, 16 of site, 16 of incarnation, each identifier in
/// the big-endian layout of RFC 9562). Comparing two encodings as unsigned bytes therefore gives
/// the order of <see cref="Hlc.CompareTo"/>, on SQLite and on PostgreSQL alike, so a database can
/// order and compare HLCs without decoding them. The text form is the lower-case hexadecimal of
/// the bytes.
/// </summary>
public static class HlcEncoding
{
    public const int Length = 42;

    public static byte[] ToBytes(Hlc hlc)
    {
        var bytes = new byte[Length];
        var physical = (ulong)hlc.PhysicalMilliseconds;
        for (var i = 0; i < 6; i++)
        {
            bytes[i] = (byte)(physical >> (8 * (5 - i)));
        }

        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(6, 4), hlc.Logical);
        hlc.Site.Value.TryWriteBytes(bytes.AsSpan(10, 16), bigEndian: true, out _);
        hlc.Incarnation.Value.TryWriteBytes(bytes.AsSpan(26, 16), bigEndian: true, out _);
        return bytes;
    }

    public static Hlc FromBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != Length)
        {
            throw new FormatException($"A stored HLC is {Length} bytes, not {bytes.Length}.");
        }

        long physical = 0;
        for (var i = 0; i < 6; i++)
        {
            physical = (physical << 8) | bytes[i];
        }

        var logical = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(6, 4));
        var site = new SiteId(new Guid(bytes.Slice(10, 16), bigEndian: true));
        var incarnation = new IncarnationId(new Guid(bytes.Slice(26, 16), bigEndian: true));
        return new Hlc(physical, logical, site, incarnation);
    }

    public static string ToText(Hlc hlc) => Convert.ToHexStringLower(ToBytes(hlc));

    public static Hlc FromText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return FromBytes(Convert.FromHexString(text));
    }
}
