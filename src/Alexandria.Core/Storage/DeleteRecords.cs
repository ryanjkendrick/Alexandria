namespace Alexandria.Core.Storage;

// The delete records of the grow-only sets of R-4: what a delete of a page, a document or a project
// adds to its row. Each records what the deleting site could see when it deleted (P-5, P-6), the
// coordinates of its change and its origin's wall-clock creation time (K-2), and is never changed or
// removed afterwards; two sites holding the same records hold the same set, whatever the order in
// which the records arrived.

/// <summary>
/// A delete record of a page or document (P-5): its HLC, the effective heads the deleting site
/// could see, its coordinates and its origin's creation time. Ordered by HLC, then coordinates,
/// which no two records share.
/// </summary>
public sealed record ContentDeleteRecord(Hlc DeletedHlc, ValueSet<EntityId> DeletedHeads, Coordinates Origin, DateTimeOffset CreatedAt)
    : IComparable<ContentDeleteRecord>
{
    public int CompareTo(ContentDeleteRecord? other)
    {
        if (other is null)
        {
            return 1;
        }

        var byHlc = DeletedHlc.CompareTo(other.DeletedHlc);
        return byHlc != 0 ? byHlc : Origin.CompareTo(other.Origin);
    }
}

/// <summary>
/// A delete record of a project (P-6): its HLC; the deleting site's applied watermark per origin
/// incarnation (for its own stream the sequence of the delete's own change, for an incarnation of
/// its own that it has retired its applied watermark for that stream); the membership coordinates
/// of the live content of the project it held above those watermarks; its coordinates and its
/// origin's creation time.
/// </summary>
public sealed record ProjectDeleteRecord(
    Hlc DeletedHlc,
    ValueMap<OriginStream, Sequence> ObservedWatermarks,
    ValueSet<Coordinates> ObservedAbove,
    Coordinates Origin,
    DateTimeOffset CreatedAt) : IComparable<ProjectDeleteRecord>
{
    /// <summary>The watermark the record holds for a stream: zero for an incarnation it does not name (P-6).</summary>
    public Sequence WatermarkOf(OriginStream stream) =>
        ObservedWatermarks.TryGetValue(stream, out var sequence) ? sequence : Sequence.Zero;

    /// <summary>Whether the record covers membership coordinates: at or below its watermark for their stream, or listed (P-6).</summary>
    public bool Covers(Coordinates coordinates) =>
        coordinates.Sequence <= WatermarkOf(coordinates.Stream) || ObservedAbove.Contains(coordinates);

    public int CompareTo(ProjectDeleteRecord? other)
    {
        if (other is null)
        {
            return 1;
        }

        var byHlc = DeletedHlc.CompareTo(other.DeletedHlc);
        return byHlc != 0 ? byHlc : Origin.CompareTo(other.Origin);
    }
}
