using Alexandria.Core;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Changes;

// The payloads of the changes this build writes: JSON of the new state, in the form of CoreJson.
// A change carries its coordinates, HLC, creation time and actor on the envelope; a payload holds
// only the row's own fields. The applier (P0-9) builds the row from the envelope and its payload.

/// <summary><c>Site.Create</c> and <c>Site.Update</c>: the site row as its site writes it.</summary>
public sealed record SitePayload(
    string Name,
    DateTimeOffset CreatedAt,
    IncarnationId CurrentIncarnation,
    ValueMap<IncarnationId, Sequence> RetiredIncarnations,
    ValueSet<EntityId> ServedEmbeddingSpaces);

/// <summary><c>Principal.Create</c>.</summary>
public sealed record PrincipalPayload(
    PrincipalKind Kind,
    string DisplayName,
    string? IdentityProvider,
    string? Realm,
    string? ExternalId,
    bool IsDisabled);

/// <summary><c>LocalCredential.Create</c>.</summary>
public sealed record LocalCredentialPayload(string PasswordHash, bool IsEnabled, bool IsBreakGlass, bool MustChangePassword);

/// <summary><c>RoleAssignment.Create</c>.</summary>
public sealed record RoleAssignmentPayload(PrincipalKind SubjectKind, EntityId SubjectId, SystemRole SystemRole, bool IsRevoked);

/// <summary><c>Project.Create</c>.</summary>
public sealed record ProjectPayload(string RequestedKey, string Name, string Description, ProjectVisibility Visibility, bool IsArchived);

/// <summary><c>AuditEvent.Create</c>. Details hold identifiers and enumerated values only (X-9).</summary>
public sealed record AuditEventPayload(AuditClass Class, SiteId SiteId, string Action, EntityKind? TargetType, EntityId? TargetId, string Details);
