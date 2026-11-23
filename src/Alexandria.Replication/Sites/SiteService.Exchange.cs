using Alexandria.Core;
using Alexandria.Core.Clocks;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Protocol;

namespace Alexandria.Replication.Sites;

/// <summary>How an exchange ended, for the puller.</summary>
public enum ExchangeOutcome
{
    Completed,

    /// <summary>No answer: the link is down, the peer serves no one now, or the transport failed.</summary>
    Unreachable,

    /// <summary>The peer has not registered this site (K-4): it is out of reach for this exchange, and an alert stands.</summary>
    NotRegistered,

    /// <summary>The peer deregistered this site (K-4).</summary>
    RefusedDeregistered,

    /// <summary>One side's rule version is below the other's minimum compatible version (P-9).</summary>
    RefusedRuleVersion,
}

/// <summary>One stream the puller selects: it holds it through <see cref="After"/> and takes it through <see cref="Through"/> (I-7).</summary>
public sealed record StreamSpan(OriginStream Stream, Sequence After, Sequence Through);

/// <summary>The evaluated handshake of a pull: its outcome, the streams selected, and the changes that left the buffer.</summary>
public sealed record HandshakeResult(ExchangeOutcome Outcome)
{
    public IReadOnlyList<StreamSpan> Streams { get; init; } = [];

    public IReadOnlyList<ReceivedChange> FromBuffer { get; init; } = [];
}

/// <summary>What a pull, or one batch of it, did.</summary>
public sealed record PullResult(ExchangeOutcome Outcome, IReadOnlyList<ReceivedChange> Delivered, IReadOnlyList<ReceivedChange> FromBuffer)
{
    public static PullResult Of(ExchangeOutcome outcome) => new(outcome, [], []);
}

// The exchange (replication document, "Peer protocol"): the puller's steps, its own loop built from
// them, and the responder. Nothing holds a transaction while a message is in flight: each side
// reads or writes in transactions of its own between the messages.
public sealed partial class SiteService
{
    private BuildProfile _build = BuildProfile.Current;

    /// <summary>What the running build implements; replaced by an upgrade or a downgrade (D-9, P-9).</summary>
    public BuildProfile Build => _build;

    /// <summary>
    /// Runs from now on as the given build. Nothing is judged again now: buffered changes are judged
    /// again in the next exchange (T-4, D-9).
    /// </summary>
    public void SetBuild(BuildProfile build) => _build = build ?? throw new ArgumentNullException(nameof(build));

    // ---- The puller -------------------------------------------------------------------------

    /// <summary>
    /// The product's own pull loop, which the background cycle uses: the handshake, then every
    /// selected stream batch by batch to the extent selected, then the chunk sets; built from the
    /// same steps as <see cref="OpenPull"/>, <see cref="PullChanges"/> and <see cref="PullChunkSets"/>.
    /// </summary>
    public async Task<PullResult> Pull(SiteId peer, IPeerLink link, CancellationToken cancellationToken = default)
    {
        var handshake = await OpenPull(peer, link, cancellationToken);
        var delivered = new List<ReceivedChange>();
        var fromBuffer = new List<ReceivedChange>(handshake.FromBuffer);
        if (handshake.Outcome != ExchangeOutcome.Completed)
        {
            return new PullResult(handshake.Outcome, delivered, fromBuffer);
        }

        foreach (var span in handshake.Streams)
        {
            var reached = span.After;
            while (reached < span.Through)
            {
                var batch = await PullChanges(peer, link, span.Stream, span.Through, null, null, cancellationToken);
                delivered.AddRange(batch.Delivered);
                fromBuffer.AddRange(batch.FromBuffer);
                if (batch.Outcome != ExchangeOutcome.Completed)
                {
                    return new PullResult(batch.Outcome, delivered, fromBuffer);
                }

                var highest = batch.Delivered.Where(d => d.Coordinates.Stream == span.Stream).Select(d => d.Coordinates.Sequence).DefaultIfEmpty(reached).Max();
                if (highest <= reached)
                {
                    break;
                }

                reached = highest;
            }
        }

        var chunks = await PullChunkSets(peer, link, cancellationToken);
        fromBuffer.AddRange(chunks.FromBuffer);
        return new PullResult(chunks.Outcome, delivered, fromBuffer);
    }

    /// <summary>
    /// Opens a pull: sends the handshake (the acknowledgement, the incarnations this site knows, the
    /// versions, its wall clock) and evaluates the answer under the exclusion: the refusals of K-4
    /// and P-9; the responder's clock, which may corroborate this site's (T-5); the peer's report,
    /// kept for retention and lag (X-3, T-7) and for the incarnation update of P0-11; the buffer
    /// judged again (T-4); and the selection of every stream the responder holds beyond what this
    /// site holds, each to its head, a retired incarnation to its fence (I-7).
    /// </summary>
    public async Task<HandshakeResult> OpenPull(SiteId peer, IPeerLink link, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(link);
        var request = await _store.Read(
            async reader => new PullRequest(
                _environment.WallClock.GetUtcNow(),
                ReplicationProtocol.Version,
                RulesStated.Of(_build.Rules),
                [.. (await KnownIncarnations(reader, cancellationToken)).Select(Reported)],
                [.. (await reader.Cursors(cancellationToken)).Select(c => new StreamPosition(c.Stream, c.AppliedWatermark))]),
            cancellationToken);

        switch (await Ask(link, request, cancellationToken))
        {
            case PullAnswer answer:
                return await _store.Transactions.Run(new PullerHandshake(this, peer, answer), cancellationToken);
            case RefusedAnswer refused:
                return new HandshakeResult(await Refused(peer, refused, cancellationToken));
            default:
                return new HandshakeResult(ExchangeOutcome.Unreachable);
        }
    }

    /// <summary>
    /// Asks for the next changes of one stream after what this site has received, none above
    /// <paramref name="through"/>, at most <paramref name="limit"/>, and applies them as one batch in
    /// one transaction (D-7). Called again with a link that replays earlier answers, it receives them
    /// again, and admission skips what it holds.
    /// </summary>
    public async Task<PullResult> PullChanges(
        SiteId peer,
        IPeerLink link,
        OriginStream stream,
        Sequence through,
        int? limit,
        IBatchObserver? observer,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(link);
        var most = limit ?? ReplicationProtocol.DefaultBatchLimit;
        var after = await _store.Read(async r => (await r.Cursor(stream, cancellationToken))?.ReceivedSequence ?? Sequence.Zero, cancellationToken);
        var request = new ChangesRequest(_environment.WallClock.GetUtcNow(), stream, after, through, most);
        switch (await Ask(link, request, cancellationToken))
        {
            case ChangesAnswer answer:
                List<ChangeEnvelope> changes;
                try
                {
                    changes = [.. answer.Changes.Select(c => c.ToEnvelope())];
                }
                catch (ArgumentException)
                {
                    // A change that breaks the envelope's invariants failed in transport (ChangeEnvelope).
                    return PullResult.Of(ExchangeOutcome.Unreachable);
                }

                changes = [.. changes.Where(c => c.Coordinates.Stream == stream && c.Coordinates.Sequence <= through).Take(most)];
                var applied = await _store.Transactions.Run(
                    new ReceiveTransaction(changes, stream, _build, _environment.SkewBound, () => _environment.WallClock.GetUtcNow(), CurrentRunTime, observer),
                    cancellationToken);
                return new PullResult(ExchangeOutcome.Completed, applied.Received, applied.FromBuffer);
            case RefusedAnswer refused:
                return PullResult.Of(await Refused(peer, refused, cancellationToken));
            default:
                return PullResult.Of(ExchangeOutcome.Unreachable);
        }
    }

    /// <summary>The last part of an exchange: the chunk sets asked for under G-8, which arrive with package P0-15.</summary>
    public Task<PullResult> PullChunkSets(SiteId peer, IPeerLink link, CancellationToken cancellationToken = default) =>
        Task.FromResult(PullResult.Of(ExchangeOutcome.Completed));

    /// <summary>
    /// A change that came from no stream, as a faulty or hostile peer would send one: admitted and
    /// judged like any received change, in a transaction of its own, moving no cursor (D-7).
    /// </summary>
    public Task<BatchResult> ReceiveOutOfStream(ChangeEnvelope change, CancellationToken cancellationToken = default) =>
        _store.Transactions.Run(
            new ReceiveTransaction([change], null, _build, _environment.SkewBound, () => _environment.WallClock.GetUtcNow(), CurrentRunTime, null),
            cancellationToken);

    /// <summary>Sends a request; null when no answer came or the answer cannot be read, as a transport's failure.</summary>
    private static async Task<ReplicationMessage?> Ask(IPeerLink link, ReplicationMessage request, CancellationToken cancellationToken)
    {
        try
        {
            var answer = await link.Send(request.ToBytes(), cancellationToken);
            return answer is null ? null : ReplicationMessage.TryFromBytes(answer);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>
    /// What a refusal means for the puller, recorded on the peer row until an exchange succeeds:
    /// "not registered" is a peer out of reach for this exchange, with an alert, and no fence (K-4).
    /// The fence on "deregistered" arrives with package P0-16.
    /// </summary>
    private async Task<ExchangeOutcome> Refused(SiteId peer, RefusedAnswer refused, CancellationToken cancellationToken)
    {
        var (outcome, error) = refused.Reason switch
        {
            RefusalReason.NotRegistered => (ExchangeOutcome.NotRegistered, PeerError.NotRegistered),
            RefusalReason.Deregistered => (ExchangeOutcome.RefusedDeregistered, PeerError.Deregistered),
            RefusalReason.RuleVersion => (ExchangeOutcome.RefusedRuleVersion, PeerError.RuleVersion),
            _ => (ExchangeOutcome.Unreachable, (PeerError?)null),
        };
        if (error is { } recorded)
        {
            await _store.Transactions.Run(new PeerUpdate(peer, p => p with { LastError = recorded }), cancellationToken);
        }

        return outcome;
    }

    /// <summary>
    /// The peer's wall clock as evidence about this site's (T-5): when it agrees within the bound, the
    /// exchange is a corroboration, whose readings T-8 measures from; and a time that awaits
    /// corroboration after a reboot is accepted, the reference the guard measures from for the rest
    /// of the boot. A time already accepted keeps its reference.
    /// </summary>
    private SiteCounter Corroborate(SiteCounter counter, ClockNow now, DateTimeOffset peerWallClock)
    {
        if (counter.Incarnation is null || !ClockGuard.PeerClockAgrees(now.WallClock, peerWallClock, _environment.SkewBound))
        {
            return counter;
        }

        var verdict = ClockGuard.Judge(counter.Evidence, now, _environment.SkewBound, () => false, hasPeer: true, () => true);
        return verdict.Corroborated is not null ? counter.Accepted(now) : counter.Corroborated(now);
    }

    private static ReportedIncarnation Reported(IncarnationReport i) => new(i.Site, i.Incarnation, i.IsCurrent, i.Head, i.AdoptionHlc, i.Fence);

    /// <summary>The handshake's answer evaluated by the puller, all under the exclusion.</summary>
    private sealed class PullerHandshake(SiteService site, SiteId peer, PullAnswer answer) : ISiteTransaction<HandshakeResult>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<HandshakeResult>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            if (counter is null)
            {
                return TransactionEnd<HandshakeResult>.RolledBack(new HandshakeResult(ExchangeOutcome.Unreachable));
            }

            var environment = site._environment;
            var now = environment.Now();
            var row = (await writer.Peers(cancellationToken)).FirstOrDefault(p => p.Site == peer);
            if (RulesStated.Of(site._build.Rules).Refuses(answer.Rules))
            {
                if (row is not null)
                {
                    await writer.Put(
                        row with { LastError = PeerError.RuleVersion, LastReportedRuleVersion = answer.Rules.Current, LastReportedMinimumRuleVersion = answer.Rules.MinimumCompatible },
                        cancellationToken);
                }

                return TransactionEnd<HandshakeResult>.Committed(new HandshakeResult(ExchangeOutcome.RefusedRuleVersion), null);
            }

            if (row is not null)
            {
                await writer.Put(
                    row with
                    {
                        LastSuccessAt = now.WallClock,
                        LastError = null,
                        LastReportedHeads = new ValueMap<OriginStream, Sequence>(answer.Incarnations.Select(i => KeyValuePair.Create(i.Stream, i.Head))),
                        LastReportedRuleVersion = answer.Rules.Current,
                        LastReportedMinimumRuleVersion = answer.Rules.MinimumCompatible,
                        LastReportedIncarnations = CoreJson.Serialize(answer.Incarnations),
                    },
                    cancellationToken);
            }

            var context = new ApplyContext(writer, site.Corroborate(counter, now, answer.WallClock), cancellationToken);
            var streams = new List<StreamSpan>();
            foreach (var reported in answer.Incarnations.OrderBy(i => i.Stream))
            {
                if (reported.Stream == counter.Stream)
                {
                    continue;
                }

                var held = (await writer.Cursor(reported.Stream, cancellationToken))?.ReceivedSequence ?? Sequence.Zero;
                var through = reported.IsCurrent || reported.Fence is not { } fence || fence >= reported.Head ? reported.Head : fence;
                if (through > held)
                {
                    streams.Add(new StreamSpan(reported.Stream, held, through));
                }
            }

            var receiver = new Receiver(context, site._build, environment.SkewBound, now.WallClock, site.CurrentRunTime());
            var fromBuffer = await receiver.JudgeBufferAgain();
            await receiver.UpdateWatermarks();
            return TransactionEnd<HandshakeResult>.Committed(
                new HandshakeResult(ExchangeOutcome.Completed) { Streams = streams, FromBuffer = fromBuffer },
                context.Counter);
        }
    }

    /// <summary>A transaction that rewrites one peer row, if this site holds it.</summary>
    private sealed class PeerUpdate(SiteId peer, Func<ReplicationPeerRow, ReplicationPeerRow> update) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            if ((await writer.Peers(cancellationToken)).FirstOrDefault(p => p.Site == peer) is not { } row)
            {
                return TransactionEnd<bool>.RolledBack(false);
            }

            await writer.Put(update(row), cancellationToken);
            return TransactionEnd<bool>.Committed(true, null);
        }
    }

    // ---- The responder ----------------------------------------------------------------------

    /// <summary>
    /// Answers one request from another site, known by its certificate as <paramref name="caller"/>.
    /// The caller is checked before the request is read: a site that was never registered here is
    /// refused as not registered whatever it sent, the read-only incarnation call included, and a
    /// deregistered one gets the distinct refusal (K-4). A site in maintenance or opened isolated
    /// serves no one. A request that cannot be read, or that this build does not answer, is refused
    /// as malformed. The handshake is answered in a transaction under the exclusion, since it
    /// records the caller's acknowledgement and may corroborate this site's clock (T-5); a batch and
    /// the incarnation call are read in one read transaction and record nothing. Each of the three
    /// decides again, in its own transaction, whether to answer at all: the first check is a plain
    /// read, and a deregistration or a move into maintenance committed after it must not let one more
    /// answer through.
    /// </summary>
    public async Task<byte[]> Respond(SiteId caller, byte[] request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var refusal = await _store.Read(reader => RefusalOf(reader, caller, cancellationToken), cancellationToken);
        var now = _environment.WallClock.GetUtcNow();
        ReplicationMessage answer = refusal is { } refused
            ? new RefusedAnswer(now, refused)
            : ReplicationMessage.TryFromBytes(request) switch
            {
                IncarnationsRequest => await _store.ReadConsistent(reader => ServeIncarnations(reader, caller, cancellationToken), cancellationToken),
                PullRequest pull => await _store.Transactions.Run(new ResponderHandshake(this, caller, pull), cancellationToken),
                ChangesRequest batch => await _store.ReadConsistent(reader => Serve(reader, caller, batch, cancellationToken), cancellationToken),
                _ => new RefusedAnswer(now, RefusalReason.Malformed),
            };
        return answer.ToBytes();
    }

    /// <summary>
    /// Why this site refuses <paramref name="caller"/>, read in the transaction given, or null when it
    /// answers: never registered here, deregistered (K-4), or this site in maintenance or opened
    /// isolated and serving no one.
    /// </summary>
    private static async Task<RefusalReason?> RefusalOf(ISiteReader reader, SiteId caller, CancellationToken cancellationToken)
    {
        var peer = (await reader.Peers(cancellationToken)).FirstOrDefault(p => p.Site == caller);
        if (peer is null)
        {
            return RefusalReason.NotRegistered;
        }

        if (!peer.IsPeer)
        {
            return RefusalReason.Deregistered;
        }

        return (await reader.State(cancellationToken))?.Mode is ServiceMode.Maintenance or ServiceMode.OpenIsolated
            ? RefusalReason.NotServing
            : null;
    }

    private async Task<ReplicationMessage> ServeIncarnations(ISiteReader reader, SiteId caller, CancellationToken cancellationToken)
    {
        if (await RefusalOf(reader, caller, cancellationToken) is { } refused)
        {
            return new RefusedAnswer(_environment.WallClock.GetUtcNow(), refused);
        }

        return new IncarnationsAnswer(
            _environment.WallClock.GetUtcNow(),
            [.. (await KnownIncarnations(reader, cancellationToken)).Select(Reported)]);
    }

    /// <summary>
    /// A batch of one stream this site holds, whoever its origin (I-7): read from the database in
    /// sequence order and in the range asked for, never above what this site holds of the stream (its
    /// head for its own current incarnation, its received cursor for any other), so that nothing
    /// stored beyond a stream, such as a forged change, is served as part of it.
    /// </summary>
    private async Task<ReplicationMessage> Serve(ISiteReader reader, SiteId caller, ChangesRequest request, CancellationToken cancellationToken)
    {
        if (await RefusalOf(reader, caller, cancellationToken) is { } refused)
        {
            return new RefusedAnswer(_environment.WallClock.GetUtcNow(), refused);
        }

        var counter = await reader.Counter(cancellationToken);
        var held = counter?.Stream == request.Stream
            ? counter.Head
            : (await reader.Cursor(request.Stream, cancellationToken))?.ReceivedSequence ?? Sequence.Zero;
        var through = request.Through < held ? request.Through : held;
        var limit = Math.Clamp(request.Limit, 1, 1000);
        var rows = through > request.After
            ? await reader.ChangesOfStream(request.Stream, request.After, through, limit, cancellationToken)
            : [];
        return new ChangesAnswer(_environment.WallClock.GetUtcNow(), request.Stream, [.. rows.Select(r => WireChange.Of(r.ToEnvelope()))]);
    }

    /// <summary>
    /// The responder's handshake, under the exclusion: the refusal of P-9; the caller's clock, which
    /// may corroborate this site's (T-5); the caller's acknowledgement and the incarnations it
    /// reported, kept for retention and for the incarnation update of P0-11; and the answer, read
    /// in the same transaction so that it is one consistent state.
    /// </summary>
    private sealed class ResponderHandshake(SiteService site, SiteId caller, PullRequest request) : ISiteTransaction<ReplicationMessage>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<ReplicationMessage>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var environment = site._environment;
            var now = environment.Now();
            if (await RefusalOf(writer, caller, cancellationToken) is { } refused)
            {
                return TransactionEnd<ReplicationMessage>.RolledBack(new RefusedAnswer(now.WallClock, refused));
            }

            var rules = RulesStated.Of(site._build.Rules);
            var row = (await writer.Peers(cancellationToken)).FirstOrDefault(p => p.Site == caller);
            if (row is not null)
            {
                await writer.Put(
                    row with
                    {
                        LastReportedWatermarks = new ValueMap<OriginStream, Sequence>(request.Applied.Select(a => KeyValuePair.Create(a.Stream, a.Sequence))),
                        LastReportedRuleVersion = request.Rules.Current,
                        LastReportedMinimumRuleVersion = request.Rules.MinimumCompatible,
                        LastReportedIncarnations = CoreJson.Serialize(request.Incarnations),
                    },
                    cancellationToken);
            }

            if (rules.Refuses(request.Rules))
            {
                return TransactionEnd<ReplicationMessage>.Committed(new RefusedAnswer(now.WallClock, RefusalReason.RuleVersion) { Rules = rules }, null);
            }

            var corroborated = counter is null ? null : site.Corroborate(counter, now, request.WallClock);
            var answer = new PullAnswer(
                now.WallClock,
                ReplicationProtocol.Version,
                rules,
                [.. (await KnownIncarnations(writer, cancellationToken)).Select(Reported)]);
            return TransactionEnd<ReplicationMessage>.Committed(answer, corroborated);
        }
    }
}
