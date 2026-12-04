using Alexandria.Core;
using Alexandria.Core.Projections;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Projections;

/// <summary>
/// The full re-projection (P-1, P-9): every projection computed from nothing but the registers,
/// sets and graphs the site holds, in the order the projections read one another: the revision
/// graphs and the liveness of pages and documents (P-4, P-5), the page tree over that liveness
/// (P-2), the keys (P-3), the liveness of attachments and projects over the liveness of their
/// content (P-7, P-6). It reads no stored projection, keeps no state between calls and shares with
/// the incremental path (<see cref="IncrementalProjection"/>) only the functions of
/// <c>Alexandria.Core.Projections</c> and the reading of rows as their inputs; so where the two
/// agree, the incremental path's bookkeeping is right. It is the oracle of P-1, the re-projection a
/// release that raises the rule version runs, and what a seeded site runs over the rows it loaded.
/// </summary>
public static class Reprojection
{
    /// <summary>Every projection, recomputed from the rows the reader holds.</summary>
    public static async Task<ProjectionSnapshot> Compute(ISiteReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var projects = await reader.All<ProjectRow>(cancellationToken);
        var pages = await reader.All<PageRow>(cancellationToken);
        var documents = await reader.All<DocumentRow>(cancellationToken);
        var revisions = (await reader.All<PageRevisionRow>(cancellationToken)).ToLookup(r => r.PageId);
        var versions = (await reader.All<DocumentVersionRow>(cancellationToken)).ToLookup(v => v.DocumentId);
        var attachments = await reader.All<AttachmentRow>(cancellationToken);
        var attachmentsByPage = attachments.ToLookup(a => a.PageId);
        var purged = (await reader.All<PurgedEntityRow>(cancellationToken)).Select(p => p.EntityId).ToHashSet();

        // P-4 and P-5, and orphaning (X-2).
        var content = new Dictionary<EntityId, ContentState>();
        foreach (var page in pages)
        {
            var graph = revisions[page.Id].Select(ProjectionInputs.Node).ToList();
            content[page.Id] = State(EntityKind.PageRevision, graph, page.Deletes, page.RestoreHlc, ProjectionInputs.IsOrphaned(page.ProjectId, purged));
        }

        foreach (var document in documents)
        {
            var graph = versions[document.Id].Select(ProjectionInputs.Node).ToList();
            content[document.Id] = State(EntityKind.DocumentVersion, graph, document.Deletes, document.RestoreHlc, ProjectionInputs.IsOrphaned(document.ProjectId, purged));
        }

        // P-2, per project, over the liveness just computed.
        var pageById = pages.ToDictionary(p => p.Id);
        ParentFacts? ParentOf(EntityId id) =>
            pageById.TryGetValue(id, out var parent) ? new ParentFacts(parent.ProjectId, !content[id].IsDeleted) : null;
        var tree = new Dictionary<EntityId, TreePlacement>();
        foreach (var inProject in pages.GroupBy(p => p.ProjectId))
        {
            foreach (var (page, placement) in PageTree.Place([.. inProject.Select(ProjectionInputs.Node)], ParentOf))
            {
                tree[page] = placement;
            }
        }

        // P-3, every project in one allocation.
        var keys = ProjectKeys.Allocate(projects.Select(ProjectionInputs.Request));

        // P-7, over the liveness of the pages.
        var attachmentIsDeleted = attachments.ToDictionary(
            a => a.Id,
            a => AttachmentLiveness.IsDeleted(a.DeletedHlc, a.RestoreHlc, content.TryGetValue(a.PageId, out var page) && page.IsDeleted));

        // P-6, over the liveness of the content of each project.
        var pagesByProject = pages.ToLookup(p => p.ProjectId);
        var documentsByProject = documents.ToLookup(d => d.ProjectId);
        var projectStates = new Dictionary<EntityId, ProjectState>();
        foreach (var project in projects)
        {
            var members = pagesByProject[project.Id]
                .Select(p => new ProjectMember(
                    p.ProjectIdOrigin,
                    content[p.Id].IsDeleted,
                    ProjectionInputs.Members(revisions[p.Id]),
                    [.. attachmentsByPage[p.Id].Select(ProjectionInputs.Member)]))
                .Concat(documentsByProject[project.Id]
                    .Select(d => new ProjectMember(d.ProjectIdOrigin, content[d.Id].IsDeleted, ProjectionInputs.Members(versions[d.Id]), [])));
            var liveness = ProjectLiveness.Of(project.Deletes, project.RestoreHlc, ProjectLiveness.LiveContent(members));
            var key = keys[project.Id];
            projectStates[project.Id] = new ProjectState(key.Key, key.Taken, liveness.IsDeleted, liveness.HasUnseenContent);
        }

        // P-8 and G-5, per source, over the currency and liveness just computed.
        var sources = await SourceProjections.Compute(
            reader,
            SourceProjections.Of(pages, documents, revisions, versions, attachments, content, attachmentIsDeleted, id => projectStates.GetValueOrDefault(id)?.IsDeleted == true),
            cancellationToken);

        return new ProjectionSnapshot(
            new ValueMap<EntityId, ProjectState>(projectStates),
            new ValueMap<EntityId, TreePlacement>(tree),
            new ValueMap<EntityId, ContentState>(content),
            new ValueMap<EntityId, bool>(attachmentIsDeleted),
            sources);
    }

    /// <summary>
    /// Recomputes every projection and stores it over what was stored, in the transaction given: the
    /// re-projection step of a release that raises the rule version (P-9), and the projection of the
    /// rows a seed loaded. What the transaction wrote before must be flushed, as <see cref="Compute"/>
    /// reads what is saved. The projections stored are read once for each table, and only a row whose
    /// projection differs from what it holds is stored: the values every row ends with are the same as
    /// storing every one, and a row whose projection is unchanged is neither read again nor written
    /// (P0-19, part 3; at a million changes the step held the counter for more than forty minutes). The
    /// rows to be written are read first, by their keys in chunks, so that each store finds its row
    /// already read rather than reading it by a statement of its own.
    /// </summary>
    public static async Task Store(ISiteWriter writer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var snapshot = await Compute(writer, cancellationToken);
        var pages = await writer.PagesProjected(null, cancellationToken);
        var documents = await writer.DocumentsProjected(null, cancellationToken);
        var projects = await writer.ProjectsProjected(null, cancellationToken);
        var pagesToStore = new List<(EntityId Id, PageProjected Projected)>();
        var documentsToStore = new List<(EntityId Id, DocumentProjected Projected)>();
        var order = new List<(EntityId Id, bool IsPage)>();
        foreach (var (id, state) in snapshot.Content)
        {
            if (state.RevisionKind == EntityKind.PageRevision)
            {
                var placement = snapshot.Tree[id];
                var projected = new PageProjected(placement.Parent, placement.IsDisplaced, state.IsDeleted, state.IsDeleteConflicted);
                if (!pages.TryGetValue(id, out var stored) || stored != projected)
                {
                    pagesToStore.Add((id, projected));
                    order.Add((id, true));
                }
            }
            else
            {
                var projected = new DocumentProjected(state.IsDeleted, state.IsDeleteConflicted);
                if (!documents.TryGetValue(id, out var stored) || stored != projected)
                {
                    documentsToStore.Add((id, projected));
                    order.Add((id, false));
                }
            }
        }

        var projectsToStore = new List<(EntityId Id, ProjectProjected Projected)>();
        foreach (var (id, project) in snapshot.Projects)
        {
            var projected = new ProjectProjected(project.Key, project.IsDeleted, project.HasUnseenContent);
            if (!projects.TryGetValue(id, out var stored) || stored != projected)
            {
                projectsToStore.Add((id, projected));
            }
        }

        await writer.ReadToStore(
            [.. pagesToStore.Select(p => p.Id)], [.. documentsToStore.Select(d => d.Id)], [.. projectsToStore.Select(p => p.Id)], cancellationToken);
        var pageValues = pagesToStore.ToDictionary(p => p.Id, p => p.Projected);
        var documentValues = documentsToStore.ToDictionary(d => d.Id, d => d.Projected);
        foreach (var (id, isPage) in order)
        {
            if (isPage)
            {
                await writer.Store(id, pageValues[id], cancellationToken);
            }
            else
            {
                await writer.Store(id, documentValues[id], cancellationToken);
            }
        }

        foreach (var (id, projected) in projectsToStore)
        {
            await writer.Store(id, projected, cancellationToken);
        }

        await writer.Flush(cancellationToken);
    }

    private static ContentState State(
        EntityKind kind, IReadOnlyCollection<GraphNode> graph, IEnumerable<ContentDeleteRecord> deletes, Hlc? restoreHlc, bool isOrphaned)
    {
        var projected = RevisionGraph.Project(graph);
        var liveness = ContentLiveness.Of(deletes, restoreHlc, graph, projected.EffectiveHeads);
        return new ContentState(kind, projected, liveness.IsDeleted, liveness.IsDeleteConflicted, isOrphaned);
    }
}
