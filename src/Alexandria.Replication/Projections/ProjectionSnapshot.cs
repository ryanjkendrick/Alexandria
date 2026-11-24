using Alexandria.Core;
using Alexandria.Core.Projections;

namespace Alexandria.Replication.Projections;

/// <summary>P-3 and P-6 for one project: its key, whether the key it requested was taken, its liveness and its unseen-content flag.</summary>
public sealed record ProjectState(string Key, bool KeyTaken, bool IsDeleted, bool HasUnseenContent);

/// <summary>
/// P-4 and P-5 for one page or document, and whether it is orphaned, its project purged (X-2).
/// <see cref="RevisionKind"/> is the kind of its heads.
/// </summary>
public sealed record ContentState(EntityKind RevisionKind, GraphProjection Graph, bool IsDeleted, bool IsDeleteConflicted, bool IsOrphaned);

/// <summary>
/// For one source (a page revision, a document version or an attachment): the page or document it
/// belongs to; whether it is current (P-4; an attachment is its own current source while it is not
/// deleted, P-7) and live (P-5, P-6, P-7); its lexically active generation (P-8); and the spaces it
/// is embeddable in (G-5). A purged revision's or version's stub is no source.
/// </summary>
public sealed record SourceState(EntityRef Source, EntityRef Root, bool IsCurrent, bool IsLive, EntityId? LexicallyActive, ValueSet<EntityId> EmbeddableIn);

/// <summary>
/// Every projection of a site: the projects' keys and liveness (P-3, P-6), the page tree (P-2), the
/// revision graphs and liveness of pages and documents (P-4, P-5), the liveness of attachments
/// (P-7), and per source its currency, liveness, lexically active generation and embeddability (P-8,
/// G-5).
/// </summary>
public sealed record ProjectionSnapshot(
    ValueMap<EntityId, ProjectState> Projects,
    ValueMap<EntityId, TreePlacement> Tree,
    ValueMap<EntityId, ContentState> Content,
    ValueMap<EntityId, bool> AttachmentIsDeleted,
    ValueMap<EntityId, SourceState> Sources);
