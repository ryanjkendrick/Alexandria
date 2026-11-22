namespace Alexandria.Core;

/// <summary>
/// A position in one origin incarnation's stream (<c>Change.Sequence</c>). Gap-free and in commit
/// order per origin incarnation (T-1); the first change of an incarnation has sequence 1 (I-1).
/// Cursors, watermarks, fences and head sequences are all sequences, and they start at zero, which
/// means none.
/// </summary>
public readonly record struct Sequence(long Value) : IComparable<Sequence>
{
    public long Value { get; } = Value >= 0
        ? Value
        : throw new ArgumentOutOfRangeException(nameof(Value), Value, "A sequence is never negative.");

    public static Sequence Zero { get; } = new(0);

    public int CompareTo(Sequence other) => Value.CompareTo(other.Value);

    public static bool operator <(Sequence left, Sequence right) => left.Value < right.Value;

    public static bool operator >(Sequence left, Sequence right) => left.Value > right.Value;

    public static bool operator <=(Sequence left, Sequence right) => left.Value <= right.Value;

    public static bool operator >=(Sequence left, Sequence right) => left.Value >= right.Value;

    public override string ToString() => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// One origin incarnation: the stream that has its own sequences, its own received cursor and its
/// own applied watermark at every receiver (D-5, I-7), and that a fence applies to (I-2).
/// </summary>
public readonly record struct OriginStream(SiteId Site, IncarnationId Incarnation) : IComparable<OriginStream>
{
    public int CompareTo(OriginStream other)
    {
        var bySite = Site.CompareTo(other.Site);
        return bySite != 0 ? bySite : Incarnation.CompareTo(other.Incarnation);
    }

    public override string ToString() => $"{Site}/{Incarnation}";
}

/// <summary>
/// The coordinates of a change: <c>(OriginSiteId, OriginIncarnation, Sequence)</c>. Every
/// replicated row records the coordinates of the change that created it (N-3). The ordering is
/// canonical, for sorting only: coordinates of two streams are not otherwise comparable.
/// </summary>
public readonly record struct Coordinates(SiteId Origin, IncarnationId Incarnation, Sequence Sequence)
    : IComparable<Coordinates>
{
    public OriginStream Stream => new(Origin, Incarnation);

    public int CompareTo(Coordinates other)
    {
        var byStream = Stream.CompareTo(other.Stream);
        return byStream != 0 ? byStream : Sequence.CompareTo(other.Sequence);
    }

    public override string ToString() => $"{Origin}/{Incarnation}#{Sequence}";
}
