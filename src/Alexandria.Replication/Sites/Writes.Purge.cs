using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Changes;

namespace Alexandria.Replication.Sites;

// The issuing of purges by an administrator: the expunge of named entities (X-7, X-4), conversations
// among them (X-8). What an expunge does beyond the purge, the redaction of the messages that drew on
// the source, follows from the expunged flag of the purge row wherever the purge is applied
// (PurgeRule, PurgeLog). Each purge is a transaction of its own (X-4), and a purge's scope is empty
// (X-9), so the purge check never refuses one: a purge of an entity already in the purge set is
// issued and merges (X-1), as when an administrator expunges what retention purged.

/// <summary>One purge an expunge issued: the entity it purged, and whether the target it served is done.</summary>
public sealed record PurgeStep(EntityRef Purged, bool TargetDone);

/// <summary>
/// The check that opens an expunge, under the exclusion and writing nothing: the site's own
/// refusals and the clock guard come first, as for any write; then every named entity must be one
/// this site can purge: a project, page, document, revision, version, attachment or conversation it
/// holds, or one already in its purge set whose purge root it can still name; and the reason must be
/// given (X-7).
/// So an expunge refused for what it names keeps nothing, though its purges are transactions of
/// their own.
/// </summary>
internal sealed class ExpungeCheck(SiteEnvironment environment, Func<RunningTime> runTime, IReadOnlyList<EntityRef> targets, string reason)
    : LocalWrite<bool>(environment, runTime)
{
    protected override bool IsWrite => false;

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (targets.Count == 0 || string.IsNullOrWhiteSpace(reason))
        {
            return WriteRefusal.Invalid;
        }

        foreach (var target in targets)
        {
            if (await PurgeTarget.Of(reader, target, cancellationToken) is null)
            {
                return WriteRefusal.Invalid;
            }
        }

        return null;
    }

    protected override Task<bool> Write(StampedWriter writer, CancellationToken cancellationToken) => Task.FromResult(true);
}

/// <summary>
/// One purge of an expunge, in a transaction of its own (X-4). For a project it decides under the
/// exclusion what to purge: one of the pages and documents the project holds here while it holds
/// any, looking again at every step so that what was created in it or moved into it meanwhile is
/// purged too, and the project's own purge only once it holds nothing more. Each is an expunge, as
/// the project's is (X-7).
/// </summary>
public sealed class PurgeWrite(
    SiteEnvironment environment, Func<RunningTime> runTime, BuildProfile build, EntityId actor, EntityRef target, PurgePayload payload)
    : LocalWrite<PurgeStep>(environment, runTime)
{
    private PurgeTarget? _purge;

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (target.Kind == EntityKind.Project)
        {
            var page = (await reader.PagesIn(target.Id, cancellationToken)).FirstOrDefault();
            var document = page is null ? (await reader.DocumentsIn(target.Id, cancellationToken)).FirstOrDefault() : null;
            var content = page is not null ? page.Entity : document?.Entity;
            if (content is { } held)
            {
                _purge = new PurgeTarget(held, held, null);
                return null;
            }
        }

        _purge = await PurgeTarget.Of(reader, target, cancellationToken);
        return _purge is null ? WriteRefusal.Invalid : null;
    }

    protected override async Task<PurgeStep> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        var purge = _purge!;
        await writer.RecordPurge(purge.Entity, payload, actor, build, purge.Root, purge.Stub);
        return new PurgeStep(purge.Entity, purge.Entity == target);
    }
}

/// <summary>The audit event of an expunge, written after its purges (X-7): its reason, the one free text, and identifiers.</summary>
internal sealed class ExpungeAuditWrite(
    SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, IReadOnlyList<EntityRef> targets, IReadOnlyList<EntityRef> purged, string reason)
    : LocalWrite<EntityRef>(environment, runTime)
{
    protected override async Task<EntityRef> Write(StampedWriter writer, CancellationToken cancellationToken) =>
        await writer.Audit(
            AuditClass.Administrative,
            AuditActions.Expunge,
            actor,
            targets.Count == 1 ? targets[0] : null,
            new
            {
                Reason = reason,
                Targets = targets.Select(CoreJson.FormatEntity).ToList(),
                Purged = purged.Select(CoreJson.FormatEntity).ToList(),
            });
}

/// <summary>
/// What a purge of an entity names besides it: the root whose purge lock it takes (the entity for a
/// project, page, document or conversation, the page of an attachment, the owner of a revision or
/// version) and,
/// for a revision or version, the stub it carries (X-6). Read from the entity's row; where the row
/// is gone, because the entity or its page or document is purged already, from its purge row or
/// from the change that created it, which keeps its scope, and for a revision or version its graph fields, HLC and
/// coordinates, whole or as stubs (X-2, X-9). An entity of which this site holds no row, purge row
/// or change was never here and cannot be purged. So a target the expunge's check accepted is still
/// one when its purge is issued, whatever purge arrived meanwhile.
/// </summary>
internal sealed record PurgeTarget(EntityRef Entity, EntityRef Root, RevisionStub? Stub)
{
    public static async Task<PurgeTarget?> Of(ISiteReader reader, EntityRef target, CancellationToken cancellationToken)
    {
        var id = target.Id;
        var purged = await reader.Find<PurgedEntityRow>(id, cancellationToken);
        if (purged is not null && purged.EntityType != target.Kind)
        {
            return null;
        }

        if (target.Kind == EntityKind.Project)
        {
            return await reader.Find<ProjectRow>(id, cancellationToken) is not null || purged is not null ? new PurgeTarget(target, target, null) : null;
        }

        if (target.Kind == EntityKind.Page)
        {
            return await reader.Find<PageRow>(id, cancellationToken) is not null || purged is not null ? new PurgeTarget(target, target, null) : null;
        }

        if (target.Kind == EntityKind.Document)
        {
            return await reader.Find<DocumentRow>(id, cancellationToken) is not null || purged is not null ? new PurgeTarget(target, target, null) : null;
        }

        if (target.Kind == EntityKind.Conversation)
        {
            return await reader.Find<ConversationRow>(id, cancellationToken) is not null || purged is not null ? new PurgeTarget(target, target, null) : null;
        }

        if (target.Kind == EntityKind.Attachment)
        {
            if (await reader.Find<AttachmentRow>(id, cancellationToken) is { } attachment)
            {
                return new PurgeTarget(target, new EntityRef(EntityKind.Page, attachment.PageId), null);
            }

            // Its row is gone, by its own purge or its page's, or was never here: the scope of its own
            // creation, which a stub keeps, names its page (X-9), and once that is pruned (K-1) the
            // record of its row's removal does. A publication or a set of it that waits may give a
            // wrong page (D-7), so what those name is not asked (X-6: "a change that wrote it").
            var page = (await reader.ChangesInScope(target, cancellationToken))
                .Where(c => c.EntityType == target.Kind && c.EntityId == target.Id && c.Operation == OperationKind.Create)
                .SelectMany(c => CoreJson.Deserialize<ValueSet<EntityRef>>(c.PurgeScope))
                .Where(e => e.Kind == EntityKind.Page)
                .Select(e => (EntityRef?)e)
                .FirstOrDefault();
            page ??= (await reader.RemovalsOf(target, cancellationToken)).Select(r => r.Owner).FirstOrDefault(o => o?.Kind == EntityKind.Page);
            return page is { } root ? new PurgeTarget(target, root, null) : null;
        }

        if (target.Kind == EntityKind.PageRevision)
        {
            if (await reader.Find<PageRevisionRow>(id, cancellationToken) is { } revision)
            {
                return Revision(target, new EntityRef(EntityKind.Page, revision.PageId), revision.ParentRevisionId, revision.MergedFromRevisionIds, revision.Hlc, revision.Origin);
            }

            return await WithoutRow(reader, target, purged, cancellationToken);
        }

        if (target.Kind == EntityKind.DocumentVersion)
        {
            if (await reader.Find<DocumentVersionRow>(id, cancellationToken) is { } version)
            {
                return Revision(target, new EntityRef(EntityKind.Document, version.DocumentId), version.ParentVersionId, version.MergedFromVersionIds, version.Hlc, version.Origin);
            }

            return await WithoutRow(reader, target, purged, cancellationToken);
        }

        return null;
    }

    /// <summary>
    /// A revision or version whose row is gone: the stub its purge row keeps, or the one its creation
    /// keeps, whole or as a stub, with its owner, edges, HLC and coordinates (X-2, X-6). Its owner is
    /// then purged, or it has not been applied here; either way its purge carries the stub it leaves.
    /// Once the changes that wrote it are pruned (K-1), the purge is built from its row as it was when
    /// its owner's purge removed it, whose stub fields the record of that removal keeps: they are the
    /// revision's own, equal to those any other site takes from its row or its changes, so two purges
    /// of it carry the same stub and merge to one row (X-1). A site that never held the row, as one
    /// seeded after its owner was purged, holds none of these, and the expunge is refused there as of
    /// something never held.
    /// </summary>
    private static async Task<PurgeTarget?> WithoutRow(ISiteReader reader, EntityRef target, PurgedEntityRow? purged, CancellationToken cancellationToken)
    {
        if (purged?.ToRecord().Stub is { } kept)
        {
            return new PurgeTarget(target, kept.Graph.Owner, kept);
        }

        var creation = (await reader.ChangesInScope(target, cancellationToken))
            .Where(c => c.EntityType == target.Kind && c.EntityId == target.Id && c.Operation == OperationKind.AddRevision)
            .Select(c => c.ToEnvelope())
            .FirstOrDefault(c => c.RevisionGraph is not null);
        if (creation is { RevisionGraph: { } graph })
        {
            return new PurgeTarget(target, graph.Owner, new RevisionStub(target, graph, creation.Hlc, creation.Coordinates));
        }

        var removed = (await reader.RemovalsOf(target, cancellationToken)).Select(r => r.KeptStub).OfType<RevisionStub>().FirstOrDefault();
        return removed is null ? null : new PurgeTarget(target, removed.Graph.Owner, removed);
    }

    private static PurgeTarget Revision(EntityRef target, EntityRef owner, EntityId? parent, ValueSet<EntityId> mergedFrom, Hlc hlc, Coordinates origin) =>
        new(target, owner, new RevisionStub(target, new RevisionGraphFields(owner, parent, mergedFrom), hlc, origin));
}
