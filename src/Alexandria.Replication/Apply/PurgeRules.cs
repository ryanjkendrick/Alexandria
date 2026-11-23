using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;

namespace Alexandria.Replication.Apply;

/// <summary>
/// The rules of <c>Purge</c>, one per purgeable kind this build removes (X-1, X-5, X-6); a
/// conversation's purge is that of package P0-14. A purge is never a no-op and never a stub (X-2):
/// its scope is empty, so the purge check passes it, and it needs no row of its entity, which it may
/// reach before the entity arrives or after its rows are gone (X-6, D-3).
/// </summary>
internal static class PurgeRules
{
    public static IEnumerable<ChangeRule> All() =>
    [
        new PurgeRule(EntityKind.Project),
        new PurgeRule(EntityKind.Page),
        new PurgeRule(EntityKind.Document),
        new PurgeRule(EntityKind.PageRevision),
        new PurgeRule(EntityKind.DocumentVersion),
        new PurgeRule(EntityKind.Attachment),
    ];
}

/// <summary>
/// The rule of the purge of one kind of entity. Applied, it adds the entity to the purge set or
/// merges into the row the set holds for it (X-1), and removes what X-5 lists under the entity, each
/// removal recorded with the purge as its cause (K-3): a project's row, memberships, model policy and
/// policy entries; a page's row, revisions and their stub rows, attachments and label assignments; a
/// document's row, versions and label assignments; an attachment's row. A revision or version is
/// reduced to its stub row, or the stub row is created where the revision has not arrived, while its
/// page or document is not purged; and none is kept once it is (X-6). Every citation of the entity
/// keeps its row and loses its quoted text (X-5). Derived data arrives with package P0-15. What the
/// purge does to the log and the buffer is <see cref="PurgeLog"/>, in the same transaction.
/// </summary>
internal sealed class PurgeRule(EntityKind kind) : ChangeRule(kind, OperationKind.Purge, ScopeRow.Purge)
{
    public override IReadOnlyList<EntityKind> RemovesRowsOf { get; } = RemovedBy(kind);

    /// <summary>
    /// Whether the purge reads as a record of the purge set: its payload, and what X-1 asks of the
    /// row it makes (an expunge names its actor and reason, a retention purge is of a whole page,
    /// document or project). One that does not is a purge this build cannot apply, and it waits as
    /// unknown (D-9) rather than being applied in part.
    /// </summary>
    public override bool CanRead(ChangeEnvelope change)
    {
        try
        {
            _ = RecordOf(change);
            return true;
        }
        catch (Exception e) when (PayloadReader.IsReadError(e))
        {
            return false;
        }
    }

    /// <summary>A purge needs no row of its own entity: it is never buffered for it (X-6, D-3).</summary>
    public override bool IsCreation(ChangeEnvelope change) => true;

    public override async Task<ChangeDisposition> Apply(IRuleContext context, ChangeEnvelope change)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(change);
        var record = RecordOf(change);
        var held = await context.Find<PurgedEntityRow>(change.EntityId);
        ChangeDisposition disposition;
        if (held is null)
        {
            context.Add(PurgedEntityRow.From(record));
            context.Arrived.Add(change.Entity);
            disposition = ChangeDisposition.Applied;
        }
        else
        {
            var merged = PurgedEntityRow.From(PurgeRecord.Merge(held.ToRecord(), record));
            if (!merged.Equals(held))
            {
                context.Replace(merged);
            }

            disposition = ChangeDisposition.Merged;
        }

        // What the purge removes is removed whether it was applied or merged: once the entity is in
        // the set nothing writes to it again (X-2), so a merge finds nothing left, and the removal of
        // a set that is already empty is no write at all.
        await Remove(context, change);
        await BlankCitations(context, change.Entity);
        return disposition;
    }

    /// <summary>The purge as the record it adds to the purge set, before any merge (X-1).</summary>
    public static PurgeRecord RecordOf(ChangeEnvelope change)
    {
        var payload = PayloadReader.Read<PurgePayload>(change);
        var expunge = payload.Reason == PurgeReason.Expunge && change.ActorId is { } actor
            ? new ExpungeDetails(payload.ExpungeReason ?? string.Empty, actor, change.Hlc)
            : null;
        return new PurgeRecord(change.Entity, payload.Reason, change.Hlc, change.ActorId, change.Coordinates, change.PurgedRevision, expunge);
    }

    private static IReadOnlyList<EntityKind> RemovedBy(EntityKind kind) =>
        kind == EntityKind.Project ? [EntityKind.Project, EntityKind.ProjectMembership, EntityKind.ProjectModelPolicy, EntityKind.ProjectModelPolicyEntry]
        : kind == EntityKind.Page ? [EntityKind.Page, EntityKind.PageRevision, EntityKind.Attachment, EntityKind.LabelAssignment]
        : kind == EntityKind.Document ? [EntityKind.Document, EntityKind.DocumentVersion, EntityKind.LabelAssignment]
        : [kind];

    private static async Task Remove(IRuleContext context, ChangeEnvelope change)
    {
        var entity = change.Entity;
        var id = change.EntityId;
        if (entity.Kind == EntityKind.Project)
        {
            foreach (var membership in await context.MembershipsOf(id))
            {
                context.Remove(membership, entity);
            }

            foreach (var entry in await context.PolicyEntriesOf(id))
            {
                context.Remove(entry, entity);
            }

            await RemoveIfHeld<ProjectModelPolicyRow>(context, id, entity);
            await RemoveIfHeld<ProjectRow>(context, id, entity);
        }
        else if (entity.Kind == EntityKind.Page)
        {
            foreach (var revision in await context.RevisionsOf(id))
            {
                context.Remove(revision, entity);
            }

            foreach (var attachment in await context.AttachmentsOf(id))
            {
                context.Remove(attachment, entity);
            }

            foreach (var assignment in await context.LabelAssignmentsOf(entity))
            {
                context.Remove(assignment, entity);
            }

            await RemoveIfHeld<PageRow>(context, id, entity);
        }
        else if (entity.Kind == EntityKind.Document)
        {
            foreach (var version in await context.VersionsOf(id))
            {
                context.Remove(version, entity);
            }

            foreach (var assignment in await context.LabelAssignmentsOf(entity))
            {
                context.Remove(assignment, entity);
            }

            await RemoveIfHeld<DocumentRow>(context, id, entity);
        }
        else if (entity.Kind == EntityKind.Attachment)
        {
            await RemoveIfHeld<AttachmentRow>(context, id, entity);
        }
        else if (entity.Kind == EntityKind.PageRevision)
        {
            await Stub(context, change, PageRevisionRow.StubOf, r => r.IsStub, r => r.AsStub());
        }
        else if (entity.Kind == EntityKind.DocumentVersion)
        {
            await Stub(context, change, DocumentVersionRow.StubOf, v => v.IsStub, v => v.AsStub());
        }
    }

    /// <summary>
    /// X-6: while the revision's page or document is not purged, the revision is reduced to its stub
    /// row where it is held and the stub row is created where it is not, so that every order of
    /// arrival builds one graph; once its page or document is purged no stub row exists, and the
    /// purge only adds the revision to the purge set.
    /// </summary>
    private static async Task Stub<T>(IRuleContext context, ChangeEnvelope change, Func<RevisionStub, T> stubOf, Func<T, bool> isStub, Func<T, T> asStub)
        where T : ReplicatedRow
    {
        var stub = change.PurgedRevision!;
        var held = await context.Find<T>(change.EntityId);
        if (await context.Find<PurgedEntityRow>(stub.Graph.Owner.Id) is not null)
        {
            if (held is not null)
            {
                context.Remove(held, change.Entity);
            }

            return;
        }

        if (held is null)
        {
            context.Add(stubOf(stub));
            context.Arrived.Add(change.Entity);
        }
        else if (!isStub(held))
        {
            context.Replace(asStub(held));
        }
    }

    private static async Task RemoveIfHeld<T>(IRuleContext context, EntityId id, EntityRef purged)
        where T : ReplicatedRow
    {
        if (await context.Find<T>(id) is { } row)
        {
            context.Remove(row, purged);
        }
    }

    /// <summary>
    /// X-5: every citation whose source, or the page or document its source belongs to, is the purged
    /// entity keeps its row and loses its quoted text. The payloads of the messages' changes lose it
    /// too (<see cref="PurgeLog"/>).
    /// </summary>
    private static async Task BlankCitations(IRuleContext context, EntityRef purged)
    {
        foreach (var message in await context.MessagesCiting(purged))
        {
            var blanked = message with { Citations = PurgeForms.Blank(message.Citations, c => c.Source == purged || c.Root == purged) };
            if (!blanked.Equals(message))
            {
                context.Replace(blanked);
            }
        }
    }
}
