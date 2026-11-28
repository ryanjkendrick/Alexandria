namespace Alexandria.Simulation.Reference;

// Stage 2: the projections P-1 to P-9 as functions of the registers. Nothing here is stored.
// `State(x).Projections` and `RecomputedProjections(x)` are this one function.

internal static class Projections
{
    public static ProjectionState Of(RegisterState rows)
    {
        var content = new Dictionary<EntityId, ContentProjection>();
        foreach (var page in rows.Pages.Values)
        {
            content[page.Page.Id] = Content(rows, page.Page, page.Deletes, page.RestoreHlc);
        }

        foreach (var document in rows.Documents.Values)
        {
            content[document.Document.Id] = Content(rows, document.Document, document.Deletes, document.RestoreHlc);
        }

        var attachments = rows.Attachments.Values.ToDictionary(a => a.Attachment.Id, a => AttachmentIsDeleted(rows, content, a));
        var keys = ProjectKeys(rows);
        var projects = rows.Projects.Values.ToDictionary(
            p => p.Project.Id,
            p => new ProjectProjection(
                keys[p.Project.Id],
                keys[p.Project.Id] != p.RequestedKey.Value,
                IsProjectDeleted(p),
                HasUnseenContent(rows, content, attachments, p)));
        return new ProjectionState
        {
            Projects = new(projects),
            Tree = new(PageTree(rows, content)),
            Content = new(content),
            AttachmentIsDeleted = new(attachments),
            Sources = new(Sources(rows, content, attachments, projects)),
        };
    }

    // ---- P-3: project keys ---------------------------------------------------------------------

    /// <summary>
    /// P-3: projects are taken in the order of their key registers' HLCs, ties by lowest project id;
    /// each receives its requested key if no earlier allocation holds it, else the first of key-2,
    /// key-3, ... that none holds. A deleted project keeps its key.
    /// </summary>
    private static Dictionary<EntityId, string> ProjectKeys(RegisterState rows)
    {
        var allocated = new Dictionary<EntityId, string>();
        var taken = new HashSet<string>(StringComparer.Ordinal);
        foreach (var project in rows.Projects.Values.OrderBy(p => p.RequestedKey.Hlc).ThenBy(p => p.Project.Id, IdentifierOrder.Entities))
        {
            var key = project.RequestedKey.Value;
            for (var n = 2; taken.Contains(key); n++)
            {
                key = project.RequestedKey.Value + "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            taken.Add(key);
            allocated[project.Project.Id] = key;
        }

        return allocated;
    }

    // ---- P-6: project liveness -----------------------------------------------------------------

    /// <summary>P-6: the delete records newer than the project's restore.</summary>
    private static List<ProjectDeleteRecord> LiveDeletes(ProjectView project) =>
        [.. project.Deletes.Where(d => project.RestoreHlc is not { } restore || d.DeletedHlc > restore)];

    /// <summary>P-6: a project is deleted when some delete record is newer than its restore.</summary>
    private static bool IsProjectDeleted(ProjectView project) => LiveDeletes(project).Count != 0;

    /// <summary>
    /// P-6: unseen content stands while the project is deleted and some live content has membership
    /// coordinates that no delete record in D covers (a record covers what is at or below its
    /// watermark for the origin incarnation, or what it lists).
    /// </summary>
    private static bool HasUnseenContent(
        RegisterState rows,
        Dictionary<EntityId, ContentProjection> content,
        Dictionary<EntityId, bool> attachments,
        ProjectView project)
    {
        var records = LiveDeletes(project);
        return records.Count != 0 && MembershipCoordinates(rows, content, attachments, project.Project).Any(c => !records.Any(r => Covers(r, c)));
    }

    private static bool Covers(ProjectDeleteRecord record, Coordinates coordinates) =>
        (record.ObservedWatermarks.TryGetValue(coordinates.Stream, out var watermark) && coordinates.Sequence <= watermark)
        || record.ObservedAbove.Contains(coordinates);

    /// <summary>
    /// P-6: the membership coordinates of the project's live content: for a page or document that
    /// is not deleted, those of the write its ProjectId register holds (N-3); for each revision,
    /// version and undeleted attachment of one, its own creation coordinates.
    /// </summary>
    internal static IEnumerable<Coordinates> MembershipCoordinates(
        RegisterState rows,
        IReadOnlyDictionary<EntityId, ContentProjection> content,
        IReadOnlyDictionary<EntityId, bool> attachments,
        EntityRef project)
    {
        foreach (var page in rows.Pages.Values.Where(p => p.ProjectId.Value == project && !content[p.Page.Id].IsDeleted))
        {
            yield return page.ProjectIdOrigin;
            foreach (var revision in rows.Revisions.Values.Where(r => r.Owner == page.Page && !r.IsStub)) // P-6: a stub is not live content
            {
                yield return revision.Origin;
            }

            foreach (var attachment in rows.Attachments.Values.Where(a => a.Page == page.Page && !attachments[a.Attachment.Id]))
            {
                yield return attachment.Origin;
            }
        }

        foreach (var document in rows.Documents.Values.Where(d => d.ProjectId.Value == project && !content[d.Document.Id].IsDeleted))
        {
            yield return document.ProjectIdOrigin;
            foreach (var version in rows.Revisions.Values.Where(r => r.Owner == document.Document && !r.IsStub))
            {
                yield return version.Origin;
            }
        }
    }

    // ---- P-4, P-5: current revision, conflict, liveness of a page or document ------------------

    private static ContentProjection Content(RegisterState rows, EntityRef owner, ValueSet<ContentDeleteRecord> deletes, Hlc? restoreHlc)
    {
        var graph = rows.Revisions.Values.Where(r => r.Owner == owner).ToDictionary(r => r.Revision.Id);
        var heads = EffectiveHeads(graph);
        var current = heads.Select(h => graph[h]).OrderBy(r => r.Hlc).ThenByDescending(r => r.Revision.Id, IdentifierOrder.Entities).LastOrDefault();

        // P-5: D is the records newer than the restore; a record covers a revision that is one of its heads or their ancestor.
        var inForce = deletes.Where(d => restoreHlc is not { } restore || d.DeletedHlc > restore).ToList();
        var covered = new HashSet<EntityId>();
        foreach (var record in inForce)
        {
            foreach (var head in record.DeletedHeads)
            {
                covered.Add(head);
                covered.UnionWith(Ancestors(graph, head));
            }
        }

        var isDeleted = inForce.Count != 0 && heads.All(covered.Contains);
        return new ContentProjection(
            new ValueSet<EntityId>(heads),
            current?.Revision,
            heads.Count > 1,
            isDeleted,
            inForce.Count != 0 && !isDeleted,
            rows.PurgeSet.ContainsKey((owner.Kind == EntityKind.Page ? rows.Pages[owner.Id].ProjectId.Value : rows.Documents[owner.Id].ProjectId.Value).Id)); // X-2: content whose project is purged is orphaned.
    }

    /// <summary>P-4: the unpurged revisions that have no unpurged descendant; a stub is transparent.</summary>
    private static List<EntityId> EffectiveHeads(Dictionary<EntityId, RevisionView> graph)
    {
        var children = new Dictionary<EntityId, List<EntityId>>();
        foreach (var revision in graph.Values)
        {
            foreach (var parent in revision.MergedFrom.Concat(revision.Parent is { } p ? [p] : []))
            {
                if (!children.TryGetValue(parent, out var list))
                {
                    children[parent] = list = [];
                }

                list.Add(revision.Revision.Id);
            }
        }

        return [.. graph.Values.Where(r => !r.IsStub && !Descendants(children, r.Revision.Id).Any(d => graph.TryGetValue(d, out var v) && !v.IsStub)).Select(r => r.Revision.Id)];
    }

    private static HashSet<EntityId> Descendants(Dictionary<EntityId, List<EntityId>> children, EntityId start) =>
        Reach(start, id => children.GetValueOrDefault(id) ?? []);

    private static HashSet<EntityId> Ancestors(Dictionary<EntityId, RevisionView> graph, EntityId start) =>
        Reach(start, id => graph.TryGetValue(id, out var r) ? r.MergedFrom.Concat(r.Parent is { } p ? [p] : []) : []);

    private static HashSet<EntityId> Reach(EntityId start, Func<EntityId, IEnumerable<EntityId>> next)
    {
        var seen = new HashSet<EntityId>();
        var pending = new Stack<EntityId>(next(start));
        while (pending.Count != 0)
        {
            var id = pending.Pop();
            if (seen.Add(id))
            {
                foreach (var onward in next(id))
                {
                    pending.Push(onward);
                }
            }
        }

        return seen;
    }

    // ---- P-7: liveness of an attachment --------------------------------------------------------

    /// <summary>P-7: deleted when its DeletedHlc is above its RestoreHlc, or its page is deleted.</summary>
    private static bool AttachmentIsDeleted(RegisterState rows, Dictionary<EntityId, ContentProjection> content, AttachmentView attachment)
    {
        var own = attachment.Deleted is { } deleted && (attachment.RestoreHlc is not { } restore || deleted.DeletedHlc > restore);
        return own || (content.TryGetValue(attachment.Page.Id, out var page) && page.IsDeleted);
    }

    // ---- P-2: the page tree --------------------------------------------------------------------

    /// <summary>
    /// P-2: a requested parent is effective only if it exists, is live and is in the page's project;
    /// otherwise the page is at the root of its project and flagged. A cycle is broken at the member
    /// whose parent register has the highest HLC (ties by lowest page id), which is placed at the
    /// root and flagged; the walk is repeated until no cycle remains.
    /// </summary>
    private static Dictionary<EntityId, TreeProjection> PageTree(RegisterState rows, Dictionary<EntityId, ContentProjection> content)
    {
        var parent = new Dictionary<EntityId, EntityId?>();
        var displaced = new HashSet<EntityId>();
        foreach (var page in rows.Pages.Values)
        {
            parent[page.Page.Id] = null;
            if (page.RequestedParent.Value is not { } requested)
            {
                continue;
            }

            if (rows.Pages.TryGetValue(requested.Id, out var candidate)
                && !content[requested.Id].IsDeleted
                && candidate.ProjectId.Value == page.ProjectId.Value)
            {
                parent[page.Page.Id] = requested.Id;
            }
            else
            {
                displaced.Add(page.Page.Id);
            }
        }

        while (FindCycle(parent) is { } cycle)
        {
            var broken = cycle.OrderBy(id => rows.Pages[id].RequestedParent.Hlc).ThenByDescending(id => id).Last();
            parent[broken] = null;
            displaced.Add(broken);
        }

        return parent.ToDictionary(
            entry => entry.Key,
            entry => new TreeProjection(entry.Value is { } p ? new EntityRef(EntityKind.Page, p) : null, displaced.Contains(entry.Key)));
    }

    private static List<EntityId>? FindCycle(Dictionary<EntityId, EntityId?> parent)
    {
        foreach (var start in parent.Keys.OrderBy(k => k))
        {
            var walk = new List<EntityId>();
            EntityId? at = start;
            while (at is { } id && !walk.Contains(id))
            {
                walk.Add(id);
                at = parent[id];
            }

            if (at is { } entered)
            {
                return walk[walk.IndexOf(entered)..];
            }
        }

        return null;
    }

    // ---- P-4 to P-8, G-5: sources ---------------------------------------------------------------

    /// <summary>G-2: the active chunking configuration is the register GlobalSetting(ActiveChunkingConfigurationId).</summary>
    internal static EntityId? ActiveConfiguration(RegisterState rows) =>
        rows.Settings.TryGetValue(SettingKeys.ActiveChunkingConfigurationId, out var setting) && Guid.TryParse(setting.Value, out var id) && id != Guid.Empty
            ? new EntityId(id)
            : null;

    /// <summary>P-8: the published generation of a source ranking highest by (ConfigId is the active configuration, ExtractorVersion, ChunkerVersion, ConfigId).</summary>
    internal static GenerationView? LexicallyActive(RegisterState rows, EntityRef source)
    {
        var active = ActiveConfiguration(rows);
        return rows.Generations.Values
            .Where(g => g.Source == source)
            .OrderBy(g => g.Configuration.Id == active ? 1 : 0)
            .ThenBy(g => g.ExtractorVersion)
            .ThenBy(g => g.ChunkerVersion)
            .ThenBy(g => g.Configuration.Id, IdentifierOrder.Entities)
            .LastOrDefault();
    }

    /// <summary>
    /// G-5: whether the project's model policy allows an eligible profile of the space: one that is not retired
    /// and, for a restricted project, is on the allow-list with a verified identity. A project with no policy
    /// row is not restricted.
    /// </summary>
    internal static bool PolicyAllows(RegisterState rows, EntityRef project, EntityId space)
    {
        var restricted = rows.ProjectModelPolicies.TryGetValue(project.Id, out var policy) && policy.IsRestricted.Value;
        return rows.ModelProfiles.Values.Any(profile =>
            profile.Role == ModelRole.Embedding
            && profile.EmbeddingSpace is { } profileSpace && profileSpace.Id == space
            && !profile.IsRetired.Value
            && (!restricted
                || (profile.IdentityVerified.Value
                    && rows.Relations.TryGetValue(RowIds.Relation("ProjectModelPolicyEntry", Payload.Ref(project), Payload.Ref(profile.Profile)), out var entry)
                    && entry.Flag is { Value: true })));
    }

    /// <summary>G-5: a source is embeddable in a space when it is current and live, its lexically active generation has a chunk, and the policy allows an eligible profile of the space.</summary>
    private static ValueSet<EntityRef> EmbeddableIn(RegisterState rows, EntityRef source, bool currentAndLive, EntityRef project)
    {
        if (!currentAndLive || LexicallyActive(rows, source) is not { } generation || !GenerationOutput.HasChunks(generation.OutputHash))
        {
            return ValueSet<EntityRef>.Empty;
        }

        return new ValueSet<EntityRef>(rows.EmbeddingSpaces.Values.Where(space => PolicyAllows(rows, project, space.Space.Id)).Select(space => space.Space));
    }

    private static Dictionary<EntityId, SourceProjection> Sources(
        RegisterState rows,
        Dictionary<EntityId, ContentProjection> content,
        Dictionary<EntityId, bool> attachments,
        Dictionary<EntityId, ProjectProjection> projects)
    {
        var sources = new Dictionary<EntityId, SourceProjection>();
        // P-5: content orphaned by the purge of its project is not deleted: it is live; it loses visibility (X-2) and embeddability (G-5).
        bool ProjectIsLive(EntityRef project) => !projects.TryGetValue(project.Id, out var p) || !p.IsDeleted;

        foreach (var revision in rows.Revisions.Values.Where(r => !r.IsStub)) // X-6: a stub is transparent: it is no source.
        {
            var owner = revision.Owner;
            var project = owner.Kind == EntityKind.Page ? rows.Pages[owner.Id].ProjectId.Value : rows.Documents[owner.Id].ProjectId.Value;
            var isCurrent = content[owner.Id].CurrentRevision == revision.Revision;
            var isLive = !content[owner.Id].IsDeleted && ProjectIsLive(project);
            sources[revision.Revision.Id] = new SourceProjection(
                revision.Revision,
                owner,
                isCurrent,
                isLive,
                LexicallyActive(rows, revision.Revision)?.Generation,
                EmbeddableIn(rows, revision.Revision, isCurrent && isLive && !content[owner.Id].IsOrphaned, project));
        }

        foreach (var attachment in rows.Attachments.Values)
        {
            var deleted = attachments[attachment.Attachment.Id];
            var attachmentProject = rows.Pages[attachment.Page.Id].ProjectId.Value;
            var attachmentLive = !deleted && ProjectIsLive(attachmentProject);
            sources[attachment.Attachment.Id] = new SourceProjection(
                attachment.Attachment,
                attachment.Page,
                !deleted,
                attachmentLive,
                LexicallyActive(rows, attachment.Attachment)?.Generation,
                EmbeddableIn(rows, attachment.Attachment, !deleted && attachmentLive && !content[attachment.Page.Id].IsOrphaned, attachmentProject));
        }

        return sources;
    }
}
