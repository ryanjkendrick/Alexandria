namespace Alexandria.Core;

/// <summary>
/// The identifier of a site in the mesh (the <c>Site</c> row). Ordered as <see cref="GuidOrder"/>
/// orders identifiers, which is the order "lowest site id" means in N-2, N-3, G-3 and G-4.
/// </summary>
public readonly record struct SiteId(Guid Value) : IComparable<SiteId>
{
    public Guid Value { get; } = GuidOrder.RequireNotEmpty(Value, nameof(SiteId));

    public int CompareTo(SiteId other) => GuidOrder.Compare(Value, other.Value);

    public static bool operator <(SiteId left, SiteId right) => left.CompareTo(right) < 0;

    public static bool operator >(SiteId left, SiteId right) => left.CompareTo(right) > 0;

    public static bool operator <=(SiteId left, SiteId right) => left.CompareTo(right) <= 0;

    public static bool operator >=(SiteId left, SiteId right) => left.CompareTo(right) >= 0;

    public override string ToString() => Value.ToString("D");
}

/// <summary>
/// One life of a site between restores or seeds (I-1): a fresh random 128-bit identifier,
/// never an increment of an earlier one. It is part of every HLC the incarnation stamps (T-3).
/// </summary>
public readonly record struct IncarnationId(Guid Value) : IComparable<IncarnationId>
{
    public Guid Value { get; } = GuidOrder.RequireNotEmpty(Value, nameof(IncarnationId));

    /// <summary>Draws a new incarnation identifier from an injected random source (I-1).</summary>
    public static IncarnationId NewRandom(IRandomSource random)
    {
        ArgumentNullException.ThrowIfNull(random);
        Span<byte> bytes = stackalloc byte[16];
        do
        {
            random.Fill(bytes);
        }
        while (!bytes.ContainsAnyExcept((byte)0));

        return new IncarnationId(new Guid(bytes, bigEndian: true));
    }

    public int CompareTo(IncarnationId other) => GuidOrder.Compare(Value, other.Value);

    public static bool operator <(IncarnationId left, IncarnationId right) => left.CompareTo(right) < 0;

    public static bool operator >(IncarnationId left, IncarnationId right) => left.CompareTo(right) > 0;

    public static bool operator <=(IncarnationId left, IncarnationId right) => left.CompareTo(right) <= 0;

    public static bool operator >=(IncarnationId left, IncarnationId right) => left.CompareTo(right) >= 0;

    public override string ToString() => Value.ToString("D");
}

/// <summary>
/// The key of a replicated row: a UUID v7 generated at the origin (N-1) or an identifier derived
/// from what the row is (N-2). The derivation itself is not a property of this type.
/// </summary>
public readonly record struct EntityId(Guid Value) : IComparable<EntityId>
{
    public Guid Value { get; } = GuidOrder.RequireNotEmpty(Value, nameof(EntityId));

    public int CompareTo(EntityId other) => GuidOrder.Compare(Value, other.Value);

    public static bool operator <(EntityId left, EntityId right) => left.CompareTo(right) < 0;

    public static bool operator >(EntityId left, EntityId right) => left.CompareTo(right) > 0;

    public static bool operator <=(EntityId left, EntityId right) => left.CompareTo(right) <= 0;

    public static bool operator >=(EntityId left, EntityId right) => left.CompareTo(right) >= 0;

    public override string ToString() => Value.ToString("D");
}

/// <summary>The <c>Change.Id</c> of a change in the log: a UUID v7 (D-7 skips a change seen by it).</summary>
public readonly record struct ChangeId(Guid Value) : IComparable<ChangeId>
{
    public Guid Value { get; } = GuidOrder.RequireNotEmpty(Value, nameof(ChangeId));

    public int CompareTo(ChangeId other) => GuidOrder.Compare(Value, other.Value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>
/// Identifies one boot of the machine a site runs on. The suspend-counting monotonic clock is
/// only comparable within one boot; a different boot identifier is how T-5 tells a reboot, after
/// which corroboration is needed, from a service restart, after which it is not.
/// </summary>
public readonly record struct BootId(Guid Value)
{
    public Guid Value { get; } = GuidOrder.RequireNotEmpty(Value, nameof(BootId));

    public override string ToString() => Value.ToString("D");
}
