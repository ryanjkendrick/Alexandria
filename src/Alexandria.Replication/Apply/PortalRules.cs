using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;
using static Alexandria.Replication.Apply.Rule;

namespace Alexandria.Replication.Apply;

/// <summary>
/// The rules of projects and their memberships, pages, revisions, documents, versions,
/// attachments, labels and label assignments. Deletes and restores arrive with package P0-12.
/// </summary>
internal static class PortalRules
{
    public static IEnumerable<ChangeRule> All() =>
    [
        Of<ProjectPayload>(EntityKind.Project, OperationKind.Create, ScopeRow.Project, CreateProject),
        Of<ProjectUpdatePayload>(EntityKind.Project, OperationKind.Update, ScopeRow.Project, UpdateProject),
        Relation<ProjectMembershipRow, ProjectMembershipPayload>(
            EntityKind.ProjectMembership,
            ScopeRow.ProjectMembershipOrPolicy,
            p => p.Created,
            (c, p) => new ProjectMembershipRow
            {
                Id = c.EntityId,
                ProjectId = p.ProjectId,
                PrincipalId = p.PrincipalId,
                Role = p.Role,
                UpdatedHlc = c.Hlc,
                OriginHlc = c.Hlc,
                Origin = c.Coordinates,
            },
            r => r.UpdatedHlc,
            (held, written) => held with { Role = written.Role, UpdatedHlc = written.UpdatedHlc },
            (held, written) => held with { Origin = written.Origin, OriginHlc = written.OriginHlc }),
        Of<PagePayload>(EntityKind.Page, OperationKind.Create, ScopeRow.PageOrDocument, CreatePage),
        Of<PageUpdatePayload>(EntityKind.Page, OperationKind.Update, ScopeRow.PageOrDocument, UpdatePage),
        Of<MovePayload>(EntityKind.Page, OperationKind.Move, ScopeRow.PageOrDocument, MovePage),
        Of<RevisionPayload>(EntityKind.PageRevision, OperationKind.AddRevision, ScopeRow.RevisionOrVersion, AddPageRevision),
        Of<DocumentPayload>(EntityKind.Document, OperationKind.Create, ScopeRow.PageOrDocument, CreateDocument),
        Of<DocumentUpdatePayload>(EntityKind.Document, OperationKind.Update, ScopeRow.PageOrDocument, UpdateDocument),
        Of<MovePayload>(EntityKind.Document, OperationKind.Move, ScopeRow.PageOrDocument, MoveDocument),
        Of<VersionPayload>(EntityKind.DocumentVersion, OperationKind.AddRevision, ScopeRow.RevisionOrVersion, AddDocumentVersion),
        Of<AttachmentPayload>(EntityKind.Attachment, OperationKind.Create, ScopeRow.Attachment, CreateAttachment),
        Of<LabelPayload>(EntityKind.Label, OperationKind.Create, ScopeRow.Empty, CreateLabel),
        Relation<LabelAssignmentRow, LabelAssignmentPayload>(
            EntityKind.LabelAssignment,
            ScopeRow.LabelAssignment,
            p => p.Created,
            (c, p) => new LabelAssignmentRow
            {
                Id = c.EntityId,
                LabelId = p.LabelId,
                Target = p.Target,
                IsAssigned = p.IsAssigned,
                UpdatedHlc = c.Hlc,
                OriginHlc = c.Hlc,
                Origin = c.Coordinates,
            },
            r => r.UpdatedHlc,
            (held, written) => held with { IsAssigned = written.IsAssigned, UpdatedHlc = written.UpdatedHlc },
            (held, written) => held with { Origin = written.Origin, OriginHlc = written.OriginHlc }),
    ];

    private static Task<ChangeDisposition> CreateProject(ApplyContext context, ChangeEnvelope change)
    {
        var p = Payload<ProjectPayload>(change);
        return RowRules.CreateOnce(context, change.EntityId, change, () => new ProjectRow
        {
            Id = change.EntityId,
            RequestedKey = p.RequestedKey,
            Name = p.Name,
            Description = p.Description,
            Visibility = p.Visibility,
            IsArchived = p.IsArchived,
            FieldHlcs = IdentityRules.Clocks(
                change.Hlc,
                nameof(ProjectRow.RequestedKey),
                nameof(ProjectRow.Name),
                nameof(ProjectRow.Description),
                nameof(ProjectRow.Visibility),
                nameof(ProjectRow.IsArchived)),
            UpdatedHlc = change.Hlc,
            Origin = change.Coordinates,
        });
    }

    private static Task<ChangeDisposition> UpdateProject(ApplyContext context, ChangeEnvelope change)
    {
        var p = Payload<ProjectUpdatePayload>(change);
        return RowRules.Update<ProjectRow>(context, change.EntityId, change, held =>
        {
            var m = new FieldMerge(held.FieldHlcs, change.Hlc);
            var row = held with
            {
                RequestedKey = RowRules.Take(m, nameof(ProjectRow.RequestedKey), p.RequestedKey, held.RequestedKey),
                Name = RowRules.Take(m, nameof(ProjectRow.Name), p.Name, held.Name),
                Description = RowRules.Take(m, nameof(ProjectRow.Description), p.Description, held.Description),
                Visibility = RowRules.Take(m, nameof(ProjectRow.Visibility), p.Visibility, held.Visibility),
                IsArchived = RowRules.Take(m, nameof(ProjectRow.IsArchived), p.IsArchived, held.IsArchived),
            };
            return (row with { FieldHlcs = m.FieldHlcs, UpdatedHlc = m.Highest }, m.HeldThisWrite);
        });
    }

    /// <summary>A page, with the coordinates of its creation as those of the write its project register holds (N-3).</summary>
    private static Task<ChangeDisposition> CreatePage(ApplyContext context, ChangeEnvelope change)
    {
        var p = Payload<PagePayload>(change);
        return RowRules.CreateOnce(context, change.EntityId, change, () => new PageRow
        {
            Id = change.EntityId,
            ProjectId = p.ProjectId,
            ProjectIdOrigin = change.Coordinates,
            RequestedParentId = p.RequestedParentId,
            Title = p.Title,
            Position = p.Position,
            FieldHlcs = IdentityRules.Clocks(
                change.Hlc, nameof(PageRow.ProjectId), nameof(PageRow.RequestedParentId), nameof(PageRow.Title), nameof(PageRow.Position)),
            UpdatedHlc = change.Hlc,
            Origin = change.Coordinates,
        });
    }

    private static Task<ChangeDisposition> UpdatePage(ApplyContext context, ChangeEnvelope change)
    {
        var p = Payload<PageUpdatePayload>(change);
        return RowRules.Update<PageRow>(context, change.EntityId, change, held =>
        {
            var m = new FieldMerge(held.FieldHlcs, change.Hlc);
            var row = held with
            {
                Title = RowRules.Take(m, nameof(PageRow.Title), p.Title, held.Title),
                Position = RowRules.Take(m, nameof(PageRow.Position), p.Position, held.Position),
                RequestedParentId = RowRules.Take(m, nameof(PageRow.RequestedParentId), p.RequestedParentId, held.RequestedParentId),
            };
            return (row with { FieldHlcs = m.FieldHlcs, UpdatedHlc = m.Highest }, m.HeldThisWrite);
        });
    }

    /// <summary>
    /// A move of a page into a project: its <c>ProjectId</c> register, which records the move's
    /// coordinates while it holds the move (N-3), and its requested parent.
    /// </summary>
    private static Task<ChangeDisposition> MovePage(ApplyContext context, ChangeEnvelope change)
    {
        var p = Payload<MovePayload>(change);
        return RowRules.Update<PageRow>(context, change.EntityId, change, held =>
        {
            var m = new FieldMerge(held.FieldHlcs, change.Hlc);
            var moves = m.Takes(nameof(PageRow.ProjectId));
            var row = held with
            {
                ProjectId = moves ? p.ProjectId : held.ProjectId,
                ProjectIdOrigin = moves ? change.Coordinates : held.ProjectIdOrigin,
                RequestedParentId = RowRules.Take(m, nameof(PageRow.RequestedParentId), p.RequestedParentId, held.RequestedParentId),
            };
            return (row with { FieldHlcs = m.FieldHlcs, UpdatedHlc = m.Highest }, m.HeldThisWrite);
        });
    }

    /// <summary>A page revision: immutable history (R-5), its page and edges from the envelope's graph fields (D-3).</summary>
    private static Task<ChangeDisposition> AddPageRevision(ApplyContext context, ChangeEnvelope change)
    {
        var p = Payload<RevisionPayload>(change);
        var graph = change.RevisionGraph!;
        return RowRules.CreateOnce(context, change.EntityId, change, () => new PageRevisionRow
        {
            Id = change.EntityId,
            PageId = graph.Owner.Id,
            ParentRevisionId = graph.Parent,
            MergedFromRevisionIds = graph.MergedFrom,
            AuthorId = change.ActorId,
            CreatedAt = change.CreatedAt,
            Hlc = change.Hlc,
            Markdown = p.Markdown,
            Origin = change.Coordinates,
        });
    }

    private static Task<ChangeDisposition> CreateDocument(ApplyContext context, ChangeEnvelope change)
    {
        var p = Payload<DocumentPayload>(change);
        return RowRules.CreateOnce(context, change.EntityId, change, () => new DocumentRow
        {
            Id = change.EntityId,
            ProjectId = p.ProjectId,
            ProjectIdOrigin = change.Coordinates,
            FolderPath = p.FolderPath,
            Title = p.Title,
            FieldHlcs = IdentityRules.Clocks(change.Hlc, nameof(DocumentRow.ProjectId), nameof(DocumentRow.FolderPath), nameof(DocumentRow.Title)),
            UpdatedHlc = change.Hlc,
            Origin = change.Coordinates,
        });
    }

    private static Task<ChangeDisposition> UpdateDocument(ApplyContext context, ChangeEnvelope change)
    {
        var p = Payload<DocumentUpdatePayload>(change);
        return RowRules.Update<DocumentRow>(context, change.EntityId, change, held =>
        {
            var m = new FieldMerge(held.FieldHlcs, change.Hlc);
            var row = held with
            {
                FolderPath = RowRules.Take(m, nameof(DocumentRow.FolderPath), p.FolderPath, held.FolderPath),
                Title = RowRules.Take(m, nameof(DocumentRow.Title), p.Title, held.Title),
            };
            return (row with { FieldHlcs = m.FieldHlcs, UpdatedHlc = m.Highest }, m.HeldThisWrite);
        });
    }

    private static Task<ChangeDisposition> MoveDocument(ApplyContext context, ChangeEnvelope change)
    {
        var p = Payload<MovePayload>(change);
        return RowRules.Update<DocumentRow>(context, change.EntityId, change, held =>
        {
            var m = new FieldMerge(held.FieldHlcs, change.Hlc);
            var moves = m.Takes(nameof(DocumentRow.ProjectId));
            var row = held with
            {
                ProjectId = moves ? p.ProjectId : held.ProjectId,
                ProjectIdOrigin = moves ? change.Coordinates : held.ProjectIdOrigin,
            };
            return (row with { FieldHlcs = m.FieldHlcs, UpdatedHlc = m.Highest }, m.HeldThisWrite);
        });
    }

    private static Task<ChangeDisposition> AddDocumentVersion(ApplyContext context, ChangeEnvelope change)
    {
        var p = Payload<VersionPayload>(change);
        var graph = change.RevisionGraph!;
        return RowRules.CreateOnce(context, change.EntityId, change, () => new DocumentVersionRow
        {
            Id = change.EntityId,
            DocumentId = graph.Owner.Id,
            ParentVersionId = graph.Parent,
            MergedFromVersionIds = graph.MergedFrom,
            BlobHash = p.BlobHash,
            FileName = p.FileName,
            MediaType = p.MediaType,
            SizeBytes = p.SizeBytes,
            UploaderId = change.ActorId,
            CreatedAt = change.CreatedAt,
            Hlc = change.Hlc,
            Origin = change.Coordinates,
        });
    }

    private static Task<ChangeDisposition> CreateAttachment(ApplyContext context, ChangeEnvelope change)
    {
        var p = Payload<AttachmentPayload>(change);
        return RowRules.CreateOnce(context, change.EntityId, change, () => new AttachmentRow
        {
            Id = change.EntityId,
            PageId = p.PageId,
            BlobHash = p.BlobHash,
            FileName = p.FileName,
            MediaType = p.MediaType,
            Origin = change.Coordinates,
        });
    }

    /// <summary>A label, derived from its normalised name (N-2): it has no register, only its coordinates to contest.</summary>
    private static Task<ChangeDisposition> CreateLabel(ApplyContext context, ChangeEnvelope change)
    {
        var p = Payload<LabelPayload>(change);
        var row = new LabelRow { Id = change.EntityId, Name = p.Name, OriginHlc = change.Hlc, Origin = change.Coordinates };
        return RowRules.CreateContested(
            context,
            change.EntityId,
            change,
            row,
            (held, _) => (held, false),
            (held, written) => held with { Name = written.Name, Origin = written.Origin, OriginHlc = written.OriginHlc });
    }
}
