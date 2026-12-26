using Alexandria.Core;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Apply;

/// <summary>
/// The change types this build knows, each with its rule and the row of the X-9 table that forms
/// its purge scope: the handlers' registrations, from which the model's description lists the
/// change types. A change type absent here is unknown to this build and is buffered (D-9). A row of
/// user history (R-5) also answers every other known operation on it, which is a second write.
/// </summary>
public static class ChangeRules
{
    private static readonly Dictionary<ChangeType, ChangeRule> s_rules = Build();

    /// <summary>The kinds of row of user history, each with the operation that creates it (R-5).</summary>
    private static readonly Dictionary<EntityKind, OperationKind> s_history = new()
    {
        [EntityKind.PageRevision] = OperationKind.AddRevision,
        [EntityKind.DocumentVersion] = OperationKind.AddRevision,
        [EntityKind.Message] = OperationKind.Create,
        [EntityKind.AuditEvent] = OperationKind.Create,
    };

    /// <summary>Every registered rule, in the order of their change types.</summary>
    public static IReadOnlyList<ChangeRule> All { get; } = [.. s_rules.Values.OrderBy(r => r.Type)];

    /// <summary>The rule of a change type, or null when this build does not know it (D-9).</summary>
    public static ChangeRule? Find(ChangeType type)
    {
        if (s_rules.TryGetValue(type, out var rule))
        {
            return rule;
        }

        // R-5: any other operation this build knows, on a row of user history, is a second write.
        return s_history.TryGetValue(type.Entity, out var creation)
            && type.Operation != creation
            && type.Operation != OperationKind.Purge
            && type.Operation.IsKnown
                ? new SecondWriteRule(type, s_rules[new ChangeType(type.Entity, creation)])
                : null;
    }

    private static Dictionary<ChangeType, ChangeRule> Build()
    {
        IEnumerable<ChangeRule> rules =
        [
            .. IdentityRules.All(),
            .. PortalRules.All(),
            .. AssistantRules.All(),
            .. DerivedRules.All(),
            .. PurgeRules.All(),
        ];
        return rules.ToDictionary(r => r.Type);
    }

    /// <summary>A write to an existing row of user history that is not its creation: rejected and reported (R-5).</summary>
    private sealed class SecondWriteRule(ChangeType type, ChangeRule creation) : ChangeRule(type.Entity, type.Operation, ScopeRow.Empty)
    {
        /// <summary>
        /// A second write is rejected by what it is, once its payload can be read (D-7, D-9): the one form this build has
        /// for a row of its kind is that of the row's creation. One it cannot read may be of a later build, and waits.
        /// </summary>
        public override bool CanRead(ChangeEnvelope change) => creation.CanRead(change);

        public override Task<ChangeDisposition> Apply(IRuleContext context, ChangeEnvelope change) =>
            Task.FromResult(ChangeDisposition.Rejected(RejectionReason.SecondWrite));
    }
}

/// <summary>A rule given as functions, for the many change types whose rule is one of a few shapes.</summary>
internal sealed class Rule(
    EntityKind entity,
    OperationKind operation,
    ScopeRow scope,
    Func<ChangeEnvelope, bool> canRead,
    Func<IRuleContext, ChangeEnvelope, Task<ChangeDisposition>> apply,
    Func<ChangeEnvelope, bool>? isCreation = null) : ChangeRule(entity, operation, scope)
{
    public override bool CanRead(ChangeEnvelope change) => canRead(change);

    public override bool IsCreation(ChangeEnvelope change) =>
        isCreation is { } creation ? creation(change) : Type.Operation == OperationKind.Create || Type.Operation == OperationKind.AddRevision;

    public override Task<ChangeDisposition> Apply(IRuleContext context, ChangeEnvelope change) => apply(context, change);

    /// <summary>The rule of a change type whose payload is a <typeparamref name="TPayload"/>.</summary>
    public static Rule Of<TPayload>(
        EntityKind entity, OperationKind operation, ScopeRow scope, Func<IRuleContext, ChangeEnvelope, Task<ChangeDisposition>> apply) =>
        new(entity, operation, scope, PayloadReader.CanRead<TPayload>, apply);

    /// <summary>
    /// The rule of a relation row (R-3), every write to which is a <c>SetMember</c> that says whether
    /// it created the row (D-7). Its one register holds a role, a flag or the removed value, with
    /// its HLC in <c>UpdatedHlc</c>; a creation of a row the site holds is an independent creation
    /// whose register merges and whose coordinates follow the first creation (N-2).
    /// </summary>
    public static Rule Relation<TRow, TPayload>(
        EntityKind entity,
        ScopeRow scope,
        Func<TPayload, bool> created,
        Func<ChangeEnvelope, TPayload, TRow> build,
        Func<TRow, Hlc> registerHlc,
        Func<TRow, TRow, TRow> takeRegister,
        Func<TRow, TRow, TRow> takeRest)
        where TRow : ReplicatedRow, IContestedRow
    {
        (TRow Row, bool HeldThisWrite) Merge(TRow held, TRow written)
        {
            var (takes, same) = FieldMerge.Single(registerHlc(held), registerHlc(written));
            return (takes ? takeRegister(held, written) : held, same);
        }

        return new Rule(
            entity,
            OperationKind.SetMember,
            scope,
            PayloadReader.CanRead<TPayload>,
            async (context, change) =>
            {
                var payload = Payload<TPayload>(change);
                var written = build(change, payload);
                return created(payload)
                    ? await RowRules.CreateContested(context, change.EntityId, change, written, Merge, takeRest)
                    : await RowRules.Update<TRow>(context, change.EntityId, change, held => Merge(held, written));
            },
            change => created(Payload<TPayload>(change)));
    }

    /// <summary>The payload as the rule reads it, which judgement has checked it can (D-9).</summary>
    public static T Payload<T>(ChangeEnvelope change) => PayloadReader.Read<T>(change);
}
