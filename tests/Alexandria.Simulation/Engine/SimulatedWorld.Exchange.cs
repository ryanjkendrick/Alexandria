using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Engine;

// Delivery: the engine moves bytes between instances and chooses the order across streams; what a
// responder serves and what a puller selects and does with it are the hosts'.
public sealed partial class SimulatedWorld
{
    private Task<DeliveryReport> Pull(Pull pull)
    {
        ArgumentNullException.ThrowIfNull(pull.Selection);
        return Exchange(Get(pull.Puller), Get(pull.Responder), pull);
    }

    /// <summary>
    /// One pull. An unqualified pull of everything is the product's own loop
    /// (<see cref="ISiteHost.PullEverything"/>). Any other is conducted here: the handshake; then,
    /// for the selection, batches of one stream at a time in the order the selection gives; then the
    /// chunk sets. Every batch of a stream continues from what the previous batch reached, so a
    /// stream is always taken in sequence order. A handshake that was not completed is the answer.
    /// Otherwise it answers with the result of the last step made, as the puller stands at the end
    /// (<see cref="AnswerAsThePullerStands"/>). The product's loop does the same for itself.
    /// </summary>
    private async Task<DeliveryReport> Exchange(Instance puller, Instance responder, Pull pull)
    {
        if (puller.Ref.Name == responder.Ref.Name)
        {
            throw new InvalidOperationException($"{puller} and {responder} are instances of one site, which never pull from each other.");
        }

        var exchange = new ExchangeRecord(puller.Ref, responder.Ref);
        if (!await CanReach(puller, responder) || await ModeOf(puller) is SiteMode.OpenIsolated or SiteMode.GoneBack)
        {
            Record($"pull {puller}<-{responder}: unreachable");
            return exchange.Report(ExchangeResult.Unreachable);
        }

        var channel = new Channel(this, puller, responder);
        if (pull.Selection is PullSelection.Everything && pull.BatchSize is null && !pull.DeliverTwice && pull.StopAfterApplying is null)
        {
            var whole = await puller.RequireHost.PullEverything(channel);
            Record($"pull {puller}<-{responder}: everything by the product's loop, {whole.Result}, {whole.Delivered.Count} delivered");
            if (whole.Puller != puller.Ref || whole.Responder != responder.Ref)
            {
                throw new InvalidOperationException(
                    $"{puller}'s pull of everything reported {whole.Puller}<-{whole.Responder}, not {puller}<-{responder}.");
            }

            return whole;
        }

        var handshake = await puller.RequireHost.OpenPull(channel);
        exchange.Add(handshake);
        Record($"pull {puller}<-{responder}: handshake {Describe(handshake)}");
        if (handshake.Result != ExchangeResult.Completed)
        {
            return exchange.Report(handshake.Result);
        }

        if (pull.Selection is PullSelection.HandshakeOnly)
        {
            return exchange.Report(await AnswerAsThePullerStands(puller, handshake.Result));
        }

        var run = new PullRun(this, puller, channel, exchange, handshake, pull);
        var result = await run.Deliver();
        if (result == ExchangeResult.PullerStopped)
        {
            await StopHost(puller);
        }

        if (result != ExchangeResult.Completed)
        {
            return exchange.Report(await AnswerAsThePullerStands(puller, result));
        }

        var chunks = await puller.RequireHost.PullChunkSets(channel);
        exchange.Add(chunks);
        return exchange.Report(await AnswerAsThePullerStands(puller, chunks.Result));
    }

    /// <summary>
    /// What a pull whose handshake was completed answers, and whose last step came to <paramref name="result"/>,
    /// by how its puller stands when it ends (I-9, decisions 147 and 149). Whether it has gone back is asked
    /// first: the pull whose own step found it says so, and to any other the peer is out of reach, whatever was
    /// completed or refused. At a restore or a seed load stopped at pruned history the pull is completed,
    /// whatever was not asked for, was dropped or got no answer; a refusal is still its answer.
    /// In a race the other action may run between the last step and this, as it may where a host's own loop
    /// begins a transaction to ask. Outside a race nobody could, and no transaction begins here, so nobody is told.
    /// </summary>
    private async Task<ExchangeResult> AnswerAsThePullerStands(Instance puller, ExchangeResult result)
    {
        if (puller.IsRunning && _interleaving.RaceRunning)
        {
            await _interleaving.Yield();
        }

        if (!puller.IsRunning)
        {
            return result;
        }

        var state = await puller.RequireHost.Replication();
        if (state.Mode == SiteMode.GoneBack)
        {
            return result == ExchangeResult.GoneBack ? result : ExchangeResult.Unreachable;
        }

        return result == ExchangeResult.Unreachable && state.RestoreStep == RestoreStep.PrunedHistory
            ? ExchangeResult.Completed
            : result;
    }

    /// <summary>
    /// Rounds of pulls Everything between open instances (Semantics.cs, Settle). The pairs of a round
    /// are chosen at its start. A round brought something when an exchange delivered a change, moved
    /// one out of the buffer, reported a fence, or changed the incarnations the puller knows.
    /// </summary>
    private async Task<ValueList<DeliveryReport>> Settle(Settle settle)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(settle.MaxRounds);
        var reports = new List<DeliveryReport>();
        for (var round = 1; round <= settle.MaxRounds; round++)
        {
            var pairs = await SettlePairs();
            Record($"settle round {round}: {string.Join(", ", pairs.Select(p => $"{p.Puller}<-{p.Responder}"))}");
            var brought = false;
            foreach (var (puller, responder) in pairs)
            {
                var before = (await puller.RequireHost.Replication()).Incarnations;
                var report = await Exchange(puller, responder, EverythingFrom(puller, responder));
                reports.Add(report);
                var after = (await puller.RequireHost.Replication()).Incarnations;
                brought |= report.Delivered.Count > 0 || report.FromBuffer.Count > 0
                    || report.ResponderFenced || report.PullerFenced || !before.Equals(after);
            }

            if (!brought)
            {
                break;
            }
        }

        return new ValueList<DeliveryReport>(reports);
    }

    private static Pull EverythingFrom(Instance puller, Instance responder) =>
        new(puller.Ref, responder.Ref, new PullSelection.Everything());

    /// <summary>
    /// Every ordered pair (X, Y) of open instances of different sites whose link is up and where X's
    /// site has Y's site registered as an enabled peer, by site name, then instance, puller first.
    /// </summary>
    private async Task<List<(Instance Puller, Instance Responder)>> SettlePairs()
    {
        var open = new List<(Instance Instance, ReplicationState State)>();
        foreach (var instance in OrderedInstances().Where(i => i.IsRunning))
        {
            var state = await instance.RequireHost.Replication();
            if (state.Mode is not (SiteMode.Maintenance or SiteMode.OpenIsolated or SiteMode.Stopped or SiteMode.GoneBack))
            {
                open.Add((instance, state));
            }
        }

        var pairs = new List<(Instance, Instance)>();
        foreach (var (puller, state) in open)
        {
            foreach (var (responder, _) in open)
            {
                if (responder.Ref.Name != puller.Ref.Name
                    && IsLinkUp(puller.Ref, responder.Ref)
                    && state.Peers.Any(p => p.Peer == responder.Site && p.Status == PeerStatus.Enabled))
                {
                    pairs.Add((puller, responder));
                }
            }
        }

        return pairs;
    }

    /// <summary>
    /// A forged change is built by the receiver's host from the original, found in the log of the
    /// first instance, by site name and instance, that holds it whole (or in any form if none does).
    /// The report names that instance as the responder. A stopped receiver, or one opened isolated or
    /// gone back (it takes part in no exchange), is unreachable.
    /// </summary>
    private async Task<DeliveryReport> DeliverForged(DeliverForged forged)
    {
        ArgumentNullException.ThrowIfNull(forged.Forgery);
        var receiver = Get(forged.Receiver);
        var (source, original) = await FindChange(forged.Original);
        if (!receiver.IsRunning || await ModeOf(receiver) is SiteMode.OpenIsolated or SiteMode.GoneBack)
        {
            return new DeliveryReport(receiver.Ref, source, ExchangeResult.Unreachable, ValueList<DeliveredChange>.Empty);
        }

        var outcome = await receiver.RequireHost.ReceiveForged(original, forged.Forgery);
        return new DeliveryReport(receiver.Ref, source, outcome.Result, outcome.Delivered) { FromBuffer = outcome.FromBuffer };
    }

    /// <summary>The original is found as <see cref="DeliverForged"/> finds it; the host of the instance whose log it is puts the forgery there.</summary>
    private async Task<Done> ForgeInLog(ForgeInLog forge)
    {
        ArgumentNullException.ThrowIfNull(forge.Forgery);
        var (_, original) = await FindChange(forge.Original);
        await RequireRunning(forge.Site, nameof(ForgeInLog)).RequireHost.ForgeInLog(forge.Change, original, forge.Forgery);
        return default;
    }

    private async Task<Done> ForgeHeldChunks(ForgeHeldChunks forge)
    {
        ArgumentNullException.ThrowIfNull(forge.Chunks);
        await RequireRunning(forge.Site, nameof(ForgeHeldChunks)).RequireHost.ForgeHeldChunks(forge.Generation, forge.Chunks);
        return default;
    }

    private async Task<Done> ForgeServedChunks(ForgeServedChunks forge)
    {
        ArgumentNullException.ThrowIfNull(forge.Chunks);
        await RequireRunning(forge.Site, nameof(ForgeServedChunks)).RequireHost.ForgeServedChunks(forge.Generation, forge.Chunks);
        return default;
    }

    private async Task<(SiteRef Source, ChangeEnvelope Envelope)> FindChange(ChangeRef change)
    {
        (SiteRef, ChangeEnvelope)? anyForm = null;
        foreach (var instance in OrderedInstances())
        {
            var log = await instance.RequireHost.Log();
            foreach (var stored in log.Changes.Where(c => c.Envelope.Id == change.Id))
            {
                if (stored.Form == StoredForm.Whole)
                {
                    return (instance.Ref, stored.Envelope);
                }

                anyForm ??= (instance.Ref, stored.Envelope);
            }
        }

        return anyForm ?? throw new InvalidOperationException($"No instance holds the change {change.Id} to forge from.");
    }

    // ---- Reachability and channels ----------------------------------------------------------

    /// <summary>
    /// Whether a request from one instance can reach another: different sites, the link up, both
    /// running, or the caller in its start, and the peer neither in maintenance nor opened isolated nor gone back (it answers no
    /// one then).
    /// </summary>
    private async Task<bool> CanReach(Instance caller, Instance peer) =>
        caller.Ref.Name != peer.Ref.Name
        && IsLinkUp(caller.Ref, peer.Ref)
        && (caller.IsRunning || caller.IsStarting)
        && peer.IsRunning
        && await ModeOf(peer) is not (SiteMode.Maintenance or SiteMode.OpenIsolated or SiteMode.GoneBack);

    private static async Task<SiteMode> ModeOf(Instance instance) => (await instance.RequireHost.Replication()).Mode;

    /// <summary>
    /// The peer a restore, a seed or an adoption talks to: the most recent instance of the other site
    /// that this instance has a link with, preferring one whose link is up and that runs.
    /// </summary>
    private Instance PeerOf(Instance instance)
    {
        var others = OrderedInstances().Where(i => i.Ref.Name != instance.Ref.Name).ToList();
        var linked = others.Where(i => HasLink(instance.Ref, i.Ref)).ToList();
        return linked.LastOrDefault(i => i.IsRunning && IsLinkUp(instance.Ref, i.Ref))
            ?? linked.LastOrDefault()
            ?? others.Last();
    }

    private Channel ChannelToPeer(Instance instance) => new(this, instance, PeerOf(instance));

    /// <summary>A channel the engine checks at every request: bytes are copied both ways.</summary>
    private sealed class Channel(SimulatedWorld world, Instance caller, Instance peer) : IPeerChannel
    {
        public SiteRef Peer => peer.Ref;

        public async Task<ExchangeMessage?> Send(ExchangeMessage request)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (!await world.CanReach(caller, peer))
            {
                world.Record($"send {caller}->{peer}: unreachable");
                return null;
            }

            var answer = await peer.RequireHost.Respond(caller.Site, new ExchangeMessage(request.Content.Span));
            world.Record($"send {caller}->{peer}: {request} answered with {answer}");
            return new ExchangeMessage(answer.Content.Span);
        }
    }

    /// <summary>Passes requests on and keeps the answers, so that they can be delivered again.</summary>
    private sealed class RecordingChannel(IPeerChannel inner) : IPeerChannel
    {
        public List<ExchangeMessage> Answers { get; } = [];

        public SiteRef Peer => inner.Peer;

        public async Task<ExchangeMessage?> Send(ExchangeMessage request)
        {
            var answer = await inner.Send(request);
            if (answer is not null)
            {
                Answers.Add(answer);
            }

            return answer;
        }
    }

    /// <summary>
    /// Answers each request with the next of the answers recorded earlier, whatever it asks: a batch
    /// delivered a second time, as after a lost acknowledgement (D-7). Null once they run out.
    /// </summary>
    private sealed class ReplayChannel(SiteRef peer, IReadOnlyList<ExchangeMessage> answers) : IPeerChannel
    {
        private int _next;

        public SiteRef Peer => peer;

        public Task<ExchangeMessage?> Send(ExchangeMessage request) =>
            Task.FromResult(_next < answers.Count ? new ExchangeMessage(answers[_next++].Content.Span) : null);
    }

    /// <summary>What one exchange has done so far, and the report it makes.</summary>
    private sealed class ExchangeRecord(SiteRef puller, SiteRef responder)
    {
        private readonly List<DeliveredChange> _delivered = [];
        private readonly List<DeliveredChange> _fromBuffer = [];
        private ValueList<EntityRef> _chunkSets = ValueList<EntityRef>.Empty;
        private bool _responderFenced;
        private bool _pullerFenced;

        public void Add(PullHandshake handshake)
        {
            _fromBuffer.AddRange(handshake.FromBuffer);
            _responderFenced = handshake.ResponderFenced;
            _pullerFenced = handshake.PullerFenced;
        }

        public void Add(BatchOutcome batch)
        {
            _delivered.AddRange(batch.Delivered);
            _fromBuffer.AddRange(batch.FromBuffer);
        }

        public void Add(ChunkSetOutcome chunks)
        {
            _fromBuffer.AddRange(chunks.FromBuffer);
            _chunkSets = chunks.Obtained;
        }

        public DeliveryReport Report(ExchangeResult result) =>
            new(puller, responder, result, new ValueList<DeliveredChange>(_delivered))
            {
                FromBuffer = new ValueList<DeliveredChange>(_fromBuffer),
                ChunkSetsObtained = _chunkSets,
                ResponderFenced = _responderFenced,
                PullerFenced = _pullerFenced,
            };
    }

    /// <summary>The batches of one pull, in the order its selection gives.</summary>
    private sealed class PullRun(
        SimulatedWorld world, Instance puller, Channel channel, ExchangeRecord exchange, PullHandshake handshake, Pull pull)
    {
        private readonly Dictionary<OriginStream, StreamExtent> _extents = handshake.Streams.ToDictionary(e => e.Stream);
        private readonly Dictionary<OriginStream, Sequence> _reached = handshake.Streams.ToDictionary(e => e.Stream, e => e.After);
        private int? _stopAfterApplying = pull.StopAfterApplying;

        public async Task<ExchangeResult> Deliver()
        {
            switch (pull.Selection)
            {
                case PullSelection.Everything:
                    foreach (var extent in handshake.Streams)
                    {
                        var result = await Move(extent.Stream, extent.Through, pull.BatchSize);
                        if (result != ExchangeResult.Completed)
                        {
                            return result;
                        }
                    }

                    return ExchangeResult.Completed;

                case PullSelection.Through through:
                    return await MoveThrough(through.Change);

                case PullSelection.InOrder inOrder:
                    foreach (var change in inOrder.Changes)
                    {
                        var result = await MoveThrough(change);
                        if (result != ExchangeResult.Completed)
                        {
                            return result;
                        }
                    }

                    return ExchangeResult.Completed;

                case PullSelection.Batch batch:
                    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batch.Count);
                    if (!_extents.TryGetValue(batch.Stream, out var batchExtent) || _reached[batch.Stream] >= batchExtent.Through)
                    {
                        return ExchangeResult.Completed;
                    }

                    return (await OneBatch(batch.Stream, batchExtent.Through, batch.Count)).Result;

                case PullSelection.RandomOrder randomOrder:
                    return await Interleave(new SeededRandom(randomOrder.Seed));

                default:
                    throw new NotSupportedException($"The engine does not know the selection {pull.Selection.GetType().Name}.");
            }
        }

        /// <summary>The change's stream up to and including it, narrowed to what the puller selected.</summary>
        private Task<ExchangeResult> MoveThrough(ChangeRef change)
        {
            var stream = change.Coordinates.Stream;
            if (!_extents.TryGetValue(stream, out var extent))
            {
                return Task.FromResult(ExchangeResult.Completed);
            }

            var target = change.Coordinates.Sequence < extent.Through ? change.Coordinates.Sequence : extent.Through;
            return Move(stream, target, pull.BatchSize);
        }

        private async Task<ExchangeResult> Move(OriginStream stream, Sequence target, int? limit)
        {
            while (_reached[stream] < target)
            {
                var (result, advanced) = await OneBatch(stream, target, limit);
                if (result != ExchangeResult.Completed || !advanced)
                {
                    return result;
                }
            }

            return ExchangeResult.Completed;
        }

        /// <summary>Everything, one batch at a time from a stream drawn from the seed among those not yet done.</summary>
        private async Task<ExchangeResult> Interleave(SeededRandom random)
        {
            var remaining = handshake.Streams.Where(e => e.After < e.Through).ToList();
            while (remaining.Count > 0)
            {
                var index = random.Next(remaining.Count);
                var extent = remaining[index];
                var (result, advanced) = await OneBatch(extent.Stream, extent.Through, pull.BatchSize);
                if (result != ExchangeResult.Completed)
                {
                    return result;
                }

                if (!advanced || _reached[extent.Stream] >= extent.Through)
                {
                    remaining.RemoveAt(index);
                }
            }

            return ExchangeResult.Completed;
        }

        private async Task<(ExchangeResult Result, bool Advanced)> OneBatch(OriginStream stream, Sequence through, int? limit)
        {
            if (limit is <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(limit), limit, "A batch limit is positive.");
            }

            var fetch = new StreamFetch(stream, through) { Limit = limit, StopAfterApplying = _stopAfterApplying };
            _stopAfterApplying = null;
            var recording = new RecordingChannel(channel);
            var outcome = await puller.RequireHost.PullChanges(recording, fetch);
            exchange.Add(outcome);
            world.Record($"batch {puller}: {Describe(fetch)} -> {outcome.Result}, {outcome.Delivered.Count} delivered");
            if (outcome.Result != ExchangeResult.Completed)
            {
                return (outcome.Result, false);
            }

            if (pull.DeliverTwice)
            {
                var again = await puller.RequireHost.PullChanges(new ReplayChannel(channel.Peer, recording.Answers), fetch with { StopAfterApplying = null });
                exchange.Add(again);
                world.Record($"batch {puller} again: {again.Result}, {again.Delivered.Count} delivered");
            }

            var ofStream = outcome.Delivered.Where(d => d.Change.Coordinates.Stream == stream).Select(d => d.Change.Coordinates.Sequence).ToList();
            if (ofStream.Any(s => s > through))
            {
                throw new InvalidOperationException(
                    $"{puller} was given {stream} up to {ofStream.Max()} for a fetch through {through}: a host keeps to the bounds of a fetch.");
            }

            if (limit is { } most && ofStream.Count > most)
            {
                throw new InvalidOperationException(
                    $"{puller} was given {ofStream.Count} changes of {stream} for a fetch of at most {most}: a host keeps to the bounds of a fetch.");
            }

            if (ofStream.Count == 0)
            {
                return (ExchangeResult.Completed, false);
            }

            var reached = ofStream.Max();
            if (reached <= _reached[stream])
            {
                throw new InvalidOperationException(
                    $"{puller} was given no change of {stream} above {_reached[stream]}: a fetch is answered from what the puller holds.");
            }

            _reached[stream] = reached;
            return (ExchangeResult.Completed, true);
        }
    }
}
