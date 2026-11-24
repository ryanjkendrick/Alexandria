namespace Alexandria.Core.Storage;

/// <summary>
/// One row of the change log (<c>Change</c>): the envelope as it travels, with what is site-local
/// beside it: when this site stored it (<c>StoredAt</c>, <c>StoredRunTime</c>, K-2) and what it did
/// with it (<c>Disposition</c>), which is null for the site's own changes and while a change is
/// buffered. The coordinates are unique. Sets, references and graph fields are stored as JSON in
/// the form of <see cref="CoreJson"/>.
/// </summary>
public sealed record ChangeRow
{
    public required ChangeId Id { get; init; }

    public required SiteId OriginSite { get; init; }

    public required IncarnationId OriginIncarnation { get; init; }

    public required Sequence Sequence { get; init; }

    public required Hlc Hlc { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset StoredAt { get; init; }

    public required RunningTime StoredRunTime { get; init; }

    public required EntityKind EntityType { get; init; }

    public required EntityId EntityId { get; init; }

    /// <summary>JSON array of entity references (X-9).</summary>
    public required string PurgeScope { get; init; }

    public required OperationKind Operation { get; init; }

    public string? Payload { get; init; }

    /// <summary>JSON array of entity references (D-1, N-4).</summary>
    public required string Dependencies { get; init; }

    public EntityId? ActorId { get; init; }

    /// <summary>JSON array of content hashes.</summary>
    public required string BlobHashes { get; init; }

    public required bool IsStub { get; init; }

    /// <summary>JSON of the revision's graph fields, for a change about a revision or version (D-3, X-6).</summary>
    public string? RevisionGraph { get; init; }

    public int? RemovalVersion { get; init; }

    public EntityRef? PurgeRoot { get; init; }

    /// <summary>JSON of the stub a purge of a revision or version carries (X-6).</summary>
    public string? PurgedRevision { get; init; }

    /// <summary>JSON of the disposition; null for the site's own changes and while buffered.</summary>
    public string? Disposition { get; init; }

    public Coordinates Coordinates => new(OriginSite, OriginIncarnation, Sequence);

    /// <summary>What this site did with the change, read from its stored form; null for its own changes and while buffered.</summary>
    public ChangeDisposition? StoredDisposition =>
        Disposition is { } text ? CoreJson.Deserialize<DispositionForm>(text).ToDisposition() : null;

    /// <summary>The row with its disposition recorded, or cleared.</summary>
    public ChangeRow WithDisposition(ChangeDisposition? disposition) =>
        this with { Disposition = disposition is null ? null : CoreJson.Serialize(DispositionForm.Of(disposition)) };

    /// <summary>
    /// The row as its stub (X-2, X-5): it keeps its identifier, coordinates, HLC, creation time,
    /// entity, purge scope, operation, graph fields and what this site recorded of it (when and how it
    /// stored it, its disposition), and loses its payload, actor, dependencies and blobs. A purge is
    /// never a stub, and this throws for one.
    /// </summary>
    public ChangeRow AsStub()
    {
        if (Operation == OperationKind.Purge)
        {
            throw new InvalidOperationException("A purge is never a stub (X-2).");
        }

        return this with
        {
            Payload = null,
            ActorId = null,
            Dependencies = CoreJson.Serialize(ValueSet<EntityRef>.Empty),
            BlobHashes = CoreJson.Serialize(ValueSet<ContentHash>.Empty),
            IsStub = true,
        };
    }

    /// <summary>A row for a change, stored now at this site.</summary>
    public static ChangeRow From(ChangeEnvelope change, DateTimeOffset storedAt, RunningTime storedRunTime, ChangeDisposition? disposition = null)
    {
        ArgumentNullException.ThrowIfNull(change);
        return new ChangeRow
        {
            Id = change.Id,
            OriginSite = change.Coordinates.Origin,
            OriginIncarnation = change.Coordinates.Incarnation,
            Sequence = change.Coordinates.Sequence,
            Hlc = change.Hlc,
            CreatedAt = change.CreatedAt,
            StoredAt = storedAt,
            StoredRunTime = storedRunTime,
            EntityType = change.EntityType,
            EntityId = change.EntityId,
            PurgeScope = CoreJson.Serialize(change.PurgeScope.Entities),
            Operation = change.Operation,
            Payload = change.Payload,
            Dependencies = CoreJson.Serialize(change.Dependencies),
            ActorId = change.ActorId,
            BlobHashes = CoreJson.Serialize(change.BlobHashes),
            IsStub = change.IsStub,
            RevisionGraph = change.RevisionGraph is { } graph ? CoreJson.Serialize(new GraphForm(graph.Owner, graph.Parent, graph.MergedFrom)) : null,
            RemovalVersion = change.RemovalVersion?.Value,
            PurgeRoot = change.PurgeRoot,
            PurgedRevision = change.PurgedRevision is { } stub ? CoreJson.Serialize(StubForm.Of(stub)) : null,
        }.WithDisposition(disposition);
    }

    /// <summary>The envelope as stored; the disposition is site-local and not part of it.</summary>
    public ChangeEnvelope ToEnvelope()
    {
        var graph = RevisionGraph is { } text ? CoreJson.Deserialize<GraphForm>(text) : null;
        return new ChangeEnvelope(
            Id,
            Coordinates,
            Hlc,
            CreatedAt,
            EntityType,
            EntityId,
            new PurgeScope(CoreJson.Deserialize<ValueSet<EntityRef>>(PurgeScope)),
            Operation,
            Payload,
            CoreJson.Deserialize<ValueSet<EntityRef>>(Dependencies),
            ActorId,
            CoreJson.Deserialize<ValueSet<ContentHash>>(BlobHashes),
            IsStub,
            graph is null ? null : new RevisionGraphFields(graph.Owner, graph.Parent, graph.MergedFrom),
            RemovalVersion is { } version ? new RemovalVersion(version) : null,
            PurgeRoot,
            PurgedRevision is { } stub ? CoreJson.Deserialize<StubForm>(stub).ToStub() : null);
    }

    private sealed record GraphForm(EntityRef Owner, EntityId? Parent, ValueSet<EntityId> MergedFrom);

    /// <summary>The stored form of the stub a purge of a revision or version carries (X-6).</summary>
    private sealed record StubForm(EntityRef Revision, EntityRef Owner, EntityId? Parent, ValueSet<EntityId> MergedFrom, Hlc Hlc, Coordinates Origin)
    {
        public static StubForm Of(RevisionStub stub) =>
            new(stub.Revision, stub.Graph.Owner, stub.Graph.Parent, stub.Graph.MergedFrom, stub.Hlc, stub.Origin);

        public RevisionStub ToStub() => new(Revision, new RevisionGraphFields(Owner, Parent, MergedFrom), Hlc, Origin);
    }

    /// <summary>The stored form of a disposition: its kind, and the step of D-4 or the reason of a rejection.</summary>
    private sealed record DispositionForm(DispositionKind Kind, int? DiscardStep, RejectionReason? Rejection)
    {
        public static DispositionForm Of(ChangeDisposition disposition) =>
            new(disposition.Kind, disposition.DiscardStep, disposition.Rejection);

        public ChangeDisposition ToDisposition() => new(Kind, DiscardStep, Rejection);
    }
}
