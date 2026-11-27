using Alexandria.Core;
using Alexandria.Core.Projections;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Changes;
using Alexandria.Replication.Projections;

namespace Alexandria.Replication.Derived;

/// <summary>The name of the global setting whose register holds the active chunking configuration (G-2).</summary>
public static class DerivedSettings
{
    public const string ActiveChunkingConfigurationId = "ActiveChunkingConfigurationId";
}

/// <summary>
/// One source as D-4, G-5, G-6 and G-7 read it: the page or document it belongs to, the site where it
/// was created (the origin of G-3 and G-4), its project, whether it is current (P-4; an attachment is
/// its own current source while it is not deleted, P-7), whether it is live (P-5, P-6, P-7) and
/// whether its page or document is orphaned (X-2), as the projections decide it
/// (<see cref="ProjectionInputs.IsOrphaned"/>). An orphan is live by its own liveness alone, and
/// embeddable in no space (G-5; decision 44).
/// </summary>
public sealed record SourceFacts(EntityRef Source, EntityRef Root, SiteId Origin, EntityId? Project, bool IsCurrent, bool IsLive, bool IsOrphaned);

/// <summary>
/// The facts of derived data, computed from rows through the projection functions of
/// <c>Alexandria.Core.Projections</c>, so that a rule, a job and an observation that read them read
/// rows only, and agree with the stored projections wherever those equal their recomputation (P-1).
/// </summary>
internal static class DerivedFacts
{
    /// <summary>The facts of a source; null when this site holds no row of it, or only a purged revision's stub.</summary>
    public static async Task<SourceFacts?> Source(IDerivedReads rows, EntityRef source)
    {
        if (source.Kind == EntityKind.PageRevision)
        {
            if (await rows.Find<PageRevisionRow>(source.Id) is not { IsStub: false } revision
                || await rows.Find<PageRow>(revision.PageId) is not { } page)
            {
                return null;
            }

            var (graph, deleted) = await PageState(rows, page);
            return new SourceFacts(
                source, page.Entity, revision.OriginSite, page.ProjectId, graph.Current == revision.Id, !deleted && !await ProjectDeleted(rows, page.ProjectId), await Orphaned(rows, page.ProjectId));
        }

        if (source.Kind == EntityKind.DocumentVersion)
        {
            if (await rows.Find<DocumentVersionRow>(source.Id) is not { IsStub: false } version
                || await rows.Find<DocumentRow>(version.DocumentId) is not { } document)
            {
                return null;
            }

            var nodes = (await rows.VersionsOf(document.Id)).Select(ProjectionInputs.Node).ToList();
            var graph = RevisionGraph.Project(nodes);
            var liveness = ContentLiveness.Of(document.Deletes, document.RestoreHlc, nodes, graph.EffectiveHeads);
            return new SourceFacts(
                source,
                document.Entity,
                version.OriginSite,
                document.ProjectId,
                graph.Current == version.Id,
                !liveness.IsDeleted && !await ProjectDeleted(rows, document.ProjectId),
                await Orphaned(rows, document.ProjectId));
        }

        if (source.Kind == EntityKind.Attachment)
        {
            if (await rows.Find<AttachmentRow>(source.Id) is not { } attachment || await rows.Find<PageRow>(attachment.PageId) is not { } page)
            {
                return null;
            }

            var (_, pageDeleted) = await PageState(rows, page);
            var deleted = AttachmentLiveness.IsDeleted(attachment.DeletedHlc, attachment.RestoreHlc, pageDeleted);
            return new SourceFacts(
                source, page.Entity, attachment.OriginSite, page.ProjectId, !deleted, !deleted && !await ProjectDeleted(rows, page.ProjectId), await Orphaned(rows, page.ProjectId));
        }

        return null;
    }

    /// <summary>The active chunking configuration, as the replicated register holds it (G-2).</summary>
    public static async Task<EntityId?> ActiveConfiguration(IDerivedReads rows) =>
        LexicalSelection.ActiveConfiguration((await rows.Find<GlobalSettingRow>(DerivedIds.Setting(DerivedSettings.ActiveChunkingConfigurationId)))?.Value);

    /// <summary>
    /// The policy G-5 reads for a source: its project's; for an orphan, one that allows no profile
    /// (decision 44). Every use of the predicate reads it here: step 4 of D-4, the reconciler, a
    /// local embedding and a cut-over (through <see cref="EmbeddableIn"/>).
    /// </summary>
    public static async Task<PolicyFacts> Policy(IDerivedReads rows, SourceFacts source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.IsOrphaned ? PolicyFacts.Orphan
            : source.Project is { } id ? PolicyFacts.Of(await rows.Find<ProjectModelPolicyRow>(id), await rows.PolicyEntriesOf(id))
            : PolicyFacts.Unrestricted;
    }

    /// <summary>The profiles G-5 reads, as its facts.</summary>
    public static async Task<IReadOnlyList<ProfileFacts>> Profiles(IDerivedReads rows) => [.. (await rows.Profiles()).Select(ProfileFacts.Of)];

    /// <summary>The lexically active generation of a source (P-8) among the rows given; null when it has none.</summary>
    public static DerivationGenerationRow? LexicallyActive(IReadOnlyList<DerivationGenerationRow> generations, EntityId? activeConfiguration)
    {
        var id = LexicalSelection.Active(generations.Select(GenerationKey.Of), activeConfiguration);
        return generations.FirstOrDefault(g => g.Id == id);
    }

    /// <summary>
    /// Whether a generation has full-text entries at this site, its chunks held (G-6's first
    /// sentence; decision 53, the fuzzer's 116): it is the lexically active generation (P-8) of a
    /// source that is current and live. What a site keeps beyond that, as the chunks of a deleted
    /// page's current revision while it holds the page, is rows, which no search reads.
    /// </summary>
    public static bool FullTextIndexed(SourceFacts? source, DerivationGenerationRow? lexicallyActive, DerivationGenerationRow generation)
    {
        ArgumentNullException.ThrowIfNull(generation);
        return source is { IsCurrent: true, IsLive: true } && lexicallyActive?.Id == generation.Id;
    }

    /// <summary>
    /// The spaces a source is embeddable in (G-5): current and live, its lexically active generation
    /// with at least one chunk, and its project's policy allowing an eligible profile of the space.
    /// </summary>
    public static async Task<IReadOnlySet<EntityId>> EmbeddableIn(IDerivedReads rows, SourceFacts source, DerivationGenerationRow? lexicallyActive)
    {
        if (!source.IsCurrent || !source.IsLive || lexicallyActive is null || !GenerationOutput.HasChunks(lexicallyActive.OutputHash))
        {
            return new HashSet<EntityId>();
        }

        var profiles = await Profiles(rows);
        var spaces = new HashSet<EntityId>();
        foreach (var space in profiles.Select(p => p.Space).OfType<EntityId>().Distinct())
        {
            if (await rows.Find<EmbeddingSpaceRow>(space) is not null)
            {
                spaces.Add(space);
            }
        }

        return Embeddability.Spaces(true, true, lexicallyActive.OutputHash, await Policy(rows, source), profiles, spaces);
    }

    /// <summary>
    /// Whether this site holds a generation fully embedded in a space: it holds the generation's
    /// chunks, there is at least one, and every one has a vector in the space of the text the row
    /// records (D-4 step 5; the semantically active generation of P-8).
    /// </summary>
    public static async Task<bool> FullyEmbedded(IDerivedReads rows, DerivationGenerationRow generation, EntityId space)
    {
        if (await rows.GenerationStore(generation.Id) is not { ChunksPresent: true })
        {
            return false;
        }

        var chunks = await rows.ChunksOf(generation.Id);
        if (chunks.Count == 0)
        {
            return false;
        }

        var embedded = (await rows.EmbeddingsOf(generation.Id))
            .Where(v => v.EmbeddingSpaceId == space && v.OutputHash == generation.OutputHash)
            .Select(v => v.ChunkId)
            .ToHashSet();
        return chunks.All(c => embedded.Contains(c.Id));
    }

    /// <summary>
    /// Selection: the semantically active generation of a source in each space this site serves,
    /// active or warming, where the source is embeddable (P-8, G-5, G-6), the highest ranked of its
    /// generations that are fully embedded there; what a semantic search would read. A space neither
    /// active nor warming here makes no generation semantically active, so a site that has not yet
    /// been told what it serves has none (decision 53, the fuzzer's 114); nor does a space the source
    /// is not embeddable in, so a superseded or deleted source, or one its project's policy keeps from
    /// the space, selects nothing there, whether or not the reconciler has yet removed its vectors
    /// (decision 55, the fuzzer's 129). It is site-local, and not claimed to converge. What the site
    /// keeps is <see cref="KeptEmbedded"/>.
    /// </summary>
    public static Task<IReadOnlyDictionary<EntityId, DerivationGenerationRow>> SemanticallyActive(
        IDerivedReads rows, IReadOnlyList<DerivationGenerationRow> generations, EntityId? activeConfiguration) =>
        HighestFullyEmbedded(rows, generations, activeConfiguration, everySpaceUntilTold: false);

    /// <summary>
    /// Keeping: the generation of a source whose vectors, and so whose chunks, this site keeps in each
    /// space on the ground of what it serves (G-6), in the spaces the source is embeddable in, as for
    /// selection: a source that is not embeddable in a space keeps no generation active there (G-5;
    /// decision 55), and its vectors go with the reconciler. At a site told what it serves it is the
    /// semantically active one, so the reconciler removes the vectors held in a space neither active
    /// nor warming here and its generations' chunks go by the usual ages (decision 44). A site that has
    /// never been given a role for any space, as a seeded site until its roles are set, removes
    /// nothing on that ground: there every space counts, and the chunks and vectors its seed carried
    /// stay until it is told (decisions 44 and 53), though it selects none of them. Told is holding
    /// any role row, a retired one included, so a site that retires its only space loses that space's
    /// vectors at the reconciler's next run and its generations' chunks by the usual ages; a restored
    /// site holds its backup's roles.
    /// </summary>
    public static Task<IReadOnlyDictionary<EntityId, DerivationGenerationRow>> KeptEmbedded(
        IDerivedReads rows, IReadOnlyList<DerivationGenerationRow> generations, EntityId? activeConfiguration) =>
        HighestFullyEmbedded(rows, generations, activeConfiguration, everySpaceUntilTold: true);

    /// <summary>
    /// The highest ranked of a source's generations, <paramref name="generations"/> being those of one
    /// source, fully embedded in each space that counts: of the spaces the source is embeddable in
    /// (G-5), those this site serves; and, where <paramref name="everySpaceUntilTold"/>, every one at a
    /// site that holds no role row.
    /// </summary>
    private static async Task<IReadOnlyDictionary<EntityId, DerivationGenerationRow>> HighestFullyEmbedded(
        IDerivedReads rows, IReadOnlyList<DerivationGenerationRow> generations, EntityId? activeConfiguration, bool everySpaceUntilTold)
    {
        var active = new Dictionary<EntityId, DerivationGenerationRow>();
        if (generations.Count == 0)
        {
            return active;
        }

        var source = generations[0].Source;
        if (generations.Any(g => g.Source != source))
        {
            throw new ArgumentException("The generations of one source are judged together.", nameof(generations));
        }

        var facts = await Source(rows, source);
        var embeddable = facts is null ? new HashSet<EntityId>() : await EmbeddableIn(rows, facts, LexicallyActive(generations, activeConfiguration));
        var roles = await rows.SpaceRoles();
        var served = roles.Where(r => r.Role is EmbeddingSpaceRole.Active or EmbeddingSpaceRole.Warming).Select(r => r.SpaceId).ToHashSet();
        var everySpace = everySpaceUntilTold && roles.Count == 0;
        foreach (var generation in generations)
        {
            var spaces = (await rows.EmbeddingsOf(generation.Id)).Select(v => v.EmbeddingSpaceId).Distinct()
                .Where(s => embeddable.Contains(s) && (everySpace || served.Contains(s))).ToList();
            foreach (var space in spaces)
            {
                if (!await FullyEmbedded(rows, generation, space))
                {
                    continue;
                }

                if (!active.TryGetValue(space, out var held)
                    || LexicalSelection.Compare(GenerationKey.Of(generation), GenerationKey.Of(held), activeConfiguration) > 0)
                {
                    active[space] = generation;
                }
            }
        }

        return active;
    }

    /// <summary>A page's revision graph and whether the page is deleted (P-4, P-5), from its rows.</summary>
    private static async Task<(GraphProjection Graph, bool Deleted)> PageState(IDerivedReads rows, PageRow page)
    {
        var nodes = (await rows.RevisionsOf(page.Id)).Select(ProjectionInputs.Node).ToList();
        var graph = RevisionGraph.Project(nodes);
        return (graph, ContentLiveness.Of(page.Deletes, page.RestoreHlc, nodes, graph.EffectiveHeads).IsDeleted);
    }

    /// <summary>Whether content of a project is orphaned (X-2): the projections' own test, on the project's purge row.</summary>
    private static async Task<bool> Orphaned(IDerivedReads rows, EntityId project) =>
        ProjectionInputs.IsOrphaned(project, await rows.Find<PurgedEntityRow>(project) is null ? new HashSet<EntityId>() : new HashSet<EntityId> { project });

    /// <summary>Whether a project is deleted (P-6), from its row; a project this site holds no row of (purged) is not.</summary>
    private static async Task<bool> ProjectDeleted(IDerivedReads rows, EntityId project) =>
        await rows.Find<ProjectRow>(project) is { } row && ProjectLiveness.Standing(row.Deletes, row.RestoreHlc).Count != 0;
}

/// <summary>The reads of derived data over a reader, for a job, a local write or an observation.</summary>
internal sealed class ReaderReads(ISiteReader reader, CancellationToken cancellationToken) : IDerivedReads
{
    public Task<T?> Find<T>(EntityId key)
        where T : ReplicatedRow => reader.Find<T>(key, cancellationToken);

    public Task<IReadOnlyList<PageRevisionRow>> RevisionsOf(EntityId page) => reader.RevisionsOf(page, cancellationToken);

    public Task<IReadOnlyList<DocumentVersionRow>> VersionsOf(EntityId document) => reader.VersionsOf(document, cancellationToken);

    public Task<IReadOnlyList<AttachmentRow>> AttachmentsOf(EntityId page) => reader.AttachmentsOf(page, cancellationToken);

    public Task<IReadOnlyList<ProjectModelPolicyEntryRow>> PolicyEntriesOf(EntityId project) => reader.PolicyEntriesOf(project, cancellationToken);

    public async Task<IReadOnlyList<ModelProfileRow>> Profiles() => await reader.All<ModelProfileRow>(cancellationToken);

    public Task<IReadOnlyList<DerivationGenerationRow>> GenerationsOf(EntityRef source) => reader.GenerationsOf(source, cancellationToken);

    public Task<IReadOnlyList<DerivationGenerationRow>> GenerationsUnder(EntityRef root) => reader.GenerationsUnder(root, cancellationToken);

    public Task<IReadOnlyList<ChunkRow>> ChunksOf(EntityId generation) => reader.ChunksOf(generation, cancellationToken);

    public Task<IReadOnlyList<EmbeddingRow>> EmbeddingsOf(EntityId generation) => reader.EmbeddingsOf(generation, cancellationToken);

    public Task<GenerationStoreRow?> GenerationStore(EntityId generation) => reader.GenerationStore(generation, cancellationToken);

    public Task<IReadOnlyList<EmbeddingSpaceStateRow>> SpaceRoles() => reader.SpaceRoles(cancellationToken);
}
