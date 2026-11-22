using System.Globalization;

namespace Alexandria.Core;

/// <summary>
/// A hybrid logical clock timestamp (T-3): 48-bit physical milliseconds, a 32-bit logical counter,
/// the site id and the incarnation. Its order is total: physical, then logical, then site, then
/// incarnation. One transaction stamps every change and register it writes with one HLC, and no
/// two transactions share one (T-2, T-3, ruling N10). Wherever a rule compares the HLCs of two
/// rows, or of registers on different rows, revisions included, and finds them equal, the lower row
/// identifier wins. The physical component is not a date (T-7) and this type offers no conversion
/// to one. It is read in two ways only: compared with a wall clock to judge skew and drift (T-4,
/// T-5, T-8), and as a bound in an age (K-2). How a clock advances is a rule (T-3 to T-6: with
/// every received change that passed the skew check), not a property of this type.
/// </summary>
public readonly record struct Hlc : IComparable<Hlc>
{
    /// <summary>The largest physical component that fits in 48 bits.</summary>
    public const long MaxPhysicalMilliseconds = (1L << 48) - 1;

    public Hlc(long physicalMilliseconds, uint logical, SiteId site, IncarnationId incarnation)
    {
        if (physicalMilliseconds is < 0 or > MaxPhysicalMilliseconds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(physicalMilliseconds),
                physicalMilliseconds,
                "The physical component of an HLC is an unsigned 48-bit value.");
        }

        if (site.Value == Guid.Empty || incarnation.Value == Guid.Empty)
        {
            throw new ArgumentException("An HLC names the site and incarnation that stamped it.");
        }

        PhysicalMilliseconds = physicalMilliseconds;
        Logical = logical;
        Site = site;
        Incarnation = incarnation;
    }

    public long PhysicalMilliseconds { get; }

    public uint Logical { get; }

    public SiteId Site { get; }

    public IncarnationId Incarnation { get; }

    /// <summary>True when the logical counter has no room left: T-5 stops writes rather than wrapping.</summary>
    public bool IsLogicalCounterExhausted => Logical == uint.MaxValue;

    public int CompareTo(Hlc other)
    {
        var result = PhysicalMilliseconds.CompareTo(other.PhysicalMilliseconds);
        if (result == 0)
        {
            result = Logical.CompareTo(other.Logical);
        }

        if (result == 0)
        {
            result = Site.CompareTo(other.Site);
        }

        return result != 0 ? result : Incarnation.CompareTo(other.Incarnation);
    }

    public static bool operator <(Hlc left, Hlc right) => left.CompareTo(right) < 0;

    public static bool operator >(Hlc left, Hlc right) => left.CompareTo(right) > 0;

    public static bool operator <=(Hlc left, Hlc right) => left.CompareTo(right) <= 0;

    public static bool operator >=(Hlc left, Hlc right) => left.CompareTo(right) >= 0;

    public static Hlc Max(Hlc left, Hlc right) => left >= right ? left : right;

    public static Hlc Min(Hlc left, Hlc right) => left <= right ? left : right;

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{PhysicalMilliseconds}.{Logical}@{Site}/{Incarnation}");
}
