using Alexandria.Core;
using Alexandria.Core.Projections;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;
using Alexandria.Replication.Projections;

namespace Alexandria.Replication.Sites;

// The local writes of content: projects, pages and their revisions, documents and their versions,
// attachments, moves and labels. Each validates under the exclusion and records its changes, whose
// rows the changes' own rules write (StampedWriter.Record). A write to a project the site sees as
// deleted, or to anything in it, is refused as invalid (P-6); deletes and restores, with the two
// exceptions of P-6, are in Writes.Liveness.cs.

/// <summary>The fields of a project an update writes; null leaves a field.</summary>
public sealed record ProjectEdit(FieldValue<string>? RequestedKey, FieldValue<string>? Name, FieldValue<ProjectVisibility>? Visibility, FieldValue<bool>? IsArchived);

/// <summary>The fields of a page an update writes: title, position, and requested parent within the project.</summary>
public sealed record PageEdit(FieldValue<string>? Title, FieldValue<string>? Position, FieldValue<EntityId?>? RequestedParent);

/// <summary>
/// The bytes of a file as a handler is given them (decision 115): their hash, their number and the media
/// type the uploader's client gave, all taken as they are. A handler guesses nothing, and whether a blob of that
/// hash is stored here is not asked by it.
/// </summary>
public sealed record FileUpload(ContentHash Hash, long SizeBytes, string? MediaType = null)
{
    /// <summary>The media type of bytes nobody named the type of, whatever the file's name would suggest.</summary>
    public const string UnknownBytes = "application/octet-stream";

    internal string TypeOrUnknown => string.IsNullOrWhiteSpace(MediaType) ? UnknownBytes : MediaType;
}

/// <summary>Checks a local write's inputs make, read under the exclusion.</summary>
internal static class Valid
{
    /// <summary>
    /// A project key (P-3): ASCII letters, digits and hyphens, not empty. Keys are compared and stored
    /// in their normalised form, their lower-case form; null when the key is not one.
    /// </summary>
    public static string? Key(string? key) => ProjectKeys.IsValid(key) ? ProjectKeys.Normalise(key!) : null;

    /// <summary>
    /// A line a person writes about a revision or a version: null where it is empty or blank, by the test an
    /// expunge's reason is held to (X-7), so that there is one form of nothing (decision 123).
    /// </summary>
    public static string? Line(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    /// <summary>Whether a file has what a handler must be given of it; the media type may be missing (<see cref="FileUpload.TypeOrUnknown"/>).</summary>
    public static bool File(FileUpload? file) => file is { SizeBytes: >= 0 };
}

/// <summary>
/// What a local write reads of the projections it is refused or decided by: whether the site sees a
/// project as deleted (P-6), the project a page, document or attachment is in by its registers, and
/// whether the site sees a page or document as deleted or delete-conflicted (P-5). These are what
/// the site can see; a handler reads them to decide what it records, and no rule reads them (P-1).
/// </summary>
internal static class SiteSees
{
    /// <summary>Whether this site sees the project as deleted (P-6).</summary>
    public static async Task<bool> ProjectDeleted(ISiteReader reader, EntityId project, CancellationToken cancellationToken) =>
        (await reader.ProjectsProjected([project], cancellationToken)).GetValueOrDefault(project)?.IsDeleted == true;

    /// <summary>
    /// Whether the content is in a project this site sees as deleted: a page or document by its
    /// <c>ProjectId</c> register, an attachment by its page's.
    /// </summary>
    public static async Task<bool> InDeletedProject(ISiteReader reader, EntityRef content, CancellationToken cancellationToken) =>
        await ProjectOf(reader, content, cancellationToken) is { } project && await ProjectDeleted(reader, project, cancellationToken);

    /// <summary>The project of a page or document by its register, of an attachment by its page's; null when the row is absent.</summary>
    public static async Task<EntityId?> ProjectOf(ISiteReader reader, EntityRef content, CancellationToken cancellationToken)
    {
        if (content.Kind == EntityKind.Page)
        {
            return (await reader.Find<PageRow>(content.Id, cancellationToken))?.ProjectId;
        }

        if (content.Kind == EntityKind.Document)
        {
            return (await reader.Find<DocumentRow>(content.Id, cancellationToken))?.ProjectId;
        }

        return content.Kind == EntityKind.Attachment && await reader.Find<AttachmentRow>(content.Id, cancellationToken) is { } attachment
            ? (await reader.Find<PageRow>(attachment.PageId, cancellationToken))?.ProjectId
            : null;
    }

    /// <summary>Whether this site sees a page or document as deleted or delete-conflicted (P-5).</summary>
    public static async Task<bool> DeletedOrConflicted(ISiteReader reader, EntityRef content, CancellationToken cancellationToken)
    {
        if (content.Kind == EntityKind.Page)
        {
            return (await reader.PagesProjected([content.Id], cancellationToken)).GetValueOrDefault(content.Id) is { } page
                && (page.IsDeleted || page.IsDeleteConflicted);
        }

        return (await reader.DocumentsProjected([content.Id], cancellationToken)).GetValueOrDefault(content.Id) is { } document
            && (document.IsDeleted || document.IsDeleteConflicted);
    }

    /// <summary>
    /// The effective heads this site sees for a page or document (P-4): what a delete of it records
    /// and depends on (P-5). A stub is a purged node, transparent: after the head r8 is expunged the
    /// heads are what r8 descended from (decision 49, the fuzzer's 52).
    /// </summary>
    public static async Task<ValueSet<EntityId>> Heads(ISiteReader reader, EntityRef content, CancellationToken cancellationToken)
    {
        var graph = content.Kind == EntityKind.Page
            ? (await reader.RevisionsOf(content.Id, cancellationToken)).Select(ProjectionInputs.Node).ToList()
            : (await reader.VersionsOf(content.Id, cancellationToken)).Select(ProjectionInputs.Node).ToList();
        return RevisionGraph.Project(graph).EffectiveHeads;
    }
}

/// <summary>Creates a project (P-3: the requested key is a register, the key a projection); its key a UUID v7 (N-1).</summary>
public sealed class CreateProjectWrite(SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, string requestedKey, string name)
    : LocalWrite<EntityRef>(environment, runTime)
{
    protected override Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken) =>
        Task.FromResult(Valid.Key(requestedKey) is null || name is null ? WriteRefusal.Invalid : null);

    protected override async Task<EntityRef> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        var project = new EntityRef(EntityKind.Project, Environment.NewId());
        await writer.Record(
            project,
            OperationKind.Create,
            new ProjectPayload(Valid.Key(requestedKey)!, name, string.Empty, ProjectVisibility.Private, IsArchived: false),
            actor);
        return project;
    }
}

/// <summary>Writes project registers, each with its own HLC (R-2); refused in a project this site sees as deleted (P-6).</summary>
public sealed class UpdateProjectWrite(SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, EntityId project, ProjectEdit edit)
    : LocalWrite<bool>(environment, runTime)
{
    protected override Task<IReadOnlyList<EntityRef>> PurgeChecked(ISiteReader reader, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<EntityRef>>([new EntityRef(EntityKind.Project, project)]);

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (await reader.Find<ProjectRow>(project, cancellationToken) is null || await SiteSees.ProjectDeleted(reader, project, cancellationToken))
        {
            return WriteRefusal.Invalid;
        }

        return edit.RequestedKey is { } key && Valid.Key(key.Value) is null ? WriteRefusal.Invalid : null;
    }

    protected override async Task<bool> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        // An update that sets no field changes nothing and writes nothing: it succeeds with no change
        // (decision 47).
        if (edit is { RequestedKey: null, Name: null, Visibility: null, IsArchived: null })
        {
            return true;
        }

        var entity = new EntityRef(EntityKind.Project, project);
        await writer.Record(
            entity,
            OperationKind.Update,
            new ProjectUpdatePayload(
                edit.RequestedKey is { } key ? new FieldValue<string>(Valid.Key(key.Value)!) : null,
                edit.Name,
                null,
                edit.Visibility,
                edit.IsArchived),
            actor);
        return true;
    }

    protected override bool ShouldCommit(StampedWriter writer) => writer.Logged.Count != 0;
}

/// <summary>
/// Creates a page with its first revision, two changes in one transaction so that no revision text
/// travels in the page's own change (X-9). The page needs its project, which this site does not
/// see as deleted (P-6), and its requested parent, a page of the same project (D-1).
/// </summary>
public sealed class CreatePageWrite(
    SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, EntityId project, string title, string text, EntityId? parent, string? position)
    : LocalWrite<(EntityRef Page, EntityRef Revision)>(environment, runTime)
{
    /// <summary>The project the page is created in is a purge reference of the write (X-2).</summary>
    protected override Task<IReadOnlyList<EntityRef>> PurgeChecked(ISiteReader reader, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<EntityRef>>([new EntityRef(EntityKind.Project, project)]);

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (await reader.Find<ProjectRow>(project, cancellationToken) is null || title is null || text is null
            || await SiteSees.ProjectDeleted(reader, project, cancellationToken))
        {
            return WriteRefusal.Invalid;
        }

        return parent is { } id && (await reader.Find<PageRow>(id, cancellationToken))?.ProjectId != project ? WriteRefusal.Invalid : null;
    }

    protected override async Task<(EntityRef Page, EntityRef Revision)> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        var page = new EntityRef(EntityKind.Page, Environment.NewId());
        var projectRef = new EntityRef(EntityKind.Project, project);
        var dependencies = parent is { } id ? new ValueSet<EntityRef>([projectRef, new EntityRef(EntityKind.Page, id)]) : new ValueSet<EntityRef>([projectRef]);
        await writer.Record(page, OperationKind.Create, new PagePayload(project, parent, title, position ?? string.Empty), actor, dependencies);
        var revision = await PageWrites.AddRevision(writer, actor, page, null, ValueSet<EntityId>.Empty, text, summary: null);
        return (page, revision);
    }
}

/// <summary>
/// Writes page registers with their per-field HLCs (R-2); a requested parent is a page of the same
/// project. Refused in a project this site sees as deleted (P-6).
/// </summary>
public sealed class UpdatePageWrite(SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, EntityId page, PageEdit edit)
    : LocalWrite<bool>(environment, runTime)
{
    protected override Task<IReadOnlyList<EntityRef>> PurgeChecked(ISiteReader reader, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<EntityRef>>([new EntityRef(EntityKind.Page, page)]);

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        var row = await reader.Find<PageRow>(page, cancellationToken);
        if (row is null || await SiteSees.ProjectDeleted(reader, row.ProjectId, cancellationToken))
        {
            return WriteRefusal.Invalid;
        }

        return edit.RequestedParent is { Value: { } parent } && (await reader.Find<PageRow>(parent, cancellationToken))?.ProjectId != row.ProjectId
            ? WriteRefusal.Invalid
            : null;
    }

    protected override async Task<bool> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        // An update that sets no field changes nothing and writes nothing: it succeeds with no change
        // (decision 47).
        if (edit is { Title: null, Position: null, RequestedParent: null })
        {
            return true;
        }

        var entity = new EntityRef(EntityKind.Page, page);
        var dependencies = edit.RequestedParent is { Value: { } parent } ? new ValueSet<EntityRef>([new EntityRef(EntityKind.Page, parent)]) : null;
        await writer.Record(entity, OperationKind.Update, new PageUpdatePayload(edit.Title, edit.Position, edit.RequestedParent), actor, dependencies);
        return true;
    }

    protected override bool ShouldCommit(StampedWriter writer) => writer.Logged.Count != 0;
}

/// <summary>
/// Moves a page or document into a project: its <c>ProjectId</c> register, whose write's coordinates
/// become its membership coordinates (N-3), and for a page its requested parent. With descendants,
/// every page that this site sees below it in its project's tree, the projected tree of P-2, is
/// moved too, each by a change of its own in tree order and keeping its own parent register, all in
/// the one transaction. Refused when this site sees the project it leaves or the one it enters as
/// deleted (P-6).
/// </summary>
public sealed class MoveWrite(
    SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, EntityRef target, EntityId project, EntityId? parent, bool withDescendants)
    : LocalWrite<bool>(environment, runTime)
{
    private readonly List<EntityId> _descendants = [];

    /// <summary>
    /// The target, in the scope of its move, and the project it moves into, a purge reference of the
    /// write (X-2). Its descendants are pages this site holds, and a page held is not purged.
    /// </summary>
    protected override Task<IReadOnlyList<EntityRef>> PurgeChecked(ISiteReader reader, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<EntityRef>>([target, new EntityRef(EntityKind.Project, project)]);

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (await reader.Find<ProjectRow>(project, cancellationToken) is null || await SiteSees.ProjectDeleted(reader, project, cancellationToken))
        {
            return WriteRefusal.Invalid;
        }

        if (target.Kind == EntityKind.Document)
        {
            var document = await reader.Find<DocumentRow>(target.Id, cancellationToken);
            return document is null || parent is not null || await SiteSees.ProjectDeleted(reader, document.ProjectId, cancellationToken)
                ? WriteRefusal.Invalid
                : null;
        }

        var page = target.Kind == EntityKind.Page ? await reader.Find<PageRow>(target.Id, cancellationToken) : null;
        if (page is null
            || await SiteSees.ProjectDeleted(reader, page.ProjectId, cancellationToken)
            || (parent is { } id && (id == target.Id || (await reader.Find<PageRow>(id, cancellationToken))?.ProjectId != project)))
        {
            return WriteRefusal.Invalid;
        }

        if (withDescendants)
        {
            // The pages this site sees below the target: the projected tree of its project (P-2).
            var pages = await reader.PagesIn(page.ProjectId, cancellationToken);
            var tree = await reader.PagesProjected([.. pages.Select(p => p.Id)], cancellationToken);
            var seen = new HashSet<EntityId> { target.Id };
            var level = new List<EntityId> { target.Id };
            while (level.Count != 0)
            {
                var next = pages
                    .Where(p => tree.GetValueOrDefault(p.Id)?.ParentPageId is { } up && level.Contains(up) && seen.Add(p.Id))
                    .Select(p => p.Id)
                    .Order()
                    .ToList();
                _descendants.AddRange(next);
                level = next;
            }
        }

        return null;
    }

    protected override async Task<bool> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        var projectRef = new EntityRef(EntityKind.Project, project);
        var dependencies = parent is { } id ? new ValueSet<EntityRef>([projectRef, new EntityRef(EntityKind.Page, id)]) : new ValueSet<EntityRef>([projectRef]);
        var payload = new MovePayload(project, target.Kind == EntityKind.Page ? new FieldValue<EntityId?>(parent) : null);
        await writer.Record(target, OperationKind.Move, payload, actor, dependencies);
        foreach (var descendant in _descendants)
        {
            var entity = new EntityRef(EntityKind.Page, descendant);
            await writer.Record(entity, OperationKind.Move, new MovePayload(project, null), actor, new ValueSet<EntityRef>([projectRef]));
        }

        return true;
    }
}

/// <summary>
/// Adds a revision to a page (<c>AddRevision</c>), with the author's line about it, if any: its parent and
/// the revisions it merges from are revisions of the same page, any of them and not only the current one
/// (P-4), and are dependencies of the change with its owner (D-1, D-3). A save through the editor on a page
/// this site sees as deleted or delete-conflicted also writes its restore, in the same transaction (P-5); a
/// save through the API never does. Refused in a project this site sees as deleted (P-6).
/// </summary>
public sealed class AddRevisionWrite(
    SiteEnvironment environment,
    Func<RunningTime> runTime,
    EntityId actor,
    EntityRef page,
    EntityId parent,
    ValueSet<EntityId> mergedFrom,
    string markdown,
    string? summary,
    bool throughEditor = true)
    : LocalWrite<EntityRef>(environment, runTime)
{
    private bool _restores;

    protected override Task<IReadOnlyList<EntityRef>> PurgeChecked(ISiteReader reader, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<EntityRef>>([page]);

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (markdown is null
            || page.Kind != EntityKind.Page
            || await reader.Find<PageRow>(page.Id, cancellationToken) is not { } row
            || await SiteSees.ProjectDeleted(reader, row.ProjectId, cancellationToken))
        {
            return WriteRefusal.Invalid;
        }

        foreach (var revision in mergedFrom.Add(parent))
        {
            if ((await reader.Find<PageRevisionRow>(revision, cancellationToken))?.PageId != page.Id)
            {
                return WriteRefusal.Invalid;
            }
        }

        _restores = throughEditor && await SiteSees.DeletedOrConflicted(reader, page, cancellationToken);
        return null;
    }

    protected override async Task<EntityRef> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        var revision = await PageWrites.AddRevision(writer, actor, page, parent, mergedFrom, markdown, summary);
        if (_restores)
        {
            await writer.Record(page, OperationKind.Restore, new LivenessPayload(), actor);
        }

        return revision;
    }
}

/// <summary>
/// Adds a version to a document (<c>AddRevision</c>), with the uploader's line about it, if any: as
/// <see cref="AddRevisionWrite"/> does to a page. Its file name is its parent's when none is given.
/// </summary>
public sealed class AddVersionWrite(
    SiteEnvironment environment,
    Func<RunningTime> runTime,
    EntityId actor,
    EntityRef document,
    EntityId parent,
    ValueSet<EntityId> mergedFrom,
    string? fileName,
    FileUpload file,
    string? comment,
    bool throughEditor = true)
    : LocalWrite<EntityRef>(environment, runTime)
{
    private string _fileName = string.Empty;
    private bool _restores;

    protected override Task<IReadOnlyList<EntityRef>> PurgeChecked(ISiteReader reader, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<EntityRef>>([document]);

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (!Valid.File(file)
            || document.Kind != EntityKind.Document
            || await reader.Find<DocumentRow>(document.Id, cancellationToken) is not { } row
            || await SiteSees.ProjectDeleted(reader, row.ProjectId, cancellationToken))
        {
            return WriteRefusal.Invalid;
        }

        foreach (var version in mergedFrom.Add(parent))
        {
            var held = await reader.Find<DocumentVersionRow>(version, cancellationToken);
            if (held?.DocumentId != document.Id)
            {
                return WriteRefusal.Invalid;
            }

            if (version == parent)
            {
                // The parent may be a stub (X-6), which keeps no file name: the new version then
                // needs one of its own.
                if ((fileName ?? held.FileName) is not { } name)
                {
                    return WriteRefusal.Invalid;
                }

                _fileName = name;
            }
        }

        _restores = throughEditor && await SiteSees.DeletedOrConflicted(reader, document, cancellationToken);
        return null;
    }

    protected override async Task<EntityRef> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        var version = await PageWrites.AddVersion(writer, actor, document, parent, mergedFrom, _fileName, file, comment);
        if (_restores)
        {
            await writer.Record(document, OperationKind.Restore, new LivenessPayload(), actor);
        }

        return version;
    }
}

/// <summary>Creates a document with its first version, two changes in one transaction (X-9); refused in a project this site sees as deleted (P-6).</summary>
public sealed class CreateDocumentWrite(
    SiteEnvironment environment,
    Func<RunningTime> runTime,
    EntityId actor,
    EntityId project,
    string title,
    string fileName,
    FileUpload file,
    string folderPath,
    string? comment)
    : LocalWrite<(EntityRef Document, EntityRef Version)>(environment, runTime)
{
    /// <summary>The project the document is created in is a purge reference of the write (X-2).</summary>
    protected override Task<IReadOnlyList<EntityRef>> PurgeChecked(ISiteReader reader, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<EntityRef>>([new EntityRef(EntityKind.Project, project)]);

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken) =>
        await reader.Find<ProjectRow>(project, cancellationToken) is null || title is null || fileName is null || !Valid.File(file) || folderPath is null
            || await SiteSees.ProjectDeleted(reader, project, cancellationToken)
            ? WriteRefusal.Invalid
            : null;

    protected override async Task<(EntityRef Document, EntityRef Version)> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        var document = new EntityRef(EntityKind.Document, Environment.NewId());
        await writer.Record(
            document,
            OperationKind.Create,
            new DocumentPayload(project, folderPath, title),
            actor,
            new ValueSet<EntityRef>([new EntityRef(EntityKind.Project, project)]));
        var version = await PageWrites.AddVersion(writer, actor, document, null, ValueSet<EntityId>.Empty, fileName, file, comment);
        return (document, version);
    }
}

/// <summary>Writes document metadata registers (R-2); refused in a project this site sees as deleted (P-6).</summary>
public sealed class UpdateDocumentWrite(
    SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, EntityId document, FieldValue<string>? title, FieldValue<string>? folderPath)
    : LocalWrite<bool>(environment, runTime)
{
    protected override Task<IReadOnlyList<EntityRef>> PurgeChecked(ISiteReader reader, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<EntityRef>>([new EntityRef(EntityKind.Document, document)]);

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken) =>
        await reader.Find<DocumentRow>(document, cancellationToken) is not { } row || await SiteSees.ProjectDeleted(reader, row.ProjectId, cancellationToken)
            ? WriteRefusal.Invalid
            : null;

    protected override async Task<bool> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        // An update that sets no field changes nothing and writes nothing: it succeeds with no change
        // (decision 47).
        if (title is null && folderPath is null)
        {
            return true;
        }

        var entity = new EntityRef(EntityKind.Document, document);
        await writer.Record(entity, OperationKind.Update, new DocumentUpdatePayload(folderPath, title), actor);
        return true;
    }

    protected override bool ShouldCommit(StampedWriter writer) => writer.Logged.Count != 0;
}

/// <summary>
/// Attaches a file to a page; its bytes are named by their hash, which the change lists among its
/// blobs (K-5). Refused in a project this site sees as deleted (P-6).
/// </summary>
public sealed class AddAttachmentWrite(SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, EntityId page, string fileName, FileUpload file)
    : LocalWrite<EntityRef>(environment, runTime)
{
    protected override Task<IReadOnlyList<EntityRef>> PurgeChecked(ISiteReader reader, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<EntityRef>>([new EntityRef(EntityKind.Page, page)]);

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken) =>
        await reader.Find<PageRow>(page, cancellationToken) is not { } row || fileName is null || !Valid.File(file)
            || await SiteSees.ProjectDeleted(reader, row.ProjectId, cancellationToken)
            ? WriteRefusal.Invalid
            : null;

    protected override async Task<EntityRef> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        var attachment = new EntityRef(EntityKind.Attachment, Environment.NewId());
        var pageRef = new EntityRef(EntityKind.Page, page);
        await writer.Record(
            attachment,
            OperationKind.Create,
            new AttachmentPayload(page, file.Hash, fileName, file.TypeOrUnknown, file.SizeBytes),
            actor,
            new ValueSet<EntityRef>([pageRef]),
            blobHashes: new ValueSet<ContentHash>([file.Hash]),
            belongsTo: [pageRef]);
        return attachment;
    }
}

/// <summary>
/// Creates a label, its identifier derived from its normalised name (N-2). A label this site holds
/// already is not created again: the write returns it and logs nothing.
/// </summary>
public sealed class CreateLabelWrite(SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, string name)
    : LocalWrite<EntityRef>(environment, runTime)
{
    private bool _exists;

    private EntityRef Label => new(EntityKind.Label, DerivedIds.Label(name));

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (name is null || DerivedIds.NormalisedLabel(name).Length == 0)
        {
            return WriteRefusal.Invalid;
        }

        _exists = await reader.Find<LabelRow>(Label.Id, cancellationToken) is not null;
        return null;
    }

    protected override async Task<EntityRef> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        if (!_exists)
        {
            await writer.Record(Label, OperationKind.Create, new LabelPayload(DerivedIds.NormalisedLabel(name)), actor);
        }

        return Label;
    }

    protected override bool ShouldCommit(StampedWriter writer) => !_exists;
}

/// <summary>The revision and version changes the content writes share.</summary>
internal static class PageWrites
{
    public static async Task<EntityRef> AddRevision(
        StampedWriter writer, EntityId actor, EntityRef page, EntityId? parent, ValueSet<EntityId> mergedFrom, string text, string? summary)
    {
        var revision = new EntityRef(EntityKind.PageRevision, writer.Environment.NewId());
        await writer.Record(
            revision,
            OperationKind.AddRevision,
            new RevisionPayload(text, Valid.Line(summary)),
            actor,
            GraphDependencies(page, EntityKind.PageRevision, parent, mergedFrom),
            new RevisionGraphFields(page, parent, mergedFrom));
        return revision;
    }

    public static async Task<EntityRef> AddVersion(
        StampedWriter writer, EntityId actor, EntityRef document, EntityId? parent, ValueSet<EntityId> mergedFrom, string fileName, FileUpload file, string? comment)
    {
        var version = new EntityRef(EntityKind.DocumentVersion, writer.Environment.NewId());
        await writer.Record(
            version,
            OperationKind.AddRevision,
            new VersionPayload(file.Hash, fileName, file.TypeOrUnknown, file.SizeBytes, Valid.Line(comment)),
            actor,
            GraphDependencies(document, EntityKind.DocumentVersion, parent, mergedFrom),
            new RevisionGraphFields(document, parent, mergedFrom),
            new ValueSet<ContentHash>([file.Hash]));
        return version;
    }

    /// <summary>The owner, the parent and the merged-from revisions: the graph a revision needs whole (D-3).</summary>
    private static ValueSet<EntityRef> GraphDependencies(EntityRef owner, EntityKind kind, EntityId? parent, ValueSet<EntityId> mergedFrom) =>
        new([owner, .. (parent is { } p ? mergedFrom.Add(p) : mergedFrom).Select(r => new EntityRef(kind, r))]);
}
