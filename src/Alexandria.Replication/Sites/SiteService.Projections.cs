using Alexandria.Core;
using Alexandria.Core.Projections;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Projections;

namespace Alexandria.Replication.Sites;

// The projections as a site holds them, their full recomputation, and the re-projection step of a
// release that raises the rule version (P-1, P-9).
public sealed partial class SiteService
{
    /// <summary>
    /// The projections as this site keeps them, read as one state: those stored on the rows (keys,
    /// the liveness of projects, pages and documents, the tree), and those the data model stores
    /// nowhere, computed where they are read from what is stored: the revision graphs (P-4), and the
    /// liveness of attachments, over their registers and their pages' stored liveness (P-7).
    /// </summary>
    public Task<ProjectionSnapshot> ObserveProjections(CancellationToken cancellationToken = default) =>
        _store.Read(reader => Held(reader, cancellationToken), cancellationToken);

    /// <summary>
    /// Every projection recomputed from scratch from the registers, sets and graphs this site holds:
    /// the oracle of P-1 and what the re-projection of P-9 stores. It writes nothing.
    /// </summary>
    public Task<ProjectionSnapshot> RecomputeProjections(CancellationToken cancellationToken = default) =>
        _store.Read(reader => Reprojection.Compute(reader, cancellationToken), cancellationToken);

    /// <summary>
    /// Runs from now on as the given build, as <see cref="SetBuild"/> does; a build that raises the
    /// rule version carries the re-projection step, which recomputes every projection from the
    /// registers, sets and graphs under the new rules and stores it, in one transaction (P-9).
    /// </summary>
    public async Task Upgrade(BuildProfile build, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(build);
        var raised = build.Rules.Current > _build.Rules.Current;
        SetBuild(build);
        if (raised)
        {
            await _store.Transactions.Run(new ReprojectTransaction(), cancellationToken);
        }
    }

    private static async Task<ProjectionSnapshot> Held(ISiteReader reader, CancellationToken cancellationToken)
    {
        var projects = await reader.All<ProjectRow>(cancellationToken);
        var pages = await reader.All<PageRow>(cancellationToken);
        var documents = await reader.All<DocumentRow>(cancellationToken);
        var revisions = (await reader.All<PageRevisionRow>(cancellationToken)).ToLookup(r => r.PageId);
        var versions = (await reader.All<DocumentVersionRow>(cancellationToken)).ToLookup(v => v.DocumentId);
        var attachments = await reader.All<AttachmentRow>(cancellationToken);
        var pagesProjected = await reader.PagesProjected(null, cancellationToken);
        var documentsProjected = await reader.DocumentsProjected(null, cancellationToken);
        var projectsProjected = await reader.ProjectsProjected(null, cancellationToken);

        var content = new Dictionary<EntityId, ContentState>();
        var tree = new Dictionary<EntityId, TreePlacement>();
        foreach (var page in pages)
        {
            var stored = pagesProjected.GetValueOrDefault(page.Id, PageProjected.None);
            var graph = RevisionGraph.Project([.. revisions[page.Id].Select(ProjectionInputs.Node)]);
            content[page.Id] = new ContentState(EntityKind.PageRevision, graph, stored.IsDeleted, stored.IsDeleteConflicted, IsOrphaned: false);
            tree[page.Id] = new TreePlacement(stored.ParentPageId, stored.IsDisplaced);
        }

        foreach (var document in documents)
        {
            var stored = documentsProjected.GetValueOrDefault(document.Id, DocumentProjected.None);
            var graph = RevisionGraph.Project([.. versions[document.Id].Select(ProjectionInputs.Node)]);
            content[document.Id] = new ContentState(EntityKind.DocumentVersion, graph, stored.IsDeleted, stored.IsDeleteConflicted, IsOrphaned: false);
        }

        var attachmentIsDeleted = attachments.ToDictionary(
            a => a.Id,
            a => AttachmentLiveness.IsDeleted(a.DeletedHlc, a.RestoreHlc, pagesProjected.GetValueOrDefault(a.PageId)?.IsDeleted == true));

        var projectStates = projects.ToDictionary(
            p => p.Id,
            p =>
            {
                var stored = projectsProjected.GetValueOrDefault(p.Id, ProjectProjected.None);
                var key = stored.Key ?? string.Empty;
                return new ProjectState(key, key != ProjectKeys.Normalise(p.RequestedKey), stored.IsDeleted, stored.HasUnseenContent);
            });

        return new ProjectionSnapshot(
            new ValueMap<EntityId, ProjectState>(projectStates),
            new ValueMap<EntityId, TreePlacement>(tree),
            new ValueMap<EntityId, ContentState>(content),
            new ValueMap<EntityId, bool>(attachmentIsDeleted));
    }

    /// <summary>The re-projection step, under the exclusion: every projection recomputed and stored.</summary>
    private sealed class ReprojectTransaction : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            await Reprojection.Store(writer, cancellationToken);
            return TransactionEnd<bool>.Committed(true, null);
        }
    }
}
