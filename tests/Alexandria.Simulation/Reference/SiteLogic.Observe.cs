using System.Text.Json.Nodes;
using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Reference;

// What a batch does, and the observations of replication, the log and the report.

internal sealed partial class SiteLogic
{
    /// <summary>
    /// Where the application of one pulled batch stands across its transactions: X-4 makes each purge of a batch a transaction of its own, so a batch that holds a purge is
    /// applied as several transactions (the changes before the purge, the purge alone, the changes after it).
    /// </summary>
    public sealed class BatchProgress
    {
        /// <summary>T-4: the judging of the stream's deferred changes before the batch, which may take transactions of its own; it holds back what the batch must (D-5).</summary>
        public JudgingProgress? Judging { get; set; }

        /// <summary>The position in the served changes the next transaction starts from.</summary>
        public int Position { get; set; }

        /// <summary>The changes applied so far, in every transaction of the batch, for <see cref="StreamFetch.StopAfterApplying"/>.</summary>
        public int Applied { get; set; }

        /// <summary>The instance stopped inside the current transaction, as a crash does: that transaction is discarded and those before it stay committed.</summary>
        public bool Stopped { get; set; }

        /// <summary>The batch is applied to its end.</summary>
        public bool Done { get; set; }
    }

    /// <summary>
    /// Applies the changes a responder served for one fetch, in sequence order, each admitted and judged (D-7), as one transaction of the batch: it ends before a purge, so
    /// that what came before is committed first, and after a purge, which is a transaction of its own (X-4). <see cref="BatchProgress.Stopped"/> is set when the fetch asked
    /// the instance to stop after applying some of them: the caller then discards this transaction, and only this one (decision 59).
    /// </summary>
    public BatchOutcome ApplyBatch(SiteId peer, JsonObject answer, StreamFetch fetch, BatchProgress progress)
    {
        var delivered = new List<DeliveredChange>();
        var fromBuffer = new List<DeliveredChange>();
        if (HasGoneBack)
        {
            // I-10 (decision 98): an instance that has gone back applies nothing of an exchange that was under way when it stopped.
            progress.Done = true;
            return new BatchOutcome(ExchangeResult.Unreachable, ValueList<DeliveredChange>.Empty);
        }

        if (TakesNothingFrom(peer, ReadBy(answer), fetch.Stream))
        {
            // I-10 (decision 98): judged again in each transaction that admits: from the moment this site knows the responder as an older instance of the peer it admits
            // nothing more of such a stream from it, whatever the handshake selected.
            progress.Done = true;
            return new BatchOutcome(ExchangeResult.Completed, ValueList<DeliveredChange>.Empty);
        }

        var released = new HashSet<ChangeRecord>();
        var judging = progress.Judging ??= new JudgingProgress { OfStream = fetch.Stream };
        _batchHolds = judging;

        // D-5, decision 59 (n107, c60): the batch's own changes join in their order as they arrive; a change that was waiting, or that waits on one released here, is
        // judged again at the end of the transaction, after every change of the batch or of the part a purge bounds (X-4), in the buffer's order.
        BatchOutcome Committed()
        {
            JudgeWhatWaited(fromBuffer, released);
            return new BatchOutcome(ExchangeResult.Completed, new ValueList<DeliveredChange>(delivered)) { FromBuffer = new ValueList<DeliveredChange>(fromBuffer) };
        }

        var changes = (JsonArray)answer["Changes"]!;
        var inThis = 0;
        if (!judging.Done)
        {
            // T-4: the deferred changes of a stream are judged again before each batch of it, each at its turn. D-5 (round fourteen, M11: n61): one that then waits, and what
            // waited for what they bring, is judged at the end of the transaction with the batch's own. X-4 (decision 139): a purge among them bounds the judging as one
            // bounds a batch, and what they release is never in the transaction of a purge that the batch brings.
            var (began, ofAPurge) = JudgePart(judging, fromBuffer, released, began: false);
            if (!judging.Done || ofAPurge)
            {
                progress.Done = judging.Done && changes.Count == 0;
                return Committed();
            }

            inThis = began ? 1 : 0;
        }

        while (progress.Position < changes.Count)
        {
            var change = Wire.ReadChange(changes[progress.Position]!);
            if (change.Coordinates.Stream != fetch.Stream || change.Coordinates.Sequence > fetch.Through)
            {
                progress.Position++;
                continue;
            }

            var isPurge = change.Operation == OperationKind.Purge;
            if (isPurge && inThis != 0)
            {
                // X-4: the changes applied before a purge are committed before it.
                return Committed();
            }

            // X-4, decision 55, decision 58 (e143): each purge of a pulled batch is applied as a transaction of its own, so a stub row made by one purge and removed by the
            // next in the same batch was held between them, and its removal is recorded.
            var stubRows = isPurge ? HeldStubRows() : null;
            var outcome = Admit(change, true, fromBuffer);
            if (stubRows is not null)
            {
                RecordStubRowRemovals(stubRows);
            }

            delivered.Add(outcome);
            progress.Position++;
            progress.Applied++;
            inThis++;
            if (outcome.Disposition is { Rejection: RejectionReason.AboveFence })
            {
                progress.Done = true; // D-5: the batch that meets a change above a fence stops there.
                break;
            }

            if (fetch.StopAfterApplying is { } most && progress.Applied >= most)
            {
                progress.Stopped = true;
                return new BatchOutcome(ExchangeResult.PullerStopped, ValueList<DeliveredChange>.Empty);
            }

            if (isPurge)
            {
                // The contract (Pull.StopAfterApplying, decision 79, M74): where the batch holds fewer changes than the count, the stop falls after all of them, before the
                // transaction that applied the last of them commits, a purge's own transaction included. A purge with nothing of the fetch after it in the batch is that last.
                if (fetch.StopAfterApplying is not null && !changes.Skip(progress.Position).Select(c => Wire.ReadChange(c!)).Any(c => c.Coordinates.Stream == fetch.Stream && c.Coordinates.Sequence <= fetch.Through))
                {
                    progress.Position = changes.Count;
                    progress.Done = true;
                    progress.Stopped = true;
                    return new BatchOutcome(ExchangeResult.PullerStopped, ValueList<DeliveredChange>.Empty);
                }

                // X-4: the purge is committed alone.
                return Committed();
            }
        }

        if (progress.Position >= changes.Count)
        {
            progress.Done = true;
        }

        if (progress.Done && fetch.StopAfterApplying is not null)
        {
            progress.Stopped = true;
            return new BatchOutcome(ExchangeResult.PullerStopped, ValueList<DeliveredChange>.Empty);
        }

        return Committed();
    }

    /// <summary>A forged change: built from an original, admitted and judged like any received change, moving no cursor.</summary>
    private static readonly HashSet<string> s_hasUpdate =
    [
        "Project", "Page", "Document", "Principal", "LocalCredential", "ModelProfile", "PageRevision", "DocumentVersion", "Message", "AuditEvent",
    ];

    public BatchOutcome ReceiveForged(ChangeEnvelope original, Forgery forgery)
    {
        const long Beyond = 1_000_000_000;

        // Every forgery has coordinates of its own, unless its kind reuses coordinates on purpose (the contract on Forgery). The sequence is drawn from a count of the
        // forgeries this instance was ever given, beyond any sequence an origin reaches, and not from the original's sequence, so that forgeries of two changes of one
        // stream never meet. The count is part of the store, so an instance restored from a backup goes on from the count its backup holds; a sequence the log already
        // holds in that stream is passed over all the same.
        var coordinates = original.Coordinates;
        if (forgery is not Forgery.ReusedCoordinates)
        {
            do
            {
                coordinates = original.Coordinates with { Sequence = new Sequence(Beyond + ++Store.Forgeries) };
            }
            while (Store.Records.Any(r => r.Envelope.Coordinates == coordinates));
        }
        // A second write is an update of a row that has one, a stub included (decision 55, finding 127: it forges an operation that is not a creation); a kind with no update stays what it was.
        var operation = forgery is Forgery.SecondWrite && s_hasUpdate.Contains(original.EntityType.Name) && original.Operation != OperationKind.Purge ? OperationKind.Update : original.Operation;
        var sameOperation = operation == original.Operation;
        var payload = forgery is Forgery.SecondWrite && !original.IsStub && original.Payload is not null && JsonNode.Parse(original.Payload) is JsonObject body
            ? ForgedBody(body)
            : original.Payload;
        var dependencies = forgery is Forgery.ExtraDependency extra && !original.IsStub ? original.Dependencies.Add(extra.Dependency) : original.Dependencies; // a stub carries no dependency.
        // A forged counter at its largest value (ruling of P0-17, round ten): the HLC a faulty or hostile peer may send.
        var hlc = forgery is Forgery.MaximalCounter
            ? new Hlc(original.Hlc.PhysicalMilliseconds, uint.MaxValue, original.Hlc.Site, original.Hlc.Incarnation)
            : original.Hlc;
        var envelope = new ChangeEnvelope(
            new ChangeId(Context.Sources.Identifiers.NewVersion7()),
            coordinates,
            hlc,
            original.CreatedAt,
            original.EntityType,
            original.EntityId,
            original.PurgeScope,
            operation,
            payload,
            dependencies,
            original.ActorId,
            original.BlobHashes,
            original.IsStub,
            original.RevisionGraph,
            sameOperation ? original.RemovalVersion : null,
            sameOperation ? original.PurgeRoot : null,
            sameOperation ? original.PurgedRevision : null);
        var fromBuffer = new List<DeliveredChange>();
        var delivered = Admit(envelope, false, fromBuffer);
        JudgeWhatWaited(fromBuffer); // D-5: what waited for it is judged at the end of the transaction that brings it.
        return new BatchOutcome(ExchangeResult.Completed, new ValueList<DeliveredChange>([delivered])) { FromBuffer = new ValueList<DeliveredChange>(fromBuffer) };
    }

    private static string ForgedBody(JsonObject body)
    {
        body["Content"] = "forged";
        return body.ToJsonString();
    }

    // ---- Observations -----------------------------------------------------------------------------------------

    private static EntityRef OwnerRef(RegisterState rows, EntityId id) =>
        rows.Pages.ContainsKey(id) ? rows.Pages[id].Page : rows.Documents[id].Document;

    /// <summary>X-8, X-5: every removal of a replicated row at this site, with its cause: a purge.</summary>
    public ValueList<RowRemoval> Removals()
    {
        var removals = new List<RowRemoval>();
        Recomputation.Registers(Counted(), Store.BaseRows, removals);
        foreach (var removal in removals)
        {
            ReferenceModel.AssertDeclared(removal); // K-3: what the rows still show is held to the list as the record is.
        }

        return new ValueList<RowRemoval>(Store.RemovalLog.Concat(removals.Where(r => !Store.RemovalLog.Contains(r))));
    }

    /// <summary>
    /// D-10: stubs received while no entity of their scope is in the purge set, once the bound has passed in
    /// running time; the stubs and changes that wait on a purge that is buffered, as unknown or for skew, are
    /// reported with that purge instead.
    /// </summary>
    private IEnumerable<Alert> PurgeAlerts(List<ChangeRecord> buffered)
    {
        ChangeRef Ref(ChangeRecord r) => new(r.Envelope.Id, r.Envelope.Coordinates, r.Envelope.Hlc);
        var purged = PurgedNow();
        var waiting = buffered.Where(r => r.Envelope.Operation == OperationKind.Purge).ToList();
        var stubs = Store.Records.Where(r => !r.Own && r.Disposition is { Kind: DispositionKind.NoOpStub }).ToList();
        var accounted = stubs.Where(s => s.Envelope.PurgeScope.Entities.Any(purged.Contains)).ToHashSet();
        // D-10 (decision 73): a change waiting for an entity named by a purge buffered as unknown is reported in a report of its own, beside that purge; one waiting for an
        // entity named by a purge deferred for skew joins that purge's report of skew (ClockAlerts, WaitingNaming) and no other report is made.
        var unknownPurges = waiting.Where(p => !p.Deferred).ToList();
        bool Names(ChangeRecord purge, ChangeRecord other) => other.Envelope.PurgeScope.Entities.Contains(purge.Envelope.Entity);

        var expunged = ExpungedNow();
        var waitingNames = waiting.Select(w => w.Envelope.Entity).ToHashSet();
        var unaccounted = RedactedMessages()
            .Where(m => !m.Sources.Concat(m.Roots).Any(expunged.Contains) && !m.Sources.Concat(m.Roots).Any(waitingNames.Contains) && RunTime - m.Since > Context.Settings.LostHistoryBound)
            .ToList();
        // Decision 55 (135): the alert names the origin of the message's creation, one alert for each origin, as the alerts of lost history and of an unaccounted stub do; for a message
        // that arrived in a seed the origin is the one its row records (N-3).
        var messageRows = unaccounted.Count == 0 ? null : Rows().Messages;
        foreach (var byOrigin in unaccounted.GroupBy(m => m.Creation?.Envelope.Coordinates.Origin ?? messageRows![m.Message].Origin.Origin).OrderBy(g => g.Key, IdentifierOrder.Sites))
        {
            yield return new Alert(AlertKind.RedactionWithoutExpunge, true)
            {
                Origin = byOrigin.Key,
                Subjects = new ValueSet<EntityRef>(byOrigin.SelectMany(m => m.Sources.Prepend(new EntityRef(EntityKind.Message, m.Message)))),
                Changes = new ValueSet<ChangeRef>(byOrigin.Where(m => m.Creation is not null).Select(m => Ref(m.Creation!))),
            };
        }

        // K-1, decision 58 (n38): the report of a row kept for an embedding set that waits names the origin of that set's change, one alert for each origin, as the reports of
        // D-10 do (decisions 54, 55, 57).
        foreach (var byOrigin in HeldForEmbeddingSets().GroupBy(r => r.Envelope.Coordinates.Origin).OrderBy(g => g.Key, IdentifierOrder.Sites))
        {
            yield return new Alert(AlertKind.RowKeptForEmbeddingSet, true)
            {
                Origin = byOrigin.Key,
                Subjects = new ValueSet<EntityRef>(byOrigin.Select(r => Payload.Reference(r.Body, "Source"))),
                Changes = new ValueSet<ChangeRef>(byOrigin.Select(Ref)),
            };
        }

        var held = stubs.Where(s => !accounted.Contains(s) && !waiting.Any(w => Names(w, s)) && RunTime - s.StoredRunTime > Context.Settings.LostHistoryBound).ToList();
        // Decision 54 (122): the alert of a stub that no purge accounts for names the origin of the stub's change, as the alert of lost history names the origin of the waiting change.
        foreach (var byOrigin in held.GroupBy(s => s.Envelope.Coordinates.Origin).OrderBy(g => g.Key, IdentifierOrder.Sites))
        {
            yield return new Alert(AlertKind.StubWithoutPurge, true)
            {
                Origin = byOrigin.Key,
                Subjects = new ValueSet<EntityRef>(byOrigin.SelectMany(s => s.Envelope.PurgeScope.Entities)),
                Changes = new ValueSet<ChangeRef>(byOrigin.Select(Ref)),
            };
        }

        // A change waiting for an entity named by a purge buffered as unknown is reported with that purge, not as lost history.
        var waiters = WaitingNaming(unknownPurges, buffered).ToList();
        // D-10, decision 56 (141): every report of D-10 has one shape. One alert for each origin of the waiting changes, naming that origin; its subjects are the missing
        // identifiers those changes wait for, all of them; its changes are the waiting changes and each buffered purge that names one of those identifiers.
        foreach (var byOrigin in waiters.GroupBy(r => r.Envelope.Coordinates.Origin).OrderBy(g => g.Key, IdentifierOrder.Sites))
        {
            var missing = byOrigin.SelectMany(WaitsFor).ToHashSet();
            var named = unknownPurges.Where(p => missing.Contains(p.Envelope.Entity)).ToList();
            yield return new Alert(AlertKind.WaitingForUnknownPurge, true)
            {
                Origin = byOrigin.Key,
                Subjects = new ValueSet<EntityRef>(missing),
                Changes = new ValueSet<ChangeRef>(byOrigin.Select(Ref).Concat(named.Select(Ref))),
            };
        }
    }

    public ChangeLogState Log() => new(new ValueList<StoredChange>(
        Store.Records
            .OrderBy(r => r.Stream)
            .ThenBy(r => r.Envelope.Coordinates.Sequence)
            .Select(r => new StoredChange(r.Envelope, r.Form, r.StoredAt, r.StoredRunTime) { Disposition = r.Disposition })));

    public ReplicationState Replication(bool running)
    {
        var monotonic = Context.Sources.Monotonic;
        var buffered = Buffered();
        var counted = Counted().ToHashSet();
        var cursors = Store.Cursors.ToDictionary(c => c.Key, c => new StreamCursor(c.Value.Received, Applied(c.Key, buffered)));
        var mode = running ? Store.Mode : SiteMode.Stopped;
        return new ReplicationState(
            Site,
            Context.Instance,
            mode,
            AdoptedNone ? default : Store.Incarnation ?? default, // the contract (decision 73, M46): an instance that has adopted no incarnation writes under none, and shows none.
            new ClockReadings(Now, monotonic.CurrentBoot, monotonic.SinceBootIncludingSuspend, monotonic.SinceBootAwake, RunTime, Context.Sources.Synchronisation.IsSynchronised)
            {
                LastCorroboratedWallClock = Store.CorroboratedWall,
                LastCorroboratedSinceBoot = Store.CorroboratedSinceBoot,
            },
            Build.Rules,
            Build)
        {
            ReadOnly = mode == SiteMode.Stopped
                ? ReadOnlyReason.Stopped
                : Store.AdoptionRefused ? ReadOnlyReason.Maintenance // decision 61: a load whose adoption was refused is read-only in maintenance, of either refusal.
                : Store.Incarnation is null ? null : ReadOnlyRefusal(false)?.ReadOnlyReason,
            LastHlc = Store.LastHlc,
            Incarnations = new ValueList<KnownIncarnation>(Entries().Select(e => new KnownIncarnation(e.Site, e.Incarnation, e.IsCurrent) { AdoptionHlc = e.Hlc, Fence = e.Fence })),
            Cursors = new ValueMap<OriginStream, StreamCursor>(cursors),
            Buffer = new ValueList<BufferEntry>(buffered.Select(r => new BufferEntry(
                new ChangeRef(r.Envelope.Id, r.Envelope.Coordinates, r.Envelope.Hlc),
                r.Envelope.Type,
                // D-7's order (T-4, D-9, D-4): a set that waited under step 9 and that a build which cannot read it has judged again since waits as unknown (D-5).
                r.Deferred ? BufferReason.ClockSkew : Recomputation.IsUnknown(r, Build) ? BufferReason.UnknownOperation : r.Awaiting ? BufferReason.AwaitingGeneration : BufferReason.MissingDependencies,
                r.WaitingSinceAt ?? r.StoredAt, // D-10: the time the bound runs from, the receipt or the start of a wait for a missing dependency.
                r.WaitingSince ?? r.StoredRunTime)
            {
                // D-7: a change buffered for skew has not reached the dependency check. D-5 (decision 75): one judged to wait shows what it was judged to wait for until
                // it is next judged, whatever the site's own writes created meanwhile.
                MissingDependencies = r.Deferred || Recomputation.IsUnknown(r, Build) ? ValueSet<EntityRef>.Empty
                    : new ValueSet<EntityRef>(WaitsFor(r)),
            })),
            Peers = new ValueList<PeerView>(Store.Peers.OrderBy(p => p.Key).Select(p => PeerViewOf(p.Key, p.Value, buffered) with { IsCurrent = running && PeerViewOf(p.Key, p.Value, buffered).IsCurrent })),
            RestoreStep = Store.RestoreStep,
            // I-6: while the mark is pending, nothing; the mark once captured. Decision 61: a mark is captured at an adoption, so a load whose adoption was refused shows none
            // (the backup's is the old instance's).
            HighWaterMark = Store.HwmUnknown || Store.AdoptionRefused ? ValueMap<OriginStream, Sequence>.Empty : new ValueMap<OriginStream, Sequence>(Store.HighWaterMark),
        };
    }

    /// <summary>
    /// K-1: an acknowledgement counts only while the incarnation of the peer that reported it is the peer's current one as this site
    /// knows it, and only while the incarnation of this site that recorded it is current. A site that holds no row yet for the peer's
    /// site knows no incarnation of it to be retired and counts none until the row arrives.
    /// </summary>
    private bool AcknowledgementCounts(SiteId site, PeerRecord record) =>
        record.AcknowledgedBy is { } by && record.AcknowledgedUnder == Store.Incarnation
        && Store.CurrentIncarnations.TryGetValue(site, out var current) && current.Incarnation == by;

    /// <summary>
    /// X-3: a peer is current when replication with it is enabled, a pull has completed within the freshness window on both clocks (not
    /// stamped later than this site's wall clock), by the incarnation now current at this site and answered by the peer's current one,
    /// the applied watermarks cover the heads it reported, and nothing from it is buffered (an embedding set waiting under step 9 apart).
    /// A site opened isolated or in maintenance treats no peer as current, nor does one that has gone back (decision 100).
    /// </summary>
    private PeerView PeerViewOf(SiteId peer, PeerRecord record, List<ChangeRecord> buffered) => new(peer, record.Status)
    {
        LastSuccessAt = record.LastSuccessAt,
        AcknowledgedWatermarks = new ValueMap<OriginStream, Sequence>(record.Acknowledged),
        ReportedHeads = new ValueMap<OriginStream, Sequence>(record.ReportedHeads),
        ReportedRules = record.ReportedRules,
        IsCurrent = record.Status == PeerStatus.Enabled
            && Store.Mode is not (SiteMode.Maintenance or SiteMode.OpenIsolated or SiteMode.GoneBack)
            && record.LastSuccessAt is { } last && last <= Now && Now - last <= Context.Settings.FreshnessWindow
            && record.LastSuccessRun is { } run && RunTime - run <= Context.Settings.FreshnessWindow
            && record.LastSuccessUnder == Store.Incarnation
            && Store.CurrentIncarnations.TryGetValue(peer, out var current) && current.Incarnation == record.LastSuccessBy
            && record.ReportedHeads.All(h => Applied(h.Key, buffered) >= h.Value)
            && !buffered.Any(r => HoldsWatermark(r) && (RegisteredPeers().Count() == 1 || r.Envelope.Coordinates.Origin == peer)), // X-3: while a site has one peer everything in its buffer came through it.
    };

    public SiteReport Report()
    {
        var buffered = Buffered();
        var alerts = new List<Alert>();
        ChangeRef Ref(ChangeRecord r) => new(r.Envelope.Id, r.Envelope.Coordinates, r.Envelope.Hlc);

        var unknown = buffered.Where(r => !r.Deferred && Recomputation.IsUnknown(r, Build)).ToList();
        if (unknown.Count != 0)
        {
            // X-2, D-10, decision 56 (136): a stub whose scope a purge buffered as unknown names, and a message held redacted that drew on an entity it names, join that purge's
            // alert only once the bound has passed, as they would start their own alert; until then nothing is owed about them.
            var purgesWaiting = unknown.Where(r => r.Envelope.Operation == OperationKind.Purge).ToList();
            var stubs = StubsNaming(purgesWaiting, buffered);
            var redacted = RedactedNaming(purgesWaiting, buffered).ToList();
            alerts.Add(new Alert(AlertKind.BufferedUnknown, true)
            {
                Changes = new ValueSet<ChangeRef>(unknown.Concat(stubs).Concat(redacted.Where(m => m.Creation is not null).Select(m => m.Creation!)).Select(Ref)),
                Subjects = new ValueSet<EntityRef>(redacted.Where(m => m.Creation is null).Select(m => new EntityRef(EntityKind.Message, m.Message))),
            });
        }

        var lost = buffered
            .Where(r => WaitsForADependency(r)
                && (r.ReportedAtOpening || RunTime - (r.WaitingSince ?? r.StoredRunTime) > Context.Settings.LostHistoryBound)) // D-10 (decision 106): a seed reports what it opened over at once.
            .Where(r => !WaitsForAPurgedInTheBuffer(r, buffered)) // D-10: reported with the purge it waits for.
            .ToList();
        if (lost.Count != 0)
        {
            foreach (var byOrigin in lost.GroupBy(r => r.Envelope.Coordinates.Origin).OrderBy(g => g.Key, IdentifierOrder.Sites))
            {
                alerts.Add(new Alert(AlertKind.LostHistory, true)
                {
                    Origin = byOrigin.Key,
                    Changes = new ValueSet<ChangeRef>(byOrigin.Select(Ref)),
                    Subjects = new ValueSet<EntityRef>(byOrigin.SelectMany(WaitsFor)),
                });
            }
        }

        alerts.AddRange(ClockAlerts(Rows()));
        if (IsFenced)
        {
            alerts.Add(new Alert(AlertKind.SelfFenced, true));
        }

        if (HasGoneBack)
        {
            alerts.Add(new Alert(AlertKind.GoneBack, true) { Origin = Store.GoneBackFrom }); // I-10: it stands for good and names the peer.
        }

        // I-10 (decision 98): one alert for each stream an older instance of the peer told of a change other than the one held; it stands for good.
        foreach (var (stream, (peer, sequence)) in Store.Parted.OrderBy(p => p.Key.Site, IdentifierOrder.Sites).ThenBy(p => p.Key.Incarnation, IdentifierOrder.Incarnations))
        {
            alerts.Add(new Alert(AlertKind.StreamParted, true) { Origin = peer, Position = new Coordinates(stream.Site, stream.Incarnation, sequence) });
        }

        if (Store.LastAnswerDeregistered && Store.Incarnation is not null && Store.Mode != SiteMode.Maintenance) // K-4: a restore is fenced by the refusal from the moment it opens.
        {
            alerts.Add(new Alert(AlertKind.DeregisteredByPeer, true));
        }

        // D-7, I-2: one alert for each rejected change, naming its origin and its entity.
        foreach (var (rejection, entity) in Store.AdmissionRejections.Concat(Store.PrunedRejections).Select(r => (r.Change, r.Entity))
            .Concat(Store.Records.Where(r => r.Disposition is { Kind: DispositionKind.Rejected }).Select(r => (Ref(r), r.Envelope.Entity))))
        {
            alerts.Add(new Alert(AlertKind.ChangeRejected, true)
            {
                Origin = rejection.Coordinates.Origin,
                Subjects = new ValueSet<EntityRef>([entity]),
                Changes = new ValueSet<ChangeRef>([rejection]),
            });
        }

        // I-7: a puller that needs what its peer pruned learns it from the pruned-history check, at every handshake and at a restore or an enable. Decision 83 (M87): what it
        // needs is judged against what it holds now, so the alert ends once it has received those changes, from whichever instance and whether or not credited. The record
        // itself is still written only from a credited report (X-3, M73).
        // K-1 (decision 102): what an older instance of the peer said of the stream it writes under itself raises the same alert, judged the same way.
        var prunedPeers = Store.Peers.Where(p => p.Value.Status != PeerStatus.Deregistered && p.Value.Pruned.Concat(p.Value.PrunedByOlder).Any(e => StillNeeded(e.Key, e.Value)))
            .Select(p => (SiteId?)p.Key).ToList();
        if (Store.RestoreStep == RestoreStep.PrunedHistory || Store.EnableRefusedAsPruned)
        {
            prunedPeers.Add(Store.PrunedFrom);
        }

        foreach (var origin in prunedPeers.Distinct())
        {
            alerts.Add(new Alert(AlertKind.PrunedHistory, true) { Origin = origin });
        }

        foreach (var (peer, record) in Store.Peers.Where(p => p.Value.Status != PeerStatus.Deregistered && p.Value.RefusedAsNotRegistered))
        {
            alerts.Add(new Alert(AlertKind.PeerNotRegistered, true) { Origin = peer });
        }

        foreach (var (peer, record) in Store.Peers.Where(p => p.Value.Status != PeerStatus.Deregistered && p.Value.ReportedRules is { } last && last.Current < Build.Rules.MinimumCompatible))
        {
            alerts.Add(new Alert(AlertKind.PeerBelowMinimumRuleVersion, true) { Origin = peer });
        }

        // T-7: lag is zero when the applied watermark has reached a head the peer reported; otherwise it is the wall clock less the creation time
        // at the watermark, which the cursor keeps; a stream of which nothing is applied has none.
        var lag = new Dictionary<OriginStream, TimeSpan>();
        foreach (var stream in Streams())
        {
            var applied = Applied(stream, buffered);
            if (applied == Sequence.Zero || (Store.Peers.TryGetValue(stream.Site, out var origin) && origin.Status == PeerStatus.Deregistered))
            {
                continue; // T-7, K-4: nothing applied has no lag; a deregistered site is not a peer, and its last report is not read.
            }

            var heads = Store.Peers.Values.Where(p => p.Status != PeerStatus.Deregistered && p.ReportedHeads.ContainsKey(stream)).Select(p => p.ReportedHeads[stream]).ToList();
            if (heads.Count != 0 && applied >= heads.Max())
            {
                lag[stream] = TimeSpan.Zero;
            }
            else if ((Store.Records.FirstOrDefault(r => r.Stream == stream && r.Envelope.Coordinates.Sequence == applied)?.Envelope.CreatedAt ?? Store.Cursors[stream].AppliedCreatedAt) is { } created)
            {
                lag[stream] = TimeSpan.FromTicks(Math.Max(0, (Now - created).Ticks));
            }
            else
            {
                lag[stream] = TimeSpan.Zero; // T-7, decision 51 (89), decision 52 (107): something is applied, and no creation time is known (an exporter's own pruned stream): the lag is zero or the wall clock less it, whichever is greater.
            }
        }

        alerts.AddRange(PurgeAlerts(buffered));
        alerts.AddRange(DerivedAlerts(Rows()));
        var projections = Projections.Of(Rows());
        return new SiteReport(new ValueList<Alert>(alerts))
        {
            OldestHeldBackByPeer = OldestHeldBack(),
            Orphaned = new ValueSet<EntityRef>(projections.Content.Where(c => c.Value.IsOrphaned).Select(c => OwnerRef(Rows(), c.Key))),
            ConversationsFlaggedForFurtherRequest = new ValueSet<FlaggedConversation>(FlaggedNow()),
            Lag = new ValueMap<OriginStream, TimeSpan>(lag),
            HlcAheadOfWallClock = Store.LastHlc is { } last ? TimeSpan.FromMilliseconds(last.PhysicalMilliseconds - WallMilliseconds) : null,
            ProjectionsMayDiffer = Store.Peers.Values.Any(p => p.Status != PeerStatus.Deregistered && p.ReportedRules is { } rules && rules.Current != Build.Rules.Current),
        };
    }
}
