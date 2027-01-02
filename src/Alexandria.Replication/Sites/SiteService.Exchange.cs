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

    /// <summary>
    /// I-10: this site found in the exchange that it has gone back, and stopped for good before it
    /// merged anything else the exchange brought.
    /// </summary>
    GoneBack,
}

/// <summary>One stream the puller selects: it holds it through <see cref="After"/> and takes it through <see cref="Through"/> (I-7).</summary>
public sealed record StreamSpan(OriginStream Stream, Sequence After, Sequence Through);

/// <summary>
/// The evaluated handshake of a pull: its outcome, the streams selected, the changes that left the
/// buffer, and whether either side fenced itself in it (I-8): the responder before it answered, or
/// this site, the puller, on what the answer reported.
/// </summary>
public sealed record HandshakeResult(ExchangeOutcome Outcome)
{
    public IReadOnlyList<StreamSpan> Streams { get; init; } = [];

    public IReadOnlyList<ReceivedChange> FromBuffer { get; init; } = [];

    public bool ResponderFenced { get; init; }

    public bool PullerFenced { get; init; }

    /// <summary>What the later requests of the pull are given of its answer (<see cref="SiteService.PullChanges(SiteId, IPeerLink, OriginStream, Sequence, int?, IBatchObserver?, PulledAnswer?, CancellationToken)"/>); null where the peer named no instance.</summary>
    public PulledAnswer? Answer { get; init; }
}

/// <summary>What a pull, or one batch of it, did; for a whole pull, whether either side fenced itself in its handshake (I-8).</summary>
public sealed record PullResult(ExchangeOutcome Outcome, IReadOnlyList<ReceivedChange> Delivered, IReadOnlyList<ReceivedChange> FromBuffer)
{
    /// <summary>The generations whose chunk sets the exchange obtained under G-8.</summary>
    public IReadOnlyList<EntityRef> ChunkSetsObtained { get; init; } = [];

    public bool ResponderFenced { get; init; }

    public bool PullerFenced { get; init; }

    public static PullResult Of(ExchangeOutcome outcome) => new(outcome, [], []);
}

/// <summary>What a change delivered from no stream did: whether the instance took part, the change as received, and the buffered changes that left the buffer.</summary>
public sealed record OutOfStreamResult(ExchangeOutcome Outcome, IReadOnlyList<ReceivedChange> Received, IReadOnlyList<ReceivedChange> FromBuffer);

// The exchange (replication document, "Peer protocol"): the puller's steps, its own loop built from
// them, and the responder. Nothing holds a transaction while a message is in flight: each side
// reads or writes in transactions of its own between the messages.
public sealed partial class SiteService
{
    /// <summary>In which order the peers have answered and refused since this service started (K-1).</summary>
    private readonly ExchangeOrder _order = new();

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
    /// Once its handshake is completed it answers by how the instance stands when it ends (<see cref="AsItStands"/>).
    /// </summary>
    public async Task<PullResult> Pull(SiteId peer, IPeerLink link, CancellationToken cancellationToken = default)
    {
        var handshake = await OpenPull(peer, link, cancellationToken);
        var delivered = new List<ReceivedChange>();
        var fromBuffer = new List<ReceivedChange>(handshake.FromBuffer);
        PullResult Result(ExchangeOutcome outcome) => new(outcome, delivered, fromBuffer)
        {
            ResponderFenced = handshake.ResponderFenced,
            PullerFenced = handshake.PullerFenced,
        };

        if (handshake.Outcome != ExchangeOutcome.Completed)
        {
            return Result(handshake.Outcome);
        }

        foreach (var span in handshake.Streams)
        {
            var reached = span.After;
            while (reached < span.Through)
            {
                var batch = await PullChanges(peer, link, span.Stream, span.Through, null, null, handshake.Answer, cancellationToken);
                delivered.AddRange(batch.Delivered);
                fromBuffer.AddRange(batch.FromBuffer);
                if (batch.Outcome != ExchangeOutcome.Completed)
                {
                    return Result(await AsItStands(batch.Outcome, cancellationToken));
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
        return Result(await AsItStands(chunks.Outcome, cancellationToken)) with { ChunkSetsObtained = chunks.ChunkSetsObtained };
    }

    /// <summary>
    /// What a pull answers whose handshake was completed and whose last request came to <paramref name="last"/>, by
    /// how this instance stands when the pull ends (I-9; decision 147). Whether it has gone back is asked first: the
    /// pull that found it says so, and to any other the peer is out of reach, whatever was completed or refused. At a
    /// restore or a seed load that the pruned-history check has stopped, by the handshake or by another exchange
    /// since, the pull is completed, whatever was not asked for, was dropped or got no answer, since the restore's
    /// step and its alert say why; but a refusal that the peer gave is its answer.
    /// </summary>
    private async Task<ExchangeOutcome> AsItStands(ExchangeOutcome last, CancellationToken cancellationToken)
    {
        var state = await _store.Read(reader => reader.State(cancellationToken), cancellationToken);
        return state?.GoneBack == true
            ? last == ExchangeOutcome.GoneBack ? last : ExchangeOutcome.Unreachable
            : last == ExchangeOutcome.Unreachable && StoppedInstance.AtPrunedHistory(state) ? ExchangeOutcome.Completed
            : last;
    }

    /// <summary>
    /// Opens a pull: sends the handshake (the acknowledgement, the incarnations this site knows,
    /// among them its own current one with its adoption HLC and every retired one with its fence,
    /// the versions, its wall clock) and evaluates the answer under the exclusion: the refusals of
    /// K-4 and P-9; the responder's clock, which may corroborate this site's (T-5); the peer's
    /// report, kept for retention and lag (X-3, T-7); the incarnations and fences the responder
    /// reported, merged into this site's rows before anything is selected or admitted (I-3, I-5),
    /// which fences this site if they retire its own incarnation (I-8); the buffer judged again
    /// (T-4); and the selection of every stream the responder holds beyond what this site holds,
    /// each to its head, and none beyond the fence this site now holds for it (I-7), so that no
    /// batch of the pull meets a fence the handshake could have known. An instance that has adopted
    /// no incarnation yet takes part in no exchange (I-9), nor does a restore the pruned-history
    /// check stopped, at its adoption or at a later handshake (I-9, I-7; the lead's P6), and nor
    /// does one opened isolated, whose replication stays off until it is enabled; and no site
    /// pulls from a peer it deregistered (K-4), which is to it a peer out of reach.
    /// </summary>
    public async Task<HandshakeResult> OpenPull(SiteId peer, IPeerLink link, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(link);
        // K-4: unlike a peer under I-8, a peer this site deregistered is pulled from no more.
        var request = await _store.Read(
            async reader =>
            {
                if (await reader.Counter(cancellationToken) is not { Incarnation: { } writesUnder }
                    || TakesNoPart(await reader.State(cancellationToken))
                    || (await reader.Peers(cancellationToken)).Any(p => p.Site == peer && !p.IsPeer))
                {
                    return null;
                }

                var received = await ReceivedHere(reader, cancellationToken);
                return new PullRequest(
                    _environment.WallClock.GetUtcNow(),
                    ReplicationProtocol.Version,
                    RulesStated.Of(_build.Rules),
                    received.Incarnations,
                    [.. (await reader.Cursors(cancellationToken)).Select(c => new StreamPosition(c.Stream, c.AppliedWatermark))])
                {
                    Reporter = writesUnder,
                    UnknownStreams = received.Unknown,
                };
            },
            cancellationToken);
        if (request is null)
        {
            return new HandshakeResult(ExchangeOutcome.Unreachable);
        }

        switch (await Ask(link, request, cancellationToken))
        {
            case PullAnswer answer:
                var (handshake, turns) = await _transactions.Run(new PullerHandshake(this, peer, answer), cancellationToken);
                return await JudgeOn(handshake, turns, cancellationToken);
            case RefusedAnswer refused:
                return new HandshakeResult(await Refused(peer, refused, cancellationToken));
            default:
                return new HandshakeResult(ExchangeOutcome.Unreachable);
        }
    }

    /// <summary>
    /// The parts of a handshake's judging after the one the handshake itself committed (X-4, D-5; decision
    /// 139), until every change that waited has had its turn. An instance that has gone back meanwhile judges no
    /// more and takes no further part in the exchange (I-10). No more does a restore or a seed load that the
    /// pruned-history check has stopped, by the handshake itself or since: what the parts left out would have judged
    /// stays in the buffer, and the exchange answers as the handshake did (X-4, I-9; decision 146).
    /// </summary>
    private async Task<HandshakeResult> JudgeOn(HandshakeResult handshake, BufferTurns turns, CancellationToken cancellationToken)
    {
        while (!turns.AreOver)
        {
            var part = await JudgePart(turns, handshake.Answer, cancellationToken);
            if (part.TookNoPart)
            {
                return part.AtPrunedHistory ? handshake : handshake with { Outcome = ExchangeOutcome.Unreachable, Streams = [] };
            }

            handshake = handshake with { FromBuffer = [.. handshake.FromBuffer, .. part.FromBuffer] };
            turns = part.Next;
        }

        return handshake;
    }

    private Task<JudgingPart.Result> JudgePart(BufferTurns turns, PulledAnswer? answer, CancellationToken cancellationToken) =>
        _transactions.Run(
            new JudgingPart(turns, _build, _environment.SkewBound, () => _environment.WallClock.GetUtcNow(), CurrentRunTime)
            {
                AtEnd = answer is null ? null : context => JudgeWhereTheRowArrived(context, answer.Said, cancellationToken),
            },
            cancellationToken);

    /// <summary>
    /// K-1, K-4, I-5 (decisions 146 and 162): the end of a transaction of a pull that applied the <c>Site</c> row of the
    /// pull's peer, by a batch or from the buffer: what was kept of the peer's incarnations is merged into the row, and
    /// what came from an older instance is gone (<see cref="PeerWord.RowArrived"/>). The answer of this pull, which its
    /// handshake could not credit, is judged now, as of that handshake. Where the peer's current incarnation gave it, the
    /// fence of a refusal as deregistered lifts and the alert of a refusal ends, but for what was recorded since; then
    /// the peer that a restore has yet to register is registered, which a fence that stands refuses; and then the pull is
    /// recorded on the peer's row, where the handshake had no row to record it on and no exchange has been answered since.
    /// No mark falls: that is for the next report. Nothing is done for a peer that this site has deregistered meanwhile. A
    /// row that the override applies, or a change from no stream, is no part of a pull and decides nothing.
    /// </summary>
    private async Task JudgeWhereTheRowArrived(ApplyContext context, AnswerOfAPull answer, CancellationToken cancellationToken)
    {
        if (!ReferenceEquals(answer.Order, _order) || !context.SiteRowsMerged.Contains(answer.Peer))
        {
            return;
        }

        var writer = context.Data;
        await writer.Flush(cancellationToken);
        var peer = answer.Peer;
        if (await writer.Find<SiteRow>(new EntityId(peer.Value), cancellationToken) is not { } site || !site.IsCurrent(answer.Reporter)
            || await writer.State(cancellationToken) is not { } state)
        {
            return;
        }

        var row = (await writer.Peers(cancellationToken)).FirstOrDefault(p => p.Site == peer);
        if (row is { IsPeer: false })
        {
            return;
        }

        var lifts = !_order.RefusedAsDeregisteredSince(peer, answer.Number);
        var ends = !_order.RefusedSince(peer, answer.Number);
        if (row is not null)
        {
            await writer.Put(
                row with { FencedAsDeregistered = row.FencedAsDeregistered && !lifts, LastError = ends ? null : row.LastError }, cancellationToken);
        }
        else
        {
            state = state with
            {
                FencedAsDeregisteredWithoutPeerRow = state.FencedAsDeregisteredWithoutPeerRow && !lifts,
                LastAnsweredDeregisteredWithoutPeerRow = state.LastAnsweredDeregisteredWithoutPeerRow && !ends,
            };
            await writer.Put(state, cancellationToken);
        }

        await writer.Flush(cancellationToken);
        if (state.PeerToRegister == peer)
        {
            var (registered, next) = await RegisterPendingPeer(this, writer, context.Counter, state, null, cancellationToken);
            if (next != state)
            {
                await writer.Put(next, cancellationToken);
                await writer.Flush(cancellationToken);
            }

            context.Counter = registered ?? context.Counter;
        }

        if (!answer.Recorded && _order.IsLastAnswered(peer, answer.Number)
            && (await writer.Peers(cancellationToken)).FirstOrDefault(p => p.Site == peer) is { LastSuccessAt: null } noPull)
        {
            // X-3: the versions of a later request stand. Where they stand with no acknowledgement beside
            // them, an older instance's may have gone with the row, and the versions are then that one's: the
            // pull counts for no purge, as one recorded before would not.
            var stated = noPull.LastReportedRuleVersion is not null;
            await writer.Put(
                WithPull(stated ? noPull : WithVersions(noPull, answer.Rules), answer.WallClock, answer.RunTime, answer.Own, answer.Reporter, answer.Heads) with
                {
                    LastSuccessIncarnation = stated && noPull.WatermarksReportedBy is null ? null : answer.Own,
                },
                cancellationToken);
            await writer.Flush(cancellationToken);
        }
    }

    /// <summary>X-3: the row with a completed pull: when it was, which incarnation of this site made it, which of the peer answered it, and the heads it reported.</summary>
    private static ReplicationPeerRow WithPull(
        ReplicationPeerRow row, DateTimeOffset wallClock, RunningTime runTime, IncarnationId own, IncarnationId answeredBy, ValueMap<OriginStream, Sequence> heads) =>
        row with
        {
            LastSuccessAt = wallClock,
            LastSuccessRunTime = runTime,
            LastSuccessIncarnation = own,
            LastSuccessAnsweredBy = answeredBy,
            LastReportedHeads = heads,
        };

    /// <summary>
    /// Asks for the next changes of one stream after what this site has received, none above
    /// <paramref name="through"/>, at most <paramref name="limit"/>, and applies them as one batch
    /// (<see cref="ApplyBatch"/>). Called again with a link that replays earlier answers, it receives them
    /// again, and admission skips what it holds. It may be called with no handshake before it, so it
    /// judges for itself whether this site takes part: an instance that has adopted nothing, has gone
    /// back, or otherwise takes part in no exchange asks nothing. The request names the change received at
    /// the sequence it asks from (I-10), and the incarnation this instance writes under; a responder
    /// that says it holds another change there, of a stream of this site, has shown that this site has
    /// gone back, where the stream is the one it writes under or the responder is the peer's current
    /// incarnation as this site knows it. An older instance of the peer that says so shows nothing:
    /// this site goes on, takes nothing of the stream from it, and the exchange completes (decision 97).
    /// A responder that says so of a stream of its own site has concluded nothing of itself; where it is
    /// the peer's current incarnation, a restore's mark of that stream falls to what the restore has
    /// received (I-7, decision 104). <paramref name="answer"/> is what the handshake of this pull gave
    /// (<see cref="HandshakeResult.Answer"/>): where the batch brings the peer's <c>Site</c> row, that answer is judged
    /// with it (<see cref="JudgeWhereTheRowArrived"/>); without it the row decides nothing until the next exchange.
    /// </summary>
    public async Task<PullResult> PullChanges(
        SiteId peer,
        IPeerLink link,
        OriginStream stream,
        Sequence through,
        int? limit,
        IBatchObserver? observer,
        PulledAnswer? answer,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(link);
        var most = limit ?? ReplicationProtocol.DefaultBatchLimit;
        var (writesUnder, cursor) = await _store.Read<(IncarnationId?, ReplicationCursorRow?)>(
            async r => await r.Counter(cancellationToken) is { Incarnation: { } incarnation } && !TakesNoPart(await r.State(cancellationToken))
                ? (incarnation, await r.Cursor(stream, cancellationToken))
                : (null, null),
            cancellationToken);
        if (writesUnder is null)
        {
            return PullResult.Of(ExchangeOutcome.Unreachable);
        }

        var after = cursor?.ReceivedSequence ?? Sequence.Zero;
        var request = new ChangesRequest(_environment.WallClock.GetUtcNow(), stream, after, through, most)
        {
            AfterChangeId = cursor?.ReceivedChangeId,
            Reporter = writesUnder,
        };
        switch (await Ask(link, request, cancellationToken))
        {
            case ChangesAnswer { HoldsAnother: true } held when stream.Site == _environment.Site:
                return PullResult.Of(await _transactions.Run(new PullerGoneBack(peer, stream, after, held.Reporter), cancellationToken));
            case ChangesAnswer batch:
                if (batch.HoldsAnother && stream.Site == peer)
                {
                    // I-7, I-10 (decision 104): what the peer's current incarnation reports of its own
                    // stream is of another history than this site holds; a restore's mark of it falls.
                    await _transactions.Run(new MarkFallsToReceived(peer, stream, batch.Reporter), cancellationToken);
                }

                List<ChangeEnvelope> changes;
                try
                {
                    changes = batch.HoldsAnother ? [] : [.. batch.Changes.Select(c => c.ToEnvelope())];
                }
                catch (ArgumentException)
                {
                    // A change that breaks the envelope's invariants failed in transport (ChangeEnvelope).
                    return PullResult.Of(ExchangeOutcome.Unreachable);
                }

                changes = [.. changes.Where(c => c.Coordinates.Stream == stream && c.Coordinates.Sequence <= through).Take(most)];
                return await ApplyBatch(changes, stream, peer, batch.Reporter, answer, observer, cancellationToken);
            case RefusedAnswer refused:
                return PullResult.Of(await Refused(peer, refused, cancellationToken));
            default:
                return PullResult.Of(ExchangeOutcome.Unreachable);
        }
    }

    /// <summary><see cref="PullChanges(SiteId, IPeerLink, OriginStream, Sequence, int?, IBatchObserver?, PulledAnswer?, CancellationToken)"/> with no answer of a handshake.</summary>
    public Task<PullResult> PullChanges(
        SiteId peer,
        IPeerLink link,
        OriginStream stream,
        Sequence through,
        int? limit,
        IBatchObserver? observer,
        CancellationToken cancellationToken = default) =>
        PullChanges(peer, link, stream, through, limit, observer, null, cancellationToken);

    /// <summary>
    /// Applies the changes of one batch, in order: a purge in a transaction of its own, the applier
    /// committing what came before it and starting again after it (X-4; replication document, step
    /// 4), so that a purge's removals never share a transaction with other changes, and a long run of
    /// purges holds the exclusion one purge at a time. What the stream has deferred for skew is judged again
    /// before the batch, once, and in the same way where that releases a purge: in transactions that go
    /// before the batch's own, and of which only the last, with no purge in it, is shared with changes of the
    /// batch. A change rejected as above a fence ends the batch, as it ends a transaction. An observer is told of each change as counted in the whole
    /// batch.
    /// </summary>
    private async Task<PullResult> ApplyBatch(
        IReadOnlyList<ChangeEnvelope> changes, OriginStream stream, SiteId peer, IncarnationId? responder, PulledAnswer? answer, IBatchObserver? observer, CancellationToken cancellationToken)
    {
        // I-10 (decision 98): of a stream of this site that it does not write under, nothing is
        // admitted from an older instance of the peer until the peer's current incarnation has
        // reported, nor while less of it is held here than that report gave; judged under the
        // exclusion, in each transaction that would admit.
        var self = _environment.Site;
        Func<ISiteWriter, SiteCounter, CancellationToken, Task<bool>>? admits = stream.Site == self
            ? async (writer, counter, token) => !await GoneBackCheck.Withheld(writer, counter, self, peer, responder, [], stream, token)
            : null;
        var received = new List<ReceivedChange>();
        var fromBuffer = new List<ReceivedChange>();
        var segments = new List<List<ChangeEnvelope>> { new() };
        foreach (var change in changes)
        {
            if (change.Operation == OperationKind.Purge || (segments[^1].Count != 0 && segments[^1][^1].Operation == OperationKind.Purge))
            {
                if (segments[^1].Count != 0)
                {
                    segments.Add([]);
                }
            }

            segments[^1].Add(change);
        }

        var offset = 0;
        BufferTurns? turns = null;
        foreach (var segment in segments)
        {
            var counted = observer is null ? null : new CountedObserver(observer, offset, changes.Count);
            BatchResult applied;
            do
            {
                applied = await _transactions.Run(
                    new ReceiveTransaction(segment, stream, _build, _environment.SkewBound, () => _environment.WallClock.GetUtcNow(), CurrentRunTime, counted)
                    {
                        Admits = admits,
                        Turns = turns,
                        AtEnd = answer is null ? null : context => JudgeWhereTheRowArrived(context, answer.Said, cancellationToken),
                    },
                    cancellationToken);
                if (applied.TookNoPart)
                {
                    // I-10, I-9 (finding 162, decision 146): the instance stopped while the batch was in flight.
                    return new PullResult(ExchangeOutcome.Unreachable, received, fromBuffer);
                }

                turns = applied.Turns;
                fromBuffer.AddRange(applied.FromBuffer);
            }
            while (applied.EndedBeforeBatch);

            received.AddRange(applied.Received);
            offset += segment.Count;
            if (applied.Received.Count < segment.Count
                || applied.Received.LastOrDefault()?.Disposition is { Kind: DispositionKind.Rejected, Rejection: RejectionReason.AboveFence })
            {
                break;
            }
        }

        return new PullResult(ExchangeOutcome.Completed, received, fromBuffer);
    }

    /// <summary>An observer of the changes of one transaction of a batch, told of them as counted in the whole batch.</summary>
    private sealed class CountedObserver(IBatchObserver observer, int offset, int total) : IBatchObserver
    {
        public void Judged(int count, int inTransaction) => observer.Judged(offset + count, total);
    }

    /// <summary>
    /// The last part of an exchange (G-8): this site asks its peer for the chunk sets it wants, and
    /// stores those served under the hash its rows record, recording each the peer could not supply.
    /// An exchange that wants none asks nothing. An instance that takes part in no exchange asks nothing
    /// either, and one that stopped while the answer was on its way, gone back or at pruned history, takes
    /// nothing of it (I-10, I-9): to both the peer is out of reach.
    /// </summary>
    public async Task<PullResult> PullChunkSets(SiteId peer, IPeerLink link, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(link);
        var (wanted, takesPart) = await _store.ReadConsistent(
            async reader => (
                await WantedChunkSets(reader, cancellationToken),
                await reader.Counter(cancellationToken) is { Incarnation: not null } && !TakesNoPart(await reader.State(cancellationToken))),
            cancellationToken);
        if (wanted.Count == 0)
        {
            return PullResult.Of(ExchangeOutcome.Completed);
        }

        if (!takesPart)
        {
            return PullResult.Of(ExchangeOutcome.Unreachable);
        }

        switch (await Ask(link, new ChunkSetsRequest(_environment.WallClock.GetUtcNow(), wanted), cancellationToken))
        {
            case ChunkSetsAnswer answer:
                var stored = await _transactions.Run(new ObtainChunkSets(this, wanted, answer.Served ?? []), cancellationToken);
                return stored.TookNoPart
                    ? PullResult.Of(ExchangeOutcome.Unreachable)
                    : new PullResult(ExchangeOutcome.Completed, [], stored.FromBuffer) { ChunkSetsObtained = stored.Obtained };
            case RefusedAnswer refused:
                return PullResult.Of(await Refused(peer, refused, cancellationToken));
            default:
                return PullResult.Of(ExchangeOutcome.Unreachable);
        }
    }

    /// <summary>
    /// A change that came from no stream, as a faulty or hostile peer would send one: admitted and
    /// judged like any received change, in a transaction of its own, moving no cursor (D-7). An
    /// instance that has adopted no incarnation takes part in no exchange (I-9; decision 52), nor
    /// does a restore the pruned-history check stopped (the lead's P6), and nor does one opened
    /// isolated: nothing is delivered to it, and the delivery is unreachable, as a pull into it is
    /// (<see cref="OpenPull"/>; the fuzzer's 121).
    /// </summary>
    public async Task<OutOfStreamResult> ReceiveOutOfStream(ChangeEnvelope change, CancellationToken cancellationToken = default)
    {
        var takesPart = await _store.Read(
            async reader => await reader.Counter(cancellationToken) is { Incarnation: not null }
                && !TakesNoPart(await reader.State(cancellationToken)),
            cancellationToken);
        if (!takesPart)
        {
            return new OutOfStreamResult(ExchangeOutcome.Unreachable, [], []);
        }

        var batch = await _transactions.Run(
            new ReceiveTransaction([change], null, _build, _environment.SkewBound, () => _environment.WallClock.GetUtcNow(), CurrentRunTime, null),
            cancellationToken);
        return new OutOfStreamResult(batch.TookNoPart ? ExchangeOutcome.Unreachable : ExchangeOutcome.Completed, batch.Received, batch.FromBuffer);
    }

    /// <summary>
    /// Whether a report shows that the peer has pruned what the replay of a restore still needs (I-7), so that the
    /// restore is to stop: of an instance in its replay, of a stream still below its mark or, while the mark is
    /// pending, of any. What an instance known to be an older one of the peer has pruned stops no restore, whatever
    /// the stream, since the peer's current one may serve it (decision 146); and no seed where this instance would not
    /// ask it for the stream (decision 100).
    /// </summary>
    private static async Task<bool> ReplayNeedsWhatIsPruned(
        ISiteReader reader, SiteStateRow state, SiteCounter counter, SiteId self, SiteId? peer, IncarnationId? reporter, IReadOnlyList<ReportedIncarnation> reported, CancellationToken cancellationToken)
    {
        if (state is not { Mode: ServiceMode.Maintenance, RestorePhase: RestorePhase.Adopted or RestorePhase.Replaying, PrunedHistory: false })
        {
            return false;
        }

        if (state.Loaded != LoadKind.Seed && await GoneBackCheck.OlderToARestore(reader, peer, reporter, reported, cancellationToken))
        {
            return false;
        }

        var pending = await MarkIsPending(reader, state, peer, reported, cancellationToken);
        var held = (await reader.Cursors(cancellationToken)).ToDictionary(c => c.Stream, c => c.ReceivedSequence);
        var needed = PrunedHistoryCheck.Unservable(reported, held, counter.Stream)
            .Where(s => pending || state.HighWaterMark.GetValueOrDefault(s, Sequence.Zero) > held.GetValueOrDefault(s, Sequence.Zero))
            .ToList();
        return (await GoneBackCheck.Asked(reader, counter, self, peer, reporter, reported, needed, cancellationToken)).Count != 0;
    }

    /// <summary>
    /// Whether an instance that has adopted takes part in no exchange as a puller or a receiver: one
    /// opened isolated, until it is enabled; and a restore stopped by the pruned-history check,
    /// which can only be seeded or restored again (I-9, I-7; the lead's P6). As a responder, either
    /// serves no one already (<see cref="RefusalOf"/>). An isolated site whose enable was refused
    /// for pruned history is opened isolated, and so out of reach either way.
    /// </summary>
    private static bool TakesNoPart(SiteStateRow? state) =>
        state?.Mode == ServiceMode.OpenIsolated || StoppedInstance.Is(state);

    /// <summary>
    /// I-10: the responder said that it holds another change than the one this site named, at the
    /// sequence it asked a stream of this site from. Where that stream is the one this instance writes
    /// under, or the responder is the peer's current incarnation as this site knows it, judged here
    /// under the exclusion, this site has gone back, and stops for good, unless it takes part in no
    /// exchange already. An older instance of the peer shows nothing: nothing of the stream is taken
    /// from it, and the batch completes empty (decision 97); one this site knows to be older raises the
    /// alert that the stream has parted, at the sequence asked from (decision 98).
    /// </summary>
    private sealed class PullerGoneBack(SiteId peer, OriginStream stream, Sequence after, IncarnationId? responder) : ISiteTransaction<ExchangeOutcome>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<ExchangeOutcome>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            if (counter?.Incarnation is null || TakesNoPart(await writer.State(cancellationToken)))
            {
                return TransactionEnd<ExchangeOutcome>.RolledBack(ExchangeOutcome.Unreachable);
            }

            if (counter.Stream != stream && !await GoneBackCheck.FromPeersCurrent(writer, peer, responder, [], cancellationToken))
            {
                // Decision 98: an older instance of the peer that holds another change where this site
                // asked from has shown that the stream has parted, and the alert names it.
                if (await GoneBackCheck.FromPeersOlder(writer, peer, responder, [], cancellationToken)
                    && await writer.State(cancellationToken) is { } state
                    && GoneBackCheck.Parted(state, peer, stream, after) is var parted && parted != state)
                {
                    await writer.Put(parted, cancellationToken);
                    return TransactionEnd<ExchangeOutcome>.Committed(ExchangeOutcome.Completed, null);
                }

                return TransactionEnd<ExchangeOutcome>.RolledBack(ExchangeOutcome.Completed);
            }

            await GoneBackCheck.Stop(writer, peer, cancellationToken);
            return TransactionEnd<ExchangeOutcome>.Committed(ExchangeOutcome.GoneBack, null);
        }
    }

    /// <summary>
    /// I-7 (decision 104): the peer's current incarnation, as this site knows it, said that it holds
    /// another change than this site named, of a stream of the peer's own site. What it reports of the
    /// stream is of another history than this site holds, and no exchange with it can bring what would
    /// follow this site's own rows: the peer's part of a restore's mark of that stream is nothing, and
    /// the mark falls to what the restore itself has received, never below it, and never rising. Only
    /// a restore or a seed in its replay whose mark is taken; a pending mark falls at the next request
    /// after it is taken, one whose giver this site knows by now to be an older instance among them
    /// (<see cref="MarkIsPending"/>; decision 146). An older instance's word, or one that names no sender, moves nothing, and a
    /// running site concludes nothing of the peer here (I-10 finds it once the peer knows this site).
    /// </summary>
    private sealed class MarkFallsToReceived(SiteId peer, OriginStream stream, IncarnationId? responder) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            if (counter?.Incarnation is null
                || await writer.State(cancellationToken) is not { Mode: ServiceMode.Maintenance, RestorePhase: RestorePhase.Adopted or RestorePhase.Replaying } state
                || TakesNoPart(state)
                || await MarkIsPending(writer, state, null, [], cancellationToken)
                || !state.HighWaterMark.TryGetValue(stream, out var asked)
                || !await GoneBackCheck.FromPeersCurrent(writer, peer, responder, [], cancellationToken))
            {
                return TransactionEnd<bool>.RolledBack(false);
            }

            var received = (await writer.Cursor(stream, cancellationToken))?.ReceivedSequence ?? Sequence.Zero;
            if (received >= asked)
            {
                return TransactionEnd<bool>.RolledBack(false);
            }

            var mark = state.HighWaterMark.ToDictionary();
            mark[stream] = received;
            await writer.Put(state with { HighWaterMark = new ValueMap<OriginStream, Sequence>(mark) }, cancellationToken);
            return TransactionEnd<bool>.Committed(true, null);
        }
    }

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
    /// What a refusal means for the puller, recorded on the peer row under the exclusion until an
    /// exchange with that peer completes: "not registered" is a peer out of reach for this exchange,
    /// with an alert, and no fence; "deregistered" fences this site read-only from this commit on,
    /// with its alert, since anything it wrote would reach nobody (K-4). That fence is not the
    /// retirement of I-8: the next completed exchange with the peer, which the peer allows only once
    /// it has registered this site again, clears the record and lifts it, and the site writes on
    /// under the same incarnation. A site that holds no row for the peer records the deregistered
    /// refusal on its state, with the same fence and alert (decision 61, the fuzzer's l59). An instance found
    /// gone back while the refusal was on its way records nothing of it, and its peer is out of reach (I-10). A
    /// restore or a seed load that has stopped at pruned history meanwhile records it, and it is the answer (I-9;
    /// decision 147).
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
        if (error is { } recorded && !await _transactions.Run(new RefusalRecord(this, peer, recorded), cancellationToken))
        {
            return ExchangeOutcome.Unreachable;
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

        return AcceptedOnAgreeingPeerClock(counter, now) ?? counter.Corroborated(now);
    }

    /// <summary>
    /// The counter with a time that awaits corroboration after a reboot accepted now, on a peer's
    /// clock that agrees within the bound (T-5); null where the time does not await, so that the
    /// guard judges it from this boot's evidence. Shared by an exchange and by the answer to the call
    /// an enable makes (decisions 84 and 85).
    /// </summary>
    private SiteCounter? AcceptedOnAgreeingPeerClock(SiteCounter counter, ClockNow now)
    {
        var verdict = ClockGuard.Judge(counter.Evidence, now, _environment.SkewBound, () => false, hasPeer: true, () => true);
        return verdict.Corroborated is not null ? counter.Accepted(now) : null;
    }

    /// <summary>
    /// How far this site has received each stream, as a message of its own reports it (I-7, I-10): the
    /// incarnations it knows, and apart from them the streams whose incarnation it does not know, each
    /// with the changes of it that wait in the buffer here for a missing dependency. An embedding set
    /// that waits for its generation is not named: it waits for that, and holds no watermark (D-5).
    /// </summary>
    private static async Task<(IReadOnlyList<ReportedIncarnation> Incarnations, IReadOnlyList<ReceivedStream> Unknown)> ReceivedHere(
        ISiteReader reader, CancellationToken cancellationToken)
    {
        var waiting = (await reader.Buffer(cancellationToken))
            .Where(b => b.Reason == BufferReason.MissingDependencies)
            .ToLookup(b => b.Stream, b => new NamedChange(b.Sequence, b.ChangeId));
        return (
            [
                .. (await KnownIncarnations(reader, cancellationToken)).Select(i =>
                    new ReportedIncarnation(i.Site, i.Incarnation, i.IsCurrent, i.Head, i.AdoptionHlc, i.Fence)
                    {
                        Lowest = i.Lowest,
                        HeadChangeId = i.HeadChangeId,
                        Waiting = [.. waiting[i.Stream]],
                    }),
            ],
            [.. (await UnknownStreams(reader, cancellationToken)).Select(u => u with { Waiting = [.. waiting[u.Stream]] })]);
    }

    /// <summary>
    /// Whether a peer's report, in its pull request or its answer, is kept: it is credited to the
    /// incarnation the reporting instance writes under, as the message names it, and read once what
    /// the message says of incarnations is merged. A report from an incarnation other than the one
    /// this site knows as the peer's current one, a stale instance's, fenced or not, and one credited
    /// to no incarnation, are not kept and replace nothing (K-1, X-3). Of a peer whose site row this
    /// site does not hold yet, it knows no incarnation and none retired: the merge has nothing to
    /// merge into until the row arrives with the peer's stream (I-9), so the report is kept, and an
    /// acknowledgement in it counts for nothing until then (<see cref="RetentionFacts.ReportedApplied"/>).
    /// Nobody's report completes an exchange there: what rests on knowing that the current incarnation
    /// answered waits for the row (<see cref="JudgeWhereTheRowArrived"/>; decision 146).
    /// </summary>
    private static async Task<ReportUse> UseOf(ISiteReader reader, SiteId peer, IncarnationId? reporter, CancellationToken cancellationToken) =>
        reporter is not { } incarnation ? ReportUse.None
            : await reader.Find<SiteRow>(new EntityId(peer.Value), cancellationToken) is not { } site ? ReportUse.Kept
            : site.IsCurrent(incarnation) ? ReportUse.Completes
            : ReportUse.None;

    /// <summary>What a peer's report serves for (<see cref="UseOf"/>).</summary>
    private enum ReportUse
    {
        None,

        /// <summary>It is kept, and nothing rests on whose it is: the peer's <c>Site</c> row is not held.</summary>
        Kept,

        /// <summary>It is the peer's current incarnation's: it is kept, and completes the exchange that brought it as an answer.</summary>
        Completes,
    }

    /// <summary>
    /// Whether this site knows the sender of a message that it refuses for its rule version to be an old
    /// instance of the peer (K-2, P-9; decision 137), by what it knows now, since such a message is merged
    /// into nothing: only then are the versions in it not recorded. A sender whose incarnation this site has
    /// not heard of, as of a peer restored onto an older build, counts as any other, and so does a message
    /// that names none.
    /// </summary>
    private static async Task<bool> KnownAsOldInstance(ISiteReader reader, SiteId peer, IncarnationId? reporter, CancellationToken cancellationToken) =>
        reporter is { } incarnation
        && await reader.Find<SiteRow>(new EntityId(peer.Value), cancellationToken) is { } site
        && site.RetiredIncarnations.ContainsKey(incarnation);

    private static ReplicationPeerRow WithVersions(ReplicationPeerRow row, RulesStated rules) =>
        row with { LastReportedRuleVersion = rules.Current, LastReportedMinimumRuleVersion = rules.MinimumCompatible };

    /// <summary>
    /// The handshake's answer evaluated by the puller, all under the exclusion, and the first part of the
    /// judging of its buffer, up to the first purge that is released: the turns after it come in transactions of
    /// their own (<see cref="JudgeOn"/>). A handshake that releases no purge has this one transaction.
    /// </summary>
    private sealed class PullerHandshake(SiteService site, SiteId peer, PullAnswer answer) : ISiteTransaction<(HandshakeResult Result, BufferTurns Turns)>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<(HandshakeResult Result, BufferTurns Turns)>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            if (counter?.Incarnation is not { } writesUnder || TakesNoPart(await writer.State(cancellationToken)))
            {
                return TransactionEnd<(HandshakeResult, BufferTurns)>.RolledBack((new HandshakeResult(ExchangeOutcome.Unreachable), BufferTurns.None));
            }

            var environment = site._environment;

            // I-10: what the responder reports of the streams of this site is compared with this
            // site's own log, against the head read here under the exclusion, before anything else
            // the answer brings is merged; of a stream this instance does not write under, only if the
            // responder is the peer's current incarnation once the answer were merged (decision 97).
            var verdict = await GoneBackCheck.Judge(writer, counter, environment.Site, peer, answer.Reporter, answer.Incarnations, answer.UnknownStreams, cancellationToken);
            if (verdict.GoneBack)
            {
                await GoneBackCheck.Stop(writer, peer, cancellationToken);
                return TransactionEnd<(HandshakeResult, BufferTurns)>.Committed((new HandshakeResult(ExchangeOutcome.GoneBack), BufferTurns.None), null);
            }

            var now = environment.Now();
            var number = site._order.Answered(peer);
            var row = (await writer.Peers(cancellationToken)).FirstOrDefault(p => p.Site == peer);
            if (RulesStated.Of(site._build.Rules).Refuses(answer.Rules))
            {
                site._order.Refused(peer, asDeregistered: false);

                // P-9's refusal merges nothing, and keeps of the answer only its versions, unless its
                // sender is known here to be an old instance of the peer (K-2, decision 137). Whichever
                // instance answered, the refusal takes the place of the one before it, as deregistered or
                // as not registered, and ends its alert (K-4); the fence of the former stands.
                if (row is not null)
                {
                    var refused = await KnownAsOldInstance(writer, peer, answer.Reporter, cancellationToken) ? row : WithVersions(row, answer.Rules);
                    await writer.Put(refused with { LastError = PeerError.RuleVersion }, cancellationToken);
                }
                else
                {
                    await RecordAnswerWithoutPeerRow(writer, completed: false, cancellationToken);
                }

                return TransactionEnd<(HandshakeResult, BufferTurns)>.Committed((new HandshakeResult(ExchangeOutcome.RefusedRuleVersion), BufferTurns.None), null);
            }

            // I-10, I-6 (decision 98): a report of the peer's current incarnation, as this site knew it
            // as it compared, is kept with whose it is; an older instance's answer leaves the peer out
            // of reach; and what an older one shows of a stream of this site raises the alert that it
            // has parted.
            await GoneBackCheck.Record(writer, environment.Site, peer, answer.Reporter, verdict, answer.Incarnations, answer.UnknownStreams, cancellationToken);

            // The responder's incarnations and fences are merged before anything is selected or
            // admitted (I-3, I-5); a merge that retires this instance's own incarnation fences it
            // here, under the exclusion (I-8).
            var context = new ApplyContext(writer, site.Corroborate(counter, now, answer.WallClock), cancellationToken);
            var pullerFenced = await IncarnationMerge.Merge(context, environment.Site, answer.Incarnations);
            await writer.Flush(cancellationToken);

            // I-10 (decision 104): what an older instance of the peer alone has received above the
            // fence this site now holds, of a stream whose incarnation that instance does not know.
            await GoneBackCheck.RecordAboveFence(writer, environment.Site, peer, verdict, answer.UnknownStreams, cancellationToken);

            // K-4: only an answer of the peer's current incarnation, the merge done, completes the exchange,
            // and at a site that holds no row for the peer it lifts the fence of its refusal here, before
            // the registration, which that fence would refuse (decision 146). At one that does not hold the
            // peer's Site row, nobody's does.
            var use = await UseOf(writer, peer, answer.Reporter, cancellationToken);
            var completes = use == ReportUse.Completes;
            if (completes && row is null)
            {
                await RecordAnswerWithoutPeerRow(writer, completed: true, cancellationToken);
            }

            // K-4 (decisions 95 and 96): the peer's answer, its rule versions accepted and the time
            // corroborated by it, registers the peer this site's restore has yet to register, where
            // the site may write now, in this transaction, so that what the answer reports is recorded
            // below on the new row as a registered peer's.
            if (await writer.State(cancellationToken) is { PeerToRegister: { } pending } waiting && pending == peer)
            {
                var (registered, next) = await RegisterPendingPeer(site, writer, context.Counter, waiting, null, cancellationToken);
                if (next != waiting)
                {
                    await writer.Put(next, cancellationToken);
                }

                if (registered is not null)
                {
                    context.Counter = registered;
                    row = (await writer.Peers(cancellationToken)).FirstOrDefault(p => p.Site == peer);
                }
            }

            // X-3: the pull counts towards the peer's freshness, and its heads and versions are kept,
            // only if the peer's current incarnation answered it, the merge done: a stale instance
            // of the peer, which may know nothing of what the current one holds, makes no peer
            // current, and its answer replaces nothing. Without the peer's Site row the last answer is
            // kept so, whoever gave it, and it lifts and ends nothing (K-1, K-4; decision 146): of a
            // refusal only the alert of one as deregistered ends, at any answer.
            var heads = new ValueMap<OriginStream, Sequence>(answer.Incarnations.Select(i => KeyValuePair.Create(i.Stream, i.Head)));
            var runTime = site.CurrentRunTime();
            var recorded = row is not null && use != ReportUse.None;
            if (recorded)
            {
                await writer.Put(
                    WithPull(WithVersions(row!, answer.Rules), now.WallClock, runTime, writesUnder, answer.Reporter!.Value, heads) with
                    {
                        LastError = completes ? null : row!.LastError,
                        FencedAsDeregistered = row!.FencedAsDeregistered && !completes,
                    },
                    cancellationToken);
                await writer.Flush(cancellationToken);
            }

            if (completes)
            {
                await LowerMarkToReport(writer, peer, answer.Incarnations, cancellationToken);
            }
            else
            {
                // K-4 (decision 58, finding 151): an old instance's answer is still an answer of
                // another kind than the deregistered refusal, so it ends that refusal's alert; it
                // completes no exchange with the peer's current incarnation, so the fence stays.
                await EndDeregisteredAlertAtAnyAnswer(writer, peer, cancellationToken);
            }

            // K-1 (decisions 102, 167 and 168): what the answer says of pruning, judged after the merge, on
            // the peer's row or, where this site never registered the peer, on the state.
            await PeerWord.Keep(writer, peer, answer.Reporter, answer.Incarnations, cancellationToken);

            var streams = await Select(writer, counter, environment.Site, peer, answer.Reporter, answer.Incarnations, cancellationToken);
            await StopReplayAtPrunedHistory(writer, counter, environment.Site, peer, answer.Reporter, answer.Incarnations, cancellationToken);

            var receiver = new Receiver(context, site._build, environment.SkewBound, now.WallClock, site.CurrentRunTime());
            var (turns, released) = await receiver.Take(await receiver.TurnsOfAll(), alone: false);
            var waited = await receiver.JudgeWaitingAgain();
            await receiver.UpdateWatermarks();
            var pulled = answer.Reporter is not { } reporter ? null : new AnswerOfAPull
            {
                Order = site._order,
                Number = number,
                Peer = peer,
                Reporter = reporter,
                WallClock = now.WallClock,
                RunTime = runTime,
                Own = writesUnder,
                Heads = heads,
                Rules = answer.Rules,
                Recorded = recorded,
            };
            if (pulled is not null)
            {
                await site.JudgeWhereTheRowArrived(context, pulled, cancellationToken);
            }

            await receiver.RefreshActivity();
            var result = new HandshakeResult(ExchangeOutcome.Completed)
            {
                Answer = pulled is null ? null : new PulledAnswer(pulled),
                Streams = streams,
                FromBuffer = [.. released, .. waited],
                ResponderFenced = answer.Fenced,
                PullerFenced = pullerFenced,
            };
            return TransactionEnd<(HandshakeResult, BufferTurns)>.Committed((result, turns), context.Counter);
        }

        /// <summary>
        /// K-4 (decision 58, finding 151): the alert of a refusal as deregistered stands only while the
        /// peer's last answer was that refusal, so any later answer of another kind ends it, an old
        /// instance's included, and lifts no fence. The record of a refusal as not registered is left:
        /// its alert ends only at an answer credited to the peer's current incarnation (decision 58). The same
        /// holds of any answer at a site that does not hold the peer's <c>Site</c> row (decision 146).
        /// </summary>
        private static async Task EndDeregisteredAlertAtAnyAnswer(ISiteWriter writer, SiteId peer, CancellationToken cancellationToken)
        {
            if ((await writer.Peers(cancellationToken)).FirstOrDefault(p => p.Site == peer) is { } row)
            {
                if (row.LastError == PeerError.Deregistered)
                {
                    await writer.Put(row with { LastError = null }, cancellationToken);
                    await writer.Flush(cancellationToken);
                }

                return;
            }

            await RecordAnswerWithoutPeerRow(writer, completed: false, cancellationToken);
        }

        /// <summary>
        /// K-4 for a site that holds no row for the peer (decision 61, the fuzzer's l59): an answer of
        /// the peer's current incarnation other than the deregistered refusal ends the alert of that
        /// refusal, and a completed exchange also lifts its fence, as they do on a peer row.
        /// </summary>
        private static async Task RecordAnswerWithoutPeerRow(ISiteWriter writer, bool completed, CancellationToken cancellationToken)
        {
            if (await writer.State(cancellationToken) is not { } state)
            {
                return;
            }

            var next = state with
            {
                LastAnsweredDeregisteredWithoutPeerRow = false,
                FencedAsDeregisteredWithoutPeerRow = state.FencedAsDeregisteredWithoutPeerRow && !completed,
            };
            if (next != state)
            {
                // Flushed, so that the steps of the handshake that read the state after it see it.
                await writer.Put(next, cancellationToken);
                await writer.Flush(cancellationToken);
            }
        }

        /// <summary>
        /// I-6, I-7, K-1 (decisions 59, 61 and 98, the fuzzer's n101 and M1, finding 163): the peer's
        /// part of a restore's high-water mark is what the peer's current incarnation reports, and it
        /// falls with that report, as an acknowledgement can. Where the peer, rebuilt or put back
        /// since, now reports less of any stream than the mark asks for, its own current one included,
        /// the changes above that existed only in what the peer lost and no exchange can bring them, so
        /// the peer's part becomes what the peer now reports; a stream of the peer's own that it no
        /// longer reports at all counts as reported at nothing, and so does a retired stream of this
        /// site's own, of which a peer put back to before it held this site's <c>Site</c> row gives no
        /// incarnation (decision 154). The fall is of the peer's part alone: the restoring site is itself a holder, and a
        /// mark is never below what it holds of the stream (its received cursor, which is what its
        /// loaded rows hold and what it has received since), which is reached already. The mark never
        /// rises here: it is captured once. Called only with an answer of the peer's current
        /// incarnation, the merge done. A mark that is pending does not fall, and at a restore one whose
        /// giver that merge showed to be an older instance is pending (<see cref="MarkIsPending"/>).
        /// </summary>
        private static async Task LowerMarkToReport(
            ISiteWriter writer, SiteId peer, IReadOnlyList<ReportedIncarnation> reported, CancellationToken cancellationToken)
        {
            if (await writer.State(cancellationToken) is not { Mode: ServiceMode.Maintenance, RestorePhase: RestorePhase.Adopted or RestorePhase.Replaying } state
                || state.HighWaterMark.Count == 0
                || await MarkIsPending(writer, state, null, [], cancellationToken))
            {
                return;
            }

            var heads = new Dictionary<OriginStream, Sequence>();
            foreach (var incarnation in reported)
            {
                heads[incarnation.Stream] = heads.TryGetValue(incarnation.Stream, out var known) ? Max(known, incarnation.Head) : incarnation.Head;
            }

            var held = (await writer.Cursors(cancellationToken)).ToDictionary(c => c.Stream, c => c.ReceivedSequence);
            var mark = new Dictionary<OriginStream, Sequence>();
            var fell = false;
            foreach (var (stream, asked) in state.HighWaterMark)
            {
                Sequence? reportedNow = heads.TryGetValue(stream, out var head) ? head
                    : stream.Site == peer || stream.Site == state.Site ? Sequence.Zero
                    : null;
                Sequence? now = reportedNow is { } report ? Max(report, held.GetValueOrDefault(stream, Sequence.Zero)) : null;
                fell |= now < asked;
                mark[stream] = now is { } lower && lower < asked ? lower : asked;
            }

            if (fell)
            {
                // Flushed, so that the pruned-history check later in the handshake, which reads the
                // state and may put it back whole, keeps the lowered mark.
                await writer.Put(state with { HighWaterMark = new ValueMap<OriginStream, Sequence>(mark) }, cancellationToken);
                await writer.Flush(cancellationToken);
            }
        }

        /// <summary>
        /// Restore step 3 during the replay: a restore whose peer, since the check at its adoption,
        /// has pruned (K-1) what the replay still needs of a stream, below the high-water mark it
        /// drains to and above what this site holds, can never reach that mark. It stops at the
        /// pruned-history check rather than replaying for good, and is to be seeded instead. The peer
        /// learns of a restored incarnation only from its first exchange, so a pruning between the
        /// adoption's read-only call, which records nothing, and that exchange is what this catches.
        /// It stops only for what the replay still needs (I-7): a stream still below its mark, or,
        /// while the mark is pending, any stream, since a pending mark names none yet and the mark
        /// the completion captures will ask for every stream the peer holds beyond the site
        /// (finding 149). What an older instance of the peer has pruned stops no restore (decision 146).
        /// </summary>
        private static async Task StopReplayAtPrunedHistory(
            ISiteWriter writer, SiteCounter counter, SiteId self, SiteId peer, IncarnationId? responder, IReadOnlyList<ReportedIncarnation> reported, CancellationToken cancellationToken)
        {
            if (await writer.State(cancellationToken) is not { } state)
            {
                return;
            }

            if (await ReplayNeedsWhatIsPruned(writer, state, counter, self, peer, responder, reported, cancellationToken))
            {
                await writer.Put(state with { PrunedHistory = true, PrunedHistoryPeer = peer }, cancellationToken);
            }
        }

        /// <summary>
        /// The puller's selection (I-7): every stream the responder holds beyond what this site has
        /// received, whoever its origin and this site's own retired incarnations among them, each to
        /// the responder's head, and an incarnation retired here or at the responder no further than
        /// its fence, the fence this site holds once it has merged the answer. A fence of zero is a
        /// fence: nothing of that incarnation is taken (I-1). This site's own current stream is its
        /// own to hold, never pulled, and a stream the responder can serve only from above what this
        /// site holds is not taken from it (restore step 3). Nor is another stream of this site taken
        /// from an older instance of the peer before its current incarnation has reported (I-10).
        /// </summary>
        private static async Task<List<StreamSpan>> Select(
            ISiteReader reader, SiteCounter counter, SiteId self, SiteId peer, IncarnationId? responder, IReadOnlyList<ReportedIncarnation> reported, CancellationToken cancellationToken)
        {
            var fences = (await reader.Sites(cancellationToken)).ToDictionary(s => s.Id, s => s.RetiredIncarnations);
            var streams = new List<StreamSpan>();
            foreach (var incarnation in reported.OrderBy(i => i.Stream))
            {
                // I-10 (decision 98): of a stream of this site that it does not write under, nothing
                // is asked of an older instance of the peer until the peer's current incarnation has
                // reported, nor while less of it is held here than that report gave.
                if (incarnation.Stream == counter.Stream
                    || await GoneBackCheck.Withheld(reader, counter, self, peer, responder, reported, incarnation.Stream, cancellationToken))
                {
                    continue;
                }

                var through = incarnation.Head;
                if (!incarnation.IsCurrent && incarnation.Fence is { } reportedFence && reportedFence < through)
                {
                    through = reportedFence;
                }

                if (fences.TryGetValue(incarnation.Site, out var held) && held.TryGetValue(incarnation.Incarnation, out var fence) && fence < through)
                {
                    through = fence;
                }

                // A stream the responder cannot serve from where this site holds it cannot advance
                // from it: taken from higher up, it would be applied across a gap. It is left, and the
                // report of pruned history stands while the responder's last report says so (step 3).
                var received = (await reader.Cursor(incarnation.Stream, cancellationToken))?.ReceivedSequence ?? Sequence.Zero;
                if (through > received && !PrunedHistoryCheck.CannotServe(through, incarnation.Lowest, received))
                {
                    streams.Add(new StreamSpan(incarnation.Stream, received, through));
                }
            }

            return streams;
        }
    }

    /// <summary>
    /// A refusal recorded by the puller, under the exclusion: on the peer row where it is held; where
    /// it is not, only a refusal as deregistered is kept, on the state, and any other refusal ends
    /// the alert of one (K-4; decision 61, the fuzzer's l59). An instance that has gone back ended the alert
    /// of either refusal as it stopped, and nothing could end one recorded after that, so it records none
    /// (K-4, I-10; decision 143). Nor does a site that has deregistered the peer by now (decision 153); the
    /// pull answers with the refusal all the same. Returns whether the instance still takes part.
    /// </summary>
    private sealed class RefusalRecord(SiteService site, SiteId peer, PeerError error) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            if ((await writer.State(cancellationToken))?.GoneBack == true)
            {
                return TransactionEnd<bool>.RolledBack(false);
            }

            // An instance whose restore or seed load is not yet open treats "not registered" as a
            // peer it cannot reach, whichever request met it, its replay's pull included: it is no
            // answer, so it records nothing, and what the loaded rows hold of the peer's last answer
            // stands, the fence and the alert alike (K-4, I-6; the lead's ruling on shape s3).
            if (error == PeerError.NotRegistered && await writer.State(cancellationToken) is { RestorePhase: RestorePhase.Loaded or RestorePhase.Adopted or RestorePhase.Replaying })
            {
                return TransactionEnd<bool>.Committed(true, null);
            }

            site._order.Refused(peer, error == PeerError.Deregistered);

            // K-4 (decision 153): a site that has deregistered the peer meanwhile, and not registered it
            // again, works without it by its own choice, so the refusal records nothing, on the row or on
            // the state, whose fields are for a site that holds no row at all. A fence here could not be
            // lifted: no exchange is made with the peer, and to register it is a write.
            var deregistered = error == PeerError.Deregistered;
            if ((await writer.Peers(cancellationToken)).FirstOrDefault(p => p.Site == peer) is { } row)
            {
                if (row.IsPeer)
                {
                    await writer.Put(row with { LastError = error, FencedAsDeregistered = row.FencedAsDeregistered || deregistered }, cancellationToken);
                }

                return TransactionEnd<bool>.Committed(true, null);
            }

            // An exchange commits each of its steps and stores the counter (K-2; decision 58), with
            // or without anything to record.
            if (await writer.State(cancellationToken) is { } state)
            {
                var next = state with
                {
                    FencedAsDeregisteredWithoutPeerRow = state.FencedAsDeregisteredWithoutPeerRow || deregistered,
                    LastAnsweredDeregisteredWithoutPeerRow = deregistered,
                };
                if (next != state)
                {
                    await writer.Put(next, cancellationToken);
                }
            }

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
                PullRequest pull => await _transactions.Run(new ResponderHandshake(this, caller, pull), cancellationToken),
                ChangesRequest batch => await Serve(caller, batch, cancellationToken),
                ChunkSetsRequest chunks => await _store.ReadConsistent(reader => ServeChunkSets(reader, caller, chunks, cancellationToken), cancellationToken),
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

        return (await reader.State(cancellationToken)) is { Mode: ServiceMode.Maintenance or ServiceMode.OpenIsolated } or { GoneBack: true }
            ? RefusalReason.NotServing
            : null;
    }

    private async Task<ReplicationMessage> ServeIncarnations(ISiteReader reader, SiteId caller, CancellationToken cancellationToken)
    {
        if (await RefusalOf(reader, caller, cancellationToken) is { } refused)
        {
            return new RefusedAnswer(_environment.WallClock.GetUtcNow(), refused);
        }

        var received = await ReceivedHere(reader, cancellationToken);
        return new IncarnationsAnswer(
            _environment.WallClock.GetUtcNow(),
            received.Incarnations)
        {
            Responder = _environment.Site,
            Reporter = (await reader.Counter(cancellationToken))?.Incarnation,
            UnknownStreams = received.Unknown,
        };
    }

    /// <summary>
    /// A batch of one stream this site holds, whoever its origin (I-7): read from the database in
    /// sequence order and in the range asked for, never above what this site holds of the stream (its
    /// head for its own current incarnation, its received cursor for any other), so that nothing
    /// stored beyond a stream, such as a forged change, is served as part of it. Nor is anything
    /// served to a puller that holds the stream below where this site can serve it from, its pruned
    /// prefix (K-1): the batch would start above a gap, and the puller would apply changes across it.
    /// The handshake reported where it can serve from, so a puller does not ask; one that asks after
    /// a pruning committed since its handshake gets nothing, and its next handshake reports the
    /// pruned history (restore step 3). The request names the change the puller holds where it asks
    /// from (I-10): where this site holds another there, of a stream of the puller's site, it serves
    /// nothing of it and says so; of the stream it writes under, or asked from beyond what it has
    /// written of that stream, it has gone back itself, which is judged again under the exclusion, and
    /// stops before it serves anything. Of another stream of its own site the same holds where the
    /// puller is the peer's current incarnation as this site knows it; any other puller shows nothing,
    /// and is told that this site holds another change there and served nothing of that stream
    /// (decisions 97 and 104).
    /// </summary>
    private async Task<ReplicationMessage> Serve(SiteId caller, ChangesRequest request, CancellationToken cancellationToken)
    {
        var served = await _store.ReadConsistent(reader => Serve(reader, caller, request, cancellationToken), cancellationToken);
        return served ?? await _transactions.Run(new ResponderGoneBack(this, caller, request), cancellationToken);
    }

    /// <summary>The batch, or null where the request names another change of a stream of this site than it holds (I-10).</summary>
    private async Task<ReplicationMessage?> Serve(ISiteReader reader, SiteId caller, ChangesRequest request, CancellationToken cancellationToken)
    {
        if (await RefusalOf(reader, caller, cancellationToken) is { } refused)
        {
            return new RefusedAnswer(_environment.WallClock.GetUtcNow(), refused);
        }

        var counter = await reader.Counter(cancellationToken);
        if (await GoneBackCheck.Differs(reader, counter, request.Stream, request.After, request.AfterChangeId, cancellationToken))
        {
            // Of a stream of this site, judged again under the exclusion: this site has gone back, or
            // an older instance of the peer has shown that the stream has parted (decision 98).
            if (request.Stream.Site == _environment.Site)
            {
                return null;
            }

            if (request.Stream.Site == caller)
            {
                return new ChangesAnswer(_environment.WallClock.GetUtcNow(), request.Stream, []) { HoldsAnother = true, Reporter = counter?.Incarnation };
            }
        }

        var held = counter?.Stream == request.Stream
            ? counter.Head
            : (await reader.Cursor(request.Stream, cancellationToken))?.ReceivedSequence ?? Sequence.Zero;
        var through = request.Through < held ? request.Through : held;
        var limit = Math.Clamp(request.Limit, 1, 1000);
        var rows = through > request.After
            ? await reader.ChangesOfStream(request.Stream, request.After, through, limit, cancellationToken)
            : [];
        if (rows.Count != 0 && rows[0].Sequence.Value != request.After.Value + 1)
        {
            rows = [];
        }

        return new ChangesAnswer(_environment.WallClock.GetUtcNow(), request.Stream, [.. rows.Select(r => WireChange.Of(r.ToEnvelope()))])
        {
            Reporter = counter?.Incarnation,
        };
    }

    /// <summary>
    /// I-10: a request for a stream of this site named another change than this site holds where it
    /// asks from, or asked from beyond what this site has written of the stream it writes under. Judged
    /// again under the exclusion, against the head read here, this site has gone back where the stream
    /// is the one it writes under or the puller is the peer's current incarnation: it stops for good
    /// before it serves anything, and answers only that it serves no one, which tells the puller
    /// nothing. Otherwise it concludes nothing of itself, since it does not know the puller as the
    /// peer's current incarnation (it holds no row of the puller's site, knows the puller as an older
    /// instance, or the request names none), and answers that it holds another change there, serving
    /// nothing of the stream (decision 104); where the puller is an older instance of the peer, the
    /// stream has also parted, and the alert names it (decision 98). The change is compared by its row or, where
    /// that has been pruned meanwhile and was the last one pruned, at the log start (K-1); where it lies below the
    /// log start by now nothing is concluded and the answer is empty. In every case nothing is served.
    /// </summary>
    private sealed class ResponderGoneBack(SiteService site, SiteId caller, ChangesRequest request) : ISiteTransaction<ReplicationMessage>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<ReplicationMessage>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var now = site._environment.WallClock.GetUtcNow();
            if (await RefusalOf(writer, caller, cancellationToken) is { } refused)
            {
                return TransactionEnd<ReplicationMessage>.RolledBack(new RefusedAnswer(now, refused));
            }

            if (counter?.Incarnation is not null
                && await GoneBackCheck.ShownOf(writer, counter, caller, request.Reporter, request.Stream, request.After, request.AfterChangeId, cancellationToken))
            {
                await GoneBackCheck.Stop(writer, caller, cancellationToken);
                return TransactionEnd<ReplicationMessage>.Committed(new RefusedAnswer(now, RefusalReason.NotServing), null);
            }

            // I-10 (decision 104): concluding nothing of itself, this site serves nothing of the stream
            // and says that it holds another change there, as it does of a stream of the puller's site.
            // Decision 98: an older instance of the peer that asks from another change than this site
            // holds there has shown that the stream has parted, and the alert names it, at the sequence
            // asked from.
            var differs = counter?.Incarnation is not null
                && await GoneBackCheck.Differs(writer, counter, request.Stream, request.After, request.AfterChangeId, cancellationToken);
            var answer = new ChangesAnswer(now, request.Stream, []) { HoldsAnother = differs, Reporter = counter?.Incarnation };
            if (differs && await writer.State(cancellationToken) is { } state
                && await GoneBackCheck.FromPeersOlder(writer, caller, request.Reporter, [], cancellationToken))
            {
                var parted = GoneBackCheck.Parted(state, caller, request.Stream, request.After);
                if (parted != state)
                {
                    await writer.Put(parted, cancellationToken);
                    return TransactionEnd<ReplicationMessage>.Committed(answer, null);
                }
            }

            return TransactionEnd<ReplicationMessage>.RolledBack(answer);
        }
    }

    /// <summary>
    /// The responder's handshake, under the exclusion: the refusal of P-9; the caller's
    /// acknowledgement and report, kept for retention (K-1, X-3) with the incarnation of the caller
    /// that made it, its own current one as it names it; the incarnations and fences the
    /// caller reported, merged into this site's rows as any incarnation update (I-3, I-5), which
    /// fences this instance before it answers if they retire its own incarnation, at what it has
    /// written (I-8), under the same exclusion that allocates sequences, so that no write of its own
    /// commits above the fence it reports (T-1); the caller's clock, which may corroborate this
    /// site's (T-5); and the answer, read in the same transaction so that it is one consistent
    /// state, saying whether this exchange fenced the responder.
    /// </summary>
    private sealed class ResponderHandshake(SiteService site, SiteId caller, PullRequest request) : ISiteTransaction<ReplicationMessage>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<ReplicationMessage>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var environment = site._environment;
            var now = environment.Now();
            // A refusal as not registered or deregistered, or by a site serving no one, records nothing
            // of the caller, and so stores nothing: it rolls back, as the same refusal found by the
            // plain read before this transaction stores nothing (K-2; decision 59, the fuzzer's n150).
            if (await RefusalOf(writer, caller, cancellationToken) is { } refused)
            {
                return TransactionEnd<ReplicationMessage>.RolledBack(new RefusedAnswer(now.WallClock, refused));
            }

            // I-10: what the caller reports of the streams of this site is compared with this site's
            // own log, against the head read here under the exclusion, before anything else the request
            // brings is merged; of a stream this instance does not write under, only if the caller is the
            // peer's current incarnation once the request were merged (decision 97). Having gone back,
            // this site stops before it serves anything, and answers only that it serves no one: it
            // tells the caller nothing.
            var verdict = counter?.Incarnation is null
                ? null
                : await GoneBackCheck.Judge(writer, counter, environment.Site, caller, request.Reporter, request.Incarnations, request.UnknownStreams, cancellationToken);
            if (verdict?.GoneBack == true)
            {
                await GoneBackCheck.Stop(writer, caller, cancellationToken);
                return TransactionEnd<ReplicationMessage>.Committed(new RefusedAnswer(now.WallClock, RefusalReason.NotServing), null);
            }

            var rules = RulesStated.Of(site._build.Rules);
            var row = (await writer.Peers(cancellationToken)).FirstOrDefault(p => p.Site == caller);
            if (rules.Refuses(request.Rules))
            {
                // P-9's refusal merges nothing, and keeps of the refused request only the caller's
                // rule versions, so that the alert can stand: not its acknowledgement, nor what it
                // says of incarnations (decision 53, the fuzzer's 113). They are kept unless this site
                // knows the caller to be an old instance of the peer (K-2, decision 137).
                if (row is not null && !await KnownAsOldInstance(writer, caller, request.Reporter, cancellationToken))
                {
                    await writer.Put(WithVersions(row, request.Rules), cancellationToken);
                }

                return TransactionEnd<ReplicationMessage>.Committed(new RefusedAnswer(now.WallClock, RefusalReason.RuleVersion) { Rules = rules }, null);
            }

            if (counter?.Incarnation is null)
            {
                // Serving no one before an adoption; the caller's mode check refuses this already.
                return TransactionEnd<ReplicationMessage>.RolledBack(new RefusedAnswer(now.WallClock, RefusalReason.NotServing));
            }

            // I-10, I-6 (decision 98): the caller's report is heard as the puller's answer is, whichever
            // side asked: kept where the caller is the peer's current incarnation, and an alert raised
            // for each stream of this site an older instance shows has parted.
            await GoneBackCheck.Record(writer, environment.Site, caller, request.Reporter, verdict!, request.Incarnations, request.UnknownStreams, cancellationToken);

            var context = new ApplyContext(writer, site.Corroborate(counter, now, request.WallClock), cancellationToken);
            var fenced = await IncarnationMerge.Merge(context, environment.Site, request.Incarnations);
            await writer.Flush(cancellationToken);

            // I-10 (decision 104): the same of the caller's request, whichever side asked.
            await GoneBackCheck.RecordAboveFence(writer, environment.Site, caller, verdict!, request.UnknownStreams, cancellationToken);
            if (row is not null && await ReportKept(writer, caller, request, cancellationToken))
            {
                await writer.Put(WithReport(row, request, counter.Incarnation), cancellationToken);
            }

            // K-1 (decisions 102 and 168): the same of the caller's request, whichever side asked.
            await PeerWord.Keep(writer, caller, request.Reporter, request.Incarnations, cancellationToken);

            var received = await ReceivedHere(writer, cancellationToken);
            var answer = new PullAnswer(
                now.WallClock,
                ReplicationProtocol.Version,
                rules,
                received.Incarnations)
            {
                Fenced = fenced,
                Reporter = counter.Incarnation,
                UnknownStreams = received.Unknown,
            };
            return TransactionEnd<ReplicationMessage>.Committed(answer, context.Counter);
        }

        /// <summary>
        /// K-1: whether this site keeps the caller's report. A report is credited to the incarnation
        /// the reporting instance writes under, which its request names; this site keeps for each
        /// peer the last report made by the incarnation it knows as the peer's current one, its merge
        /// of what the request says of incarnations done. A report from an incarnation it knows to be
        /// retired, as a stale instance's, fenced or not, is not kept and replaces nothing, so that
        /// which instance pulled last decides nothing; nor is one credited to no incarnation.
        /// </summary>
        private static async Task<bool> ReportKept(ISiteReader reader, SiteId caller, PullRequest request, CancellationToken cancellationToken) =>
            await UseOf(reader, caller, request.Reporter, cancellationToken) != ReportUse.None;

        /// <summary>
        /// The peer row with the caller's report: its acknowledgement, the incarnation of the caller it
        /// is credited to and the incarnation of this site that took it (K-1, X-3), the rule versions
        /// it states (P-9, X-3). What it says of the incarnations it knows, which is kept with them, is
        /// put with what was kept of the peer before (<see cref="PeerWord.Keep"/>).
        /// </summary>
        private static ReplicationPeerRow WithReport(ReplicationPeerRow row, PullRequest request, IncarnationId? recordedUnder) => row with
        {
            LastReportedWatermarks = new ValueMap<OriginStream, Sequence>(request.Applied.Select(a => KeyValuePair.Create(a.Stream, a.Sequence))),
            WatermarksReportedBy = request.Reporter,
            WatermarksRecordedUnder = recordedUnder,
            LastReportedRuleVersion = request.Rules.Current,
            LastReportedMinimumRuleVersion = request.Rules.MinimumCompatible,
        };
    }
}
