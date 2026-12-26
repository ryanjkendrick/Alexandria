using System.Collections;
using System.Text.Json.Nodes;
using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Reference;

// Stage 4: the purge (X-1 to X-9). The purge set is computed from the purges held (Recomputation.PurgeSet);
// what a site stores for a purge is the stub form of the log rows it concerns, which Scrub writes.

/// <summary>The steps of one expunge, each a transaction of its own (X-4): the host runs them one at a time.</summary>
internal sealed class ExpungeState
{
    public bool Started { get; set; }

    public Queue<EntityRef> Targets { get; set; } = [];

    public List<EntityRef> Purged { get; } = [];

    public List<ChangeRef> Changes { get; } = [];

    public Hlc? Last { get; set; }

    public bool AuditDone { get; set; }

    /// <summary>X-7: the refusal that stopped the expunge after some of its purges had committed.</summary>
    public Refusal? Stopped { get; set; }

    /// <summary>K-2, X-7, decision 59: this step only noted that the site began refusing writes; it is a refused write and stores nothing.</summary>
    public bool StoppedHere { get; set; }
}

internal sealed partial class SiteLogic
{
    /// <summary>X-1: the entities in the purge set now.</summary>
    public HashSet<EntityRef> PurgedNow() =>
        Recomputation.PurgedEntities(Counted().Where(r => r.Envelope.Operation == OperationKind.Purge), Store.BaseRows);

    /// <summary>X-1, X-7: the entities in the purge set whose row carries the expunged flag.</summary>
    public HashSet<EntityRef> ExpungedNow() =>
        Recomputation.PurgeSet(Counted().Where(r => r.Envelope.Operation == OperationKind.Purge), Store.BaseRows).Values.Where(p => p.Expunged).Select(p => p.Entity).ToHashSet();

    /// <summary>
    /// X-7, D-10: a message held in the redacted form, with its prompt sources and the pages or documents they belong to,
    /// the change that created it where the log holds one, and when this site stored it, in running time (a seeded site: the import).
    /// </summary>
    /// <summary>The stub rows of purged revisions this site holds now, with the entity each belongs to.</summary>
    public Dictionary<EntityId, (EntityRef Revision, EntityRef Owner)> HeldStubRows() => StubRowsOf(Rows());

    private static Dictionary<EntityId, (EntityRef Revision, EntityRef Owner)> StubRowsOf(RegisterState rows) =>
        rows.Revisions.Where(e => e.Value.IsStub).ToDictionary(e => e.Key, e => (e.Value.Revision, e.Value.Owner));

    /// <summary>
    /// X-6, X-5, K-3 (decision 55, finding 124): a stub row held before a transaction and gone after it, because the purge of the entity it belongs to applied, is a removal recorded under that
    /// purge. The record of removals names rows the instance held: a purge that removed the row at the exporter before a seed was taken never reaches the seeded site, which records none.
    /// </summary>
    public void RecordStubRowRemovals(Dictionary<EntityId, (EntityRef Revision, EntityRef Owner)> before, RegisterState? rowsAfter = null)
    {
        if (before.Count == 0)
        {
            return;
        }

        var after = rowsAfter ?? Rows();
        foreach (var (id, held) in before.OrderBy(e => e.Key))
        {
            if (!after.Revisions.ContainsKey(id) && after.PurgeSet.ContainsKey(held.Owner.Id))
            {
                var removal = new RowRemoval("Revision", RemovalKind.Purge) { Row = held.Revision, PurgedEntity = held.Owner };
                if (!Store.RemovalLog.Contains(removal))
                {
                    Store.RemovalLog.Add(removal);
                }
            }
        }
    }

    private sealed record RedactedMessage(EntityId Message, List<EntityRef> Sources, List<EntityRef> Roots, ChangeRecord? Creation, RunningTime Since);

    /// <summary>
    /// D-10: the messages held in the redacted form. A message's creation that waits in the buffer (for skew, or for anything else) is not held: it has not been applied. The bound of
    /// the redaction's alert runs from when the creation was applied (K-2; decision 56, finding 144). K-1 (decision 145): the creation is the one "that a message's row records
    /// (N-3)"; another change that creates the message was rejected, and is owed no report and held for none.
    /// </summary>
    private List<RedactedMessage> RedactedMessages()
    {
        var found = new List<RedactedMessage>();
        var seen = new HashSet<EntityId>();
        var messages = Rows().Messages;
        foreach (var record in Store.Records.Where(r => r.Envelope.EntityType == EntityKind.Message && r.Envelope.Operation == OperationKind.Create && r.Form == StoredForm.Redacted && r.Envelope.Payload is not null
                && (r.Own || r.Disposition is not null) && messages.TryGetValue(r.Envelope.EntityId, out var row) && row.Origin == r.Envelope.Coordinates)
            .OrderBy(r => r.Arrival))
        {
            if (seen.Add(record.Envelope.EntityId))
            {
                found.Add(new RedactedMessage(
                    record.Envelope.EntityId, Payload.References(record.Body, "PromptSources").ToList(), Payload.References(record.Body, "PromptRoots").ToList(), record, record.AppliedRunTime ?? record.StoredRunTime));
            }
        }

        foreach (var message in messages.Values.Where(m => m.IsRedacted && !seen.Contains(m.Message.Id) && Store.SeededRedacted.ContainsKey(m.Message.Id)))
        {
            found.Add(new RedactedMessage(message.Message.Id, message.PromptSources.Select(p => p.Source).ToList(), message.PromptSources.Select(p => p.Root).ToList(), null, Store.SeededRedacted[message.Message.Id]));
        }

        return found;
    }

    // ---- Refusals of local writes (X-2) --------------------------------------------------------------------

    /// <summary>
    /// X-2: a local write is refused as purged when an entity of its purge scope, or one of its purge references
    /// (the project a page or document is created in or moved into), is in the purge set, whether or not its rows remain. The refusal names the purged entity.
    /// </summary>
    private Refusal? PurgedRefusal(object write)
    {
        var purged = PurgedNow();
        if (purged.Count == 0)
        {
            return null;
        }

        var concerned = new List<EntityRef>();
        switch (write)
        {
            case UpdateProject w:
                concerned.Add(w.Project);
                break;
            case CreatePage w:
                concerned.Add(w.Project);
                break;
            case CreateDocument w:
                concerned.Add(w.Project);
                break;
            case UpdatePage w:
                concerned.Add(w.Page);
                break;
            case UpdateDocument w:
                concerned.Add(w.Document);
                break;
            case Move w:
                concerned.AddRange([w.Target, w.Project]);
                break;
            case AddRevision w:
                concerned.Add(w.Target);
                break;
            case AddAttachment w:
                concerned.Add(w.Page);
                break;
            case Delete w:
                concerned.AddRange(ScopeOfTarget(w.Target));
                break;
            case Restore w:
                concerned.AddRange(ScopeOfTarget(w.Target));
                break;
            case SetMember { Relation: Relation.ProjectMembership r }:
                concerned.Add(r.Project);
                break;
            case SetMember { Relation: Relation.ProjectModelPolicyEntry r }:
                concerned.Add(r.Project);
                break;
            case SetPolicy { Policy: Policy.ProjectModelPolicy r }:
                concerned.Add(r.Project);
                break;
            case PublishGeneration w:
                concerned.AddRange([w.Source, w.Root]);
                break;
            case PublishChunks w:
                concerned.AddRange([w.Source, w.Root]);
                break;
            case PublishEmbeddings w:
                concerned.AddRange([w.Source, w.Root]);
                break;
            case SetMember { Relation: Relation.LabelAssignment r }:
                concerned.Add(r.Target);
                break;
            case AddMessage w:
                // The page or document of a prompt source or citation is a purge reference of the first kind: the
                // message is stored with blank quoted text, or redacted after an expunge, never refused (X-2).
                concerned.Add(w.Conversation);
                break;
        }

        return concerned.Where(purged.Contains).Cast<EntityRef?>().FirstOrDefault() is { } hit
            ? new Refusal(RefusalKind.Purged) { Entity = hit }
            : null;
    }

    /// <summary>
    /// X-9: an attachment's scope is the attachment and its page. Round fourteen (found under F-36): the page is read from what the site holds of the attachment, its row, a
    /// change that wrote it, or the record of its removal (X-6), and not from its creation's change alone, which pruning (K-1) takes once the page's purge has stubbed it.
    /// </summary>
    private IEnumerable<EntityRef> ScopeOfTarget(EntityRef target) =>
        target.Kind == EntityKind.Attachment
            && HeldFacts(target, Rows(), Recomputation.PurgeSet(Counted().Where(r => r.Envelope.Operation == OperationKind.Purge), Store.BaseRows)) is { } held
            && held.Root != target
            ? [target, held.Root]
            : [target];

    // ---- What the log stores for a purge (X-2, X-5, X-7) -------------------------------------------------------

    private static ChangeEnvelope StubOf(ChangeEnvelope change) => new(
        change.Id,
        change.Coordinates,
        change.Hlc,
        change.CreatedAt,
        change.EntityType,
        change.EntityId,
        change.PurgeScope,
        change.Operation,
        null,
        ValueSet<EntityRef>.Empty,
        null,
        ValueSet<ContentHash>.Empty,
        true,
        change.RevisionGraph);

    private static ChangeEnvelope WithPayload(ChangeEnvelope change, string payload) => new(
        change.Id,
        change.Coordinates,
        change.Hlc,
        change.CreatedAt,
        change.EntityType,
        change.EntityId,
        change.PurgeScope,
        change.Operation,
        payload,
        change.Dependencies,
        change.ActorId,
        change.BlobHashes,
        change.IsStub,
        change.RevisionGraph);

    /// <summary>
    /// X-2, X-5, X-7: the stored log follows the purge set. A change with an entity of its scope in the set is
    /// replaced by its stub, so that sequences stay gap-free and nobody is sent the content again; one that was
    /// buffered leaves the buffer as a no-op for a purged entity. A message that cites a purged source keeps its
    /// row with the quoted text blank in its change, and one that drew on an expunged entity is stored redacted.
    /// A purge itself is never changed. The rows a seed delivered follow the set too.
    /// </summary>
    public List<DeliveredChange> Scrub(HashSet<ChangeRecord>? movedClock = null)
    {
        var left = new List<DeliveredChange>();
        // A change that arrived already in its redacted form is stored as such (X-7).
        foreach (var held in Store.Records.Where(r => r.Envelope.EntityType == EntityKind.Message && r.Envelope.Payload is not null))
        {
            GiveForm(held, []);
        }

        var purges = Counted().Where(r => r.Envelope.Operation == OperationKind.Purge).ToList();
        var set = Recomputation.PurgeSet(purges, Store.BaseRows);
        if (set.Count == 0)
        {
            return left;
        }

        var purged = set.Values.Select(p => p.Entity).ToHashSet();
        var expunged = set.Values.Where(p => p.Expunged).Select(p => p.Entity).ToHashSet();
        // K-3: before a change is replaced by its stub, the rows it made and the purge removes are recorded, with their cause. X-5, the contract on Removals (round
        // eighteen, M66): "A record of removals names rows the instance held." Only a change that joined made a row: one that only ever waited in the buffer made none,
        // stub or whole, though the purge, satisfying what it waited for (D-2), would let it count here; its stub is the change's payload in the log, not a row.
        if (Store.Records.Any(r => r.Envelope.Operation != OperationKind.Purge && !r.Envelope.IsStub && r.Envelope.PurgeScope.Entities.Any(purged.Contains)))
        {
            var removals = new List<RowRemoval>();
            var gone = new List<RemovedRow>();
            var joined = Store.Records.Where(r => r.Own || r.Disposition is not null);
            Recomputation.Registers(Recomputation.Counted(joined, Store.BaseRows, Build, includeScopeHits: true), Store.BaseRows, Store.BaseHidden, removals, gone);
            Store.RemovalLog.AddRange(removals.Where(r => !Store.RemovalLog.Contains(r)));
            Remember(gone);
        }

        foreach (var record in Store.Records)
        {
            // X-5, X-7: a row of the log that a test forged is given its form as any other, by the scope and, of a message's change, by the sources that it names itself.
            if (record.ForgedRow is { IsStub: false } forged && forged.Operation != OperationKind.Purge)
            {
                record.ForgedRow = forged.PurgeScope.Entities.Any(purged.Contains) ? StubOf(forged) : Formed(forged, purged, expunged);
                record.ForgedForm = ChangeRecord.FormOf(record.ForgedRow, purged);
            }

            var change = record.Envelope;
            if (change.Operation == OperationKind.Purge || change.IsStub)
            {
                continue;
            }

            if (change.PurgeScope.Entities.Any(purged.Contains))
            {
                record.Envelope = StubOf(change);
                record.Form = StoredForm.Stub;
                if (!record.Own && record.Disposition is null)
                {
                    record.Disposition = ChangeDisposition.NoOpPurged;
                    record.Deferred = false; // X-2, decision 51 (95), decision 52 (111): the purge check comes first, so a change it makes a no-op is no longer deferred for skew.
                    // The contract (DeliveredChange, round fourteen, M14): the flag is of the transaction the entry comes from; a change that passed the skew check in this
                    // transaction, released from the skew buffer, and then waited says so in the entry its stubbing gives it.
                    left.Add(new DeliveredChange(new ChangeRef(change.Id, change.Coordinates, change.Hlc), change.Type) { Disposition = record.Disposition, MovedClock = movedClock?.Contains(record) ?? false });
                }

                continue;
            }

            if (change.EntityType != EntityKind.Message || change.Payload is null)
            {
                continue;
            }

            // D-9, X-7 (decision 74): a purge acts on a waiting change in the purge's own transaction, under the build the site runs then. While that build cannot
            // read the change, the purge passes it by: it neither redacts it nor blanks its quoted text, and it is not made up for by a change of build nor by a
            // later purge of another entity; the change gets the form of the whole purge set only when a build that reads it next judges it (ChangeRecord.Judged).
            // A build that reads it gives it the form of the purges that have not passed it by, whatever build last judged it.
            var waits = !record.Own && record.Disposition is null;
            if (waits && Recomputation.IsUnknown(change, Build))
            {
                record.PassedPurged = record.PassedPurged.Union(purged);
                record.PassedExpunged = record.PassedExpunged.Union(expunged);
                continue;
            }

            var acting = waits ? purged.Except(record.PassedPurged).ToHashSet() : purged;
            var actingExpunged = waits ? expunged.Except(record.PassedExpunged).ToHashSet() : expunged;
            record.Envelope = Formed(change, acting, actingExpunged);
            GiveForm(record, acting);
        }

        if (Store.BaseRows is { } rows)
        {
            var gone = new List<RemovedRow>();
            var removedNow = new List<RowRemoval>();
            Store.BaseRows = Recomputation.RemovePurged(rows with { PurgeSet = set }, removedNow, gone);
            Store.RemovalLog.AddRange(removedNow.Where(r => !Store.RemovalLog.Contains(r))); // K-3: a removal is recorded, whether the rows came from changes or from a seed.
            Remember(gone);
        }

        return left;
    }

    /// <summary>The form a change has by what it says and the purges that act on it now. One that an earlier purge gave it stays: the purge set only grows.</summary>
    private static void GiveForm(ChangeRecord record, HashSet<EntityRef> acting)
    {
        if (ChangeRecord.FormOf(record.Envelope, acting) is var form && form != StoredForm.Whole)
        {
            record.Form = form;
        }
    }

    /// <summary>
    /// X-5, X-7 (decision 144): a change of a message in the form that the purges give it, "judged by the prompt sources it names itself", whatever its operation and whatever the site
    /// did with it, and not by the message: a change that came redacted redacts no other. An expunge of a prompt source, or of the page or document one belongs to, takes the
    /// content and every quoted text; any purge of a cited source, or of what that belongs to, takes the quoted text of that citation. A change of anything else is as it was.
    /// </summary>
    private static ChangeEnvelope Formed(ChangeEnvelope change, HashSet<EntityRef> purged, HashSet<EntityRef> expunged)
    {
        if (change.EntityType != EntityKind.Message || change.Payload is null)
        {
            return change;
        }

        var body = (JsonObject)JsonNode.Parse(change.Payload)!;
        if (body["Redacted"] is { } already && (bool)already)
        {
            return change;
        }

        var citations = (body["Citations"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        if (Payload.References(body, "PromptSources").Concat(Payload.References(body, "PromptRoots")).Any(expunged.Contains))
        {
            body.Remove("Content");
            body["Redacted"] = true;
        }
        else
        {
            citations.RemoveAll(c => !purged.Contains(Payload.Reference(c, "Source")) && !purged.Contains(Payload.Reference(c, "Root")));
            if (citations.All(c => Payload.Str(c, "QuotedText").Length == 0))
            {
                return change;
            }
        }

        foreach (var citation in citations)
        {
            citation["QuotedText"] = string.Empty;
        }

        return WithPayload(change, body.ToJsonString());
    }

    /// <summary>X-6: keeps what an expunge of a removed row still needs, as the site recorded it when it removed the row.</summary>
    private void Remember(IEnumerable<RemovedRow> gone)
    {
        foreach (var row in gone)
        {
            Store.RemovedRows.TryAdd(row.Id, row);
        }
    }

    /// <summary>
    /// X-6: the entity a revision, version or attachment belongs to and, for a revision or version, its stub fields, from the first of these the
    /// site holds: the row; its purge row; a change that wrote it (a stub carries the same fields); the record of its removal. None: it never held it.
    /// </summary>
    private (EntityRef Root, RevisionStub? Stub)? HeldFacts(EntityRef entity, RegisterState rows, ValueMap<EntityId, PurgeRecord> set)
    {
        if (entity.Kind.IsRevisionKind)
        {
            if (rows.Revisions.TryGetValue(entity.Id, out var revision))
            {
                return (revision.Owner, new RevisionStub(entity, new RevisionGraphFields(revision.Owner, revision.Parent, revision.MergedFrom), revision.Hlc, revision.Origin));
            }

            if (set.TryGetValue(entity.Id, out var held) && held.Stub is { } kept)
            {
                return (kept.Graph.Owner, kept);
            }

            foreach (var change in Store.Records.Where(r => r.Envelope.EntityId == entity.Id && r.Envelope.EntityType == entity.Kind).OrderBy(r => r.Arrival).Select(r => r.Envelope))
            {
                if (change.PurgedRevision is { } stub)
                {
                    return (stub.Graph.Owner, stub);
                }

                if (change.RevisionGraph is { } graph)
                {
                    return (graph.Owner, new RevisionStub(entity, graph, change.Hlc, change.Coordinates));
                }
            }

            return Store.RemovedRows.TryGetValue(entity.Id, out var removed) && removed.Stub is { } recorded ? (removed.Owner, recorded) : null;
        }

        if (rows.Attachments.TryGetValue(entity.Id, out var attachment))
        {
            return (attachment.Page, null);
        }

        foreach (var change in Store.Records.Where(r => r.Envelope.EntityId == entity.Id && r.Envelope.EntityType == EntityKind.Attachment).OrderBy(r => r.Arrival).Select(r => r.Envelope))
        {
            if (change.PurgeRoot is { } root)
            {
                return (root, null);
            }

            if (change.PurgeScope.Entities.Where(e => e.Kind == EntityKind.Page).Cast<EntityRef?>().FirstOrDefault() is { } page)
            {
                return (page, null);
            }
        }

        // X-6 (decision 78, M70): the purge row of an attachment does not name its page, as a revision's names what it belonged to, so a site that holds of an
        // attachment only its purge row, as one seeded after the purge, cannot name what another purge of it carries: it is as of something it never held.
        return Store.RemovedRows.TryGetValue(entity.Id, out var gone) ? (gone.Owner, null) : null;
    }

    // ---- Writing a purge --------------------------------------------------------------------------------------------

    /// <summary>X-1, X-6, D-9: appends the purge of one entity: its reason in the payload, its removal version, its root, and a revision's stub.</summary>
    private ChangeRef? PurgeEntity(Transaction tx, RegisterState rows, ValueMap<EntityId, PurgeRecord> set, EntityRef entity, PurgeReason reason, string? text)
    {
        RevisionStub? stub = null;
        var root = entity;
        if (entity.Kind.IsRevisionKind || entity.Kind == EntityKind.Attachment)
        {
            if (HeldFacts(entity, rows, set) is not { } facts)
            {
                return null;
            }

            stub = facts.Stub;
            root = facts.Root;
        }

        var body = new JsonObject { ["Reason"] = reason.ToString() };
        if (text is not null)
        {
            body["Text"] = text;
        }

        return tx.Add(
            entity.Kind,
            entity.Id,
            OperationKind.Purge,
            body,
            purge: new PurgeFields(Recomputation.RemovalVersionOf(Build, entity.Kind), root, stub),
            noActor: reason == PurgeReason.OwnerDelete);
    }

    private static bool Purgeable(EntityRef entity) => entity.Kind.IsPurgeable;

    /// <summary>
    /// X-4, X-7, X-8: one step of an expunge, in a transaction of its own. A project's pages and documents are
    /// purged one by one, then the project, looking again until it holds nothing more. Returns the outcome when
    /// the expunge is finished or refused, and null while there is more to do.
    /// </summary>
    public WriteOutcome<ExpungeResult>? ExpungeStep(Expunge write, ExpungeState state)
    {
        state.StoppedHere = false;
        if (!state.Started)
        {
            if (ReadOnlyRefusal() is { } readOnly)
            {
                return new WriteOutcome<ExpungeResult>(default, readOnly, ValueList<ChangeRef>.Empty);
            }

            // X-7, X-8 (decision 73): an expunge carries a reason, and one that is empty or blank is none: the expunge, or the request for a principal's conversations,
            // is refused as invalid at its check and keeps nothing. So is a request whose period ends before it begins.
            if (string.IsNullOrWhiteSpace(write.Reason)
                || (write.Target is ExpungeTarget.ConversationsOf { ActiveFrom: { } begins, ActiveTo: { } ends } && ends < begins))
            {
                return new WriteOutcome<ExpungeResult>(default, new Refusal(RefusalKind.Invalid), ValueList<ChangeRef>.Empty);
            }

            var rows = Rows();
            var set = Recomputation.PurgeSet(Counted().Where(r => r.Envelope.Operation == OperationKind.Purge), Store.BaseRows);
            if (write.Target is ExpungeTarget.Entities entities)
            {
                // X-6: a row gone with its page is still known by what the site recorded. A revision, version or attachment is known only where the site can name what
                // its purge carries (X-7, decision 78, M70): its purge row alone is not enough for an attachment, whose row does not name its page.
                bool Known(EntityRef e) => Purgeable(e)
                    && ((e.Kind.IsRevisionKind || e.Kind == EntityKind.Attachment) ? HeldFacts(e, rows, set) is not null : set.ContainsKey(e.Id) || Recomputation.ExistingInRows(rows).Contains(e));

                // X-7 (decision 74): an expunge that names no entity has nothing to purge, and its audit event would record an expunge that was none: it is refused as
                // invalid at its check and keeps nothing.
                if (entities.Targets.Count == 0 || entities.Targets.Any(t => !Known(t)))
                {
                    return new WriteOutcome<ExpungeResult>(default, new Refusal(RefusalKind.Invalid), ValueList<ChangeRef>.Empty);
                }

                // X-7 (round fourteen, M9: l20): the purges are issued in three classes, first every named entity that is not a page, a document or a project, then
                // the pages and documents, then the projects, each class in the order named; an entity named twice is purged once. Every named entity has a purge of
                // its own: a page named with its project is purged as named, not again as the project's content.
                static int Class(EntityRef e) => e.Kind == EntityKind.Project ? 2 : e.Kind == EntityKind.Page || e.Kind == EntityKind.Document ? 1 : 0;
                var named = entities.Targets.Distinct().ToList();
                state.Targets = new Queue<EntityRef>(named.Where(e => Class(e) == 0).Concat(named.Where(e => Class(e) == 1)).Concat(named.Where(e => Class(e) == 2)));
            }
            else if (write.Target is ExpungeTarget.ConversationsOf of)
            {
                if (!rows.Principals.ContainsKey(of.Principal.Id) && !set.ContainsKey(of.Principal.Id))
                {
                    return new WriteOutcome<ExpungeResult>(default, new Refusal(RefusalKind.Invalid), ValueList<ChangeRef>.Empty); // D-1: it names an entity the site does not hold.
                }

                state.Targets = ConversationsToPurge(of, rows);
            }

            state.Started = true;
        }
        else
        {
            if (write.Target is ExpungeTarget.ConversationsOf again && state.Stopped is null)
            {
                // X-8 (decision 73): the request looks again after each purge, until it finds none, so that a conversation created at the issuing site while its purges
                // ran is purged with the rest. Only what it still did not find is left for its audit event's flag.
                state.Targets = ConversationsToPurge(again, Rows());
            }

            if (state.Stopped is null && state.Targets.Count > 0 && ReadOnlyRefusal() is { } stopped)
            {
                // X-7: the site began to refuse writes meanwhile: the purges that committed are kept and the rest are not issued.
                state.Stopped = stopped;
                state.StoppedHere = true;
                state.Targets.Clear();
                return null;
            }
        }

        var current = Rows();
        var currentSet = Recomputation.PurgeSet(Counted().Where(r => r.Envelope.Operation == OperationKind.Purge), Store.BaseRows);
        if (state.Targets.Count > 0)
        {
            var target = state.Targets.Peek();
            EntityRef next = target;
            if (target.Kind == EntityKind.Project && write.Target is ExpungeTarget.Entities)
            {
                var held = current.Pages.Values.Where(p => p.ProjectId.Value == target).OrderBy(p => p.Page.Id, IdentifierOrder.Entities).Select(p => p.Page)
                    .Concat(current.Documents.Values.Where(d => d.ProjectId.Value == target).OrderBy(d => d.Document.Id, IdentifierOrder.Entities).Select(d => d.Document))
                    .ToList();
                if (held.Count > 0)
                {
                    next = held[0];
                }
            }

            var tx = Begin(write.Actor);
            if (PurgeEntity(tx, current, currentSet, next, PurgeReason.Expunge, write.Reason) is not null)
            {
                state.Changes.AddRange(tx.Changes); // round seventeen (M34): every change the step logged, in order, an acceptance's event before the purge included.
                state.Purged.Add(next);
                state.Last = tx.Hlc;
                if (next == target)
                {
                    state.Targets.Dequeue();
                }

                return null;
            }

            return new WriteOutcome<ExpungeResult>(default, new Refusal(RefusalKind.Invalid), ValueList<ChangeRef>.Empty);
        }

        if (!state.AuditDone && ReadOnlyRefusal() is { } refusing)
        {
            // X-7: the audit event is a write of its own, after the purges, so the site can begin to refuse writes between the last purge and it (round fourteen, F-R1b).
            // Where the site does not accept that write, the expunge stops with the refusal that stopped it (the first one met) and writes no audit event: the purge rows
            // record who expunged and why, and the expunge issued again is audited.
            state.Stopped ??= refusing;
            state.AuditDone = true;
        }

        if (!state.AuditDone)
        {
            var tx = Begin(write.Actor);
            if (write.Target is ExpungeTarget.ConversationsOf of)
            {
                var extra = new JsonObject { ["Principal"] = Payload.Ref(of.Principal) };
                if (of.Kind is { } kind)
                {
                    extra["LimitKind"] = kind.ToString();
                }

                if (of.ActiveFrom is { } from)
                {
                    extra["From"] = from.UtcTicks;
                }

                if (of.ActiveTo is { } to)
                {
                    extra["To"] = to.UtcTicks;
                }

                AddAudit(tx, AuditClass.Administrative, AuditActions.ConversationsOfExpunged, of.Principal, extra);
            }
            else
            {
                // X-7: the audit event targets the entity the administrator named and names the purges in its details.
                var named = (write.Target as ExpungeTarget.Entities)?.Targets.ToList() ?? [];
                AddAudit(
                    tx,
                    AuditClass.Administrative,
                    AuditActions.Expunge,
                    named.Count == 1 ? named[0] : null,
                    new JsonObject
                    {
                        ["Text"] = write.Reason,
                        ["Named"] = new JsonArray([.. named.Select(p => (JsonNode?)JsonValue.Create(Payload.Ref(p)))]),
                        ["Purges"] = new JsonArray([.. state.Purged.Select(p => (JsonNode?)JsonValue.Create(Payload.Ref(p)))]),
                    });
            }

            state.Changes.AddRange(tx.Changes);
            state.Last = tx.Hlc;
            state.AuditDone = true;
        }

        // The contract (WriteOutcome.Hlc, round fourteen, F-R1a): a refused write shows no HLC, a stopped expunge included; each change it committed keeps its own on its ChangeRef.
        return new WriteOutcome<ExpungeResult>(new ExpungeResult(new ValueList<EntityRef>(state.Purged)), state.Stopped, new ValueList<ChangeRef>(state.Changes))
        {
            Hlc = state.Stopped is null ? state.Last : null,
        };
    }

    // ---- Conversations (X-8) -----------------------------------------------------------------------------------------

    /// <summary>
    /// X-8, X-4: the conversations of a request's principal the site holds now and that fall within its limits, in the order the request purges them: by their CreatedHlc,
    /// then by identifier. Read again before each purge (decision 73).
    /// </summary>
    private Queue<EntityRef> ConversationsToPurge(ExpungeTarget.ConversationsOf of, RegisterState rows)
    {
        var times = ConversationTimes(Counted(), rows);
        return new Queue<EntityRef>(rows.Conversations.Values
            .Where(c => c.Owner == of.Principal && WithinLimits(c, of.Kind, of.ActiveFrom, of.ActiveTo, times))
            .OrderBy(c => c.CreatedHlc).ThenBy(c => c.Conversation.Id, IdentifierOrder.Entities)
            .Select(c => c.Conversation));
    }

    private WriteOutcome<Done> DeleteConversation(DeleteConversation write)
    {
        var rows = Rows();
        var set = Recomputation.PurgeSet(Counted().Where(r => r.Envelope.Operation == OperationKind.Purge), Store.BaseRows);
        if (!rows.Conversations.ContainsKey(write.Conversation.Id) && !set.ContainsKey(write.Conversation.Id))
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        // X-8: the owner's delete is a purge, final at once, with no actor recorded; an activity audit event follows.
        var tx = Begin(write.Actor);
        PurgeEntity(tx, rows, set, write.Conversation, PurgeReason.OwnerDelete, null);
        AddAudit(tx, AuditClass.Activity, AuditActions.ConversationDeleted, write.Conversation);
        return tx.Done(default(Done));
    }

    private WriteOutcome<Done> DismissFlag(DismissConversationFlag write)
    {
        if (!FlaggedNow().Contains(new FlaggedConversation(write.Conversation, write.Request)))
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        var tx = Begin(write.Actor);
        AddAudit(
            tx,
            AuditClass.Administrative,
            AuditActions.ConversationFlagDismissed,
            write.Conversation,
            new JsonObject { ["Conversation"] = Payload.Ref(write.Conversation), ["Request"] = Payload.Ref(write.Request) });
        return tx.Done(default(Done));
    }

    /// <summary>
    /// X-8, decision 61 (l39): the times a conversation falls within: when each of its messages was written (the origin's CreatedAt). Its creation is not one: a
    /// conversation with no message falls within no period, and only a request without a period purges or flags it. Round fourteen (F-36): read from the message rows
    /// the site holds, whether or not their changes are still in the log (K-1) or ever were (a seed).
    /// </summary>
    private Dictionary<EntityId, List<DateTimeOffset>> ConversationTimes(IEnumerable<ChangeRecord> counted, RegisterState rows)
    {
        var written = HeldMessageTimes(counted);
        var times = new Dictionary<EntityId, List<DateTimeOffset>>();
        foreach (var message in rows.Messages.Values)
        {
            if (written.TryGetValue(message.Message.Id, out var at))
            {
                if (!times.TryGetValue(message.Conversation.Id, out var list))
                {
                    times[message.Conversation.Id] = list = [];
                }

                list.Add(at.WrittenAt);
            }
        }

        return times;
    }

    /// <summary>X-8 (round fourteen, F-36): each message's conversation and when it was written: from its change where the log holds it, else from what the site kept of the row.</summary>
    private Dictionary<EntityId, (EntityId Conversation, DateTimeOffset WrittenAt)> HeldMessageTimes(IEnumerable<ChangeRecord> counted)
    {
        var written = new Dictionary<EntityId, (EntityId Conversation, DateTimeOffset WrittenAt)>(Store.MessagesWritten);
        foreach (var record in counted.Where(r => r.Envelope.EntityType == EntityKind.Message && r.Envelope.Operation == OperationKind.Create && !r.Envelope.IsStub))
        {
            written[record.Envelope.EntityId] = (Payload.Reference(record.Body, "Conversation").Id, record.Envelope.CreatedAt);
        }

        return written;
    }

    /// <summary>X-8 (round fourteen, F-36): each audit event's details: from its change where the log holds it, else from what the site kept of the row.</summary>
    private Dictionary<EntityId, JsonObject> HeldAuditDetails(IEnumerable<ChangeRecord> counted)
    {
        var details = Store.AuditDetails.ToDictionary(e => e.Key, e => (JsonObject)JsonNode.Parse(e.Value)!);
        foreach (var record in counted.Where(r => r.Envelope.EntityType == EntityKind.AuditEvent && r.Envelope.Operation == OperationKind.Create && !r.Envelope.IsStub))
        {
            details[record.Envelope.EntityId] = record.Body;
        }

        return details;
    }

    /// <summary>
    /// K-1, X-8 (round fourteen, F-36): what a flag reads of a message or an audit event row is kept when pruning folds the row's change away, since the row stays: a flag
    /// is computed from the rows and audit events the site holds, not from its log.
    /// </summary>
    private void KeepWhatFlagsRead(IEnumerable<ChangeRecord> pruned)
    {
        foreach (var record in pruned.Where(r => r.Envelope.Operation == OperationKind.Create && !r.Envelope.IsStub && r.Envelope.Payload is not null))
        {
            if (record.Envelope.EntityType == EntityKind.Message)
            {
                Store.MessagesWritten[record.Envelope.EntityId] = (Payload.Reference(record.Body, "Conversation").Id, record.Envelope.CreatedAt);
            }
            else if (record.Envelope.EntityType == EntityKind.AuditEvent
                && Payload.Str(record.Body, "Action") is AuditActions.ConversationsOfExpunged or AuditActions.ConversationFlagDismissed)
            {
                Store.AuditDetails[record.Envelope.EntityId] = record.Envelope.Payload!;
            }
        }
    }

    private static bool WithinLimits(ConversationView conversation, ConversationKind? kind, DateTimeOffset? from, DateTimeOffset? to, Dictionary<EntityId, List<DateTimeOffset>> times) =>
        (kind is null || conversation.Kind == kind)
        && (from is null && to is null
            || (times.TryGetValue(conversation.Conversation.Id, out var active) && active.Any(t => (from is null || t >= from) && (to is null || t <= to))));

    /// <summary>
    /// X-8: a conversation of the principal of a request that is not purged, whose CreatedHlc is below the
    /// request's HLC and that falls within its limits, is flagged until a further request purges it or a dismissal
    /// naming it and the request clears it.
    /// </summary>
    public IReadOnlyList<FlaggedConversation> FlaggedNow()
    {
        // X-8, round fourteen (F-36): a flag is computed from the rows and audit events the site holds, so pruning the log (K-1) changes no flag.
        var counted = Counted();
        var rows = Recomputation.Registers(counted, Store.BaseRows, Store.BaseHidden);
        var times = ConversationTimes(counted, rows);
        var details = HeldAuditDetails(counted);
        var flagged = new List<FlaggedConversation>();
        var audits = rows.AuditEvents.Values.Where(a => details.ContainsKey(a.AuditEvent.Id)).ToList();
        var dismissals = audits.Where(a => a.Action == AuditActions.ConversationFlagDismissed).Select(a => details[a.AuditEvent.Id]).ToList();
        foreach (var request in audits.Where(a => a.Action == AuditActions.ConversationsOfExpunged))
        {
            var body = details[request.AuditEvent.Id];
            var principal = Payload.Reference(body, "Principal");
            var kind = body["LimitKind"] is { } k ? Enum.Parse<ConversationKind>((string)k!) : (ConversationKind?)null;
            DateTimeOffset? from = body["From"] is { } f ? new DateTimeOffset((long)f!, TimeSpan.Zero) : null;
            DateTimeOffset? to = body["To"] is { } t ? new DateTimeOffset((long)t!, TimeSpan.Zero) : null;
            var requestRef = request.AuditEvent;
            foreach (var conversation in rows.Conversations.Values.Where(c => c.Owner == principal && c.CreatedHlc < request.Hlc && WithinLimits(c, kind, from, to, times)))
            {
                var dismissed = dismissals.Any(d => Payload.ReferenceOrNull(d, "Conversation") == conversation.Conversation
                    && Payload.ReferenceOrNull(d, "Request") == requestRef);
                if (!dismissed)
                {
                    flagged.Add(new FlaggedConversation(conversation.Conversation, requestRef));
                }
            }
        }

        return flagged;
    }

    // ---- Observations of text (FindText) and removals ------------------------------------------------------------------

    /// <summary>A naive scan of everything a store holds: every text of every row, and every stored change's payload.</summary>
    public static TextOccurrences FindText(ReferenceStore store, string marker)
    {
        var found = new List<TextOccurrence>();
        var build = store.Build ?? SiteBuild.Current;
        Scan(Recomputation.Registers(Recomputation.Counted(store.Records, store.BaseRows, build), store.BaseRows, store.BaseHidden), "Row", marker, found);
        foreach (var record in store.Records)
        {
            if (record.LogRow.Payload is { } payload && payload.Contains(marker, StringComparison.Ordinal))
            {
                var change = record.Envelope;
                found.Add(new TextOccurrence("Change.Payload") { Change = new ChangeRef(change.Id, change.Coordinates, change.Hlc) });
            }
        }

        ScanChunks(store.Chunks, marker, found);
        return new TextOccurrences(new ValueList<TextOccurrence>(found));
    }

    /// <summary>
    /// The contract (FindText; decision 73, M53): the chunk rows a site holds are a place text is stored, named by the data model's table and column, <c>Chunk.Text</c>, each
    /// with the chunk's row.
    /// </summary>
    private static void ScanChunks(IEnumerable<KeyValuePair<EntityId, HeldChunks>> chunks, string marker, List<TextOccurrence> found)
    {
        foreach (var (generation, held) in chunks.OrderBy(c => c.Key))
        {
            for (var ordinal = 0; ordinal < held.Chunks.Count; ordinal++)
            {
                var row = new EntityRef(EntityKind.Chunk, ChunkId(generation, ordinal));
                if (held.Chunks[ordinal].Text.Contains(marker, StringComparison.Ordinal))
                {
                    found.Add(new TextOccurrence("Chunk.Text") { Row = row });
                }

                if (held.Chunks[ordinal].Heading?.Any(h => h?.Contains(marker, StringComparison.Ordinal) ?? false) ?? false)
                {
                    found.Add(new TextOccurrence("Chunk.Heading") { Row = row });
                }
            }
        }
    }

    /// <summary>A seed export: the rows it carries, and the chunk sets it carries (G-6), which are a place text is stored as at a site.</summary>
    public static TextOccurrences FindText(SeedPayload seed, string marker)
    {
        var found = new List<TextOccurrence>();
        Scan(seed.Rows, "Seed", marker, found);
        ScanChunks(seed.Chunks, marker, found);
        return new TextOccurrences(new ValueList<TextOccurrence>(found));
    }

    private static void Scan(object? value, string place, string marker, List<TextOccurrence> found, EntityRef? row = null, int depth = 0)
    {
        if (value is null || depth > 12)
        {
            return;
        }

        switch (value)
        {
            case string text:
                if (text.Contains(marker, StringComparison.Ordinal))
                {
                    found.Add(new TextOccurrence(place) { Row = row });
                }

                return;
            case EntityRef or EntityId or Guid or Hlc or Coordinates or DateTimeOffset or TimeSpan or ContentHash:
                return;
        }

        var type = value.GetType();
        if (type.IsPrimitive || type.IsEnum)
        {
            return;
        }

        if (value is IEnumerable items)
        {
            foreach (var item in items)
            {
                var entryType = item?.GetType();
                if (entryType is { IsGenericType: true } && entryType.GetGenericTypeDefinition() == typeof(KeyValuePair<,>))
                {
                    Scan(entryType.GetProperty("Value")!.GetValue(item), place, marker, found, row, depth + 1);
                }
                else
                {
                    Scan(item, place, marker, found, row, depth + 1);
                }
            }

            return;
        }

        var self = type.GetProperties().Where(p => p.PropertyType == typeof(EntityRef) && p.GetIndexParameters().Length == 0)
            .Select(p => (EntityRef?)p.GetValue(value)).FirstOrDefault() ?? row;
        foreach (var property in type.GetProperties().Where(p => p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract"))
        {
            Scan(property.GetValue(value), place + "." + property.Name, marker, found, self, depth + 1);
        }
    }
}
