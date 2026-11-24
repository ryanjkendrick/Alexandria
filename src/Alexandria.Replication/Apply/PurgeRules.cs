using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;

namespace Alexandria.Replication.Apply;

/// <summary>
/// The rules of <c>Purge</c>, one per purgeable kind (X-1, X-5, X-6, X-8). A purge is never a no-op
/// and never a stub (X-2): its scope is empty, so the purge check passes it, and it needs no row of
/// its entity, which it may reach before the entity arrives or after its rows are gone (X-6, D-3).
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
        new PurgeRule(EntityKind.Conversation),
    ];
}

/// <summary>
/// The rule of the purge of one kind of entity. Applied, it adds the entity to the purge set or
/// merges into the row the set holds for it (X-1), and removes what X-5 and X-8 list under the
/// entity, each removal recorded with the purge as its cause (K-3): a project's row, memberships,
/// model policy and policy entries; a page's row, revisions and their stub rows, attachments and
/// label assignments; a document's row, versions and label assignments; an attachment's row; a
/// conversation's row and every message of it, with their citations, and no stub row (X-8). A
/// revision or version is reduced to its stub row, or the stub row is created where the revision has
/// not arrived, while its page or document is not purged; and none is kept once it is (X-6). Every
/// citation of the entity keeps its row and loses its quoted text (X-5); and once the entity's purge
/// row carries the expunged flag, whichever purge set it, every message with a prompt source that is
/// the entity or belongs to it is redacted (X-7). The generations of the sources it removes go with
/// them, with their chunks and vectors and what this site kept about them: a page's or document's
/// sources' found by the page or document each generation records, a revision's, version's or
/// attachment's by its source (X-5). What the purge does to the log and the buffer is
/// <see cref="PurgeLog"/>, in the same transaction.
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
        PurgeRecord now;
        if (held is null)
        {
            context.Add(PurgedEntityRow.From(record));
            context.Arrived.Add(change.Entity);
            disposition = ChangeDisposition.Applied;
            now = record;
        }
        else
        {
            now = PurgeRecord.Merge(held.ToRecord(), record);
            var merged = PurgedEntityRow.From(now);
            if (!merged.Equals(held))
            {
                context.Replace(merged);
            }

            disposition = ChangeDisposition.Merged;
        }

        // What the purge removes is removed whether it was applied or merged: once the entity is in
        // the set nothing writes to it again (X-2), so a merge finds nothing left, and the removal of
        // a set that is already empty is no write at all. Likewise the messages: the flag the row now
        // carries decides, whichever purge of the entity set it, so a purge that merges an expunge into
        // a row a retention purge made redacts what that purge left (X-7).
        await Remove(context, change);
        await RewriteMessages(context, change.Entity, now.Expunged);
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
        : kind == EntityKind.Page ? [EntityKind.Page, EntityKind.PageRevision, EntityKind.Attachment, EntityKind.LabelAssignment, .. Derived]
        : kind == EntityKind.Document ? [EntityKind.Document, EntityKind.DocumentVersion, EntityKind.LabelAssignment, .. Derived]
        : kind == EntityKind.Conversation ? [EntityKind.Conversation, EntityKind.Message]
        : kind == EntityKind.PageRevision || kind == EntityKind.DocumentVersion || kind == EntityKind.Attachment ? [kind, .. Derived]
        : [kind];

    /// <summary>The derived rows of a source, which go with it (X-5).</summary>
    private static readonly EntityKind[] Derived = [EntityKind.DerivationGeneration, EntityKind.Chunk, EntityKind.Embedding];

    /// <summary>
    /// X-5: the generations of the sources a purge removes, with their chunks and vectors, each
    /// removal recorded with the purge as its cause, and what this site kept about them (what it holds
    /// of a generation, what it queued for its source). <paramref name="generations"/> are those of
    /// the purged source, or of every source of the purged page or document, found by the page or
    /// document each generation records, so that a generation is found when its source's row is gone.
    /// </summary>
    private static async Task RemoveDerived(IRuleContext context, IReadOnlyList<DerivationGenerationRow> generations, EntityRef purged)
    {
        foreach (var generation in generations)
        {
            foreach (var vector in await context.EmbeddingsOf(generation.Id))
            {
                context.Remove(vector, purged);
            }

            foreach (var chunk in await context.ChunksOf(generation.Id))
            {
                context.Remove(chunk, purged);
            }

            context.Remove(generation, purged);
            await context.Forget(generation.Id, generation.Source);
        }
    }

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
            if (await RemoveIfHeld<ProjectRow>(context, id, entity) is { } project)
            {
                await ForgetDeleteReceipts(context, entity, project.Deletes.Select(d => d.Origin));
            }
        }
        else if (entity.Kind == EntityKind.Page)
        {
            await RemoveDerived(context, await context.GenerationsUnder(entity), entity);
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

            if (await RemoveIfHeld<PageRow>(context, id, entity) is { } page)
            {
                await ForgetDeleteReceipts(context, entity, page.Deletes.Select(d => d.Origin));
            }
        }
        else if (entity.Kind == EntityKind.Document)
        {
            await RemoveDerived(context, await context.GenerationsUnder(entity), entity);
            foreach (var version in await context.VersionsOf(id))
            {
                context.Remove(version, entity);
            }

            foreach (var assignment in await context.LabelAssignmentsOf(entity))
            {
                context.Remove(assignment, entity);
            }

            if (await RemoveIfHeld<DocumentRow>(context, id, entity) is { } document)
            {
                await ForgetDeleteReceipts(context, entity, document.Deletes.Select(d => d.Origin));
            }
        }
        else if (entity.Kind == EntityKind.Attachment)
        {
            await RemoveDerived(context, await context.GenerationsOf(entity), entity);
            await RemoveIfHeld<AttachmentRow>(context, id, entity);
        }
        else if (entity.Kind == EntityKind.Conversation)
        {
            // X-8: every message of the conversation, its citations written in its row, and the
            // conversation's row; nothing depends on a message's place in a graph, so no stub row.
            foreach (var message in await context.MessagesOf(id))
            {
                context.Remove(message, entity);
                await context.ForgetReceipt(ReceiptKind.RedactedMessage, ReceiptKeys.Message(message.Id));
            }

            await RemoveIfHeld<ConversationRow>(context, id, entity);
        }
        else if (entity.Kind == EntityKind.PageRevision)
        {
            await RemoveDerived(context, await context.GenerationsOf(entity), entity);
            await Stub(context, change, PageRevisionRow.StubOf, r => r.IsStub, r => r.AsStub());
        }
        else if (entity.Kind == EntityKind.DocumentVersion)
        {
            await RemoveDerived(context, await context.GenerationsOf(entity), entity);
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

    private static async Task<T?> RemoveIfHeld<T>(IRuleContext context, EntityId id, EntityRef purged)
        where T : ReplicatedRow
    {
        if (await context.Find<T>(id) is { } row)
        {
            context.Remove(row, purged);
            return row;
        }

        return null;
    }

    /// <summary>The site-local receipts of the delete records of a purged entity go with its row (X-5, K-2).</summary>
    private static async Task ForgetDeleteReceipts(IRuleContext context, EntityRef entity, IEnumerable<Coordinates> records)
    {
        foreach (var origin in records)
        {
            await context.ForgetReceipt(ReceiptKind.DeleteRecord, ReceiptKeys.Delete(entity, origin));
        }
    }

    /// <summary>
    /// The messages that name the purged entity, each rewritten once: X-5, every citation whose
    /// source, or the page or document its source belongs to, is the entity keeps its row and loses
    /// its quoted text; X-7, when the entity's purge row carries the expunged flag, a message with a
    /// prompt source that is the entity or belongs to it is redacted, its content and every quoted
    /// text gone, everything else kept. A message redacted already stays so. The payloads of the
    /// messages' changes are rewritten alike (<see cref="PurgeLog"/>).
    /// </summary>
    private static async Task RewriteMessages(IRuleContext context, EntityRef purged, bool expunged)
    {
        foreach (var message in await context.MessagesNaming(purged))
        {
            var rewritten = expunged && Redaction.DrawsOn(message.PromptSources, purged)
                ? message.AsRedacted()
                : message with { Citations = PurgeForms.Blank(message.Citations, c => c.Source == purged || c.Root == purged) };
            if (!rewritten.Equals(message))
            {
                context.Replace(rewritten);
            }
        }
    }
}
