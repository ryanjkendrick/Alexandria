namespace Alexandria.Core.Storage;

// The vocabulary in which the storage describes its own model for the schema checks (C-059,
// C-060, C-068, C-090): each table, whether it replicates, how its rows are identified, and the
// role of every column. The roles are declared on the model where each column is mapped, and read
// back from the model; a column of a replicated table mapped without one has no role, which every
// schema check fails on.

/// <summary>What a column of a replicated table is to the rules.</summary>
public enum ColumnRole
{
    /// <summary>The row's key.</summary>
    Key,

    /// <summary>Origin coordinates (N-3), or the HLC of the creation they belong to.</summary>
    Coordinates,

    /// <summary>A last-writer-wins register (R-1), or the HLC of a row's single register.</summary>
    Register,

    /// <summary>The HLCs of fields that merge separately (R-2), or the highest of them.</summary>
    FieldClocks,

    /// <summary>A set that only grows (R-4).</summary>
    GrowOnlySet,

    /// <summary>A field written once, at the row's creation, and never again (R-5).</summary>
    History,

    /// <summary>The identifier of another replicated row, never a database constraint (N-5).</summary>
    Reference,

    /// <summary>A value computed from registers, sets and graphs (P-1).</summary>
    Projection,

    /// <summary>A change's payload.</summary>
    Payload,

    /// <summary>A collection held in one register, replaced whole by its last writer (R-8).</summary>
    ListRegister,

    /// <summary>The mark of a stub (X-2).</summary>
    StubFlag,

    /// <summary>A count, which never replicates (R-6).</summary>
    Count,

    /// <summary>A fact about one site (R-7).</summary>
    SiteFact,
}

/// <summary>How the rows of a replicated table are identified (N-1, N-2).</summary>
public enum RowIdentity
{
    /// <summary>A UUID v7 made at the origin (N-1).</summary>
    Random,

    /// <summary>Derived from what the row is or relates (N-2).</summary>
    Derived,

    /// <summary>Keyed by what it belongs to (N-2).</summary>
    KeyedByOwner,
}

/// <summary>A relation row of R-3: what its identifier is derived from, and its removal register and removed value.</summary>
public sealed record RelationModel(IReadOnlyList<string> DerivedFrom, string RemovalColumn, string RemovedValue);

/// <summary>One column as the model maps it, with its declared role, null when none is declared.</summary>
public sealed record ColumnModel(string Name, ColumnRole? Role, bool Grants);

/// <summary>One table as the model maps it.</summary>
public sealed record TableModel(string Name, bool IsReplicated, RowIdentity? Identity, IReadOnlyList<ColumnModel> Columns)
{
    public RelationModel? Relation { get; init; }
}
