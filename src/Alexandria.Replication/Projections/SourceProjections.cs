using Alexandria.Core;
using Alexandria.Core.Projections;
using Alexandria.Core.Storage;
using Alexandria.Replication.Derived;

namespace Alexandria.Replication.Projections;

/// <summary>
/// The projections per source (P-8, G-5), computed wherever they are read and stored nowhere: from
/// the currency and liveness the caller gives (stored, or recomputed by the full re-projection) and
/// from rows: the generation rows, the active configuration, the profiles, the spaces and the model
/// policies. So they need no trigger of their own, and their full recomputation differs from them
/// only where the liveness they are given does (P-1).
/// </summary>
internal static class SourceProjections
{
    /// <summary>
    /// The facts of a source the caller has worked out: its page or document, its project, whether it
    /// is current, whether it is live, and whether its page or document is orphaned (X-2), as the
    /// content projection reports it.
    /// </summary>
    public sealed record Inputs(EntityRef Source, EntityRef Root, EntityId Project, bool IsCurrent, bool IsLive, bool IsOrphaned);

    public static async Task<ValueMap<EntityId, SourceState>> Compute(ISiteReader reader, IEnumerable<Inputs> sources, CancellationToken cancellationToken)
    {
        var generations = (await reader.All<DerivationGenerationRow>(cancellationToken)).ToLookup(g => g.Source);
        var configuration = LexicalSelection.ActiveConfiguration(
            (await reader.All<GlobalSettingRow>(cancellationToken)).FirstOrDefault(s => s.Key == DerivedSettings.ActiveChunkingConfigurationId)?.Value);
        var profiles = (await reader.All<ModelProfileRow>(cancellationToken)).Select(ProfileFacts.Of).ToList();
        var spaces = (await reader.All<EmbeddingSpaceRow>(cancellationToken)).Select(s => s.Id).ToHashSet();
        var policies = (await reader.All<ProjectModelPolicyRow>(cancellationToken)).ToDictionary(p => p.ProjectId);
        var entries = (await reader.All<ProjectModelPolicyEntryRow>(cancellationToken)).ToLookup(e => e.ProjectId);

        var states = new Dictionary<EntityId, SourceState>();
        foreach (var source in sources)
        {
            var lexical = DerivedFacts.LexicallyActive([.. generations[source.Source]], configuration);
            var policy = source.IsOrphaned ? PolicyFacts.Orphan : PolicyFacts.Of(policies.GetValueOrDefault(source.Project), entries[source.Project]);
            var embeddable = Embeddability.Spaces(source.IsCurrent, source.IsLive, lexical?.OutputHash, policy, profiles, spaces);
            states[source.Source.Id] = new SourceState(
                source.Source, source.Root, source.IsCurrent, source.IsLive, lexical?.Id, new ValueSet<EntityId>(embeddable));
        }

        return new ValueMap<EntityId, SourceState>(states);
    }

    /// <summary>
    /// The inputs of every source the site holds: each revision and version that is not a stub, with
    /// whether it is its page's or document's current one (P-4) and whether the page or document and
    /// its project are live (P-5, P-6); and each attachment, current and live while it is not deleted
    /// (P-7), and live only while its project is not deleted. A project this site holds no row of,
    /// as an orphan's, is not deleted; whether a source is an orphan's is its page's or document's
    /// content projection's (X-2).
    /// </summary>
    public static IEnumerable<Inputs> Of(
        IEnumerable<PageRow> pages,
        IEnumerable<DocumentRow> documents,
        ILookup<EntityId, PageRevisionRow> revisions,
        ILookup<EntityId, DocumentVersionRow> versions,
        IEnumerable<AttachmentRow> attachments,
        IReadOnlyDictionary<EntityId, ContentState> content,
        IReadOnlyDictionary<EntityId, bool> attachmentIsDeleted,
        Func<EntityId, bool> projectDeleted)
    {
        var pageById = new Dictionary<EntityId, PageRow>();
        foreach (var page in pages)
        {
            pageById[page.Id] = page;
            var state = content[page.Id];
            var live = !state.IsDeleted && !projectDeleted(page.ProjectId);
            foreach (var revision in revisions[page.Id].Where(r => !r.IsStub))
            {
                yield return new Inputs(revision.Entity, page.Entity, page.ProjectId, state.Graph.Current == revision.Id, live, state.IsOrphaned);
            }
        }

        foreach (var document in documents)
        {
            var state = content[document.Id];
            var live = !state.IsDeleted && !projectDeleted(document.ProjectId);
            foreach (var version in versions[document.Id].Where(v => !v.IsStub))
            {
                yield return new Inputs(version.Entity, document.Entity, document.ProjectId, state.Graph.Current == version.Id, live, state.IsOrphaned);
            }
        }

        foreach (var attachment in attachments)
        {
            if (!pageById.TryGetValue(attachment.PageId, out var page))
            {
                continue;
            }

            var current = !attachmentIsDeleted.GetValueOrDefault(attachment.Id);
            yield return new Inputs(attachment.Entity, page.Entity, page.ProjectId, current, current && !projectDeleted(page.ProjectId), content[page.Id].IsOrphaned);
        }
    }
}
