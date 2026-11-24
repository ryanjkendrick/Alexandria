using System.Globalization;

namespace Alexandria.Core.Storage;

// The site-local rows of retention (K-1 to K-4): when this site stored each delete record and each
// audit event, kept apart from the change row that carried it so that their ages can still be
// measured on both clocks of K-2 once that row is pruned. Never in a seed and never replicated.

/// <summary>The kind of record a receipt is for (<c>Receipt.RecordKind</c>).</summary>
public enum ReceiptKind
{
    /// <summary>A delete record of a project, page or document (P-5, P-6), read by retention (X-3).</summary>
    DeleteRecord,

    /// <summary>An audit event, read by the retention of activity audit events (K-3).</summary>
    AuditEvent,
}

/// <summary>
/// <c>Receipt</c>: when this site stored one delete record or one audit event, on its wall clock and
/// its running-time counter (K-2). Written in the transaction that first stores the record here,
/// whether it was written here, received, or loaded from a seed, which counts as stored at the
/// import; never replaced, so that the age runs from the first storing; and kept when the change row
/// that carried the record is pruned (K-1). A delete record is keyed by its entity and the
/// coordinates of its change, an audit event by its identifier (<see cref="ReceiptKeys"/>).
/// </summary>
public sealed record ReceiptRow
{
    public required ReceiptKind Kind { get; init; }

    public required string Key { get; init; }

    public required DateTimeOffset StoredAt { get; init; }

    public required RunningTime StoredRunTime { get; init; }
}

/// <summary>The keys of receipts, one text per record, never depending on the culture.</summary>
public static class ReceiptKeys
{
    /// <summary>A delete record of <paramref name="entity"/>, made by the change at <paramref name="origin"/>.</summary>
    public static string Delete(EntityRef entity, Coordinates origin) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{CoreJson.FormatEntity(entity)}@{origin.Origin}/{origin.Incarnation}/{origin.Sequence.Value}");

    /// <summary>An audit event, by its identifier.</summary>
    public static string Audit(EntityId auditEvent) => auditEvent.ToString();
}
