namespace Alexandria.Simulation;

// ---- Principals, credentials, relations, profiles, policies, audit -------------------------

/// <summary>
/// Creates a principal. A directory principal's identifier is derived from provider, realm and
/// external identifier (N-2), so the same one created at two sites is one row; a local one is a
/// UUID v7 (N-1).
/// Logs: <c>Principal.Create</c>; for a directory principal the site already holds, nothing, or a
/// <c>Principal.Update</c> of the registers that differ (N-2).
/// </summary>
public sealed record CreatePrincipal(SiteRef Site, EntityRef Actor, PrincipalSpec Principal)
    : SiteWrite<EntityRef>(Site, Actor);

/// <summary>
/// Writes principal registers. Disabling writes <c>IsDisabled</c> (R-3).
/// Logs: <c>Principal.Update</c>.
/// </summary>
public sealed record UpdatePrincipal(SiteRef Site, EntityRef Actor, EntityRef Principal) : SiteWrite<Done>(Site, Actor)
{
    public Edit<string> DisplayName { get; init; }

    public Edit<bool> IsDisabled { get; init; }
}

/// <summary>
/// Writes a local credential's registers, each with its own HLC (R-2). The first write for a
/// principal creates the credential. Disabling writes <c>IsEnabled = false</c> (R-3). Also the
/// console's <c>account set-password</c> after a restore (I-9; phase 1A). The principal must be a
/// user: a write for a group, local or of a directory, is refused as invalid (decision 124), whatever it
/// edits. A directory's group and user of one external identifier are one principal (N-2), and it is
/// judged by the kind its row has at this site at the time of the write.
/// A creation writes the registers it is given a value for, and no other (R-2, decision 130): one that is not
/// set here has no HLC, holds its default and is named in <see cref="CredentialView.Unwritten"/>, and any write to
/// it stands. A value that is given is written, also where it equals the default; no sign-in name is no value
/// (P-10). Where the site holds no credential of the user, a write that gives no value, or no sign-in name and
/// nothing else, writes nothing and succeeds (R-1).
/// Logs: <c>LocalCredential.Create</c> the first time, <c>LocalCredential.Update</c> after.
/// </summary>
public sealed record SetCredential(SiteRef Site, EntityRef Actor, EntityRef Principal) : SiteWrite<Done>(Site, Actor)
{
    public Edit<string> Password { get; init; }

    public Edit<bool> IsEnabled { get; init; }

    public Edit<bool> IsBreakGlass { get; init; }

    public Edit<bool> MustChangePassword { get; init; }

    /// <summary>The name the person signs in with, or null for none (P-10; decision 108).</summary>
    public Edit<string?> SignInName { get; init; }
}

/// <summary>
/// Writes one relation register (<c>SetMember</c>): a role, a flag, or the removed value, on the
/// one row whose identifier is derived from what it relates (R-3, R-8, N-2). The result is that row.
/// The write that first names a pair at this site creates the row, and its change says so: only a
/// creation contests the row's coordinates at a site that already holds the row, and a later
/// write leaves them (D-7, N-3).
/// Logs: <c>ProjectMembership.SetMember</c>, <c>LocalGroupMembership.SetMember</c>,
/// <c>LabelAssignment.SetMember</c>, <c>RoleAssignment.SetMember</c>,
/// <c>ProjectModelPolicyEntry.SetMember</c> or <c>ModelProfileAccessEntry.SetMember</c>; then, except
/// for a label assignment, an administrative audit event (<see cref="AuditActions.PermissionChanged"/>).
/// </summary>
public sealed record SetMember(SiteRef Site, EntityRef Actor, Relation Relation) : SiteWrite<EntityRef>(Site, Actor);

/// <summary>The relation rows of R-3, named as the data model names them, with their removed values.</summary>
public abstract record Relation
{
    private Relation()
    {
    }

    /// <summary><c>ProjectMembership.Role</c>; removal is <see cref="ProjectRole.None"/>.</summary>
    public sealed record ProjectMembership(EntityRef Project, EntityRef Principal, ProjectRole Role) : Relation;

    /// <summary><c>LocalGroupMembership.IsMember</c>; removal is false.</summary>
    public sealed record LocalGroupMembership(EntityRef Group, EntityRef Member, bool IsMember) : Relation;

    /// <summary><c>LabelAssignment.IsAssigned</c>; removal is false. The target is a page or document.</summary>
    public sealed record LabelAssignment(EntityRef Label, EntityRef Target, bool IsAssigned) : Relation;

    /// <summary><c>RoleAssignment.IsRevoked</c>; removal is true.</summary>
    public sealed record RoleAssignment(EntityRef Subject, SystemRole Role, bool IsRevoked) : Relation;

    /// <summary><c>ProjectModelPolicyEntry.IsAllowed</c>; removal is false.</summary>
    public sealed record ProjectModelPolicyEntry(EntityRef Project, EntityRef Profile, bool IsAllowed) : Relation;

    /// <summary><c>ModelProfileAccessEntry.IsAllowed</c>; removal is false.</summary>
    public sealed record ModelProfileAccessEntry(EntityRef Profile, EntityRef Principal, bool IsAllowed) : Relation;
}

/// <summary>
/// Creates a model profile (replicated; retired, never deleted, R-3).
/// Logs: <c>ModelProfile.Create</c>.
/// </summary>
public sealed record CreateModelProfile(SiteRef Site, EntityRef Actor, ModelProfileSpec Profile)
    : SiteWrite<EntityRef>(Site, Actor);

/// <summary>
/// Writes model profile registers.
/// Logs: <c>ModelProfile.Update</c>.
/// </summary>
public sealed record UpdateModelProfile(SiteRef Site, EntityRef Actor, EntityRef Profile) : SiteWrite<Done>(Site, Actor)
{
    public Edit<bool> IsRetired { get; init; }

    public Edit<bool> IdentityVerified { get; init; }
}

/// <summary>
/// Writes a policy register that is not a relation row. The first write of a project's model policy creates it with
/// the registers it is given a value for, and no other (R-2, decision 130): the other has no HLC, holds its default
/// and is named in <see cref="ProjectModelPolicyView.Unwritten"/>. A write that gives neither writes nothing, no
/// audit event either, and succeeds (R-1).
/// Logs: <c>ProjectModelPolicy.Update</c> or <c>ModelProfileAccess.Update</c> (<c>Create</c> the first
/// time), then an administrative audit event (<see cref="AuditActions.PermissionChanged"/>).
/// </summary>
public sealed record SetPolicy(SiteRef Site, EntityRef Actor, Policy Policy) : SiteWrite<Done>(Site, Actor);

public abstract record Policy
{
    private Policy()
    {
    }

    /// <summary><c>ProjectModelPolicy</c>: whether the project is restricted, and its default profile.</summary>
    public sealed record ProjectModelPolicy(EntityRef Project) : Policy
    {
        public Edit<bool> IsRestricted { get; init; }

        public Edit<EntityRef?> DefaultProfile { get; init; }
    }

    /// <summary><c>ModelProfileAccess</c>: whether the profile is restricted to its access entries.</summary>
    public sealed record ModelProfileAccess(EntityRef Profile, bool IsRestricted) : Policy;
}

/// <summary>
/// Writes an audit event concerning a target. Its purge scope is empty whatever the target (X-9).
/// Other actions write their own audit events as the product does; this one exists so that a test
/// can place one concerning a chosen entity, such as the dismissal of a flag (ruling Q4).
/// Logs: <c>AuditEvent.Create</c>.
/// </summary>
public sealed record WriteAuditEvent(SiteRef Site, EntityRef Actor, AuditClass Class, string Action)
    : SiteWrite<EntityRef>(Site, Actor)
{
    public EntityRef? Target { get; init; }
}

public abstract record PrincipalSpec
{
    private PrincipalSpec()
    {
    }

    public sealed record LocalUser(string DisplayName) : PrincipalSpec;

    public sealed record LocalGroup(string DisplayName) : PrincipalSpec;

    public sealed record DirectoryUser(string IdentityProvider, string Realm, string ExternalId, string DisplayName)
        : PrincipalSpec
    {
        /// <summary>
        /// Whether the directory has the principal disabled, as its entry says; unchanged is an entry that was not
        /// asked. A creation writes the register only where the directory has it disabled (R-2, decision 130), so
        /// one from an entry that is not disabled leaves it without an HLC
        /// (<see cref="PrincipalView.Unwritten"/>). At a site that holds the row, what the entry says is written
        /// where it differs from the stored value, the name and this in one update, and otherwise nothing is
        /// (N-2). An entry that was not asked says nothing of it, so it is neither compared nor written (R-2,
        /// decision 140).
        /// </summary>
        public Edit<bool> IsDisabled { get; init; }
    }

    public sealed record DirectoryGroup(string IdentityProvider, string Realm, string ExternalId, string DisplayName)
        : PrincipalSpec
    {
        /// <summary>As <see cref="DirectoryUser.IsDisabled"/>.</summary>
        public Edit<bool> IsDisabled { get; init; }
    }
}

/// <summary>
/// A model profile. <paramref name="ModelIdentity"/> is the model file hash for a built-in profile
/// and the endpoint identity for an external one.
/// </summary>
public sealed record ModelProfileSpec(string Name, ModelRole Role, ModelBackend Backend, string ModelIdentity)
{
    /// <summary>For an embedding profile: its space.</summary>
    public EntityRef? EmbeddingSpace { get; init; }

    /// <summary>Verified by default for a built-in profile, never by default for an external one (finding M12).</summary>
    public bool IdentityVerified { get; init; } = Backend == ModelBackend.Builtin;
}

public enum ProjectRole
{
    None,
    Viewer,
    Contributor,
    Editor,
    Admin,
}

public enum SystemRole
{
    SystemAdministrator,
    ProjectCreator,
}

public enum PrincipalKind
{
    User,
    Group,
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

public enum AuditClass
{
    Administrative,
    Activity,
}
