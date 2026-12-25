using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Reference;

// The recomputation: the state of a site as a pure function of the set of changes it holds (and,
// for a seeded site, of the rows its seed delivered). Nothing in this file keeps a value between two
// questions. Each function is named after its rule and cites it.

internal static class Recomputation
{
    // ---- Which changes count (D-1, D-2, D-3, D-9) -----------------------------------------------

    /// <summary>D-9: a change of a type this build does not know, or one whose payload it cannot read (decisions 125 and 136), is not applied; it waits.</summary>
    public static bool IsUnknown(ChangeEnvelope change, SiteBuild build) =>
        !change.EntityType.IsKnown || !change.Operation.IsKnown || build.UnknownChangeTypes.Contains(change.Type)
        || (change.RemovalVersion is { } removal && removal > RemovalVersionOf(build, change.EntityType))
        || !PayloadForms.Reads(change);

    /// <summary>D-9: the removal version a build implements for an entity type; 1 when the map does not name it.</summary>
    public static RemovalVersion RemovalVersionOf(SiteBuild build, EntityKind kind) =>
        build.RemovalVersions.TryGetValue(kind, out var version) ? version : new RemovalVersion(1);

    /// <summary>
    /// D-9: whether a change that waits is held back as unknown, as it was last judged. Judgement happens at its arrival, at the arrival of what it waits for
    /// (<see cref="Counted"/>), at the start of every exchange and at the override of skew, each under the build the site runs then (T-4, decision 74); a change
    /// of build judges nothing by itself, so what a waiting change is shown as waiting for, and what it does to the watermark, stay as they were until it is
    /// next judged. A change that has joined stays joined when the build changes.
    /// </summary>
    public static bool IsUnknown(ChangeRecord record, SiteBuild current) =>
        !record.Own && record.Disposition is null && IsUnknown(record.Envelope, record.JudgedUnder ?? current);

    /// <summary>
    /// D-1, D-2: the changes that count, in the order they came to count. A change counts once every
    /// entity it depends on exists in the rows of the seed or is created by a change that counts.
    /// The rest wait. The result is the least fixed point, so it does not depend on arrival order.
    /// </summary>
    /// <remarks>
    /// D-9 (decision 74): the arrival of what a waiting change waits for judges it, under the build the site runs then (<paramref name="current"/>). A received
    /// change whose dependencies have all arrived and which that build cannot read does not count: it waits as unknown from then, and is added to
    /// <paramref name="judgedUnknown"/> so that the site records the judgement (<see cref="SiteLogic.JudgeArrived"/>). D-5 (decision 75): a change judged to wait
    /// (<see cref="ChangeRecord.WaitedFor"/>) is judged again only when something it waited for has arrived, received: a row the site's own write created judges
    /// nothing, so the change goes on waiting until then or until the next exchange.
    /// </remarks>
    public static List<ChangeRecord> Counted(
        IEnumerable<ChangeRecord> records, RegisterState? baseRows, SiteBuild current, bool includeScopeHits = false, List<ChangeRecord>? judgedUnknown = null)
    {
        var existing = ExistingInRows(baseRows);
        var waiting = records.Where(r => !r.Excluded && !r.Deferred && !r.Awaiting && !IsUnknown(r, current)).OrderBy(r => r.Arrival).ToList();

        // X-1, X-2: the purge set is every purge that counts, and the seed's. A change with an entity of its
        // purge scope in it is a no-op and never counts. D-2: a purged entity satisfies a dependency.
        var purged = PurgedEntities(waiting.Where(r => r.Envelope.Operation == OperationKind.Purge), baseRows);
        existing.UnionWith(purged);
        var remaining = waiting.Where(r => includeScopeHits || r.Envelope.Operation == OperationKind.Purge || !r.Envelope.PurgeScope.Entities.Any(purged.Contains)).ToList();

        // D-5 (decision 75): what has arrived, received, as against what the site's own writes made. A change judged to wait goes on waiting until something it
        // waited for arrives this way; a row the site itself created judges nothing.
        var received = ExistingInRows(baseRows);
        received.UnionWith(PurgedEntities(waiting.Where(r => !r.Own && r.Envelope.Operation == OperationKind.Purge), baseRows));
        var counted = new List<ChangeRecord>();
        bool progress;
        do
        {
            progress = false;
            for (var i = 0; i < remaining.Count; i++)
            {
                var change = remaining[i];
                if (MissingDependencies(change.Envelope, existing).Count == 0 && (change.WaitedFor is not { } waitedFor || waitedFor.Any(received.Contains)))
                {
                    if (!change.Own && change.Disposition is null && IsUnknown(change.Envelope, current))
                    {
                        judgedUnknown?.Add(change); // D-9 (decision 74): judged at the arrival of what it waited for, under a build that cannot read it.
                        remaining.RemoveAt(i--);
                        continue;
                    }

                    counted.Add(change);
                    existing.UnionWith(Creates(change.Envelope));
                    if (!change.Own)
                    {
                        received.UnionWith(Creates(change.Envelope));
                    }

                    remaining.RemoveAt(i--);
                    progress = true;
                }
            }
        }
        while (progress);
        return counted;
    }

    /// <summary>
    /// D-1, D-2: the entities that exist for <paramref name="counted"/>: the rows a seed delivered, the purged entities and every row a change of
    /// <paramref name="counted"/> created, as <see cref="Counted"/> reckons them.
    /// </summary>
    public static HashSet<EntityRef> Existing(IEnumerable<ChangeRecord> counted, RegisterState? baseRows)
    {
        var list = counted.ToList();
        var existing = ExistingInRows(baseRows);
        existing.UnionWith(PurgedEntities(list.Where(r => r.Envelope.Operation == OperationKind.Purge), baseRows));
        foreach (var record in list)
        {
            existing.UnionWith(Creates(record.Envelope));
        }

        return existing;
    }

    /// <summary>X-1: the entities in the purge set: the purges that count, and the rows a seed delivered.</summary>
    public static HashSet<EntityRef> PurgedEntities(IEnumerable<ChangeRecord> purges, RegisterState? baseRows)
    {
        var set = new HashSet<EntityRef>(purges.Select(p => p.Envelope.Entity));
        set.UnionWith(baseRows?.PurgeSet.Values.Select(v => v.Entity) ?? []);
        return set;
    }

    /// <summary>
    /// X-1: the purge set, keyed by entity. Whether an entity is purged is membership alone. The other
    /// fields merge the same in any order: the lowest HLC among the purges seen, with its reason, actor,
    /// coordinates and stub; and, once any purge was an expunge, the lowest-HLC expunge.
    /// </summary>
    public static ValueMap<EntityId, PurgeRecord> PurgeSet(IEnumerable<ChangeRecord> counted, RegisterState? baseRows)
    {
        var all = new Dictionary<EntityRef, List<(Hlc Hlc, PurgeReason Reason, EntityId? Actor, Coordinates Origin, RevisionStub? Stub, string? Text)>>();
        void Add(EntityRef entity, (Hlc, PurgeReason, EntityId?, Coordinates, RevisionStub?, string?) item)
        {
            if (!all.TryGetValue(entity, out var list))
            {
                all[entity] = list = [];
            }

            list.Add(item);
        }

        foreach (var held in baseRows?.PurgeSet.Values ?? [])
        {
            Add(held.Entity, (held.PurgedHlc, held.Reason, held.ActorId, held.Origin, held.Stub, held.Expunge?.Reason));
            if (held.Expunge is { } expunge)
            {
                Add(held.Entity, (expunge.Hlc, PurgeReason.Expunge, expunge.ActorId, held.Origin, held.Stub, expunge.Reason));
            }
        }

        foreach (var record in counted.Where(r => r.Envelope.Operation == OperationKind.Purge))
        {
            var change = record.Envelope;
            var body = record.Body;
            var reason = Enum.Parse<PurgeReason>(Payload.Str(body, "Reason"));
            Add(change.Entity, (change.Hlc, reason, change.ActorId, change.Coordinates, change.PurgedRevision, body["Text"] is { } text ? (string)text! : null));
        }

        return new ValueMap<EntityId, PurgeRecord>(all.Select(entry =>
        {
            var lowest = entry.Value.OrderBy(i => i.Hlc).ThenBy(i => i.Origin).First();
            var expunges = entry.Value.Where(i => i.Reason == PurgeReason.Expunge).OrderBy(i => i.Hlc).ThenBy(i => i.Origin).ToList();
            return KeyValuePair.Create(
                entry.Key.Id,
                new PurgeRecord(
                    entry.Key,
                    lowest.Reason,
                    lowest.Hlc,
                    lowest.Actor,
                    lowest.Origin,
                    entry.Key.Kind.IsRevisionKind ? lowest.Stub : null,
                    expunges.Count != 0 ? new ExpungeDetails(string.IsNullOrWhiteSpace(expunges[0].Text) ? "expunge" : expunges[0].Text!, expunges[0].Actor ?? default, expunges[0].Hlc) : null));
        }));
    }

    /// <summary>
    /// D-1: the entities a change requires that do not exist. D-7 (decision 135): a publication or an embedding set that contradicts itself is judged before its dependencies are
    /// asked for: it waits for none of them, also where a purge of the page its scope leaves out took the source.
    /// </summary>
    public static ValueSet<EntityRef> MissingDependencies(ChangeEnvelope change, HashSet<EntityRef> existing)
    {
        if (PayloadForms.Contradicts(change))
        {
            return ValueSet<EntityRef>.Empty;
        }

        // D-1: a change lists the entities it names and no others; the row an update, a delete or a restore writes is required without being listed.
        var required = change.Dependencies.AsEnumerable();
        if (!CreatesRow(change.Operation) && change.Operation != OperationKind.Purge && s_requiredWhenWritten.Contains(change.EntityType.Name))
        {
            required = required.Append(change.Entity);
        }

        // D-1, D-7 (round seventeen, M33): "A later write to a relation row is such an update": one whose change does not say it created the row requires the row, and at a
        // site that does not hold it waits for it, named as missing.
        if (change.Operation == OperationKind.SetMember && !SaysItCreated(change))
        {
            required = required.Append(change.Entity);
        }

        return new(required.Where(d => !existing.Contains(d)).Distinct());
    }

    private static bool SaysItCreated(ChangeEnvelope change) =>
        change.Payload is not { } text || JsonNode.Parse(text) is not JsonObject body || !Payload.Has(body, "Created") || Payload.Flag(body, "Created");

    // D-1, round fourteen (F-93): every entity type with an operation that is not a creation, the three rows keyed by what they belong to or by their name included: a
    // global setting, a project's model policy and a profile's access row. Until then an update of one of those three applied at a site that did not hold the row.
    private static readonly HashSet<string> s_requiredWhenWritten =
    [
        "Project", "Page", "Document", "PageRevision", "DocumentVersion", "Attachment", "Label", "Principal", "Conversation", "Message",
        "AuditEvent", "ModelProfile", "ChunkingConfiguration", "EmbeddingSpace", "LocalCredential", "Site", "Setting", "ProjectModelPolicy", "ModelProfileAccess",
    ];

    /// <summary>What a change brings into existence: the row a creation, a revision or a relation write names.</summary>
    public static IEnumerable<EntityRef> Creates(ChangeEnvelope change) => CreatesRow(change.Operation) ? [change.Entity] : [];

    /// <summary>Whether an operation brings its row into existence (a creation, a revision, a relation write).</summary>
    public static bool CreatesRow(OperationKind operation) =>
        operation == OperationKind.Create || operation == OperationKind.AddRevision || operation == OperationKind.SetMember
        || operation == OperationKind.PublishGeneration || operation == OperationKind.PublishEmbeddings;

    public static HashSet<EntityRef> ExistingInRows(RegisterState? rows)
    {
        var existing = new HashSet<EntityRef>();
        if (rows is null)
        {
            return existing;
        }

        existing.UnionWith(rows.Projects.Values.Select(v => v.Project));
        existing.UnionWith(rows.Pages.Values.Select(v => v.Page));
        existing.UnionWith(rows.Documents.Values.Select(v => v.Document));
        existing.UnionWith(rows.Revisions.Values.Select(v => v.Revision));
        existing.UnionWith(rows.Attachments.Values.Select(v => v.Attachment));
        existing.UnionWith(rows.Labels.Values.Select(v => v.Label));
        existing.UnionWith(rows.Relations.Values.Select(v => v.Row));
        existing.UnionWith(rows.Principals.Values.Select(v => v.Principal));
        existing.UnionWith(rows.Conversations.Values.Select(v => v.Conversation));
        existing.UnionWith(rows.Messages.Values.Select(v => v.Message));
        existing.UnionWith(rows.AuditEvents.Values.Select(v => v.AuditEvent));
        existing.UnionWith(rows.ModelProfiles.Values.Select(v => v.Profile));
        existing.UnionWith(rows.ChunkingConfigurations.Values.Select(v => v.Configuration));
        existing.UnionWith(rows.EmbeddingSpaces.Values.Select(v => v.Space));
        existing.UnionWith(rows.Credentials.Keys.Select(k => new EntityRef(EntityKind.LocalCredential, k)));
        existing.UnionWith(rows.SiteRows.Keys.Select(k => new EntityRef(EntityKind.Site, new EntityId(k.Value))));
        existing.UnionWith(rows.Settings.Keys.Select(k => new EntityRef(EntityKind.Setting, RowIds.Derived("Setting", k))));
        existing.UnionWith(rows.ProjectModelPolicies.Keys.Select(k => new EntityRef(EntityKind.ProjectModelPolicy, k)));
        existing.UnionWith(rows.ModelProfileAccess.Keys.Select(k => new EntityRef(EntityKind.ModelProfileAccess, k)));
        return existing;
    }

    // ---- The registers (R-1 to R-8) -------------------------------------------------------------

    private static Dictionary<EntityId, T> Copy<T>(ValueMap<EntityId, T>? map) => map is null ? [] : new Dictionary<EntityId, T>(map);

    /// <summary>R-1: a register holds the value with the highest HLC, whatever the order of arrival.</summary>
    private static Register<T> Put<T>(Register<T> current, T value, Hlc hlc) => hlc > current.Hlc ? new Register<T>(value, hlc) : current;

    /// <summary>The hash of the file a version or an attachment holds; a page revision has none (decision 115).</summary>
    private static ContentHash? BlobHashOf(JsonObject body) => Payload.StrOrNull(body, "BlobHash") is { } hash ? ContentHash.Parse(hash) : null;

    /// <summary>R-1: a restore register keeps its maximum.</summary>
    private static Hlc? Latest(Hlc? current, Hlc hlc) => current is { } c && c >= hlc ? c : hlc;

    /// <summary>
    /// N-2, N-3: of two creations of one row, the coordinates of the one from the lowest site id are kept, and of two from one site (two incarnations) those of the one with
    /// the lowest HLC. <paramref name="creations"/> gives the HLC of every creation joined, and of the one each loaded row records (<see cref="HiddenRows.Creations"/>): a row
    /// that a seed delivered, or that stayed when its change was pruned, contests as any other does.
    /// </summary>
    private static Coordinates Contest(Dictionary<Coordinates, Hlc> creations, Coordinates held, Coordinates incoming)
    {
        var bySite = IdentifierOrder.Sites.Compare(held.Origin, incoming.Origin);
        return (bySite != 0 ? bySite < 0 : creations[held] <= creations[incoming]) ? held : incoming;
    }

    /// <summary>N-2: whether a change creates a row whose identifier two sites, or two incarnations of one, can each derive, and which shows its origin coordinates.</summary>
    private static bool CreatesDerivedRow(ChangeEnvelope change) =>
        CreatesRow(change.Operation) && (change.Operation != OperationKind.SetMember || SaysItCreated(change))
        && change.EntityType.Name is "Label" or "Principal" or "ChunkingConfiguration" or "EmbeddingSpace" or "ProjectModelPolicy" or "DerivationGeneration"
            or "ProjectMembership" or "LocalGroupMembership" or "LabelAssignment" or "RoleAssignment" or "ProjectModelPolicyEntry" or "ModelProfileAccessEntry";

    /// <summary>N-3: the HLC of the creation whose coordinates each such row of <paramref name="rows"/> records, which is part of the row as the coordinates are.</summary>
    public static ImmutableDictionary<Coordinates, Hlc> Creations(RegisterState rows, IEnumerable<ChangeRecord> counted, HiddenRows? baseHidden)
    {
        var joined = counted.Where(r => CreatesDerivedRow(r.Envelope)).ToDictionary(r => r.Envelope.Coordinates, r => r.Envelope.Hlc);
        return rows.Labels.Values.Select(r => r.Origin)
            .Concat(rows.Relations.Values.Select(r => r.Origin))
            .Concat(rows.Principals.Values.Select(r => r.Origin))
            .Concat(rows.ChunkingConfigurations.Values.Select(r => r.Origin))
            .Concat(rows.EmbeddingSpaces.Values.Select(r => r.Origin))
            .Concat(rows.ProjectModelPolicies.Values.Select(r => r.Origin))
            .Concat(rows.Generations.Values.Select(r => r.Origin))
            .ToImmutableDictionary(o => o, o => joined.TryGetValue(o, out var hlc) ? hlc : baseHidden!.Creations[o]);
    }

    /// <summary>
    /// The rows: the seed's rows with every counted change joined to them. Changes are joined in the
    /// order of their HLCs, which only makes the result easy to read: each register is the maximum
    /// over all of them, each set a union, and each creation contest the lowest site id.
    /// </summary>
    public static RegisterState Registers(
        IReadOnlyList<ChangeRecord> counted, RegisterState? baseRows, HiddenRows? baseHidden, List<RowRemoval>? removals = null, List<RemovedRow>? gone = null)
    {
        var projects = Copy<ProjectView>(baseRows?.Projects);
        var pages = Copy<PageView>(baseRows?.Pages);
        var documents = Copy<DocumentView>(baseRows?.Documents);
        var revisions = Copy<RevisionView>(baseRows?.Revisions);
        var attachments = Copy<AttachmentView>(baseRows?.Attachments);
        var labels = Copy<LabelView>(baseRows?.Labels);
        var relations = Copy<RelationView>(baseRows?.Relations);
        var principals = Copy<PrincipalView>(baseRows?.Principals);
        var credentials = Copy<CredentialView>(baseRows?.Credentials);
        var conversations = Copy<ConversationView>(baseRows?.Conversations);
        var messages = Copy<MessageView>(baseRows?.Messages);
        var auditEvents = Copy<AuditEventView>(baseRows?.AuditEvents);
        var sites = new SiteRows(baseRows);
        var creations = new Dictionary<Coordinates, Hlc>((baseHidden ?? HiddenRows.Empty).Creations); // N-3: the HLC of each creation a row may record.
        var provisional = new HashSet<EntityRef>(); // N-3: relation and policy rows a later write placed before any creation of them was joined (JoinRelation, M60).
        var earlyPrincipals = new Dictionary<EntityId, (Register<string> DisplayName, Register<bool> IsDisabled)>(); // the same for a directory principal (M63).
        var settings = baseRows is null ? [] : new Dictionary<string, Register<string>>(baseRows.Settings);
        var configurations = Copy<ChunkingConfigurationView>(baseRows?.ChunkingConfigurations);
        var spaces = Copy<EmbeddingSpaceView>(baseRows?.EmbeddingSpaces);
        var profiles = Copy<ModelProfileView>(baseRows?.ModelProfiles);
        var policies = Copy<ProjectModelPolicyView>(baseRows?.ProjectModelPolicies);
        var access = Copy<ModelProfileAccessView>(baseRows?.ModelProfileAccess);
        var publications = new List<ChangeRecord>();

        foreach (var record in counted.OrderBy(r => r.Envelope.Hlc).ThenBy(r => r.Envelope.Coordinates))
        {
            var change = record.Envelope;
            var body = record.Body;
            var hlc = change.Hlc;
            var id = change.EntityId;
            if (CreatesDerivedRow(change))
            {
                creations[change.Coordinates] = hlc;
            }

            switch (change.EntityType.Name, change.Operation.Name)
            {
                case ("Project", "Create"):
                    projects[id] = projects.TryGetValue(id, out var oldProject)
                        ? oldProject
                        : new ProjectView(
                            change.Entity,
                            change.Coordinates,
                            new(Payload.Str(body, "Key"), hlc),
                            new(Payload.Str(body, "Name"), hlc),
                            new(Enum.Parse<ProjectVisibility>(Payload.Str(body, "Visibility")), hlc),
                            ValueSet<ProjectDeleteRecord>.Empty,
                            null);
                    break;
                case ("Project", "Update"):
                    var project = projects[id];
                    projects[id] = project with
                    {
                        RequestedKey = Payload.Has(body, "Key") ? Put(project.RequestedKey, Payload.Str(body, "Key"), hlc) : project.RequestedKey,
                        Name = Payload.Has(body, "Name") ? Put(project.Name, Payload.Str(body, "Name"), hlc) : project.Name,
                        Visibility = Payload.Has(body, "Visibility")
                            ? Put(project.Visibility, Enum.Parse<ProjectVisibility>(Payload.Str(body, "Visibility")), hlc)
                            : project.Visibility,
                    };
                    break;
                case ("Project", "Delete"):
                    projects[id] = projects[id] with
                    {
                        Deletes = projects[id].Deletes.Add(new ProjectDeleteRecord(
                            hlc,
                            new ValueMap<OriginStream, Sequence>(Payload.ReadMap(body["Observed"] as JsonObject)),
                            new ValueSet<Coordinates>(ReadCoordinates(body["Above"] as JsonArray)),
                            change.Coordinates,
                            change.CreatedAt)),
                    };
                    break;
                case ("Project", "Restore"):
                    projects[id] = projects[id] with { RestoreHlc = Latest(projects[id].RestoreHlc, hlc) };
                    break;
                case ("Page", "Create"):
                    pages[id] = pages.TryGetValue(id, out var oldPage)
                        ? oldPage
                        : new PageView(
                            change.Entity,
                            change.Coordinates,
                            new(Payload.Reference(body, "ProjectId"), hlc),
                            change.Coordinates,
                            new(Payload.ReferenceOrNull(body, "RequestedParent"), hlc),
                            new(Payload.Str(body, "Title"), hlc),
                            new(Payload.Str(body, "Position"), hlc),
                            ValueSet<ContentDeleteRecord>.Empty,
                            null);
                    break;
                case ("Page", "Update"):
                case ("Page", "Move"):
                    var page = pages[id];
                    if (Payload.Has(body, "ProjectId") && hlc > page.ProjectId.Hlc)
                    {
                        page = page with { ProjectId = new(Payload.Reference(body, "ProjectId"), hlc), ProjectIdOrigin = change.Coordinates };
                    }

                    pages[id] = page with
                    {
                        RequestedParent = Payload.Has(body, "RequestedParent")
                            ? Put(page.RequestedParent, Payload.ReferenceOrNull(body, "RequestedParent"), hlc)
                            : page.RequestedParent,
                        Title = Payload.Has(body, "Title") ? Put(page.Title, Payload.Str(body, "Title"), hlc) : page.Title,
                        Position = Payload.Has(body, "Position") ? Put(page.Position, Payload.Str(body, "Position"), hlc) : page.Position,
                    };
                    break;
                case ("Page", "Delete"):
                    pages[id] = pages[id] with { Deletes = pages[id].Deletes.Add(ContentDelete(change, body)) };
                    break;
                case ("Page", "Restore"):
                    pages[id] = pages[id] with { RestoreHlc = Latest(pages[id].RestoreHlc, hlc) };
                    break;
                case ("Document", "Create"):
                    documents[id] = documents.TryGetValue(id, out var oldDocument)
                        ? oldDocument
                        : new DocumentView(
                            change.Entity,
                            change.Coordinates,
                            new(Payload.Reference(body, "ProjectId"), hlc),
                            change.Coordinates,
                            new(Payload.Str(body, "Title"), hlc),
                            new(Payload.Str(body, "FolderPath"), hlc),
                            ValueSet<ContentDeleteRecord>.Empty,
                            null);
                    break;
                case ("Document", "Update"):
                case ("Document", "Move"):
                    var document = documents[id];
                    if (Payload.Has(body, "ProjectId") && hlc > document.ProjectId.Hlc)
                    {
                        document = document with { ProjectId = new(Payload.Reference(body, "ProjectId"), hlc), ProjectIdOrigin = change.Coordinates };
                    }

                    documents[id] = document with
                    {
                        Title = Payload.Has(body, "Title") ? Put(document.Title, Payload.Str(body, "Title"), hlc) : document.Title,
                        FolderPath = Payload.Has(body, "FolderPath") ? Put(document.FolderPath, Payload.Str(body, "FolderPath"), hlc) : document.FolderPath,
                    };
                    break;
                case ("Document", "Delete"):
                    documents[id] = documents[id] with { Deletes = documents[id].Deletes.Add(ContentDelete(change, body)) };
                    break;
                case ("Document", "Restore"):
                    documents[id] = documents[id] with { RestoreHlc = Latest(documents[id].RestoreHlc, hlc) };
                    break;
                case ("PageRevision", "AddRevision"):
                case ("DocumentVersion", "AddRevision"):
                    // R-5: history is immutable; a second creation of a revision changes nothing.
                    if (!revisions.ContainsKey(id))
                    {
                        var graph = change.RevisionGraph!;
                        revisions[id] = new RevisionView(change.Entity, graph.Owner, graph.Parent, graph.MergedFrom, hlc, change.Coordinates, false)
                        {
                            Content = change.EntityType == EntityKind.DocumentVersion ? null : Payload.Str(body, "Content"), // phase 0: the bytes of a version belong to the blob store.
                            Author = change.ActorId is { } actor ? new EntityRef(EntityKind.Principal, actor) : null,
                            FileName = Payload.StrOrNull(body, "FileName"),
                            Summary = Payload.StrOrNull(body, "Summary"),
                            Comment = Payload.StrOrNull(body, "Comment"),
                            BlobHash = BlobHashOf(body),
                            SizeBytes = (long?)body["SizeBytes"],
                            MediaType = Payload.StrOrNull(body, "MediaType"),
                        };
                    }

                    break;
                case ("Attachment", "Create"):
                    attachments[id] = attachments.TryGetValue(id, out var oldAttachment)
                        ? oldAttachment
                        : new AttachmentView(change.Entity, Payload.Reference(body, "Page"), change.Coordinates, null, null)
                        {
                            FileName = Payload.Str(body, "FileName"),
                            BlobHash = BlobHashOf(body),
                            SizeBytes = (long?)body["SizeBytes"],
                            MediaType = Payload.StrOrNull(body, "MediaType"),
                        };
                    break;
                case ("Attachment", "Delete"):
                    var deleted = attachments[id];
                    attachments[id] = deleted.Deleted is { } held && held.DeletedHlc >= hlc
                        ? deleted
                        : deleted with { Deleted = new AttachmentDelete(hlc, change.Coordinates, change.CreatedAt) };
                    break;
                case ("Attachment", "Restore"):
                    attachments[id] = attachments[id] with { RestoreHlc = Latest(attachments[id].RestoreHlc, hlc) };
                    break;
                case ("Label", "Create"):
                    labels[id] = labels.TryGetValue(id, out var oldLabel)
                        ? oldLabel with { Origin = Contest(creations, oldLabel.Origin, change.Coordinates) }
                        : new LabelView(change.Entity, Payload.Str(body, "Name"), change.Coordinates);
                    break;
                case ("ProjectModelPolicyEntry", "SetMember"):
                case ("ModelProfileAccessEntry", "SetMember"):
                case ("ProjectMembership", "SetMember"):
                case ("LocalGroupMembership", "SetMember"):
                case ("LabelAssignment", "SetMember"):
                case ("RoleAssignment", "SetMember"):
                    relations[id] = JoinRelation(relations.GetValueOrDefault(id), change, body, creations, provisional);
                    break;
                case ("Principal", "Create"):
                    // R-2 (decision 130): the creation writes the registers it gives a value for, and the display name is the one it always gives. A register nobody has
                    // written holds its default and has no HLC, so any write to it stands: a creation at the other site does not enable a disabled principal again.
                    var created = new PrincipalView(
                        change.Entity,
                        Enum.Parse<PrincipalKind>(Payload.Str(body, "Kind")),
                        change.Coordinates,
                        new(Payload.Str(body, "DisplayName"), hlc),
                        Payload.Has(body, "IsDisabled") ? new(Payload.Flag(body, "IsDisabled"), hlc) : new(false, default));
                    var hadPrincipal = principals.TryGetValue(id, out var oldPrincipal);
                    if (!hadPrincipal && earlyPrincipals.Remove(id, out var early))
                    {
                        // D-7, N-3 (M63): the registers updates joined before any creation of the row wrote; the creation takes the coordinates whatever its site.
                        principals[id] = created with
                        {
                            DisplayName = Put(early.DisplayName, created.DisplayName.Value, hlc),
                            IsDisabled = Put(early.IsDisabled, created.IsDisabled.Value, created.IsDisabled.Hlc),
                        };
                    }
                    else if (hadPrincipal)
                    {
                        // N-2 (decision 79, M75): of two creations of one directory principal, a field that is a register merges as a register (R-1), and every other
                        // field, its kind, follows the creation from the lowest site id, whose coordinates the row keeps (N-3), whatever order the creations join in.
                        var origin = Contest(creations, oldPrincipal!.Origin, change.Coordinates);
                        principals[id] = oldPrincipal with
                        {
                            Origin = origin,
                            Kind = origin == change.Coordinates ? created.Kind : oldPrincipal.Kind,
                            DisplayName = Put(oldPrincipal.DisplayName, created.DisplayName.Value, hlc),
                            IsDisabled = Put(oldPrincipal.IsDisabled, created.IsDisabled.Value, created.IsDisabled.Hlc),
                        };
                    }
                    else
                    {
                        principals[id] = created;
                    }

                    break;
                case ("Principal", "Update"):
                    {
                        // D-7, N-3 (decision 75, M63): changes are joined in HLC order, so an update can be joined before the creation it follows where that creation
                        // has the higher HLC: the site's own creation of a directory principal (a derived identifier, N-2) that a received update waited for. Its
                        // registers are held aside until a creation of the row is joined, which writes its own at its HLC (R-1); no row shows without a creation.
                        var hasRow = principals.TryGetValue(id, out var principal);
                        Register<string> displayName;
                        Register<bool> isDisabled;
                        if (hasRow)
                        {
                            (displayName, isDisabled) = (principal!.DisplayName, principal.IsDisabled);
                        }
                        else if (!earlyPrincipals.TryGetValue(id, out var waitingRegisters))
                        {
                            (displayName, isDisabled) = (new Register<string>(string.Empty, default), new Register<bool>(false, default));
                        }
                        else
                        {
                            (displayName, isDisabled) = waitingRegisters;
                        }

                        displayName = Payload.Has(body, "DisplayName") ? Put(displayName, Payload.Str(body, "DisplayName"), hlc) : displayName;
                        isDisabled = Payload.Has(body, "IsDisabled") ? Put(isDisabled, Payload.Flag(body, "IsDisabled"), hlc) : isDisabled;
                        if (hasRow)
                        {
                            principals[id] = principal! with { DisplayName = displayName, IsDisabled = isDisabled };
                        }
                        else
                        {
                            earlyPrincipals[id] = (displayName, isDisabled);
                        }

                        break;
                    }
                case ("LocalCredential", "Create"):
                case ("LocalCredential", "Update"):
                    // R-2, N-2: one row per principal, however many sites created it; each field its own register. A register nobody has written holds its default and has
                    // no HLC (decision 130): no name, no password, enabled, not a break-glass account and no change of password asked for (the data model).
                    var blank = new CredentialView(Payload.Reference(body, "Principal"), new(string.Empty, default), new(true, default), new(false, default), new(false, default))
                    {
                        SignInName = new(null, default),
                    };
                    var credential = credentials.GetValueOrDefault(id, blank);
                    credentials[id] = credential with
                    {
                        PasswordHash = Payload.Has(body, "PasswordHash") ? Put(credential.PasswordHash, Payload.Str(body, "PasswordHash"), hlc) : credential.PasswordHash,
                        IsEnabled = Payload.Has(body, "IsEnabled") ? Put(credential.IsEnabled, Payload.Flag(body, "IsEnabled"), hlc) : credential.IsEnabled,
                        IsBreakGlass = Payload.Has(body, "IsBreakGlass") ? Put(credential.IsBreakGlass, Payload.Flag(body, "IsBreakGlass"), hlc) : credential.IsBreakGlass,
                        MustChangePassword = Payload.Has(body, "MustChangePassword")
                            ? Put(credential.MustChangePassword, Payload.Flag(body, "MustChangePassword"), hlc)
                            : credential.MustChangePassword,
                        SignInName = Payload.Has(body, "SignInName") ? Put(credential.SignInName!.Value, Payload.StrOrNull(body, "SignInName"), hlc) : credential.SignInName,
                    };
                    break;
                case ("AuditEvent", "Create"):
                    // R-5: audit events are immutable.
                    auditEvents.TryAdd(id, new AuditEventView(
                        change.Entity,
                        Enum.Parse<AuditClass>(Payload.Str(body, "Class")),
                        Payload.Str(body, "Action"),
                        new SiteId(Guid.Parse(Payload.Str(body, "Site"))),
                        hlc,
                        change.Coordinates)
                    {
                        Target = Payload.ReferenceOrNull(body, "Target"),
                    });
                    break;
                case ("Conversation", "Create"):
                    conversations.TryAdd(id, new ConversationView(
                        change.Entity,
                        Payload.Reference(body, "Owner"),
                        Enum.Parse<ConversationKind>(Payload.Str(body, "Kind")),
                        hlc,
                        change.Coordinates,
                        new(Payload.Str(body, "Title"), hlc)));
                    break;
                case ("Message", "Create"):
                    if (messages.TryGetValue(id, out var heldMessage))
                    {
                        // D-7, X-7: the creation received in its redacted form, onto a row held whole, redacts the row; a redaction is taken and never undone.
                        if (body["Redacted"] is { } already && (bool)already && !heldMessage.IsRedacted)
                        {
                            messages[id] = heldMessage with
                            {
                                IsRedacted = true,
                                Content = null,
                                Citations = new ValueList<CitationView>(heldMessage.Citations.Select(c => c with { QuotedText = string.Empty })),
                            };
                        }

                        break;
                    }

                    messages.TryAdd(id, new MessageView(
                        change.Entity,
                        Payload.Reference(body, "Conversation"),
                        Enum.Parse<MessageRole>(Payload.Str(body, "Role")),
                        hlc,
                        change.Coordinates,
                        body["Redacted"] is { } redacted && (bool)redacted, // X-7: a message stored in its redacted form is redacted.
                        new ValueList<PromptSource>(Payload.References(body, "PromptSources").Zip(Payload.References(body, "PromptRoots"), (s, r) => new PromptSource(s, r))),
                        new ValueList<CitationView>(ReadCitations(body)))
                    {
                        Content = body["Content"] is { } text ? (string)text! : null,
                        InReplyTo = Payload.ReferenceOrNull(body, "InReplyTo"),
                    });
                    break;
                case ("Site", "Create"):
                case ("Site", "Update"):
                    sites.Join(new SiteId(id.Value), change, body);
                    break;
                case ("Setting", "Create"):
                case ("Setting", "Update"):
                    {
                        var key = Payload.Str(body, "Key");
                        settings[key] = Put(settings.TryGetValue(key, out var heldSetting) ? heldSetting : default, Payload.Str(body, "Value"), hlc);
                        break;
                    }

                case ("ChunkingConfiguration", "Create"):
                    if (configurations.TryGetValue(id, out var heldConfiguration))
                    {
                        configurations[id] = heldConfiguration with { Origin = Contest(creations, heldConfiguration.Origin, change.Coordinates) };
                    }
                    else
                    {
                        configurations[id] = new ChunkingConfigurationView(
                            change.Entity,
                            new ChunkingSettings(Payload.Str(body, "Tokenizer"), (int)(long)body["TargetTokens"]!, (int)(long)body["TokenCap"]!, (int)(long)body["Overlap"]!),
                            change.Coordinates);
                    }

                    break;
                case ("EmbeddingSpace", "Create"):
                    {
                        // N-2: one row; the fields of the creation that wins, the lowest site id (then the lowest HLC), including the probe vectors.
                        var createdSpace = new EmbeddingSpaceView(
                            change.Entity,
                            new EmbeddingSpaceSpec(Enum.Parse<ModelBackend>(Payload.Str(body, "Backend")), Payload.Str(body, "ModelIdentity"), Payload.Str(body, "Settings"), (int)(long)body["Dimensions"]!),
                            change.Coordinates,
                            change.Coordinates.Origin,
                            ContentHash.Parse(Payload.Str(body, "Probe")));
                        if (spaces.TryGetValue(id, out var heldSpace))
                        {
                            spaces[id] = Contest(creations, heldSpace.Origin, change.Coordinates) == change.Coordinates ? createdSpace : heldSpace;
                        }
                        else
                        {
                            spaces[id] = createdSpace;
                        }

                        break;
                    }

                case ("ModelProfile", "Create"):
                    profiles[id] = profiles.TryGetValue(id, out var heldProfile)
                        ? heldProfile
                        : new ModelProfileView(
                            change.Entity,
                            Payload.Str(body, "Name"),
                            Enum.Parse<ModelRole>(Payload.Str(body, "Role")),
                            Enum.Parse<ModelBackend>(Payload.Str(body, "Backend")),
                            Payload.ReferenceOrNull(body, "EmbeddingSpace"),
                            new(false, hlc),
                            new(Payload.Flag(body, "IdentityVerified"), hlc));
                    break;
                case ("ModelProfile", "Update"):
                    {
                        var profile = profiles[id];
                        profiles[id] = profile with
                        {
                            IsRetired = Payload.Has(body, "IsRetired") ? Put(profile.IsRetired, Payload.Flag(body, "IsRetired"), hlc) : profile.IsRetired,
                            IdentityVerified = Payload.Has(body, "IdentityVerified") ? Put(profile.IdentityVerified, Payload.Flag(body, "IdentityVerified"), hlc) : profile.IdentityVerified,
                        };
                        break;
                    }

                case ("ProjectModelPolicy", "Create"):
                case ("ProjectModelPolicy", "Update"):
                    {
                        // R-2, N-2 (decision 130): the creation writes the registers it gives a value for, and no other. One that says nothing of the restriction does not lift
                        // the one set at the other site; a register nobody has written holds its default and has no HLC.
                        var isNew = !policies.TryGetValue(id, out var heldPolicy);
                        var policy = isNew ? new ProjectModelPolicyView(Payload.Reference(body, "Project"), new(false, default), new(null, default)) { Origin = change.Coordinates } : heldPolicy!;
                        if (isNew && change.Operation != OperationKind.Create)
                        {
                            // D-7, N-3 (M60): an update joined before the creation it follows (HLC order: the site's own creation of a row a received update
                            // waited for) holds the row's place until a creation is joined, which takes the coordinates whatever its site, as for a relation row.
                            provisional.Add(change.Entity);
                        }
                        else if (!isNew && change.Operation == OperationKind.Create)
                        {
                            policy = policy with { Origin = provisional.Remove(change.Entity) ? change.Coordinates : Contest(creations, policy.Origin, change.Coordinates) };
                        }

                        policies[id] = policy with
                        {
                            IsRestricted = Payload.Has(body, "IsRestricted") ? Put(policy.IsRestricted, Payload.Flag(body, "IsRestricted"), hlc) : policy.IsRestricted,
                            DefaultProfile = Payload.Has(body, "DefaultProfile") ? Put(policy.DefaultProfile, Payload.ReferenceOrNull(body, "DefaultProfile"), hlc) : policy.DefaultProfile,
                        };
                        break;
                    }

                case ("ModelProfileAccess", "Create"):
                case ("ModelProfileAccess", "Update"):
                    {
                        var blankAccess = new ModelProfileAccessView(Payload.Reference(body, "Profile"), new(false, default));
                        var heldRow = access.TryGetValue(id, out var heldAccess) ? heldAccess : blankAccess;
                        access[id] = heldRow with { IsRestricted = Payload.Has(body, "IsRestricted") ? Put(heldRow.IsRestricted, Payload.Flag(body, "IsRestricted"), hlc) : heldRow.IsRestricted };
                        break;
                    }

                case ("DerivationGeneration", "PublishGeneration"):
                    publications.Add(record);
                    break;
                case ("EmbeddingSet", "PublishEmbeddings"):
                    break; // D-4: a set changes no register; it is judged against rows, and what it stores is site-local.
                case (_, "Purge"):
                    break; // X-1: a purge adds to the purge set, built below; what it removes is RemovePurged.
                default:
                    throw new SiteHostNotImplementedException($"the change {change.Type}", "stage 5 of P0-7 (derived data)");
            }
        }

        var state = new RegisterState
        {
            PurgeSet = PurgeSet(counted, baseRows),
            Projects = new(projects),
            Pages = new(pages),
            Documents = new(documents),
            Revisions = new(revisions),
            Attachments = new(attachments),
            Labels = new(labels),
            Relations = new(relations),
            Principals = new(principals.Select(p => KeyValuePair.Create(p.Key, p.Value with { Unwritten = Unwritten((UnwrittenRegisters.IsDisabled, p.Value.IsDisabled.Hlc)) }))),
            Credentials = new(credentials.Select(c => KeyValuePair.Create(c.Key, c.Value with
            {
                Unwritten = Unwritten(
                    (UnwrittenRegisters.SignInName, c.Value.SignInName!.Value.Hlc),
                    (UnwrittenRegisters.PasswordHash, c.Value.PasswordHash.Hlc),
                    (UnwrittenRegisters.IsEnabled, c.Value.IsEnabled.Hlc),
                    (UnwrittenRegisters.IsBreakGlass, c.Value.IsBreakGlass.Hlc),
                    (UnwrittenRegisters.MustChangePassword, c.Value.MustChangePassword.Hlc)),
            }))),
            Conversations = new(conversations),
            Messages = new(messages),
            AuditEvents = new(auditEvents),
            SiteRows = sites.Rows(),
            Settings = new(settings),
            ChunkingConfigurations = new(configurations),
            EmbeddingSpaces = new(spaces),
            ModelProfiles = new(profiles),
            ProjectModelPolicies = new(policies.Select(p => KeyValuePair.Create(p.Key, p.Value with
            {
                Unwritten = Unwritten((UnwrittenRegisters.IsRestricted, p.Value.IsRestricted.Hlc), (UnwrittenRegisters.DefaultProfileId, p.Value.DefaultProfile.Hlc)),
            }))),
            ModelProfileAccess = new(access),
            Generations = ResolveGenerations(baseRows?.Generations, publications, creations, revisions, attachments),
        };
        return RemovePurged(state, removals, gone);
    }

    /// <summary>R-2 (decision 130): the registers of a row that nobody has written, which have no HLC. No write has the HLC that stands for none.</summary>
    private static ValueSet<string> Unwritten(params (string Register, Hlc Hlc)[] registers) => new(registers.Where(r => r.Hlc == default).Select(r => r.Register));

    /// <summary>
    /// G-1, G-3: the generation rows. A generation's identity holds everything that determines its output, so
    /// publications of one row differ only by output; the publication of the origin site of the source wins, then
    /// the lowest site id, and of two from one site (two incarnations) the lowest HLC. The row records the
    /// winner's output, publisher and coordinates.
    /// </summary>
    private static ValueMap<EntityId, GenerationView> ResolveGenerations(
        ValueMap<EntityId, GenerationView>? held,
        List<ChangeRecord> publications,
        Dictionary<Coordinates, Hlc> creations,
        Dictionary<EntityId, RevisionView> revisions,
        Dictionary<EntityId, AttachmentView> attachments)
    {
        var candidates = new Dictionary<EntityId, List<GenerationView>>();
        foreach (var row in held?.Values ?? [])
        {
            candidates[row.Generation.Id] = [row];
        }

        foreach (var record in publications)
        {
            var change = record.Envelope;
            var body = record.Body;
            var view = new GenerationView(
                change.Entity,
                Payload.Reference(body, "Source"),
                (int)(long)body["Extractor"]!,
                (int)(long)body["Chunker"]!,
                Payload.Reference(body, "Configuration"),
                ContentHash.Parse(Payload.Str(body, "OutputHash")),
                change.Coordinates.Origin,
                change.Coordinates);
            if (!candidates.TryGetValue(change.EntityId, out var list))
            {
                candidates[change.EntityId] = list = [];
            }

            list.Add(view);
        }

        SiteId? OriginOf(EntityRef source) =>
            revisions.TryGetValue(source.Id, out var revision) ? revision.Origin.Origin
            : attachments.TryGetValue(source.Id, out var attachment) ? attachment.Origin.Origin
            : null;

        return new ValueMap<EntityId, GenerationView>(candidates.Select(entry =>
        {
            var origin = OriginOf(entry.Value[0].Source);
            var winner = entry.Value
                .OrderBy(c => c.PublishedBySiteId == origin ? 0 : 1)
                .ThenBy(c => c.PublishedBySiteId, IdentifierOrder.Sites)
                .ThenBy(c => creations[c.Origin])
                .First();
            return KeyValuePair.Create(entry.Key, winner);
        }));
    }

    /// <summary>
    /// X-5, X-6, X-7: what the purge set removes from rows. The entity's rows, its revisions with their stubs,
    /// attachments and label assignments, a project's memberships, a conversation's messages; a purged revision
    /// is reduced to its stub while its owner is not purged; a citation keeps its row and loses its quoted text
    /// when its source or root is purged; a message that drew on an expunged entity is redacted. Content whose
    /// project is purged is not removed: it is orphaned.
    /// </summary>
    public static RegisterState RemovePurged(RegisterState rows, List<RowRemoval>? removals = null, List<RemovedRow>? removed = null)
    {
        if (rows.PurgeSet.Count == 0)
        {
            return rows;
        }

        var purged = rows.PurgeSet.Values.ToDictionary(p => p.Entity);
        bool Gone(EntityRef entity) => purged.ContainsKey(entity);
        var expunged = purged.Values.Where(p => p.Expunged).Select(p => p.Entity).ToHashSet();

        ValueMap<EntityId, T> Filter<T>(ValueMap<EntityId, T> map, string table, Func<T, EntityRef> row, Func<T, EntityRef?> cause)
        {
            var kept = new List<KeyValuePair<EntityId, T>>();
            foreach (var entry in map)
            {
                if (cause(entry.Value) is { } by)
                {
                    removals?.Add(new RowRemoval(table, RemovalKind.Purge) { Row = row(entry.Value), PurgedEntity = by });
                }
                else
                {
                    kept.Add(entry);
                }
            }

            return new ValueMap<EntityId, T>(kept);
        }

        EntityRef? If(bool gone, EntityRef entity) => gone ? entity : null;
        bool SourceRowRemains(EntityRef source) =>
            rows.Revisions.TryGetValue(source.Id, out var revision)
                ? !Gone(revision.Owner)
                : rows.Attachments.TryGetValue(source.Id, out var attachment) && !Gone(attachment.Attachment) && !Gone(attachment.Page);
        if (removed is not null)
        {
            // X-6: what an expunge of a row removed with its page or document will still need: the entity it belonged to and a revision's stub fields.
            removed.AddRange(rows.Revisions.Values.Where(r => Gone(r.Owner))
                .Select(r => new RemovedRow(r.Revision.Id, r.Owner, new RevisionStub(r.Revision, new RevisionGraphFields(r.Owner, r.Parent, r.MergedFrom), r.Hlc, r.Origin))));
            removed.AddRange(rows.Attachments.Values.Where(a => Gone(a.Attachment) || Gone(a.Page)).Select(a => new RemovedRow(a.Attachment.Id, a.Page, null)));
        }

        // X-5, K-3: the entity purged that a source's removal is recorded under: the source, or the page or document it belongs to.
        EntityRef? PurgeOf(EntityRef source) =>
            Gone(source) ? source
            : rows.Revisions.TryGetValue(source.Id, out var revision) ? If(Gone(revision.Owner), revision.Owner)
            : rows.Attachments.TryGetValue(source.Id, out var attachment) ? If(Gone(attachment.Page), attachment.Page)
            : null;
        var revisions = Filter(rows.Revisions, "Revision", r => r.Revision, r => If(Gone(r.Owner), r.Owner));
        var revisionList = revisions.ToDictionary(e => e.Key, e => e.Value);
        foreach (var record in purged.Values.Where(p => p.Entity.Kind.IsRevisionKind && p.Stub is not null))
        {
            var stub = record.Stub!;
            if (!Gone(stub.Graph.Owner))
            {
                revisionList[record.Entity.Id] = new RevisionView(record.Entity, stub.Graph.Owner, stub.Graph.Parent, stub.Graph.MergedFrom, stub.Hlc, stub.Origin, true);
            }

        }

        var messages = Filter(rows.Messages, "Message", m => m.Message, m => If(Gone(m.Conversation), m.Conversation))
            .Select(e => KeyValuePair.Create(e.Key, Redact(e.Value, expunged, Gone)));
        return rows with
        {
            Projects = Filter(rows.Projects, "Project", p => p.Project, p => If(Gone(p.Project), p.Project)),
            Pages = Filter(rows.Pages, "Page", p => p.Page, p => If(Gone(p.Page), p.Page)),
            Documents = Filter(rows.Documents, "Document", d => d.Document, d => If(Gone(d.Document), d.Document)),
            Revisions = new ValueMap<EntityId, RevisionView>(revisionList),
            Attachments = Filter(rows.Attachments, "Attachment", a => a.Attachment, a => If(Gone(a.Attachment), a.Attachment) ?? If(Gone(a.Page), a.Page)),
            Relations = Filter(
                rows.Relations,
                "Relation",
                r => r.Row,
                r => r.Row.Kind == EntityKind.ProjectMembership || r.Row.Kind == EntityKind.ProjectModelPolicyEntry ? If(Gone(r.Subject), r.Subject)
                    : r.Row.Kind == EntityKind.LabelAssignment && r.Object is { } target ? If(Gone(target), target) : null),
            ProjectModelPolicies = Filter(rows.ProjectModelPolicies, "ProjectModelPolicy", p => new EntityRef(EntityKind.ProjectModelPolicy, p.Project.Id), p => If(Gone(p.Project), p.Project)),
            Generations = Filter(rows.Generations, "DerivationGeneration", g => g.Generation, g => PurgeOf(g.Source) ?? If(!SourceRowRemains(g.Source), g.Source)),
            Conversations = Filter(rows.Conversations, "Conversation", c => c.Conversation, c => If(Gone(c.Conversation), c.Conversation)),
            Messages = new ValueMap<EntityId, MessageView>(messages),
        };
    }

    /// <summary>X-5, X-7: a message stored after, or before, the purge of what it cites: quoted text blank; redacted after an expunge of a source it drew on.</summary>
    private static MessageView Redact(MessageView message, HashSet<EntityRef> expunged, Func<EntityRef, bool> gone)
    {
        var redacted = message.PromptSources.Any(p => expunged.Contains(p.Source) || expunged.Contains(p.Root))
            || message.Citations.Any(c => expunged.Contains(c.Source) || expunged.Contains(c.Root));
        var citations = message.Citations.Select(c => redacted || gone(c.Source) || gone(c.Root) ? c with { QuotedText = string.Empty } : c);
        return message with
        {
            IsRedacted = message.IsRedacted || redacted,
            Content = redacted ? null : message.Content,
            Citations = new ValueList<CitationView>(citations),
        };
    }

    private static ContentDeleteRecord ContentDelete(ChangeEnvelope change, JsonObject body) =>
        new(change.Hlc, new ValueSet<EntityId>(Payload.References(body, "Heads").Select(h => h.Id)), change.Coordinates, change.CreatedAt);

    private static IEnumerable<Coordinates> ReadCoordinates(JsonArray? array) =>
        array is null
            ? []
            : array.Select(n =>
            {
                var parts = ((string)n!).Split('#');
                var stream = Payload.ParseStream(parts[0]);
                return new Coordinates(stream.Site, stream.Incarnation, new Sequence(long.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture)));
            });

    private static IEnumerable<CitationView> ReadCitations(JsonObject body) =>
        body["Citations"] is JsonArray array
            ? array.Select((n, i) => new CitationView(
                i,
                Payload.Reference((JsonObject)n!, "Source"),
                Payload.Reference((JsonObject)n!, "Root"),
                Payload.Reference((JsonObject)n!, "Generation"),
                (int)(long)n!["Ordinal"]!,
                Payload.Str((JsonObject)n!, "QuotedText")))
            : [];

    /// <summary>R-3, N-2, R-8: one row per relation; its register holds the value with the highest HLC; its coordinates are the lowest site's creation.</summary>
    private static RelationView JoinRelation(RelationView? held, ChangeEnvelope change, JsonObject body, Dictionary<Coordinates, Hlc> creations, HashSet<EntityRef> provisional)
    {
        var hlc = change.Hlc;
        var creates = Payload.Flag(body, "Created");
        var view = held ?? new RelationView(change.Entity, Payload.Reference(body, "Subject"), change.Coordinates)
        {
            Object = Payload.ReferenceOrNull(body, "Object"),
            SystemRole = body["SystemRole"] is { } role ? Enum.Parse<SystemRole>((string)role!) : null,
            Role = Payload.Has(body, "Role") ? new Register<ProjectRole>(ProjectRole.None, default) : null,
            Flag = Payload.Has(body, "Flag") ? new Register<bool>(false, default) : null,
        };

        // D-7, N-3 (decision 75, found with M58): only a creation sets or contests the row's coordinates. Changes are joined in HLC order, so a later write can be
        // joined before the creation it follows where that creation has the higher HLC (the site's own creation of a row a received update waited for); its
        // coordinates hold the row's place only until a creation is joined, which takes them whatever its site.
        if (held is not null && creates)
        {
            view = view with { Origin = provisional.Remove(change.Entity) ? change.Coordinates : Contest(creations, view.Origin, change.Coordinates) };
        }

        if (held is null && !creates)
        {
            provisional.Add(change.Entity);
        }

        if (Payload.Has(body, "Role"))
        {
            view = view with { Role = Put(view.Role ?? default, Enum.Parse<ProjectRole>(Payload.Str(body, "Role")), hlc) };
        }

        if (Payload.Has(body, "Flag"))
        {
            view = view with { Flag = Put(view.Flag ?? default, Payload.Flag(body, "Flag"), hlc) };
        }

        return view;
    }

    /// <summary>I-3, I-4: the Site rows as the changes that wrote them say: a grow-only retired map, and the highest candidate not retired.</summary>
    private sealed class SiteRows
    {
        private readonly Dictionary<SiteId, List<(IncarnationId Incarnation, Hlc Hlc)>> _candidates = [];
        private readonly Dictionary<SiteId, Dictionary<IncarnationId, Sequence>> _retired = [];
        private readonly Dictionary<SiteId, Register<ValueSet<EntityRef>>> _served = [];

        public SiteRows(RegisterState? baseRows)
        {
            foreach (var row in baseRows?.SiteRows.Values ?? [])
            {
                _candidates[row.Site] = [(row.CurrentIncarnation, row.CurrentIncarnationHlc)];
                _retired[row.Site] = new(row.RetiredIncarnations);
                _served[row.Site] = row.ServedEmbeddingSpaces;
            }
        }

        public void Join(SiteId site, ChangeEnvelope change, JsonObject body)
        {
            if (!_candidates.TryGetValue(site, out var candidates))
            {
                _candidates[site] = candidates = [];
                _retired[site] = [];
                _served[site] = new(ValueSet<EntityRef>.Empty, default);
            }

            var incarnation = new IncarnationId(Guid.Parse(Payload.Str(body, "Incarnation")));
            var known = candidates.FindIndex(c => c.Incarnation == incarnation);
            if (known < 0)
            {
                candidates.Add((incarnation, change.Hlc));
            }
            else if (change.Hlc < candidates[known].Hlc)
            {
                candidates[known] = (incarnation, change.Hlc);
            }
            foreach (var (stream, fence) in Payload.ReadMap(body["Retired"] as JsonObject))
            {
                var map = _retired[site];
                map[stream.Incarnation] = map.TryGetValue(stream.Incarnation, out var held) && held >= fence ? held : fence;
            }

            if (body["Served"] is JsonArray served && change.Hlc > _served[site].Hlc)
            {
                _served[site] = new(new ValueSet<EntityRef>(served.Select(n => Payload.ParseRef((string)n!))), change.Hlc);
            }
        }

        public ValueMap<SiteId, SiteRowView> Rows() => new(_candidates.Select(entry =>
        {
            var retired = _retired[entry.Key];
            var live = entry.Value.Where(c => !retired.ContainsKey(c.Incarnation)).ToList();
            var current = (live.Count != 0 ? live : entry.Value).OrderBy(c => c.Hlc).ThenBy(c => c.Incarnation).Last();
            return KeyValuePair.Create(
                entry.Key,
                new SiteRowView(entry.Key, current.Incarnation, current.Hlc, new ValueMap<IncarnationId, Sequence>(retired), _served[entry.Key]));
        }));
    }
}
