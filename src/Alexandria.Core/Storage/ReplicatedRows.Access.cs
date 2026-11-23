namespace Alexandria.Core.Storage;

// The replicated rows of access and policy (data model, "Identity" and "Assistant"): memberships,
// model profiles and the policies that restrict them. A collection that grants is one relation row
// per member (R-8), each with an identifier derived from what it relates (N-2) and a removed value
// written to its register (R-3); a row keyed by what it belongs to is one row wherever it is
// created (N-2). Global settings are here too, keyed by name.

/// <summary>A role in a project. <see cref="None"/> is the removed value (R-3).</summary>
public enum ProjectRole
{
    None,
    Viewer,
    Contributor,
    Editor,
    Admin,
}

/// <summary><c>ProjectMembership</c>: one row per project and principal; removal writes <see cref="ProjectRole.None"/>.</summary>
public sealed record ProjectMembershipRow : ReplicatedRow, IContestedRow
{
    public required Hlc OriginHlc { get; init; }

    public required EntityId Id { get; init; }

    public required EntityId ProjectId { get; init; }

    public required EntityId PrincipalId { get; init; }

    public required ProjectRole Role { get; init; }

    public required Hlc UpdatedHlc { get; init; }

    public override EntityRef Entity => new(EntityKind.ProjectMembership, Id);
}

/// <summary><c>LocalGroupMembership</c>: one row per local group and member; removal writes <see cref="IsMember"/> false.</summary>
public sealed record LocalGroupMembershipRow : ReplicatedRow, IContestedRow
{
    public required Hlc OriginHlc { get; init; }

    public required EntityId Id { get; init; }

    public required EntityId GroupId { get; init; }

    public required EntityId MemberId { get; init; }

    public required bool IsMember { get; init; }

    public required Hlc UpdatedHlc { get; init; }

    public override EntityRef Entity => new(EntityKind.LocalGroupMembership, Id);
}

public enum ModelRole
{
    Chat,
    Embedding,
    Rerank,
}

public enum ModelBackend
{
    Builtin,
    External,
}

/// <summary>
/// <c>ModelProfile</c>: one exact model identity, retired and never deleted (R-3). Which profile a
/// site offers by default is a site setting, not a field here (R-7).
/// </summary>
public sealed record ModelProfileRow : ReplicatedRow
{
    public required EntityId Id { get; init; }

    public required string Name { get; init; }

    public required ModelRole Role { get; init; }

    public required ModelBackend Backend { get; init; }

    /// <summary>The model file hash of a built-in profile, or the endpoint identity of an external one.</summary>
    public required string ModelIdentity { get; init; }

    public EntityId? EmbeddingSpaceId { get; init; }

    public required bool IsRetired { get; init; }

    public required bool IdentityVerified { get; init; }

    public required ValueMap<string, Hlc> FieldHlcs { get; init; }

    public required Hlc UpdatedHlc { get; init; }

    public override EntityRef Entity => new(EntityKind.ModelProfile, Id);
}

/// <summary><c>ProjectModelPolicy</c>: keyed by its project; its allow-list is rows, not a list (R-8).</summary>
public sealed record ProjectModelPolicyRow : ReplicatedRow, IContestedRow
{
    public required Hlc OriginHlc { get; init; }

    public required EntityId ProjectId { get; init; }

    public required bool IsRestricted { get; init; }

    public EntityId? DefaultProfileId { get; init; }

    public required ValueMap<string, Hlc> FieldHlcs { get; init; }

    public required Hlc UpdatedHlc { get; init; }

    public override EntityRef Entity => new(EntityKind.ProjectModelPolicy, ProjectId);
}

/// <summary><c>ProjectModelPolicyEntry</c>: one row per project and profile; removal writes <see cref="IsAllowed"/> false.</summary>
public sealed record ProjectModelPolicyEntryRow : ReplicatedRow, IContestedRow
{
    public required Hlc OriginHlc { get; init; }

    public required EntityId Id { get; init; }

    public required EntityId ProjectId { get; init; }

    public required EntityId ProfileId { get; init; }

    public required bool IsAllowed { get; init; }

    public required Hlc UpdatedHlc { get; init; }

    public override EntityRef Entity => new(EntityKind.ProjectModelPolicyEntry, Id);
}

/// <summary><c>ModelProfileAccess</c>: keyed by its profile; its admitted principals are rows (R-8).</summary>
public sealed record ModelProfileAccessRow : ReplicatedRow, IContestedRow
{
    public required Hlc OriginHlc { get; init; }

    public required EntityId ProfileId { get; init; }

    public required bool IsRestricted { get; init; }

    public required Hlc UpdatedHlc { get; init; }

    public override EntityRef Entity => new(EntityKind.ModelProfileAccess, ProfileId);
}

/// <summary><c>ModelProfileAccessEntry</c>: one row per profile and principal; removal writes <see cref="IsAllowed"/> false.</summary>
public sealed record ModelProfileAccessEntryRow : ReplicatedRow, IContestedRow
{
    public required Hlc OriginHlc { get; init; }

    public required EntityId Id { get; init; }

    public required EntityId ProfileId { get; init; }

    public required EntityId PrincipalId { get; init; }

    public required bool IsAllowed { get; init; }

    public required Hlc UpdatedHlc { get; init; }

    public override EntityRef Entity => new(EntityKind.ModelProfileAccessEntry, Id);
}

/// <summary>
/// <c>GlobalSetting</c>: a register per key (R-1), its identifier derived from the key (N-2). A
/// setting of one site is a site setting, which is site-local (R-7).
/// </summary>
public sealed record GlobalSettingRow : ReplicatedRow, IContestedRow
{
    public required Hlc OriginHlc { get; init; }

    public required EntityId Id { get; init; }

    public required string Key { get; init; }

    public required string Value { get; init; }

    public required Hlc UpdatedHlc { get; init; }

    public override EntityRef Entity => new(EntityKind.Setting, Id);
}
