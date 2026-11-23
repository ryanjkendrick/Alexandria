using System.Text.Json.Serialization;

namespace Alexandria.Core.Storage;

// The replicated rows of content (data model, "Portal"): pages and their revisions, documents and
// their versions, attachments, labels and their assignments, with the delete records and restore
// registers the liveness projections read; stubs arrive with P0-13. The projected columns of a
// page or a document (P-2, P-5) are stored on its table but are no member of these records: a rule
// reads and writes rows, and so can read no projection (P-1).

/// <summary>
/// <c>Page</c>: the tree node. <see cref="ProjectId"/>, <see cref="RequestedParentId"/>,
/// <see cref="Title"/> and <see cref="Position"/> are registers with their own HLCs (R-2), and
/// <see cref="ProjectIdOrigin"/> is the coordinates of the write the <c>ProjectId</c> register holds,
/// not of the write last applied (N-3). <see cref="Deletes"/> and <see cref="RestoreHlc"/> are the
/// inputs of its liveness (P-5) beside its revision graph.
/// </summary>
public sealed record PageRow : ReplicatedRow
{
    public required EntityId Id { get; init; }

    public required EntityId ProjectId { get; init; }

    public SiteId ProjectIdOriginSite { get; init; }

    public IncarnationId ProjectIdOriginIncarnation { get; init; }

    public Sequence ProjectIdOriginSequence { get; init; }

    /// <summary>The coordinates of the write the <c>ProjectId</c> register holds, as three columns.</summary>
    [JsonIgnore]
    public Coordinates ProjectIdOrigin
    {
        get => new(ProjectIdOriginSite, ProjectIdOriginIncarnation, ProjectIdOriginSequence);
        init
        {
            ProjectIdOriginSite = value.Origin;
            ProjectIdOriginIncarnation = value.Incarnation;
            ProjectIdOriginSequence = value.Sequence;
        }
    }

    /// <summary>The requested parent page; null is the project's root (P-2).</summary>
    public EntityId? RequestedParentId { get; init; }

    public required string Title { get; init; }

    /// <summary>The position among siblings; empty when none was given.</summary>
    public required string Position { get; init; }

    public required ValueMap<string, Hlc> FieldHlcs { get; init; }

    public required Hlc UpdatedHlc { get; init; }

    /// <summary>The grow-only set of delete records (R-4, P-5).</summary>
    public ValueSet<ContentDeleteRecord> Deletes { get; init; } = ValueSet<ContentDeleteRecord>.Empty;

    /// <summary>The register only a restore writes: the HLC of the restore it holds, the highest (P-5).</summary>
    public Hlc? RestoreHlc { get; init; }

    public override EntityRef Entity => new(EntityKind.Page, Id);
}

/// <summary>
/// <c>PageRevision</c>: immutable (R-5). Its parent and merged-from edges form the revision graph
/// (P-4, D-3).
/// </summary>
public sealed record PageRevisionRow : ReplicatedRow
{
    public required EntityId Id { get; init; }

    public required EntityId PageId { get; init; }

    public EntityId? ParentRevisionId { get; init; }

    public required ValueSet<EntityId> MergedFromRevisionIds { get; init; }

    public EntityId? AuthorId { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required Hlc Hlc { get; init; }

    public required string Markdown { get; init; }

    public override EntityRef Entity => new(EntityKind.PageRevision, Id);
}

/// <summary>
/// <c>Document</c>: an uploaded file with a version history; its metadata and its <c>ProjectId</c>
/// are registers (R-2), with <see cref="ProjectIdOrigin"/> as for a page (N-3).
/// </summary>
public sealed record DocumentRow : ReplicatedRow
{
    public required EntityId Id { get; init; }

    public required EntityId ProjectId { get; init; }

    public SiteId ProjectIdOriginSite { get; init; }

    public IncarnationId ProjectIdOriginIncarnation { get; init; }

    public Sequence ProjectIdOriginSequence { get; init; }

    /// <summary>The coordinates of the write the <c>ProjectId</c> register holds, as three columns.</summary>
    [JsonIgnore]
    public Coordinates ProjectIdOrigin
    {
        get => new(ProjectIdOriginSite, ProjectIdOriginIncarnation, ProjectIdOriginSequence);
        init
        {
            ProjectIdOriginSite = value.Origin;
            ProjectIdOriginIncarnation = value.Incarnation;
            ProjectIdOriginSequence = value.Sequence;
        }
    }

    public required string FolderPath { get; init; }

    public required string Title { get; init; }

    public required ValueMap<string, Hlc> FieldHlcs { get; init; }

    public required Hlc UpdatedHlc { get; init; }

    /// <summary>The grow-only set of delete records, whose heads are versions (R-4, P-5).</summary>
    public ValueSet<ContentDeleteRecord> Deletes { get; init; } = ValueSet<ContentDeleteRecord>.Empty;

    /// <summary>The register only a restore writes (P-5).</summary>
    public Hlc? RestoreHlc { get; init; }

    public override EntityRef Entity => new(EntityKind.Document, Id);
}

/// <summary><c>DocumentVersion</c>: immutable (R-5); its bytes are a blob named by its hash.</summary>
public sealed record DocumentVersionRow : ReplicatedRow
{
    public required EntityId Id { get; init; }

    public required EntityId DocumentId { get; init; }

    public EntityId? ParentVersionId { get; init; }

    public required ValueSet<EntityId> MergedFromVersionIds { get; init; }

    public required ContentHash BlobHash { get; init; }

    public required string FileName { get; init; }

    public required string MediaType { get; init; }

    /// <summary>The size of the version's bytes, a property of the immutable blob and not a count (R-6).</summary>
    public required long SizeBytes { get; init; }

    public EntityId? UploaderId { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required Hlc Hlc { get; init; }

    public override EntityRef Entity => new(EntityKind.DocumentVersion, Id);
}

/// <summary>
/// <c>Attachment</c>: a file attached to a page. It has no revision graph, so its liveness is two
/// registers that each keep their maximum (P-7): <see cref="DeletedHlc"/>, with the coordinates and
/// the origin's creation time of the delete it holds, and <see cref="RestoreHlc"/>.
/// </summary>
public sealed record AttachmentRow : ReplicatedRow
{
    public required EntityId Id { get; init; }

    public required EntityId PageId { get; init; }

    public required ContentHash BlobHash { get; init; }

    public required string FileName { get; init; }

    public required string MediaType { get; init; }

    /// <summary>The HLC of the delete the register holds, the highest; null while none.</summary>
    public Hlc? DeletedHlc { get; init; }

    public SiteId? DeletedOriginSite { get; init; }

    public IncarnationId? DeletedOriginIncarnation { get; init; }

    public Sequence? DeletedOriginSequence { get; init; }

    /// <summary>The origin's wall-clock creation time of the delete the register holds (K-2).</summary>
    public DateTimeOffset? DeletedCreatedAt { get; init; }

    /// <summary>The coordinates of the delete the register holds, as three columns.</summary>
    [JsonIgnore]
    public Coordinates? DeletedOrigin
    {
        get => DeletedOriginSite is { } site && DeletedOriginIncarnation is { } incarnation && DeletedOriginSequence is { } sequence
            ? new Coordinates(site, incarnation, sequence)
            : null;
        init
        {
            DeletedOriginSite = value?.Origin;
            DeletedOriginIncarnation = value?.Incarnation;
            DeletedOriginSequence = value?.Sequence;
        }
    }

    /// <summary>The HLC of the restore the register holds, the highest; null while none.</summary>
    public Hlc? RestoreHlc { get; init; }

    public override EntityRef Entity => new(EntityKind.Attachment, Id);
}

/// <summary><c>Label</c>: its identifier is derived from its normalised name (N-2).</summary>
public sealed record LabelRow : ReplicatedRow, IContestedRow
{
    public required Hlc OriginHlc { get; init; }

    public required EntityId Id { get; init; }

    public required string Name { get; init; }

    public override EntityRef Entity => new(EntityKind.Label, Id);
}

/// <summary>
/// <c>LabelAssignment</c>: one row per label and target, its identifier derived from both (N-2);
/// removing a label writes <see cref="IsAssigned"/> false and keeps the row (R-3).
/// </summary>
public sealed record LabelAssignmentRow : ReplicatedRow, IContestedRow
{
    public required Hlc OriginHlc { get; init; }

    public required EntityId Id { get; init; }

    public required EntityId LabelId { get; init; }

    /// <summary>The page or document labelled.</summary>
    public required EntityRef Target { get; init; }

    public required bool IsAssigned { get; init; }

    public required Hlc UpdatedHlc { get; init; }

    public override EntityRef Entity => new(EntityKind.LabelAssignment, Id);
}
