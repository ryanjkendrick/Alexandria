namespace Alexandria.Core;

/// <summary>
/// A change as it travels and is stored (<c>Change</c>), less what is site-local: the receiver's
/// <c>StoredAt</c>, <c>StoredRunTime</c> and <c>Disposition</c>. The invariants:
/// <list type="bullet">
/// <item>The HLC is stamped by the change's origin incarnation (T-2, T-3).</item>
/// <item>A stub (X-2, ruling M7) keeps the identifier, coordinates, HLC, creation time, entity
/// type, entity, purge scope and operation, and no blob, actor or dependency. X-2 gives a revision's
/// or version's stub a payload of exactly its graph fields (X-6): that payload is represented by
/// <see cref="RevisionGraph"/>, and <see cref="Payload"/> is null on every stub. A purge is never a
/// stub.</item>
/// <item>A purge (X-1, X-9, D-9) has an empty scope, its entity type is the kind of the purged
/// entity, and it carries its removal version and the root whose lock it takes: the entity itself
/// for a project, page, document or conversation, the page for an attachment, the owner for a
/// revision or version. The purge of a revision or version carries the revision's stub, with the
/// revision's own HLC and coordinates (X-6).</item>
/// <item>Any other change about a revision or version carries its graph fields (D-3).</item>
/// </list>
/// Construction throws on a change that breaks these invariants. The rules name no disposition for
/// such a change: one that cannot be constructed has failed in transport or in the code that built
/// it, outside the rules, and never reaches judgement.
/// </summary>
public sealed record ChangeEnvelope
{
    public ChangeEnvelope(
        ChangeId id,
        Coordinates coordinates,
        Hlc hlc,
        DateTimeOffset createdAt,
        EntityKind entityType,
        EntityId entityId,
        PurgeScope purgeScope,
        OperationKind operation,
        string? payload,
        ValueSet<EntityRef> dependencies,
        EntityId? actorId,
        ValueSet<ContentHash> blobHashes,
        bool isStub,
        RevisionGraphFields? revisionGraph = null,
        RemovalVersion? removalVersion = null,
        EntityRef? purgeRoot = null,
        RevisionStub? purgedRevision = null)
    {
        ArgumentNullException.ThrowIfNull(purgeScope);
        ArgumentNullException.ThrowIfNull(dependencies);
        ArgumentNullException.ThrowIfNull(blobHashes);

        if (hlc.Site != coordinates.Origin || hlc.Incarnation != coordinates.Incarnation)
        {
            throw new ArgumentException("A change's HLC is stamped by its origin incarnation (T-2, T-3).", nameof(hlc));
        }

        var isPurge = operation == OperationKind.Purge;
        if (isStub && (isPurge || payload is not null || blobHashes.Count != 0 || actorId is not null
            || dependencies.Count != 0))
        {
            throw new ArgumentException(
                "A stub has no payload, blob, actor or dependency, and a purge is never a stub (X-2, M7).");
        }

        var entity = new EntityRef(entityType, entityId);
        if (isPurge)
        {
            CheckPurge(entity, purgeScope, removalVersion, purgeRoot, revisionGraph, purgedRevision);
        }
        else
        {
            if (removalVersion is not null || purgeRoot is not null || purgedRevision is not null)
            {
                throw new ArgumentException("Only a purge carries a removal version, a root and a purged revision's stub.");
            }

            if (entityType.IsRevisionKind != (revisionGraph is not null))
            {
                throw new ArgumentException(
                    "A change about a revision or version, and only one, carries its graph fields (D-3, X-6).");
            }

            if (revisionGraph is not null && revisionGraph.Owner.Kind != entityType.OwnerKind)
            {
                throw new ArgumentException($"A {entityType} belongs to a {entityType.OwnerKind}.", nameof(revisionGraph));
            }
        }

        Id = id;
        Coordinates = coordinates;
        Hlc = hlc;
        CreatedAt = createdAt;
        EntityType = entityType;
        EntityId = entityId;
        PurgeScope = purgeScope;
        Operation = operation;
        Payload = payload;
        Dependencies = dependencies;
        ActorId = actorId;
        BlobHashes = blobHashes;
        IsStub = isStub;
        RevisionGraph = revisionGraph;
        RemovalVersion = removalVersion;
        PurgeRoot = purgeRoot;
        PurgedRevision = purgedRevision;
    }

    public ChangeId Id { get; }

    public Coordinates Coordinates { get; }

    public Hlc Hlc { get; }

    /// <summary>The origin's wall-clock time when the change was made; kept on a stub. Lag uses it (T-7).</summary>
    public DateTimeOffset CreatedAt { get; }

    public EntityKind EntityType { get; }

    public EntityId EntityId { get; }

    public EntityRef Entity => new(EntityType, EntityId);

    public PurgeScope PurgeScope { get; }

    public OperationKind Operation { get; }

    public ChangeType Type => new(EntityType, Operation);

    /// <summary>The new state as JSON; null on every stub (a revision stub's payload is <see cref="RevisionGraph"/>).</summary>
    public string? Payload { get; }

    /// <summary>Entities the change requires to exist, live, tombstoned or purged (D-1, D-2). Never changes (N-4).</summary>
    public ValueSet<EntityRef> Dependencies { get; }

    /// <summary>Empty on a stub, and on the purge that is an owner's deletion of their own conversation.</summary>
    public EntityId? ActorId { get; }

    public ValueSet<ContentHash> BlobHashes { get; }

    public bool IsStub { get; }

    /// <summary>For a change about a revision or version other than its purge: owner and edges, kept on a stub too.</summary>
    public RevisionGraphFields? RevisionGraph { get; }

    /// <summary>On a purge only: the removal version its origin implements for the entity type (D-9).</summary>
    public RemovalVersion? RemovalVersion { get; }

    /// <summary>On a purge only: the project, page, document or conversation whose lock it takes.</summary>
    public EntityRef? PurgeRoot { get; }

    /// <summary>On the purge of a revision or version only: the stub it carries (X-6).</summary>
    public RevisionStub? PurgedRevision { get; }

    /// <summary>
    /// The stub of this change (X-2, X-5): its identifier, coordinates, HLC, creation time, entity
    /// type, entity, purge scope and operation, and for a revision or version its graph fields; no
    /// payload, actor, dependency or blob. A stub is its own stub. A purge has none: it is never a
    /// stub, and this throws.
    /// </summary>
    public ChangeEnvelope ToStub() =>
        IsStub
            ? this
            : new ChangeEnvelope(
                Id,
                Coordinates,
                Hlc,
                CreatedAt,
                EntityType,
                EntityId,
                PurgeScope,
                Operation,
                payload: null,
                ValueSet<EntityRef>.Empty,
                actorId: null,
                ValueSet<ContentHash>.Empty,
                isStub: true,
                RevisionGraph);

    /// <summary>The change with another payload, as a purge leaves a message whose citation's quoted text it blanked (X-5).</summary>
    public ChangeEnvelope WithPayload(string? payload) =>
        new(Id, Coordinates, Hlc, CreatedAt, EntityType, EntityId, PurgeScope, Operation, payload, Dependencies, ActorId, BlobHashes, IsStub, RevisionGraph, RemovalVersion, PurgeRoot, PurgedRevision);

    private static void CheckPurge(
        EntityRef entity,
        PurgeScope scope,
        RemovalVersion? removalVersion,
        EntityRef? purgeRoot,
        RevisionGraphFields? revisionGraph,
        RevisionStub? purgedRevision)
    {
        if (!scope.IsEmpty)
        {
            throw new ArgumentException("A purge has an empty purge scope (X-9).", nameof(scope));
        }

        if (!entity.Kind.IsPurgeable)
        {
            throw new ArgumentException($"{entity.Kind} cannot be purged; a purge's entity type is the purged kind.");
        }

        if (removalVersion is null || purgeRoot is not { } root)
        {
            throw new ArgumentException("A purge carries its removal version (D-9) and the root it locks.");
        }

        if (revisionGraph is not null)
        {
            throw new ArgumentException("A purge carries the revision's stub, not bare graph fields (X-6).");
        }

        if (entity.Kind.IsRevisionKind != (purgedRevision is not null))
        {
            throw new ArgumentException("The purge of a revision or version, and only one, carries its stub (X-6).");
        }

        if (purgedRevision is not null && purgedRevision.Revision != entity)
        {
            throw new ArgumentException("The stub a purge carries is the purged revision's own.", nameof(purgedRevision));
        }

        var expectedRoot = entity.Kind.IsRevisionKind
            ? purgedRevision!.Graph.Owner.Kind
            : entity.Kind == EntityKind.Attachment ? EntityKind.Page : entity.Kind;
        var sameEntity = entity.Kind.IsRevisionKind
            ? root == purgedRevision!.Graph.Owner
            : entity.Kind == EntityKind.Attachment || root == entity;
        if (root.Kind != expectedRoot || !sameEntity)
        {
            throw new ArgumentException(
                $"The root of a purge of a {entity.Kind} is {(entity.Kind.IsRevisionKind ? "its owner" : expectedRoot)}.",
                nameof(purgeRoot));
        }
    }
}
