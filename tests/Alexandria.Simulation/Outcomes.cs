namespace Alexandria.Simulation;

/// <summary>
/// The outcome of a local write: committed with its result and the changes it logged in order, each
/// with its own HLC on its <see cref="ChangeRef"/>; or refused, keeping nothing (X-2). The one
/// exception is a write of several transactions (an expunge, X-4 and X-7) that stops after some
/// have committed: it is refused with the refusal that stopped it, and its changes and result
/// hold what it committed, which is final.
/// </summary>
public sealed record WriteOutcome<T>(T? Result, Refusal? Refusal, ValueList<ChangeRef> Changes)
{
    public bool IsCommitted => Refusal is null;

    /// <summary>
    /// The HLC of the write's last transaction; null when refused. A write of one transaction stamps
    /// all its changes with this one HLC (ruling N10); a write of several (an expunge, X-4) has one per
    /// transaction, on each change's <see cref="ChangeRef.Hlc"/>, and this is the last.
    /// </summary>
    public Hlc? Hlc { get; init; }

    /// <summary>
    /// The answer of the override (<see cref="AcceptSkew"/>): how many of the changes it accepted are deferred for skew
    /// still, because the store failed in a part of the judging after its first transaction (T-6, decisions 139 and 142); 0 where none is. Null
    /// for every other write, for a refused one, and from a host that does not say it yet.
    /// </summary>
    public long? StillDeferred { get; init; }

    /// <summary>The result of a committed write; reading it from a refused write is a test error.</summary>
    public T Value => IsCommitted
        ? Result!
        : throw new InvalidOperationException($"The write was refused: {Refusal}.");
}

/// <summary>
/// Why a write was refused: an outcome the rules require, not a failure. When several apply, the
/// first in this order is given (finding H3): <see cref="RefusalKind.ReadOnly"/> or
/// <see cref="RefusalKind.NotAdopted"/>; then <see cref="RefusalKind.Purged"/>, whenever an entity in
/// the write's purge scope, or the project a page or document is created in or moved into, is in
/// the purge set, whether or not its rows remain; then <see cref="RefusalKind.Forbidden"/>; then
/// <see cref="RefusalKind.Invalid"/>; then <see cref="RefusalKind.Unacknowledged"/>. The sources and
/// citations of a message are purge references of the other kind (X-2): they change what the write
/// stores and never refuse it.
/// </summary>
public sealed record Refusal(RefusalKind Kind)
{
    /// <summary>For <see cref="RefusalKind.Purged"/>: the purged entity.</summary>
    public EntityRef? Entity { get; init; }

    /// <summary>For <see cref="RefusalKind.ReadOnly"/>: why the site is read-only.</summary>
    public ReadOnlyReason? ReadOnlyReason { get; init; }

    /// <summary>
    /// For <see cref="RefusalKind.Unacknowledged"/>: the number of entities this site has purged by
    /// retention since it deregistered the peer the request registers again (K-4), counted when the
    /// request was judged. It is never zero: where none was purged, nothing is asked, and it is null. It is
    /// given wherever it is asked for, also where the request acknowledged it and was refused for the other
    /// number (<see cref="PrunedChanges"/>).
    /// </summary>
    public long? PurgedEntities { get; init; }

    /// <summary>
    /// For <see cref="RefusalKind.Unacknowledged"/>: the number of changes of this site's own streams that it
    /// has pruned and the peer the request registers again never acknowledged (K-4, decisions 122 and 152),
    /// counted when the request was judged, as <see cref="ConfigurePeer.AcknowledgedPrunedChanges"/> says. It
    /// is never zero: where there is none, nothing is asked, and it is null. It is given wherever it is asked
    /// for, also where the request acknowledged it and was refused for the other number
    /// (<see cref="PurgedEntities"/>).
    /// </summary>
    public long? PrunedChanges { get; init; }
}

public enum RefusalKind
{
    /// <summary>The site refuses all writes for now (T-5, I-8, I-10, K-4, maintenance, stopped).</summary>
    ReadOnly,

    /// <summary>A restored or seeded site has not yet adopted its new incarnation (I-9).</summary>
    NotAdopted,

    /// <summary>
    /// An entity in the write's purge scope, or the project a page or document is created in or
    /// moved into, is purged (X-2).
    /// </summary>
    Purged,

    /// <summary>The actor may not do this, by the permissions checked at the origin (phase 1A).</summary>
    Forbidden,

    /// <summary>
    /// Ordinary validation: the target is absent or of the wrong kind, the request is malformed, or
    /// the write is to a project this site sees as deleted, or to anything in it: a creation, a move
    /// in, a revision, a version, an attachment, a change of metadata, a restore of a page or a
    /// document (P-6, rulings N11 and D7). Three writes to a deleted project are not refused: its
    /// own restore, its confirming delete, and any purge (X-3, X-7).
    /// </summary>
    Invalid,

    /// <summary>
    /// The request has not acknowledged what it would accept: registering again a peer this site
    /// deregistered, where retention has purged entities here since, or where this site has pruned
    /// changes of its own streams that the peer never acknowledged (K-4). The refusal carries each number
    /// that is asked for (<see cref="Refusal.PurgedEntities"/>, <see cref="Refusal.PrunedChanges"/>), and the
    /// same request with those numbers in <see cref="ConfigurePeer.AcknowledgedPurges"/> and
    /// <see cref="ConfigurePeer.AcknowledgedPrunedChanges"/> registers the peer.
    /// </summary>
    Unacknowledged,
}

public enum ReadOnlyReason
{
    /// <summary>
    /// The wall clock is ahead, by more than the bound, of the last HLC plus the time elapsed since
    /// on the suspend-counting monotonic clock; after a reboot whose time was accepted, of the
    /// accepted time plus the time elapsed since (T-5). Judged at each write and not latched: a
    /// write that finds the clock put right is accepted.
    /// </summary>
    ClockJumped,

    /// <summary>
    /// After a reboot, a restore or a seed, the new time is more than the bound ahead of the last
    /// HLC and nothing has corroborated it yet (T-5, ruling N8): not the operating system's flag,
    /// read at every write while the time waits, nor the peer's clock, seen at every exchange. A
    /// write is accepted once a time is, or once the clock is put back within the bound.
    /// </summary>
    ClockUncorroborated,

    /// <summary>The logical counter would overflow (T-5).</summary>
    LogicalCounterExhausted,

    /// <summary>This instance learned that its incarnation is retired (I-8).</summary>
    IncarnationRetired,

    /// <summary>The peer answered with the deregistration refusal (K-4).</summary>
    DeregisteredByPeer,

    /// <summary>The instance is between a restore's adoption and <see cref="CompleteRestore"/>.</summary>
    Maintenance,

    /// <summary>The instance is stopped.</summary>
    Stopped,

    /// <summary>
    /// This instance has gone back (I-10): its database was put back to a state its peer has passed,
    /// and an exchange showed it. It is stopped for good, with <see cref="SiteMode.GoneBack"/> and the
    /// alert <see cref="AlertKind.GoneBack"/>; nothing lifts it, and a restore or a seed replaces it.
    /// An instance that has adopted no incarnation is refused as <see cref="RefusalKind.NotAdopted"/>
    /// first, as ever.
    /// </summary>
    GoneBack,
}

/// <summary>What one pull exchange did: its result, and what became of every change it brought.</summary>
public sealed record DeliveryReport(
    SiteRef Puller,
    SiteRef Responder,
    ExchangeResult Result,
    ValueList<DeliveredChange> Delivered)
{
    /// <summary>Buffered changes that left the buffer during this exchange, with what became of them.</summary>
    public ValueList<DeliveredChange> FromBuffer { get; init; } = ValueList<DeliveredChange>.Empty;

    /// <summary>The generations whose chunk sets the puller obtained under G-8, served only under a matching hash.</summary>
    public ValueList<EntityRef> ChunkSetsObtained { get; init; } = ValueList<EntityRef>.Empty;

    /// <summary>
    /// The responder found its own current incarnation in the retired map the request carried,
    /// which it merges as any incarnation update (I-5), and fenced itself before it answered:
    /// under the exclusion that allocates sequences it stopped writing and set its fence to what
    /// it had written (I-3, I-8, T-1). It reported that fence in the same answer, and the puller
    /// merged it before admitting the changes, so it took everything the responder wrote. A fact
    /// reported, not a refusal (ruling D1).
    /// </summary>
    public bool ResponderFenced { get; init; }

    /// <summary>
    /// The puller found its own current incarnation retired in the answer and fenced itself the
    /// same way (I-8).
    /// </summary>
    public bool PullerFenced { get; init; }
}

/// <summary>
/// What became of one change: a recorded <see cref="Disposition"/> (including
/// <see cref="DispositionKind.Replayed"/> for a change skipped as already held, and the rejections
/// made at admission), or, while it waits, its <see cref="Buffered"/> reason; exactly one of the two.
/// A change applied by its own rule is <see cref="DispositionKind.Applied"/> when it altered
/// anything at the receiver, so the losing creation of a relation row whose write still wins the
/// register is applied; <see cref="DispositionKind.Superseded"/> only when it altered nothing; and
/// <see cref="DispositionKind.Replayed"/> when it is an update whose HLC a field it writes already
/// holds, the same write arriving again (R-1, D-7). An update that arrives again after a higher
/// write overwrote it cannot be told from a losing write and is superseded.
/// <see cref="MovedClock"/> says whether it advanced the receiver's HLC: every change that passed
/// the skew check does, whatever became of it afterwards (applied, merged, superseded, discarded,
/// rejected by its own rule, or buffered for an unknown type, a dependency or a generation); a
/// change turned away at admission, a no-op of X-2, a stub and a change buffered for skew do not
/// (T-3, T-4, D-7). The flag is of the transaction the entry comes from. A change that passes the
/// skew check in a transaction says so in the one entry that transaction gives it, whatever became
/// of it there, a change stubbed by a purge later in the same transaction included. A change that
/// passed the skew check in an earlier transaction, and was given no entry there because it went on
/// waiting, leaves the buffer with the flag false.
/// </summary>
public sealed record DeliveredChange(ChangeRef Change, ChangeType Type)
{
    public ChangeDisposition? Disposition { get; init; }

    public BufferReason? Buffered { get; init; }

    public bool MovedClock { get; init; }
}

public enum ExchangeResult
{
    /// <summary>
    /// The handshake was completed, and nothing after it failed or was refused at a puller that still takes part. What was
    /// taken is in the report. It is the answer too where the pruned-history check stopped the puller, a restore or a seed
    /// load, in that handshake or by another exchange since, whatever was then not asked for, was dropped or got no answer:
    /// parts of a judging, changes or chunk sets. The puller says so in its step, <see cref="RestoreStep.PrunedHistory"/>,
    /// and by its alert (I-9, X-4, decision 147). A refusal that the peer gives after the handshake is still the answer.
    /// </summary>
    Completed,

    /// <summary>
    /// The link is down, either instance is stopped, the responder is in maintenance or opened
    /// isolated, the puller is opened isolated, or either has gone back (I-10). A responder that
    /// finds from the request that it has gone back stops before it serves anything and tells the
    /// puller nothing: the puller finds it out of reach in that exchange too. A puller that has gone back by
    /// the end of a pull whose handshake was completed answers this in every such pull but the one in which it was
    /// found (<see cref="GoneBack"/>), whatever that pull had completed, and where the peer refused it after the
    /// handshake. A pull whose handshake was refused, by the peer or by the puller itself for the rule version, answers
    /// that refusal, and what stops the puller afterwards comes after the pull; but a puller that had gone back before it
    /// took or made the refusal records nothing of it and answers this (I-9, I-10, decision 149). So does a
    /// restore or a seed load that has stopped at pruned history, in a pull whose handshake is answered after the
    /// stop and in every later one, which asks nothing (I-9, decision 147).
    /// </summary>
    Unreachable,

    /// <summary>
    /// The responder has deregistered the puller's site (K-4); the puller fenced itself, unless it had itself deregistered
    /// the responder by the time it recorded the refusal (decision 153).
    /// </summary>
    RefusedDeregistered,

    /// <summary>One side's rule version is below the other's minimum compatible version (P-9).</summary>
    RefusedRuleVersion,

    /// <summary>
    /// The responder never registered the puller's site, and refused the request as not registered
    /// (K-4); it refuses the read-only incarnation call the same way. Distinct from
    /// <see cref="RefusedDeregistered"/>: the puller does not fence itself. A running puller treats
    /// the responder as unreachable for this exchange and raises
    /// <see cref="AlertKind.PeerNotRegistered"/>, unless it had itself deregistered the responder by
    /// then (decision 153); a site loading a seed or restoring, and one being
    /// enabled, treats the refusal as a peer it cannot reach (I-6): to them it is no answer, and it
    /// raises no alert and ends none (K-4, decision 143).
    /// </summary>
    NotRegistered,

    /// <summary>The puller stopped mid-batch (<see cref="Pull.StopAfterApplying"/>); the batch rolled back.</summary>
    PullerStopped,

    /// <summary>
    /// The puller found in this exchange that it has gone back (I-10): the responder reported having
    /// received more of the stream the puller writes under than the puller has written, or the
    /// puller holds another change at a sequence the responder reported of a stream of the puller's
    /// site, or the responder said that it holds another change at the sequence the puller asked
    /// from. The puller stopped for good before it merged anything else the answer brought; what an
    /// earlier batch of the same exchange applied stays. It told the responder nothing. Nothing is
    /// concluded where either side has no identifier to give, or where the puller no longer holds a
    /// row at the sequence reported. This is of the exchange that found it and of no other: an answer
    /// that arrives once the puller has stopped is dropped whole, and its exchange reports
    /// <see cref="Unreachable"/>, also where the answer shows the same again (I-10, decision 146).
    /// </summary>
    GoneBack,

    /// <summary>
    /// No result of a pull, and seen only as <see cref="RestoreReport.PeerCall"/>: the call of an enabling was answered,
    /// by an instance that the site knows to be an older one of its peer, and by no other (I-6, decision 146).
    /// </summary>
    OlderInstanceAlone,
}

/// <summary>What one pass of a job did.</summary>
public sealed record JobReport(SiteJob Job)
{
    /// <summary>Retention: the purges issued, in order.</summary>
    public ValueList<EntityRef> PurgesIssued { get; init; } = ValueList<EntityRef>.Empty;

    /// <summary>Change-log pruning: the change rows removed.</summary>
    public ValueList<ChangeRef> ChangesPruned { get; init; } = ValueList<ChangeRef>.Empty;

    /// <summary>Chunk collection: the generations whose chunks were removed.</summary>
    public ValueList<EntityRef> GenerationsCollected { get; init; } = ValueList<EntityRef>.Empty;

    /// <summary>Reconciler: the vectors removed, by source and space.</summary>
    public ValueList<SourceInSpace> VectorsRemoved { get; init; } = ValueList<SourceInSpace>.Empty;

    /// <summary>Reconciler: what it queued for local embedding.</summary>
    public ValueList<SourceInSpace> QueuedForLocalEmbedding { get; init; } = ValueList<SourceInSpace>.Empty;
}

/// <summary>Where a restore or seed stands, with the instance it produced.</summary>
public sealed record RestoreReport(SiteRef Instance, RestoreStep Step)
{
    /// <summary>
    /// The incarnation adopted, once adoption is done. Of an enabling that the pruned-history check refuses, the one that the site
    /// goes on writing under. Of an instance that has gone back, the one that it wrote under when it stopped, also at a site that was
    /// never restored and at an instance that was retired before, and none where it had adopted none (I-10, K-2, decision 168).
    /// </summary>
    public IncarnationId? Incarnation { get; init; }

    /// <summary>
    /// Given where the command was refused, where an adoption was refused and the instance waits with it, where the instance
    /// learned that its incarnation is retired (I-8), and where the instance has gone back: there it is the refusal that its
    /// writes meet, <see cref="RefusalKind.NotAdopted"/> where it stopped before it adopted an incarnation, and read-only,
    /// <see cref="ReadOnlyReason.GoneBack"/>, otherwise (I-10, decision 165). None where a restore or the load of a seed has
    /// stopped at pruned history, whether a load, a completion or an enabling reports it, and none where the pruned-history check
    /// refuses an enabling, whose site stays open isolated: the step says that, and nothing is wrong with the command (K-2,
    /// decisions 165 and 168).
    /// </summary>
    public Refusal? Refusal { get; init; }

    /// <summary>
    /// What the action's call to its peer came to, where the action made one and the host says it. Null means that it is
    /// not said, and never that the peer was reached. An enabling whose peer is out of reach, one whose peer refuses it
    /// as not registered, and one that only an instance answers which the site knows to be an older one of its peer all leave
    /// the instance open isolated, with no refusal and no alert, and this says which of the three it was:
    /// <see cref="ExchangeResult.Unreachable"/>, <see cref="ExchangeResult.NotRegistered"/> (K-4, decision 143) or
    /// <see cref="ExchangeResult.OlderInstanceAlone"/> (I-6, decision 146).
    /// </summary>
    public ExchangeResult? PeerCall { get; init; }

    /// <summary>
    /// The generations whose chunk sets the load of a seed found at fault (G-8, decision 129): it loaded the row of
    /// each and stored neither its chunks nor the vectors on them. A generation for which the seed carries no chunk is
    /// not one, whatever the reason, and neither is one of which every chunk is null as a whole: it is held as a generation
    /// whose chunks the site lacks, without the vectors on them (decision 142). One whose recorded output is empty is named
    /// where the seed carries a chunk for it that is not null as a whole, since no chunk gives that hash; named or not, it is
    /// held as empty and not as one whose chunks the site lacks (decision 143). The report of <see cref="SeedSite"/> gives them, whether or not it stops before
    /// the replay; every other report, that of a restore and of a later completion, gives none.
    /// </summary>
    public ValueSet<EntityRef> ChunkSetsAtFault { get; init; } = ValueSet<EntityRef>.Empty;
}

/// <summary>
/// The steps of the restore state machine as observed. Semantics.cs says which exist in phase 0.
/// No step of its own is named for an adoption refused after a load: the report is
/// <see cref="Replaying"/> with the refusal, and completing the restore attempts the adoption
/// again (ruled in P0-11).
/// </summary>
public enum RestoreStep
{
    /// <summary>Adopted, stopped before the replay (<c>StopBeforeReplay</c>): the test drives the replay with pulls.</summary>
    Adopted,

    /// <summary>
    /// Step 3 failed: the peer no longer holds history this site needs (at the adoption, before anything was replayed). The check is made at
    /// every handshake, and the step moves when a handshake shows it, not when the restore is next completed (I-7).
    /// Where the same instance is also retired, pruned history is shown as the step, since its remedy, a seed, also
    /// answers the other; the retirement still shows as its own alert (decision 58, findings n119 and n129).
    /// </summary>
    PrunedHistory,

    /// <summary>
    /// Replaying: the high-water mark is not yet reached, or something below it is buffered; or
    /// the instance learned during its replay that its incarnation is retired, and the report
    /// carries the refusal read-only, incarnation retired (I-8). A seed short of a mark only by changes
    /// that its exporter's current incarnation holds waiting for a missing dependency too is not left
    /// here: it opens (I-7, D-10, decision 106).
    /// </summary>
    Replaying,

    /// <summary>Phase 1A: waiting for <c>account set-password</c> for each break-glass account.</summary>
    WaitingForBreakGlassPasswords,

    Open,
    OpenIsolated,
    OpenDegraded,

    /// <summary>
    /// The restore, or the load of a seed, found that its loaded rows have gone back (I-10, decision 161): the peer reported, of a stream
    /// of the restoring site, a change other than the one the loaded rows hold at that sequence, or
    /// said that it holds another change at the sequence the replay asked from. It stopped where it
    /// stood and does not open, takes part in no exchange, and completing it again answers the same;
    /// the remedy is a backup from before the instance went back, or a seed, and for a seed one exported
    /// afterwards. It shows
    /// <see cref="SiteMode.GoneBack"/> and the alert <see cref="AlertKind.GoneBack"/>. One that stopped
    /// before it adopted an incarnation refuses writes as <see cref="RefusalKind.NotAdopted"/>, as
    /// every such instance does (I-9), and reports no incarnation; one that had adopted refuses them
    /// as read-only, <see cref="ReadOnlyReason.GoneBack"/>. The report carries that refusal.
    /// </summary>
    GoneBack,
}
