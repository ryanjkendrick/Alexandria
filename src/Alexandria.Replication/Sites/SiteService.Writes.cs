using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;

namespace Alexandria.Replication.Sites;

// The local writes, each through its domain handler in one transaction under the exclusion that
// allocates sequences (LocalWrite). The actor is recorded on the changes; permissions arrive with
// phase 1A.
public sealed partial class SiteService
{
    /// <summary>
    /// Runs a local write. K-2 (decision 58): only a write that is refused commits nothing and stores
    /// nothing. One that found nothing to keep rolls its own transaction back, since what it did must
    /// not persist (an idempotent creation of what is held, a derivation storing nothing), and the
    /// counter is then stored in a transaction of its own; at a site with no peer whose time it
    /// accepts, the event of that acceptance is a change, which it commits (T-5; decision 68). A step
    /// of a job that found nothing to do is not a write and keeps nothing even so, its counter stored
    /// the same way. The check an expunge or a request on a principal's conversations runs before its
    /// purges is not run so: it is a step of a write whose purges and audit event commit and store the
    /// counter.
    /// </summary>
    private async Task<LocalWriteOutcome<T>> Run<T>(LocalWrite<T> write, CancellationToken cancellationToken)
    {
        var outcome = await _transactions.Run(write, cancellationToken);
        if (outcome.KeptNothing)
        {
            await _transactions.Run(new CounterUpdate(c => c?.Incarnation is null ? null : c), cancellationToken);
        }

        return outcome;
    }

    public Task<LocalWriteOutcome<EntityRef>> UpdateProject(EntityRef actor, EntityId project, ProjectEdit edit, CancellationToken cancellationToken = default) =>
        Run(new UpdateProjectWrite(_environment, CurrentRunTime, actor.Id, project, edit), cancellationToken).Then(new EntityRef(EntityKind.Project, project));

    public Task<LocalWriteOutcome<(EntityRef Page, EntityRef Revision)>> CreatePage(
        EntityRef actor, EntityId project, string title, string text, EntityId? parent, string? position, CancellationToken cancellationToken = default) =>
        Run(new CreatePageWrite(_environment, CurrentRunTime, actor.Id, project, title, text, parent, position), cancellationToken);

    public Task<LocalWriteOutcome<bool>> UpdatePage(EntityRef actor, EntityId page, PageEdit edit, CancellationToken cancellationToken = default) =>
        Run(new UpdatePageWrite(_environment, CurrentRunTime, actor.Id, page, edit), cancellationToken);

    public Task<LocalWriteOutcome<bool>> Move(
        EntityRef actor, EntityRef target, EntityId project, EntityId? parent, bool withDescendants, CancellationToken cancellationToken = default) =>
        Run(new MoveWrite(_environment, CurrentRunTime, actor.Id, target, project, parent, withDescendants), cancellationToken);

    public Task<LocalWriteOutcome<EntityRef>> AddRevision(
        EntityRef actor, EntityRef page, EntityId parent, ValueSet<EntityId> mergedFrom, string markdown, string? summary, CancellationToken cancellationToken = default) =>
        AddRevision(actor, page, parent, mergedFrom, markdown, summary, throughEditor: true, cancellationToken);

    /// <summary>
    /// Adds a revision to a page, with the author's line about it, if any; a save
    /// <paramref name="throughEditor"/> on a page this site sees as deleted or delete-conflicted also
    /// restores it in the same transaction, a save through the API never does (P-5).
    /// </summary>
    public Task<LocalWriteOutcome<EntityRef>> AddRevision(
        EntityRef actor,
        EntityRef page,
        EntityId parent,
        ValueSet<EntityId> mergedFrom,
        string markdown,
        string? summary,
        bool throughEditor,
        CancellationToken cancellationToken = default) =>
        Run(new AddRevisionWrite(_environment, CurrentRunTime, actor.Id, page, parent, mergedFrom, markdown, summary, throughEditor), cancellationToken);

    /// <summary>
    /// Adds a version to a document, with the uploader's line about it, if any; its file name is its
    /// parent's when <paramref name="fileName"/> is null. A save <paramref name="throughEditor"/> restores
    /// a deleted document as <see cref="AddRevision(EntityRef, EntityRef, EntityId, ValueSet{EntityId}, string, string?, bool, CancellationToken)"/>
    /// restores a page.
    /// </summary>
    public Task<LocalWriteOutcome<EntityRef>> AddVersion(
        EntityRef actor,
        EntityRef document,
        EntityId parent,
        ValueSet<EntityId> mergedFrom,
        string? fileName,
        FileUpload file,
        string? comment,
        bool throughEditor = true,
        CancellationToken cancellationToken = default) =>
        Run(new AddVersionWrite(_environment, CurrentRunTime, actor.Id, document, parent, mergedFrom, fileName, file, comment, throughEditor), cancellationToken);

    /// <summary>Deletes a project, page, document or attachment (<c>Delete</c>), recording what this site sees (P-5, P-6, P-7).</summary>
    public Task<LocalWriteOutcome<bool>> Delete(EntityRef actor, EntityRef target, CancellationToken cancellationToken = default) =>
        Run(new DeleteWrite(_environment, CurrentRunTime, actor.Id, target), cancellationToken);

    /// <summary>Restores a project, page, document or attachment (<c>Restore</c>), the banner's keep action included (P-5, P-6, P-7).</summary>
    public Task<LocalWriteOutcome<bool>> Restore(EntityRef actor, EntityRef target, CancellationToken cancellationToken = default) =>
        Run(new RestoreWrite(_environment, CurrentRunTime, actor.Id, target), cancellationToken);

    public Task<LocalWriteOutcome<(EntityRef Document, EntityRef Version)>> CreateDocument(
        EntityRef actor,
        EntityId project,
        string title,
        string fileName,
        FileUpload file,
        string folderPath,
        string? comment,
        CancellationToken cancellationToken = default) =>
        Run(new CreateDocumentWrite(_environment, CurrentRunTime, actor.Id, project, title, fileName, file, folderPath, comment), cancellationToken);

    public Task<LocalWriteOutcome<bool>> UpdateDocument(
        EntityRef actor, EntityId document, FieldValue<string>? title, FieldValue<string>? folderPath, CancellationToken cancellationToken = default) =>
        Run(new UpdateDocumentWrite(_environment, CurrentRunTime, actor.Id, document, title, folderPath), cancellationToken);

    public Task<LocalWriteOutcome<EntityRef>> AddAttachment(EntityRef actor, EntityId page, string fileName, FileUpload file, CancellationToken cancellationToken = default) =>
        Run(new AddAttachmentWrite(_environment, CurrentRunTime, actor.Id, page, fileName, file), cancellationToken);

    public Task<LocalWriteOutcome<EntityRef>> CreateLabel(EntityRef actor, string name, CancellationToken cancellationToken = default) =>
        Run(new CreateLabelWrite(_environment, CurrentRunTime, actor.Id, name), cancellationToken);

    public Task<LocalWriteOutcome<EntityRef>> CreatePrincipal(EntityRef actor, PrincipalRequest request, CancellationToken cancellationToken = default) =>
        Run(new CreatePrincipalWrite(_environment, CurrentRunTime, actor.Id, request), cancellationToken);

    public Task<LocalWriteOutcome<bool>> UpdatePrincipal(
        EntityRef actor, EntityId principal, FieldValue<string>? displayName, FieldValue<bool>? isDisabled, CancellationToken cancellationToken = default) =>
        Run(new UpdatePrincipalWrite(_environment, CurrentRunTime, actor.Id, principal, displayName, isDisabled), cancellationToken);

    public Task<LocalWriteOutcome<bool>> SetCredential(EntityRef actor, EntityId principal, CredentialEdit edit, CancellationToken cancellationToken = default) =>
        Run(new SetCredentialWrite(_environment, CurrentRunTime, actor.Id, principal, edit), cancellationToken);

    public Task<LocalWriteOutcome<EntityRef>> SetMember(EntityRef actor, MemberRequest request, CancellationToken cancellationToken = default) =>
        Run(new SetMemberWrite(_environment, CurrentRunTime, actor.Id, request), cancellationToken);

    public Task<LocalWriteOutcome<EntityRef>> CreateModelProfile(EntityRef actor, ProfileRequest request, CancellationToken cancellationToken = default) =>
        Run(new CreateModelProfileWrite(_environment, CurrentRunTime, actor.Id, request), cancellationToken);

    public Task<LocalWriteOutcome<bool>> UpdateModelProfile(
        EntityRef actor, EntityId profile, FieldValue<bool>? isRetired, FieldValue<bool>? identityVerified, CancellationToken cancellationToken = default) =>
        Run(new UpdateModelProfileWrite(_environment, CurrentRunTime, actor.Id, profile, isRetired, identityVerified), cancellationToken);

    public Task<LocalWriteOutcome<bool>> SetProjectPolicy(
        EntityRef actor, EntityId project, FieldValue<bool>? isRestricted, FieldValue<EntityId?>? defaultProfile, CancellationToken cancellationToken = default) =>
        Run(new SetProjectPolicyWrite(_environment, CurrentRunTime, actor.Id, project, isRestricted, defaultProfile), cancellationToken);

    public Task<LocalWriteOutcome<bool>> SetProfileAccess(EntityRef actor, EntityId profile, bool isRestricted, CancellationToken cancellationToken = default) =>
        Run(new SetProfileAccessWrite(_environment, CurrentRunTime, actor.Id, profile, isRestricted), cancellationToken);

    public Task<LocalWriteOutcome<EntityRef>> WriteAuditEvent(
        EntityRef actor, AuditClass auditClass, string action, EntityRef? target, CancellationToken cancellationToken = default) =>
        Run(new WriteAuditEventWrite(_environment, CurrentRunTime, actor.Id, auditClass, action, target), cancellationToken);

    public Task<LocalWriteOutcome<EntityRef>> CreateConversation(
        EntityRef actor, ConversationKind kind, string title, ValueList<EntityId>? projectScope, CancellationToken cancellationToken = default) =>
        Run(new CreateConversationWrite(_environment, CurrentRunTime, actor.Id, kind, title, projectScope), cancellationToken);

    public Task<LocalWriteOutcome<EntityRef>> AddMessage(EntityRef actor, MessageRequest request, CancellationToken cancellationToken = default) =>
        Run(new AddMessageWrite(_environment, CurrentRunTime, actor.Id, request), cancellationToken);

    public Task<LocalWriteOutcome<bool>> SetGlobalSetting(EntityRef actor, string key, string value, CancellationToken cancellationToken = default) =>
        Run(new SetGlobalSettingWrite(_environment, CurrentRunTime, actor.Id, key, value), cancellationToken);

    /// <summary>
    /// An expunge by a System Administrator (X-7, X-4, X-8): of each named project, page, document,
    /// revision, version, attachment or conversation, one purge in a transaction of its own; for a project, one per
    /// page and document it holds here, looking again before each, then the project's own once it
    /// holds nothing more; then an administrative audit event with the reason, after them. Single
    /// revisions, versions and attachments are purged first, then pages and documents, then projects,
    /// each class in the order named, so that every named entity has its own purge, issued once,
    /// and a page named with its project is purged as named and not again as the project's content.
    /// The result is every purge issued, in the order of their changes. An expunge refused for what it
    /// names, or before any of its purges commits, keeps nothing. One stopped after a purge has
    /// committed, as when the clock guard, a fence or maintenance stops writes between two of its
    /// transactions, keeps the purges it committed, which are final: it still writes its audit event,
    /// naming the purges it issued, if the site accepts that write, and its outcome carries the
    /// refusal that stopped it with the purges and the changes committed so far, in order, the audit
    /// event's among them when it was written. It may be issued again: what it purged merges, and the
    /// rest is purged. An outcome that purged something says what became of truncating the database's log
    /// after its last transaction (<see cref="LocalWriteOutcome{T}.LogTruncation"/>).
    /// </summary>
    public async Task<LocalWriteOutcome<IReadOnlyList<EntityRef>>> Expunge(
        EntityRef actor, IReadOnlyList<EntityRef> targets, string reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var named = targets.Distinct().ToList();
        // The check is the first step of the expunge, which goes on to commit its purges and its audit
        // event: it stores no counter of its own (K-2; decision 58), only a refusal ends the write here.
        var check = await _transactions.Run(new ExpungeCheck(_environment, CurrentRunTime, named, reason), cancellationToken);
        if (check.Refusal is { } refused)
        {
            return LocalWriteOutcome<IReadOnlyList<EntityRef>>.Refused(refused);
        }

        var payload = new PurgePayload(PurgeReason.Expunge, reason);
        var purged = new List<EntityRef>();
        var changes = new List<ChangeEnvelope>();
        foreach (var target in named.OrderBy(t => t.Kind == EntityKind.Project ? 2 : t.Kind == EntityKind.Page || t.Kind == EntityKind.Document ? 1 : 0))
        {
            var done = false;
            while (!done)
            {
                var step = await Run(new PurgeWrite(_environment, CurrentRunTime, _build, actor.Id, target, payload), cancellationToken);
                if (step.Refusal is { } stopped)
                {
                    return await StoppedPartWay(actor, named, purged, changes, reason, stopped, cancellationToken);
                }

                var issued = step.Result!;
                if (!issued.TargetDone && purged.Contains(issued.Purged))
                {
                    throw new InvalidOperationException($"The purge of {issued.Purged} left it in {target}: a purge removes the rows of what it names (X-5).");
                }

                purged.Add(issued.Purged);
                changes.AddRange(step.Changes);
                done = issued.TargetDone;
            }
        }

        var audit = await Run(new ExpungeAuditWrite(_environment, CurrentRunTime, actor.Id, named, purged, reason), cancellationToken);
        if (audit.Refusal is { } late)
        {
            return await WithLogTruncated(new LocalWriteOutcome<IReadOnlyList<EntityRef>>(purged, late, changes, null), cancellationToken);
        }

        changes.AddRange(audit.Changes);
        return await WithLogTruncated(new LocalWriteOutcome<IReadOnlyList<EntityRef>>(purged, null, changes, audit.Hlc), cancellationToken);
    }

    /// <summary>
    /// An expunge stopped by <paramref name="stopped"/> before one of its purges: with nothing
    /// committed it keeps nothing and is refused; after a purge has committed, its audit event is
    /// written if the site accepts it, naming the purges it issued, and the outcome carries the
    /// refusal with the purges and the changes committed, the audit event's included when written.
    /// </summary>
    private Task<LocalWriteOutcome<IReadOnlyList<EntityRef>>> StoppedPartWay(
        EntityRef actor,
        IReadOnlyList<EntityRef> named,
        List<EntityRef> purged,
        List<ChangeEnvelope> changes,
        string reason,
        WriteRefusal stopped,
        CancellationToken cancellationToken) =>
        StoppedPartWay(
            purged, changes, stopped, () => Run(new ExpungeAuditWrite(_environment, CurrentRunTime, actor.Id, named, purged, reason), cancellationToken), cancellationToken);

    /// <summary>
    /// A series of purges stopped by <paramref name="stopped"/> before one of them (X-7): with nothing
    /// committed, the refusal alone; otherwise the audit event <paramref name="audit"/> writes, if the
    /// site accepts it, and the refusal with the purges and the changes committed, in order.
    /// </summary>
    private async Task<LocalWriteOutcome<IReadOnlyList<EntityRef>>> StoppedPartWay<TAudit>(
        List<EntityRef> purged,
        List<ChangeEnvelope> changes,
        WriteRefusal stopped,
        Func<Task<LocalWriteOutcome<TAudit>>> audit,
        CancellationToken cancellationToken)
    {
        if (purged.Count == 0)
        {
            return LocalWriteOutcome<IReadOnlyList<EntityRef>>.Refused(stopped);
        }

        var written = await audit();
        if (written.IsCommitted)
        {
            changes.AddRange(written.Changes);
        }

        return await WithLogTruncated(new LocalWriteOutcome<IReadOnlyList<EntityRef>>(purged, stopped, changes, null), cancellationToken);
    }

    /// <summary>
    /// The outcome of a command that purges, with what became of truncating the database's write-ahead log
    /// after its last transaction, which is its audit event's: a log truncated then holds nothing of the
    /// earlier transactions either (decision 121). The purges stand whatever becomes of it.
    /// </summary>
    private async Task<LocalWriteOutcome<IReadOnlyList<EntityRef>>> WithLogTruncated(
        LocalWriteOutcome<IReadOnlyList<EntityRef>> outcome, CancellationToken cancellationToken) =>
        outcome.Result is { Count: > 0 } ? outcome with { LogTruncation = await _store.TruncateLog(cancellationToken) } : outcome;

    /// <summary>The owner's delete of a conversation (X-8): its purge and an activity audit event, final at once.</summary>
    public Task<LocalWriteOutcome<bool>> DeleteConversation(EntityRef actor, EntityId conversation, CancellationToken cancellationToken = default) =>
        Run(new DeleteConversationWrite(_environment, CurrentRunTime, _build, actor.Id, conversation), cancellationToken);

    /// <summary>
    /// An administrator's request for every conversation of a principal (X-8, X-4, X-7): a check that
    /// writes nothing, then one transaction after another, each looking again under the exclusion at
    /// what the site holds: while it holds a conversation of the principal within the request's
    /// limits, the expunge of one of them; once it holds none, the request's administrative audit
    /// event, whose HLC the flag compares with. The result is the conversations purged, in the order
    /// of their changes. A request refused at its check, or before its first purge commits, keeps
    /// nothing. One stopped after a purge has committed, the site having turned read-only between
    /// its transactions, keeps its purges, which are final, still writes its audit event if the site
    /// accepts it, and reports the refusal with the purges and the changes committed; issued again
    /// it purges what is left, and a conversation it purged already is no longer held. As an expunge does, it
    /// says what became of truncating the database's log.
    /// </summary>
    public async Task<LocalWriteOutcome<IReadOnlyList<EntityRef>>> ExpungeConversationsOf(
        EntityRef actor, ConversationRequest request, string reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        // The check is the first step of the request, which goes on to commit its purges and its audit
        // event: it stores no counter of its own (K-2; decision 58).
        var check = await _transactions.Run(new ConversationRequestCheck(_environment, CurrentRunTime, request, reason), cancellationToken);
        if (check.Refusal is { } refused)
        {
            return LocalWriteOutcome<IReadOnlyList<EntityRef>>.Refused(refused);
        }

        var purged = new List<EntityRef>();
        var changes = new List<ChangeEnvelope>();
        while (true)
        {
            var step = await Run(new ConversationRequestWrite(_environment, CurrentRunTime, _build, actor.Id, request, reason, [.. purged], auditOnly: false), cancellationToken);
            if (step.Refusal is { } stopped)
            {
                return await StoppedPartWay(
                    purged,
                    changes,
                    stopped,
                    () => Run(new ConversationRequestWrite(_environment, CurrentRunTime, _build, actor.Id, request, reason, [.. purged], auditOnly: true), cancellationToken),
                    cancellationToken);
            }

            changes.AddRange(step.Changes);
            if (step.Result!.Purged is { } conversation)
            {
                if (purged.Contains(conversation))
                {
                    throw new InvalidOperationException($"The purge of {conversation} left its row: a conversation's purge removes it (X-8).");
                }

                purged.Add(conversation);
                continue;
            }

            return await WithLogTruncated(new LocalWriteOutcome<IReadOnlyList<EntityRef>>(purged, null, changes, step.Hlc), cancellationToken);
        }
    }

    /// <summary>An administrator's dismissal of a conversation's flag for one request (X-8): an administrative audit event.</summary>
    public Task<LocalWriteOutcome<EntityRef>> DismissConversationFlag(EntityRef actor, EntityId conversation, EntityId request, CancellationToken cancellationToken = default) =>
        Run(new DismissConversationFlagWrite(_environment, CurrentRunTime, actor.Id, conversation, request), cancellationToken);

    /// <summary>Enables or disables a registered peer, with its audit event (K-4).</summary>
    public Task<LocalWriteOutcome<long>> EnablePeer(EntityRef actor, SiteId peer, bool enabled, CancellationToken cancellationToken = default) =>
        Run(new EnablePeerWrite(_environment, CurrentRunTime, actor.Id, peer, enabled), cancellationToken);
}

internal static class WriteOutcomes
{
    /// <summary>The outcome with another result in place of the handler's.</summary>
    public static async Task<LocalWriteOutcome<TResult>> Then<T, TResult>(this Task<LocalWriteOutcome<T>> outcome, TResult result)
    {
        var done = await outcome;
        return new LocalWriteOutcome<TResult>(done.IsCommitted ? result : default, done.Refusal, done.Changes, done.Hlc);
    }
}
