using Alexandria.Core;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Apply;

/// <summary>
/// The rule of one change type (D-7, step 5): how it alters the rows it writes, and what is
/// recorded of it. The same rule applies a site's own change as it is written and a received one,
/// so that a local write and the applier decide alike (R-1). It is reached only after the order of
/// judgement has passed the change: the purge check, the skew check, the check for an unknown type
/// and the dependencies, among which a change that is not a creation needs its own row.
/// </summary>
public abstract class ChangeRule
{
    protected ChangeRule(EntityKind entity, OperationKind operation, ScopeRow scope)
    {
        Type = new ChangeType(entity, operation);
        Scope = scope;
    }

    public ChangeType Type { get; }

    /// <summary>The row of the X-9 table from which the change type takes its purge scope.</summary>
    public ScopeRow Scope { get; }

    /// <summary>
    /// The kinds of row this change type removes (K-3), each by the purge it applies (X-5): empty for
    /// every type but a purge. The model's description lists them as the paths by which handlers
    /// remove replicated rows.
    /// </summary>
    public virtual IReadOnlyList<EntityKind> RemovesRowsOf => [];

    /// <summary>
    /// The purge scope of a change of this type about <paramref name="entity"/>: the one the type's
    /// row of X-9 gives it (<see cref="PurgeScopes.Of"/>), given what the row's scope holds besides the
    /// entity itself.
    /// </summary>
    public PurgeScope ScopeOf(EntityRef entity, params EntityRef[] belongsTo) => PurgeScopes.Of(Scope, entity, belongsTo);

    /// <summary>
    /// Whether this build can read the change's payload as its rule needs it. One it cannot read is a
    /// change it does not know how to apply, which judgement buffers as unknown before anything else
    /// reads the payload (D-9). Only after this is true are <see cref="IsCreation"/> and
    /// <see cref="Apply"/> called.
    /// </summary>
    public abstract bool CanRead(ChangeEnvelope change);

    /// <summary>
    /// Whether a change this build can read contradicts itself (D-7): no later build would find that it
    /// agrees with itself, and what it waited for might never come, so it is rejected before its
    /// dependencies are asked. Only a publication and an embedding set give of themselves what can.
    /// </summary>
    public virtual bool ContradictsItself(ChangeEnvelope change) => false;

    /// <summary>
    /// After the dependencies, and before <see cref="Waits"/> and <see cref="Apply"/>: the first ground, in
    /// the order D-7 gives, on which a received change is rejected whatever the site holds under its
    /// identifier; null where there is none, and for every rule but those of derived data. A local write
    /// asks the same of what it is given before it writes, and refuses it as invalid.
    /// </summary>
    public virtual Task<RejectionReason?> Refuses(IRuleContext context, ChangeEnvelope change) => Task.FromResult<RejectionReason?>(null);

    /// <summary>Whether the change creates its row at its origin; only a creation contests a row's coordinates (D-7).</summary>
    public virtual bool IsCreation(ChangeEnvelope change) => false;

    /// <summary>
    /// The kinds of derived row this change type replaces under G-3 or D-4 (K-3), each recorded as a
    /// removal of derived rows: empty for every type but those of derived data.
    /// </summary>
    public virtual IReadOnlyList<EntityKind> ReplacesDerivedRowsOf => [];

    /// <summary>
    /// After <see cref="Refuses"/> and before <see cref="Apply"/>: whether the change's own rule says it
    /// waits (D-4 step 9), with the entities its wait is indexed by, so that it is judged again when
    /// one of them has a generation published, embedded or collected. Null for every other rule.
    /// </summary>
    public virtual Task<RuleWait?> Waits(IRuleContext context, ChangeEnvelope change) => Task.FromResult<RuleWait?>(null);

    /// <summary>Alters the rows and says what is recorded: applied, replayed, superseded, or rejected with its reason.</summary>
    public abstract Task<ChangeDisposition> Apply(IRuleContext context, ChangeEnvelope change);
}

/// <summary>Why a change's own rule makes it wait, and the entities its wait is indexed by.</summary>
public sealed record RuleWait(BufferReason Reason, ValueSet<EntityRef> On);

/// <summary>The shapes a rule takes: creations of each kind of row, and writes to registers.</summary>
internal static class RowRules
{
    /// <summary>
    /// The creation of a row only one site can create, its identifier made at its origin (N-1):
    /// absent, it is created; present with the change's coordinates, the creation is arriving again
    /// (D-7 case 1); present with other coordinates, a fault (D-7 case 3).
    /// </summary>
    public static async Task<ChangeDisposition> CreateOnce<T>(IRuleContext context, EntityId key, ChangeEnvelope change, Func<T> build)
        where T : ReplicatedRow
    {
        var existing = await context.Find<T>(key);
        if (existing is null)
        {
            context.Add(build());
            context.Arrived.Add(change.Entity);
            return ChangeDisposition.Applied;
        }

        return existing.Origin == change.Coordinates ? ChangeDisposition.Replayed : ChangeDisposition.Rejected(RejectionReason.Fault);
    }

    /// <summary>
    /// The creation of a row two sites, or two incarnations of one site, can create (N-2): absent, it
    /// is created; present with the change's coordinates, a replay (D-7 case 1); otherwise an
    /// independent creation (D-7 case 2), never rejected: its registers merge as registers (R-1),
    /// and its other fields and its coordinates follow the creation that comes first by
    /// <see cref="CreationOrder"/> (N-3). It is applied when it altered anything.
    /// </summary>
    /// <param name="mergeRegisters">The held row with the creation's registers merged in, and whether a register held its HLC.</param>
    /// <param name="takeRest">The held row with the creation's other fields and its coordinates.</param>
    public static async Task<ChangeDisposition> CreateContested<T>(
        IRuleContext context,
        EntityId key,
        ChangeEnvelope change,
        T created,
        Func<T, T, (T Row, bool HeldThisWrite)> mergeRegisters,
        Func<T, T, T> takeRest)
        where T : ReplicatedRow, IContestedRow
    {
        var existing = await context.Find<T>(key);
        if (existing is null)
        {
            context.Add(created);
            context.Arrived.Add(change.Entity);
            return ChangeDisposition.Applied;
        }

        if (existing.Origin == change.Coordinates)
        {
            return ChangeDisposition.Replayed;
        }

        var (merged, held) = mergeRegisters(existing, created);
        if (CreationOrder.Precedes(change.Coordinates, change.Hlc, existing.Origin, existing.OriginHlc))
        {
            merged = takeRest(merged, created);
        }

        return Store(context, existing, merged, held);
    }

    /// <summary>A write to the registers of a row the site holds (R-1, R-2), which the dependency check guarantees.</summary>
    public static async Task<ChangeDisposition> Update<T>(IRuleContext context, EntityId key, ChangeEnvelope change, Func<T, (T Row, bool HeldThisWrite)> merge)
        where T : ReplicatedRow
    {
        var existing = await context.Find<T>(key)
            ?? throw new InvalidOperationException($"{change.Type} at {change.Coordinates} writes a row this site does not hold.");
        var (merged, held) = merge(existing);
        return Store(context, existing, merged, held);
    }

    /// <summary>
    /// What a write to an existing row is recorded as: applied when it altered anything (D-7);
    /// otherwise replayed when a field it writes held its HLC, the same write arriving again (R-1);
    /// otherwise superseded, every field it wrote having lost to a higher HLC.
    /// </summary>
    public static ChangeDisposition Store<T>(IRuleContext context, T existing, T merged, bool heldThisWrite)
        where T : ReplicatedRow
    {
        if (!merged.Equals(existing))
        {
            context.Replace(merged);
            return ChangeDisposition.Applied;
        }

        return heldThisWrite ? ChangeDisposition.Replayed : ChangeDisposition.Superseded;
    }

    /// <summary>The value a field takes: the written one when the write wins the field, the held one otherwise.</summary>
    public static TValue Take<TValue>(FieldMerge merge, string field, FieldValue<TValue>? written, TValue held) =>
        written is { } value && merge.Takes(field) ? value.Value : held;
}
