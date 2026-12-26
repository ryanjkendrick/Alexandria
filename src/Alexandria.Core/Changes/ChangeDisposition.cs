namespace Alexandria.Core;

/// <summary>
/// What a site did with a change it received (<c>Change.Disposition</c>, site-local; ruling M8):
/// where the rules say an outcome is "recorded". A change still in the buffer has no disposition
/// yet. A change skipped at admission as already seen by its identifier is not stored again; its
/// delivery reports <see cref="DispositionKind.Replayed"/>.
/// </summary>
public sealed record ChangeDisposition
{
    private static readonly int[] DiscardSteps = [3, 4, 5, 7, 8];

    public ChangeDisposition(DispositionKind kind, int? discardStep = null, RejectionReason? rejection = null)
    {
        if ((kind == DispositionKind.Discarded) != (discardStep is not null))
        {
            throw new ArgumentException("A discarded set, and only a discarded set, names the step of D-4.");
        }

        if (discardStep is { } step && !DiscardSteps.Contains(step))
        {
            throw new ArgumentOutOfRangeException(nameof(discardStep), step, "D-4 discards at steps 3, 4, 5, 7 and 8.");
        }

        if ((kind == DispositionKind.Rejected) != (rejection is not null))
        {
            throw new ArgumentException("A rejection, and only a rejection, carries its reason.");
        }

        Kind = kind;
        DiscardStep = discardStep;
        Rejection = rejection;
    }

    public DispositionKind Kind { get; }

    /// <summary>For <see cref="DispositionKind.Discarded"/>: the step of D-4 (3, 4, 5, 7 or 8).</summary>
    public int? DiscardStep { get; }

    /// <summary>For <see cref="DispositionKind.Rejected"/>: why.</summary>
    public RejectionReason? Rejection { get; }

    public static ChangeDisposition Applied { get; } = new(DispositionKind.Applied);

    public static ChangeDisposition Merged { get; } = new(DispositionKind.Merged);

    public static ChangeDisposition Replayed { get; } = new(DispositionKind.Replayed);

    public static ChangeDisposition NoOpPurged { get; } = new(DispositionKind.NoOpPurged);

    public static ChangeDisposition NoOpStub { get; } = new(DispositionKind.NoOpStub);

    public static ChangeDisposition Superseded { get; } = new(DispositionKind.Superseded);

    public static ChangeDisposition Discarded(int step) => new(DispositionKind.Discarded, discardStep: step);

    public static ChangeDisposition Rejected(RejectionReason reason) => new(DispositionKind.Rejected, rejection: reason);

    public override string ToString() => Kind switch
    {
        DispositionKind.Discarded => $"Discarded(step {DiscardStep})",
        DispositionKind.Rejected => $"Rejected({Rejection})",
        _ => Kind.ToString(),
    };
}

/// <summary>The kinds of <see cref="ChangeDisposition"/>, which do not overlap (finding H5).</summary>
public enum DispositionKind
{
    /// <summary>
    /// Applied by its own rule: the change altered something at the receiver (D-7). That includes
    /// the losing creation of a derived-id row (D-7 case 2) whose write still wins a register, and a
    /// purge whose entity was not yet in the purge set.
    /// </summary>
    Applied,

    /// <summary>A purge of an entity already in the purge set, merged under X-1.</summary>
    Merged,

    /// <summary>
    /// The change arriving again (D-7, R-1): already seen by its identifier, at or below the received
    /// cursor with no log row left to compare, a creation whose row is present with the same
    /// coordinates, or an update whose HLC equals the one a field it writes already holds.
    /// </summary>
    Replayed,

    /// <summary>A whole change with a purged entity in its purge scope: a recorded no-op (X-2).</summary>
    NoOpPurged,

    /// <summary>A change that arrived as a stub: a no-op wherever it is received (X-2).</summary>
    NoOpStub,

    /// <summary>An embedding set discarded by D-4, with the step.</summary>
    Discarded,

    /// <summary>
    /// The change altered nothing and is not a replay: every field it writes lost to a higher HLC
    /// (R-1). The losing creation of a derived-id row is superseded only when it alters nothing.
    /// </summary>
    Superseded,

    /// <summary>Rejected and reported, with the reason.</summary>
    Rejected,
}

/// <summary>Why a change was rejected.</summary>
public enum RejectionReason
{
    /// <summary>
    /// The creation of a random-identifier row already present under other coordinates (D-7 case 3); a
    /// publication or an embedding set that contradicts itself, or that gives another page or document than
    /// its source has; and a publication with a text that R-9 refuses (D-7).
    /// </summary>
    Fault,

    /// <summary>A second write to an existing row of user history, which is not a creation (R-5).</summary>
    SecondWrite,

    /// <summary>A change of a retired incarnation above its fence (I-2).</summary>
    AboveFence,

    /// <summary>
    /// Coordinates this site holds in its log under another change identifier (ruling Q1, I-9). A
    /// site without that log row (seeded, or pruned) cannot detect it.
    /// </summary>
    CoordinatesReused,

    /// <summary>A publication whose chunks do not give the output hash it carries (D-7, G-3).</summary>
    WrongOutputHash,

    /// <summary>
    /// A publication with a chunk that no site publishes: a page below 1, or a negative offset, token count
    /// or scheme version (D-7).
    /// </summary>
    MalformedChunk,
}
