namespace Alexandria.Core;

/// <summary>
/// A change as it travels and is stored (<c>Change</c>), less the receiver's own
/// <c>StoredAt</c> and <c>StoredRunTime</c>, which are site-local readings and not part of the
/// change. The invariants are those of X-2 (a stub keeps the identifier, coordinates, HLC, entity
/// type, entity, purge scope and operation, and for a revision the graph fields of X-6, and has no
/// payload and names no blob), of X-9 (a purge has an empty scope) and of D-9 (a purge carries its
/// removal version), and the root a purge names for its lock.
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
        EntityRef? purgeRoot = null)
    {
        ArgumentNullException.ThrowIfNull(purgeScope);
        ArgumentNullException.ThrowIfNull(dependencies);
        ArgumentNullException.ThrowIfNull(blobHashes);

        if (hlc.Site != coordinates.Origin || hlc.Incarnation != coordinates.Incarnation)
        {
            throw new ArgumentException("A change's HLC is stamped by its origin incarnation (T-2, T-3).", nameof(hlc));
        }

        var isPurge = operation == OperationKind.Purge;
        if (isStub && (isPurge || payload is not null || blobHashes.Count != 0))
        {
            throw new ArgumentException("A stub has no payload and names no blob, and a purge is never a stub (X-2).");
        }

        if (isPurge)
        {
            if (!purgeScope.IsEmpty)
            {
                throw new ArgumentException("A purge has an empty purge scope (X-9).", nameof(purgeScope));
            }

            if (!entityType.IsPurgeable)
            {
                throw new ArgumentException($"{entityType} cannot be purged.", nameof(entityType));
            }

            if (removalVersion is null || purgeRoot is null)
            {
                throw new ArgumentException("A purge carries its removal version (D-9) and the root it locks.");
            }

            var root = purgeRoot.Value.Kind;
            if (root != EntityKind.Project && root != EntityKind.Page && root != EntityKind.Document
                && root != EntityKind.Conversation)
            {
                throw new ArgumentException("A root is a project, page, document or conversation.", nameof(purgeRoot));
            }
        }
        else if (removalVersion is not null || purgeRoot is not null)
        {
            throw new ArgumentException("Only a purge carries a removal version and a root.");
        }

        if (revisionGraph is not null && !entityType.IsRevisionKind)
        {
            throw new ArgumentException("Only a revision or version has graph fields (X-6).", nameof(revisionGraph));
        }

        if (entityType.IsRevisionKind && (operation == OperationKind.AddRevision || isPurge) && revisionGraph is null)
        {
            throw new ArgumentException("A revision's creation and its purge carry its graph fields (D-3, X-6).");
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
    }

    public ChangeId Id { get; }

    public Coordinates Coordinates { get; }

    public Hlc Hlc { get; }

    /// <summary>The origin's wall-clock time when the change was made. Lag uses it; T-7 forbids reading the HLC instead.</summary>
    public DateTimeOffset CreatedAt { get; }

    public EntityKind EntityType { get; }

    public EntityId EntityId { get; }

    public EntityRef Entity => new(EntityType, EntityId);

    public PurgeScope PurgeScope { get; }

    public OperationKind Operation { get; }

    public ChangeType Type => new(EntityType, Operation);

    /// <summary>The new state as JSON; absent on a stub. Its shape is defined by the handlers.</summary>
    public string? Payload { get; }

    /// <summary>Entities the change requires to exist, live, tombstoned or purged (D-1, D-2). Never changes (N-4).</summary>
    public ValueSet<EntityRef> Dependencies { get; }

    /// <summary>Empty on the purge that is an owner's deletion of their own conversation.</summary>
    public EntityId? ActorId { get; }

    public ValueSet<ContentHash> BlobHashes { get; }

    public bool IsStub { get; }

    /// <summary>For a revision or version: owner, parent and merged-from edges, kept on a stub too.</summary>
    public RevisionGraphFields? RevisionGraph { get; }

    /// <summary>On a purge only: the removal version its origin implements for the entity type (D-9).</summary>
    public RemovalVersion? RemovalVersion { get; }

    /// <summary>On a purge only: the project, page, document or conversation whose lock it takes.</summary>
    public EntityRef? PurgeRoot { get; }
}
