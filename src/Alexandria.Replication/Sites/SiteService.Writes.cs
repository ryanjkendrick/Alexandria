using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;

namespace Alexandria.Replication.Sites;

// The local writes, each through its domain handler in one transaction under the exclusion that
// allocates sequences (LocalWrite). The actor is recorded on the changes; permissions arrive with
// phase 1A.
public sealed partial class SiteService
{
    private Task<LocalWriteOutcome<T>> Run<T>(LocalWrite<T> write, CancellationToken cancellationToken) =>
        _store.Transactions.Run(write, cancellationToken);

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
        EntityRef actor, EntityRef target, EntityId parent, ValueSet<EntityId> mergedFrom, string content, string? fileName, CancellationToken cancellationToken = default) =>
        AddRevision(actor, target, parent, mergedFrom, content, fileName, throughEditor: true, cancellationToken);

    /// <summary>
    /// Adds a revision or version; a save <paramref name="throughEditor"/> on an entity this site sees
    /// as deleted or delete-conflicted also restores it in the same transaction, a save through the
    /// API never does (P-5).
    /// </summary>
    public Task<LocalWriteOutcome<EntityRef>> AddRevision(
        EntityRef actor,
        EntityRef target,
        EntityId parent,
        ValueSet<EntityId> mergedFrom,
        string content,
        string? fileName,
        bool throughEditor,
        CancellationToken cancellationToken = default) =>
        Run(new AddRevisionWrite(_environment, CurrentRunTime, actor.Id, target, parent, mergedFrom, content, fileName, throughEditor), cancellationToken);

    /// <summary>Deletes a project, page, document or attachment (<c>Delete</c>), recording what this site sees (P-5, P-6, P-7).</summary>
    public Task<LocalWriteOutcome<bool>> Delete(EntityRef actor, EntityRef target, CancellationToken cancellationToken = default) =>
        Run(new DeleteWrite(_environment, CurrentRunTime, actor.Id, target), cancellationToken);

    /// <summary>Restores a project, page, document or attachment (<c>Restore</c>), the banner's keep action included (P-5, P-6, P-7).</summary>
    public Task<LocalWriteOutcome<bool>> Restore(EntityRef actor, EntityRef target, CancellationToken cancellationToken = default) =>
        Run(new RestoreWrite(_environment, CurrentRunTime, actor.Id, target), cancellationToken);

    public Task<LocalWriteOutcome<(EntityRef Document, EntityRef Version)>> CreateDocument(
        EntityRef actor, EntityId project, string title, string fileName, string content, string folderPath, CancellationToken cancellationToken = default) =>
        Run(new CreateDocumentWrite(_environment, CurrentRunTime, actor.Id, project, title, fileName, content, folderPath), cancellationToken);

    public Task<LocalWriteOutcome<bool>> UpdateDocument(
        EntityRef actor, EntityId document, FieldValue<string>? title, FieldValue<string>? folderPath, CancellationToken cancellationToken = default) =>
        Run(new UpdateDocumentWrite(_environment, CurrentRunTime, actor.Id, document, title, folderPath), cancellationToken);

    public Task<LocalWriteOutcome<EntityRef>> AddAttachment(EntityRef actor, EntityId page, string fileName, string content, CancellationToken cancellationToken = default) =>
        Run(new AddAttachmentWrite(_environment, CurrentRunTime, actor.Id, page, fileName, content), cancellationToken);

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
    /// An expunge by a System Administrator (X-7, X-4): of each named project, page, document,
    /// revision, version or attachment, one purge in a transaction of its own; for a project, one per
    /// page and document it holds here, looking again before each, then the project's own once it
    /// holds nothing more; then an administrative audit event with the reason, after them. Single
    /// revisions, versions and attachments are purged first, then pages and documents, then projects,
    /// each class in the order named, so that every named entity has its own purge and none is gone
    /// with another before it. The result is every purge issued, in the order of their changes. An
    /// expunge refused for what it names keeps nothing; one refused part way, as when the clock guard
    /// stops writes between two of its transactions, keeps the purges it committed, which are final,
    /// and may be issued again.
    /// </summary>
    public async Task<LocalWriteOutcome<IReadOnlyList<EntityRef>>> Expunge(
        EntityRef actor, IReadOnlyList<EntityRef> targets, string reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var named = targets.Distinct().ToList();
        var check = await Run(new ExpungeCheck(_environment, CurrentRunTime, named, reason), cancellationToken);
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
                    return LocalWriteOutcome<IReadOnlyList<EntityRef>>.Refused(stopped);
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
            return LocalWriteOutcome<IReadOnlyList<EntityRef>>.Refused(late);
        }

        changes.AddRange(audit.Changes);
        return new LocalWriteOutcome<IReadOnlyList<EntityRef>>(purged, null, changes, audit.Hlc);
    }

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
