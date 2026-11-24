using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Projections;

namespace Alexandria.Replication.Apply;

/// <summary>
/// What became of one received change: the disposition recorded for it, or the reason it waits in
/// the buffer, exactly one of the two; and whether it passed the skew check and so moved the clock
/// (T-3).
/// </summary>
public sealed record ReceivedChange(ChangeId Id, Coordinates Coordinates, Hlc Hlc, ChangeType Type)
{
    public ChangeDisposition? Disposition { get; init; }

    public BufferReason? Buffered { get; init; }

    public bool MovedClock { get; init; }

    /// <summary>For a change waiting for dependencies: the entities still absent (D-1).</summary>
    public ValueSet<EntityRef> MissingDependencies { get; init; } = ValueSet<EntityRef>.Empty;
}

/// <summary>
/// Admission and judgement of received changes in the fixed order of D-7, inside one transaction
/// under the exclusion that allocates sequences, so that every read a decision makes is of a state
/// no other write can change before this one commits (T-2). A change admitted is stored, with its
/// disposition or, while it waits, in the buffer; what its own rule writes is written beside it.
/// Each change is flushed into the transaction before the next is judged, so that a later change of
/// the batch sees what an earlier one created.
/// </summary>
internal sealed class Receiver(ApplyContext context, BuildProfile build, TimeSpan skewBound, DateTimeOffset now, RunningTime runTime)
{
    private readonly HashSet<OriginStream> _touched = [];

    /// <summary>Buffered changes that a purge applied in this transaction turned into stubs, not yet reported (X-5).</summary>
    private readonly List<ReceivedChange> _releasedByPurges = [];

    /// <summary>The streams whose buffered changes moved, for their applied watermarks (D-5).</summary>
    public IReadOnlySet<OriginStream> Touched => _touched;

    private ISiteWriter Data => context.Data;

    private CancellationToken Cancel => context.CancellationToken;

    /// <summary>Admits a received change or turns it away, and judges it if admitted (D-7).</summary>
    public async Task<ReceivedChange> Receive(ChangeEnvelope change)
    {
        ArgumentNullException.ThrowIfNull(change);

        // Admission, in its order. 1: above the fence of a retired incarnation (I-2).
        if (await IsAboveFence(change))
        {
            return await RejectAtAdmission(change, RejectionReason.AboveFence);
        }

        // 2: already seen by its identifier: replayed, and not stored again.
        if (await Data.ChangeById(change.Id, Cancel) is not null)
        {
            return Outcome(change, ChangeDisposition.Replayed, moved: false);
        }

        // 3: its coordinates held in the log under another identifier: the fault I-9 prevents.
        if (await Data.ChangeAt(change.Coordinates, Cancel) is not null)
        {
            return await RejectAtAdmission(change, RejectionReason.CoordinatesReused);
        }

        // 4: at or below the received cursor of its stream with no log row left to compare.
        var cursor = await Data.Cursor(change.Coordinates.Stream, Cancel);
        if (cursor is not null && change.Coordinates.Sequence <= cursor.ReceivedSequence)
        {
            return Outcome(change, ChangeDisposition.Replayed, moved: false);
        }

        // Admitted. A rejection of this change as above a fence was not a fault: the fence has risen
        // since (I-3), as D-5 allows for, so its record and the alert on it go (lead's ruling). A
        // rejection for any other reason stands for good.
        if (await Data.Rejection(change.Id, Cancel) is { Reason: RejectionReason.AboveFence })
        {
            await Data.RemoveRejection(change.Id, Cancel);
        }

        // The form this site stores and applies the change in (X-5, X-7), where this build can read
        // it: a citation of a source purged here has blank quoted text, and a message that drew on an
        // expunged source is redacted, in the row and in the payload. One this build cannot read is
        // stored as it came and its form is derived when it is judged again (JudgeAgain). A no-op of
        // X-2 is stored as its stub, so that content purged before it arrived is not kept in the log.
        var stored = await PurgeForms.Stored(Data, change, build, Cancel);
        var verdict = await Judge(stored);
        var kept = verdict.Disposition?.Kind == DispositionKind.NoOpPurged ? stored.ToStub() : stored;
        Data.AddChange(ChangeRow.From(kept, now, runTime, verdict.Disposition));
        await Record(kept, verdict, firstBuffered: true);
        await Data.Flush(Cancel);
        return verdict;
    }

    /// <summary>The buffered changes the purges applied so far turned into stubs, which left the buffer (X-5); and forgets them.</summary>
    public IReadOnlyList<ReceivedChange> TakeReleasedByPurges()
    {
        var released = _releasedByPurges.ToList();
        _releasedByPurges.Clear();
        return released;
    }

    /// <summary>
    /// Judges the whole buffer again, in the order of streams and sequences, until a pass lets no
    /// change leave: what every exchange does, one that is only a handshake included (T-4).
    /// </summary>
    public async Task<IReadOnlyList<ReceivedChange>> JudgeBufferAgain()
    {
        var left = new List<ReceivedChange>();
        bool moved;
        do
        {
            moved = false;
            foreach (var entry in await Data.Buffer(Cancel))
            {
                if (await JudgeAgain(entry) is { } outcome)
                {
                    left.Add(outcome);
                    moved = true;
                }
            }
        }
        while (moved);

        left.AddRange(TakeReleasedByPurges());
        context.Arrived.Clear();
        return left;
    }

    /// <summary>
    /// Judges again, in coordinate order, the changes of one stream held for skew, before a batch of
    /// that stream is judged (T-4, D-7): a later change of a stream must not pass the skew check while
    /// an earlier one is held by it, and the reference time may have moved since the earlier one was
    /// deferred. Once per batch is enough: within a stream HLCs rise with sequences (T-2), and inside
    /// a batch only a change that passes moves the reference, so once a change of the batch is
    /// deferred nothing later in it can pass. Returns what left the buffer.
    /// </summary>
    public async Task<IReadOnlyList<ReceivedChange>> JudgeSkewAgain(OriginStream stream)
    {
        var left = new List<ReceivedChange>();
        foreach (var entry in await Data.Buffer(Cancel))
        {
            if (entry.Stream != stream || entry.Reason != BufferReason.ClockSkew)
            {
                continue;
            }

            if (await JudgeAgain(entry) is { } outcome)
            {
                left.Add(outcome);
            }
        }

        left.AddRange(TakeReleasedByPurges());
        return left;
    }

    /// <summary>
    /// The <c>accept-skew</c> override (T-6): passes every change of <paramref name="origin"/> deferred
    /// for skew through the skew check as it is, in the order of streams and sequences, and does
    /// nothing else. Each one's judgement continues from the check after it (D-7), so one of an
    /// unknown type then waits as unknown and one whose dependencies are absent waits for them, and
    /// the clock takes the HLC of each (T-3). What a change it applied makes exist releases what
    /// waits for it, as after any batch (D-1). Returns what left the buffer and how many were passed.
    /// </summary>
    public async Task<(IReadOnlyList<ReceivedChange> Left, int Passed)> AcceptSkew(SiteId origin)
    {
        var left = new List<ReceivedChange>();
        var passed = 0;
        foreach (var entry in await Data.Buffer(Cancel))
        {
            if (entry.OriginSite != origin || entry.Reason != BufferReason.ClockSkew)
            {
                continue;
            }

            passed++;
            if (await JudgeAgain(entry, skewAccepted: true) is { } outcome)
            {
                left.Add(outcome);
            }
        }

        left.AddRange(await JudgeWaitingAgain());
        return (left, passed);
    }

    /// <summary>
    /// Judges again the buffered changes that wait for an entity that came to exist in this
    /// transaction, found through the index of what they wait for, and those that wait for what
    /// they create in turn, until none is left to judge (D-1).
    /// </summary>
    public async Task<IReadOnlyList<ReceivedChange>> JudgeWaitingAgain()
    {
        var left = new List<ReceivedChange>();
        while (context.Arrived.Count != 0)
        {
            var arrived = context.Arrived.ToList();
            context.Arrived.Clear();
            var waiting = new HashSet<ChangeId>();
            foreach (var entity in arrived)
            {
                waiting.UnionWith(await Data.WaitingFor(entity, Cancel));
            }

            if (waiting.Count == 0)
            {
                continue;
            }

            foreach (var entry in (await Data.Buffer(Cancel)).Where(e => waiting.Contains(e.ChangeId)))
            {
                if (await JudgeAgain(entry) is { } outcome)
                {
                    left.Add(outcome);
                }
            }
        }

        left.AddRange(TakeReleasedByPurges());
        return left;
    }

    /// <summary>
    /// Moves the received cursor of a stream over the changes of a batch that follow it without a
    /// gap (D-5): stored, applied or buffered, or turned away at admission as held already or for
    /// reused coordinates. The caller gives no change rejected above a fence, nor any after it.
    /// </summary>
    public async Task AdvanceReceived(OriginStream stream, IEnumerable<ChangeEnvelope> batch)
    {
        var cursor = await Data.Cursor(stream, Cancel);
        var received = cursor?.ReceivedSequence ?? Sequence.Zero;
        foreach (var sequence in batch.Where(c => c.Coordinates.Stream == stream).Select(c => c.Coordinates.Sequence).Order())
        {
            if (sequence.Value == received.Value + 1)
            {
                received = sequence;
            }
        }

        if (cursor is null || received > cursor.ReceivedSequence)
        {
            await Data.Put(
                new ReplicationCursorRow
                {
                    OriginSite = stream.Site,
                    OriginIncarnation = stream.Incarnation,
                    ReceivedSequence = received,
                    AppliedWatermark = cursor?.AppliedWatermark ?? Sequence.Zero,
                    AppliedCreatedAt = cursor?.AppliedCreatedAt,
                },
                Cancel);
            await Data.Flush(Cancel);
        }

        _touched.Add(stream);
    }

    /// <summary>
    /// Sets the applied watermark of every stream touched: the highest sequence below which nothing
    /// is buffered, never past the received cursor (D-5), with the creation time of the change at
    /// it, from which lag is read (T-7).
    /// </summary>
    public Task UpdateWatermarks() => Watermarks.Update(Data, _touched, Cancel);

    /// <summary>
    /// The order of judgement of an admitted change (D-7): the purge check, the skew check, an
    /// unknown type, dependencies, and then its own rule. The clock takes the HLC of every change
    /// that passed the skew check, whatever becomes of it (T-3); a change deferred for skew leaves it
    /// where it was. <paramref name="skewAccepted"/> is the override's pass through the check (T-6).
    /// </summary>
    private async Task<ReceivedChange> Judge(ChangeEnvelope change, bool skewAccepted = false)
    {
        // 1. The purge check (X-2): a stub is a no-op wherever it is received, even where the purge
        //    that caused it is known already; a whole change with a purged entity in its scope is a
        //    recorded no-op, whatever else it names. Neither is buffered, for skew or for anything
        //    else, and neither moves the clock (T-3). A purge is never either: its scope is empty.
        if (change.IsStub)
        {
            return Outcome(change, ChangeDisposition.NoOpStub, moved: false);
        }

        if (await PurgedInScope(change))
        {
            return Outcome(change, ChangeDisposition.NoOpPurged, moved: false);
        }

        // 2. The skew check (T-4): more than the bound ahead of the reference time, the later of the
        //    wall clock and the physical component of the site's HLC, is deferred, unaltered and
        //    without moving the clock; exactly the bound is accepted. A change that passes moves the
        //    clock before anything else is judged, and records the origin that carried it (T-3, T-8).
        if (!skewAccepted && context.Counter.IsBeyondSkewBound(change.Hlc, now, skewBound))
        {
            return Waiting(change, BufferReason.ClockSkew, ValueSet<EntityRef>.Empty, moved: false);
        }

        context.Counter = context.Counter.Observed(change.Hlc, now);

        // 3. An unknown type, operation or removal version (D-9); and a change of a known type whose
        //    payload this build cannot read, which it does not know how to apply either. Nothing
        //    reads the payload before this.
        if (build.RuleOf(change) is not { } rule || !rule.CanRead(change))
        {
            return Waiting(change, BufferReason.UnknownOperation, ValueSet<EntityRef>.Empty, moved: true);
        }

        // 4. Dependencies (D-1): what the change names, and for a change that is not a creation its
        //    own row. Satisfied by a row live or tombstoned, or by the purge set (D-2).
        var missing = await Missing(change, rule);
        if (missing.Count != 0)
        {
            return Waiting(change, BufferReason.MissingDependencies, missing, moved: true);
        }

        // 5. Its own rule, and then the projections of what it wrote, in the same transaction (P-1).
        //    A purge also turns the log rows and the buffered changes of its entity into stubs (X-5).
        context.TakeWritten();
        var disposition = await rule.Apply(context, change);
        await Data.Flush(Cancel);
        if (change.Operation == OperationKind.Purge)
        {
            foreach (var left in await PurgeLog.Apply(Data, change, build, Cancel))
            {
                _releasedByPurges.Add(left);
                _touched.Add(left.Coordinates.Stream);
            }
        }

        await IncrementalProjection.Update(Data, context.TakeWritten(), Cancel);
        return Outcome(change, disposition, moved: true);
    }

    /// <summary>Whether an entity of the change's purge scope is in the purge set here (X-2, X-9).</summary>
    private async Task<bool> PurgedInScope(ChangeEnvelope change)
    {
        foreach (var entity in change.PurgeScope.Entities)
        {
            if (await context.Find<PurgedEntityRow>(entity.Id) is not null)
            {
                return true;
            }
        }

        return false;
    }

    private async Task<ReceivedChange?> JudgeAgain(BufferedChangeRow entry, bool skewAccepted = false)
    {
        // A purge applied earlier in this pass may have turned it into a stub and let it go (X-5).
        if (await Data.BufferedEntry(entry.ChangeId, Cancel) is null)
        {
            return null;
        }

        var row = await Data.ChangeById(entry.ChangeId, Cancel)
            ?? throw new InvalidOperationException($"The buffered change {entry.ChangeId} has no row in the log.");

        // The form it is stored and applied in, derived again from the purge set as it stands (X-5,
        // X-7): a change this build could not read when it arrived, as one waiting as unknown (D-9),
        // was never judged against the purge set, and a purge applied while it waited could not
        // rewrite it. The log keeps the form derived, in this transaction, whatever the verdict.
        var change = await PurgeForms.Stored(Data, row.ToEnvelope(), build, Cancel);
        if (change.Payload != row.Payload)
        {
            row = row with { Payload = change.Payload };
            Data.ReplaceChange(row);
            await Data.Flush(Cancel);
        }

        var verdict = await Judge(change, skewAccepted);
        if (verdict.Buffered is { } reason)
        {
            var missing = verdict.MissingDependencies;
            if (reason != entry.Reason || !missing.Equals(entry.MissingDependencies))
            {
                // A change released from skew deferral or from unknown buffering that waits on for
                // another reason has waited for that reason only from now: time buffered for skew or
                // as unknown never counts towards lost history (D-10). Otherwise the time it was
                // first buffered stays.
                var updated = entry with { Reason = reason, MissingDependencies = missing };
                if (entry.Reason is BufferReason.ClockSkew or BufferReason.UnknownOperation)
                {
                    updated = updated with { ReceivedAt = now, BufferedRunTime = runTime };
                }

                await Data.Put(updated, Cancel);
                await Data.Flush(Cancel);
            }

            return null;
        }

        await Data.Unbuffer(entry.ChangeId, Cancel);
        var kept = verdict.Disposition?.Kind == DispositionKind.NoOpPurged ? row.AsStub() : row;
        Data.ReplaceChange(kept.WithDisposition(verdict.Disposition));
        await Record(change, verdict, firstBuffered: false);
        await Data.Flush(Cancel);
        _touched.Add(change.Coordinates.Stream);
        return verdict;
    }

    private async Task<ValueSet<EntityRef>> Missing(ChangeEnvelope change, ChangeRule rule)
    {
        var needed = rule.IsCreation(change) ? change.Dependencies : change.Dependencies.Add(change.Entity);
        var missing = new List<EntityRef>();
        foreach (var entity in needed)
        {
            if (!await Exists(entity) && await context.Find<PurgedEntityRow>(entity.Id) is null)
            {
                missing.Add(entity);
            }
        }

        return new ValueSet<EntityRef>(missing);
    }

    /// <summary>Whether an entity exists here as a row (D-2). An entity of a kind this build keeps no table for does not.</summary>
    private async Task<bool> Exists(EntityRef entity)
    {
        var id = entity.Id;
        var kind = entity.Kind;
        return kind == EntityKind.Project ? await context.Find<ProjectRow>(id) is not null
            : kind == EntityKind.Page ? await context.Find<PageRow>(id) is not null
            : kind == EntityKind.PageRevision ? await context.Find<PageRevisionRow>(id) is not null
            : kind == EntityKind.Document ? await context.Find<DocumentRow>(id) is not null
            : kind == EntityKind.DocumentVersion ? await context.Find<DocumentVersionRow>(id) is not null
            : kind == EntityKind.Attachment ? await context.Find<AttachmentRow>(id) is not null
            : kind == EntityKind.Label ? await context.Find<LabelRow>(id) is not null
            : kind == EntityKind.LabelAssignment ? await context.Find<LabelAssignmentRow>(id) is not null
            : kind == EntityKind.ProjectMembership ? await context.Find<ProjectMembershipRow>(id) is not null
            : kind == EntityKind.LocalGroupMembership ? await context.Find<LocalGroupMembershipRow>(id) is not null
            : kind == EntityKind.RoleAssignment ? await context.Find<RoleAssignmentRow>(id) is not null
            : kind == EntityKind.Principal ? await context.Find<PrincipalRow>(id) is not null
            : kind == EntityKind.LocalCredential ? await context.Find<LocalCredentialRow>(id) is not null
            : kind == EntityKind.ModelProfile ? await context.Find<ModelProfileRow>(id) is not null
            : kind == EntityKind.ProjectModelPolicy ? await context.Find<ProjectModelPolicyRow>(id) is not null
            : kind == EntityKind.ProjectModelPolicyEntry ? await context.Find<ProjectModelPolicyEntryRow>(id) is not null
            : kind == EntityKind.ModelProfileAccess ? await context.Find<ModelProfileAccessRow>(id) is not null
            : kind == EntityKind.ModelProfileAccessEntry ? await context.Find<ModelProfileAccessEntryRow>(id) is not null
            : kind == EntityKind.Conversation ? await context.Find<ConversationRow>(id) is not null
            : kind == EntityKind.Message ? await context.Find<MessageRow>(id) is not null
            : kind == EntityKind.AuditEvent ? await context.Find<AuditEventRow>(id) is not null
            : kind == EntityKind.Setting ? await context.Find<GlobalSettingRow>(id) is not null
            : kind == EntityKind.Site && await context.Find<SiteRow>(id) is not null;
    }

    /// <summary>Whether a change is of a retired incarnation of its site, above that incarnation's fence (I-2).</summary>
    private async Task<bool> IsAboveFence(ChangeEnvelope change)
    {
        var site = await context.Find<SiteRow>(new EntityId(change.Coordinates.Origin.Value));
        return site is not null
            && site.RetiredIncarnations.TryGetValue(change.Coordinates.Incarnation, out var fence)
            && change.Coordinates.Sequence > fence;
    }

    private async Task<ReceivedChange> RejectAtAdmission(ChangeEnvelope change, RejectionReason reason)
    {
        var rejected = Outcome(change, ChangeDisposition.Rejected(reason), moved: false);
        await Record(change, rejected, firstBuffered: false);
        await Data.Flush(Cancel);
        return rejected;
    }

    /// <summary>Holds a change in the buffer, or records its rejection, which every rejection is (D-7).</summary>
    private async Task Record(ChangeEnvelope change, ReceivedChange verdict, bool firstBuffered)
    {
        if (verdict.Buffered is { } reason && firstBuffered)
        {
            await Data.Put(
                new BufferedChangeRow
                {
                    ChangeId = change.Id,
                    OriginSite = change.Coordinates.Origin,
                    OriginIncarnation = change.Coordinates.Incarnation,
                    Sequence = change.Coordinates.Sequence,
                    Reason = reason,
                    MissingDependencies = verdict.MissingDependencies,
                    ReceivedAt = now,
                    BufferedRunTime = runTime,
                },
                Cancel);
        }

        // One record per rejected change, however often it is fetched and turned away again: the
        // record keeps the first rejection, and a change refused again is not written again.
        if (verdict.Disposition is { Kind: DispositionKind.Rejected, Rejection: { } rejection }
            && await Data.Rejection(change.Id, Cancel) is null)
        {
            await Data.Put(
                new RejectedChangeRow
                {
                    ChangeId = change.Id,
                    OriginSite = change.Coordinates.Origin,
                    OriginIncarnation = change.Coordinates.Incarnation,
                    Sequence = change.Coordinates.Sequence,
                    Hlc = change.Hlc,
                    EntityType = change.EntityType,
                    EntityId = change.EntityId,
                    Operation = change.Operation,
                    Reason = rejection,
                    RejectedAt = now,
                },
                Cancel);
        }
    }

    private static ReceivedChange Waiting(ChangeEnvelope change, BufferReason reason, ValueSet<EntityRef> missing, bool moved) =>
        new(change.Id, change.Coordinates, change.Hlc, change.Type) { Buffered = reason, MovedClock = moved, MissingDependencies = missing };

    private static ReceivedChange Outcome(ChangeEnvelope change, ChangeDisposition disposition, bool moved) =>
        new(change.Id, change.Coordinates, change.Hlc, change.Type) { Disposition = disposition, MovedClock = moved };
}
