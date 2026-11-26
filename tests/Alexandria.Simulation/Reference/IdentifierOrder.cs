namespace Alexandria.Simulation.Reference;

/// <summary>
/// The one order the model gives identifiers wherever it breaks a tie with one or sorts by one: identifiers
/// are RFC 9562 byte strings, ordered as their canonical text form, never as a platform's in-memory layout
/// (decision 50, finding 70). It breaks the tie between two HLCs equal in time and counter (the site), picks
/// the lowest site identifier of N-3, and orders the pages and documents of an expunge (X-4).
/// </summary>
internal static class IdentifierOrder
{
    /// <summary>The canonical lower-case text of an identifier orders as its bytes do.</summary>
    public static int Compare(Guid left, Guid right) =>
        string.CompareOrdinal(left.ToString("D", System.Globalization.CultureInfo.InvariantCulture), right.ToString("D", System.Globalization.CultureInfo.InvariantCulture));

    public static IComparer<EntityId> Entities { get; } = Comparer<EntityId>.Create((a, b) => Compare(a.Value, b.Value));

    public static IComparer<SiteId> Sites { get; } = Comparer<SiteId>.Create((a, b) => Compare(a.Value, b.Value));

    public static IComparer<IncarnationId> Incarnations { get; } = Comparer<IncarnationId>.Create((a, b) => Compare(a.Value, b.Value));
}
