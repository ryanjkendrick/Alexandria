using System.Text.Json.Nodes;
using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Reference;

// What a batch does, and the observations of replication, the log and the report.

internal sealed partial class SiteLogic
{
    /// <summary>
    /// Applies the changes a responder served for one fetch, in sequence order, each admitted and judged
    /// (D-7). <paramref name="stopped"/> is set when the fetch asked the instance to stop after applying
    /// some of them: the caller then discards the transaction.
    /// </summary>
    public BatchOutcome ApplyBatch(JsonObject answer, StreamFetch fetch, out bool stopped)
    {
        var delivered = new List<DeliveredChange>();
        var fromBuffer = new List<DeliveredChange>();
        var applied = 0;
        stopped = false;
        foreach (var node in (JsonArray)answer["Changes"]!)
        {
            var change = Wire.ReadChange(node!);
            if (change.Coordinates.Stream != fetch.Stream || change.Coordinates.Sequence > fetch.Through)
            {
                continue;
            }

            delivered.Add(Admit(change, true, fromBuffer));
            applied++;
            if (fetch.StopAfterApplying is { } most && applied >= most)
            {
                stopped = true;
                return new BatchOutcome(ExchangeResult.PullerStopped, ValueList<DeliveredChange>.Empty);
            }
        }

        if (fetch.StopAfterApplying is not null)
        {
            stopped = true;
            return new BatchOutcome(ExchangeResult.PullerStopped, ValueList<DeliveredChange>.Empty);
        }

        return new BatchOutcome(ExchangeResult.Completed, new ValueList<DeliveredChange>(delivered)) { FromBuffer = new ValueList<DeliveredChange>(fromBuffer) };
    }

    /// <summary>A forged change: built from an original, admitted and judged like any received change, moving no cursor.</summary>
    public BatchOutcome ReceiveForged(ChangeEnvelope original, Forgery forgery)
    {
        const long Beyond = 1_000_000_000;
        var coordinates = forgery is Forgery.ReusedCoordinates
            ? original.Coordinates
            : original.Coordinates with { Sequence = new Sequence(original.Coordinates.Sequence.Value + Beyond) };
        var operation = forgery is Forgery.SecondWrite ? OperationKind.Update : original.Operation;
        var payload = forgery is Forgery.SecondWrite && original.Payload is not null && JsonNode.Parse(original.Payload) is JsonObject body
            ? ForgedBody(body)
            : original.Payload;
        var dependencies = forgery is Forgery.ExtraDependency extra ? original.Dependencies.Add(extra.Dependency) : original.Dependencies;
        var envelope = new ChangeEnvelope(
            new ChangeId(Context.Sources.Identifiers.NewVersion7()),
            coordinates,
            original.Hlc,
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
            original.RevisionGraph);
        var fromBuffer = new List<DeliveredChange>();
        var delivered = Admit(envelope, false, fromBuffer);
        return new BatchOutcome(ExchangeResult.Completed, new ValueList<DeliveredChange>([delivered])) { FromBuffer = new ValueList<DeliveredChange>(fromBuffer) };
    }

    private static string ForgedBody(JsonObject body)
    {
        body["Content"] = "forged";
        return body.ToJsonString();
    }

    // ---- Observations -----------------------------------------------------------------------------------------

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
            Store.Incarnation ?? default,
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
                : Store.Incarnation is null ? null : ReadOnlyRefusal(false)?.ReadOnlyReason,
            LastHlc = Store.LastHlc,
            Incarnations = new ValueList<KnownIncarnation>(Entries().Select(e => new KnownIncarnation(e.Site, e.Incarnation, e.IsCurrent) { AdoptionHlc = e.Hlc, Fence = e.Fence })),
            Cursors = new ValueMap<OriginStream, StreamCursor>(cursors),
            Buffer = new ValueList<BufferEntry>(buffered.Select(r => new BufferEntry(
                new ChangeRef(r.Envelope.Id, r.Envelope.Coordinates, r.Envelope.Hlc),
                r.Envelope.Type,
                r.Deferred ? BufferReason.ClockSkew : Recomputation.IsUnknown(r, Build) ? BufferReason.UnknownOperation : BufferReason.MissingDependencies,
                r.StoredAt,
                r.StoredRunTime)
            {
                MissingDependencies = Recomputation.MissingDependencies(r.Envelope, Recomputation.ExistingInRows(Recomputation.Registers([.. counted], Store.BaseRows))),
            })),
            Peers = new ValueList<PeerView>(Store.Peers.OrderBy(p => p.Key).Select(p => PeerViewOf(p.Key, p.Value, buffered))),
            RestoreStep = Store.RestoreStep,
            HighWaterMark = new ValueMap<OriginStream, Sequence>(Store.HighWaterMark),
        };
    }

    /// <summary>X-3: a peer is current when replication with it is enabled, a pull completed within the freshness window, the applied watermarks cover its heads, and nothing from it is buffered.</summary>
    private PeerView PeerViewOf(SiteId peer, PeerRecord record, List<ChangeRecord> buffered) => new(peer, record.Status)
    {
        LastSuccessAt = record.LastSuccessAt,
        AcknowledgedWatermarks = new ValueMap<OriginStream, Sequence>(record.Acknowledged),
        ReportedHeads = new ValueMap<OriginStream, Sequence>(record.ReportedHeads),
        ReportedRules = record.ReportedRules,
        IsCurrent = record.Status == PeerStatus.Enabled
            && record.LastSuccessAt is { } last && Now - last <= Context.Settings.FreshnessWindow
            && record.ReportedHeads.All(h => Applied(h.Key, buffered) >= h.Value)
            && !buffered.Any(r => r.Envelope.Coordinates.Origin == peer),
    };

    public SiteReport Report()
    {
        var buffered = Buffered();
        var alerts = new List<Alert>();
        ChangeRef Ref(ChangeRecord r) => new(r.Envelope.Id, r.Envelope.Coordinates, r.Envelope.Hlc);

        var unknown = buffered.Where(r => !r.Deferred && Recomputation.IsUnknown(r, Build)).ToList();
        if (unknown.Count != 0)
        {
            alerts.Add(new Alert(AlertKind.BufferedUnknown, true) { Changes = new ValueSet<ChangeRef>(unknown.Select(Ref)) });
        }

        var existing = Recomputation.ExistingInRows(Rows());
        var lost = buffered
            .Where(r => !r.Deferred && !Recomputation.IsUnknown(r, Build) && RunTime - r.StoredRunTime > Context.Settings.LostHistoryBound)
            .ToList();
        if (lost.Count != 0)
        {
            alerts.Add(new Alert(AlertKind.LostHistory, true)
            {
                Changes = new ValueSet<ChangeRef>(lost.Select(Ref)),
                Subjects = new ValueSet<EntityRef>(lost.SelectMany(r => Recomputation.MissingDependencies(r.Envelope, existing))),
            });
        }

        alerts.AddRange(ClockAlerts(Rows()));
        if (IsFenced)
        {
            alerts.Add(new Alert(AlertKind.SelfFenced, true));
        }

        var rejected = Store.AdmissionRejections.Concat(Store.Records.Where(r => r.Disposition is { Kind: DispositionKind.Rejected }).Select(Ref)).ToList();
        if (rejected.Count != 0)
        {
            alerts.Add(new Alert(AlertKind.ChangeRejected, true) { Changes = new ValueSet<ChangeRef>(rejected) });
        }

        foreach (var (peer, record) in Store.Peers.Where(p => p.Value.RefusedAsNotRegistered))
        {
            alerts.Add(new Alert(AlertKind.PeerNotRegistered, true) { Origin = peer });
        }

        foreach (var (peer, record) in Store.Peers.Where(p => p.Value.BelowMinimum))
        {
            alerts.Add(new Alert(AlertKind.PeerBelowMinimumRuleVersion, true) { Origin = peer });
        }

        // T-7: lag is zero when the applied watermark has reached the head the peer reported; otherwise the wall clock less the creation time of the change at the watermark.
        var lag = new Dictionary<OriginStream, TimeSpan>();
        foreach (var stream in Streams())
        {
            var applied = Applied(stream, buffered);
            if (applied == Sequence.Zero)
            {
                continue;
            }

            var head = Store.Peers.Values.Select(p => p.ReportedHeads.TryGetValue(stream, out var h) ? h : Sequence.Zero).DefaultIfEmpty(Sequence.Zero).Max();
            if (applied >= head)
            {
                lag[stream] = TimeSpan.Zero;
            }
            else if (Store.Records.FirstOrDefault(r => r.Stream == stream && r.Envelope.Coordinates.Sequence == applied) is { } at)
            {
                lag[stream] = TimeSpan.FromTicks(Math.Max(0, (Now - at.Envelope.CreatedAt).Ticks));
            }
        }

        return new SiteReport(new ValueList<Alert>(alerts))
        {
            Lag = new ValueMap<OriginStream, TimeSpan>(lag),
            HlcAheadOfWallClock = Store.LastHlc is { } last ? TimeSpan.FromMilliseconds(last.PhysicalMilliseconds - WallMilliseconds) : null,
            ProjectionsMayDiffer = Store.Peers.Values.Any(p => p.ReportedRules is { } rules && rules.Current != Build.Rules.Current),
        };
    }
}
