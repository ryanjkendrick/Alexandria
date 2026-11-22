using Alexandria.Core;

namespace Alexandria.Core.Tests.Types;

/// <summary>Fixed identifiers for the type tests, chosen so that their order is obvious.</summary>
internal static class TestValues
{
    public static readonly SiteId SiteLow = new(Guid.Parse("00000000-0000-0000-0000-000000000001"));
    public static readonly SiteId SiteHigh = new(Guid.Parse("ff000000-0000-0000-0000-000000000000"));
    public static readonly IncarnationId IncarnationLow = new(Guid.Parse("10000000-0000-0000-0000-000000000000"));
    public static readonly IncarnationId IncarnationHigh = new(Guid.Parse("20000000-0000-0000-0000-000000000000"));

    public static EntityId Id(int n) => new(new Guid(n, 0, 0, new byte[8]));

    public static EntityRef Ref(EntityKind kind, int n) => new(kind, Id(n));

    public static Hlc Hlc(long physical, uint logical = 0, SiteId? site = null, IncarnationId? incarnation = null) =>
        new(physical, logical, site ?? SiteLow, incarnation ?? IncarnationLow);

    public static Coordinates Coordinates(long sequence, SiteId? site = null, IncarnationId? incarnation = null) =>
        new(site ?? SiteLow, incarnation ?? IncarnationLow, new Sequence(sequence));

    public static ContentHash Hash(byte fill)
    {
        var bytes = new byte[ContentHash.Length];
        Array.Fill(bytes, fill);
        return ContentHash.FromBytes(bytes);
    }

    public static ChangeId ChangeId(int n) => new(new Guid(n, 1, 1, new byte[8]));

    /// <summary>A fixed sequence of bytes standing in for a random source.</summary>
    internal sealed class FixedRandom(byte fill) : IRandomSource
    {
        public int Calls { get; private set; }

        public void Fill(Span<byte> destination)
        {
            Calls++;
            destination.Fill(Calls == 1 ? fill : (byte)0xAB);
        }
    }

    internal sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
