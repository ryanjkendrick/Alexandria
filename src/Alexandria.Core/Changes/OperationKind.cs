namespace Alexandria.Core;

/// <summary>
/// The <c>Change.Operation</c>: a domain operation, not a row diff. A name rather than a closed
/// enumeration, so that a receiver can hold an operation it does not know and buffer it (D-9).
/// </summary>
public readonly record struct OperationKind : IComparable<OperationKind>
{
    public OperationKind(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    public string Name { get; }

    public static OperationKind Create { get; } = new("Create");

    /// <summary>Changed fields, each with its own HLC (R-2).</summary>
    public static OperationKind Update { get; } = new("Update");

    /// <summary>A page or document written into another project (its <c>ProjectId</c> register; N-3).</summary>
    public static OperationKind Move { get; } = new("Move");

    /// <summary>Adds a delete record with the heads or watermarks it observed (P-5, P-6, P-7).</summary>
    public static OperationKind Delete { get; } = new("Delete");

    /// <summary>Writes <c>RestoreHlc</c> (P-5, P-6, P-7).</summary>
    public static OperationKind Restore { get; } = new("Restore");

    public static OperationKind AddRevision { get; } = new("AddRevision");

    /// <summary>Writes a relation register: a role, a flag, or the removed value (R-3).</summary>
    public static OperationKind SetMember { get; } = new("SetMember");

    public static OperationKind PublishGeneration { get; } = new("PublishGeneration");

    public static OperationKind PublishEmbeddings { get; } = new("PublishEmbeddings");

    /// <summary>Adds the entity to the purge set; never a no-op and never a stub (X-1, X-2).</summary>
    public static OperationKind Purge { get; } = new("Purge");

    public static IReadOnlyList<OperationKind> Known { get; } =
        [Create, Update, Move, Delete, Restore, AddRevision, SetMember, PublishGeneration, PublishEmbeddings, Purge];

    public bool IsKnown => Known.Contains(this);

    public bool Equals(OperationKind other) => string.Equals(Name, other.Name, StringComparison.Ordinal);

    public override int GetHashCode() => Name is null ? 0 : StringComparer.Ordinal.GetHashCode(Name);

    public int CompareTo(OperationKind other) => string.CompareOrdinal(Name, other.Name);

    public override string ToString() => Name ?? string.Empty;
}

/// <summary>The type of a change: its entity kind and its operation (what D-9 recognises or not).</summary>
public readonly record struct ChangeType(EntityKind Entity, OperationKind Operation) : IComparable<ChangeType>
{
    public int CompareTo(ChangeType other)
    {
        var byEntity = Entity.CompareTo(other.Entity);
        return byEntity != 0 ? byEntity : Operation.CompareTo(other.Operation);
    }

    public override string ToString() => $"{Entity}.{Operation}";
}
