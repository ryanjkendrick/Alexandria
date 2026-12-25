namespace Alexandria.Simulation;

/// <summary>An action the world can perform. Actions are values.</summary>
public abstract record SimulationAction;

/// <summary>An action whose outcome is a <typeparamref name="TResult"/>.</summary>
public abstract record SimulationAction<TResult> : SimulationAction;

/// <summary>
/// A local write at one instance, as one principal, through the product's own handlers, in one
/// transaction unless it says otherwise, so every change it logs carries one HLC (ruling N10). It
/// commits or is refused, and a refusal is an outcome, not an error (X-2); when several refusals
/// apply, <see cref="Refusal"/> says which is given (finding H3). Each action's summary ends with
/// "Logs:", the changes it writes in order, as <c>EntityType.Operation</c>.
/// </summary>
public abstract record SiteWrite<TResult>(SiteRef Site, EntityRef Actor) : SimulationAction<WriteOutcome<TResult>>;

// ---- Projects, pages, documents, revisions, attachments, labels -----------------------------

/// <summary>
/// Creates a project with a requested key (P-3). The result is the project.
/// Logs: <c>Project.Create</c>.
/// </summary>
public sealed record CreateProject(SiteRef Site, EntityRef Actor, string RequestedKey, string Name)
    : SiteWrite<EntityRef>(Site, Actor);

/// <summary>
/// Writes project registers, each with its own HLC. A rename of the key writes <c>RequestedKey</c> (P-3).
/// Logs: <c>Project.Update</c>.
/// </summary>
public sealed record UpdateProject(SiteRef Site, EntityRef Actor, EntityRef Project) : SiteWrite<Done>(Site, Actor)
{
    public Edit<string> RequestedKey { get; init; }

    public Edit<string> Name { get; init; }

    public Edit<ProjectVisibility> Visibility { get; init; }

    public Edit<bool> IsArchived { get; init; }
}

/// <summary>
/// Creates a page with its first revision (ruling N2). A null requested parent is the project's
/// root. Refused as invalid in a project this site sees as deleted (ruling N11), and as purged in a
/// purged one (X-2). Refused as invalid, too, where the requested parent is a page this site holds
/// in another project (D-1, decision 78).
/// Logs: <c>Page.Create</c>, then <c>PageRevision.AddRevision</c>.
/// </summary>
public sealed record CreatePage(SiteRef Site, EntityRef Actor, EntityRef Project, string Title, string Text)
    : SiteWrite<PageCreated>(Site, Actor)
{
    public EntityRef? RequestedParent { get; init; }

    public string? Position { get; init; }
}

/// <summary>
/// Writes page registers with their per-field HLCs (R-2): title, position (a drag-reorder) and
/// requested parent (a re-parent within the project; null is the root). A cross-project move is
/// <see cref="Move"/>, and a requested parent this site holds in another project than the page's is
/// refused as invalid (D-1, decision 78).
/// Logs: <c>Page.Update</c>.
/// </summary>
public sealed record UpdatePage(SiteRef Site, EntityRef Actor, EntityRef Page) : SiteWrite<Done>(Site, Actor)
{
    public Edit<string> Title { get; init; }

    public Edit<string> Position { get; init; }

    public Edit<EntityRef?> RequestedParent { get; init; }
}

/// <summary>
/// Creates a document with its first version (ruling N2), whose bytes are <paramref name="Content"/>.
/// Refused as <see cref="CreatePage"/> is.
/// Logs: <c>Document.Create</c>, then <c>DocumentVersion.AddRevision</c>.
/// </summary>
public sealed record CreateDocument(
    SiteRef Site, EntityRef Actor, EntityRef Project, string Title, string FileName, string Content)
    : SiteWrite<DocumentCreated>(Site, Actor)
{
    public string FolderPath { get; init; } = "/";

    /// <summary>What the person wrote about the first version (<c>DocumentVersion.Comment</c>).</summary>
    public string? Comment { get; init; }

    /// <summary>The file's media type as its uploader's client gave it (decision 115). None, or one that is empty or only white space, gives <c>application/octet-stream</c>, whatever the file's name (decision 134); the form of one that is given is not judged.</summary>
    public string? MediaType { get; init; }
}

/// <summary>
/// Writes document metadata registers (R-2).
/// Logs: <c>Document.Update</c>.
/// </summary>
public sealed record UpdateDocument(SiteRef Site, EntityRef Actor, EntityRef Document) : SiteWrite<Done>(Site, Actor)
{
    public Edit<string> Title { get; init; }

    public Edit<string> FolderPath { get; init; }
}

/// <summary>
/// Moves a page or document into a project: writes its <c>ProjectId</c> register, whose write's
/// coordinates become its membership coordinates (N-3, P-6). For a page, also writes its requested
/// parent (null is the root) and, with <see cref="WithDescendants"/>, the <c>ProjectId</c> of every
/// descendant it sees, as the editor moves a subtree; descendants keep their parent registers. The
/// project is a purge reference (X-2); a project this site sees as deleted refuses it (ruling N11).
/// A requested parent this site holds in another project than the one moved to is refused as
/// invalid (D-1, decision 78).
/// Logs: <c>Page.Move</c> (or <c>Document.Move</c>), then one <c>Page.Move</c> per descendant in
/// tree order, all in one transaction with one HLC.
/// </summary>
public sealed record Move(SiteRef Site, EntityRef Actor, EntityRef Target, EntityRef Project)
    : SiteWrite<Done>(Site, Actor)
{
    public EntityRef? RequestedParent { get; init; }

    public bool WithDescendants { get; init; } = true;
}

/// <summary>
/// Adds a revision to a page or a version to a document (<c>AddRevision</c>). <paramref name="Parent"/>
/// is its parent; <see cref="MergedFrom"/> makes it a merge revision (P-4). A save
/// <see cref="ThroughEditor"/> on an entity the user can see is deleted or delete-conflicted also
/// writes <c>RestoreHlc</c> in the same transaction (P-5); a save that is not (the API) never does,
/// and on a deleted page leaves it delete-conflicted, as a replicated revision would (ruling Q3).
/// For a document, <paramref name="Content"/> is the version's bytes.
/// Logs: <c>PageRevision.AddRevision</c> (or <c>DocumentVersion.AddRevision</c>), then, when it
/// restores, <c>Page.Restore</c> (or <c>Document.Restore</c>).
/// </summary>
public sealed record AddRevision(SiteRef Site, EntityRef Actor, EntityRef Target, EntityRef Parent, string Content)
    : SiteWrite<EntityRef>(Site, Actor)
{
    public ValueList<EntityRef> MergedFrom { get; init; } = ValueList<EntityRef>.Empty;

    public bool ThroughEditor { get; init; } = true;

    /// <summary>For a document version: its file name.</summary>
    public string? FileName { get; init; }

    /// <summary>For a page revision: what the person wrote about it (<c>PageRevision.Summary</c>).</summary>
    public string? Summary { get; init; }

    /// <summary>For a document version: what the person wrote about it (<c>DocumentVersion.Comment</c>).</summary>
    public string? Comment { get; init; }

    /// <summary>For a document version: as <see cref="CreateDocument.MediaType"/>.</summary>
    public string? MediaType { get; init; }
}

/// <summary>
/// Attaches a file to a page.
/// Logs: <c>Attachment.Create</c>.
/// </summary>
public sealed record AddAttachment(SiteRef Site, EntityRef Actor, EntityRef Page, string FileName, string Content)
    : SiteWrite<EntityRef>(Site, Actor)
{
    /// <summary>As <see cref="CreateDocument.MediaType"/>.</summary>
    public string? MediaType { get; init; }
}

/// <summary>
/// Deletes a project, page, document or attachment. For a page or document it records the heads
/// this site sees (P-5); for a project, this site's applied watermarks and the live content it holds
/// above them (P-6), so a second delete of a project is the confirming delete; for an attachment it
/// writes <c>DeletedHlc</c> (P-7). Each record carries its coordinates and creation time. What a
/// delete records is what the deleting site can see, which is a projection (P-5, P-6), so the
/// handlers that delete need the projections.
/// Logs: <c>Project.Delete</c>, <c>Page.Delete</c>, <c>Document.Delete</c> or <c>Attachment.Delete</c>.
/// </summary>
public sealed record Delete(SiteRef Site, EntityRef Actor, EntityRef Target) : SiteWrite<Done>(Site, Actor);

/// <summary>
/// Restores a project, page, document or attachment: writes <c>RestoreHlc</c>. The banner's keep
/// action is this same write (P-5).
/// Logs: <c>Project.Restore</c>, <c>Page.Restore</c>, <c>Document.Restore</c> or <c>Attachment.Restore</c>.
/// </summary>
public sealed record Restore(SiteRef Site, EntityRef Actor, EntityRef Target) : SiteWrite<Done>(Site, Actor);

/// <summary>
/// Creates a label; its identifier is derived from the normalised name (N-2).
/// Logs: <c>Label.Create</c>, or nothing where the site already holds the label.
/// </summary>
public sealed record CreateLabel(SiteRef Site, EntityRef Actor, string Name) : SiteWrite<EntityRef>(Site, Actor);

/// <summary>A page and its first revision.</summary>
public sealed record PageCreated(EntityRef Page, EntityRef Revision);

/// <summary>A document and its first version.</summary>
public sealed record DocumentCreated(EntityRef Document, EntityRef Version);

public enum ProjectVisibility
{
    Private,
    Internal,
}
