using System.Text.Json.Nodes;
using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Reference;

// The recomputation: the state of a site as a pure function of the set of changes it holds (and,
// for a seeded site, of the rows its seed delivered). Nothing in this file keeps a value between two
// questions. Each function is named after its rule and cites it.

internal static class Recomputation
{
    // ---- Which changes count (D-1, D-2, D-3, D-9) -----------------------------------------------

    /// <summary>D-9: a change of a type this build does not know is not applied; it waits.</summary>
    public static bool IsUnknown(ChangeEnvelope change, SiteBuild build) =>
        !change.EntityType.IsKnown || !change.Operation.IsKnown || build.UnknownChangeTypes.Contains(change.Type)
        || (change.RemovalVersion is { } removal && removal > RemovalVersionOf(build, change.EntityType));

    /// <summary>D-9: the removal version a build implements for an entity type; 1 when the map does not name it.</summary>
    public static RemovalVersion RemovalVersionOf(SiteBuild build, EntityKind kind) =>
        build.RemovalVersions.TryGetValue(kind, out var version) ? version : new RemovalVersion(1);

    /// <summary>
    /// D-9: whether a change is held back as unknown. Judgement happens at arrival and in every exchange,
    /// under the build of that moment (T-4); a change that has joined stays joined when the build changes.
    /// </summary>
    public static bool IsUnknown(ChangeRecord record, SiteBuild current) =>
        !record.Own && record.Disposition is null && IsUnknown(record.Envelope, record.JudgedUnder ?? current);

    /// <summary>
    /// D-1, D-2: the changes that count, in the order they came to count. A change counts once every
    /// entity it depends on exists in the rows of the seed or is created by a change that counts.
    /// The rest wait. The result is the least fixed point, so it does not depend on arrival order.
    /// </summary>
    public static List<ChangeRecord> Counted(IEnumerable<ChangeRecord> records, RegisterState? baseRows, SiteBuild current)
    {
        var existing = ExistingInRows(baseRows);
        var waiting = records.Where(r => !r.Excluded && !r.Deferred && !IsUnknown(r, current)).OrderBy(r => r.Arrival).ToList();

        // X-1, X-2: the purge set is every purge that counts, and the seed's. A change with an entity of its
        // purge scope in it is a no-op and never counts. D-2: a purged entity satisfies a dependency.
        var purged = PurgedEntities(waiting.Where(r => r.Envelope.Operation == OperationKind.Purge), baseRows);
        existing.UnionWith(purged);
        var remaining = waiting.Where(r => r.Envelope.Operation == OperationKind.Purge || !r.Envelope.PurgeScope.Entities.Any(purged.Contains)).ToList();
        var counted = new List<ChangeRecord>();
        bool progress;
        do
        {
            progress = false;
            for (var i = 0; i < remaining.Count; i++)
            {
                var change = remaining[i];
                if (MissingDependencies(change.Envelope, existing).Count == 0)
                {
                    counted.Add(change);
                    existing.UnionWith(Creates(change.Envelope));
                    remaining.RemoveAt(i--);
                    progress = true;
                }
            }
        }
        while (progress);
        return counted;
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

    /// <summary>D-1: the entities a change requires that do not exist.</summary>
    public static ValueSet<EntityRef> MissingDependencies(ChangeEnvelope change, HashSet<EntityRef> existing) =>
        new(change.Dependencies.Where(d => !existing.Contains(d)));

    /// <summary>What a change brings into existence: the row a creation, a revision or a relation write names.</summary>
    public static IEnumerable<EntityRef> Creates(ChangeEnvelope change) => CreatesRow(change.Operation) ? [change.Entity] : [];

    /// <summary>Whether an operation brings its row into existence (a creation, a revision, a relation write).</summary>
    public static bool CreatesRow(OperationKind operation) =>
        operation == OperationKind.Create || operation == OperationKind.AddRevision || operation == OperationKind.SetMember;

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
        existing.UnionWith(rows.Credentials.Keys.Select(k => new EntityRef(EntityKind.LocalCredential, k)));
        existing.UnionWith(rows.SiteRows.Keys.Select(k => new EntityRef(EntityKind.Site, new EntityId(k.Value))));
        return existing;
    }

    // ---- The registers (R-1 to R-8) -------------------------------------------------------------

    private static Dictionary<EntityId, T> Copy<T>(ValueMap<EntityId, T>? map) => map is null ? [] : new Dictionary<EntityId, T>(map);

    /// <summary>R-1: a register holds the value with the highest HLC, whatever the order of arrival.</summary>
    private static Register<T> Put<T>(Register<T> current, T value, Hlc hlc) => hlc > current.Hlc ? new Register<T>(value, hlc) : current;

    private static Coordinates Contest(Dictionary<EntityRef, Hlc> originHlc, EntityRef entity, Coordinates held, Coordinates incoming, Hlc hlc)
    {
        var winner = LowerOrigin(held, originHlc.TryGetValue(entity, out var known) ? known : null, incoming, hlc);
        if (winner == incoming)
        {
            originHlc[entity] = hlc;
        }

        return winner;
    }

    /// <summary>R-1: a restore register keeps its maximum.</summary>
    private static Hlc? Latest(Hlc? current, Hlc hlc) => current is { } c && c >= hlc ? c : hlc;

    /// <summary>N-2, N-3: of two creations of one row, the coordinates of the lowest site id are kept, and of two from one site (two incarnations) the one with the lowest HLC. A row the seed delivered has no known creation HLC and counts as the lowest.</summary>
    private static Coordinates LowerOrigin(Coordinates a, Hlc? ha, Coordinates b, Hlc hb)
    {
        var bySite = a.Origin.CompareTo(b.Origin);
        if (bySite != 0)
        {
            return bySite < 0 ? a : b;
        }

        return ha is { } held && held > hb ? b : a;
    }

    /// <summary>
    /// The rows: the seed's rows with every counted change joined to them. Changes are joined in the
    /// order of their HLCs, which only makes the result easy to read: each register is the maximum
    /// over all of them, each set a union, and each creation contest the lowest site id.
    /// </summary>
    public static RegisterState Registers(IReadOnlyList<ChangeRecord> counted, RegisterState? baseRows, List<RowRemoval>? removals = null)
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
        var originHlc = new Dictionary<EntityRef, Hlc>();

        foreach (var record in counted.OrderBy(r => r.Envelope.Hlc).ThenBy(r => r.Envelope.Coordinates))
        {
            var change = record.Envelope;
            var body = record.Body;
            var hlc = change.Hlc;
            var id = change.EntityId;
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
                            Content = Payload.Str(body, "Content"),
                            Author = change.ActorId is { } actor ? new EntityRef(EntityKind.Principal, actor) : null,
                            FileName = body["FileName"] is { } fileName ? (string)fileName! : null,
                        };
                    }

                    break;
                case ("Attachment", "Create"):
                    attachments[id] = attachments.TryGetValue(id, out var oldAttachment)
                        ? oldAttachment
                        : new AttachmentView(change.Entity, Payload.Reference(body, "Page"), change.Coordinates, null, null)
                        {
                            FileName = Payload.Str(body, "FileName"),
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
                    var label = new LabelView(change.Entity, Payload.Str(body, "Name"), change.Coordinates);
                    if (labels.TryGetValue(id, out var oldLabel))
                    {
                        labels[id] = oldLabel with { Origin = Contest(originHlc, change.Entity, oldLabel.Origin, change.Coordinates, hlc) };
                    }
                    else
                    {
                        labels[id] = label;
                        originHlc[change.Entity] = hlc;
                    }

                    break;
                case ("ProjectMembership", "SetMember"):
                case ("LocalGroupMembership", "SetMember"):
                case ("LabelAssignment", "SetMember"):
                case ("RoleAssignment", "SetMember"):
                    relations[id] = JoinRelation(relations.GetValueOrDefault(id), change, body, originHlc);
                    break;
                case ("Principal", "Create"):
                    var created = new PrincipalView(
                        change.Entity,
                        Enum.Parse<PrincipalKind>(Payload.Str(body, "Kind")),
                        change.Coordinates,
                        new(Payload.Str(body, "DisplayName"), hlc),
                        new(false, hlc));
                    var hadPrincipal = principals.TryGetValue(id, out var oldPrincipal);
                    principals[id] = hadPrincipal
                        ? oldPrincipal! with
                        {
                            Origin = Contest(originHlc, change.Entity, oldPrincipal!.Origin, change.Coordinates, hlc),
                            DisplayName = Put(oldPrincipal!.DisplayName, created.DisplayName.Value, hlc),
                        }
                        : created;
                    if (!hadPrincipal)
                    {
                        originHlc[change.Entity] = hlc;
                    }

                    break;
                case ("Principal", "Update"):
                    var principal = principals[id];
                    principals[id] = principal with
                    {
                        DisplayName = Payload.Has(body, "DisplayName") ? Put(principal.DisplayName, Payload.Str(body, "DisplayName"), hlc) : principal.DisplayName,
                        IsDisabled = Payload.Has(body, "IsDisabled") ? Put(principal.IsDisabled, Payload.Flag(body, "IsDisabled"), hlc) : principal.IsDisabled,
                    };
                    break;
                case ("LocalCredential", "Create"):
                case ("LocalCredential", "Update"):
                    // R-2, N-2: one row per principal, however many sites created it; each field its own register.
                    var blank = new CredentialView(Payload.Reference(body, "Principal"), new(string.Empty, default), new(false, default), new(false, default), new(false, default));
                    var credential = credentials.GetValueOrDefault(id, blank);
                    credentials[id] = credential with
                    {
                        PasswordHash = Payload.Has(body, "PasswordHash") ? Put(credential.PasswordHash, Payload.Str(body, "PasswordHash"), hlc) : credential.PasswordHash,
                        IsEnabled = Payload.Has(body, "IsEnabled") ? Put(credential.IsEnabled, Payload.Flag(body, "IsEnabled"), hlc) : credential.IsEnabled,
                        IsBreakGlass = Payload.Has(body, "IsBreakGlass") ? Put(credential.IsBreakGlass, Payload.Flag(body, "IsBreakGlass"), hlc) : credential.IsBreakGlass,
                        MustChangePassword = Payload.Has(body, "MustChangePassword")
                            ? Put(credential.MustChangePassword, Payload.Flag(body, "MustChangePassword"), hlc)
                            : credential.MustChangePassword,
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
            Principals = new(principals),
            Credentials = new(credentials),
            Conversations = new(conversations),
            Messages = new(messages),
            AuditEvents = new(auditEvents),
            SiteRows = sites.Rows(),
        };
        return RemovePurged(state, removals);
    }

    /// <summary>
    /// X-5, X-6, X-7: what the purge set removes from rows. The entity's rows, its revisions with their stubs,
    /// attachments and label assignments, a project's memberships, a conversation's messages; a purged revision
    /// is reduced to its stub while its owner is not purged; a citation keeps its row and loses its quoted text
    /// when its source or root is purged; a message that drew on an expunged entity is redacted. Content whose
    /// project is purged is not removed: it is orphaned.
    /// </summary>
    public static RegisterState RemovePurged(RegisterState rows, List<RowRemoval>? removals = null)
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
                r => r.Row.Kind == EntityKind.ProjectMembership ? If(Gone(r.Subject), r.Subject)
                    : r.Row.Kind == EntityKind.LabelAssignment && r.Object is { } target ? If(Gone(target), target) : null),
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
    private static RelationView JoinRelation(RelationView? held, ChangeEnvelope change, JsonObject body, Dictionary<EntityRef, Hlc> originHlc)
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
        if (held is not null && creates)
        {
            view = view with { Origin = Contest(originHlc, change.Entity, view.Origin, change.Coordinates, hlc) };
        }

        if (held is null)
        {
            originHlc[change.Entity] = hlc;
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

            candidates.Add((new IncarnationId(Guid.Parse(Payload.Str(body, "Incarnation"))), change.Hlc));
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
