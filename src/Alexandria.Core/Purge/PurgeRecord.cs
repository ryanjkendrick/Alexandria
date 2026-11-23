namespace Alexandria.Core;

/// <summary>
/// One row of the grow-only purge set (<c>PurgedEntity</c>, X-1), keyed by entity. Its fields are
/// the merged result of every purge of the entity a site has seen: <see cref="PurgedHlc"/>, the
/// reason, the actor, the coordinates and the stub of the lowest-HLC purge; <see cref="Expunged"/>
/// once any of them was an expunge, with the reason, actor and HLC of the lowest-HLC expunge.
/// The merge itself is X-1, not a property of this type; the invariants below are the shapes a
/// merged row can have.
/// </summary>
public sealed record PurgeRecord
{
    public PurgeRecord(
        EntityRef entity,
        PurgeReason reason,
        Hlc purgedHlc,
        EntityId? actorId,
        Coordinates origin,
        RevisionStub? stub = null,
        ExpungeDetails? expunge = null)
    {
        if (!entity.Kind.IsPurgeable)
        {
            throw new ArgumentException($"{entity.Kind} cannot be purged.", nameof(entity));
        }

        if (purgedHlc.Site != origin.Origin || purgedHlc.Incarnation != origin.Incarnation)
        {
            throw new ArgumentException("The coordinates are those of the lowest-HLC purge, which stamped PurgedHlc.");
        }

        if (reason == PurgeReason.OwnerDelete && (entity.Kind != EntityKind.Conversation || actorId is not null))
        {
            throw new ArgumentException("An owner's delete is of a conversation and records no actor (X-8).");
        }

        if (reason == PurgeReason.Retention
            && entity.Kind != EntityKind.Project && entity.Kind != EntityKind.Page && entity.Kind != EntityKind.Document)
        {
            throw new ArgumentException(
                "Retention purges whole pages, documents and projects only (X-3, X-6, X-8, ruling Q10).");
        }

        if (entity.Kind.IsRevisionKind != (stub is not null))
        {
            throw new ArgumentException("The purge of a revision or version carries its stub, and only then (X-6).");
        }

        if (stub is not null && stub.Revision != entity)
        {
            throw new ArgumentException("The stub is the purged revision's own.", nameof(stub));
        }

        if (reason == PurgeReason.Expunge
            && (expunge is null || expunge.Hlc != purgedHlc || actorId != expunge.ActorId))
        {
            throw new ArgumentException(
                "When the lowest-HLC purge is an expunge it is also the lowest expunge, with the same actor.");
        }

        if (expunge is not null && expunge.Hlc < purgedHlc)
        {
            throw new ArgumentException("No purge of the entity is lower than PurgedHlc, expunges included.");
        }

        Entity = entity;
        Reason = reason;
        PurgedHlc = purgedHlc;
        ActorId = actorId;
        Origin = origin;
        Stub = stub;
        Expunge = expunge;
    }

    public EntityRef Entity { get; }

    public PurgeReason Reason { get; }

    public Hlc PurgedHlc { get; }

    /// <summary>The actor of the lowest-HLC purge; empty for an owner's delete.</summary>
    public EntityId? ActorId { get; }

    /// <summary>The coordinates of the lowest-HLC purge (X-1).</summary>
    public Coordinates Origin { get; }

    /// <summary>For a revision or version, the stub of X-6.</summary>
    public RevisionStub? Stub { get; }

    /// <summary>Present once any purge of the entity was an expunge (X-1, X-7); then it stays.</summary>
    public ExpungeDetails? Expunge { get; }

    public bool Expunged => Expunge is not null;

    /// <summary>
    /// X-1: the row of an entity after a purge of it is merged into the row held. The lowest
    /// <see cref="PurgedHlc"/> of the two keeps its reason, actor, coordinates and stub; the expunge
    /// details are those of the lower of the two expunges, when either is one. The merge is
    /// commutative, associative and idempotent, so two sites that see the same purges in any order
    /// end with the same row. No HLC decides whether the entity is purged: both rows say it is.
    /// </summary>
    public static PurgeRecord Merge(PurgeRecord held, PurgeRecord incoming)
    {
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(incoming);
        if (held.Entity != incoming.Entity)
        {
            throw new ArgumentException($"A purge of {incoming.Entity} cannot be merged into the row of {held.Entity}.", nameof(incoming));
        }

        var lower = incoming.PurgedHlc < held.PurgedHlc ? incoming : held;
        var expunge = (held.Expunge, incoming.Expunge) switch
        {
            (null, var only) => only,
            (var only, null) => only,
            ({ } a, { } b) => b.Hlc < a.Hlc ? b : a,
        };
        return new PurgeRecord(lower.Entity, lower.Reason, lower.PurgedHlc, lower.ActorId, lower.Origin, lower.Stub, expunge);
    }
}

/// <summary>The lowest-HLC expunge of an entity: its typed reason, its actor and its HLC (X-1, X-7).</summary>
public sealed record ExpungeDetails
{
    public ExpungeDetails(string reason, EntityId actorId, Hlc hlc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Reason = reason;
        ActorId = actorId;
        Hlc = hlc;
    }

    public string Reason { get; }

    public EntityId ActorId { get; }

    public Hlc Hlc { get; }
}
