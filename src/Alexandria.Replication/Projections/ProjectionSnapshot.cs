using Alexandria.Core;
using Alexandria.Core.Projections;

namespace Alexandria.Replication.Projections;

/// <summary>P-3 and P-6 for one project: its key, whether the key it requested was taken, its liveness and its unseen-content flag.</summary>
public sealed record ProjectState(string Key, bool KeyTaken, bool IsDeleted, bool HasUnseenContent);

/// <summary>
/// P-4 and P-5 for one page or document, and whether its project is purged (X-2, with package
/// P0-13; false until then). <see cref="RevisionKind"/> is the kind of its heads.
/// </summary>
public sealed record ContentState(EntityKind RevisionKind, GraphProjection Graph, bool IsDeleted, bool IsDeleteConflicted, bool IsOrphaned);

/// <summary>
/// Every projection of a site: the projects' keys and liveness (P-3, P-6), the page tree (P-2), the
/// revision graphs and liveness of pages and documents (P-4, P-5), and the liveness of attachments
/// (P-7). The projections per source (P-8, G-5) are those of package P0-15.
/// </summary>
public sealed record ProjectionSnapshot(
    ValueMap<EntityId, ProjectState> Projects,
    ValueMap<EntityId, TreePlacement> Tree,
    ValueMap<EntityId, ContentState> Content,
    ValueMap<EntityId, bool> AttachmentIsDeleted);
