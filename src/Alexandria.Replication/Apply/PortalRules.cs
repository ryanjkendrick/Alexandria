using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;
using static Alexandria.Replication.Apply.Rule;

namespace Alexandria.Replication.Apply;

/// <summary>
/// The rules of projects and their memberships, pages, revisions, documents, versions,
/// attachments, labels and label assignments, with their deletes and restores. A delete adds its
/// record to a grow-only set (R-4) as its payload states it: what the deleting site could see is
/// decided there, by the handler, and never recomputed here from what this site projects (P-1).
/// </summary>
internal static class PortalRules
{
    public static IEnumerable<ChangeRule> All() =>
    [
        Of<ProjectPayload>(EntityKind.Project, OperationKind.Create, ScopeRow.Project, CreateProject),
        Of<ProjectUpdatePayload>(EntityKind.Project, OperationKind.Update, ScopeRow.Project, UpdateProject),
        Of<ProjectDeletePayload>(EntityKind.Project, OperationKind.Delete, ScopeRow.Project, DeleteProject),
        Of<LivenessPayload>(EntityKind.Project, OperationKind.Restore, ScopeRow.Project, (c, ch) => Restore<ProjectRow>(c, ch, p => p.RestoreHlc, (p, h) => p with { RestoreHlc = h })),
        Of<ContentDeletePayload>(EntityKind.Page, OperationKind.Delete, ScopeRow.PageOrDocument, (c, ch) => DeleteContent<PageRow>(c, ch, p => p.Deletes, (p, d) => p with { Deletes = d })),
        Of<LivenessPayload>(EntityKind.Page, OperationKind.Restore, ScopeRow.PageOrDocument, (c, ch) => Restore<PageRow>(c, ch, p => p.RestoreHlc, (p, h) => p with { RestoreHlc = h })),
        Of<ContentDeletePayload>(EntityKind.Document, OperationKind.Delete, ScopeRow.PageOrDocument, (c, ch) => DeleteContent<DocumentRow>(c, ch, d => d.Deletes, (d, s) => d with { Deletes = s })),
        Of<LivenessPayload>(EntityKind.Document, OperationKind.Restore, ScopeRow.PageOrDocument, (c, ch) => Restore<DocumentRow>(c, ch, d => d.RestoreHlc, (d, h) => d with { RestoreHlc = h })),
        Of<LivenessPayload>(EntityKind.Attachment, OperationKind.Delete, ScopeRow.Attachment, DeleteAttachment),
        Of<LivenessPayload>(EntityKind.Attachment, OperationKind.Restore, ScopeRow.Attachment, (c, ch) => Restore<AttachmentRow>(c, ch, a => a.RestoreHlc, (a, h) => a with { RestoreHlc = h })),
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

    private static Task<ChangeDisposition> CreateProject(IRuleContext context, ChangeEnvelope change)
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

    private static Task<ChangeDisposition> UpdateProject(IRuleContext context, ChangeEnvelope change)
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
    private static Task<ChangeDisposition> CreatePage(IRuleContext context, ChangeEnvelope change)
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

    private static Task<ChangeDisposition> UpdatePage(IRuleContext context, ChangeEnvelope change)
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
    private static Task<ChangeDisposition> MovePage(IRuleContext context, ChangeEnvelope change)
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
    private static Task<ChangeDisposition> AddPageRevision(IRuleContext context, ChangeEnvelope change)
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
            Summary = p.Summary,
            Origin = change.Coordinates,
        });
    }

    private static Task<ChangeDisposition> CreateDocument(IRuleContext context, ChangeEnvelope change)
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

    private static Task<ChangeDisposition> UpdateDocument(IRuleContext context, ChangeEnvelope change)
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

    private static Task<ChangeDisposition> MoveDocument(IRuleContext context, ChangeEnvelope change)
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

    private static Task<ChangeDisposition> AddDocumentVersion(IRuleContext context, ChangeEnvelope change)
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
            Comment = p.Comment,
            UploaderId = change.ActorId,
            CreatedAt = change.CreatedAt,
            Hlc = change.Hlc,
            Origin = change.Coordinates,
        });
    }

    private static Task<ChangeDisposition> CreateAttachment(IRuleContext context, ChangeEnvelope change)
    {
        var p = Payload<AttachmentPayload>(change);
        return RowRules.CreateOnce(context, change.EntityId, change, () => new AttachmentRow
        {
            Id = change.EntityId,
            PageId = p.PageId,
            BlobHash = p.BlobHash,
            FileName = p.FileName,
            MediaType = p.MediaType,
            SizeBytes = p.SizeBytes,
            Origin = change.Coordinates,
        });
    }

    /// <summary>
    /// A delete of a page or document (P-5): its record, with the heads its payload names, the
    /// change's HLC and coordinates and its origin's creation time, joins the grow-only set (R-4).
    /// The record of this change already in the set is this change arriving again.
    /// </summary>
    private static async Task<ChangeDisposition> DeleteContent<T>(
        IRuleContext context, ChangeEnvelope change, Func<T, ValueSet<ContentDeleteRecord>> deletes, Func<T, ValueSet<ContentDeleteRecord>, T> with)
        where T : ReplicatedRow
    {
        var p = Payload<ContentDeletePayload>(change);
        var record = new ContentDeleteRecord(change.Hlc, p.DeletedHeads, change.Coordinates, change.CreatedAt);
        var disposition = await RowRules.Update<T>(context, change.EntityId, change, held =>
            deletes(held).Any(d => d.Origin == change.Coordinates) ? (held, true) : (with(held, deletes(held).Add(record)), false));
        await StoredRecord(context, change);
        return disposition;
    }

    /// <summary>A delete of a project (P-6): its record, with the watermarks and the coordinates its payload names, joins the set (R-4).</summary>
    private static async Task<ChangeDisposition> DeleteProject(IRuleContext context, ChangeEnvelope change)
    {
        var p = Payload<ProjectDeletePayload>(change);
        var record = new ProjectDeleteRecord(change.Hlc, p.ObservedWatermarks, p.ObservedAbove, change.Coordinates, change.CreatedAt);
        var disposition = await RowRules.Update<ProjectRow>(context, change.EntityId, change, held =>
            held.Deletes.Any(d => d.Origin == change.Coordinates) ? (held, true) : (held with { Deletes = held.Deletes.Add(record) }, false));
        await StoredRecord(context, change);
        return disposition;
    }

    /// <summary>
    /// K-2: this site keeps when it first stored the delete record, apart from the change row, so
    /// that the record's age is measured on both clocks once that row is pruned (K-1). A record held
    /// already, from this change applied before or from a seed, keeps its receipt.
    /// </summary>
    private static Task StoredRecord(IRuleContext context, ChangeEnvelope change) =>
        context.Received(ReceiptKind.DeleteRecord, ReceiptKeys.Delete(change.Entity, change.Coordinates));

    /// <summary>
    /// A restore (P-5, P-6, P-7): the restore register takes the change's HLC when it is higher than
    /// the one it holds, so it keeps its maximum (R-1). Only a restore writes it.
    /// </summary>
    private static Task<ChangeDisposition> Restore<T>(IRuleContext context, ChangeEnvelope change, Func<T, Hlc?> restore, Func<T, Hlc, T> with)
        where T : ReplicatedRow
    {
        _ = Payload<LivenessPayload>(change);
        return RowRules.Update<T>(context, change.EntityId, change, held => restore(held) switch
        {
            { } holding when holding == change.Hlc => (held, true),
            { } holding when holding > change.Hlc => (held, false),
            _ => (with(held, change.Hlc), false),
        });
    }

    /// <summary>
    /// A delete of an attachment (P-7): its register takes the change's HLC, coordinates and creation
    /// time when the HLC is higher than the one it holds, so it keeps its maximum (R-1).
    /// </summary>
    private static Task<ChangeDisposition> DeleteAttachment(IRuleContext context, ChangeEnvelope change)
    {
        _ = Payload<LivenessPayload>(change);
        return RowRules.Update<AttachmentRow>(context, change.EntityId, change, held => held.DeletedHlc switch
        {
            { } holding when holding == change.Hlc => (held, true),
            { } holding when holding > change.Hlc => (held, false),
            _ => (held with { DeletedHlc = change.Hlc, DeletedOrigin = change.Coordinates, DeletedCreatedAt = change.CreatedAt }, false),
        });
    }

    /// <summary>A label, derived from its normalised name (N-2): it has no register, only its coordinates to contest.</summary>
    private static Task<ChangeDisposition> CreateLabel(IRuleContext context, ChangeEnvelope change)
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
