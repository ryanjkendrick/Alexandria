using Alexandria.Core;
using Alexandria.Core.Clocks;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Changes;
using Alexandria.Replication.Projections;
using Alexandria.Replication.Protocol;

namespace Alexandria.Replication.Sites;

/// <summary>How the operator asked a restore to go (backup document, "Restore state machine").</summary>
/// <param name="Rejoin">Rejoin the peer: replay to the high-water mark and open. Without it the restore opens isolated.</param>
/// <param name="OpenDegradedIfUnreachable">
/// The operator's acknowledgement to open degraded if the peer cannot be reached (I-6). It counts only with
/// <paramref name="Rejoin"/>: given without, it counts for nothing, also at an enabling that comes later (decision 148).
/// </param>
/// <param name="StopBeforeReplay">Stop once adopted, in maintenance, before the replay; an isolated restore then opens when completed.</param>
public sealed record RestoreOptions(bool Rejoin, bool OpenDegradedIfUnreachable, bool StopBeforeReplay)
{
    /// <summary>
    /// The site the restore is pointed at, as the transport knows it. A restore that rejoins and whose
    /// loaded rows hold no row for it registers it (K-4).
    /// </summary>
    public SiteId? Peer { get; init; }
}

// The restore state machine (backup document, "Restore state machine"), shared by a restore from a
// backup and a seed. Each step is a transaction of its own and records where the machine stands in
// SiteState, so that an interrupted restore resumes rather than repeats:
//
// 1. Load. The engine or the operator's tooling puts the database in place; the load transaction
//    writes only site-local rows (I-9): the counter loses its incarnation and its elapsed-time
//    evidence (T-5 judges a restored instance as after a reboot), its clock merges the adoption HLC
//    the site's own row gives (I-6), the site keeps a cursor for the incarnation the database last
//    wrote under at what it holds of it (I-7), and SiteState records the load, the options, and the
//    phase Loaded.
// 2. Adopt. The read-only incarnation call; for a restore that rejoins, step 3 first, on what the
//    call reports, so that a restore that cannot be made coherent writes nothing; the adoption
//    HLCs the peer reports for this site's own incarnations merged into the clock (I-6); the time
//    judged against the last HLC the loaded rows hold (T-5); then, in one transaction, the new
//    incarnation's first write: every earlier incarnation of this site retired with the highest
//    fence known, the site row logged, the adoption audited, at a seed the exporter registered
//    (K-4), and the high-water mark captured: the highest sequence of each stream that the loaded
//    rows hold or the peer has received. A refusal keeps only its reason.
// 3. The pruned-history check: each side reports, for each stream it holds, the lowest sequence
//    from which it can serve it (its first change row, or the sequence after what it holds where
//    it has no row, as after a seed). A stream this site holds below that, and the peer above it,
//    cannot be replayed: the restore reports pruned history and stays in maintenance, to be seeded
//    instead. P0-16 extends the same report to pruning.
// 4. Replay: the ordinary pull, driven by the caller.
// 5. Open: the open check, which also attempts a refused adoption again.
public sealed partial class SiteService
{
    /// <summary>
    /// Starts the service on a database restored from a backup of this site and runs the restore
    /// to the replay: the load (step 1), the adoption (step 2), and, for an isolated restore that
    /// does not stop, the open check, which opens it isolated. A restore that rejoins stops at the
    /// replay, with the high-water mark captured, unless its peer could not be reached: it then
    /// opens degraded on the operator's acknowledgement when completed, or waits for the peer. A
    /// refused adoption is reported with its refusal and the site stays loaded and not adopted. A request that
    /// names one site as the peer and gives a link to another is refused as invalid before anything is changed:
    /// what this site's rows say of the one would decide whether the other is asked (K-4).
    /// </summary>
    public async Task<RestoreProgress> RestoreBackup(RestoreOptions options, IPeerLink? peer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var counter = await _store.Read(r => r.Counter(cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("A backup is a site's database: it holds the site's counter.");
        if (options.Peer is { } given && peer?.Site is { } led && given != led)
        {
            return Progress(await _store.Read(r => r.State(cancellationToken), cancellationToken), counter) with { Refusal = WriteRefusal.Invalid };
        }

        StartRunning(counter.RunTime);
        await _transactions.Run(new LoadBackupTransaction(this, options), cancellationToken);
        var adopted = await Adopt(peer, options.Peer ?? peer?.Site, cancellationToken);
        if (adopted.Refusal is null && !options.Rejoin && !options.StopBeforeReplay)
        {
            return await _transactions.Run(new OpenCheckTransaction(this), cancellationToken);
        }

        return adopted;
    }

    /// <summary>
    /// <c>replication enable</c> after an isolated restore: the read-only incarnation call, then, if
    /// the peer holds an incarnation of this site with a higher adoption HLC, a fresh adoption with
    /// the peer's HLCs merged, which retires the isolated incarnation at its own counter so that
    /// what was written while isolated travels as a retired stream (I-6, I-7); then the high-water
    /// mark captured and the site back in maintenance for the replay, which the open check ends. A
    /// site that is not opened isolated is refused as invalid; a peer that cannot be reached leaves
    /// the site isolated, since steps 3 to 5 cannot run. A peer this site's rows hold deregistered is
    /// asked nothing (K-4, decision 48): whatever other rows it holds, the site enables replication as a site
    /// with no peer does, with nothing to replay. A site that is not opened isolated asks its peer
    /// nothing either: a refused enable changes nothing, so no answer, a deregistered refusal among
    /// them, is heard or recorded (the contract; finding 150). The check under the exclusion stays
    /// the last word. A refusal as deregistered fences the open site at once, with its alert. An answer ends
    /// that alert, and that of a refusal as not registered where the peer's current incarnation gives it,
    /// and leaves the fence, whether the site is enabled, stops at pruned history or has gone back. One
    /// refused at its fresh adoption records nothing, and neither does one whose peer has not registered the
    /// site, nor one that only an instance answers which the site knows to be an older one of its peer, unless
    /// that answer shows that the site has gone back; what is returned tells each from a peer out of reach (K-4,
    /// K-2, I-6; decisions 142, 143 and 146). One that finds that the site has deregistered
    /// the peer while its call was under way goes on as at a site with no peer, whatever became of the call,
    /// and records and takes in nothing of it; only an answer that shows that the site has gone back stops it
    /// all the same (K-4; decisions 153 and 155).
    /// </summary>
    public async Task<RestoreProgress> EnableReplication(IPeerLink peer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(peer);
        if (!await _store.Read(async reader => OpenedIsolated(await reader.State(cancellationToken), await reader.Counter(cancellationToken)), cancellationToken))
        {
            return await _transactions.Run(new EnableTransaction(this, null, null), cancellationToken);
        }

        var asked = await NoPeerLeft(peer.Site, cancellationToken) ? PeerCall.NotMade : await AskIncarnations(peer, cancellationToken);
        if (asked.Deregistered)
        {
            await _transactions.Run(new DeregisteredRefusal(this, peer.Site), cancellationToken);
        }

        return await _transactions.Run(new EnableTransaction(this, asked, peer.Site), cancellationToken);
    }

    /// <summary>The open check (step 5), with no peer to ask; see <see cref="CompleteRestore(IPeerLink?, CancellationToken)"/>.</summary>
    public Task<RestoreProgress> CompleteRestore(CancellationToken cancellationToken = default) => CompleteRestore(null, cancellationToken);

    /// <summary>
    /// Completes a restore or seed (step 5). A site loaded and not adopted attempts its adoption
    /// again, asking the peer when it is given one, and answers as the adoption did if it is refused
    /// again. A restore that rejoins and could not reach its peer captures its high-water mark when
    /// the peer answers now. Then the open check: open once every stream has reached the high-water
    /// mark and nothing below it is buffered; otherwise still replaying, in maintenance. An isolated
    /// restore opens isolated; a restore whose peer is out of reach opens degraded on the operator's
    /// acknowledgement. An instance that learned during its replay that its incarnation is retired
    /// does not open: it answers replaying, refused as read-only for that reason, however often it is
    /// completed (I-8). One that has stopped, gone back or at pruned history, asks its peer nothing and stores
    /// nothing (I-6, K-2; decision 140). What the peer answers the call is recorded whatever becomes of the
    /// attempt: a refusal as deregistered with its fence and its alert, and any answer by ending the alert
    /// (K-4; decisions 142 and 143). Where the peer's answer asks for a fresh adoption and that is refused, the
    /// restore answers replaying, with the refusal, and does not open, degraded neither: its mark stays
    /// pending, and the next completion asks again (I-6). An instance known to be an older one of the peer gives no
    /// mark, and a mark whose giver has turned out to be one is pending again (<see cref="MarkIsPending"/>; decision
    /// 146): a completion that finds the mark standing asks nobody, and where it is pending by the end, answers that
    /// the restore replays and does not open it degraded, since it has not found that the peer is out of reach.
    /// Where the mark is pending and this site has deregistered the peer the completion is given, it asks nothing
    /// and takes the mark from its own rows, as the load would have done (K-4; <see cref="TakeOwnMark"/>).
    /// </summary>
    public async Task<RestoreProgress> CompleteRestore(IPeerLink? peer, CancellationToken cancellationToken = default)
    {
        var (state, counter, pending) = await _store.Read(
            async r => await r.State(cancellationToken) is { } s
                ? (s, await r.Counter(cancellationToken), await MarkIsPending(r, s, null, [], cancellationToken))
                : ((SiteStateRow?)null, await r.Counter(cancellationToken), false),
            cancellationToken);
        var markStood = !pending && state?.RestorePhase is RestorePhase.Adopted or RestorePhase.Replaying;
        if (state?.GoneBack == true)
        {
            // I-10: an instance that has gone back has stopped for good, and asks its peer nothing.
            return GoneBackProgress(state, counter);
        }

        if (StoppedAtPrunedHistory(state))
        {
            // Step 3 stopped it, before it adopted or after: it is to be seeded or restored again (I-9), and an answer
            // of its peer could no longer change that, so it asks for none (I-7; decision 140).
        }
        else if (state?.RestorePhase == RestorePhase.Loaded)
        {
            var adopted = await Adopt(peer, peer?.Site, cancellationToken);
            if (adopted.Refusal is not null)
            {
                return adopted;
            }
        }
        else if (pending && state?.RestorePhase is RestorePhase.Adopted or RestorePhase.Replaying && peer is not null
            && await NoPeerLeft(peer.Site, cancellationToken))
        {
            await _transactions.Run(new OwnMarkTransaction(peer.Site), cancellationToken);
        }
        else if (pending && state?.RestorePhase is RestorePhase.Adopted or RestorePhase.Replaying && peer is not null)
        {
            var asked = await AskIncarnations(peer, cancellationToken);
            if (asked.Deregistered)
            {
                await _transactions.Run(new DeregisteredRefusal(this, peer.Site), cancellationToken);
            }
            else if (asked.Answer is { } answer
                && await _transactions.Run(new CaptureMarkTransaction(this, answer), cancellationToken) is { } refusedAfresh)
            {
                return refusedAfresh;
            }
        }

        return await _transactions.Run(new OpenCheckTransaction(this) { MarkStood = markStood }, cancellationToken);
    }

    /// <summary>
    /// Whether the high-water mark is pending (I-6; decision 146): none has been taken; or, at a restore that has not
    /// opened, the instance that gave it is known by now to be an older one of the peer, which holds nothing for the
    /// peer's current one. With the answer of <paramref name="responder"/> to the incarnation call it is judged as if
    /// what that says of incarnations were merged (I-5), since an answer that stops the restore is not. Of a peer whose
    /// <c>Site</c> row is not held no instance is known to be older, until the row is applied, and with it what was
    /// kept of the answers before it. A seed's mark, and that of a restore that has opened, stay as they are.
    /// </summary>
    private static async Task<bool> MarkIsPending(
        ISiteReader reader, SiteStateRow state, SiteId? responder, IReadOnlyList<ReportedIncarnation> reported, CancellationToken cancellationToken)
    {
        if (state.MarkPending)
        {
            return true;
        }

        return state is { MarkGivenBy: { } giver, RestorePhase: RestorePhase.Adopted or RestorePhase.Replaying, Loaded: not LoadKind.Seed }
            && ((await reader.Sites(cancellationToken)).Any(s => s.Id != state.Site && s.RetiredIncarnations.ContainsKey(giver))
                || (reported.Count != 0 && await GoneBackCheck.FromPeersOlder(reader, responder, giver, reported, cancellationToken)));
    }

    /// <summary>Whether step 3 has stopped a restore or a seed that has not opened (I-7). An instance opened isolated whose enabling was refused there has not stopped.</summary>
    private static bool StoppedAtPrunedHistory(SiteStateRow? state) =>
        state is { PrunedHistory: true, RestorePhase: RestorePhase.Loaded or RestorePhase.Adopted or RestorePhase.Replaying };

    /// <summary>
    /// Step 2: the read-only incarnation call, when there is a peer to ask, then the adoption. A load
    /// asks nothing of a peer that its loaded rows hold deregistered and takes no mark from it: for
    /// the load that site is not a peer (K-4, I-6, decision 48). <paramref name="pointedAt"/> is the peer
    /// it is pointed at, where the caller knows it.
    /// </summary>
    private async Task<RestoreProgress> Adopt(IPeerLink? peer, SiteId? pointedAt, CancellationToken cancellationToken)
    {
        var asked = peer is null || await NoPeerLeft(pointedAt, cancellationToken) ? PeerCall.NotMade : await AskIncarnations(peer, cancellationToken);
        return await _transactions.Run(new AdoptTransaction(this, asked.Answer, asked.Deregistered, pointedAt), cancellationToken);
    }

    private Task<bool> NoPeerLeft(SiteId? pointedAt, CancellationToken cancellationToken) =>
        _store.Read(async reader => await NoPeerLeft(reader, await reader.State(cancellationToken), pointedAt, cancellationToken), cancellationToken);

    /// <summary>
    /// Whether a load or an enabling is left with no peer (K-4; decisions 48 and 155): this site holds the row of the
    /// peer that is meant, and that row says deregistered. The peer meant is the one that answered, or the one the
    /// restore or the enabling is pointed at, which the caller gives in <paramref name="meant"/>; where the caller does
    /// not know it, the one the load recorded as yet to be registered. What other rows this site holds says nothing: a
    /// site may hold the row of another, registered by mistake or not. Only where nothing names the peer do all the
    /// rows answer for it, and it is left with none where every one it holds says deregistered. A site that holds no
    /// row of the peer is not left with none.
    /// </summary>
    private static async Task<bool> NoPeerLeft(ISiteReader reader, SiteStateRow? state, SiteId? meant, CancellationToken cancellationToken)
    {
        var peers = await reader.Peers(cancellationToken);
        return (meant ?? state?.PeerToRegister) is { } peer
            ? peers.Any(p => p.Site == peer && !p.IsPeer)
            : peers.Count != 0 && peers.All(p => !p.IsPeer);
    }

    /// <summary>
    /// <see cref="NoPeerLeft(ISiteReader, SiteStateRow?, SiteId?, CancellationToken)"/> for the mark of a restore. One that
    /// has a peer yet to register is not left with none, whatever other peer is meant by now and says deregistered: its
    /// mark is pending until that one answers (K-4, I-6).
    /// </summary>
    private static async Task<bool> NoPeerLeftToRestore(ISiteReader reader, SiteStateRow state, SiteId? meant, CancellationToken cancellationToken) =>
        state.PeerToRegister is null && await NoPeerLeft(reader, state, meant, cancellationToken);

    /// <summary>
    /// K-4 at a completion: a restore that rejoins, adopted while nothing named its peer or while it was pointed at
    /// another, learns only now, by the completion's link or by the answer over it, that the peer is one this site has
    /// deregistered. It is a site with no peer, so what its own rows hold is its mark, taken from nobody, as the adoption
    /// would have written it. It is left alone where a peer is yet to be registered, and where the mark is pending only
    /// because its giver turned out to be an older instance: a peer that is registered gave it. Returns whether it wrote.
    /// </summary>
    private static async Task<bool> TakeOwnMark(ISiteWriter writer, SiteStateRow state, OriginStream ownStream, SiteId? meant, CancellationToken cancellationToken)
    {
        if (state is not { Loaded: LoadKind.Backup, Rejoin: true, RestorePhase: RestorePhase.Adopted or RestorePhase.Replaying, MarkPending: true, PrunedHistory: false, GoneBack: false }
            || !await NoPeerLeftToRestore(writer, state, meant, cancellationToken))
        {
            return false;
        }

        await writer.Put(
            state with { MarkPending = false, MarkGivenBy = null, HighWaterMark = await CaptureMark(writer, [], ownStream, cancellationToken) },
            cancellationToken);
        return true;
    }

    /// <summary><see cref="TakeOwnMark"/> where the completion's link leads to a peer deregistered here, looked at again under the exclusion.</summary>
    private sealed class OwnMarkTransaction(SiteId? pointedAt) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken) =>
            await writer.State(cancellationToken) is { } state && counter?.Stream is { } stream
                && await TakeOwnMark(writer, state, stream, pointedAt, cancellationToken)
                ? TransactionEnd<bool>.Committed(true, null)
                : TransactionEnd<bool>.RolledBack(false);
    }

    /// <summary>
    /// Whether the restore that the open check looks at was left with no peer. It is told by what the adoption, the
    /// enabling or a completion wrote when it found that, and not by the peer a completion is given: a mark that is not pending and
    /// that no incarnation gave. The site stays in maintenance from then on, where it neither registers nor deregisters
    /// a peer, so what was found holds. A mark from an answer that names no incarnation, which every instance of this
    /// build names, looks the same, and is told apart where no row held says deregistered.
    /// </summary>
    private static async Task<bool> WasLeftWithNoPeer(ISiteReader reader, SiteStateRow state, CancellationToken cancellationToken) =>
        state is { MarkPending: false, MarkGivenBy: null } && (await reader.Peers(cancellationToken)).Any(p => !p.IsPeer);

    /// <summary>Whether <c>replication enable</c> applies: the site is opened isolated and writes under an incarnation.</summary>
    private static bool OpenedIsolated(SiteStateRow? state, SiteCounter? counter) =>
        state is { Mode: ServiceMode.OpenIsolated, GoneBack: false } && counter?.Stream is not null;

    /// <summary>
    /// The read-only incarnation call: the answer, or none when the peer cannot be reached, refuses it,
    /// or the link or the answer fails, which is a transport's failure and so a peer out of reach
    /// (I-6). A refusal as deregistered is said apart: the load treats that peer as one it cannot
    /// reach, and the site is fenced by the refusal from the moment it opens (K-4). So is one as not
    /// registered, which is a peer out of reach to all but what an enabling tells its caller (K-4).
    /// </summary>
    private async Task<PeerCall> AskIncarnations(IPeerLink peer, CancellationToken cancellationToken)
    {
        try
        {
            var answer = await peer.Send(new IncarnationsRequest(_environment.WallClock.GetUtcNow()).ToBytes(), cancellationToken);
            return (answer is null ? null : ReplicationMessage.TryFromBytes(answer)) switch
            {
                IncarnationsAnswer incarnations => new PeerCall
                {
                    Answer = new IncarnationCall(incarnations.Incarnations, incarnations.WallClock, _environment.WallClock.GetUtcNow())
                    {
                        Responder = incarnations.Responder,
                        Reporter = incarnations.Reporter,
                        UnknownStreams = incarnations.UnknownStreams,
                    },
                },
                RefusedAnswer { Reason: RefusalReason.Deregistered } => new PeerCall { Deregistered = true },
                RefusedAnswer { Reason: RefusalReason.NotRegistered } => new PeerCall { Failure = PeerCallFailure.NotRegistered },
                _ => new PeerCall { Failure = PeerCallFailure.Unreachable },
            };
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return new PeerCall { Failure = PeerCallFailure.Unreachable };
        }
    }

    /// <summary>What the read-only incarnation call came to: an answer, a refusal as deregistered, or a peer out of reach and why.</summary>
    private sealed record PeerCall
    {
        /// <summary>No call: there was no peer to ask.</summary>
        public static PeerCall NotMade { get; } = new();

        public IncarnationCall? Answer { get; init; }

        public bool Deregistered { get; init; }

        public PeerCallFailure? Failure { get; init; }
    }

    /// <summary>
    /// K-4: the peer answered this site with the deregistered refusal, recorded on its peer row under
    /// the exclusion as for a refusal in an exchange: the site is fenced read-only from then on, or
    /// from the moment it opens, until an exchange with that peer completes. A restore's or an
    /// enable's peer is the one its call reached, which <paramref name="only"/> names, or the state as the one
    /// yet to be registered; every registered peer is marked where neither does. An instance found gone back while the refusal
    /// was on its way records nothing of it, as in an exchange (K-4, I-10; decision 143), and neither does a
    /// site that has deregistered the peer by now (decision 153).
    /// </summary>
    private sealed class DeregisteredRefusal(SiteService site, SiteId? only) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var state = await writer.State(cancellationToken);
            if (state?.GoneBack == true)
            {
                return TransactionEnd<bool>.RolledBack(false);
            }

            if (!await site.MarkDeregistered(writer, only ?? state?.PeerToRegister, cancellationToken) && state is not null)
            {
                await writer.Put(WithoutPeerRowDeregistered(state), cancellationToken);
            }

            return TransactionEnd<bool>.Committed(true, null);
        }
    }

    /// <summary>
    /// Records the deregistered refusal on the registered peers' rows, or on the one named (K-4).
    /// False only where no row of it is held at all: the caller keeps the refusal on the state (decision 61, the
    /// fuzzer's l59). Where the row says that this site has itself deregistered the peer, as it may have
    /// while its call was under way, nothing is recorded, here or on the state (decision 153).
    /// </summary>
    private async Task<bool> MarkDeregistered(ISiteWriter writer, SiteId? only, CancellationToken cancellationToken)
    {
        _order.Refused(only, asDeregistered: true);
        var rows = (await writer.Peers(cancellationToken)).Where(p => only is null || p.Site == only).ToList();
        foreach (var peer in rows.Where(p => p.IsPeer))
        {
            await writer.Put(peer with { LastError = PeerError.Deregistered, FencedAsDeregistered = true }, cancellationToken);
        }

        return rows.Count != 0;
    }

    /// <summary>
    /// K-4 for a site that holds no row for the site that refused it as deregistered: the fence and
    /// the alert kept on its state (decision 61, the fuzzer's l59).
    /// </summary>
    private static SiteStateRow WithoutPeerRowDeregistered(SiteStateRow state) =>
        state with { FencedAsDeregisteredWithoutPeerRow = true, LastAnsweredDeregisteredWithoutPeerRow = true };

    /// <summary>
    /// K-4 at the read-only incarnation call, of a load, a completion, a start or an enabling: an answer
    /// is an answer of another kind than a refusal. It ends the alert of a refusal as deregistered, on the
    /// answering peer's row or, where none is held, on the state, and lifts no fence, which only a
    /// completed exchange lifts. As in an exchange, any instance's answer counts there, an old instance's
    /// included (decision 58, finding 151). The alert of a refusal as not registered ends only where the
    /// answer is credited to the peer's current incarnation, as one in an exchange is (K-1; decision 142).
    /// Returns the state to write. It is called on every path of an attempt whose call was answered,
    /// before what became of the attempt is written, but for an enabling refused at its fresh adoption
    /// (K-2; decision 143); the stop of an instance that has gone back ends both alerts for itself.
    /// </summary>
    private static async Task<SiteStateRow> EndAlertOfRefusal(ISiteWriter writer, IncarnationCall call, SiteStateRow state, CancellationToken cancellationToken)
    {
        if (call.Responder is not { } responder)
        {
            return state;
        }

        if ((await writer.Peers(cancellationToken)).FirstOrDefault(p => p.Site == responder) is { } row)
        {
            if (row.LastError == PeerError.Deregistered
                || (row.LastError == PeerError.NotRegistered && await Credited(writer, call, responder, cancellationToken)))
            {
                await writer.Put(row with { LastError = null }, cancellationToken);
            }

            return state;
        }

        return state with { LastAnsweredDeregisteredWithoutPeerRow = false };
    }

    /// <summary>
    /// Whether the answer to the call is credited to the peer's current incarnation, as this site knows it
    /// with what the answer says merged: as <see cref="UseOf"/>, for an answer of which nothing
    /// may have been merged yet. Of a peer whose site row is not held no incarnation is known, and none
    /// counts as the current one (K-1; decision 146).
    /// </summary>
    private static async Task<bool> Credited(ISiteReader reader, IncarnationCall call, SiteId responder, CancellationToken cancellationToken) =>
        await GoneBackCheck.FromPeersCurrent(reader, responder, call.Reporter, call.Incarnations, cancellationToken);

    /// <summary>What the incarnation call brought: the peer's incarnations, and its wall clock beside this site's when it arrived.</summary>
    private sealed record IncarnationCall(IReadOnlyList<ReportedIncarnation> Incarnations, DateTimeOffset PeerWallClock, DateTimeOffset OwnWallClock)
    {
        /// <summary>The site that answered the call, as its answer names it (decision 51).</summary>
        public SiteId? Responder { get; init; }

        /// <summary>The incarnation the answering instance writes under, as its answer names it (I-10, decision 97).</summary>
        public IncarnationId? Reporter { get; init; }

        /// <summary>How far the answering side has received each stream whose incarnation it does not know (I-10, decision 104).</summary>
        public IReadOnlyList<ReceivedStream> UnknownStreams { get; init; } = [];
    }

    /// <summary>
    /// The adoption of a new incarnation (I-1, I-6, I-9), under the exclusion: after a load, or as
    /// the fresh adoption of <c>replication enable</c>. It is the new incarnation's first write.
    /// </summary>
    private static async Task<TransactionEnd<RestoreProgress>> AdoptUnderExclusion(
        SiteService site, ISiteWriter writer, SiteCounter counter, SiteStateRow state, IncarnationCall? call, bool fresh, CancellationToken cancellationToken, bool deregistered = false, SiteId? askedOf = null)
    {
        var environment = site._environment;
        var self = environment.Site;
        var reported = call?.Incarnations ?? [];
        var isSeed = state.Loaded == LoadKind.Seed;
        var refusedBy = isSeed ? state.Exporter : askedOf ?? state.PeerToRegister;
        var meant = call?.Responder ?? askedOf;

        // I-10: where the answer to the incarnation call shows that the loaded rows have gone back,
        // the restore stops before it adopts, so it adopts nothing and refuses writes as not adopted
        // (I-9; decision 94). The comparison comes before the pruned-history check (decision 95). A
        // load writes under no incarnation, so only the peer's current incarnation is heard of the
        // loaded rows' streams: the link may lead to an older instance (decision 97).
        if (!fresh && call is not null)
        {
            var verdict = await GoneBackCheck.Judge(writer, counter, self, call.Responder, call.Reporter, reported, call.UnknownStreams, cancellationToken);
            if (verdict.GoneBack)
            {
                var stopped = await GoneBackCheck.Stopped(writer, state with { AdoptionRefusal = null }, call.Responder, cancellationToken);
                await writer.Put(stopped, cancellationToken);
                return TransactionEnd<RestoreProgress>.Committed(GoneBackProgress(stopped, counter), null);
            }

            // K-4: the link may name no site, or a wrong one, and the site that answered is one this site has
            // deregistered. The load goes on as one that asked nobody: it takes nothing more of the answer, no
            // mark, which could never be reached, and no word on incarnations.
            if (await NoPeerLeft(writer, state, meant, cancellationToken))
            {
                call = null;
                reported = [];
            }
            else
            {
                // I-10, I-6 (decision 98): the answer of the peer's current incarnation is a report that
                // counts for the opening and for what an older instance may be asked; an older one's
                // leaves the peer out of reach. The incarnation call raises no alert of a parted stream.
                // The marks are taken from this answer, so what a report before it named as waiting no longer
                // counts (I-7, decision 106).
                state = GoneBackCheck.Heard(
                    state with { PeerReportedWaiting = ValueList<WaitingChange>.Empty }, self, call.Reporter, verdict, reported, call.UnknownStreams);
            }
        }

        // I-6 (decision 146): an instance known to be an older one of the peer, judged as if its answer were
        // merged, gives a restore no mark; its answer does all else that an answer does.
        var givesNoMark = !isSeed && call is not null && await GoneBackCheck.FromPeersOlder(writer, call.Responder, call.Reporter, reported, cancellationToken);

        // Step 3 for a restore that rejoins, before it writes anything: a peer that cannot serve a
        // stream from where the loaded rows hold it cannot make the site coherent, so nothing is
        // adopted or replayed and the site is to be seeded instead. Once found, it stands: the adoption
        // is not attempted again (decision 140).
        if (!fresh && !isSeed && state.Rejoin
            && call is not null && (await Unservable(writer, call, null, isRestore: true, cancellationToken)).Count != 0)
        {
            state = await EndAlertOfRefusal(writer, call, state, cancellationToken);
            await writer.Put(state with { PrunedHistory = true, PrunedHistoryPeer = call.Responder, AdoptionRefusal = null }, cancellationToken);
            return TransactionEnd<RestoreProgress>.Committed(new RestoreProgress(RestorePhase.Loaded) { PrunedHistory = true }, null);
        }

        // I-6: the adoption HLCs the peer reports for incarnations of this site are merged into the
        // clock before adopting, so that a slow clock adopts above every other incarnation of the
        // site, which is all the contest of I-5 needs. The adoption HLC the loaded rows give for an
        // incarnation of this site is in the clock already, merged at the load whether or not anyone
        // answers (decision 84). Another site's adoption HLC is learned with its incarnation and
        // reaches the clock only through changes that pass the skew check (T-3, T-4; lead's ruling).
        // T-5 judges a loaded instance as after a reboot against the last HLC its loaded rows hold,
        // before the peer's are merged; the fresh adoption of an instance that has been running is
        // judged as any of its writes is.
        var loaded = fresh ? counter : counter.AsAfterReboot();
        var merged = loaded;
        foreach (var incarnation in reported.Where(i => i.Site == self))
        {
            if (incarnation.AdoptionHlc is { } hlc)
            {
                merged = merged.Observed(hlc, environment.WallClock.GetUtcNow());
            }
        }

        var adopted = IncarnationId.NewRandom(environment.Random);
        var candidate = merged with
        {
            Incarnation = adopted,
            NextSequence = new Sequence(1),
            LastStampedHlc = fresh ? merged.LastStampedHlc : loaded.LastHlc,
        };

        // A seed's exporter is this site's peer from this adoption on (K-4); a restored site keeps
        // the peers its backup holds.
        var hasPeer = isSeed || SiteRules.HasPeer(await writer.Peers(cancellationToken), state);
        Func<bool>? peerClockAgrees = call is null
            ? null
            : () => ClockGuard.PeerClockAgrees(call.OwnWallClock, call.PeerWallClock, environment.SkewBound);
        var decision = Stamp.Decide(
            candidate, environment.Now(), environment.SkewBound, () => environment.Synchronisation.IsSynchronised, hasPeer, peerClockAgrees);
        if (decision.Stamp is not { } stamp)
        {
            var refusal = SiteRules.RefusalOf(decision.Refusal!.Value);
            if (fresh)
            {
                // Nothing is written: an enabling records nothing of it, and a completion what it says itself.
                return TransactionEnd<RestoreProgress>.RolledBack(Progress(state, counter) with { Refusal = refusal });
            }

            // K-4: a call refused as deregistered is kept as a refusal in an exchange is, so that the
            // attempt that adopts opens fenced by it, the peer in reach or not, until an answer of
            // another kind ends the alert and a completed exchange lifts the fence. Loaded and not
            // adopted, the site shows neither yet. A seed holds no row for its exporter before it
            // adopts, and keeps the refusal on its state meanwhile.
            if (deregistered && !await site.MarkDeregistered(writer, refusedBy, cancellationToken))
            {
                state = WithoutPeerRowDeregistered(state);
            }

            // K-4 (decision 143): so is an answer, which ends the alert though nothing is adopted.
            if (call is not null)
            {
                state = await EndAlertOfRefusal(writer, call, state, cancellationToken);
            }

            // Nothing replicated is written; the refusal is kept, so the open check can answer it.
            await writer.Put(state with { AdoptionRefusal = decision.Refusal }, cancellationToken);
            return TransactionEnd<RestoreProgress>.Committed(new RestoreProgress(RestorePhase.Loaded) { Refusal = refusal }, null);
        }

        var runTime = site.CurrentRunTime();
        var stamped = await StampedWriter.Open(environment, writer, stamp, runTime, cancellationToken);

        // Every earlier incarnation of this site, known here or at the peer, is retired with the
        // highest fence known for it: what the loaded rows hold, what the site's row says, and the
        // peer's head and fence (I-3, I-7).
        var own = await writer.Find<SiteRow>(new EntityId(self.Value), cancellationToken);
        var held = (await writer.Cursors(cancellationToken)).Where(c => c.OriginSite == self).ToDictionary(c => c.OriginIncarnation);
        var retired = new Dictionary<IncarnationId, Sequence>();
        void Retire(IncarnationId incarnation, Sequence fence)
        {
            if (incarnation == adopted)
            {
                return;
            }

            var highest = Max(fence, held.TryGetValue(incarnation, out var cursor) ? cursor.ReceivedSequence : Sequence.Zero);
            retired[incarnation] = retired.TryGetValue(incarnation, out var known) ? Max(known, highest) : highest;
        }

        if (own is not null)
        {
            Retire(own.CurrentIncarnation, Sequence.Zero);
            foreach (var (incarnation, fence) in own.RetiredIncarnations)
            {
                Retire(incarnation, fence);
            }
        }

        if (fresh)
        {
            Retire(counter.Incarnation!.Value, counter.Head);
        }

        foreach (var incarnation in reported.Where(i => i.Site == self))
        {
            Retire(incarnation.Incarnation, Max(incarnation.Head, incarnation.Fence ?? Sequence.Zero));
        }

        // The site keeps a cursor for each incarnation of its own that it retires, at what it holds
        // of it, so that its own earlier changes count as applied (I-7). The loaded rows hold most;
        // the isolated incarnation a fresh adoption retires holds all it wrote; one known only at the
        // peer holds nothing yet. They are written before the site row, whose update reads them.
        foreach (var incarnation in retired.Keys.Where(i => !held.ContainsKey(i)))
        {
            var reached = fresh && incarnation == counter.Incarnation ? counter.Head : Sequence.Zero;
            var atReached = reached > Sequence.Zero
                ? await writer.ChangeAt(new Coordinates(self, incarnation, reached), cancellationToken)
                : null;
            await writer.Put(
                new ReplicationCursorRow
                {
                    OriginSite = self,
                    OriginIncarnation = incarnation,
                    ReceivedSequence = reached,

                    // I-10: named from the log start where the isolated instance has pruned its row.
                    ReceivedChangeId = reached > Sequence.Zero
                        ? await GoneBackCheck.HeldAt(writer, new Coordinates(self, incarnation, reached), cancellationToken)
                        : null,
                    AppliedWatermark = reached,
                    AppliedCreatedAt = atReached?.CreatedAt,
                },
                cancellationToken);
        }

        await writer.Flush(cancellationToken);
        var retiredMap = new ValueMap<IncarnationId, Sequence>(retired);
        // The spaces this instance serves are re-asserted with a fresh HLC from its own site-local
        // roles (R-7, G-7): a restored site serves what its backup says it served, a seeded site,
        // whose site-local tables start empty, none until it is told.
        var served = (await writer.SpaceRoles(cancellationToken))
            .Where(r => r.Role is EmbeddingSpaceRole.Active or EmbeddingSpaceRole.Warming)
            .Select(r => r.SpaceId);
        await LogOwnSite(stamped, own, new SitePayload(
            environment.Name,
            own?.CreatedAt ?? stamp.WallClock,
            adopted,
            stamped.Hlc,
            retiredMap,
            new ValueSet<EntityId>(served)));
        await stamped.Audit(
            AuditClass.Administrative,
            AuditActions.IncarnationAdopted,
            null,
            new EntityRef(EntityKind.Site, new EntityId(self.Value)),
            new { Incarnation = adopted, Retired = retiredMap });
        if (isSeed && !fresh && state.Exporter is { } exporter)
        {
            await RegisterPeerWrite.WriteRegistration(stamped, null, exporter, cancellationToken);
        }

        // K-4: a restore that rejoins registers the peer it was pointed at, where its rows hold no row
        // for it, in its adoption where the peer answers the incarnation call, as a seed registers its
        // exporter (decisions 91 and 95); an isolated restore registers it only when replication is
        // enabled, whose fresh adoption this may be (decision 98).
        if (call is not null && (fresh || state.Rejoin) && state.PeerToRegister is { } pointedAt)
        {
            if (!(await writer.Peers(cancellationToken)).Any(p => p.Site == pointedAt))
            {
                await RegisterPeerWrite.WriteRegistration(stamped, null, pointedAt, cancellationToken);
            }

            state = state with { PeerToRegister = null };
        }

        // K-4: a refusal kept on the state of a site that held no row for its peer, a seed's refused
        // attempt's or a restore's loaded rows', moved to the row registered above; the state written
        // below is what the registration left of it.
        if (await writer.State(cancellationToken) is { } registeredState)
        {
            state = state with
            {
                FencedAsDeregisteredWithoutPeerRow = registeredState.FencedAsDeregisteredWithoutPeerRow,
                LastAnsweredDeregisteredWithoutPeerRow = registeredState.LastAnsweredDeregisteredWithoutPeerRow,
                LastReportedIncarnationsWithoutPeerRow = registeredState.LastReportedIncarnationsWithoutPeerRow,
            };
        }

        // K-4: a call refused as deregistered reached a peer that refuses this site; the load went on
        // as with a peer out of reach, and the site is fenced by the refusal from the moment it
        // opens, until the peer registers it again and an exchange with it completes. A site that holds
        // no row for that peer keeps the refusal on its state, written with the state below.
        if (deregistered && !await site.MarkDeregistered(writer, refusedBy, cancellationToken))
        {
            state = WithoutPeerRowDeregistered(state);
        }

        // What the peer says of the incarnations of every other site whose row the loaded rows hold
        // is merged as an exchange merges it (I-3, I-5, I-9; decision 51, the fuzzer's 91): an
        // isolated restore, which replays nothing, learns them here or not until it is enabled. A
        // site whose row it does not hold teaches it nothing until the row arrives.
        if (call is not null)
        {
            await MergeOtherSites(writer, candidate, self, call, cancellationToken);
            state = await EndAlertOfRefusal(writer, call, state, cancellationToken);
        }

        // The high-water mark the replay drains to, captured now (step 4). A restore that rejoins
        // and could not reach its peer, or only an older instance of it, has none to capture; a seed
        // takes its exporter's, whichever instance gives it, and one whose exporter is out of reach
        // drains to what it loaded (I-6).
        // A site whose rows hold its peer deregistered asked it nothing and waits for no mark from it:
        // it restores as a site with no peer does, its mark what its loaded rows hold (decision 48).
        var newStream = new OriginStream(self, adopted);
        var rejoins = fresh || isSeed || state.Rejoin;
        var pending = rejoins && !isSeed && (givesNoMark || (call is null && !await NoPeerLeftToRestore(writer, state, meant, cancellationToken)));
        var mark = rejoins && !pending
            ? await CaptureMark(writer, reported, newStream, cancellationToken)
            : ValueMap<OriginStream, Sequence>.Empty;
        await writer.Put(
            state with
            {
                Mode = ServiceMode.Maintenance,
                RestorePhase = RestorePhase.Adopted,
                Rejoin = fresh || state.Rejoin,
                MarkPending = pending,
                MarkGivenBy = rejoins && !pending ? call?.Reporter : null,
                PrunedHistory = false,
                HighWaterMark = mark,
                AdoptionRefusal = null,
            },
            cancellationToken);
        return TransactionEnd<RestoreProgress>.Committed(
            new RestoreProgress(RestorePhase.Adopted) { Incarnation = adopted },
            stamp.Complete(runTime));
    }

    /// <summary>
    /// I-5 (decision 145): what the answer to the read-only incarnation call says of the incarnations of
    /// every site but this one, merged as an exchange merges it, or kept where this site holds no row of
    /// that site: by an adoption made on the answer, by a completion that the answer does not stop, one
    /// refused at its fresh adoption included, and by an enabling that is not refused. So this site knows
    /// from then on which instance of its peer gave the mark and the report it kept, and an older one that
    /// answers later is known as that (I-10). What the answer says of this site's own incarnations only an
    /// adoption made on it takes in; anything else judges it as if it were merged, and learns it at its next
    /// exchange.
    /// </summary>
    private static Task<bool> MergeOtherSites(ISiteWriter writer, SiteCounter counter, SiteId self, IncarnationCall call, CancellationToken cancellationToken) =>
        IncarnationMerge.Merge(new ApplyContext(writer, counter, cancellationToken), self, call.Incarnations.Where(i => i.Site != self));

    /// <summary>
    /// The high-water mark of a replay (step 4, I-7): every stream to the highest sequence some
    /// holder in reach has received when it is captured, never the site's own current stream: what
    /// the loaded rows hold of each, and how far the peer holds each. A fence bounds admission and
    /// never the mark (lead's ruling): what lies between the peer's head and a fence was never
    /// reported before the instance that wrote it was lost, and is lost with it (I-8). The fence of
    /// this site's own retired incarnations is still raised to the highest known, apart from both.
    /// </summary>
    private static async Task<ValueMap<OriginStream, Sequence>> CaptureMark(
        ISiteReader reader, IReadOnlyList<ReportedIncarnation> reported, OriginStream ownStream, CancellationToken cancellationToken)
    {
        var mark = new Dictionary<OriginStream, Sequence>();
        void Raise(OriginStream stream, Sequence sequence)
        {
            if (stream != ownStream)
            {
                mark[stream] = mark.TryGetValue(stream, out var known) ? Max(known, sequence) : sequence;
            }
        }

        foreach (var cursor in await reader.Cursors(cancellationToken))
        {
            Raise(cursor.Stream, cursor.ReceivedSequence);
        }

        foreach (var incarnation in reported)
        {
            Raise(incarnation.Stream, incarnation.Head);
        }

        return new ValueMap<OriginStream, Sequence>(mark);
    }

    /// <summary>
    /// Step 3 of a restore against what the peer reported: the streams it cannot serve from where this site
    /// holds them, by the received cursors this site keeps, its own current stream apart. None where the
    /// instance that answered is known to be an older one of the peer: what that one has pruned stops no
    /// restore, since the peer's current instance may serve it (I-7; decision 146). A restore judges that also
    /// by what it has kept of a peer whose row it does not hold, and an enabling does not (decision 150).
    /// </summary>
    private static async Task<IReadOnlyList<OriginStream>> Unservable(
        ISiteReader reader, IncarnationCall call, OriginStream? ownStream, bool isRestore, CancellationToken cancellationToken)
    {
        if (isRestore
            ? await GoneBackCheck.OlderToARestore(reader, call.Responder, call.Reporter, call.Incarnations, cancellationToken)
            : await GoneBackCheck.FromPeersOlder(reader, call.Responder, call.Reporter, call.Incarnations, cancellationToken))
        {
            return [];
        }

        var held = (await reader.Cursors(cancellationToken)).ToDictionary(c => c.Stream, c => c.ReceivedSequence);
        return PrunedHistoryCheck.Unservable(call.Incarnations, held, ownStream);
    }

    /// <summary>Whether the peer reports an incarnation of this site current and adopted above the one this site writes under (I-6).</summary>
    private static async Task<bool> Superseded(ISiteReader reader, SiteId self, OriginStream ownStream, IReadOnlyList<ReportedIncarnation> reported, CancellationToken cancellationToken)
    {
        var own = await reader.Find<SiteRow>(new EntityId(self.Value), cancellationToken);
        var ownHlc = own?.CurrentIncarnationHlc;
        return reported.Any(i =>
            i.Site == self && i.IsCurrent && i.Incarnation != ownStream.Incarnation && i.AdoptionHlc is { } hlc && (ownHlc is null || hlc > ownHlc));
    }

    private static Sequence Max(Sequence a, Sequence b) => a >= b ? a : b;

    /// <summary>
    /// Step 1 of a restore from a backup, writing site-local rows only (I-9): the counter loses its
    /// incarnation, so that nothing can be written under the old one, and the elapsed-time evidence
    /// of the database it was taken from (T-5), and its clock merges the adoption HLC the site's own
    /// row gives (<see cref="LoadedLastHlc"/>); the site keeps a cursor for the incarnation the
    /// backup last wrote under, at the sequence it reached (I-7); and the state records the load, the
    /// operator's options and the phase. Peer registrations are kept: the backup's peer is this
    /// site's peer still.
    /// </summary>
    private sealed class LoadBackupTransaction(SiteService site, RestoreOptions options) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            if (counter is null)
            {
                throw new InvalidOperationException("A backup is a site's database: it holds the site's counter.");
            }

            var self = site._environment.Site;
            if (counter.Stream is { } stream)
            {
                var head = counter.Head;
                var atHead = head > Sequence.Zero
                    ? await writer.ChangeAt(new Coordinates(self, stream.Incarnation, head), cancellationToken)
                    : null;
                var existing = await writer.Cursor(stream, cancellationToken);
                var received = Max(head, existing?.ReceivedSequence ?? Sequence.Zero);
                await writer.Put(
                    new ReplicationCursorRow
                    {
                        OriginSite = self,
                        OriginIncarnation = stream.Incarnation,
                        ReceivedSequence = received,

                        // I-10: the change the loaded rows hold at the head, in its row or at the log
                        // start where that row was pruned, which the instance names where it asks its own
                        // stream from (decision 122).
                        ReceivedChangeId = received > head ? existing?.ReceivedChangeId
                            : head > Sequence.Zero ? await GoneBackCheck.HeldAt(writer, new Coordinates(self, stream.Incarnation, head), cancellationToken)
                            : null,
                        AppliedWatermark = Max(head, existing?.AppliedWatermark ?? Sequence.Zero),
                        AppliedCreatedAt = atHead?.CreatedAt ?? existing?.AppliedCreatedAt,
                    },
                    cancellationToken);
            }

            // The projections the backup holds were computed under the rule version its state records. Where
            // this build runs another they are computed again here, before the instance exchanges or opens
            // (P-9; decision 163): a start compares that version with its build's, and one left over from the
            // backup would have a start on the backup's own build find nothing changed since.
            var loaded = await writer.State(cancellationToken);
            var rules = site._build.Rules.Current.Value;
            if (loaded?.ProjectionRuleVersion != rules)
            {
                await Reprojection.Store(writer, cancellationToken);
            }

            // K-4: a restore registers the peer it was pointed at where the loaded rows hold no row for
            // it, one that rejoins in its adoption or at the peer's first answer, an isolated one when
            // replication is enabled; until then it is not a site with no peer, an isolated restore
            // from its load on (decisions 95 and 98). A restore pointed at no peer waits for none.
            var toRegister = options.Peer is { } pointedAt && !(await writer.Peers(cancellationToken)).Any(p => p.Site == pointedAt)
                ? options.Peer
                : null;
            var last = LoadedLastHlc(counter.LastHlc, await writer.Find<SiteRow>(new EntityId(self.Value), cancellationToken));
            await writer.Put(
                new SiteStateRow
                {
                    Site = self,
                    Mode = ServiceMode.Maintenance,
                    RestorePhase = RestorePhase.Loaded,
                    Loaded = LoadKind.Backup,
                    Rejoin = options.Rejoin,

                    // I-6 (decision 148): recorded as not given where the load does not rejoin, since an enabling
                    // sets Rejoin, and what was acknowledged is that the peer is out of reach at this load.
                    OpenDegradedIfUnreachable = options.Rejoin && options.OpenDegradedIfUnreachable,
                    ProjectionRuleVersion = rules,

                    // K-4 (decision 61): a deregistered refusal the state holds for a site with no peer row, the
                    // fence and the alert, is kept as a backup's peer rows keep theirs.
                    FencedAsDeregisteredWithoutPeerRow = loaded?.FencedAsDeregisteredWithoutPeerRow ?? false,
                    LastAnsweredDeregisteredWithoutPeerRow = loaded?.LastAnsweredDeregisteredWithoutPeerRow ?? false,

                    // K-1 (decision 122): and so is the word on pruning of a peer never registered. It raises
                    // the alert and stops no restore (I-7; decision 168).
                    LastReportedIncarnationsWithoutPeerRow = loaded?.LastReportedIncarnationsWithoutPeerRow,
                    PeerToRegister = toRegister,

                    // I-10 (decision 98): the alert of a stream that has parted stands for good, through
                    // a restore of a backup as through a restart.
                    PartedStreams = loaded?.PartedStreams ?? ValueList<PartedStream>.Empty,
                },
                cancellationToken);
            // T-8 (decisions 52 and 53, the fuzzer's 108 and 115): after a load the alert of an HLC
            // ahead names the site written in the highest HLC the loaded rows hold when that HLC is
            // ahead of the wall clock at the load, and no one otherwise, until an event gives the
            // site's HLC a later physical time.
            return TransactionEnd<bool>.Committed(true, counter.AsAfterReboot() with
            {
                Incarnation = null,
                NextSequence = new Sequence(1),
                LastHlc = last,
                ClockAheadOrigin = SiteCounter.LoadedOrigin(last, site._environment.WallClock.GetUtcNow()),
            });
        }
    }

    /// <summary>
    /// The last HLC a load's rows hold (T-5, I-6; decision 84), which the clock starts from, the
    /// adoption is judged against and stamped above, and the alert of an HLC ahead names the site
    /// of (T-8). It is the last HLC of the instance the rows were taken from, which a backup's
    /// counter and a seed's clock carry, raised by one thing the rows hold: the adoption HLC the
    /// loading site's own <c>Site</c> row gives for its incarnation, which that instance may have
    /// learned by report (I-5) without its clock moving. The instance knows that incarnation as
    /// surely as if its peer had reported it, so it adopts above it whether or not anyone answers
    /// the incarnation call. No other HLC of any row counts: not a stub's, which moved no clock
    /// where the rows were taken (T-3), nor another site's adoption HLC, which reaches the clock only
    /// through changes that pass the skew check (T-4).
    /// </summary>
    private static Hlc? LoadedLastHlc(Hlc? taken, SiteRow? own) =>
        own is { CurrentIncarnationHlc: var adoption } && (taken is not { } last || adoption > last) ? adoption : taken;

    /// <summary>
    /// Step 2 after a load, under the exclusion: once, and only after a load. An attempt that finds the site
    /// adopted by another adopts nothing, and what the peer answered its call is recorded all the same (K-4):
    /// an answer as the answer to a completion's call is (<see cref="CaptureMarkTransaction"/>), whether or not a
    /// mark is pending; and a refusal as deregistered with its fence and its alert. So does one that finds the load
    /// stopped at pruned history by another, before it adopted (<see cref="FindsTheLoadStopped"/>).
    /// </summary>
    private sealed class AdoptTransaction(SiteService site, IncarnationCall? call, bool deregistered, SiteId? pointedAt) : ISiteTransaction<RestoreProgress>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<RestoreProgress>> UnderExclusion(
            ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var state = await writer.State(cancellationToken);
            if (counter is null)
            {
                throw new InvalidOperationException("Adoption follows a load, once.");
            }

            // Starting the service and completing the restore each read that the site is loaded, before the
            // exclusion, and each attempts the adoption; the one that comes second finds it adopted here, and
            // adopts nothing: it reports where the site stands, and its caller goes on from there. The one that
            // came first may have reached nobody, so what the peer answered this one's call is not dropped.
            if (counter.Incarnation is not null || state?.RestorePhase != RestorePhase.Loaded)
            {
                if (deregistered)
                {
                    var recorded = await new DeregisteredRefusal(site, pointedAt).UnderExclusion(writer, counter, cancellationToken);
                    return new TransactionEnd<RestoreProgress>(Progress(state, counter), recorded.Commit, recorded.Counter);
                }

                if (call is null)
                {
                    return TransactionEnd<RestoreProgress>.RolledBack(Progress(state, counter));
                }

                var captured = await new CaptureMarkTransaction(site, call).UnderExclusion(writer, counter, cancellationToken);
                await writer.Flush(cancellationToken);
                var stands = await writer.State(cancellationToken);
                var progress = captured.Result
                    ?? (stands?.GoneBack == true ? GoneBackProgress(stands, counter) : Progress(stands, captured.Counter ?? counter) with { PrunedHistory = StoppedAtPrunedHistory(stands) });
                return new TransactionEnd<RestoreProgress>(progress, captured.Commit, captured.Counter);
            }

            if (state.GoneBack)
            {
                return TransactionEnd<RestoreProgress>.RolledBack(GoneBackProgress(state, counter));
            }

            return StoppedAtPrunedHistory(state)
                ? await FindsTheLoadStopped(writer, counter, state, cancellationToken)
                : await AdoptUnderExclusion(site, writer, counter, state, call, fresh: false, cancellationToken, deregistered, pointedAt);
        }

        /// <summary>
        /// The load was stopped at pruned history while this attempt's call was with the peer. It adopts nothing and
        /// the stop stands (I-7, I-9; decision 140), and what the peer answered is recorded as at a restore stopped after its
        /// adoption: a refusal as deregistered with its fence and its alert (K-4; decision 147); an answer by what it shows of
        /// the site's own log, which stops the site as one that has gone back (I-10), and otherwise by ending the
        /// alert of an earlier refusal. It is not heard as a report, and nothing else of it is taken in. Of a peer that
        /// this site has deregistered by now only the comparison counts, as at an adoption.
        /// </summary>
        private async Task<TransactionEnd<RestoreProgress>> FindsTheLoadStopped(
            ISiteWriter writer, SiteCounter counter, SiteStateRow state, CancellationToken cancellationToken)
        {
            var stands = new RestoreProgress(RestorePhase.Loaded) { PrunedHistory = true };
            if (deregistered)
            {
                var recorded = await new DeregisteredRefusal(site, pointedAt).UnderExclusion(writer, counter, cancellationToken);
                return new TransactionEnd<RestoreProgress>(stands, recorded.Commit, recorded.Counter);
            }

            if (call is null)
            {
                return TransactionEnd<RestoreProgress>.RolledBack(stands);
            }

            var verdict = await GoneBackCheck.Judge(
                writer, counter, site._environment.Site, call.Responder, call.Reporter, call.Incarnations, call.UnknownStreams, cancellationToken);
            if (verdict.GoneBack)
            {
                var stopped = await GoneBackCheck.Stopped(writer, state, call.Responder, cancellationToken);
                await writer.Put(stopped, cancellationToken);
                return TransactionEnd<RestoreProgress>.Committed(GoneBackProgress(stopped, counter), null);
            }

            if (await NoPeerLeft(writer, state, call.Responder ?? pointedAt, cancellationToken))
            {
                return TransactionEnd<RestoreProgress>.RolledBack(stands);
            }

            await writer.Put(await EndAlertOfRefusal(writer, call, state, cancellationToken), cancellationToken);
            return TransactionEnd<RestoreProgress>.Committed(stands, null);
        }
    }

    /// <summary>
    /// <c>replication enable</c> under the exclusion: refused unless the site is opened isolated;
    /// left isolated when the peer could not be asked, or only an instance known to be an older one of it
    /// answered, which has not shown that the site has gone back, but not where the site has deregistered the
    /// peer by now, which it then enables without; otherwise a fresh adoption where the peer
    /// holds a higher incarnation of this site, and in either case the high-water mark captured and
    /// the site back in maintenance for its replay. An enable that adopts nothing afresh accepts a
    /// time that awaits corroboration on the peer's clock in the call's answer, as the fresh
    /// adoption's guard does (T-5, decisions 84 and 85).
    /// </summary>
    private sealed class EnableTransaction(SiteService site, PeerCall? asked, SiteId? pointedAt) : ISiteTransaction<RestoreProgress>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<RestoreProgress>> UnderExclusion(
            ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var self = site._environment.Site;
            var state = await writer.State(cancellationToken);
            if (state?.GoneBack == true)
            {
                return TransactionEnd<RestoreProgress>.RolledBack(GoneBackProgress(state, counter));
            }

            // I-10: the answer to the enable's call is compared with this site's log before anything
            // else is asked; having gone back, the instance stops where it stands, also where another
            // enabling has taken the site out of open isolated while the call was under way (decision 164). The
            // enabling takes the restore up again as one that rejoins, which has adopted, so it stops
            // in its replay, as such a restore does, and its step shows it, not only its answer
            // (decision 97, finding 161). Its mode is left as it was: it serves readers as before.
            var call = asked?.Answer;
            var verdict = call is null || state is null
                ? null
                : await GoneBackCheck.Judge(writer, counter, self, call.Responder, call.Reporter, call.Incarnations, call.UnknownStreams, cancellationToken);
            if (verdict?.GoneBack == true)
            {
                var stoppedGoneBack = await GoneBackCheck.Stopped(
                    writer, state!.Mode == ServiceMode.OpenIsolated ? state with { RestorePhase = RestorePhase.Replaying } : state, call!.Responder, cancellationToken);
                await writer.Put(stoppedGoneBack, cancellationToken);
                return TransactionEnd<RestoreProgress>.Committed(GoneBackProgress(stoppedGoneBack, counter), null);
            }

            if (state?.Mode != ServiceMode.OpenIsolated || counter?.Stream is not { } stream)
            {
                // Nothing is stored. A restore that has stopped at pruned history says that, as its completion
                // does, and refuses nothing (K-2; decisions 77 and 165); at any other the enabling is invalid.
                return TransactionEnd<RestoreProgress>.RolledBack(StoppedAtPrunedHistory(state)
                    ? Progress(state, counter) with { PrunedHistory = true }
                    : Progress(state, counter) with { Refusal = WriteRefusal.Invalid });
            }

            var noPeerLeft = await NoPeerLeft(writer, state, call?.Responder ?? pointedAt, cancellationToken);
            if (call is null && !noPeerLeft)
            {
                return TransactionEnd<RestoreProgress>.RolledBack(Progress(state, counter) with { PeerCall = asked?.Failure });
            }

            if (noPeerLeft)
            {
                // K-4 (decision 155): the site has deregistered the peer, before the call or while it was under
                // way. It enables as a site with no peer, whatever became of the call, and takes nothing more of
                // the answer: no mark, which could never be reached, since it pulls nothing from that peer.
                call = null;
            }
            else if (verdict?.FromOlder == true)
            {
                // I-6 (decision 146): to an enabling, the answer of an instance known to be an older one of
                // the peer is none. Nothing of it is recorded or taken in, and the site stays as it is.
                return TransactionEnd<RestoreProgress>.RolledBack(Progress(state, counter) with { PeerCall = PeerCallFailure.OlderInstanceAlone });
            }

            // Step 3: refused while the peer cannot serve a stream from where this site holds it.
            // The site stays opened isolated, and the report of pruned history stands. A site whose
            // rows hold its peer deregistered asked nothing and has nothing to replay (decision 48). An
            // enabling that does not go ahead keeps nothing of the report in the answer, from which an open
            // site would go on to judge its peer (I-10; decision 168).
            if (call is not null && (await Unservable(writer, call, stream, isRestore: false, cancellationToken)).Count != 0)
            {
                state = await EndAlertOfRefusal(writer, call, state, cancellationToken);
                var stopped = state with { PrunedHistory = true, PrunedHistoryPeer = call.Responder };
                await writer.Put(stopped, cancellationToken);
                return TransactionEnd<RestoreProgress>.Committed(Progress(stopped, counter) with { PrunedHistory = true }, null);
            }

            if (call is not null)
            {
                // Decision 98: the answer heard as at a restore's adoption.
                state = GoneBackCheck.Heard(state, self, call.Reporter, verdict!, call.Incarnations, call.UnknownStreams);
            }

            // K-4: enabling after an isolated restore registers the peer that answered, where this
            // site's rows hold no row for it, as a restore that rejoins does (decision 95).
            if (call?.Responder is { } answered && !(await writer.Peers(cancellationToken)).Any(p => p.Site == answered))
            {
                state = state with { PeerToRegister = answered };
            }

            // Enabling as things stand would retire the isolated incarnation with a fence of zero
            // where the peer holds one of this site adopted above it; a fresh adoption retires it at
            // its own counter instead (I-6).
            if (call is not null && await Superseded(writer, self, stream, call.Incarnations, cancellationToken))
            {
                return await AdoptUnderExclusion(site, writer, counter, state, call, fresh: true, cancellationToken);
            }

            // I-5 (decision 145): an enabling that is not refused merges what the answer says of the other
            // sites' incarnations, as the adoption above does; what it says of this site's own it leaves to
            // the next exchange.
            if (call is not null)
            {
                await MergeOtherSites(writer, counter, self, call, cancellationToken);
                state = await EndAlertOfRefusal(writer, call, state, cancellationToken);
            }

            var mark = await CaptureMark(writer, call?.Incarnations ?? [], stream, cancellationToken);
            var peerClockAgrees = call is not null
                ? () => ClockGuard.PeerClockAgrees(call.OwnWallClock, call.PeerWallClock, site._environment.SkewBound)
                : (Func<bool>?)null;
            var (registered, enabled) = await RegisterPendingPeer(site, writer, counter, state, peerClockAgrees, cancellationToken);
            await writer.Put(
                enabled with
                {
                    Mode = ServiceMode.Maintenance,
                    RestorePhase = RestorePhase.Adopted,
                    Rejoin = true,
                    MarkPending = false,
                    MarkGivenBy = call?.Reporter,
                    PrunedHistory = false,
                    HighWaterMark = mark,
                },
                cancellationToken);
            if (registered is not null)
            {
                return TransactionEnd<RestoreProgress>.Committed(new RestoreProgress(RestorePhase.Adopted) { Incarnation = stream.Incarnation }, registered);
            }

            // T-5 (decision 85): the answer to the call shows the instance its peer's clock whether or
            // not the enable adopts afresh. Where the time awaits corroboration after a reboot and that
            // clock agrees within the bound, the bound included, the time is accepted on it, as an
            // exchange accepts it, with no audit event. Only an enable that commits accepts: one
            // refused above, or not given an answer, accepts nothing.
            var accepted = call is not null && ClockGuard.PeerClockAgrees(call.OwnWallClock, call.PeerWallClock, site._environment.SkewBound)
                ? site.AcceptedOnAgreeingPeerClock(counter, site._environment.Now())
                : null;
            return TransactionEnd<RestoreProgress>.Committed(new RestoreProgress(RestorePhase.Adopted) { Incarnation = stream.Incarnation }, accepted);
        }
    }

    /// <summary>
    /// What the peer answered the call of a completion that found the restore adopted: first of all compared with
    /// this site's log (I-10). It gives the high-water mark of a restore whose peer was out of reach at its
    /// adoption, captured once the peer answers, after the checks enabling makes: step 3, which stops the restore if the
    /// peer cannot serve it; and, where the peer now holds an incarnation of this site adopted above
    /// the one this restore adopted out of reach, a fresh adoption with the peer's HLCs merged, so
    /// that a restore that adopted on a slow clock does not lose the contest and fence itself
    /// before it opens (I-5, I-6; lead's ruling). One that a pull has told that it is retired adopts
    /// nothing afresh and stays retired (I-6, I-8). The end of the alert of a refusal is recorded on every
    /// path (K-4; decision 142). Returns nothing where the open check is to say where the restore stands; and
    /// where the fresh adoption is refused, that it replays, with the refusal, its mark left pending, which
    /// is recorded with what the answer brought (I-6; decision 143). Where the answer does not stop it, what
    /// it says of the other sites' incarnations is merged (I-5; decision 145). An instance known to be an older one
    /// of the peer gives no mark, and its answer does all the rest (I-6; decision 146). Whether a mark is to be
    /// captured is asked as if the answer were merged, which may show that the mark another attempt has taken
    /// meanwhile is an older instance's: it is then pending, and taken from this answer. Where a mark stands, the
    /// rest of this holds still (<see cref="WithoutMark"/>). Where this site has deregistered the site that answered,
    /// nothing of this is done but the comparison: the mark, where it is pending, is taken from this site's own rows
    /// (K-4; <see cref="TakeOwnMark"/>).
    /// </summary>
    private sealed class CaptureMarkTransaction(SiteService site, IncarnationCall call) : ISiteTransaction<RestoreProgress?>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<RestoreProgress?>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var state = await writer.State(cancellationToken);
            if (state is not { GoneBack: false } || counter?.Stream is not { } stream)
            {
                return TransactionEnd<RestoreProgress?>.RolledBack(null);
            }

            // I-10: the answer is compared with this site's log before anything else it brings is
            // used; having gone back in its replay, the restore stops where it stands.
            var verdict = await GoneBackCheck.Judge(writer, counter, site._environment.Site, call.Responder, call.Reporter, call.Incarnations, call.UnknownStreams, cancellationToken);
            if (verdict.GoneBack)
            {
                await writer.Put(await GoneBackCheck.Stopped(writer, state, call.Responder, cancellationToken), cancellationToken);
                return TransactionEnd<RestoreProgress?>.Committed(null, null);
            }

            if (await NoPeerLeft(writer, state, call.Responder, cancellationToken))
            {
                return await TakeOwnMark(writer, state, stream, call.Responder, cancellationToken)
                    ? TransactionEnd<RestoreProgress?>.Committed(null, null)
                    : TransactionEnd<RestoreProgress?>.RolledBack(null);
            }

            var peerClockAgrees = () => ClockGuard.PeerClockAgrees(call.OwnWallClock, call.PeerWallClock, site._environment.SkewBound);
            var superseded = await Superseded(writer, site._environment.Site, stream, call.Incarnations, cancellationToken);
            if (state is not { RestorePhase: RestorePhase.Adopted or RestorePhase.Replaying, PrunedHistory: false }
                || !await MarkIsPending(writer, state, call.Responder, call.Incarnations, cancellationToken))
            {
                return await WithoutMark(writer, counter, state, verdict.OlderWithoutRow, superseded, peerClockAgrees, cancellationToken);
            }

            // Decision 98: the answer heard as at a restore's adoption.
            state = GoneBackCheck.Heard(state, site._environment.Site, call.Reporter, verdict, call.Incarnations, call.UnknownStreams);

            if ((await Unservable(writer, call, stream, isRestore: true, cancellationToken)).Count != 0)
            {
                // K-4: this is an answer of the peer, and the site may write until it has stopped, so it
                // registers the peer it was pointed at first, as a handshake does that stops here. Where the
                // answer names an incarnation of the site adopted above this one, it may not: what it wrote now
                // would lie above its fence (I-2, I-6).
                state = await EndAlertOfRefusal(writer, call, state, cancellationToken);
                var (registeredFirst, stopping) = superseded
                    ? (null, state)
                    : await RegisterPendingPeer(site, writer, counter, state, peerClockAgrees, cancellationToken);
                await writer.Put(stopping with { PrunedHistory = true, PrunedHistoryPeer = call.Responder }, cancellationToken);
                return TransactionEnd<RestoreProgress?>.Committed(null, registeredFirst);
            }

            if (superseded && !await IncarnationMerge.IsFenced(writer, counter, site._environment.Site, cancellationToken))
            {
                var adopted = await AdoptUnderExclusion(site, writer, counter, state, call, fresh: true, cancellationToken);
                if (adopted.Result.Refusal is not { } refusal)
                {
                    return new TransactionEnd<RestoreProgress?>(null, adopted.Commit, adopted.Counter);
                }

                // I-5 (decision 145): refused, it has adopted nothing and the answer has not stopped it.
                await MergeOtherSites(writer, counter, site._environment.Site, call, cancellationToken);
                state = await EndAlertOfRefusal(writer, call, state, cancellationToken);
                var replaying = state with { Mode = ServiceMode.Maintenance, RestorePhase = RestorePhase.Replaying };
                await writer.Put(replaying, cancellationToken);
                return TransactionEnd<RestoreProgress?>.Committed(Progress(replaying, counter) with { Refusal = refusal }, null);
            }

            await MergeOtherSites(writer, counter, site._environment.Site, call, cancellationToken);
            state = await EndAlertOfRefusal(writer, call, state, cancellationToken);

            if (!verdict.FromOlder)
            {
                var mark = await CaptureMark(writer, call.Incarnations, stream, cancellationToken);
                state = state with { MarkPending = false, MarkGivenBy = call.Reporter, PrunedHistory = false, HighWaterMark = mark };
            }

            var (registered, captured) = await RegisterPendingPeer(site, writer, counter, state, peerClockAgrees, cancellationToken);
            await writer.Put(captured, cancellationToken);
            return TransactionEnd<RestoreProgress?>.Committed(null, registered);
        }

        /// <summary>
        /// An answer that comes when no mark is to be captured: another attempt adopted an isolated restore, took the
        /// mark from another answer, or opened the restore, while this one's call was with the peer. K-2 has the
        /// completion of an instance that is open already, or that had stopped, ask nothing and record nothing; this
        /// one had something to complete when it asked, and was answered. So the answer ends the alert of a refusal,
        /// "whatever becomes of the restore" (K-4); it registers the peer that a restore which rejoins has yet to
        /// register, but for an answer that names a later incarnation of the site; it stops the replay of a restore
        /// that still needs what the peer has pruned, and not that of a seed, which is checked at its handshakes
        /// alone (I-7; decision 149); and where it does not, what it says of the other sites' incarnations is
        /// merged (I-5). At a restore that does not hold the peer's <c>Site</c> row, whose last answer decides whether the
        /// peer is out of reach, an answer of an instance not known there to be older puts it in reach, and that of an
        /// older one, found beside a mark that stands, does not put it out (I-6; decisions 148 and 162). At a restore that had stopped at pruned history meanwhile it ends the alert alone. No mark
        /// is raised, and the report in it is not kept: a report of a newer instance of the peer than the one that
        /// gave the mark would open the restore on that mark, without what the newer one holds. The next exchange
        /// brings the report again, with what it reports of (I-10).
        /// </summary>
        private async Task<TransactionEnd<RestoreProgress?>> WithoutMark(
            ISiteWriter writer, SiteCounter counter, SiteStateRow state, bool? olderWithoutRow, bool superseded, Func<bool> peerClockAgrees, CancellationToken cancellationToken)
        {
            var self = site._environment.Site;
            if (StoppedAtPrunedHistory(state))
            {
                await writer.Put(await EndAlertOfRefusal(writer, call, state, cancellationToken), cancellationToken);
                return TransactionEnd<RestoreProgress?>.Committed(null, null);
            }

            // I-7 (decision 149): of two attempts at a seed's adoption it is chance which is answered first, and the
            // first adopts whatever its exporter has pruned. The next handshake that shows the same stops the seed.
            var stops = state.Loaded != LoadKind.Seed
                && await ReplayNeedsWhatIsPruned(writer, state, counter, self, call.Responder, call.Reporter, call.Incarnations, cancellationToken);
            if (!stops)
            {
                await MergeOtherSites(writer, counter, self, call, cancellationToken);
            }

            state = await EndAlertOfRefusal(writer, call, state, cancellationToken);
            state = olderWithoutRow == false ? state with { OlderPeerAnswered = false } : state;
            var (registered, next) = superseded || !state.Rejoin
                ? (null, state)
                : await RegisterPendingPeer(site, writer, counter, state, peerClockAgrees, cancellationToken);
            await writer.Put(stops ? next with { PrunedHistory = true, PrunedHistoryPeer = call.Responder } : next, cancellationToken);
            return TransactionEnd<RestoreProgress?>.Committed(null, registered);
        }
    }

    /// <summary>
    /// The open check (step 5), under the exclusion, with the answers of
    /// <see cref="CompleteRestore(IPeerLink?, CancellationToken)"/>.
    /// </summary>
    private sealed class OpenCheckTransaction(SiteService site) : ISiteTransaction<RestoreProgress>
    {
        /// <summary>
        /// The completion found a mark standing, and so asked nobody: where the mark is pending by now, it does not
        /// open the restore degraded, since it has not found the peer out of reach (I-6; decision 146).
        /// </summary>
        public bool MarkStood { get; init; }

        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<RestoreProgress>> UnderExclusion(
            ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var state = await writer.State(cancellationToken)
                ?? throw new InvalidOperationException("The site has no state to complete.");
            if (state.GoneBack)
            {
                return TransactionEnd<RestoreProgress>.RolledBack(GoneBackProgress(state, counter));
            }

            if (state.RestorePhase == RestorePhase.Loaded)
            {
                if (state.PrunedHistory)
                {
                    return TransactionEnd<RestoreProgress>.RolledBack(new RestoreProgress(RestorePhase.Loaded) { PrunedHistory = true });
                }

                var refusal = state.AdoptionRefusal is { } refused ? SiteRules.RefusalOf(refused) : WriteRefusal.NotAdopted;
                return TransactionEnd<RestoreProgress>.RolledBack(new RestoreProgress(RestorePhase.Loaded) { Refusal = refusal });
            }

            if (state.RestorePhase is not (RestorePhase.Adopted or RestorePhase.Replaying))
            {
                return TransactionEnd<RestoreProgress>.RolledBack(Progress(state, counter));
            }

            // Step 3 failed once the peer could be asked: nothing more is replayed, and the site is
            // to be seeded instead.
            if (state.PrunedHistory)
            {
                return TransactionEnd<RestoreProgress>.RolledBack(Progress(state, counter) with { PrunedHistory = true });
            }

            // I-8: a restore that learned during its replay that its incarnation is retired is fenced
            // and does not open, however often it is completed.
            if (await IncarnationMerge.IsFenced(writer, counter, site._environment.Site, cancellationToken))
            {
                var replaying = state with { Mode = ServiceMode.Maintenance, RestorePhase = RestorePhase.Replaying };
                await writer.Put(replaying, cancellationToken);
                return TransactionEnd<RestoreProgress>.Committed(
                    Progress(replaying, counter) with { Refusal = WriteRefusal.ReadOnlyBecause(ReadOnlyCause.IncarnationRetired) },
                    null);
            }

            SiteStateRow next;
            var waitsForCurrent = false;
            if (state.Loaded == LoadKind.Backup && !state.Rejoin)
            {
                next = state with { Mode = ServiceMode.OpenIsolated, RestorePhase = RestorePhase.Open };
            }
            else if (await MarkIsPending(writer, state, null, [], cancellationToken))
            {
                // One that opens so has taken no mark that stands, and says it from then on by the field alone.
                next = state.OpenDegradedIfUnreachable && !MarkStood
                    ? state with { Mode = ServiceMode.OpenDegraded, RestorePhase = RestorePhase.Open, MarkPending = true, MarkGivenBy = null }
                    : state with { Mode = ServiceMode.Maintenance, RestorePhase = RestorePhase.Replaying };
                waitsForCurrent = state.OlderPeerAnswered;
            }
            else
            {
                // I-10, I-6 (decision 98): a restore that rejoins, an enabling among them, opens only
                // after the peer's current incarnation has reported to it since its load, whatever its
                // mark says; while only an instance it knows to be older has answered, the peer is out
                // of reach, and it opens degraded on the operator's acknowledgement, or waits. A seed,
                // and a restore that asks nothing of its peer (K-4), are not held back.
                // One left with no peer opens over whatever waits in its buffer: nothing would come of waiting
                // (K-4, I-7; decision 157).
                var leftAlone = state.Loaded != LoadKind.Seed && await WasLeftWithNoPeer(writer, state, cancellationToken);
                var heard = state.Loaded == LoadKind.Seed
                    || leftAlone
                    || await GoneBackCheck.ReportCounts(writer, state, site._environment.Site, cancellationToken);
                var cursors = (await writer.Cursors(cancellationToken)).ToDictionary(c => c.Stream);
                var reached = state.HighWaterMark.All(m => (cursors.GetValueOrDefault(m.Key)?.AppliedWatermark ?? Sequence.Zero) >= m.Value);
                var over = leftAlone ? await WaitingForNobody(writer, cancellationToken)
                    : reached ? [] : await WaitingAtTheExporterToo(writer, state, cursors, cancellationToken);
                next = reached && heard && over.Count == 0
                    ? state with { Mode = ServiceMode.Open, RestorePhase = RestorePhase.Open }
                    : leftAlone || over.Count != 0
                    ? state with { Mode = ServiceMode.Open, RestorePhase = RestorePhase.Open, OpenedOver = new ValueList<ChangeId>(over) }
                    : !heard && state.OlderPeerAnswered && state.OpenDegradedIfUnreachable
                    ? state with { Mode = ServiceMode.OpenDegraded, RestorePhase = RestorePhase.Open }
                    : state with { Mode = ServiceMode.Maintenance, RestorePhase = RestorePhase.Replaying };
                waitsForCurrent = !heard && state.OlderPeerAnswered;
            }

            await writer.Put(next, cancellationToken);
            var stored = next.Mode is ServiceMode.Open or ServiceMode.OpenDegraded && counter is not null
                ? await OwnRowAgain(site, writer, counter, cancellationToken)
                : null;
            return TransactionEnd<RestoreProgress>.Committed(
                Progress(next, counter) with { WaitsForCurrentInstance = waitsForCurrent && next.RestorePhase == RestorePhase.Replaying }, stored);
        }

        /// <summary>
        /// K-4, D-10 (decision 157): the changes that a restore or an enabling left with no peer opens over and reports as
        /// lost history at once: those that wait in the buffer for a missing dependency. One that waits for an entity of
        /// a purge buffered as unknown or for skew is reported with that purge; one that waits for skew or as unknown has
        /// an alert of its own.
        /// </summary>
        private static async Task<IReadOnlyList<ChangeId>> WaitingForNobody(ISiteReader reader, CancellationToken cancellationToken)
        {
            var buffer = await BufferOf(reader, cancellationToken);
            var purges = (await LostHistory.WaitingPurges(reader, buffer, cancellationToken)).Select(p => p.Entity).ToHashSet();
            return [.. buffer
                .Select(b => b.Entry)
                .Where(b => b.Reason == BufferReason.MissingDependencies && !b.MissingDependencies.Any(m => purges.Contains(m.Id)))
                .Select(b => b.ChangeId)];
        }

        /// <summary>
        /// I-7, D-10 (decision 106): the changes a seed opens over, short of a mark, or none where it does
        /// not open so. It has received every stream to its mark, and every change at or below a mark that
        /// it holds in the buffer waits for a missing dependency, for no entity a buffered purge names,
        /// and is one the exporter's current incarnation named as waiting for a missing dependency
        /// there. An embedding set that waits for its generation holds no watermark (D-5), and is no part
        /// of this.
        /// </summary>
        private static async Task<IReadOnlyList<ChangeId>> WaitingAtTheExporterToo(
            ISiteReader reader, SiteStateRow state, Dictionary<OriginStream, ReplicationCursorRow> cursors, CancellationToken cancellationToken)
        {
            if (state.Loaded != LoadKind.Seed
                || state.HighWaterMark.Any(m => (cursors.GetValueOrDefault(m.Key)?.ReceivedSequence ?? Sequence.Zero) < m.Value))
            {
                return [];
            }

            var named = await GoneBackCheck.NamedWaitingBy(reader, state, state.Exporter, cancellationToken);
            if (named.Count == 0)
            {
                return [];
            }

            var buffer = await BufferOf(reader, cancellationToken);
            var purges = (await LostHistory.WaitingPurges(reader, buffer, cancellationToken)).Select(p => p.Entity).ToHashSet();
            var over = buffer
                .Select(b => b.Entry)
                .Where(b => b.Reason != BufferReason.AwaitingGeneration && b.Sequence <= state.HighWaterMark.GetValueOrDefault(b.Stream, Sequence.Zero))
                .ToList();
            return over.All(b =>
                    b.Reason == BufferReason.MissingDependencies
                    && !b.MissingDependencies.Any(m => purges.Contains(m.Id))
                    && named.Contains(new WaitingChange(b.Coordinates, b.ChangeId)))
                ? [.. over.Select(b => b.ChangeId)]
                : [];
        }
    }

    /// <summary>
    /// R-7, I-9 (decision 51, the fuzzer's 94): a restored or seeded site that opens, after its
    /// replay, degraded, or once enabled after opening isolated, writes its own row again, above
    /// everything it replayed, where the row does not say what the site now is: a write its earlier
    /// incarnation made after the backup (a space served that this instance does not serve) must not
    /// stand as the site's own fact. The row is written as this instance is, its name and the spaces
    /// its site-local roles serve, under its incarnation; nothing is written where the row says so
    /// already, or where a write would be refused now, the site fenced or the clock guard refusing.
    /// Returns the counter to store.
    /// </summary>
    private static async Task<SiteCounter?> OwnRowAgain(SiteService site, ISiteWriter writer, SiteCounter counter, CancellationToken cancellationToken)
    {
        var environment = site._environment;
        if (counter.Incarnation is not { } incarnation
            || await writer.Find<SiteRow>(new EntityId(environment.Site.Value), cancellationToken) is not { } own
            || own.CurrentIncarnation != incarnation)
        {
            return null;
        }

        var served = new ValueSet<EntityId>((await writer.SpaceRoles(cancellationToken))
            .Where(r => r.Role is EmbeddingSpaceRole.Active or EmbeddingSpaceRole.Warming)
            .Select(r => r.SpaceId));
        if (own.Name == environment.Name && own.ServedEmbeddingSpaces.Equals(served))
        {
            return null;
        }

        // A site that may not write now writes nothing: the site's own refusals first, a fence of
        // I-8 or K-4 among them, as for any write, then the guard (the lead's P7). The state the
        // opening put is flushed first, so that the check reads the site opened and not in
        // maintenance.
        await writer.Flush(cancellationToken);
        if (await SiteRules.RefusalBeforeStamp(writer, counter, environment.Site, cancellationToken) is not null)
        {
            return null;
        }

        var hasPeer = SiteRules.HasPeer(await writer.Peers(cancellationToken), await writer.State(cancellationToken));
        var decision = Stamp.Decide(counter, environment.Now(), environment.SkewBound, () => environment.Synchronisation.IsSynchronised, hasPeer);
        if (decision.Stamp is not { } stamp)
        {
            return null;
        }

        var runTime = site.CurrentRunTime();
        var stamped = await StampedWriter.Open(environment, writer, stamp, runTime, cancellationToken);
        await LogOwnSite(stamped, own, new SitePayload(environment.Name, own.CreatedAt, incarnation, own.CurrentIncarnationHlc, own.RetiredIncarnations, served));
        return stamp.Complete(runTime);
    }

    private static RestoreProgress Progress(SiteStateRow? state, SiteCounter? counter) =>
        new(state?.RestorePhase ?? RestorePhase.Open) { Mode = state?.Mode ?? ServiceMode.Open, Incarnation = counter?.Incarnation };

    /// <summary>
    /// Where an instance that has gone back stands (I-10): stopped for good, refusing writes as not
    /// adopted where it adopted nothing (I-9), and otherwise as gone back.
    /// </summary>
    private static RestoreProgress GoneBackProgress(SiteStateRow state, SiteCounter? counter) =>
        Progress(state, counter) with
        {
            GoneBack = true,
            Refusal = counter?.Incarnation is null ? WriteRefusal.NotAdopted : WriteRefusal.ReadOnlyBecause(ReadOnlyCause.GoneBack),
        };

    /// <summary>
    /// K-4 (decision 95): the peer a restore that rejoins, or an enable after an isolated restore, has
    /// yet to register is registered at an answer of the peer at which the site may write, the row and
    /// its audit event in this transaction: the site's own refusals but maintenance pass, its own
    /// replay being what keeps it in maintenance, and the clock guard stamps. A row that says the peer
    /// is deregistered is a row, and is left as it is. Returns the counter to store, null where nothing
    /// was written, and the state to write, which no longer names a peer to register once it is
    /// registered.
    /// </summary>
    private static async Task<(SiteCounter? Stored, SiteStateRow State)> RegisterPendingPeer(
        SiteService site, ISiteWriter writer, SiteCounter counter, SiteStateRow state, Func<bool>? peerClockAgrees, CancellationToken cancellationToken)
    {
        var environment = site._environment;
        if (state.PeerToRegister is not { } pending)
        {
            return (null, state);
        }

        if ((await writer.Peers(cancellationToken)).Any(p => p.Site == pending))
        {
            return (null, state with { PeerToRegister = null });
        }

        if (await SiteRules.RefusalBeforeStamp(writer, counter, environment.Site, cancellationToken, liftMaintenance: true) is not null)
        {
            return (null, state);
        }

        var decision = Stamp.Decide(counter, environment.Now(), environment.SkewBound, () => environment.Synchronisation.IsSynchronised, hasPeer: true, peerClockAgrees);
        if (decision.Stamp is not { } stamp)
        {
            return (null, state);
        }

        var runTime = site.CurrentRunTime();
        var stamped = await StampedWriter.Open(environment, writer, stamp, runTime, cancellationToken);
        await RegisterPeerWrite.WriteRegistration(stamped, null, pending, cancellationToken);
        return (stamp.Complete(runTime), state with
        {
            PeerToRegister = null,

            // What was kept of the peer while it was not registered went to its row (K-1).
            LastReportedIncarnationsWithoutPeerRow = (await writer.State(cancellationToken))?.LastReportedIncarnationsWithoutPeerRow,
        });
    }
}
