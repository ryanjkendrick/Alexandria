using Alexandria.Core;
using Alexandria.Core.Projections;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;
using Alexandria.Replication.Projections;

namespace Alexandria.Replication.Sites;

// The deletes and restores of projects, pages, documents and attachments (P-5, P-6, P-7). A delete
// records what the deleting site can see when it is made, which is a projection: the effective
// heads of a page or document, the applied watermarks of the site and the live content of a project
// it holds above them. The handlers read those projections under the exclusion; the rules that
// apply the changes, here and at the peer, record what the payload says and read none (P-1).

/// <summary>
/// Deletes a project, page, document or attachment. For a page or document it records the effective
/// heads this site sees (P-5), which are the change's dependencies (D-1); for a project, this
/// site's applied watermark per origin incarnation (for its own stream the sequence of the delete's
/// own change, for an incarnation of its own that it has retired its applied watermark for that
/// stream) and the membership coordinates of the live content of the project it holds above them
/// (P-6), so that a delete of a project this site sees as deleted is the confirming delete, which is
/// never refused; for an attachment it writes its delete register (P-7). Every other delete in a
/// project this site sees as deleted is refused as invalid (P-6).
/// </summary>
public sealed class DeleteWrite(SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, EntityRef target)
    : LocalWrite<bool>(environment, runTime)
{
    private ValueSet<EntityId> _heads = ValueSet<EntityId>.Empty;
    private EntityId _page;

    protected override Task<IReadOnlyList<EntityRef>> PurgeChecked(ISiteReader reader, CancellationToken cancellationToken) =>
        ScopeOfExisting(reader, target, cancellationToken);

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (target.Kind == EntityKind.Project)
        {
            return await reader.Find<ProjectRow>(target.Id, cancellationToken) is null ? WriteRefusal.Invalid : null;
        }

        if (target.Kind == EntityKind.Page || target.Kind == EntityKind.Document)
        {
            if (await SiteSees.ProjectOf(reader, target, cancellationToken) is not { } project || await SiteSees.ProjectDeleted(reader, project, cancellationToken))
            {
                return WriteRefusal.Invalid;
            }

            _heads = await SiteSees.Heads(reader, target, cancellationToken);
            return null;
        }

        if (target.Kind == EntityKind.Attachment && await reader.Find<AttachmentRow>(target.Id, cancellationToken) is { } attachment)
        {
            _page = attachment.PageId;
            return await SiteSees.InDeletedProject(reader, target, cancellationToken) ? WriteRefusal.Invalid : null;
        }

        return WriteRefusal.Invalid;
    }

    protected override async Task<bool> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        if (target.Kind == EntityKind.Project)
        {
            await writer.Record(target, OperationKind.Delete, await ProjectRecord(writer, cancellationToken), actor);
        }
        else if (target.Kind == EntityKind.Attachment)
        {
            await writer.Record(target, OperationKind.Delete, new LivenessPayload(), actor, belongsTo: [new EntityRef(EntityKind.Page, _page)]);
        }
        else
        {
            var revisionKind = target.Kind == EntityKind.Page ? EntityKind.PageRevision : EntityKind.DocumentVersion;
            await writer.Record(
                target,
                OperationKind.Delete,
                new ContentDeletePayload(_heads),
                actor,
                new ValueSet<EntityRef>(_heads.Select(h => new EntityRef(revisionKind, h))));
        }

        return true;
    }

    /// <summary>
    /// What a project's delete records (P-6): the applied watermark of every stream this site keeps
    /// a cursor for, its own retired incarnations among them (I-7), and for its own stream the
    /// sequence the delete's change is about to take; then the membership coordinates of the
    /// project's live content, as this site sees it, that no watermark covers. A record names every
    /// incarnation the site keeps a cursor for, one at zero included: a record is one thing and has
    /// one form, though a watermark it does not name is zero (decision 61, the fuzzer's l53).
    /// </summary>
    private async Task<ProjectDeletePayload> ProjectRecord(StampedWriter writer, CancellationToken cancellationToken)
    {
        var own = writer.Stamp.Next;
        var watermarks = new Dictionary<OriginStream, Sequence> { [own.Stream] = own.Sequence };
        foreach (var cursor in await writer.Data.Cursors(cancellationToken))
        {
            if (cursor.Stream != own.Stream)
            {
                watermarks[cursor.Stream] = cursor.AppliedWatermark;
            }
        }

        var members = await IncrementalProjection.Members(writer.Data, target.Id, cancellationToken);
        var above = ProjectLiveness.LiveContent(members)
            .Where(c => c.Sequence > watermarks.GetValueOrDefault(c.Stream, Sequence.Zero));
        return new ProjectDeletePayload(new ValueMap<OriginStream, Sequence>(watermarks), new ValueSet<Coordinates>(above));
    }
}

/// <summary>
/// Restores a project, page, document or attachment: writes its restore register with the
/// transaction's HLC (P-5, P-6, P-7). The banner's keep action is this same write. A project's own
/// restore is never refused; the restore of anything in a project this site sees as deleted is
/// refused as invalid, since the project is restored first (P-6).
/// </summary>
public sealed class RestoreWrite(SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, EntityRef target)
    : LocalWrite<bool>(environment, runTime)
{
    private IReadOnlyList<EntityRef> _belongsTo = [];

    protected override Task<IReadOnlyList<EntityRef>> PurgeChecked(ISiteReader reader, CancellationToken cancellationToken) =>
        ScopeOfExisting(reader, target, cancellationToken);

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (target.Kind == EntityKind.Project)
        {
            return await reader.Find<ProjectRow>(target.Id, cancellationToken) is null ? WriteRefusal.Invalid : null;
        }

        if (target.Kind != EntityKind.Page && target.Kind != EntityKind.Document && target.Kind != EntityKind.Attachment)
        {
            return WriteRefusal.Invalid;
        }

        if (await SiteSees.ProjectOf(reader, target, cancellationToken) is not { } project || await SiteSees.ProjectDeleted(reader, project, cancellationToken))
        {
            return WriteRefusal.Invalid;
        }

        _belongsTo = target.Kind == EntityKind.Attachment && await reader.Find<AttachmentRow>(target.Id, cancellationToken) is { } attachment
            ? [new EntityRef(EntityKind.Page, attachment.PageId)]
            : [];
        return null;
    }

    protected override async Task<bool> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        await writer.Record(target, OperationKind.Restore, new LivenessPayload(), actor, belongsTo: _belongsTo);
        return true;
    }
}
