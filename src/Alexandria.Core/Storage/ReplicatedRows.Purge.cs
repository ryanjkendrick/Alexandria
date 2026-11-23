namespace Alexandria.Core.Storage;

/// <summary>
/// <c>PurgedEntity</c>: one row of the grow-only purge set (X-1), keyed by the purged entity, never
/// pruned and carried in seeds. Its fields are the merge of every purge of the entity the site has
/// seen (<see cref="PurgeRecord.Merge"/>): the reason, HLC, actor, origin coordinates and, for a
/// revision or version, the stub of the lowest-HLC purge; and the expunge details of the lowest-HLC
/// expunge, once any purge of the entity was one.
/// </summary>
public sealed record PurgedEntityRow : ReplicatedRow
{
    public required EntityId EntityId { get; init; }

    public required EntityKind EntityType { get; init; }

    public required PurgeReason Reason { get; init; }

    public required Hlc PurgedHlc { get; init; }

    /// <summary>The actor of the lowest-HLC purge; empty for an owner's delete (X-8).</summary>
    public EntityId? ActorId { get; init; }

    /// <summary>True once any purge of the entity was an expunge (X-1, X-7); then it stays.</summary>
    public required bool Expunged { get; init; }

    public string? ExpungeReason { get; init; }

    public EntityId? ExpungeActorId { get; init; }

    public Hlc? ExpungeHlc { get; init; }

    /// <summary>For a revision or version: the page or document it belongs to (X-6).</summary>
    public EntityRef? StubOwner { get; init; }

    public EntityId? StubParent { get; init; }

    public ValueSet<EntityId>? StubMergedFrom { get; init; }

    /// <summary>For a revision or version: its own HLC.</summary>
    public Hlc? StubHlc { get; init; }

    public SiteId? StubOriginSite { get; init; }

    public IncarnationId? StubOriginIncarnation { get; init; }

    public Sequence? StubOriginSequence { get; init; }

    public override EntityRef Entity => new(EntityType, EntityId);

    /// <summary>The row as the purge set's record of the entity.</summary>
    public PurgeRecord ToRecord()
    {
        var stub = StubOwner is { } owner && StubHlc is { } hlc && StubOriginSite is { } site && StubOriginIncarnation is { } incarnation
            && StubOriginSequence is { } sequence
            ? new RevisionStub(Entity, new RevisionGraphFields(owner, StubParent, StubMergedFrom ?? ValueSet<EntityId>.Empty), hlc, new Coordinates(site, incarnation, sequence))
            : null;
        var expunge = Expunged && ExpungeReason is { } reason && ExpungeActorId is { } actor && ExpungeHlc is { } at
            ? new ExpungeDetails(reason, actor, at)
            : null;
        return new PurgeRecord(Entity, Reason, PurgedHlc, ActorId, Origin, stub, expunge);
    }

    /// <summary>The row that holds a record of the purge set.</summary>
    public static PurgedEntityRow From(PurgeRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new PurgedEntityRow
        {
            EntityId = record.Entity.Id,
            EntityType = record.Entity.Kind,
            Reason = record.Reason,
            PurgedHlc = record.PurgedHlc,
            ActorId = record.ActorId,
            Origin = record.Origin,
            Expunged = record.Expunged,
            ExpungeReason = record.Expunge?.Reason,
            ExpungeActorId = record.Expunge?.ActorId,
            ExpungeHlc = record.Expunge?.Hlc,
            StubOwner = record.Stub?.Graph.Owner,
            StubParent = record.Stub?.Graph.Parent,
            StubMergedFrom = record.Stub?.Graph.MergedFrom,
            StubHlc = record.Stub?.Hlc,
            StubOriginSite = record.Stub?.Origin.Origin,
            StubOriginIncarnation = record.Stub?.Origin.Incarnation,
            StubOriginSequence = record.Stub?.Origin.Sequence,
        };
    }
}
