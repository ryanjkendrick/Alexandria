using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;

namespace Alexandria.Replication.Derived;

/// <summary>
/// What the rows a transaction wrote could have changed of the activity of generations (G-6): the
/// pages whose revisions, liveness, project or attachments moved and the documents whose versions,
/// liveness or project moved, which decide which of their sources is current (a page's liveness
/// decides its attachments', P-7) and whether they are embeddable (G-5); the projects whose
/// liveness, policy or purge moved, which decide whether what they hold is embeddable; the sources a
/// generation of which was published, replaced, embedded, collected or had vectors removed, noted
/// from the generation events of the transaction (every write of a generation's row raises one, so
/// the row itself is not noted here); and, on a write of the active configuration (G-2), of a
/// profile or a space, which decide what any source is embeddable in, or a change of a space's role
/// here, every source. A generation is semantically active only while its source is embeddable, so
/// whatever ends that ends its activity, and the minimum age runs from that write (finding 148).
/// </summary>
public sealed class ActivityNotes
{
    private readonly HashSet<EntityId> _pages = [];
    private readonly HashSet<EntityId> _documents = [];
    private readonly HashSet<EntityId> _projects = [];
    private readonly HashSet<EntityRef> _sources = [];
    private bool _everySource;

    public bool IsEmpty => _pages.Count == 0 && _documents.Count == 0 && _projects.Count == 0 && _sources.Count == 0 && !_everySource;

    /// <summary>Notes what one row's write or removal could have changed.</summary>
    public void Note(RowWrite write)
    {
        ArgumentNullException.ThrowIfNull(write);
        switch (write.Row)
        {
            case PageRow page:
                _pages.Add(page.Id);
                break;
            case PageRevisionRow revision:
                _pages.Add(revision.PageId);
                break;
            case AttachmentRow attachment:
                _sources.Add(attachment.Entity);
                break;
            case DocumentRow document:
                _documents.Add(document.Id);
                break;
            case DocumentVersionRow version:
                _documents.Add(version.DocumentId);
                break;
            case ProjectRow project when LivenessMoved(write.Before as ProjectRow, write.After as ProjectRow):
                _projects.Add(project.Id);
                break;
            case ProjectModelPolicyRow policy:
                _projects.Add(policy.ProjectId);
                break;
            case ProjectModelPolicyEntryRow entry:
                _projects.Add(entry.ProjectId);
                break;
            case PurgedEntityRow purged when purged.EntityType == EntityKind.Project:
                _projects.Add(purged.EntityId);
                break;
            case ModelProfileRow or EmbeddingSpaceRow:
                _everySource = true;
                break;
            case GlobalSettingRow setting when setting.Key == DerivedSettings.ActiveChunkingConfigurationId:
                _everySource = true;
                break;
        }
    }

    /// <summary>
    /// Whether a write of a project's row could have moved whether what it holds is live (P-6): its
    /// creation, its removal, or a change of its delete records or its restore. Its other registers
    /// decide nothing of its content's activity.
    /// </summary>
    private static bool LivenessMoved(ProjectRow? before, ProjectRow? after) =>
        before is null || after is null || !before.Deletes.Equals(after.Deletes) || before.RestoreHlc != after.RestoreHlc;

    public void Note(IEnumerable<RowWrite> written)
    {
        ArgumentNullException.ThrowIfNull(written);
        foreach (var write in written)
        {
            Note(write);
        }
    }

    /// <summary>Notes a source whose generations' activity may have moved.</summary>
    public void Note(EntityRef source) => _sources.Add(source);

    /// <summary>
    /// Notes every source: a change of the role of a space at this site moves which generations its
    /// vectors make semantically active (G-6; decision 44).
    /// </summary>
    public void NoteEverySource() => _everySource = true;

    /// <summary>The sources noted, read out and forgotten.</summary>
    internal async Task<IReadOnlySet<EntityRef>> Take(ISiteReader reader, CancellationToken cancellationToken)
    {
        var sources = new HashSet<EntityRef>(_sources);
        if (_everySource)
        {
            sources.UnionWith((await reader.GenerationStores(cancellationToken)).Select(g => g.Source));
        }

        var pages = new HashSet<EntityId>(_pages);
        var documents = new HashSet<EntityId>(_documents);
        foreach (var project in _projects)
        {
            pages.UnionWith((await reader.PagesIn(project, cancellationToken)).Select(p => p.Id));
            documents.UnionWith((await reader.DocumentsIn(project, cancellationToken)).Select(d => d.Id));
        }

        foreach (var page in pages)
        {
            sources.UnionWith((await reader.RevisionsOf(page, cancellationToken)).Select(r => r.Entity));
            sources.UnionWith((await reader.AttachmentsOf(page, cancellationToken)).Select(a => a.Entity));
        }

        foreach (var document in documents)
        {
            sources.UnionWith((await reader.VersionsOf(document, cancellationToken)).Select(v => v.Entity));
        }

        _pages.Clear();
        _documents.Clear();
        _projects.Clear();
        _sources.Clear();
        _everySource = false;
        return sources;
    }
}

/// <summary>
/// Keeps, for every generation this site holds a row of, since when it has been neither lexically
/// nor semantically active for a current source (G-6): the record of that site-local event from
/// which both clocks of K-2 run (the wall clock and the running-time counter at which it began), and
/// none while it is active. A generation that becomes active again loses its record, and a later
/// stop starts a new one. Chunk collection reads the record; nothing else decides anything from it.
/// </summary>
internal static class DerivedActivity
{
    /// <summary>Brings the records of the noted sources' generations up to date, at the transaction's clocks.</summary>
    public static async Task Refresh(ISiteWriter data, ActivityNotes notes, DateTimeOffset now, RunningTime runTime, CancellationToken cancellationToken)
    {
        if (notes.IsEmpty)
        {
            return;
        }

        await data.Flush(cancellationToken);
        var rows = new ReaderReads(data, cancellationToken);
        var sources = await notes.Take(data, cancellationToken);
        if (sources.Count == 0)
        {
            return;
        }

        var configuration = await DerivedFacts.ActiveConfiguration(rows);
        foreach (var source in sources.Order())
        {
            var generations = await rows.GenerationsOf(source);
            if (generations.Count == 0)
            {
                continue;
            }

            var active = await ActiveGenerations(rows, source, generations, configuration);
            foreach (var generation in generations)
            {
                if (await data.GenerationStore(generation.Id, cancellationToken) is not { } store)
                {
                    continue;
                }

                var updated = active.Contains(generation.Id)
                    ? store with { InactiveSince = null, InactiveSinceRunTime = null }
                    : store.InactiveSince is null ? store with { InactiveSince = now, InactiveSinceRunTime = runTime } : store;
                if (updated != store)
                {
                    await data.Put(updated, cancellationToken);
                }
            }
        }

        await data.Flush(cancellationToken);
    }

    /// <summary>
    /// The generations of a source whose chunks this site keeps (G-6): none unless the source is
    /// current; then its lexically active generation, live or not (a site keeps the chunks of a
    /// deleted page's current revision while it holds the page), and the one whose vectors it keeps
    /// in each space, which is the semantically active one at a site told what it serves and, at a
    /// site not yet told, the highest ranked fully embedded in any space (<see cref="DerivedFacts.KeptEmbedded"/>;
    /// decisions 44 and 53). Keeping, not selection: what is kept beyond the selection is never selected.
    /// </summary>
    public static async Task<IReadOnlySet<EntityId>> ActiveGenerations(
        IDerivedReads rows, EntityRef source, IReadOnlyList<DerivationGenerationRow> generations, EntityId? configuration)
    {
        var active = new HashSet<EntityId>();
        if (await DerivedFacts.Source(rows, source) is not { IsCurrent: true })
        {
            return active;
        }

        if (DerivedFacts.LexicallyActive(generations, configuration) is { } lexical)
        {
            active.Add(lexical.Id);
        }

        active.UnionWith((await DerivedFacts.KeptEmbedded(rows, generations, configuration)).Values.Select(g => g.Id));
        return active;
    }
}
