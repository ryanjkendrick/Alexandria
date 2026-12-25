using System.Text.Json.Nodes;
using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Reference;

// Everything one site does, synchronously, on a store the host hands it: a copy for a transaction,
// or the store itself for an observation. The host commits the copy when the work succeeds.

internal sealed partial class SiteLogic(SiteHostContext context, ReferenceStore store)
{
    private const int DefaultBatchLimit = 50;

    public SiteHostContext Context { get; } = context;

    public ReferenceStore Store { get; } = store;

    public SiteId Site => Context.Site;

    public static int BatchLimit => DefaultBatchLimit;

    public DateTimeOffset Now => Context.Sources.WallClock.GetUtcNow();

    public long WallMilliseconds => Now.ToUnixTimeMilliseconds();

    public SiteBuild Build => Store.Build ?? Context.Build;

    /// <summary>
    /// D-9 (decision 74): the site runs <paramref name="build"/> from now on. A change of build judges nothing (the contract on SetBuild): what a waiting change
    /// is shown as waiting for, its alerts and what it does to the watermark stay as they were until it is next judged, and its form is not given by it either.
    /// What the site does to a waiting change follows the build it runs at each purge (<see cref="Scrub"/>, <see cref="ChangeRecord.PassedPurged"/>).
    /// P-9, K-2 (decision 76, M64): a build whose rule version is not the one the stored projections were computed under carries the re-projection step, which recomputes
    /// and stores every projection and records the rule version they were computed under; that is a transaction the site commits. Returns whether it carried one: a
    /// change of build that leaves that rule version as it is carries none and commits nothing.
    /// </summary>
    public bool SetBuild(SiteBuild build)
    {
        var under = Store.ProjectedUnder ?? Store.Build?.Rules.Current ?? build.Rules.Current;
        Store.Build = build;
        if (under == build.Rules.Current)
        {
            return false;
        }

        Store.ProjectedUnder = build.Rules.Current; // the model computes projections when they are read; what it stores of the step is the rule version.
        return true;
    }

    /// <summary>
    /// D-9 (decision 74): records the judgement that the arrival of what a waiting change waited for made of it, under the build the site runs now: where that
    /// build cannot read it, it waits as unknown from then (<see cref="Recomputation.Counted"/>). Run at every judging of the buffer and at the end of every
    /// transaction.
    /// </summary>
    public void JudgeArrived()
    {
        var judged = new List<ChangeRecord>();
        Recomputation.Counted(Store.Records, Store.BaseRows, Build, judgedUnknown: judged);
        foreach (var record in judged)
        {
            record.Judged(Build);
        }
    }

    /// <summary>
    /// D-5 (decision 75): after a judging of the buffer, records what each received change that goes on waiting for a dependency was judged to wait for. A change
    /// this judging did not judge (one judged to wait before, of which nothing it waited for has arrived, received, since) keeps what it was judged to wait for:
    /// a write of the site's own judges nothing in the buffer, so what the site itself created since does not release it or change what it shows.
    /// </summary>
    private void NoteWaitedFor()
    {
        var counted = Counted();
        var joined = counted.ToHashSet();
        var existing = Recomputation.Existing(counted, Store.BaseRows);
        var received = Recomputation.Existing(counted.Where(r => !r.Own), Store.BaseRows);
        foreach (var record in Store.Records.Where(r => !r.Own && r.Disposition is null && !r.Excluded && !r.Deferred && !r.Awaiting && !joined.Contains(r) && !Recomputation.IsUnknown(r, Build)))
        {
            if (record.WaitedFor is { } waited && !waited.Any(received.Contains))
            {
                continue; // not judged now: nothing it waited for has arrived.
            }

            var missing = Recomputation.MissingDependencies(record.Envelope, existing);
            record.WaitedFor = missing.Count == 0 ? null : [.. missing];
        }
    }

    /// <summary>
    /// D-10, D-5 (decision 75): what a change that goes on waiting for a dependency waits for: what it was last judged to wait for. A purged entity is settled (D-2) and is
    /// none of it. The buffer and every report of the change show the same.
    /// </summary>
    private IReadOnlyCollection<EntityRef> WaitsFor(ChangeRecord record) =>
        record.WaitedFor is { } waited ? waited : Recomputation.MissingDependencies(record.Envelope, Recomputation.Existing(Counted(), Store.BaseRows));

    public OriginStream CurrentStream => new(Site, Store.Incarnation ?? throw new InvalidOperationException("The site has no incarnation yet."));

    /// <summary>K-2: the running-time counter: persisted, advances with the awake reading only while the service runs.</summary>
    public RunningTime RunTime =>
        new(Store.RunTimeBase + (Store.Running ? Context.Sources.Monotonic.SinceBootAwake - Store.AwakeAtStart : TimeSpan.Zero));

    // ---- The set, and what is computed from it --------------------------------------------------

    /// <summary>
    /// D-1, D-2, D-9: the changes that count now. X-2, D-5: a received purge is in the purge set once it has been judged, in its turn; while others that left the buffer with
    /// it are judged before it, it takes nothing from them.
    /// </summary>
    public List<ChangeRecord> Counted() => Recomputation.Counted(Store.Records.Where(r => !AwaitsItsTurn(r)), Store.BaseRows, Build);

    /// <summary>X-2: a received purge that has not been judged yet. No transaction ends with one that could be: it is judged in the transaction that lets it be.</summary>
    private static bool AwaitsItsTurn(ChangeRecord record) => record.Envelope.Operation == OperationKind.Purge && !record.Own && record.Disposition is null;

    /// <summary>The registers, recomputed from nothing.</summary>
    public RegisterState Rows()
    {
        var rows = Recomputation.Registers(Counted(), Store.BaseRows);
        if (Store.RemovedAudit.Count != 0)
        {
            rows = rows with { AuditEvents = new ValueMap<EntityId, AuditEventView>(rows.AuditEvents.Where(e => !Store.RemovedAudit.Contains(e.Key))) }; // K-3 (b): removed here, on this site's own schedule.
        }

        return WithLearnedIncarnations(rows);
    }

    /// <summary>I-3: when a site learns that an incarnation of another site is retired, its copy of that site's row says so, whichever change taught it.</summary>
    private RegisterState WithLearnedIncarnations(RegisterState rows)
    {
        if (Store.Retired.Count != 0 && rows.SiteRows.Count != 0)
        {
            rows = rows with
            {
                SiteRows = new ValueMap<SiteId, SiteRowView>(rows.SiteRows.Select(entry =>
                {
                    var row = entry.Value;
                    var retired = new Dictionary<IncarnationId, Sequence>(row.RetiredIncarnations);
                    foreach (var (incarnation, known) in Store.Retired.Where(r => r.Value.Site == entry.Key))
                    {
                        retired[incarnation] = retired.TryGetValue(incarnation, out var held) && held >= known.Fence ? held : known.Fence;
                    }

                    var current = row.CurrentIncarnation;
                    var hlc = row.CurrentIncarnationHlc;
                    if (retired.ContainsKey(current) && Store.CurrentIncarnations.TryGetValue(entry.Key, out var live) && !retired.ContainsKey(live.Incarnation))
                    {
                        (current, hlc) = live;
                    }

                    return KeyValuePair.Create(entry.Key, row with { RetiredIncarnations = new ValueMap<IncarnationId, Sequence>(retired), CurrentIncarnation = current, CurrentIncarnationHlc = hlc });
                })),
            };
        }

        return rows;
    }

    /// <summary>D-1: a change held and not counted is buffered.</summary>
    public List<ChangeRecord> Buffered()
    {
        var counted = Counted().ToHashSet();
        return [.. Store.Records.Where(r => !r.Excluded && !counted.Contains(r))];
    }

    /// <summary>The received cursor of D-5: for the stream this site writes, what it has written.</summary>
    public Sequence Received(OriginStream stream) =>
        Store.Incarnation is { } own && stream == new OriginStream(Site, own)
            ? new Sequence(Store.OwnSequence)
            : Store.Cursors.TryGetValue(stream, out var cursor) ? cursor.Received : Sequence.Zero;

    /// <summary>
    /// I-10: the identifier of the change received at <see cref="Received"/>, as it was kept with the cursor (for the stream this site writes, the change it wrote last),
    /// never looked up in the log, where another change may sit at that sequence (a forgery) or none (pruned). Null where none is known.
    /// </summary>
    public ChangeId? ReceivedId(OriginStream stream) =>
        Store.Incarnation is { } own && stream == new OriginStream(Site, own)
            ? Store.OwnHeadId
            : Store.Cursors.TryGetValue(stream, out var cursor) ? cursor.ReceivedId : null;

    /// <summary>
    /// I-10: the change this site holds at <paramref name="sequence"/> of <paramref name="stream"/>, in its log, a stub included; null where it holds no row there. A
    /// forged change is no part of its stream (Semantics.cs).
    /// </summary>
    public ChangeId? HeldAt(OriginStream stream, Sequence sequence) =>
        Store.Records.FirstOrDefault(r => !r.Forged && r.Stream == stream && r.Envelope.Coordinates.Sequence == sequence)?.Envelope.Id;

    /// <summary>D-5: the applied watermark is the highest sequence below which nothing is buffered.</summary>
    public Sequence Applied(OriginStream stream, IReadOnlyList<ChangeRecord>? buffered = null)
    {
        var received = Received(stream);
        var lowest = (buffered ?? Buffered()).Where(HoldsWatermark).Where(r => r.Stream == stream).Select(r => r.Envelope.Coordinates.Sequence.Value).DefaultIfEmpty(long.MaxValue).Min();
        return lowest == long.MaxValue || lowest > received.Value ? received : new Sequence(lowest - 1);
    }

    /// <summary>
    /// D-4, D-5: an embedding set waiting under step 9 does not hold the applied watermark, however long it waits;
    /// a build older than the one that buffered it judges it again as unknown (D-9), and it holds the watermark from then.
    /// </summary>
    /// <remarks>
    /// The fall comes when the older build judges the set again, in an exchange (Semantics.cs: never when a build changes), so the set is read as the build it was last judged
    /// under reads it, as the buffer shows it.
    /// </remarks>
    public bool HoldsWatermark(ChangeRecord record) => !record.Awaiting || Recomputation.IsUnknown(record, Build);

    /// <summary>D-10: of a buffered change: it waits for a missing dependency, not for skew (T-4), as unknown (D-9) or under step 9 of D-4.</summary>
    public bool WaitsForADependency(ChangeRecord buffered) => !buffered.Deferred && !buffered.Awaiting && !Recomputation.IsUnknown(buffered, Build);

    /// <summary>Every stream this site keeps a cursor for, and the one it writes.</summary>
    public IEnumerable<OriginStream> Streams() => Store.Cursors.Keys;

    // ---- Clocks and stamping (T-1, T-2, T-3) ------------------------------------------------------

    public EntityId NewId() => new(Context.Sources.Identifiers.NewVersion7());

    // ---- Appending a change this site writes -----------------------------------------------------

    /// <summary>Appends one change of this site's own stream: the next sequence, the transaction's HLC.</summary>
    public ChangeRef Append(
        Hlc hlc,
        EntityKind kind,
        EntityId id,
        OperationKind operation,
        JsonObject body,
        IEnumerable<EntityRef> dependencies,
        IEnumerable<EntityRef> scope,
        EntityId? actor,
        RevisionGraphFields? graph = null,
        PurgeFields? purge = null)
    {
        var entity = new EntityRef(kind, id);
        var dependsOn = dependencies.ToList(); // D-1: the entities the change names and no others; the row an update writes is required without being listed.

        var coordinates = new Coordinates(Site, CurrentStream.Incarnation, new Sequence(++Store.OwnSequence));
        var envelope = new ChangeEnvelope(
            new ChangeId(Context.Sources.Identifiers.NewVersion7()),
            coordinates,
            hlc,
            Now,
            kind,
            id,
            new PurgeScope(scope),
            operation,
            body.ToJsonString(),
            new ValueSet<EntityRef>(dependsOn),
            actor,
            Payload.StrOrNull(body, "BlobHash") is { } blob ? new ValueSet<ContentHash>([ContentHash.Parse(blob)]) : ValueSet<ContentHash>.Empty, // K-5: the change names the file it brings.
            false,
            graph,
            purge?.RemovalVersion,
            purge?.Root,
            purge?.Stub);
        Store.Records.Add(new ChangeRecord(envelope, true, Store.NextArrival++, Now, RunTime));
        Store.OwnHeadId = envelope.Id; // I-10: kept with the head, as a cursor keeps the change received there.
        if (operation == OperationKind.Delete)
        {
            Store.Receipts[coordinates] = (Now, RunTime); // K-2: when this site stored the delete record, kept apart from the change row.
        }

        if (kind == EntityKind.AuditEvent && operation == OperationKind.Create)
        {
            Store.AuditStored[coordinates] = (envelope.CreatedAt, Now, RunTime);
        }

        return new ChangeRef(envelope.Id, coordinates, hlc);
    }

    /// <summary>What only a purge carries (X-1, X-6, D-9): its removal version, the root it locks, and a revision's stub.</summary>
    public sealed record PurgeFields(RemovalVersion RemovalVersion, EntityRef Root, RevisionStub? Stub);

    // ---- Admission and judgement of a received change (D-7) ----------------------------------------

    /// <summary>
    /// D-7: a received change is admitted or turned away, then judged. Returns what became of it;
    /// changes that left the buffer meanwhile are added to <paramref name="fromBuffer"/>.
    /// </summary>
    public DeliveredChange Admit(ChangeEnvelope change, bool moveCursor, List<DeliveredChange> fromBuffer)
    {
        var reference = new ChangeRef(change.Id, change.Coordinates, change.Hlc);
        var stream = change.Coordinates.Stream;
        DeliveredChange Turned(ChangeDisposition disposition, bool reported)
        {
            if (reported)
            {
                Store.AdmissionRejections.Add(new AdmissionRejection(reference, change.Entity));
            }

            return new DeliveredChange(reference, change.Type) { Disposition = disposition };
        }

        // I-2: above the fence of a retired incarnation.
        if (Store.Retired.TryGetValue(stream.Incarnation, out var fence) && change.Coordinates.Sequence > fence.Fence)
        {
            return Turned(ChangeDisposition.Rejected(RejectionReason.AboveFence), true);
        }

        // D-7: already seen by identifier.
        if (Store.Records.Any(r => r.Envelope.Id == change.Id))
        {
            return Turned(ChangeDisposition.Replayed, false);
        }

        // D-7, I-9: coordinates held in the log under another identifier.
        if (Store.Records.Any(r => r.Envelope.Coordinates == change.Coordinates))
        {
            if (moveCursor && stream != CurrentStream && change.Coordinates.Sequence > Received(stream))
            {
                // I-10, D-5: the change the cursor passes is the one received there, and its identifier is the one kept, not that of the row held at those coordinates.
                Store.Cursors[stream] = new CursorRecord(change.Coordinates.Sequence, Store.Cursors.TryGetValue(stream, out var passed) ? passed.AppliedCreatedAt : null, change.Id);
            }

            return Turned(ChangeDisposition.Rejected(RejectionReason.CoordinatesReused), true); // D-5: recorded as rejected; the cursor may pass it.
        }

        // D-7: at or below the received cursor with no log row left: cannot be told from a replay.
        if (change.Coordinates.Sequence <= Received(stream))
        {
            return Turned(ChangeDisposition.Replayed, false);
        }

        Store.AdmissionRejections.RemoveAll(r => r.Change.Id == change.Id); // D-5: the record of a rejection above a fence goes when the change is admitted under the raised fence.
        var record = new ChangeRecord(change, false, Store.NextArrival++, Now, RunTime) { JudgedUnder = Build, Forged = !moveCursor }; // only a forged delivery moves no cursor.
        Store.Records.Add(record);
        if (change.Operation == OperationKind.Delete && !change.IsStub)
        {
            Store.Receipts[change.Coordinates] = (Now, RunTime);
        }

        if (change.EntityType == EntityKind.AuditEvent && change.Operation == OperationKind.Create && !change.IsStub)
        {
            Store.AuditStored[change.Coordinates] = (change.CreatedAt, Now, RunTime);
        }

        if (moveCursor && stream != CurrentStream)
        {
            // I-10, D-5: the identifier of the change received is kept with the cursor, whatever becomes of the change: applied, buffered, or a recorded no-op.
            Store.Cursors[stream] = new CursorRecord(change.Coordinates.Sequence, Store.Cursors.TryGetValue(stream, out var held) ? held.AppliedCreatedAt : null, change.Id);
        }

        // D-7 step 1: the purge check. A stub is a recorded no-op; a purge is stage 3.
        if (change.IsStub)
        {
            record.Disposition = ChangeDisposition.NoOpStub;
            record.Form = StoredForm.Stub;
            return new DeliveredChange(reference, change.Type) { Disposition = record.Disposition };
        }

        // X-2: the purge check comes first. A whole change with an entity of its purge scope in the purge set is a
        // recorded no-op, never buffered, and it does not move the clock. A purge itself is never one.
        if (change.Operation != OperationKind.Purge && change.PurgeScope.Entities.Any(PurgedNow().Contains))
        {
            record.Disposition = ChangeDisposition.NoOpPurged;
            Scrub();
            return new DeliveredChange(reference, change.Type) { Disposition = record.Disposition };
        }

        // D-7 step 2: the skew check (T-4). A deferred change is stored and not applied, does not move the clock,
        // and does not pass the received cursor's applied watermark. T-4 (decision 75, M59): the check reads the change's own physical time and nothing
        // of its stream; that a later change of a stream never passes while an earlier one is held is a consequence for what an origin writes, not a
        // second check, so a change claiming a later sequence and an earlier time than one held passes it and goes on to the checks that follow.
        if (BeyondSkew(change.Hlc))
        {
            record.Deferred = true;
            return new DeliveredChange(reference, change.Type) { Buffered = BufferReason.ClockSkew };
        }

        // T-3: the clock moves with every change that passed the skew check, whatever becomes of it.
        AdvanceTo(change.Hlc);
        return Rejudge(record, fromBuffer)!;
    }

    /// <summary>
    /// D-5, decision 59 (n61): the order in which a site judges buffered changes again is the order a pull takes them: ascending site identifier, then incarnation identifier,
    /// compared as bytes, then sequence.
    /// </summary>
    public static IComparer<ChangeRecord> BufferOrder { get; } = Comparer<ChangeRecord>.Create((a, b) =>
        IdentifierOrder.Sites.Compare(a.Stream.Site, b.Stream.Site) is var bySite && bySite != 0 ? bySite
        : IdentifierOrder.Incarnations.Compare(a.Stream.Incarnation, b.Stream.Incarnation) is var byIncarnation && byIncarnation != 0 ? byIncarnation
        : a.Envelope.Coordinates.Sequence.CompareTo(b.Envelope.Coordinates.Sequence));

    /// <summary>
    /// D-5, decision 59 (n107, c60): set while a pulled batch, or the part of one that a purge bounds (X-4), is being applied. A waiting change is judged again at the end of
    /// the transaction that brings what it waits for, not at the moment that arrives.
    /// </summary>
    public bool BatchJudging { get; set; }

    /// <summary>D-1, D-2: the entities that exist for the changes that have joined: the loaded rows', the purged ones, and every row a joined change created.</summary>
    private HashSet<EntityRef> JoinedEntities(List<ChangeRecord> prefix)
    {
        var existing = Recomputation.ExistingInRows(Store.BaseRows);
        existing.UnionWith(Recomputation.PurgedEntities(prefix.Where(r => r.Envelope.Operation == OperationKind.Purge), Store.BaseRows));
        foreach (var record in prefix)
        {
            existing.UnionWith(Recomputation.Creates(record.Envelope));
        }

        return existing;
    }

    /// <summary>
    /// D-5, decision 59 (n61): the changes that join now, in the order they are judged. The change that has just arrived comes first; the buffered changes it released follow
    /// in <see cref="BufferOrder"/>, each once what it depends on has joined (D-1), so that a dependency always joins before the change that waits for it. X-2: a purge
    /// enters the purge set at its own turn: what was judged before it was judged without it, what names its entity in its purge scope after it is no longer judged but a
    /// no-op (X-5, <see cref="Scrub"/>), and what depends on its entity follows it (D-2).
    /// </summary>
    private List<ChangeRecord> JudgementOrder(List<ChangeRecord> pending, ChangeRecord? subject, List<ChangeRecord> prefix)
    {
        if (BatchJudging && subject is not null)
        {
            // D-5, decision 59 (n107, c60): inside a pulled batch only the change that has just arrived joins, and only if what it depends on has already joined; what it
            // releases, and the change itself where it depends on something released, are judged at the end of the batch's transaction.
            return pending.Contains(subject) && Recomputation.MissingDependencies(subject.Envelope, JoinedEntities(prefix)).Count == 0 ? [subject] : [];
        }

        var existing = JoinedEntities(prefix);
        var remaining = new List<ChangeRecord>(pending);
        var ordered = new List<ChangeRecord>();
        while (remaining.Count != 0)
        {
            var ready = remaining.Where(r => Recomputation.MissingDependencies(r.Envelope, existing).Count == 0).ToList();
            if (ready.Count == 0)
            {
                break; // what it depends on was made a no-op by a purge judged before it: it goes on waiting.
            }

            var next = subject is not null && ready.Contains(subject) ? subject
                : ready.Min(BufferOrder)!;
            ordered.Add(next);
            remaining.Remove(next);
            existing.UnionWith(Recomputation.Creates(next.Envelope));
            if (next.Envelope.Operation == OperationKind.Purge)
            {
                existing.Add(next.Envelope.Entity);
                remaining.RemoveAll(r => IsInScopeOf(next, r));
            }
        }

        return ordered;
    }

    /// <summary>X-2, X-5: whether <paramref name="purge"/> makes a no-op or a stub of <paramref name="record"/>, which no purge ever becomes.</summary>
    private static bool IsInScopeOf(ChangeRecord purge, ChangeRecord record) =>
        record.Envelope.Operation != OperationKind.Purge && record.Envelope.PurgeScope.Entities.Contains(purge.Envelope.Entity);

    /// <summary>The received changes that would leave the buffer now, those that a purge among them would make a no-op were it judged first included.</summary>
    private List<ChangeRecord> Pending(List<ChangeRecord> counted) =>
        [.. (Store.Records.Any(AwaitsItsTurn) ? counted.Union(Recomputation.Counted(Store.Records, Store.BaseRows, Build)) : counted).Where(r => !r.Own && r.Disposition is null)];

    /// <summary>
    /// D-1, D-9: judges the buffer again. Every change that counts now and has no disposition yet
    /// joins the set, one at a time in the order of <see cref="JudgementOrder"/>; its disposition is found by
    /// comparing the rows before and after it joins (D-7). Returns the fate of
    /// <paramref name="subject"/>, which is buffered if it did not join. Where <paramref name="only"/> is given, no other change is judged.
    /// </summary>
    public DeliveredChange? Rejudge(ChangeRecord? subject, List<DeliveredChange> fromBuffer, HashSet<ChangeRecord>? movedOnRelease = null, HashSet<ChangeRecord>? only = null)
    {
        JudgeArrived(); // D-9 (decision 74): a change whose dependencies have arrived is judged under the build the site runs now.
        var counted = Counted();
        var prefix = counted.Where(r => r.Own || r.Disposition is not null).ToList();
        var rows = Recomputation.Registers(prefix, Store.BaseRows);
        DeliveredChange? result = null;
        foreach (var record in JudgementOrder([.. Pending(counted).Where(r => only?.Contains(r) ?? true)], subject, prefix))
        {
            var (disposition, next) = Join(record, prefix, rows);
            if (disposition is null)
            {
                record.Awaiting = true; // D-4 step 9.
                if (ReferenceEquals(record, subject))
                {
                    result = new DeliveredChange(new ChangeRef(record.Envelope.Id, record.Envelope.Coordinates, record.Envelope.Hlc), record.Envelope.Type)
                    {
                        Buffered = BufferReason.AwaitingGeneration,
                        MovedClock = true,
                    };
                }

                continue;
            }

            record.Disposition = disposition;
            record.AppliedRunTime = RunTime;
            if (!record.Excluded && !record.Own)
            {
                // K-2, decision 55 (130): a record that waited in the buffer is stored when it is applied: the age of what retention and the audit retention read starts then.
                if (record.Envelope.Operation == OperationKind.Delete && !record.Envelope.IsStub)
                {
                    Store.Receipts[record.Envelope.Coordinates] = (Now, RunTime);
                }

                if (record.Envelope.EntityType == EntityKind.AuditEvent && record.Envelope.Operation == OperationKind.Create && !record.Envelope.IsStub)
                {
                    Store.AuditStored[record.Envelope.Coordinates] = (record.Envelope.CreatedAt, Now, RunTime);
                }
            }

            if (!record.Excluded)
            {
                NoteContest(record.Envelope.EntityId, record.Envelope.Operation, record.Body, rows);
                if (record.Envelope.Operation == OperationKind.Purge)
                {
                    // The contract (RowRemoval), decision 58, decision 80 (M80): each removal is recorded as it happens. A purge released from the buffer stands, for what it
                    // records, as a purge of a pulled batch does: a stub row an earlier purge of the same release wrote (X-6) and this one removes (X-5) was held, and left.
                    RecordStubRowRemovals(StubRowsOf(rows), next);
                }

                prefix.Add(record);
                rows = next;
            }

            // G-3, D-7, decision 59 (c23): only a publication that is applied stores the chunks it carries; one recorded as superseded or replayed altered nothing and stores nothing.
            if (record.Envelope.Operation == OperationKind.PublishGeneration && !record.Excluded && disposition.Kind == DispositionKind.Applied)
            {
                OnGenerationJoined(record, rows);
            }

            var delivered = new DeliveredChange(new ChangeRef(record.Envelope.Id, record.Envelope.Coordinates, record.Envelope.Hlc), record.Envelope.Type)
            {
                Disposition = disposition,
                MovedClock = ReferenceEquals(record, subject) || (movedOnRelease?.Contains(record) ?? false),
            };
            if (ReferenceEquals(record, subject))
            {
                result = delivered;
            }
            else
            {
                fromBuffer.Add(delivered);
            }
        }

        if (!BatchJudging)
        {
            RetryAwaiting(fromBuffer, movedOnRelease); // D-5, decision 59: inside a pulled batch, sets waiting for a generation are judged again at the end of the transaction.
        }

        fromBuffer.AddRange(Scrub(movedOnRelease)); // X-5: a change buffered for a purged entity leaves the buffer as a no-op.
        NoteWaitedFor();
        if (subject is not null && result is null)
        {
            var env = subject.Envelope;
            result = new DeliveredChange(new ChangeRef(env.Id, env.Coordinates, env.Hlc), env.Type)
            {
                Buffered = Recomputation.IsUnknown(subject, Build) ? BufferReason.UnknownOperation : BufferReason.MissingDependencies,
                MovedClock = true,
            };
        }

        return result;
    }

    /// <summary>D-7: the change's own rule, and its disposition from the rows before and after.</summary>
    private (ChangeDisposition? Disposition, RegisterState Rows) Join(ChangeRecord record, List<ChangeRecord> prefix, RegisterState before)
    {
        var change = record.Envelope;
        var kind = change.EntityType.Name;
        var operation = change.Operation.Name;

        // D-4: an embedding set is judged against rows, in a fixed order; it may wait for its generation.
        if (change.EntityType == EntityKind.EmbeddingSet)
        {
            return (JudgeSet(record, before), before);
        }

        // X-1: a purge of an entity already in the set is merged; otherwise it is applied, even if it changes no row.
        if (change.Operation == OperationKind.Purge)
        {
            var already = Recomputation.PurgedEntities(prefix.Where(r => r.Envelope.Operation == OperationKind.Purge), Store.BaseRows).Contains(change.Entity);
            return (already ? ChangeDisposition.Merged : ChangeDisposition.Applied, Recomputation.Registers([.. prefix, record], Store.BaseRows));
        }

        // R-5: history is immutable; any write to a row of user history that is not its creation is rejected.
        var isHistory = kind is "PageRevision" or "DocumentVersion" or "Message" or "AuditEvent";
        var isCreation = operation is "Create" or "AddRevision";
        if (isHistory && !isCreation)
        {
            return (ChangeDisposition.Rejected(RejectionReason.SecondWrite), before);
        }

        // D-7, G-3 (decisions 123 and 125): "none of its rows is stored: no generation and no chunk. The change itself is kept in the log, as any change is that its own rule
        // rejects." G-3 says it of every received publication, so it comes before what the site holds of the generation is asked.
        if (change.Operation == OperationKind.PublishGeneration && IsAtFault(record.Body))
        {
            return (ChangeDisposition.Rejected(RejectionReason.Fault), before);
        }

        // D-7: the creation of a row that is present: a replay when the coordinates are the same; a fault for a random identifier.
        if (isCreation || operation == "SetMember" || operation == "PublishGeneration")
        {
            // "The row is present with the same origin coordinates: skipped. Only the coordinates are compared": whatever later writes have made of its registers.
            // N-4 (round fourteen, M12): the origin of a row whose view does not show one is read from the row all the same, and not from the change log, which a pruning
            // empties.
            var held = RowOrigin(before, change.Entity)
                ?? (kind is "Setting" or "ModelProfileAccess" or "LocalCredential" or "Site" or "ModelProfile"
                    && Hidden(prefix, Store.BaseHidden).Origins.TryGetValue(change.Entity, out var hiddenOrigin) ? hiddenOrigin.Origin
                    : kind == "ModelProfile" && before.ModelProfiles.ContainsKey(change.EntityId) ? change.Coordinates : null);
            var derived = IsDerived(change, record.Body);
            // D-7: the replay of a message's creation received redacted onto a row held whole redacts the row and is applied.
            var redactsHeld = kind == "Message" && Payload.Has(record.Body, "Redacted") && before.Messages.TryGetValue(change.EntityId, out var heldMessage) && !heldMessage.IsRedacted;
            if (held is { } origin && isCreation && !derived && !redactsHeld)
            {
                return origin == change.Coordinates
                    ? (ChangeDisposition.Replayed, before)
                    : (ChangeDisposition.Rejected(RejectionReason.Fault), before);
            }

            if (held is { } known && derived && known == change.Coordinates && (isCreation || operation == "PublishGeneration" || (Payload.Has(record.Body, "Created") && Payload.Flag(record.Body, "Created"))))
            {
                return (ChangeDisposition.Replayed, before);
            }
        }

        var after = Recomputation.Registers([.. prefix, record], Store.BaseRows);

        // D-7, R-1 (ruling of P0-17, finding 94): a site's row is judged as the receiver shows it, with what a handshake taught it of incarnations (I-3).
        // An update that alters nothing of that is replayed where its HLC equals one the row holds, and is superseded otherwise.
        if (kind == "Site" && !isCreation)
        {
            var shownBefore = WithLearnedIncarnations(before);
            var shownAfter = WithLearnedIncarnations(after);
            if (shownBefore.SiteRows.Equals(shownAfter.SiteRows))
            {
                return (HoldsHlc(shownAfter, change) ? ChangeDisposition.Replayed : ChangeDisposition.Superseded, after);
            }
        }

        if (!before.Equals(after))
        {
            return (ChangeDisposition.Applied, after);
        }

        // D-7: the archived flag of a project is a register of the row that the contract's view does not show: an update that wins it alters the row. N-4 (round
        // fourteen, M12): the register is read from the row, not from the change log: an update whose HLC it holds is replayed (R-1).
        if (change.EntityType == EntityKind.Project && change.Operation == OperationKind.Update && Payload.Has(record.Body, "IsArchived"))
        {
            var hasArchived = Hidden(prefix, Store.BaseHidden).Archived.TryGetValue(change.EntityId, out var archived);
            if (hasArchived && archived.Hlc == change.Hlc)
            {
                return (ChangeDisposition.Replayed, after);
            }

            if (!hasArchived || change.Hlc > archived.Hlc)
            {
                return (ChangeDisposition.Applied, after);
            }
        }

        // N-3, D-7, decision 58 (e26), round fourteen (M8: c37): a keyed row whose view shows no origin (a setting, a profile's access row, a credential, a site's own
        // row) records as its origin the creation that comes first, the lowest site and then the lowest HLC. A received creation that moves the recorded origin has
        // changed the row and is applied, though the values the higher HLCs wrote stand. N-4 (M12): the origin is read from the row, not from the change log.
        if (change.Operation == OperationKind.Create && kind is "Setting" or "ModelProfileAccess" or "LocalCredential" or "Site")
        {
            var originBefore = Hidden(prefix, Store.BaseHidden).Origins.TryGetValue(change.Entity, out var heldOrigin) ? heldOrigin.Origin : (Coordinates?)null;
            if (originBefore is { } moved && moved != change.Coordinates && ComesFirst(change.Coordinates, change.Hlc, heldOrigin.Origin, heldOrigin.Hlc))
            {
                return (ChangeDisposition.Applied, after);
            }
        }

        return (HoldsHlc(after, change) ? ChangeDisposition.Replayed : ChangeDisposition.Superseded, after);
    }

    /// <summary>N-3: of two creations of one row, the one that comes first: the lowest site, then the lowest HLC.</summary>
    private static bool ComesFirst(Coordinates change, Hlc changeHlc, Coordinates other, Hlc otherHlc) =>
        IdentifierOrder.Sites.Compare(change.Origin, other.Origin) is var bySite && (bySite != 0 ? bySite < 0 : changeHlc < otherHlc);

    /// <summary>
    /// N-3, D-7, R-1 (round fourteen, M8, M12): what the rules read of the rows that the contract's views do not show (<see cref="HiddenRows"/>), from the rows a seed
    /// delivered or a pruning kept and the changes joined since, as the registers are.
    /// </summary>
    internal static HiddenRows Hidden(IEnumerable<ChangeRecord> joined, HiddenRows? baseHidden)
    {
        var origins = (baseHidden ?? HiddenRows.Empty).Origins.ToBuilder();
        var archived = (baseHidden ?? HiddenRows.Empty).Archived.ToBuilder();
        foreach (var record in joined.Where(r => !r.Excluded).OrderBy(r => r.Envelope.Hlc).ThenBy(r => r.Envelope.Coordinates))
        {
            var change = record.Envelope;
            if (change.Operation == OperationKind.Create && change.EntityType.Name is "Setting" or "ModelProfileAccess" or "LocalCredential" or "Site" or "ModelProfile")
            {
                if (!origins.TryGetValue(change.Entity, out var held) || ComesFirst(change.Coordinates, change.Hlc, held.Origin, held.Hlc))
                {
                    origins[change.Entity] = (change.Coordinates, change.Hlc);
                }
            }
            else if (change.EntityType == EntityKind.Project && change.Operation == OperationKind.Update && Payload.Has(record.Body, "IsArchived"))
            {
                if (!archived.TryGetValue(change.EntityId, out var held) || change.Hlc > held.Hlc)
                {
                    archived[change.EntityId] = new Register<bool>(Payload.Flag(record.Body, "IsArchived"), change.Hlc);
                }
            }
        }

        return new HiddenRows(origins.ToImmutable(), archived.ToImmutable());
    }

    /// <summary>N-2: whether the row of this change has a derived identifier, or is keyed by the row it belongs to, so that two sites can each create it.</summary>
    private static bool IsDerived(ChangeEnvelope change, JsonObject body) => change.EntityType.Name switch
    {
        "Label" or "ProjectMembership" or "LocalGroupMembership" or "LabelAssignment" or "RoleAssignment"
            or "LocalCredential" or "ProjectModelPolicy" or "ModelProfileAccess" or "Site" or "DerivationGeneration" or "ChunkingConfiguration" or "EmbeddingSpace" or "ProjectModelPolicyEntry" or "ModelProfileAccessEntry" or "Setting" => true,
        "Principal" => Payload.Has(body, "Provider"),
        _ => false,
    };

    /// <summary>N-3: the coordinates a held row records, or null when the row is absent.</summary>
    private static Coordinates? RowOrigin(RegisterState rows, EntityRef entity)
    {
        var id = entity.Id;
        return entity.Kind.Name switch
        {
            "Project" => rows.Projects.TryGetValue(id, out var p) ? p.Origin : null,
            "Page" => rows.Pages.TryGetValue(id, out var g) ? g.Origin : null,
            "Document" => rows.Documents.TryGetValue(id, out var d) ? d.Origin : null,
            "PageRevision" or "DocumentVersion" => rows.Revisions.TryGetValue(id, out var r) ? r.Origin : null,
            "Attachment" => rows.Attachments.TryGetValue(id, out var a) ? a.Origin : null,
            "Label" => rows.Labels.TryGetValue(id, out var l) ? l.Origin : null,
            "Principal" => rows.Principals.TryGetValue(id, out var u) ? u.Origin : null,
            "Conversation" => rows.Conversations.TryGetValue(id, out var c) ? c.Origin : null,
            "DerivationGeneration" => rows.Generations.TryGetValue(id, out var gen) ? gen.Origin : null,
            "ChunkingConfiguration" => rows.ChunkingConfigurations.TryGetValue(id, out var cfg) ? cfg.Origin : null,
            "EmbeddingSpace" => rows.EmbeddingSpaces.TryGetValue(id, out var sp) ? sp.Origin : null,
            "Message" => rows.Messages.TryGetValue(id, out var m) ? m.Origin : null,
            "ProjectModelPolicy" => rows.ProjectModelPolicies.TryGetValue(id, out var policy) ? policy.Origin : null,
            "AuditEvent" => rows.AuditEvents.TryGetValue(id, out var e) ? e.Origin : null,
            "ProjectMembership" or "LocalGroupMembership" or "LabelAssignment" or "RoleAssignment" =>
                rows.Relations.TryGetValue(id, out var x) ? x.Origin : null,
            _ => null,
        };
    }

    /// <summary>
    /// R-1: the same write arriving again: a register or a record of the row already holds this change's HLC. Every kind of row a change can update is named
    /// (decision 75, M57); the rows no change updates (revisions, versions, messages, audit events, labels, conversations, chunking configurations, embedding spaces,
    /// generations) are judged as creations, by their coordinates (D-7).
    /// </summary>
    private static bool HoldsHlc(RegisterState rows, ChangeEnvelope change)
    {
        var hlc = change.Hlc;
        var id = change.EntityId;
        return change.EntityType.Name switch
        {
            "Project" => rows.Projects.TryGetValue(id, out var p)
                && (p.RequestedKey.Hlc == hlc || p.Name.Hlc == hlc || p.Visibility.Hlc == hlc || p.RestoreHlc == hlc || p.Deletes.Any(d => d.DeletedHlc == hlc)),
            "Page" => rows.Pages.TryGetValue(id, out var g)
                && (g.ProjectId.Hlc == hlc || g.RequestedParent.Hlc == hlc || g.Title.Hlc == hlc || g.Position.Hlc == hlc || g.RestoreHlc == hlc
                    || g.Deletes.Any(d => d.DeletedHlc == hlc)),
            "Document" => rows.Documents.TryGetValue(id, out var d)
                && (d.ProjectId.Hlc == hlc || d.Title.Hlc == hlc || d.FolderPath.Hlc == hlc || d.RestoreHlc == hlc || d.Deletes.Any(x => x.DeletedHlc == hlc)),
            "Attachment" => rows.Attachments.TryGetValue(id, out var a) && (a.RestoreHlc == hlc || a.Deleted?.DeletedHlc == hlc),
            "Principal" => rows.Principals.TryGetValue(id, out var u) && (u.DisplayName.Hlc == hlc || u.IsDisabled.Hlc == hlc),
            "Site" => rows.SiteRows.TryGetValue(new SiteId(id.Value), out var site) && (site.CurrentIncarnationHlc == hlc || site.ServedEmbeddingSpaces.Hlc == hlc),
            "ModelProfile" => rows.ModelProfiles.TryGetValue(id, out var profile) && (profile.IsRetired.Hlc == hlc || profile.IdentityVerified.Hlc == hlc),
            "ProjectModelPolicy" => rows.ProjectModelPolicies.TryGetValue(id, out var policy) && (policy.IsRestricted.Hlc == hlc || policy.DefaultProfile.Hlc == hlc),
            "ModelProfileAccess" => rows.ModelProfileAccess.TryGetValue(id, out var access) && access.IsRestricted.Hlc == hlc,
            "LocalCredential" => rows.Credentials.TryGetValue(id, out var c)
                && (c.PasswordHash.Hlc == hlc || c.IsEnabled.Hlc == hlc || c.IsBreakGlass.Hlc == hlc || c.MustChangePassword.Hlc == hlc
                    || c.SignInName?.Hlc == hlc),
            // R-3, R-8: every relation row, the two entries of R-8 included (decision 75, M57: they were missing, and a copy of a write whose HLC their flag held was
            // recorded as superseded).
            "ProjectMembership" or "LocalGroupMembership" or "LabelAssignment" or "RoleAssignment" or "ProjectModelPolicyEntry" or "ModelProfileAccessEntry" =>
                rows.Relations.TryGetValue(id, out var x) && (x.Role?.Hlc == hlc || x.Flag?.Hlc == hlc),
            // R-1: a global setting's register, keyed by its name; its row's identifier is derived from the name (N-2). Missing before M57.
            "Setting" => rows.Settings.Any(s => RowIds.Derived("Setting", s.Key) == id && s.Value.Hlc == hlc),
            _ => false,
        };
    }
}
