using System.Globalization;
using System.Text;
using Alexandria.Core;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Changes;

/// <summary>
/// The derived identifiers of the rows two sites can create independently (N-2): for each kind of
/// row, its inputs in a fixed order under a tag for the kind, each identifier by its 16 bytes and
/// each kind or role by a stable code (<see cref="CanonicalInputs"/>). A relation row is derived
/// from what it relates (R-3).
/// </summary>
public static class DerivedIds
{
    /// <summary>A role assignment: the subject's kind, the subject and the role.</summary>
    public static EntityId RoleAssignment(PrincipalKind subjectKind, EntityId subject, SystemRole role) =>
        new CanonicalInputs(EntityKind.RoleAssignment).Add((int)subjectKind).Add(subject.Value).Add((int)role).Identifier();

    /// <summary>A project membership: the project and the principal.</summary>
    public static EntityId ProjectMembership(EntityId project, EntityId principal) =>
        new CanonicalInputs(EntityKind.ProjectMembership).Add(project.Value).Add(principal.Value).Identifier();

    /// <summary>A local group membership: the group and the member.</summary>
    public static EntityId LocalGroupMembership(EntityId group, EntityId member) =>
        new CanonicalInputs(EntityKind.LocalGroupMembership).Add(group.Value).Add(member.Value).Identifier();

    /// <summary>A label assignment: the label, the target's kind (page 1, document 2) and the target.</summary>
    public static EntityId LabelAssignment(EntityId label, EntityRef target) =>
        new CanonicalInputs(EntityKind.LabelAssignment).Add(label.Value).Add(TargetCode(target.Kind)).Add(target.Id.Value).Identifier();

    /// <summary>An entry of a project's model allow-list: the project and the profile.</summary>
    public static EntityId ProjectModelPolicyEntry(EntityId project, EntityId profile) =>
        new CanonicalInputs(EntityKind.ProjectModelPolicyEntry).Add(project.Value).Add(profile.Value).Identifier();

    /// <summary>An entry of a profile's access restriction: the profile and the principal.</summary>
    public static EntityId ModelProfileAccessEntry(EntityId profile, EntityId principal) =>
        new CanonicalInputs(EntityKind.ModelProfileAccessEntry).Add(profile.Value).Add(principal.Value).Identifier();

    /// <summary>A label: its normalised name.</summary>
    public static EntityId Label(string name) => new CanonicalInputs(EntityKind.Label).Add(NormalisedLabel(name)).Identifier();

    /// <summary>A directory principal: its provider, realm and external identifier.</summary>
    public static EntityId DirectoryPrincipal(string identityProvider, string realm, string externalId) =>
        new CanonicalInputs(EntityKind.Principal).Add(identityProvider).Add(realm).Add(externalId).Identifier();

    /// <summary>A global setting: its key.</summary>
    public static EntityId Setting(string key) => new CanonicalInputs(EntityKind.Setting).Add(key).Identifier();

    /// <summary>
    /// A label's normalised name, from which its identifier is derived: the name in Unicode
    /// normalisation form C, trimmed and in lower case by the invariant culture. The documents do
    /// not define it; this is the form this build chose, and it is stored as the label's name.
    /// </summary>
    public static string NormalisedLabel(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Normalize(NormalizationForm.FormC).Trim().ToLower(CultureInfo.InvariantCulture);
    }

    private static int TargetCode(EntityKind kind) =>
        kind == EntityKind.Page ? 1
        : kind == EntityKind.Document ? 2
        : throw new ArgumentException($"A label is assigned to a page or a document, not a {kind}.", nameof(kind));
}
