using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Derived;
using Alexandria.Replication.Projections;
using Alexandria.Replication.Sites;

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
internal sealed class Receiver
{
    private readonly ApplyContext _context;
    private readonly BuildProfile _build;
    private readonly TimeSpan _skewBound;
    private readonly DateTimeOffset _now;
    private readonly RunningTime _runTime;
    private readonly HashSet<OriginStream> _touched = [];

    public Receiver(ApplyContext context, BuildProfile build, TimeSpan skewBound, DateTimeOffset now, RunningTime runTime)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _build = build ?? throw new ArgumentNullException(nameof(build));
        _skewBound = skewBound;
        _now = now;
        _runTime = runTime;
        context.Now = now;
        context.RunTime = runTime;
    }

    /// <summary>Buffered changes that a purge applied in this transaction turned into stubs, not yet reported (X-5).</summary>
    private readonly List<ReceivedChange> _releasedByPurges = [];

    /// <summary>
    /// The buffered changes that passed the skew check in this transaction, on leaving skew deferral,
    /// and so moved the clock in it (T-3): one that then waits for a dependency, a generation or an
    /// unknown type reports no entry, and its one entry, when it leaves the buffer later in the same
    /// transaction, by its own judging or stubbed by a purge, says that it moved the clock (the
    /// fuzzer's e53 and n61). The flag is of the transaction its entry comes from: one that passed
    /// the check in an earlier transaction leaves the buffer with it false.
    /// </summary>
    private readonly HashSet<ChangeId> _passedSkew = [];

    /// <summary>
    /// The streams a change of which entered the buffer, left it or changed its reason there in this
    /// transaction, for their applied watermarks (D-5), which every caller recomputes before it ends.
    /// </summary>
    public IReadOnlySet<OriginStream> Touched => _touched;

    private ISiteWriter Data => _context.Data;

    private CancellationToken Cancel => _context.CancellationToken;

    /// <summary>Admits a received change or turns it away, and judges it if admitted (D-7).</summary>
    public async Task<ReceivedChange> Receive(ChangeEnvelope change)
    {
        ArgumentNullException.ThrowIfNull(change);

        // Admission, in its order. 1: above the fence of a retired incarnation (I-2).
        if (await IsAboveFence(change))
        {
            return await RejectAtAdmission(change, RejectionReason.AboveFence);
        }

        // Past the fence check, the change is admitted as far as the received cursor goes: the cursor
        // passes it whatever follows, so a fence set in this transaction counts it (I-3).
        await _context.Admitted(change);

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
        var stored = await PurgeForms.Stored(Data, change, _build, Cancel);
        var verdict = await Judge(stored);
        var kept = verdict.Disposition?.Kind == DispositionKind.NoOpPurged ? stored.ToStub() : stored;
        Data.AddChange(ChangeRow.From(kept, _now, _runTime, verdict.Disposition));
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
        _context.Arrived.Clear();
        _context.GenerationEvents.Clear();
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
        foreach (var entry in await Data.BufferedOf(stream, BufferReason.ClockSkew, Cancel))
        {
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
        foreach (var entry in await Data.BufferedOf(origin, BufferReason.ClockSkew, Cancel))
        {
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
    /// they create in turn, until none is left to judge (D-1); and the embedding sets waiting for a
    /// generation of a source one of whose generations was published, embedded or collected in it,
    /// found through the same index, by their source (D-4).
    /// </summary>
    public async Task<IReadOnlyList<ReceivedChange>> JudgeWaitingAgain()
    {
        var left = new List<ReceivedChange>();
        while (_context.Arrived.Count != 0 || _context.GenerationEvents.Count != 0)
        {
            var arrived = _context.Arrived.Concat(_context.GenerationEvents).Distinct().ToList();
            _context.Arrived.Clear();
            _context.GenerationEvents.Clear();
            var waiting = new HashSet<ChangeId>();
            foreach (var entity in arrived)
            {
                waiting.UnionWith(await Data.WaitingFor(entity, Cancel));
            }

            if (waiting.Count == 0)
            {
                continue;
            }

            foreach (var entry in await Data.BufferedEntries(waiting, Cancel))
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
    /// reused coordinates. The caller gives no change rejected above a fence, nor any after it. The
    /// cursor keeps the identifier of the change it reaches, whatever became of it (I-10).
    /// </summary>
    public async Task AdvanceReceived(OriginStream stream, IEnumerable<ChangeEnvelope> batch)
    {
        var cursor = await Data.Cursor(stream, Cancel);
        var received = cursor?.ReceivedSequence ?? Sequence.Zero;
        var receivedId = cursor?.ReceivedChangeId;
        foreach (var change in batch.Where(c => c.Coordinates.Stream == stream).OrderBy(c => c.Coordinates.Sequence))
        {
            if (change.Coordinates.Sequence.Value == received.Value + 1)
            {
                received = change.Coordinates.Sequence;
                receivedId = change.Id;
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
                    ReceivedChangeId = receivedId,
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
    /// it, from which lag is read (T-7). Every transaction that receives or releases changes ends
    /// here, so what was kept of the incarnations of a site whose row it applied is merged first,
    /// after every change it brought and the received cursors moved over them (I-5; decision 86).
    /// </summary>
    public async Task UpdateWatermarks()
    {
        await IncarnationMerge.MergeKept(_context);
        await Watermarks.Update(Data, _touched, Cancel);
    }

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
        if (!skewAccepted && _context.Counter.IsBeyondSkewBound(change.Hlc, _now, _skewBound))
        {
            return Waiting(change, BufferReason.ClockSkew, ValueSet<EntityRef>.Empty, moved: false);
        }

        _context.Counter = _context.Counter.Observed(change.Hlc, _now);

        // 3. An unknown type, operation or removal version (D-9); and a change of a known type whose
        //    payload this build cannot read, which it does not know how to apply either. Nothing
        //    reads the payload before this.
        if (_build.RuleOf(change) is not { } rule || !rule.CanRead(change))
        {
            return Waiting(change, BufferReason.UnknownOperation, ValueSet<EntityRef>.Empty, moved: true);
        }

        //    One that can be read and contradicts itself is no such change: it is rejected before
        //    anything asks for what it names, which a purge its scope left out may have taken (D-7).
        if (rule.ContradictsItself(change))
        {
            return Outcome(change, ChangeDisposition.Rejected(RejectionReason.Fault), moved: true);
        }

        // 4. Dependencies (D-1): what the change names, and for a change that is not a creation its
        //    own row. Satisfied by a row live or tombstoned, or by the purge set (D-2).
        var missing = await Missing(change, rule);
        if (missing.Count != 0)
        {
            return Waiting(change, BufferReason.MissingDependencies, missing, moved: true);
        }

        //    The grounds on which a publication or an embedding set is rejected whatever the site holds,
        //    its source's row apart, which is held by now (D-7): before D-4 discards a set or has it wait.
        if (await rule.Refuses(_context, change) is { } refused)
        {
            return Outcome(change, ChangeDisposition.Rejected(refused), moved: true);
        }

        // 5. Its own rule, and then the projections of what it wrote, in the same transaction (P-1).
        //    A purge also turns the log rows and the buffered changes of its entity into stubs (X-5).
        //    An embedding set its rule says waits for a generation is buffered (D-4 step 9), indexed
        //    by its source, so that a generation of the source published, embedded or collected here
        //    judges it again.
        _context.TakeWritten();
        if (await rule.Waits(_context, change) is { } wait)
        {
            return Waiting(change, wait.Reason, wait.On, moved: true);
        }

        var disposition = await rule.Apply(_context, change);
        await Data.Flush(Cancel);
        if (change.Operation == OperationKind.Purge)
        {
            foreach (var left in await PurgeLog.Apply(Data, change, _build, Cancel))
            {
                // A change stubbed here that left skew deferral earlier in this transaction moved the
                // clock in it, and this is the one entry the transaction gives it (T-3; the lead's
                // addenda to round fourteen). Any other stubbed change moved nothing here.
                _releasedByPurges.Add(left with { MovedClock = _passedSkew.Contains(left.Id) });
                _touched.Add(left.Coordinates.Stream);
            }
        }

        var written = _context.TakeWritten();
        await IncrementalProjection.Update(Data, written, Cancel);
        _context.Activity.Note(written);
        foreach (var source in _context.GenerationEvents)
        {
            _context.Activity.Note(source);
        }

        return Outcome(change, disposition, moved: true);
    }

    /// <summary>
    /// Brings up to date, at the transaction's clocks, since when the generations whose activity the
    /// changes judged in it could have moved have not been active (G-6). Called once, as the
    /// transaction ends.
    /// </summary>
    public Task RefreshActivity() => DerivedActivity.Refresh(Data, _context.Activity, _now, _runTime, Cancel);

    /// <summary>Whether an entity of the change's purge scope is in the purge set here (X-2, X-9).</summary>
    private async Task<bool> PurgedInScope(ChangeEnvelope change)
    {
        foreach (var entity in change.PurgeScope.Entities)
        {
            if (await _context.Find<PurgedEntityRow>(entity.Id) is not null)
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
        var change = await PurgeForms.Stored(Data, row.ToEnvelope(), _build, Cancel);
        if (change.Payload != row.Payload)
        {
            row = row with { Payload = change.Payload };
            Data.ReplaceChange(row);
            await Data.Flush(Cancel);
        }

        var verdict = await Judge(change, skewAccepted);
        if (entry.Reason == BufferReason.ClockSkew)
        {
            if (verdict.MovedClock)
            {
                _passedSkew.Add(entry.ChangeId);
            }
        }
        else if (!_passedSkew.Contains(entry.ChangeId))
        {
            // It passed the skew check, and moved the clock, when it was admitted, or when it left
            // skew deferral in an earlier transaction: a change moves the receiver's clock once (T-3;
            // decision 50, the fuzzer's 74). Only one that left skew deferral in this transaction, and
            // waited for something else before it left the buffer, moved it here.
            verdict = verdict with { MovedClock = false };
        }

        if (verdict.Buffered is { } reason)
        {
            var missing = verdict.MissingDependencies;
            if (reason != entry.Reason || !missing.Equals(entry.MissingDependencies))
            {
                // A change released from skew deferral or from unknown buffering that begins to wait
                // for a missing dependency has waited for that only from now: the bound of lost
                // history runs from when it began to wait for that, and time buffered for skew or as
                // unknown never counts towards it (D-10). A change that passes from one of those two
                // reasons to the other, or to any other, has no bound to restart: the time it was
                // first buffered stays, as it does for every other change of reason (decision 61,
                // the fuzzer's l20).
                var updated = entry with { Reason = reason, MissingDependencies = missing };
                if (reason == BufferReason.MissingDependencies && entry.Reason is BufferReason.ClockSkew or BufferReason.UnknownOperation)
                {
                    updated = updated with { ReceivedAt = _now, BufferedRunTime = _runTime };
                }

                await Data.Put(updated, Cancel);
                await Data.Flush(Cancel);
            }

            // Whether a buffered change holds its stream's applied watermark is its reason's to say
            // (D-4, D-5): one that waits on for another reason has its stream's watermark recomputed
            // in this transaction, as one that enters the buffer or leaves it does. It falls only
            // where a set waiting under step 9 is judged again as unknown, by an older build.
            if (reason != entry.Reason)
            {
                _touched.Add(change.Coordinates.Stream);

                // D-10 (decision 106): a change a seed opened over that stops waiting for a missing
                // dependency, and later waits for one again, begins a new wait, reported at the bound.
                if (entry.Reason == BufferReason.MissingDependencies
                    && await Data.State(Cancel) is { } state && state.OpenedOver.Contains(entry.ChangeId))
                {
                    await Data.Put(state with { OpenedOver = new ValueList<ChangeId>(state.OpenedOver.Where(c => c != entry.ChangeId)) }, Cancel);
                    await Data.Flush(Cancel);
                }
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
            if (!await Exists(entity) && await _context.Find<PurgedEntityRow>(entity.Id) is null)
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
        return kind == EntityKind.Project ? await _context.Find<ProjectRow>(id) is not null
            : kind == EntityKind.Page ? await _context.Find<PageRow>(id) is not null
            : kind == EntityKind.PageRevision ? await _context.Find<PageRevisionRow>(id) is not null
            : kind == EntityKind.Document ? await _context.Find<DocumentRow>(id) is not null
            : kind == EntityKind.DocumentVersion ? await _context.Find<DocumentVersionRow>(id) is not null
            : kind == EntityKind.Attachment ? await _context.Find<AttachmentRow>(id) is not null
            : kind == EntityKind.Label ? await _context.Find<LabelRow>(id) is not null
            : kind == EntityKind.LabelAssignment ? await _context.Find<LabelAssignmentRow>(id) is not null
            : kind == EntityKind.ProjectMembership ? await _context.Find<ProjectMembershipRow>(id) is not null
            : kind == EntityKind.LocalGroupMembership ? await _context.Find<LocalGroupMembershipRow>(id) is not null
            : kind == EntityKind.RoleAssignment ? await _context.Find<RoleAssignmentRow>(id) is not null
            : kind == EntityKind.Principal ? await _context.Find<PrincipalRow>(id) is not null
            : kind == EntityKind.LocalCredential ? await _context.Find<LocalCredentialRow>(id) is not null
            : kind == EntityKind.ModelProfile ? await _context.Find<ModelProfileRow>(id) is not null
            : kind == EntityKind.ProjectModelPolicy ? await _context.Find<ProjectModelPolicyRow>(id) is not null
            : kind == EntityKind.ProjectModelPolicyEntry ? await _context.Find<ProjectModelPolicyEntryRow>(id) is not null
            : kind == EntityKind.ModelProfileAccess ? await _context.Find<ModelProfileAccessRow>(id) is not null
            : kind == EntityKind.ModelProfileAccessEntry ? await _context.Find<ModelProfileAccessEntryRow>(id) is not null
            : kind == EntityKind.Conversation ? await _context.Find<ConversationRow>(id) is not null
            : kind == EntityKind.Message ? await _context.Find<MessageRow>(id) is not null
            : kind == EntityKind.AuditEvent ? await _context.Find<AuditEventRow>(id) is not null
            : kind == EntityKind.Setting ? await _context.Find<GlobalSettingRow>(id) is not null
            : kind == EntityKind.ChunkingConfiguration ? await _context.Find<ChunkingConfigurationRow>(id) is not null
            : kind == EntityKind.EmbeddingSpace ? await _context.Find<EmbeddingSpaceRow>(id) is not null
            : kind == EntityKind.DerivationGeneration ? await _context.Find<DerivationGenerationRow>(id) is not null
            : kind == EntityKind.Site && await _context.Find<SiteRow>(id) is not null;
    }

    /// <summary>Whether a change is of a retired incarnation of its site, above that incarnation's fence (I-2).</summary>
    private async Task<bool> IsAboveFence(ChangeEnvelope change)
    {
        var site = await _context.Find<SiteRow>(new EntityId(change.Coordinates.Origin.Value));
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
                    ReceivedAt = _now,
                    BufferedRunTime = _runTime,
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
                    RejectedAt = _now,
                },
                Cancel);
        }
    }

    private static ReceivedChange Waiting(ChangeEnvelope change, BufferReason reason, ValueSet<EntityRef> missing, bool moved) =>
        new(change.Id, change.Coordinates, change.Hlc, change.Type) { Buffered = reason, MovedClock = moved, MissingDependencies = missing };

    private static ReceivedChange Outcome(ChangeEnvelope change, ChangeDisposition disposition, bool moved) =>
        new(change.Id, change.Coordinates, change.Hlc, change.Type) { Disposition = disposition, MovedClock = moved };
}
