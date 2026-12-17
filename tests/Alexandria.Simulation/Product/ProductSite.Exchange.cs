using Alexandria.Replication.Apply;
using Alexandria.Replication.Sites;
using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Product;

// The exchange: each step of a pull, the product's own loop, the responder, and a forged delivery.
// The forgery is built here from the original change, as a faulty or hostile peer would build it;
// the product admits and judges it like any received change.
public sealed partial class ProductSiteHost
{
    /// <summary>The first sequence a forgery takes in its original's stream: one its origin will never reach.</summary>
    private const long ForgedSequences = 1L << 62;

    /// <summary>
    /// The sequences each instance of a site forges in: a span of its own, by its instance number, so
    /// that every forgery has coordinates of its own, as the contract gives it. An instance restored
    /// from a backup holds the forgeries of the instance it was taken from, and numbering from the
    /// start of the same span would give a new forgery the coordinates of one it already holds (the
    /// fuzzer's c62).
    /// </summary>
    private const long ForgeriesPerInstance = 1L << 40;

    private long _forgeries;

    public async Task<PullHandshake> OpenPull(IPeerChannel responder)
    {
        ArgumentNullException.ThrowIfNull(responder);
        var handshake = await _site.OpenPull(PeerOf(responder), new ChannelLink(responder));
        if (handshake.Outcome != ExchangeOutcome.Unreachable)
        {
            Reached(responder);
        }

        return new PullHandshake(Map(handshake.Outcome))
        {
            Streams = new ValueList<StreamExtent>(handshake.Streams.Select(s => new StreamExtent(s.Stream, s.After, s.Through))),
            FromBuffer = Map(handshake.FromBuffer),
            ResponderFenced = handshake.ResponderFenced,
            PullerFenced = handshake.PullerFenced,
        };
    }

    /// <summary>
    /// One batch. With <see cref="StreamFetch.StopAfterApplying"/> the instance crashes after
    /// applying that many changes, inside the transaction that applied the last of them, which
    /// rolls back. Each purge is a transaction of its own (X-4), so what committed before the last
    /// purge's boundary stays (decision 59).
    /// </summary>
    public async Task<BatchOutcome> PullChanges(IPeerChannel responder, StreamFetch fetch)
    {
        ArgumentNullException.ThrowIfNull(responder);
        ArgumentNullException.ThrowIfNull(fetch);
        var crash = fetch.StopAfterApplying is { } count ? new Crash(count) : null;
        try
        {
            var batch = await _site.PullChanges(PeerOf(responder), new ChannelLink(responder), fetch.Stream, fetch.Through, fetch.Limit, crash);
            if (crash is not null && batch.Outcome == ExchangeOutcome.Completed)
            {
                // A batch that brought nothing to apply ends with the stop all the same.
                return new BatchOutcome(ExchangeResult.PullerStopped, ValueList<DeliveredChange>.Empty);
            }

            return new BatchOutcome(Map(batch.Outcome), Map(batch.Delivered)) { FromBuffer = Map(batch.FromBuffer) };
        }
        catch (CrashException)
        {
            return new BatchOutcome(ExchangeResult.PullerStopped, ValueList<DeliveredChange>.Empty);
        }
    }

    public async Task<ChunkSetOutcome> PullChunkSets(IPeerChannel responder)
    {
        ArgumentNullException.ThrowIfNull(responder);
        var chunks = await _site.PullChunkSets(PeerOf(responder), new ChannelLink(responder));
        return new ChunkSetOutcome(new ValueList<EntityRef>(chunks.ChunkSetsObtained)) { FromBuffer = Map(chunks.FromBuffer) };
    }

    public async Task<DeliveryReport> PullEverything(IPeerChannel responder)
    {
        ArgumentNullException.ThrowIfNull(responder);
        var pull = await _site.Pull(PeerOf(responder), new ChannelLink(responder));
        if (pull.Outcome != ExchangeOutcome.Unreachable)
        {
            Reached(responder);
        }

        return new DeliveryReport(Context.Instance, responder.Peer, Map(pull.Outcome), Map(pull.Delivered))
        {
            FromBuffer = Map(pull.FromBuffer),
            ChunkSetsObtained = new ValueList<EntityRef>(pull.ChunkSetsObtained),
            ResponderFenced = pull.ResponderFenced,
            PullerFenced = pull.PullerFenced,
        };
    }

    public async Task<ExchangeMessage> Respond(SiteId caller, ExchangeMessage request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new ExchangeMessage(await _site.Respond(caller, request.Content.ToArray()));
    }

    public async Task<BatchOutcome> ReceiveForged(ChangeEnvelope original, Forgery forgery)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(forgery);
        var received = await _site.ReceiveOutOfStream(Forge(original, forgery));
        return new BatchOutcome(Map(received.Outcome), Map(received.Received)) { FromBuffer = Map(received.FromBuffer) };
    }

    /// <summary>
    /// A change no correct stream carries, from the original: a new identifier, at the original's
    /// coordinates or at coordinates of its stream that its origin will never reach, and with the
    /// original's HLC, which its incarnation stamped. A second write is an update of the row the
    /// original created, with other content.
    /// </summary>
    private ChangeEnvelope Forge(ChangeEnvelope original, Forgery forgery)
    {
        var id = new ChangeId(Context.Sources.Identifiers.NewVersion7());
        var beyond = original.Coordinates with { Sequence = new Sequence(ForgedSequences + (Context.Instance.Instance * ForgeriesPerInstance) + ++_forgeries) };
        var (coordinates, operation, payload, dependencies) = forgery switch
        {
            Forgery.ReusedCoordinates => (original.Coordinates, original.Operation, original.Payload, original.Dependencies),
            Forgery.OtherCoordinates => (beyond, original.Operation, original.Payload, original.Dependencies),
            Forgery.SecondWrite => (beyond, OperationKind.Update, original.IsStub ? null : "{\"Forged\":true}", original.Dependencies),
            Forgery.ExtraDependency extra => (beyond, original.Operation, original.Payload, original.Dependencies.Add(extra.Dependency)),
            Forgery.MaximalCounter => (beyond, original.Operation, original.Payload, original.Dependencies),
            _ => throw new NotSupportedException($"The host does not know the forgery {forgery.GetType().Name}."),
        };
        var hlc = forgery is Forgery.MaximalCounter
            ? new Hlc(original.Hlc.PhysicalMilliseconds, uint.MaxValue, original.Hlc.Site, original.Hlc.Incarnation)
            : original.Hlc;
        return new ChangeEnvelope(
            id,
            coordinates,
            hlc,
            original.CreatedAt,
            original.EntityType,
            original.EntityId,
            original.PurgeScope,
            operation,
            payload,
            original.IsStub ? ValueSet<EntityRef>.Empty : dependencies,
            original.ActorId,
            original.BlobHashes,
            original.IsStub,
            original.RevisionGraph,
            original.RemovalVersion,
            original.PurgeRoot,
            original.PurgedRevision);
    }

    private SiteId PeerOf(IPeerChannel channel) => Context.Directory.IdOf(channel.Peer);

    private static ExchangeResult Map(ExchangeOutcome outcome) => outcome switch
    {
        ExchangeOutcome.Completed => ExchangeResult.Completed,
        ExchangeOutcome.Unreachable => ExchangeResult.Unreachable,
        ExchangeOutcome.NotRegistered => ExchangeResult.NotRegistered,
        ExchangeOutcome.RefusedDeregistered => ExchangeResult.RefusedDeregistered,
        ExchangeOutcome.RefusedRuleVersion => ExchangeResult.RefusedRuleVersion,
        ExchangeOutcome.GoneBack => ExchangeResult.GoneBack,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
    };

    private static ValueList<DeliveredChange> Map(IEnumerable<ReceivedChange> received) =>
        new(received.Select(r => new DeliveredChange(new ChangeRef(r.Id, r.Coordinates, r.Hlc), r.Type)
        {
            Disposition = r.Disposition,
            Buffered = r.Buffered,
            MovedClock = r.MovedClock,
        }));

    /// <summary>The crash of <see cref="Pull.StopAfterApplying"/>: thrown inside the transaction applying the change, which rolls that transaction back.</summary>
    private sealed class Crash(int after) : IBatchObserver
    {
        public void Judged(int count, int total)
        {
            if (count >= after || count == total)
            {
                throw new CrashException();
            }
        }
    }

    private sealed class CrashException : Exception
    {
        public CrashException()
            : base("The instance stopped in the middle of a batch.")
        {
        }
    }
}
