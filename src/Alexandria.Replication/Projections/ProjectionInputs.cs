using Alexandria.Core;
using Alexandria.Core.Projections;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Projections;

/// <summary>
/// How a row reads as an input of the projection functions of <c>Alexandria.Core.Projections</c>:
/// a revision or version as a graph node, a page as a tree node, a project's key register as a key
/// request, an attachment as P-6 reads it. Each takes a row and nothing else, so the incremental
/// path and the full re-projection give the functions the same inputs from the same rows.
/// </summary>
internal static class ProjectionInputs
{
    /// <summary>A revision as a node of its graph; a stub row is a purged node, transparent to P-4 (X-6).</summary>
    public static GraphNode Node(PageRevisionRow revision) =>
        new(revision.Id, revision.ParentRevisionId, revision.MergedFromRevisionIds, revision.Hlc) { IsPurged = revision.IsStub };

    /// <summary>A version as a node of its graph; a stub row is a purged node (X-6).</summary>
    public static GraphNode Node(DocumentVersionRow version) =>
        new(version.Id, version.ParentVersionId, version.MergedFromVersionIds, version.Hlc) { IsPurged = version.IsStub };

    /// <summary>
    /// The membership coordinates P-6 reads of a page's revisions: those of its unpurged revisions.
    /// A stub row is no content of the project (X-6).
    /// </summary>
    public static IReadOnlyList<Coordinates> Members(IEnumerable<PageRevisionRow> revisions) =>
        [.. revisions.Where(r => !r.IsStub).Select(r => r.Origin)];

    /// <summary>The membership coordinates P-6 reads of a document's versions: those of its unpurged versions.</summary>
    public static IReadOnlyList<Coordinates> Members(IEnumerable<DocumentVersionRow> versions) =>
        [.. versions.Where(v => !v.IsStub).Select(v => v.Origin)];

    /// <summary>
    /// Whether a page or document is orphaned (X-2): its project, by its register, is in the purge
    /// set. Orphaning is computed wherever it is read, from the register and the set, and stored
    /// nowhere, as the data model stores it nowhere.
    /// </summary>
    public static bool IsOrphaned(EntityId project, IReadOnlySet<EntityId> purgeSet) => purgeSet.Contains(project);

    /// <summary>A page as P-2 reads it: its project and its requested parent with that register's HLC.</summary>
    public static TreeNode Node(PageRow page) =>
        new(page.Id, page.ProjectId, page.RequestedParentId, FieldHlc(page.FieldHlcs, nameof(PageRow.RequestedParentId), page.UpdatedHlc));

    /// <summary>A project's key register as P-3 reads it: the requested key and the HLC of the write it holds.</summary>
    public static KeyRequest Request(ProjectRow project) =>
        new(project.Id, project.RequestedKey, FieldHlc(project.FieldHlcs, nameof(ProjectRow.RequestedKey), project.UpdatedHlc));

    public static AttachedMember Member(AttachmentRow attachment) => new(attachment.Origin, attachment.DeletedHlc, attachment.RestoreHlc);

    /// <summary>The HLC of one field's register: its own clock, or the row's for a row written whole.</summary>
    public static Hlc FieldHlc(ValueMap<string, Hlc> fieldHlcs, string field, Hlc updated) =>
        fieldHlcs.TryGetValue(field, out var hlc) ? hlc : updated;
}
