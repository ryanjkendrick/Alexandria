using System.Globalization;

namespace Alexandria.Core.Storage;

// The site-local rows of retention (K-1 to K-4): when this site stored each delete record and each
// audit event, kept apart from the change row that carried it so that their ages can still be
// measured on both clocks of K-2 once that row is pruned; and when this site came to hold each
// message redacted, applied so or loaded so from a seed, from which D-10 measures. Never in a seed
// and never replicated.

/// <summary>The kind of record a receipt is for (<c>Receipt.RecordKind</c>).</summary>
public enum ReceiptKind
{
    /// <summary>A delete record of a project, page or document (P-5, P-6), read by retention (X-3).</summary>
    DeleteRecord,

    /// <summary>An audit event, read by the retention of activity audit events (K-3).</summary>
    AuditEvent,

    /// <summary>
    /// A message held redacted: when it was applied here in the redacted form, or loaded so from a
    /// seed, read by the report of D-10 of a redaction no expunge accounts for, whose bound runs from
    /// then and not from the receipt of a change that waited in the buffer first (decision 57).
    /// </summary>
    RedactedMessage,
}

/// <summary>
/// <c>Receipt</c>: when this site stored one delete record or one audit event, on its wall clock and
/// its running-time counter (K-2). Written in the transaction that first stores the record here,
/// whether it was written here, received, or loaded from a seed, which counts as stored at the
/// import; never replaced, so that the age runs from the first storing; and kept when the change row
/// that carried the record is pruned (K-1). A delete record is keyed by its entity and the
/// coordinates of its change, an audit event by its identifier (<see cref="ReceiptKeys"/>). A message
/// held redacted has one too, keyed by the message: written by the rule that applies it redacted, or
/// at the import for one a seed carried.
/// </summary>
public sealed record ReceiptRow
{
    public required ReceiptKind Kind { get; init; }

    public required string Key { get; init; }

    /// <summary>For an audit event, its class, by which retention finds the activity events alone; null for the other kinds.</summary>
    public AuditClass? AuditClass { get; init; }

    public required DateTimeOffset StoredAt { get; init; }

    public required RunningTime StoredRunTime { get; init; }
}

/// <summary>
/// <c>ChangeLogStart</c>: the last change below the rows this site's log holds of one stream, for each
/// stream of which it does not hold the first change (K-1, I-10; decision 122), so that an instance
/// compares there as at a row it holds. Written with the rows that pruning removes and by the load of a
/// seed, and by nothing else: it never falls, and no registration or deregistration touches it.
/// </summary>
public sealed record ChangeLogStartRow
{
    public required SiteId OriginSite { get; init; }

    public required IncarnationId OriginIncarnation { get; init; }

    public required Sequence Sequence { get; init; }

    /// <summary>Null only where a seed named no change there, which is no evidence of anything (I-10).</summary>
    public ChangeId? ChangeId { get; init; }

    public OriginStream Stream => new(OriginSite, OriginIncarnation);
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

    /// <summary>A message held redacted, by its identifier.</summary>
    public static string Message(EntityId message) => message.ToString();
}
