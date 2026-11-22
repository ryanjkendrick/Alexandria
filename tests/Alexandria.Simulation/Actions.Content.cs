namespace Alexandria.Simulation;

/// <summary>An action the world can perform. Actions are values.</summary>
public abstract record SimulationAction;

/// <summary>An action whose outcome is a <typeparamref name="TResult"/>.</summary>
public abstract record SimulationAction<TResult> : SimulationAction;

/// <summary>
/// A local write at one site instance, as one principal, through the product's own handlers. It
/// commits, writing its changes to the log, or is refused (X-2, T-5, I-8, I-9, K-4), which is an
/// outcome and not an error. Permissions are checked at the origin as the product checks them.
/// </summary>
public abstract record SiteWrite<TResult>(SiteRef Site, EntityRef Actor) : SimulationAction<WriteOutcome<TResult>>;

// ---- Projects, pages, documents, revisions, attachments, labels -----------------------------

/// <summary>Creates a project with a requested key (P-3). The result is the project.</summary>
public sealed record CreateProject(SiteRef Site, EntityRef Actor, string RequestedKey, string Name)
    : SiteWrite<EntityRef>(Site, Actor);

/// <summary>Writes project registers. A rename of the key writes <c>RequestedKey</c> (P-3).</summary>
public sealed record UpdateProject(SiteRef Site, EntityRef Actor, EntityRef Project) : SiteWrite<Done>(Site, Actor)
{
    public Edit<string> RequestedKey { get; init; }

    public Edit<string> Name { get; init; }

    public Edit<ProjectVisibility> Visibility { get; init; }

    public Edit<bool> IsArchived { get; init; }
}

/// <summary>Creates a page with its first revision. A null requested parent is the project's root.</summary>
public sealed record CreatePage(SiteRef Site, EntityRef Actor, EntityRef Project, string Title, string Text)
    : SiteWrite<PageCreated>(Site, Actor)
{
    public EntityRef? RequestedParent { get; init; }

    public string? Position { get; init; }
}

/// <summary>
/// Writes page registers with their per-field HLCs (R-2): title, position (a drag-reorder) and
/// requested parent (a re-parent within the project; null is the root). A cross-project move is
/// <see cref="Move"/>.
/// </summary>
public sealed record UpdatePage(SiteRef Site, EntityRef Actor, EntityRef Page) : SiteWrite<Done>(Site, Actor)
{
    public Edit<string> Title { get; init; }

    public Edit<string> Position { get; init; }

    public Edit<EntityRef?> RequestedParent { get; init; }
}

/// <summary>Creates a document with its first version, whose bytes are <paramref name="Content"/>.</summary>
public sealed record CreateDocument(
    SiteRef Site, EntityRef Actor, EntityRef Project, string Title, string FileName, string Content)
    : SiteWrite<DocumentCreated>(Site, Actor)
{
    public string FolderPath { get; init; } = "/";
}

/// <summary>Writes document metadata registers (R-2).</summary>
public sealed record UpdateDocument(SiteRef Site, EntityRef Actor, EntityRef Document) : SiteWrite<Done>(Site, Actor)
{
    public Edit<string> Title { get; init; }

    public Edit<string> FolderPath { get; init; }
}

/// <summary>
/// Moves a page or document into a project: writes its <c>ProjectId</c> register, whose change's
/// coordinates become its membership coordinates (N-3, P-6). For a page, also writes its requested
/// parent (null is the root). The project is a purge reference of the write (X-2).
/// </summary>
public sealed record Move(SiteRef Site, EntityRef Actor, EntityRef Target, EntityRef Project)
    : SiteWrite<Done>(Site, Actor)
{
    public EntityRef? RequestedParent { get; init; }
}

/// <summary>
/// Adds a revision to a page or a version to a document (<c>AddRevision</c>). <paramref name="Parent"/>
/// is its parent; <see cref="MergedFrom"/> makes it a merge revision (P-4). A save
/// <see cref="ThroughEditor"/> on an entity the user can see is deleted or delete-conflicted also
/// writes <c>RestoreHlc</c> in the same transaction (P-5); a save that is not through the editor
/// does not. For a document, <paramref name="Content"/> is the version's bytes.
/// </summary>
public sealed record AddRevision(SiteRef Site, EntityRef Actor, EntityRef Target, EntityRef Parent, string Content)
    : SiteWrite<EntityRef>(Site, Actor)
{
    public ValueList<EntityRef> MergedFrom { get; init; } = ValueList<EntityRef>.Empty;

    public bool ThroughEditor { get; init; } = true;

    /// <summary>For a document version: its file name.</summary>
    public string? FileName { get; init; }
}

/// <summary>Attaches a file to a page.</summary>
public sealed record AddAttachment(SiteRef Site, EntityRef Actor, EntityRef Page, string FileName, string Content)
    : SiteWrite<EntityRef>(Site, Actor);

/// <summary>
/// Deletes a project, page, document or attachment. For a page or document it records the heads
/// this site sees (P-5); for a project, this site's applied watermarks and the live content it
/// holds above them (P-6), so a second delete of a project is the confirming delete; for an
/// attachment it writes <c>DeletedHlc</c> (P-7).
/// </summary>
public sealed record Delete(SiteRef Site, EntityRef Actor, EntityRef Target) : SiteWrite<Done>(Site, Actor);

/// <summary>
/// Restores a project, page, document or attachment: writes <c>RestoreHlc</c>. The banner's keep
/// action is this same write (P-5).
/// </summary>
public sealed record Restore(SiteRef Site, EntityRef Actor, EntityRef Target) : SiteWrite<Done>(Site, Actor);

/// <summary>Creates a label; its identifier is derived from the normalised name (N-2).</summary>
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
