namespace Alexandria.Core;

/// <summary>
/// The one ordering of 128-bit identifiers used wherever a rule breaks a tie by "lowest id"
/// (N-2, N-3, P-2, G-3, G-4) or an HLC compares its site and incarnation (T-3): the unsigned
/// comparison of the identifier's bytes in the big-endian order of RFC 9562, which is also the
/// order of its canonical text form.
/// </summary>
internal static class GuidOrder
{
    public static int Compare(Guid left, Guid right)
    {
        Span<byte> a = stackalloc byte[16];
        Span<byte> b = stackalloc byte[16];
        left.TryWriteBytes(a, bigEndian: true, out _);
        right.TryWriteBytes(b, bigEndian: true, out _);
        return a.SequenceCompareTo(b);
    }

    public static Guid RequireNotEmpty(Guid value, string typeName) =>
        value != Guid.Empty
            ? value
            : throw new ArgumentException($"{typeName} cannot be the empty identifier.", nameof(value));
}
