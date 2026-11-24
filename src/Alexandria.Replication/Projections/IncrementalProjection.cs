using Alexandria.Core;
using Alexandria.Core.Projections;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;

namespace Alexandria.Replication.Projections;

/// <summary>
/// The projections kept up to date as a change is applied, locally or at a receiver, in the
/// transaction that writes its rows (P-1). From the rows a change wrote or removed, with what each
/// held before, it works out which projections could have changed and recomputes those alone,
/// reading the stored projections of everything else: the liveness of the pages and documents whose
/// delete records, restore register or revision graph changed, a revision reduced to its stub
/// included (P-5, X-6); the trees of the projects a page entered, left, was re-parented in, changed
/// liveness in or was removed from, so that the children of a purged parent are displaced (P-2);
/// the keys of the projects from the earliest key register that changed or was removed on, the
/// earlier allocations being kept as stored, so that a purge frees its project's key (P-3); and the
/// liveness of the projects whose records or content changed, content removed included (P-6). A
/// removed row's own projected columns go with it. The functions are those
/// of <c>Alexandria.Core.Projections</c>, which the full re-projection (<see cref="Reprojection"/>)
/// also uses; what it reads besides rows (the stored projections) and what it decides to recompute
/// are its own, and the full re-projection shares neither.
/// </summary>
internal static class IncrementalProjection
{
    public static async Task Update(ISiteWriter data, IReadOnlyList<RowWrite> written, CancellationToken cancellationToken)
    {
        if (written.Count == 0)
        {
            return;
        }

        var work = new Work();
        foreach (var write in written)
        {
            await work.Note(data, write, cancellationToken);
        }

        if (work.IsEmpty)
        {
            return;
        }

        await data.Flush(cancellationToken);
        await work.Content(data, cancellationToken);
        await work.Trees(data, cancellationToken);
        await work.Keys(data, cancellationToken);
        await work.Projects(data, cancellationToken);
        await data.Flush(cancellationToken);
    }

    /// <summary>What one change could have changed, and the recomputation of it.</summary>
    private sealed class Work
    {
        private readonly HashSet<EntityRef> _content = [];
        private readonly HashSet<EntityId> _trees = [];
        private readonly HashSet<EntityId> _projects = [];
        private Hlc? _keysFrom;

        public bool IsEmpty => _content.Count == 0 && _trees.Count == 0 && _projects.Count == 0 && _keysFrom is null;

        /// <summary>Notes what a row's write, or its removal, could have changed.</summary>
        public async Task Note(ISiteReader reader, RowWrite write, CancellationToken cancellationToken)
        {
            if (write.IsRemoval)
            {
                await NoteRemoval(reader, write.Row, cancellationToken);
                return;
            }

            switch (write.After)
            {
                case PageRow page:
                    {
                        var before = write.Before as PageRow;
                        if (before is null || !before.Deletes.Equals(page.Deletes) || before.RestoreHlc != page.RestoreHlc)
                        {
                            _content.Add(page.Entity);
                        }

                        if (before is null
                            || before.RequestedParentId != page.RequestedParentId
                            || before.ProjectId != page.ProjectId
                            || ProjectionInputs.Node(before) != ProjectionInputs.Node(page))
                        {
                            _trees.Add(page.ProjectId);
                        }

                        // Its membership coordinates, its project and its liveness are inputs of P-6.
                        _projects.Add(page.ProjectId);
                        if (before is not null && before.ProjectId != page.ProjectId)
                        {
                            _trees.Add(before.ProjectId);
                            _projects.Add(before.ProjectId);
                        }

                        break;
                    }

                case DocumentRow document:
                    {
                        var before = write.Before as DocumentRow;
                        if (before is null || !before.Deletes.Equals(document.Deletes) || before.RestoreHlc != document.RestoreHlc)
                        {
                            _content.Add(document.Entity);
                        }

                        _projects.Add(document.ProjectId);
                        if (before is not null && before.ProjectId != document.ProjectId)
                        {
                            _projects.Add(before.ProjectId);
                        }

                        break;
                    }

                case PageRevisionRow revision:
                    _content.Add(new EntityRef(EntityKind.Page, revision.PageId));
                    if (await reader.Find<PageRow>(revision.PageId, cancellationToken) is { } owner)
                    {
                        _projects.Add(owner.ProjectId);
                    }

                    break;

                case DocumentVersionRow version:
                    _content.Add(new EntityRef(EntityKind.Document, version.DocumentId));
                    if (await reader.Find<DocumentRow>(version.DocumentId, cancellationToken) is { } versioned)
                    {
                        _projects.Add(versioned.ProjectId);
                    }

                    break;

                case AttachmentRow attachment:
                    if (await reader.Find<PageRow>(attachment.PageId, cancellationToken) is { } attachedTo)
                    {
                        _projects.Add(attachedTo.ProjectId);
                    }

                    break;

                case ProjectRow project:
                    {
                        var before = write.Before as ProjectRow;
                        var request = ProjectionInputs.Request(project);
                        var earlier = before is null ? null : ProjectionInputs.Request(before);
                        if (earlier != request)
                        {
                            var from = earlier is null ? request.KeyHlc : Hlc.Min(earlier.KeyHlc, request.KeyHlc);
                            _keysFrom = _keysFrom is { } known ? Hlc.Min(known, from) : from;
                        }

                        if (before is null || !before.Deletes.Equals(project.Deletes) || before.RestoreHlc != project.RestoreHlc)
                        {
                            _projects.Add(project.Id);
                        }

                        break;
                    }
            }
        }

        /// <summary>
        /// What the removal of a row by a purge could have changed (X-5): a page's removal reaches its
        /// project's tree, where its children are displaced, and the project's liveness; a document's
        /// or an attachment's, its project's liveness; a revision's or version's, its owner's liveness
        /// and project; a project's, the keys from its key register on, which frees its key.
        /// </summary>
        private async Task NoteRemoval(ISiteReader reader, ReplicatedRow removed, CancellationToken cancellationToken)
        {
            switch (removed)
            {
                case PageRow page:
                    _trees.Add(page.ProjectId);
                    _projects.Add(page.ProjectId);
                    break;
                case DocumentRow document:
                    _projects.Add(document.ProjectId);
                    break;
                case PageRevisionRow revision:
                    _content.Add(new EntityRef(EntityKind.Page, revision.PageId));
                    if (await reader.Find<PageRow>(revision.PageId, cancellationToken) is { } owner)
                    {
                        _projects.Add(owner.ProjectId);
                    }

                    break;
                case DocumentVersionRow version:
                    _content.Add(new EntityRef(EntityKind.Document, version.DocumentId));
                    if (await reader.Find<DocumentRow>(version.DocumentId, cancellationToken) is { } versioned)
                    {
                        _projects.Add(versioned.ProjectId);
                    }

                    break;
                case AttachmentRow attachment:
                    if (await reader.Find<PageRow>(attachment.PageId, cancellationToken) is { } attachedTo)
                    {
                        _projects.Add(attachedTo.ProjectId);
                    }

                    break;
                case ProjectRow project:
                    var from = ProjectionInputs.Request(project).KeyHlc;
                    _keysFrom = _keysFrom is { } known ? Hlc.Min(known, from) : from;
                    break;
            }
        }

        /// <summary>P-5 for the pages and documents noted; a change of liveness reaches the tree and the project.</summary>
        public async Task Content(ISiteWriter data, CancellationToken cancellationToken)
        {
            foreach (var entity in _content.Order())
            {
                if (entity.Kind == EntityKind.Page)
                {
                    if (await data.Find<PageRow>(entity.Id, cancellationToken) is not { } page)
                    {
                        continue;
                    }

                    var graph = (await data.RevisionsOf(page.Id, cancellationToken)).Select(ProjectionInputs.Node).ToList();
                    var liveness = Liveness(graph, page.Deletes, page.RestoreHlc);
                    var stored = (await data.PagesProjected([page.Id], cancellationToken)).GetValueOrDefault(page.Id, PageProjected.None);
                    if (stored.IsDeleted != liveness.IsDeleted || stored.IsDeleteConflicted != liveness.IsDeleteConflicted)
                    {
                        await data.Store(page.Id, stored with { IsDeleted = liveness.IsDeleted, IsDeleteConflicted = liveness.IsDeleteConflicted }, cancellationToken);
                        _trees.Add(page.ProjectId);
                        _projects.Add(page.ProjectId);
                    }
                }
                else if (await data.Find<DocumentRow>(entity.Id, cancellationToken) is { } document)
                {
                    var graph = (await data.VersionsOf(document.Id, cancellationToken)).Select(ProjectionInputs.Node).ToList();
                    var liveness = Liveness(graph, document.Deletes, document.RestoreHlc);
                    var stored = (await data.DocumentsProjected([document.Id], cancellationToken)).GetValueOrDefault(document.Id, DocumentProjected.None);
                    if (stored != new DocumentProjected(liveness.IsDeleted, liveness.IsDeleteConflicted))
                    {
                        await data.Store(document.Id, new DocumentProjected(liveness.IsDeleted, liveness.IsDeleteConflicted), cancellationToken);
                        _projects.Add(document.ProjectId);
                    }
                }
            }

            await data.Flush(cancellationToken);
        }

        /// <summary>P-2 for every project noted, over the stored liveness of its pages and of the parents they request.</summary>
        public async Task Trees(ISiteWriter data, CancellationToken cancellationToken)
        {
            foreach (var project in _trees.Order())
            {
                var pages = await data.PagesIn(project, cancellationToken);
                if (pages.Count == 0)
                {
                    continue;
                }

                var stored = await data.PagesProjected([.. pages.Select(p => p.Id)], cancellationToken);
                var facts = pages.ToDictionary(p => p.Id, p => new ParentFacts(p.ProjectId, !stored.GetValueOrDefault(p.Id, PageProjected.None).IsDeleted));
                foreach (var outside in pages.Select(p => p.RequestedParentId).OfType<EntityId>().Where(id => !facts.ContainsKey(id)).Distinct())
                {
                    if (await data.Find<PageRow>(outside, cancellationToken) is { } parent)
                    {
                        var parentStored = (await data.PagesProjected([outside], cancellationToken)).GetValueOrDefault(outside, PageProjected.None);
                        facts[outside] = new ParentFacts(parent.ProjectId, !parentStored.IsDeleted);
                    }
                }

                var placement = PageTree.Place([.. pages.Select(ProjectionInputs.Node)], id => facts.GetValueOrDefault(id));
                foreach (var page in pages)
                {
                    var held = stored.GetValueOrDefault(page.Id, PageProjected.None);
                    var placed = placement[page.Id];
                    if (held.ParentPageId != placed.Parent || held.IsDisplaced != placed.IsDisplaced)
                    {
                        await data.Store(page.Id, held with { ParentPageId = placed.Parent, IsDisplaced = placed.IsDisplaced }, cancellationToken);
                    }
                }
            }

            await data.Flush(cancellationToken);
        }

        /// <summary>
        /// P-3 from the earliest key register that changed: the projects before it in the order of
        /// allocation keep the keys stored for them, and the rest are allocated again after those.
        /// </summary>
        public async Task Keys(ISiteWriter data, CancellationToken cancellationToken)
        {
            if (_keysFrom is not { } from)
            {
                return;
            }

            var requests = (await data.All<ProjectRow>(cancellationToken)).Select(ProjectionInputs.Request).Order().ToList();
            var stored = await data.ProjectsProjected(null, cancellationToken);
            var prefix = requests.TakeWhile(r => r.KeyHlc < from).ToList();
            if (prefix.Any(r => stored.GetValueOrDefault(r.Project)?.Key is null))
            {
                prefix = [];
            }

            var allocated = ProjectKeys.Allocate(requests.Skip(prefix.Count), prefix.Select(r => stored[r.Project].Key!));
            foreach (var (project, allocation) in allocated)
            {
                var held = stored.GetValueOrDefault(project, ProjectProjected.None);
                if (held.Key != allocation.Key)
                {
                    await data.Store(project, held with { Key = allocation.Key }, cancellationToken);
                }
            }

            await data.Flush(cancellationToken);
        }

        /// <summary>P-6 for every project noted, over the stored liveness of its content.</summary>
        public async Task Projects(ISiteWriter data, CancellationToken cancellationToken)
        {
            foreach (var id in _projects.Order())
            {
                if (await data.Find<ProjectRow>(id, cancellationToken) is not { } project)
                {
                    continue;
                }

                var liveness = ProjectLiveness.Standing(project.Deletes, project.RestoreHlc).Count == 0
                    ? ProjectLiveness.Live
                    : ProjectLiveness.Of(project.Deletes, project.RestoreHlc, ProjectLiveness.LiveContent(await Members(data, id, cancellationToken)));
                var held = (await data.ProjectsProjected([id], cancellationToken)).GetValueOrDefault(id, ProjectProjected.None);
                if (held.IsDeleted != liveness.IsDeleted || held.HasUnseenContent != liveness.HasUnseenContent)
                {
                    await data.Store(id, held with { IsDeleted = liveness.IsDeleted, HasUnseenContent = liveness.HasUnseenContent }, cancellationToken);
                }
            }
        }

        private static ContentLiveness Liveness(IReadOnlyCollection<GraphNode> graph, IEnumerable<ContentDeleteRecord> deletes, Hlc? restoreHlc) =>
            ContentLiveness.Of(deletes, restoreHlc, graph, RevisionGraph.Project(graph).EffectiveHeads);
    }

    /// <summary>The pages and documents of a project, with their stored liveness, revisions and attachments, as P-6 reads them.</summary>
    internal static async Task<IReadOnlyList<ProjectMember>> Members(ISiteReader reader, EntityId project, CancellationToken cancellationToken)
    {
        var members = new List<ProjectMember>();
        var pages = await reader.PagesIn(project, cancellationToken);
        var pagesProjected = await reader.PagesProjected([.. pages.Select(p => p.Id)], cancellationToken);
        foreach (var page in pages)
        {
            var deleted = pagesProjected.GetValueOrDefault(page.Id, PageProjected.None).IsDeleted;
            members.Add(deleted
                ? new ProjectMember(page.ProjectIdOrigin, true, [], [])
                : new ProjectMember(
                    page.ProjectIdOrigin,
                    false,
                    ProjectionInputs.Members(await reader.RevisionsOf(page.Id, cancellationToken)),
                    [.. (await reader.AttachmentsOf(page.Id, cancellationToken)).Select(ProjectionInputs.Member)]));
        }

        var documents = await reader.DocumentsIn(project, cancellationToken);
        var documentsProjected = await reader.DocumentsProjected([.. documents.Select(d => d.Id)], cancellationToken);
        foreach (var document in documents)
        {
            var deleted = documentsProjected.GetValueOrDefault(document.Id, DocumentProjected.None).IsDeleted;
            members.Add(deleted
                ? new ProjectMember(document.ProjectIdOrigin, true, [], [])
                : new ProjectMember(document.ProjectIdOrigin, false, ProjectionInputs.Members(await reader.VersionsOf(document.Id, cancellationToken)), []));
        }

        return members;
    }
}
