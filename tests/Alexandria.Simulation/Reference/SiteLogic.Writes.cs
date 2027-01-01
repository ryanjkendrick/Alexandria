using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Reference;

// Local writes: validate against the recomputed state, build the changes, append them under one HLC.

internal sealed partial class SiteLogic
{
    private static readonly Regex s_projectKey = new("^[A-Za-z0-9-]+$", RegexOptions.CultureInvariant);

    /// <summary>P-10: 1 to 64 characters of the ASCII letters and digits, the full stop, the hyphen and the low line; \z, since $ also matches before a final line feed.</summary>
    private static readonly Regex s_signInName = new("^[A-Za-z0-9._-]{1,64}\\z", RegexOptions.CultureInvariant);

    /// <summary>P-10: the form of a UUID, with its hyphens or without them, which no name may have.</summary>
    private static readonly Regex s_uuid = new("^([0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}|[0-9A-Fa-f]{32})\\z", RegexOptions.CultureInvariant);

    /// <summary>The state a write validates against: the rows and the projections, recomputed from nothing.</summary>
    private sealed record Seen(RegisterState Rows, ProjectionState Projections);

    private Seen See()
    {
        var rows = Rows();
        return new Seen(rows, Reference.Projections.Of(rows));
    }

    /// <summary>One transaction: one HLC for every change it appends.</summary>
    private sealed class Transaction(SiteLogic logic, Hlc hlc, EntityRef actor)
    {
        private readonly List<ChangeRef> _changes = [];

        public Hlc Hlc { get; } = hlc;

        /// <summary>The changes of the transaction carry no actor (an initialisation).</summary>
        public bool NoActor { get; init; }

        public IReadOnlyList<ChangeRef> Changes => _changes;

        /// <summary>T-5, decisions 65 and 66: a write whose first change settles a time accepted without a peer that is still owed (<see cref="PayAcceptanceOwed"/>).</summary>
        public bool PaysAcceptance { get; init; }

        public ChangeRef Add(
            EntityKind kind,
            EntityId id,
            OperationKind operation,
            JsonObject body,
            IEnumerable<EntityRef>? dependencies = null,
            IEnumerable<EntityRef>? scope = null,
            RevisionGraphFields? graph = null,
            PurgeFields? purge = null,
            bool noActor = false)
        {
            if (PaysAcceptance && _changes.Count == 0)
            {
                logic.PayAcceptanceOwed(this); // its own audit event, where it writes one, is this transaction's first change; it clears what is owed first.
            }

            var change = logic.Append(Hlc, kind, id, operation, body, dependencies ?? [], scope ?? [], noActor || NoActor ? null : actor.Id, graph, purge);
            _changes.Add(change);
            return change;
        }

        public WriteOutcome<T> Done<T>(T result) => new(result, null, new ValueList<ChangeRef>(_changes)) { Hlc = Hlc };
    }

    private static WriteOutcome<Done> NothingWritten() => new(default(Done), null, ValueList<ChangeRef>.Empty);

    private static WriteOutcome<T> Refused<T>(RefusalKind kind) => new(default, new Refusal(kind), ValueList<ChangeRef>.Empty);

    public WriteOutcome<T> Write<T>(SiteWrite<T> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        // T-6: the override may run on an instance that has adopted its incarnation and is still replaying. Decision 146: "A restore or a seed load that the pruned-history check has
        // stopped is not replaying (I-7, I-9), and refuses the override as in maintenance."
        if (ReadOnlyRefusal(replayingMayWrite: write is AcceptSkew && !StoppedAtPrunedHistory) is { } refusal)
        {
            return new WriteOutcome<T>(default, refusal, ValueList<ChangeRef>.Empty);
        }

        if (PurgedRefusal(write) is { } purged)
        {
            return new WriteOutcome<T>(default, purged, ValueList<ChangeRef>.Empty);
        }

        object outcome = write switch
        {
            CreateProject w => CreateProject(w),
            UpdateProject w => UpdateProject(w),
            CreatePage w => CreatePage(w),
            UpdatePage w => UpdatePage(w),
            CreateDocument w => CreateDocument(w),
            UpdateDocument w => UpdateDocument(w),
            Move w => MoveContent(w),
            AddRevision w => AddRevisionTo(w),
            AddAttachment w => AddAttachment(w),
            Delete w => DeleteEntity(w),
            Restore w => RestoreEntity(w),
            CreateLabel w => CreateLabel(w),
            CreatePrincipal w => CreatePrincipal(w),
            UpdatePrincipal w => UpdatePrincipal(w),
            SetCredential w => SetCredential(w),
            SetMember w => SetMember(w),
            WriteAuditEvent w => WriteAudit(w),
            CreateConversation w => CreateConversation(w),
            AddMessage w => AddMessage(w),
            ConfigurePeer w => ConfigurePeer(w),
            AcceptSkew w => AcceptSkew(w),
            CreateChunkingConfiguration w => CreateChunkingConfiguration(w),
            SetGlobalSetting w => SetGlobalSetting(w),
            CreateEmbeddingSpace w => CreateEmbeddingSpace(w),
            CreateModelProfile w => CreateModelProfile(w),
            UpdateModelProfile w => UpdateModelProfile(w),
            SetPolicy w => SetPolicy(w),
            SetEmbeddingRole w => SetEmbeddingRole(w),
            PublishGeneration w => PublishGeneration(w),
            PublishChunks w => PublishGeneration(w, HeldChunk.Of(w.Chunks)),
            PublishEmbeddings w => PublishEmbeddings(w),
            DeleteConversation w => DeleteConversation(w),
            DismissConversationFlag w => DismissFlag(w),
            _ => throw new SiteHostNotImplementedException(write.GetType().Name, "stage 5 of P0-7 (derived data, deregistration)"),
        };
        return WithAcceptanceOwed((WriteOutcome<T>)outcome);
    }

    /// <summary>
    /// T-5, decision 68 (round seventeen, M29): "The event of an acceptance without a peer is itself a change, so a site with no peer writes it in the first write it can
    /// stamp even where that write would change nothing else, and accepts the time there." A write that commits and would change nothing, at a site whose acceptance is
    /// owed, writes that event as its only change, stamped with the write's own HLC. Where the operating system reports its clock synchronised then, or the wall clock
    /// is by then within the skew bound of the last HLC (decisions 66 and 83), no event is owed and the write changes nothing, so it accepts nothing either (the host
    /// keeps no acceptance of a write that commits no change).
    /// </summary>
    private WriteOutcome<T> WithAcceptanceOwed<T>(WriteOutcome<T> outcome)
    {
        if (outcome.Refusal is not null || outcome.Changes.Count != 0 || !Store.AcceptanceOwed || WouldAcceptTheOwedTimeWithoutAnEvent())
        {
            return outcome;
        }

        var tx = new Transaction(this, Stamp(), new EntityRef(EntityKind.Principal, NewId())) { NoActor = true, PaysAcceptance = true };
        PayAcceptanceOwed(tx);
        return outcome with { Changes = new ValueList<ChangeRef>(tx.Changes), Hlc = tx.Hlc };
    }

    // T-5, decisions 65 and 66: the acceptance owed comes first in the first write that stamps.
    private Transaction Begin(EntityRef actor) => new(this, Stamp(), actor) { PaysAcceptance = true };

    private static bool ValidKey(string key) => key.Length != 0 && s_projectKey.IsMatch(key);

    private static bool ProjectIsDeleted(Seen seen, EntityRef project) =>
        seen.Projections.Projects.TryGetValue(project.Id, out var p) && p.IsDeleted;

    /// <summary>The project a page or document is in, by its ProjectId register; null if it is not there.</summary>
    private static EntityRef? ProjectOf(Seen seen, EntityRef content) =>
        content.Kind == EntityKind.Page
            ? seen.Rows.Pages.TryGetValue(content.Id, out var page) ? page.ProjectId.Value : null
            : content.Kind == EntityKind.Document
                ? seen.Rows.Documents.TryGetValue(content.Id, out var document) ? document.ProjectId.Value : null
                : null;

    /// <summary>
    /// D-1: a local write's requested parent is a page this site holds, and (decision 78, M71) one it holds in the project the page is to be in: the page's own at a
    /// creation and an update, the project moved to at a move. P-2 would place the page at its project's root and flag it at once, which is for what concurrent writes
    /// leave, not for what one writer asks. The check is the writer's; a received change is applied as it is, and P-2 decides. A deleted parent in the project passes.
    /// </summary>
    private static bool ParentInProject(Seen seen, EntityRef parent, EntityRef project) =>
        seen.Rows.Pages.TryGetValue(parent.Id, out var held) && held.ProjectId.Value == project;

    // ---- Projects -----------------------------------------------------------------------------

    private WriteOutcome<EntityRef> CreateProject(CreateProject write)
    {
        if (!ValidKey(write.RequestedKey))
        {
            return Refused<EntityRef>(RefusalKind.Invalid);
        }

        var tx = Begin(write.Actor);
        var id = NewId();
        var project = new EntityRef(EntityKind.Project, id);
        tx.Add(
            EntityKind.Project,
            id,
            OperationKind.Create,
            new JsonObject { ["Key"] = write.RequestedKey.ToLowerInvariant(), ["Name"] = write.Name, ["Visibility"] = nameof(ProjectVisibility.Private) },
            scope: [project]);
        return tx.Done(project);
    }

    private WriteOutcome<Done> UpdateProject(UpdateProject write)
    {
        var seen = See();
        if (!seen.Rows.Projects.ContainsKey(write.Project.Id) || ProjectIsDeleted(seen, write.Project)
            || (write.RequestedKey.IsSet && !ValidKey(write.RequestedKey.Value!)))
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        var body = new JsonObject();
        if (write.RequestedKey.IsSet)
        {
            body["Key"] = write.RequestedKey.Value!.ToLowerInvariant();
        }

        if (write.Name.IsSet)
        {
            body["Name"] = write.Name.Value;
        }

        if (write.Visibility.IsSet)
        {
            body["Visibility"] = write.Visibility.Value.ToString();
        }

        if (write.IsArchived.IsSet)
        {
            body["IsArchived"] = write.IsArchived.Value;
        }

        if (body.Count == 0)
        {
            return NothingWritten(); // decision 47: an update that sets no field changes nothing and writes nothing.
        }

        var tx = Begin(write.Actor);
        tx.Add(EntityKind.Project, write.Project.Id, OperationKind.Update, body, scope: [write.Project]);
        return tx.Done(default(Done));
    }

    // ---- Pages and documents -------------------------------------------------------------------

    private WriteOutcome<PageCreated> CreatePage(CreatePage write)
    {
        var seen = See();
        if (!seen.Rows.Projects.ContainsKey(write.Project.Id) || ProjectIsDeleted(seen, write.Project)
            || (write.RequestedParent is { } parent && !ParentInProject(seen, parent, write.Project)))
        {
            return Refused<PageCreated>(RefusalKind.Invalid);
        }

        var tx = Begin(write.Actor);
        var pageId = NewId();
        var page = new EntityRef(EntityKind.Page, pageId);
        tx.Add(
            EntityKind.Page,
            pageId,
            OperationKind.Create,
            new JsonObject
            {
                ["ProjectId"] = Payload.Ref(write.Project),
                ["RequestedParent"] = Payload.RefOrNull(write.RequestedParent),
                ["Title"] = write.Title,
                ["Position"] = write.Position ?? string.Empty,
            },
            [write.Project, .. write.RequestedParent is { } p ? [p] : Array.Empty<EntityRef>()],
            [page]);
        var revision = AddFirstRevision(tx, EntityKind.PageRevision, page, new JsonObject { ["Content"] = write.Text });
        return tx.Done(new PageCreated(page, revision));
    }

    private EntityRef AddFirstRevision(Transaction tx, EntityKind kind, EntityRef owner, JsonObject body)
    {
        var id = NewId();
        var revision = new EntityRef(kind, id);
        tx.Add(kind, id, OperationKind.AddRevision, body, [owner], [revision, owner], new RevisionGraphFields(owner, null, ValueSet<EntityId>.Empty));
        return revision;
    }

    /// <summary>
    /// Decision 115: what a file's row holds of it: its name; the SHA-256 of its bytes, which are the write's content as UTF-8; their number; and the media type it was given,
    /// or that of bytes nothing is known of, whatever the file's name. One that is empty or blank is not given (decision 134).
    /// </summary>
    private static JsonObject FileBody(string content, string fileName, string? mediaType)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        return new JsonObject
        {
            ["FileName"] = fileName,
            ["BlobHash"] = ContentHash.FromBytes(SHA256.HashData(bytes)).ToString(),
            ["SizeBytes"] = (long)bytes.Length,
            ["MediaType"] = string.IsNullOrWhiteSpace(mediaType) ? "application/octet-stream" : mediaType,
        };
    }

    /// <summary>What a document version's change holds: its file, and the comment where a person wrote one. The document's own change holds none of it (X-9).</summary>
    private static JsonObject VersionBody(string content, string fileName, string? mediaType, string? comment)
    {
        var body = FileBody(content, fileName, mediaType);
        body["Content"] = content;
        if (!string.IsNullOrWhiteSpace(comment)) // decision 123: an empty or blank comment is none.
        {
            body["Comment"] = comment;
        }

        return body;
    }

    private WriteOutcome<Done> UpdatePage(UpdatePage write)
    {
        var seen = See();
        if (ProjectOf(seen, write.Page) is not { } project || ProjectIsDeleted(seen, project)
            || (write.RequestedParent is { IsSet: true, Value: { } parent } && !ParentInProject(seen, parent, project)))
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        var body = new JsonObject();
        var dependencies = new List<EntityRef>();
        if (write.Title.IsSet)
        {
            body["Title"] = write.Title.Value;
        }

        if (write.Position.IsSet)
        {
            body["Position"] = write.Position.Value;
        }

        if (write.RequestedParent.IsSet)
        {
            body["RequestedParent"] = Payload.RefOrNull(write.RequestedParent.Value);
            dependencies.AddRange(write.RequestedParent.Value is { } requested ? [requested] : []);
        }

        if (body.Count == 0)
        {
            return NothingWritten();
        }

        var tx = Begin(write.Actor);
        tx.Add(EntityKind.Page, write.Page.Id, OperationKind.Update, body, dependencies, [write.Page]);
        return tx.Done(default(Done));
    }

    private WriteOutcome<DocumentCreated> CreateDocument(CreateDocument write)
    {
        var seen = See();
        if (!seen.Rows.Projects.ContainsKey(write.Project.Id) || ProjectIsDeleted(seen, write.Project))
        {
            return Refused<DocumentCreated>(RefusalKind.Invalid);
        }

        var tx = Begin(write.Actor);
        var id = NewId();
        var document = new EntityRef(EntityKind.Document, id);
        tx.Add(
            EntityKind.Document,
            id,
            OperationKind.Create,
            new JsonObject { ["ProjectId"] = Payload.Ref(write.Project), ["Title"] = write.Title, ["FolderPath"] = write.FolderPath },
            [write.Project],
            [document]);
        var version = AddFirstRevision(tx, EntityKind.DocumentVersion, document, VersionBody(write.Content, write.FileName, write.MediaType, write.Comment));
        return tx.Done(new DocumentCreated(document, version));
    }

    private WriteOutcome<Done> UpdateDocument(UpdateDocument write)
    {
        var seen = See();
        if (ProjectOf(seen, write.Document) is not { } project || ProjectIsDeleted(seen, project))
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        var body = new JsonObject();
        if (write.Title.IsSet)
        {
            body["Title"] = write.Title.Value;
        }

        if (write.FolderPath.IsSet)
        {
            body["FolderPath"] = write.FolderPath.Value;
        }

        if (body.Count == 0)
        {
            return NothingWritten();
        }

        var tx = Begin(write.Actor);
        tx.Add(EntityKind.Document, write.Document.Id, OperationKind.Update, body, scope: [write.Document]);
        return tx.Done(default(Done));
    }

    /// <summary>The pages below a page in the page tree (P-2), in tree order: each parent's children by position, then identifier.</summary>
    private static List<EntityId> Descendants(Seen seen, EntityId page)
    {
        var result = new List<EntityId>();
        void Walk(EntityId parent)
        {
            foreach (var child in seen.Rows.Pages.Values
                .Where(p => seen.Projections.Tree[p.Page.Id].Parent is { } at && at.Id == parent)
                .OrderBy(p => p.Position.Value, StringComparer.Ordinal)
                .ThenBy(p => p.Page.Id, IdentifierOrder.Entities))
            {
                result.Add(child.Page.Id);
                Walk(child.Page.Id);
            }
        }

        Walk(page);
        return result;
    }

    private WriteOutcome<Done> MoveContent(Move write)
    {
        var seen = See();
        if (ProjectOf(seen, write.Target) is not { } from || ProjectIsDeleted(seen, from)
            || !seen.Rows.Projects.ContainsKey(write.Project.Id) || ProjectIsDeleted(seen, write.Project)
            || (write.RequestedParent is { } parent && !ParentInProject(seen, parent, write.Project)))
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        var tx = Begin(write.Actor);
        if (write.Target.Kind == EntityKind.Document)
        {
            tx.Add(
                EntityKind.Document,
                write.Target.Id,
                OperationKind.Move,
                new JsonObject { ["ProjectId"] = Payload.Ref(write.Project) },
                [write.Project],
                [write.Target]);
            return tx.Done(default(Done));
        }

        tx.Add(
            EntityKind.Page,
            write.Target.Id,
            OperationKind.Move,
            new JsonObject { ["ProjectId"] = Payload.Ref(write.Project), ["RequestedParent"] = Payload.RefOrNull(write.RequestedParent) },
            [write.Project, .. write.RequestedParent is { } p ? [p] : Array.Empty<EntityRef>()],
            [write.Target]);
        if (write.WithDescendants)
        {
            foreach (var descendant in Descendants(seen, write.Target.Id))
            {
                var page = new EntityRef(EntityKind.Page, descendant);
                tx.Add(EntityKind.Page, descendant, OperationKind.Move, new JsonObject { ["ProjectId"] = Payload.Ref(write.Project) }, [write.Project], [page]);
            }
        }

        return tx.Done(default(Done));
    }

    // ---- Revisions, attachments, delete and restore ----------------------------------------------

    private WriteOutcome<EntityRef> AddRevisionTo(AddRevision write)
    {
        var seen = See();
        var kind = write.Target.Kind == EntityKind.Page ? EntityKind.PageRevision : EntityKind.DocumentVersion;
        bool BelongsToTarget(EntityRef revision) =>
            seen.Rows.Revisions.TryGetValue(revision.Id, out var held) && held.Owner == write.Target;
        if (ProjectOf(seen, write.Target) is not { } project || ProjectIsDeleted(seen, project)
            || !BelongsToTarget(write.Parent) || !write.MergedFrom.All(BelongsToTarget))
        {
            return Refused<EntityRef>(RefusalKind.Invalid);
        }

        var content = seen.Projections.Content[write.Target.Id];
        var tx = Begin(write.Actor);
        var id = NewId();
        var revision = new EntityRef(kind, id);
        var body = kind == EntityKind.DocumentVersion
            ? VersionBody(write.Content, write.FileName ?? string.Empty, write.MediaType, write.Comment)
            : new JsonObject { ["Content"] = write.Content };
        if (kind == EntityKind.PageRevision && !string.IsNullOrWhiteSpace(write.Summary)) // decision 123: an empty or blank summary is none.
        {
            body["Summary"] = write.Summary;
        }

        tx.Add(
            kind,
            id,
            OperationKind.AddRevision,
            body,
            [write.Target, write.Parent, .. write.MergedFrom],
            [revision, write.Target],
            new RevisionGraphFields(write.Target, write.Parent.Id, new ValueSet<EntityId>(write.MergedFrom.Select(m => m.Id))));

        // P-5: a save through the editor on an entity that is deleted or delete-conflicted restores it, in the same transaction.
        if (write.ThroughEditor && (content.IsDeleted || content.IsDeleteConflicted))
        {
            tx.Add(write.Target.Kind, write.Target.Id, OperationKind.Restore, [], scope: [write.Target]);
        }

        return tx.Done(revision);
    }

    private WriteOutcome<EntityRef> AddAttachment(AddAttachment write)
    {
        var seen = See();
        if (ProjectOf(seen, write.Page) is not { } project || ProjectIsDeleted(seen, project))
        {
            return Refused<EntityRef>(RefusalKind.Invalid);
        }

        var tx = Begin(write.Actor);
        var id = NewId();
        var attachment = new EntityRef(EntityKind.Attachment, id);
        var body = FileBody(write.Content, write.FileName, write.MediaType);
        body["Page"] = Payload.Ref(write.Page);
        tx.Add(
            EntityKind.Attachment,
            id,
            OperationKind.Create,
            body,
            [write.Page],
            [attachment, write.Page]);
        return tx.Done(attachment);
    }

    private WriteOutcome<Done> DeleteEntity(Delete write)
    {
        var seen = See();
        var target = write.Target;
        if (target.Kind == EntityKind.Project)
        {
            return DeleteProject(write, seen);
        }

        if (target.Kind == EntityKind.Attachment)
        {
            if (!seen.Rows.Attachments.TryGetValue(target.Id, out var attachment) || ProjectOf(seen, attachment.Page) is not { } home || ProjectIsDeleted(seen, home))
            {
                return Refused<Done>(RefusalKind.Invalid);
            }

            var tx = Begin(write.Actor);
            tx.Add(EntityKind.Attachment, target.Id, OperationKind.Delete, [], scope: [target, attachment.Page]);
            return tx.Done(default(Done));
        }

        if (ProjectOf(seen, target) is not { } project || ProjectIsDeleted(seen, project))
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        // P-5: a delete records the heads the deleting site can see.
        var heads = seen.Projections.Content[target.Id].EffectiveHeads;
        var revisionKind = target.Kind == EntityKind.Page ? EntityKind.PageRevision : EntityKind.DocumentVersion;
        var headRefs = heads.Select(h => new EntityRef(revisionKind, h)).ToList();
        var transaction = Begin(write.Actor);
        transaction.Add(target.Kind, target.Id, OperationKind.Delete, new JsonObject { ["Heads"] = Payload.RefArray(headRefs) }, headRefs, [target]);
        return transaction.Done(default(Done));
    }

    /// <summary>
    /// P-6: a project delete records the deleting site's applied watermark per origin incarnation, its own
    /// stream's up to this very change, and the live content it holds above them.
    /// </summary>
    private WriteOutcome<Done> DeleteProject(Delete write, Seen seen)
    {
        if (!seen.Rows.Projects.ContainsKey(write.Target.Id))
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        var buffered = Buffered();
        var observed = Streams().ToDictionary(s => s, s => Applied(s, buffered));
        observed[CurrentStream] = new Sequence(Store.OwnSequence + 1);
        var above = Reference.Projections.MembershipCoordinates(seen.Rows, seen.Projections.Content, seen.Projections.AttachmentIsDeleted, write.Target)
            .Where(c => !(observed.TryGetValue(c.Stream, out var watermark) && c.Sequence <= watermark))
            .Distinct()
            .Select(c => Payload.StreamKey(c.Stream) + "#" + c.Sequence.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var tx = Begin(write.Actor);
        tx.Add(
            EntityKind.Project,
            write.Target.Id,
            OperationKind.Delete,
            new JsonObject { ["Observed"] = Payload.WriteMap(observed), ["Above"] = new JsonArray([.. above.Select(a => (JsonNode?)a)]) },
            scope: [write.Target]);
        return tx.Done(default(Done));
    }

    private WriteOutcome<Done> RestoreEntity(Restore write)
    {
        var seen = See();
        var target = write.Target;
        EntityRef? home = target.Kind == EntityKind.Project
            ? null
            : target.Kind == EntityKind.Attachment
                ? seen.Rows.Attachments.TryGetValue(target.Id, out var attachment) ? ProjectOf(seen, attachment.Page) : null
                : ProjectOf(seen, target);
        var exists = target.Kind switch
        {
            _ when target.Kind == EntityKind.Project => seen.Rows.Projects.ContainsKey(target.Id),
            _ when target.Kind == EntityKind.Attachment => seen.Rows.Attachments.ContainsKey(target.Id),
            _ => home is not null,
        };

        // P-6: the project's own restore is not refused; the restore of anything in a deleted project is.
        if (!exists || (home is { } project && ProjectIsDeleted(seen, project)))
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        var tx = Begin(write.Actor);
        var scope = target.Kind == EntityKind.Attachment ? [target, seen.Rows.Attachments[target.Id].Page] : new[] { target };
        tx.Add(target.Kind, target.Id, OperationKind.Restore, [], scope: scope);
        return tx.Done(default(Done));
    }

    // ---- Labels, principals, credentials, relations, audit -----------------------------------------

    private WriteOutcome<EntityRef> CreateLabel(CreateLabel write)
    {
        var name = RowIds.NormaliseName(write.Name);
        var id = RowIds.Label(name);
        var label = new EntityRef(EntityKind.Label, id);
        if (name.Length == 0)
        {
            return Refused<EntityRef>(RefusalKind.Invalid);
        }

        if (Rows().Labels.ContainsKey(id))
        {
            return new WriteOutcome<EntityRef>(label, null, ValueList<ChangeRef>.Empty); // N-2: creating a label that is there is idempotent.
        }

        var tx = Begin(write.Actor);
        tx.Add(EntityKind.Label, id, OperationKind.Create, new JsonObject { ["Name"] = name });
        return tx.Done(label);
    }

    private WriteOutcome<EntityRef> CreatePrincipal(CreatePrincipal write)
    {
        var (kind, displayName, id, directory) = write.Principal switch
        {
            PrincipalSpec.LocalUser u => (PrincipalKind.User, u.DisplayName, NewId(), (string[]?)null),
            PrincipalSpec.LocalGroup g => (PrincipalKind.Group, g.DisplayName, NewId(), null),
            PrincipalSpec.DirectoryUser d => (PrincipalKind.User, d.DisplayName, RowIds.Derived("Principal", d.IdentityProvider, d.Realm, d.ExternalId), [d.IdentityProvider, d.Realm, d.ExternalId]),
            PrincipalSpec.DirectoryGroup d => (PrincipalKind.Group, d.DisplayName, RowIds.Derived("Principal", d.IdentityProvider, d.Realm, d.ExternalId), [d.IdentityProvider, d.Realm, d.ExternalId]),
            _ => throw new ArgumentOutOfRangeException(nameof(write)),
        };
        var principal = new EntityRef(EntityKind.Principal, id);
        var disabled = write.Principal switch
        {
            PrincipalSpec.DirectoryUser d => d.IsDisabled,
            PrincipalSpec.DirectoryGroup d => d.IsDisabled,
            _ => default,
        };
        if (directory is not null && Rows().Principals.TryGetValue(id, out var held))
        {
            // N-2: a local creation of a derived row the site holds writes what differs and nothing else:
            // nothing where nothing differs, an update of the registers that differ where something does.
            var differs = new JsonObject();
            if (held.DisplayName.Value != displayName)
            {
                differs["DisplayName"] = displayName;
            }

            // C-173: what the entry says of a principal is written "where it differs from the stored value", and an entry that was not asked says nothing.
            if (disabled.IsSet && held.IsDisabled.Value != disabled.Value)
            {
                differs["IsDisabled"] = disabled.Value;
            }

            if (differs.Count == 0)
            {
                return new WriteOutcome<EntityRef>(principal, null, ValueList<ChangeRef>.Empty);
            }

            var update = Begin(write.Actor);
            update.Add(EntityKind.Principal, id, OperationKind.Update, differs);
            return update.Done(principal);
        }

        var body = new JsonObject { ["Kind"] = kind.ToString(), ["DisplayName"] = displayName };
        if (directory is not null)
        {
            body["Provider"] = directory[0];
            body["Realm"] = directory[1];
            body["ExternalId"] = directory[2];
        }

        // R-2 (decision 130): the creation writes the register "only where the directory has it disabled", so an entry that is not leaves it without an HLC, and does not enable at the
        // other site a principal disabled there. Of a local principal, which no other site can create, "the payload ... does not change": its creation always gives the register.
        if (directory is null)
        {
            body["IsDisabled"] = false;
        }
        else if (disabled is { IsSet: true, Value: true })
        {
            body["IsDisabled"] = true;
        }

        var tx = Begin(write.Actor);
        tx.Add(EntityKind.Principal, id, OperationKind.Create, body);
        return tx.Done(principal);
    }

    private WriteOutcome<Done> UpdatePrincipal(UpdatePrincipal write)
    {
        if (!Rows().Principals.ContainsKey(write.Principal.Id))
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        var body = new JsonObject();
        if (write.DisplayName.IsSet)
        {
            body["DisplayName"] = write.DisplayName.Value;
        }

        if (write.IsDisabled.IsSet)
        {
            body["IsDisabled"] = write.IsDisabled.Value;
        }

        if (body.Count == 0)
        {
            return NothingWritten();
        }

        var tx = Begin(write.Actor);
        tx.Add(EntityKind.Principal, write.Principal.Id, OperationKind.Update, body);
        return tx.Done(default(Done));
    }

    private WriteOutcome<Done> SetCredential(SetCredential write)
    {
        var rows = Rows();

        // Decision 124: a credential belongs to a principal that is a user. A write for a group is refused whatever it edits, by the kind the principal's row has here now (N-2),
        // also where a credential written while it was a user is held. Only a local write is refused: a received one is applied (D-8).
        if (!rows.Principals.TryGetValue(write.Principal.Id, out var principal) || principal.Kind != PrincipalKind.User)
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        // P-10: the form of a name, "compared in their lower-case form, which is the form stored".
        var name = write.SignInName.IsSet ? write.SignInName.Value : null;
        if (name is not null && (!s_signInName.IsMatch(name) || s_uuid.IsMatch(name)))
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        name = name?.ToLowerInvariant();

        // P-10: "A local write of the name a credential already holds writes nothing", also where another holds it too (C-149); another field written beside it is written, and
        // the name's register keeps its HLC. Decision 123: nor does a write of no name over no name write anything, since its HLC could take away the name given at the other site;
        // decision 130: nor does a creation that gives no name, which is no value, in so many words or by saying nothing.
        var held = rows.Credentials.GetValueOrDefault(write.Principal.Id);
        var writesName = write.SignInName.IsSet && held?.SignInName?.Value != name;

        // P-10: "A local write of a name that another credential held at the site already holds is refused as invalid, whichever of them the name belongs to", enabled or not.
        if (writesName && name is not null && rows.Credentials.Values.Any(c => c.SignInName?.Value == name))
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        var exists = held is not null;
        var body = new JsonObject { ["Principal"] = Payload.Ref(write.Principal) }; // R-2 (decision 130): the creation holds what it was given, and no default beside it.
        if (writesName)
        {
            body["SignInName"] = name;
        }

        if (write.Password.IsSet)
        {
            body["PasswordHash"] = RowIds.PasswordHash(write.Password.Value!);
        }

        if (write.IsEnabled.IsSet)
        {
            body["IsEnabled"] = write.IsEnabled.Value;
        }

        if (write.IsBreakGlass.IsSet)
        {
            body["IsBreakGlass"] = write.IsBreakGlass.Value;
        }

        if (write.MustChangePassword.IsSet)
        {
            body["MustChangePassword"] = write.MustChangePassword.Value;
        }

        if (!writesName && !write.Password.IsSet && !write.IsEnabled.IsSet && !write.IsBreakGlass.IsSet && !write.MustChangePassword.IsSet)
        {
            return NothingWritten(); // R-1: an update that sets no field, and a creation that gives no value (decision 130).
        }

        var tx = Begin(write.Actor);
        // D-1 (round seventeen, M30): the creation lists the principal it needs; an update lists nothing, the row it updates being required without being listed.
        tx.Add(EntityKind.LocalCredential, write.Principal.Id, exists ? OperationKind.Update : OperationKind.Create, body, exists ? [] : [write.Principal]);
        return tx.Done(default(Done));
    }

    /// <summary>N-2: whether a principal is a directory principal, from a creation this site holds or held.</summary>
    private bool IsDirectoryPrincipal(EntityId id) =>
        Store.DirectoryPrincipals.Contains(id)
        || Store.Records.Any(r => r.Envelope.EntityType == EntityKind.Principal && r.Envelope.EntityId == id && r.Envelope.Payload is not null && Payload.Has(r.Body, "Provider"));

    private WriteOutcome<EntityRef> SetMember(SetMember write)
    {
        var seen = See();
        var rows = seen.Rows;
        bool Has(EntityRef entity) => Recomputation.ExistingInRows(rows).Contains(entity);

        (EntityKind Kind, EntityId Id, EntityRef Subject, EntityRef? Object, string Field, JsonNode Value, EntityRef[] Scope)? relation = write.Relation switch
        {
            Relation.ProjectMembership r when Has(r.Project) && Has(r.Principal) && !ProjectIsDeleted(seen, r.Project) =>
                (EntityKind.ProjectMembership, RowIds.Relation("ProjectMembership", Payload.Ref(r.Project), Payload.Ref(r.Principal)), r.Project, r.Principal, "Role", r.Role.ToString(), [r.Project]),
            Relation.LocalGroupMembership r when Has(r.Group) && Has(r.Member) && !IsDirectoryPrincipal(r.Group.Id) =>
                (EntityKind.LocalGroupMembership, RowIds.Relation("LocalGroupMembership", Payload.Ref(r.Group), Payload.Ref(r.Member)), r.Group, r.Member, "Flag", r.IsMember, []),
            Relation.LabelAssignment r when Has(r.Label) && Has(r.Target) && ProjectOf(seen, r.Target) is { } home && !ProjectIsDeleted(seen, home) =>
                (EntityKind.LabelAssignment, RowIds.Relation("LabelAssignment", Payload.Ref(r.Label), Payload.Ref(r.Target)), r.Label, r.Target, "Flag", r.IsAssigned, [r.Target]),
            Relation.RoleAssignment r when Has(r.Subject) =>
                (EntityKind.RoleAssignment, RowIds.Relation("RoleAssignment", Payload.Ref(r.Subject), r.Role.ToString()), r.Subject, null, "Flag", r.IsRevoked, []),
            Relation.ProjectModelPolicyEntry r when Has(r.Project) && Has(r.Profile) && !ProjectIsDeleted(seen, r.Project) =>
                (EntityKind.ProjectModelPolicyEntry, RowIds.Relation("ProjectModelPolicyEntry", Payload.Ref(r.Project), Payload.Ref(r.Profile)), r.Project, r.Profile, "Flag", r.IsAllowed, [r.Project]),
            Relation.ModelProfileAccessEntry r when Has(r.Profile) && Has(r.Principal) =>
                (EntityKind.ModelProfileAccessEntry, RowIds.Relation("ModelProfileAccessEntry", Payload.Ref(r.Profile), Payload.Ref(r.Principal)), r.Profile, r.Principal, "Flag", r.IsAllowed, []),
            _ => null,
        };
        if (relation is not { } row)
        {
            return Refused<EntityRef>(RefusalKind.Invalid);
        }

        var created = !rows.Relations.ContainsKey(row.Id);
        var body = new JsonObject
        {
            ["Subject"] = Payload.Ref(row.Subject),
            ["Object"] = Payload.RefOrNull(row.Object),
            [row.Field] = row.Value,
            ["Created"] = created,
        };
        if (write.Relation is Relation.RoleAssignment role)
        {
            body["SystemRole"] = role.Role.ToString();
        }

        var tx = Begin(write.Actor);
        var rowRef = new EntityRef(row.Kind, row.Id);
        // D-1, D-7 (round seventeen, M33): the write that creates the row at this site lists what the row relates; a later write to a row the site holds is an update, and
        // lists nothing again (the row it writes is required without being listed).
        tx.Add(row.Kind, row.Id, OperationKind.SetMember, body, created ? [row.Subject, .. row.Object is { } o ? [o] : Array.Empty<EntityRef>()] : [], row.Scope);
        if (row.Kind != EntityKind.LabelAssignment)
        {
            AddAudit(tx, AuditClass.Administrative, AuditActions.PermissionChanged, rowRef);
        }

        return tx.Done(rowRef);
    }

    private void AddAudit(Transaction tx, AuditClass auditClass, string action, EntityRef? target, JsonObject? extra = null, bool noActor = false)
    {
        var body = new JsonObject
        {
            ["Class"] = auditClass.ToString(),
            ["Action"] = action,
            ["Site"] = Site.Value.ToString("D", System.Globalization.CultureInfo.InvariantCulture),
            ["Target"] = Payload.RefOrNull(target),
        };
        foreach (var (name, value) in extra ?? [])
        {
            body[name] = value?.DeepClone();
        }

        tx.Add(EntityKind.AuditEvent, NewId(), OperationKind.Create, body, noActor: noActor);
    }

    private WriteOutcome<EntityRef> WriteAudit(WriteAuditEvent write)
    {
        var tx = Begin(write.Actor);
        var id = NewId();
        tx.Add(
            EntityKind.AuditEvent,
            id,
            OperationKind.Create,
            new JsonObject
            {
                ["Class"] = write.Class.ToString(),
                ["Action"] = write.Action,
                ["Site"] = Site.Value.ToString("D", System.Globalization.CultureInfo.InvariantCulture),
                ["Target"] = Payload.RefOrNull(write.Target),
            });
        return tx.Done(new EntityRef(EntityKind.AuditEvent, id));
    }

    // ---- Conversations and messages ------------------------------------------------------------------

    private WriteOutcome<EntityRef> CreateConversation(CreateConversation write)
    {
        // D-1: a local write that names an entity the site does not hold, and has not purged, is refused as invalid.
        var held = Recomputation.ExistingInRows(Rows());
        var gone = PurgedNow();
        if (write.ProjectScope is { } scope && scope.Any(p => !held.Contains(p) && !gone.Contains(p)))
        {
            return Refused<EntityRef>(RefusalKind.Invalid);
        }

        var tx = Begin(write.Actor);
        var id = NewId();
        var conversation = new EntityRef(EntityKind.Conversation, id);
        tx.Add(
            EntityKind.Conversation,
            id,
            OperationKind.Create,
            new JsonObject { ["Owner"] = Payload.Ref(write.Actor), ["Kind"] = write.Kind.ToString(), ["Title"] = write.Title },
            scope: [conversation]);
        return tx.Done(conversation);
    }

    private WriteOutcome<EntityRef> AddMessage(AddMessage write)
    {
        if (!Rows().Conversations.ContainsKey(write.Conversation.Id))
        {
            return Refused<EntityRef>(RefusalKind.Invalid);
        }

        var known = Recomputation.ExistingInRows(Rows());
        var purged = PurgedNow();
        bool Held(EntityRef e) => known.Contains(e) || purged.Contains(e);
        if ((write.ModelProfile is { } profile && !Held(profile)) // a citation's generation is derived data and is not checked (G-6, D-1).
            || (write.InReplyTo is { } reply && !Held(reply)) || write.PromptSources.Any(p => !Held(p.Root) || !(Held(p.Source) || purged.Contains(p.Root))) || write.Citations.Any(c => !Held(c.Root) || !(Held(c.Source) || purged.Contains(c.Root))))
        {
            return Refused<EntityRef>(RefusalKind.Invalid); // a local write that names an entity the site does not hold is refused as invalid.
        }

        // D-1 (decision 76, M65): "So is a message that names, as the message it answers, a message of another conversation: an answer is of its question's conversation,
        // and history is built within one (data model)." The check is the writer's; nothing is checked of the two messages' roles, and a received message is applied as
        // it is. A message the site holds only in the purge set shows no conversation to compare, and is not refused on this account.
        if (write.InReplyTo is { } answered && Rows().Messages.TryGetValue(answered.Id, out var question) && question.Conversation != write.Conversation)
        {
            return Refused<EntityRef>(RefusalKind.Invalid);
        }

        // The source of every citation is a prompt source too (data model).
        var sources = write.PromptSources.Concat(write.Citations.Select(c => new PromptSource(c.Source, c.Root))).Distinct().ToList();
        var body = new JsonObject
        {
            ["Conversation"] = Payload.Ref(write.Conversation),
            ["Role"] = write.Role.ToString(),
            ["Content"] = write.Content,
            ["InReplyTo"] = Payload.RefOrNull(write.InReplyTo),
            ["Outcome"] = write.Outcome.ToString(),
            ["PromptSources"] = Payload.RefArray(sources.Select(s => s.Source)),
            ["PromptRoots"] = Payload.RefArray(sources.Select(s => s.Root)),
            ["Citations"] = new JsonArray([.. write.Citations.Select(c => (JsonNode?)new JsonObject
            {
                ["Source"] = Payload.Ref(c.Source),
                ["Root"] = Payload.Ref(c.Root),
                ["Generation"] = Payload.Ref(c.Generation),
                ["Ordinal"] = c.Ordinal,
                ["QuotedText"] = c.QuotedText,
            })]),
        };
        var tx = Begin(write.Actor);
        var id = NewId();
        tx.Add(EntityKind.Message, id, OperationKind.Create, body, [write.Conversation], [write.Conversation]);
        return tx.Done(new EntityRef(EntityKind.Message, id));
    }

    // ---- Peers ---------------------------------------------------------------------------------------

    private WriteOutcome<PeerResult> ConfigurePeer(ConfigurePeer write)
    {
        var peer = Context.Directory.IdOf(write.Peer);
        var done = new PeerResult(0);
        switch (write.Action)
        {
            case PeerAction.Register:
                // Registering a peer that is registered already is refused as invalid; a deregistered peer is registered again (K-4).
                if (Store.Peers.TryGetValue(peer, out var registered) && registered.Status != PeerStatus.Deregistered)
                {
                    return Refused<PeerResult>(RefusalKind.Invalid);
                }

                if (registered is not null)
                {
                    // K-4 (decisions 91 and 94): a peer this site deregistered is registered again only once the request acknowledges the number of entities purged here by
                    // retention since, as it stands now, and no other; where it is none, nothing is asked. Decision 122: "in the same way" the number of changes of this site's
                    // own streams that it has pruned and the peer never acknowledged. "Each number is acknowledged by itself, in one request", and the refusal gives each that is
                    // asked for. It comes last of the refusals, and keeps nothing.
                    long? purged = registered.PurgedSinceDeregistered is > 0 and var entities ? entities : null;
                    long? pruned = PrunedUnacknowledged(peer, registered) is > 0 and var changes ? changes : null;
                    if ((purged is not null && write.AcknowledgedPurges != purged) || (pruned is not null && write.AcknowledgedPrunedChanges != pruned))
                    {
                        return new WriteOutcome<PeerResult>(
                            default, new Refusal(RefusalKind.Unacknowledged) { PurgedEntities = purged, PrunedChanges = pruned }, ValueList<ChangeRef>.Empty);
                    }

                    // K-4 (decision 122): "Registering a peer again starts it with no report", what it had received of this site's streams (I-10) among it, which this site's
                    // own state holds. A first registration clears nothing: a restore's must not lose the answer it has just heard.
                    if (Store.CurrentPeerReportBy is { } from && from.Peer == peer)
                    {
                        Store.CurrentPeerReport = null;
                        Store.CurrentPeerReportBy = null;
                        Store.CurrentPeerWaiting = [];
                        Store.CurrentPeerUnknown = [];
                    }
                }

                // K-1, K-4 (decision 102): the registration starts the record anew but for one thing: that an older instance of the peer pruned what this site needs "stays
                // with the peer's row when the peer is deregistered and registered again", and the alert of pruned history with it while the need lasts.
                Store.Peers[peer] = registered is null ? RowOfANewPeer(peer) : new PeerRecord { PrunedByOlder = registered.PrunedByOlder };
                if (Store.PeerToRegister == peer)
                {
                    Store.PeerToRegister = null; // K-4 (decision 95): a peer that never answers is registered by an operator.
                }

                break;
            case PeerAction.Enable or PeerAction.Disable:
                if (!Store.Peers.TryGetValue(peer, out var held) || held.Status == PeerStatus.Deregistered)
                {
                    return Refused<PeerResult>(RefusalKind.Invalid);
                }

                held.Status = write.Action == PeerAction.Enable ? PeerStatus.Enabled : PeerStatus.Disabled;
                break;
            default:
                return DeregisterPeer(write, peer);
        }

        var tx = Begin(write.Actor);
        AddAudit(tx, AuditClass.Administrative, AuditActions.PeerChanged, new EntityRef(EntityKind.Site, new EntityId(peer.Value)));
        return tx.Done(done);
    }
}
