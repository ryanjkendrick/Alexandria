using System.Text.Json.Serialization;

namespace Alexandria.Core.Storage;

// Replicated rows (data model, "Entities"), with the fields the rules read. Every row records the
// coordinates of the change that created it (N-3). A reference to another replicated row is an
// identifier, never a database constraint (N-5). Nothing here is a count (R-6). A register is a
// value with the HLC of the write that set it (R-1); where fields merge separately their HLCs are
// in FieldHlcs, keyed by the field's name (R-2), and UpdatedHlc is the highest of them.

/// <summary>A replicated row: what it is, and the coordinates of the change that created it (N-3).</summary>
public interface IReplicatedRow
{
    EntityRef Entity { get; }

    SiteId OriginSite { get; }

    IncarnationId OriginIncarnation { get; }

    Sequence OriginSequence { get; }
}

/// <summary>The base of a replicated row: its origin coordinates as three columns (N-3).</summary>
public abstract record ReplicatedRow : IReplicatedRow
{
    [JsonIgnore]
    public abstract EntityRef Entity { get; }

    public SiteId OriginSite { get; init; }

    public IncarnationId OriginIncarnation { get; init; }

    public Sequence OriginSequence { get; init; }

    /// <summary>The coordinates, read from and written to the three columns; set it when creating a row.</summary>
    [JsonIgnore]
    public Coordinates Origin
    {
        get => new(OriginSite, OriginIncarnation, OriginSequence);
        init
        {
            OriginSite = value.Origin;
            OriginIncarnation = value.Incarnation;
            OriginSequence = value.Sequence;
        }
    }
}

/// <summary>
/// A row that two sites, or two incarnations of one site, can create independently, being keyed by
/// a derived identifier or by what it belongs to (N-2). Its coordinates are those of the creation
/// that wins (N-3): the lowest site id, then the lowest HLC, so it keeps that creation's HLC beside
/// them for the next creation to be compared with (D-7).
/// </summary>
public interface IContestedRow : IReplicatedRow
{
    /// <summary>The HLC of the creation whose coordinates the row records.</summary>
    Hlc OriginHlc { get; }
}

/// <summary>
/// <c>Site</c>: one row per site, keyed by its identifier, so two creations of it are one row
/// (N-2). The current incarnation with its adoption HLC (<c>CurrentIncarnationHlc</c>, I-4), the
/// grow-only retired map (I-3), and what the site serves (written only by the site itself, R-7).
/// </summary>
public sealed record SiteRow : ReplicatedRow, IContestedRow
{
    public required Hlc OriginHlc { get; init; }

    public required SiteId Id { get; init; }

    public required string Name { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required IncarnationId CurrentIncarnation { get; init; }

    public required Hlc CurrentIncarnationHlc { get; init; }

    public ValueMap<IncarnationId, Sequence> RetiredIncarnations { get; init; } = ValueMap<IncarnationId, Sequence>.Empty;

    public ValueSet<EntityId> ServedEmbeddingSpaces { get; init; } = ValueSet<EntityId>.Empty;

    public required ValueMap<string, Hlc> FieldHlcs { get; init; }

    public required Hlc UpdatedHlc { get; init; }

    public override EntityRef Entity => new(EntityKind.Site, new EntityId(Id.Value));

    /// <summary>Whether this row shows <paramref name="incarnation"/> as the site's current one: a row that holds none current shows one it holds retired (I-5).</summary>
    public bool IsCurrent(IncarnationId incarnation) => CurrentIncarnation == incarnation && !RetiredIncarnations.ContainsKey(incarnation);
}

/// <summary>A principal's kind. The values are stable codes: a derived identifier is formed from them.</summary>
public enum PrincipalKind
{
    User = 1,
    Group = 2,
}

/// <summary>
/// <c>Principal</c>: a user or group. A local principal's key is a UUID v7 (N-1); a directory
/// principal's is derived from provider, realm and external identifier (N-2).
/// </summary>
public sealed record PrincipalRow : ReplicatedRow, IContestedRow
{
    public required Hlc OriginHlc { get; init; }

    public required EntityId Id { get; init; }

    public required PrincipalKind Kind { get; init; }

    public required string DisplayName { get; init; }

    public string? IdentityProvider { get; init; }

    public string? Realm { get; init; }

    public string? ExternalId { get; init; }

    public required bool IsDisabled { get; init; }

    public required ValueMap<string, Hlc> FieldHlcs { get; init; }

    public required Hlc UpdatedHlc { get; init; }

    public override EntityRef Entity => new(EntityKind.Principal, Id);
}

/// <summary>
/// <c>LocalCredential</c>: the password of a local account, keyed by the principal it belongs to,
/// so two creations at two sites are one row (N-2). An empty hash means no password has been set.
/// </summary>
public sealed record LocalCredentialRow : ReplicatedRow, IContestedRow
{
    public required Hlc OriginHlc { get; init; }

    public required EntityId PrincipalId { get; init; }

    /// <summary>The name its person signs in by, in lower case; null where nobody signs in to it by a name (P-10).</summary>
    public string? SignInName { get; init; }

    public required string PasswordHash { get; init; }

    public required bool IsEnabled { get; init; }

    public required bool IsBreakGlass { get; init; }

    public required bool MustChangePassword { get; init; }

    public required ValueMap<string, Hlc> FieldHlcs { get; init; }

    public required Hlc UpdatedHlc { get; init; }

    public override EntityRef Entity => new(EntityKind.LocalCredential, PrincipalId);
}

/// <summary>A system role. The values are stable codes: a derived identifier is formed from them.</summary>
public enum SystemRole
{
    SystemAdministrator = 1,
    ProjectCreator = 2,
}

/// <summary>
/// <c>RoleAssignment</c>: one row per subject and system role, with an identifier derived from both
/// (N-2, R-3); a revocation writes <see cref="IsRevoked"/> and keeps the row.
/// </summary>
public sealed record RoleAssignmentRow : ReplicatedRow, IContestedRow
{
    public required Hlc OriginHlc { get; init; }

    public required EntityId Id { get; init; }

    public required PrincipalKind SubjectKind { get; init; }

    public required EntityId SubjectId { get; init; }

    public required SystemRole SystemRole { get; init; }

    public required bool IsRevoked { get; init; }

    public required Hlc UpdatedHlc { get; init; }

    public override EntityRef Entity => new(EntityKind.RoleAssignment, Id);
}

public enum ProjectVisibility
{
    Private,
    Internal,
}

/// <summary>
/// <c>Project</c>: its registers, its grow-only set of delete records and its restore register,
/// the inputs of P-3 and P-6. The requested key is the register; the key, the liveness and the
/// unseen-content flag are projections, stored on the row's table but no member of this record, so
/// that nothing reading the row as a rule does can read them (P-1).
/// </summary>
public sealed record ProjectRow : ReplicatedRow
{
    public required EntityId Id { get; init; }

    public required string RequestedKey { get; init; }

    public required string Name { get; init; }

    public required string Description { get; init; }

    public required ProjectVisibility Visibility { get; init; }

    public required bool IsArchived { get; init; }

    public required ValueMap<string, Hlc> FieldHlcs { get; init; }

    public required Hlc UpdatedHlc { get; init; }

    /// <summary>The grow-only set of delete records (R-4, P-6).</summary>
    public ValueSet<ProjectDeleteRecord> Deletes { get; init; } = ValueSet<ProjectDeleteRecord>.Empty;

    /// <summary>The register only a restore writes: the HLC of the restore it holds, the highest (P-6).</summary>
    public Hlc? RestoreHlc { get; init; }

    public override EntityRef Entity => new(EntityKind.Project, Id);
}

public enum AuditClass
{
    Administrative,
    Activity,
}

/// <summary>
/// <c>AuditEvent</c>: immutable (R-5). Its details hold identifiers and enumerated values only (X-9),
/// as JSON.
/// </summary>
public sealed record AuditEventRow : ReplicatedRow
{
    public required EntityId Id { get; init; }

    public required Hlc Hlc { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required AuditClass Class { get; init; }

    public required SiteId SiteId { get; init; }

    public EntityId? ActorId { get; init; }

    public required string Action { get; init; }

    public EntityKind? TargetType { get; init; }

    public EntityId? TargetId { get; init; }

    public required string Details { get; init; }

    public override EntityRef Entity => new(EntityKind.AuditEvent, Id);
}
