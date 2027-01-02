using ChunkContent = Alexandria.Core.Storage.ChunkContent;

namespace Alexandria.Simulation;

// ---- Administration --------------------------------------------------------------------------

/// <summary>
/// Registers, enables, disables or deregisters a peer at a site (K-4). Deregistering reports how
/// many of the peer's changes this site has not received, from the head sequences the peer last
/// reported (a site cannot count changes it never heard of). Registering again a peer this site
/// deregistered is refused as <see cref="RefusalKind.Unacknowledged"/> until the request acknowledges
/// two numbers, each by itself: the entities this site has purged by retention since it deregistered
/// the peer (<see cref="Refusal.PurgedEntities"/>, <see cref="AcknowledgedPurges"/>; decision 91), and
/// the changes of this site's own streams that it has pruned and the peer never acknowledged
/// (<see cref="Refusal.PrunedChanges"/>, <see cref="AcknowledgedPrunedChanges"/>; decisions 122 and
/// 152). A number that is none is not asked for, and where both are, the request registers at once. A
/// first registration is asked nothing. A refused registration changes nothing, the peer's row
/// included. A registration that is not refused starts the peer with no report: what its current
/// incarnation reported last is gone until it reports again. What an older instance of the peer said of
/// the stream it writes under stays. No registration lifts the fence of a refusal as deregistered; a
/// registration again finds none, since such a refusal records nothing where the peer is deregistered
/// (K-4, decision 153).
/// Logs: an administrative audit event (<see cref="AuditActions.PeerChanged"/>).
/// </summary>
public sealed record ConfigurePeer(SiteRef Site, EntityRef Actor, SiteRef Peer, PeerAction Action)
    : SiteWrite<PeerResult>(Site, Actor)
{
    /// <summary>
    /// The number of entities purged here by retention since the peer was deregistered that the
    /// operator acknowledges in registering it again (K-4): the number a refusal gave. Null
    /// acknowledges nothing. Read only by <see cref="PeerAction.Register"/>; the other actions
    /// ignore it. The number is counted when the request is judged: a request that acknowledges
    /// any other number, higher or lower, is refused again with the number counted then, so an
    /// acknowledgement given before a further purge does not cover it (decision 94).
    /// </summary>
    public long? AcknowledgedPurges { get; init; }

    /// <summary>
    /// The number of changes that the peer may lack and this site no longer holds, which the operator
    /// acknowledges in registering the peer again (K-4, decisions 122 and 152): the number a refusal gave
    /// (<see cref="Refusal.PrunedChanges"/>). It counts, over all streams of this site, the retired ones
    /// included, the changes that lie at or below the stream's log start (K-1) and above what the peer last
    /// acknowledged of that stream. The peer's own streams are no part of it. The acknowledgement is taken
    /// as the peer's row gives it, whichever incarnation of this site recorded it. A stream of which none
    /// counts is counted from its first change: one that the peer never acknowledged, and every stream
    /// where the instance of the peer that gave the acknowledgement is no longer the peer's current one as
    /// this site knows it, or where this site holds no row of the peer's site and so knows none to be
    /// current. Null acknowledges nothing. As with <see cref="AcknowledgedPurges"/>, only
    /// <see cref="PeerAction.Register"/> reads it, the number is counted when the request is judged, and any
    /// other number, higher or lower, is refused.
    /// </summary>
    public long? AcknowledgedPrunedChanges { get; init; }
}

public enum PeerAction
{
    Register,
    Enable,
    Disable,
    Deregister,
}

public sealed record PeerResult(long UnreceivedChanges);

/// <summary>
/// The <c>accept-skew</c> override for a deferred origin, run at the deferring site (T-6). It
/// passes the origin's changes deferred for skew through the skew check unaltered, and does
/// nothing else: their judgement continues in the order of D-7, so one of an unknown type then
/// waits as unknown and one whose dependencies are absent waits for them. It has two stages (T-6, decision 139).
/// One transaction raises the site's HLC over every one of those changes and writes the audit event, stamped after
/// them; the override is refused there or not at all. The changes are then judged, each purge among them in a
/// transaction of its own (X-4). Where the store fails in a part of that judging the write is committed all the same, and
/// <see cref="WriteOutcome{T}.StillDeferred"/> says how many are deferred still; the site's next pull passes them, or
/// the override run again. It is not a standing exemption for the origin: a later change
/// of that origin more than the bound past the site's reference time is deferred again (T-4, T-6).
/// A restore or a seed load that has stopped at pruned history refuses it as read-only for maintenance: it is not
/// replaying, and no exchange would come to judge what the override leaves (T-6, I-9, decision 146).
/// Logs: an administrative audit event (<see cref="AuditActions.SkewAccepted"/>).
/// </summary>
public sealed record AcceptSkew(SiteRef Site, EntityRef Actor, SiteRef Origin) : SiteWrite<Done>(Site, Actor);

/// <summary>
/// Runs one pass of a site's background job now, to completion, through the product's job code.
/// Jobs never run on their own in the simulation. An instance that has adopted no incarnation runs
/// no job: the action does nothing there, whatever the job, and its outcome is that of a job that
/// found nothing.
/// Logs, for retention: per purge issued, the purge and an administrative audit event
/// (<see cref="AuditActions.RetentionPurge"/>), each purge in a transaction of its own (X-4).
/// The other jobs log nothing replicated.
/// </summary>
public sealed record RunJob(SiteRef Site, SiteJob Job) : SimulationAction<JobReport>;

public enum SiteJob
{
    /// <summary>
    /// Issues the purges X-3 allows, looking again after each: deleted pages, then deleted documents, then deleted projects, each kind in ascending order of identifier, and
    /// a project as X-4 says (decision 78).
    /// </summary>
    Retention,

    /// <summary>Prunes change rows K-1 allows.</summary>
    ChangeLogPruning,

    /// <summary>
    /// Removes the chunks of generations G-6 no longer keeps, and the vectors on them. Lexical activity is over a current source, live or not (P-8): the delete of a page, a
    /// document or a project ends a current source's full-text entries and its vectors (G-5), not its chunks, which are kept while the site holds the source. Collection takes the
    /// chunks of a generation whose source is not current (a superseded revision, or an attachment deleted by its own registers or with its page, P-7) or that lost to another
    /// generation of its source, once the minimum age has passed and no citation held here references it; never those of the lexically active generation of a current source
    /// (decision 55). An attachment current again when its page is restored gets its chunks back by G-8.
    /// </summary>
    ChunkCollection,

    /// <summary>Removes vectors of sources no longer embeddable and decides what is due for local embedding (G-5, G-7).</summary>
    EmbeddingReconciler,
}

/// <summary>
/// Replaces the build an instance runs, as an upgrade or a downgrade does: its rule versions, the
/// change types it does not know and its removal versions (P-9, D-9). A build whose rule version is
/// not the one the stored projections were computed under, raised or lowered, runs the product's
/// re-projection procedure: a transaction the site commits, which stores the running-time counter
/// (K-2, decision 76). From then on the last pull from each peer counts no more for retention, until the next has
/// completed: the peer is not current (<see cref="PeerView.IsCurrent"/>), while when that pull was and what it reported
/// stay (X-3, P-9, decision 163). A change of build that leaves that rule version as it is takes nothing back, carries no
/// re-projection, commits nothing and stores nothing; it is not a stop of the service. The peer learns of it only at the next exchange (ruling N9),
/// and the buffer is not re-judged now: buffered changes are judged again only within an exchange
/// in which the site pulls (T-4, decision 164), or by <see cref="AcceptSkew"/>.
/// A change of build judges nothing (D-9, decision 74): what a waiting
/// change is shown as waiting for, its missing dependencies, its alerts and what it does to the
/// watermark stay as they were until it is next judged (at the arrival of what it waits for, at the
/// start of a pull of the site's own, or by the override), under the build the site runs then. A purge acts on a
/// waiting change in the purge's own transaction, under the build the site runs then: if that build
/// reads the change, the change is given the form that purge gives; if not, the purge leaves it as it
/// is, and is made up for neither by a change of build nor by a later purge of another entity, only
/// when the change is next judged under a build that reads it, which gives it the form of the whole
/// purge set. A build is set for a site: an instance restored or seeded for that
/// site runs the build last set for it (ruling of P0-17, finding 78). Where its backup or its seed was made under another rule
/// version, the load re-projects no later than its adoption, so that a later change of build is compared with the version
/// of that build (P-9, decision 163).
/// </summary>
public sealed record SetBuild(SiteRef Site, SiteBuild Build) : SimulationAction<Done>;

// ---- Clocks ----------------------------------------------------------------------------------

/// <summary>
/// Moves one instance's clocks, or every instance's, running or stopped, when
/// <paramref name="Site"/> is null. A step that starts the service
/// (<see cref="ClockStep.RestartService"/>, <see cref="ClockStep.Reboot"/>) starts a stopped
/// instance only when it names it: on every instance it restarts only the instances that were
/// running, and a stopped or replaced instance stays down.
/// </summary>
public sealed record ChangeClock(SiteRef? Site, ClockStep Step) : SimulationAction<Done>;

/// <summary>
/// A step of an instance's clocks. Each instance runs on a machine of its own with four clocks: the
/// wall clock, the two monotonic readings of the current boot (including suspend, and awake time),
/// and the running-time counter of K-2, which advances with the awake reading only while the
/// service runs (ruling Q6). Each step says which move. A stopped instance's machine stays on.
/// </summary>
public abstract record ClockStep
{
    private ClockStep()
    {
    }

    /// <summary>
    /// Time passes: the wall clock and both monotonic readings advance; the running-time counter
    /// advances too if the service is running, and not if the instance is stopped.
    /// </summary>
    public sealed record Elapse(TimeSpan Duration) : ClockStep;

    /// <summary>The wall clock alone jumps, forward or backward (T-5).</summary>
    public sealed record JumpWallClock(TimeSpan Offset) : ClockStep;

    /// <summary>The wall clock alone is set to a value.</summary>
    public sealed record SetWallClock(DateTimeOffset Value) : ClockStep;

    /// <summary>
    /// The machine is suspended for the duration: the wall clock and the suspend-counting reading
    /// advance; the awake reading and the running-time counter do not (ruling Q6).
    /// </summary>
    public sealed record Suspend(TimeSpan Duration) : ClockStep;

    /// <summary>
    /// The service stops for the downtime and starts within the same boot: the wall clock and both
    /// monotonic readings advance by the downtime, running time does not, and the evidence stored
    /// beside the last HLC survives (T-5). A step naming a stopped instance starts it; a step on
    /// every instance restarts only those that were running, and a stopped one stays down.
    /// </summary>
    public sealed record RestartService(TimeSpan Downtime) : ClockStep;

    /// <summary>
    /// The machine reboots: a new boot whose monotonic readings start at zero, the running-time
    /// counter unchanged, and the wall clock back <paramref name="Downtime"/> later plus
    /// <see cref="WallClockError"/>. The service starts again if it was running; a step naming a
    /// stopped instance starts it, and a step on every instance leaves a stopped one down. The
    /// elapsed-time evidence is gone, so T-5 judges the new time against the last HLC: no further
    /// ahead than the skew bound, the bound included, it is accepted at once (ruling N8). Further
    /// ahead, it awaits corroboration and writes are refused meanwhile. While it waits, the site
    /// looks at the operating system's flag (<paramref name="OperatingSystemSynchronised"/>, then
    /// as <see cref="SetOperatingSystemSynchronised"/> sets it) when it starts and at every write,
    /// and at its peer's clock at every exchange, whether it pulls or answers; a site with no peer
    /// accepts the time with an audit event. A received change applied while the time waits moves
    /// the HLC but is no corroboration of this site's clock. Once a time is accepted, the flag is
    /// not read again until the next reboot, and the guard measures from the accepted time. The
    /// guard is judged at each write and is not latched: a write that finds the clock put right is
    /// accepted.
    /// </summary>
    public sealed record Reboot(TimeSpan Downtime, bool OperatingSystemSynchronised) : ClockStep
    {
        public TimeSpan WallClockError { get; init; }
    }

    /// <summary>
    /// The operating system's synchronised flag changes. The site reads it only while a time awaits
    /// corroboration after a reboot, at every write (T-5): set then, the next write is accepted and
    /// corroborates. Once a time is accepted, a change of the flag does nothing until the next
    /// reboot; it is no corroboration for T-8 (rulings Q5, D2).
    /// </summary>
    public sealed record SetOperatingSystemSynchronised(bool IsSynchronised) : ClockStep;
}

// ---- Network and delivery --------------------------------------------------------------------

/// <summary>Brings the link between two instances up or down (partition and heal).</summary>
public sealed record SetLink(SiteRef A, SiteRef B, bool IsUp) : SimulationAction<Done>
{
    public static SetLink Partition(SiteRef a, SiteRef b) => new(a, b, false);

    public static SetLink Heal(SiteRef a, SiteRef b) => new(a, b, true);
}

/// <summary>
/// One pull exchange between two instances, through the product's puller and responder procedures
/// (see Semantics.cs). The request carries the puller's applied watermarks as its acknowledgement,
/// the puller's wall clock, the incarnation it writes under, and every incarnation it knows, of every
/// site: the current one with its adoption HLC and the retired ones with their fences, which the
/// responder merges as any incarnation update (I-5, decision 160); a stale responder that finds its own
/// current incarnation retired there fences itself before it answers (I-8). The answer: the handshake
/// (protocol and rule versions, the responder's wall clock, every incarnation it knows in the same way,
/// and the heads of the streams), then
/// the selected changes applied in batches, then the generation chunk sets the puller asks for
/// under G-8. Each side sees the other's wall clock, so either side's time that awaits
/// corroboration may be corroborated by the exchange (T-5). The puller's buffer is judged again
/// in every pull that is answered; the responder judges nothing in its own, and nor does a puller that is refused or
/// that refuses the peer's rule version (T-4, decision 164).
/// Changes of one origin incarnation are always applied in sequence order (T-1,
/// D-7): naming a change delivers whatever of its stream precedes it first. The order across
/// streams is the test's to choose. Each change is judged in the order of ruling N1.
/// Whatever either side reports of how far it has received a stream gives the identifier of the
/// change received there, and a request for a stream's changes names the change the puller holds
/// where it asks from (I-10). Each side compares what it is told of the streams of its own site with
/// its own log, before anything else the exchange brings is merged: a puller that finds it has gone
/// back stops for good and the exchange ends <see cref="ExchangeResult.GoneBack"/>; a responder that
/// finds it has gone back stops for good before it serves anything, and the puller finds it out of
/// reach; a responder that finds a stream of the puller's site has gone back serves nothing of it and
/// says so, and the puller, told so, has gone back. Of a stream of its own site that it does not write
/// under, an instance is told so only by the peer's current incarnation; told so by an older one, it
/// goes on and raises <see cref="AlertKind.StreamParted"/>. It asks an older instance of the peer for
/// nothing of such a stream until the peer's current incarnation has reported to it since its load, or
/// since it registered the peer again if that is later (K-4, decision 122), nor while it has received
/// less of the stream than that incarnation last reported (I-10). The comparison reads every stream of
/// its own site that the other reports, whether or not the other knows the incarnation (decision 154).
/// At a side that holds no <c>Site</c> row of the other's site no answer is credited to the other's
/// current incarnation before the transaction that applies that row (K-1; Semantics.cs, "A site without
/// its peer's row").
/// Where the puller has stopped by the time a pull ends whose handshake was completed, the pull answers by that (I-9,
/// decision 147). Whether it has gone back is asked first: the pull in which that was found answers
/// <see cref="ExchangeResult.GoneBack"/>, and any other <see cref="ExchangeResult.Unreachable"/>. At a restore or a seed load
/// that the pruned-history check has stopped, the pull answers <see cref="ExchangeResult.Completed"/>, whatever it did not
/// ask for or did not get, or the refusal that the peer gave it; the next pull finds the peer out of reach. A narrower
/// selection answers by the same table, a handshake alone included.
/// </summary>
public sealed record Pull(SiteRef Puller, SiteRef Responder, PullSelection Selection) : SimulationAction<DeliveryReport>
{
    /// <summary>The batch limit of the pull; null is the product's default.</summary>
    public int? BatchSize { get; init; }

    /// <summary>Each batch is delivered and applied a second time, as after a lost acknowledgement (D-7).</summary>
    public bool DeliverTwice { get; init; }

    /// <summary>
    /// The puller's instance stops after applying this many changes of a batch, before the
    /// transaction that applied the last of them commits, as a crash does. Each purge of a batch is a
    /// transaction of its own (X-4): what the batch applied before a purge is committed before it,
    /// and the purge alone after it. So the batch rolls back to the last purge's boundary, not to
    /// its start (decision 59). <see cref="StartInstance"/> brings the instance back.
    /// </summary>
    public int? StopAfterApplying { get; init; }

    public static Pull Everything(SiteRef puller, SiteRef responder) => new(puller, responder, new PullSelection.Everything());
}

/// <summary>
/// What a pull takes. <see cref="Everything"/> is what the product's puller selects: every stream the
/// responder holds, whoever its origin, each to its head, or to its fence for a retired incarnation
/// (I-7, ruling Q2). It takes the streams the responder reports in ascending order of site identifier,
/// then of incarnation identifier, compared as bytes, each to its extent, batch by batch; a restore's
/// replay takes them in the same order, since what a change finds when it joins depends on it
/// (decision 58, findings c60 and n107). The other selections narrow that and never widen it.
/// </summary>
public abstract record PullSelection
{
    private PullSelection()
    {
    }

    public sealed record Everything : PullSelection;

    /// <summary>
    /// The handshake only: incarnations, fences, clocks, versions and acknowledgements, no changes.
    /// It is an exchange all the same: the puller's buffer is judged again (T-4), and either side's time may
    /// be corroborated (T-5).
    /// </summary>
    public sealed record HandshakeOnly : PullSelection;

    /// <summary>The change's stream up to and including it.</summary>
    public sealed record Through(ChangeRef Change) : PullSelection;

    /// <summary>Each named change in turn, each with whatever of its stream precedes it.</summary>
    public sealed record InOrder(ValueList<ChangeRef> Changes) : PullSelection;

    /// <summary>The next <paramref name="Count"/> changes of one stream: one batch.</summary>
    public sealed record Batch(OriginStream Stream, int Count) : PullSelection;

    /// <summary>Everything, with the streams interleaved in an order drawn from the seed.</summary>
    public sealed record RandomOrder(ulong Seed) : PullSelection;
}

/// <summary>
/// Rounds of pulls until quiet. In each round, for every ordered pair (X, Y) of open instances of
/// different sites (running, and neither in maintenance nor opened isolated nor gone back) whose link is up and
/// where X's site has Y's site registered as an enabled peer, X pulls
/// <see cref="PullSelection.Everything"/> from Y; pairs are taken in order of site name, then
/// instance number, puller first. It stops after a round in which no exchange brought a change, a
/// fence or an incarnation, or after <see cref="MaxRounds"/>. Refusals happen as in <see cref="Pull"/>.
/// Buffered changes that cannot apply stay buffered. An instance in maintenance is never a puller
/// here; its replay is driven by explicit pulls.
/// </summary>
public sealed record Settle : SimulationAction<ValueList<DeliveryReport>>
{
    public int MaxRounds { get; init; } = 100;
}

/// <summary>
/// Delivers to an instance a change that no correct stream would carry, built from an existing
/// change: a faulty or hostile peer. It is admitted and judged like any received change but does not
/// move a cursor. Its coordinates lie beyond any its origin will reach, so they never collide with a
/// genuine change; on the stream of a retired incarnation they are above the fence and are rejected
/// at admission (I-2) before D-7 is consulted, so a test of D-7 or R-5 forges on a current stream.
/// Every rejection is reported (<see cref="AlertKind.ChangeRejected"/>), whichever rule made it.
/// </summary>
public sealed record DeliverForged(SiteRef Receiver, ChangeRef Original, Forgery Forgery) : SimulationAction<DeliveryReport>;

/// <summary>
/// Puts a forged change into a stream: the row that <paramref name="Site"/>'s log holds of
/// <paramref name="Change"/>, of its own stream or of another's, is given the content of
/// <paramref name="Original"/> as <paramref name="Forgery"/> alters it, as a faulty build of that instance would
/// have logged it. The change keeps its identifier, its coordinates, its HLC and its creation time, so its
/// <see cref="ChangeRef"/> goes on naming it, and it keeps its place, its form and what the instance recorded of
/// it. Everything else (type, entity, purge scope, operation, payload, dependencies, blobs, graph fields, actor)
/// is the forged change's. Nothing else at the instance changes: no row, no cursor, no clock, and nothing there
/// judges it. Whoever pulls the stream from the instance is served the forged change at its place and judges it as
/// any other, and from then on its log holds it and its cursor has passed it.
/// Any forgery may be named that alters what a change says; <see cref="Forgery.OtherCoordinates"/> is then the
/// original's content as it stands. The two that are about coordinates or clocks alone,
/// <see cref="Forgery.ReusedCoordinates"/> and <see cref="Forgery.MaximalCounter"/>, are not defined here. The
/// change is one the instance holds whole, and no purge, stub or change in its buffer.
/// </summary>
public sealed record ForgeInLog(SiteRef Site, ChangeRef Change, ChangeRef Original, Forgery Forgery) : SimulationAction<Done>;

/// <summary>
/// Puts other chunks into the rows an instance holds of a generation, as a faulty store or an earlier faulty build
/// would have them: as many as it holds, each at its ordinal, under the same identifiers. The generation's row, its
/// recorded hash, the vectors on the chunks and everything else stay. A null may stand here where the store can hold one,
/// inside a chunk's location or its heading trail, which are kept as JSON (C-170), and nowhere else. What the
/// instance goes on to do with such rows is not defined, but for a backup of them and its restore.
/// </summary>
public sealed record ForgeHeldChunks(SiteRef Site, EntityRef Generation, ValueList<ChunkContent> Chunks) : SimulationAction<Done>;

/// <summary>
/// Makes an instance a faulty peer for one generation: from now on it answers every request for the generation's
/// chunk set (G-8) with these chunks, whatever it holds and without judging them, as if they were what it holds
/// under the recorded hash. A member of a chunk that must have a value may be null, and so may a whole chunk. Its
/// own rows, and all else it serves, stay as they are.
/// </summary>
public sealed record ForgeServedChunks(SiteRef Site, EntityRef Generation, ValueList<ChunkContent> Chunks) : SimulationAction<Done>;

public abstract record Forgery
{
    private Forgery()
    {
    }

    // Every forged change is given coordinates of its own: no two forgeries, and no forgery and real
    // change, share coordinates, unless the forgery's kind is one that reuses coordinates on purpose
    // (ruling of P0-17, finding 56).

    /// <summary>
    /// A new change identifier, the same row and content, at the original's coordinates: the failure
    /// I-9 prevents. Rejected at admission as coordinates reused where the receiver's log holds the
    /// original; skipped as replayed where it does not (ruling Q1). Defined only where the receiver has
    /// received the stream through the original (decision 95): tests and generators forge it nowhere else.
    /// </summary>
    public sealed record ReusedCoordinates : Forgery;

    /// <summary>
    /// A new change identifier creating the same row again, at coordinates of the original's stream
    /// that its origin will never reach: for a random-identifier row a fault (D-7 case 3); for a
    /// derived-identifier row an independent creation, resolved by its row's rule (D-7 case 2).
    /// </summary>
    public sealed record OtherCoordinates : Forgery;

    /// <summary>
    /// A new change identifier, at coordinates of the original's stream that its origin will never
    /// reach, writing other content to the row the original created by an operation that is not a
    /// creation: for a row of user history, a second write (R-5). D-7 judges creations only. It is
    /// defined for a creation of a row of user history, a creation held as a stub included, which gives
    /// an update all the same (decision 55, finding 127); tests and generators forge it from nothing
    /// else (not from a purge or any other change); what a site does with such an input is outside the
    /// contract.
    /// </summary>
    public sealed record SecondWrite : Forgery;

    /// <summary>
    /// The same change under a new identifier, at coordinates its origin will never reach, also
    /// depending on an entity that will never arrive: the shape lost history takes (D-10). It keeps
    /// the original's HLC, so the skew check judges it as it would the original.
    /// </summary>
    public sealed record ExtraDependency(EntityRef Dependency) : Forgery;

    /// <summary>
    /// The same change under a new identifier, at coordinates its origin will never reach, with the
    /// original's HLC but its logical counter at the largest value it can hold: what a faulty or hostile
    /// peer may send (T-3, T-5; ruling of P0-17, round ten).
    /// </summary>
    public sealed record MaximalCounter : Forgery;

    // The forgeries below alter what a publication or an embedding set says (decisions 125, 127, 131 and 136). What
    // each of the two gives of itself is the table of the data model, "What a publication and an embedding set give of
    // themselves"; the names here are the table's, whatever a side's own payload calls them. Each forgery is
    // the same change but for what it names. Delivered by DeliverForged it has a new identifier, coordinates of the
    // original's stream that its origin will never reach, and the original's HLC, as OtherCoordinates has.

    /// <summary>
    /// A publication that carries these chunks and this output hash, whether or not the one is the hash of the
    /// other: a wrong hash (G-3; <see cref="RejectionReason.WrongOutputHash"/>), or, under the hash its chunks do
    /// give, a chunk without its form (<see cref="RejectionReason.MalformedChunk"/>) or a text that R-9 refuses
    /// (<see cref="RejectionReason.Fault"/>, decision 140). A chunk's text,
    /// heading trail, location, end or block may be null, and so may a whole chunk: a null where a value must be
    /// (D-9). Defined for a publication.
    /// </summary>
    public sealed record Publication(ValueList<ChunkContent> Chunks, ContentHash OutputHash) : Forgery;

    /// <summary>
    /// A null for one value that must be there (D-9). <paramref name="Value"/> is the data model's name for it on
    /// <c>DerivationGeneration</c>: <c>Source</c>, <c>SourceRoot</c> (the page or document the source belongs to) or
    /// <c>OutputHash</c>. Defined for a publication and for an embedding set, which gives all three as well.
    /// </summary>
    public sealed record NullValue(string Value) : Forgery;

    /// <summary>The payload has one member more, of this name, that no build the contract knows of knows (D-9). Defined for any change with a payload.</summary>
    public sealed record UnknownMember(string Name) : Forgery;

    /// <summary>The change names this purge scope in place of its own (X-9). Its payload is as it was.</summary>
    public sealed record OtherScope(PurgeScope Scope) : Forgery;

    /// <summary>
    /// The change gives <paramref name="Root"/> as the page or document its source belongs to, and names it in its purge
    /// scope where it named the right one, so that it does not contradict itself: only the source's row shows that it is
    /// wrong (decision 136). The rest is as it was. Defined for a publication and for an embedding set.
    /// </summary>
    public sealed record OtherSourceRoot(EntityRef Root) : Forgery;

    /// <summary>
    /// The change is about this identifier: a publication's generation, or an embedding set's own. What stands beside
    /// it, from which the identifier ought to follow (G-1, N-2), is as it was; for a set, that includes the generation
    /// it names. Defined for a publication and for an embedding set.
    /// </summary>
    public sealed record OtherIdentifier(EntityId Identifier) : Forgery;

    /// <summary>
    /// An embedding set that names this generation, and has the identifier <paramref name="SetIdentifier"/>, while the
    /// source, the versions and the configuration beside them are as they were, and so give another generation.
    /// <paramref name="SetIdentifier"/> is that of a set of <paramref name="Generation"/> in the same space, so that
    /// the one thing wrong is the generation. Defined for an embedding set.
    /// </summary>
    public sealed record OtherGeneration(EntityRef Generation, EntityId SetIdentifier) : Forgery;
}

// ---- Backup, restore, seed, instances --------------------------------------------------------

/// <summary>Takes a backup of an instance: its database with the change log, counters, cursors and log starts.</summary>
public sealed record TakeBackup(SiteRef Site) : SimulationAction<BackupRef>;

/// <summary>
/// Puts the database of the instance a backup was taken of (<see cref="BackupRef.Site"/>) back, in
/// place, to the state the backup holds, without the restore procedure: a virtual machine reverted,
/// a file copied back, a server that lost its last commits (I-10). It is no restore. The instance is
/// the same one, with its links, its machine and its build; nothing is adopted, so it goes on under
/// the incarnation the backup holds, and it gives the sequences after the backup's head to whatever
/// it writes next. A running instance is stopped first, as a crash stops it; its database is then
/// overwritten with the backup's copy, and its service is started again within the same boot, as
/// <see cref="StartInstance"/> starts it, a stopped instance too. The machine's clocks are not
/// moved: the wall clock, the boot and both monotonic readings go on from where they are. What the
/// database stored goes back with it: the last HLC and the evidence stored beside it (T-5), the
/// running-time counter as last stored (K-2), the cursors, the log starts (K-1), the peers and their reports. Where
/// those projections were computed under another rule version than that of the instance's build, the start computes them
/// anew, and the last pull from each peer counts no more (X-3, P-9, decision 163). The backup
/// is kept, and can be put back again or restored. No race on PostgreSQL has it as an action, as
/// none has <see cref="TakeBackup"/>: a copy there needs its source free of sessions.
/// The earlier state is named by the backup artefact because a backup is the engine's copy of the
/// database as it then was, made by the provider on SQLite and on PostgreSQL alike, and noted by
/// whatever counts what each artefact holds; no second kind of artefact is needed.
/// </summary>
public sealed record PutBack(BackupRef Backup) : SimulationAction<Done>;

/// <summary>
/// Restores a backup into a new instance of the backed-up site (see Semantics.cs for the steps that
/// exist in phase 0). It loads the backup, adopts a fresh incarnation through the product's
/// adoption procedure (merging the peer's HLCs first if it is reachable, I-6; a peer that refuses
/// the call as not registered is one it cannot reach, K-4). On the peer's answer it asks first whether its loaded rows have
/// gone back (I-10), then with <see cref="Rejoin"/> makes the pruned-history check (I-7), and only then judges the clock and the
/// counter for the adoption (T-5, decision 165). Then, unless
/// <see cref="StopBeforeReplay"/>: isolated, opens isolated; with <see cref="Rejoin"/>,
/// replays by pulling from the peer to the high-water mark captured then,
/// and opens, or opens degraded if the peer is unreachable and <see cref="OpenDegradedIfUnreachable"/>.
/// The new instance is judged by T-5 at its adoption, as after a reboot, against the last HLC the
/// backup holds: a time beyond the skew bound is accepted on the operating system's flag or on the
/// peer's clock in the incarnation answer, a site with no peer accepts it with an audit event, and
/// otherwise the adoption is refused as uncorroborated. A restore that finds its loaded rows have
/// gone back (I-10), from what the peer reports of a stream of its own site or from the peer saying
/// it holds another change where the replay asks from, stops where it stands and does not open: it
/// reports <see cref="RestoreStep.GoneBack"/>, and so does every later completion of it. With
/// <see cref="Rejoin"/> and no row for the peer in the loaded rows, the restore registers the peer it
/// was pointed at: in its adoption, or at the peer's first answer at which the site may write (K-4).
/// Without it the restore waits for that peer all the same from its load on, while it is open
/// isolated too: until <see cref="EnableReplication"/> registers the peer it is not a site with no
/// peer, for its clock (T-5) as for its retention (K-4, decision 98). With <see cref="Rejoin"/> it
/// opens only after the peer's current incarnation, as the instance knows it (and so only where it
/// holds the peer's row, I-5), has reported to it since the load, in the answer to the incarnation
/// call or in an exchange: a restore whose loaded rows hold no row of the peer needs one exchange more
/// after that row has arrived. While only an instance it knows to be an older one of the peer answers,
/// the peer is out of reach: the restore opens degraded on the acknowledgement, or waits at
/// <see cref="RestoreStep.Replaying"/> (I-6, I-10). Such an instance, judged as if what it answers were merged, gives
/// the restore no mark, in the adoption or later, so the mark is pending after its answer, which does all else that an
/// answer does; and what it has pruned stops no restore, of whatever stream (I-6, I-7, decision 146).
/// A restore that holds no row yet of the peer's site knows an older instance too, by what it was told: by the reports the
/// site has kept and that instance's answer, merged in their order. It knows it for two things alone, that what it has pruned
/// does not stop the restore and that the peer is out of reach. For all else it knows no incarnation of the peer: the older
/// instance's answer still gives it the mark, and no report counts as the current one's, so the last answer decides whether
/// the peer is out of reach, with one exception at a completion (<see cref="CompleteRestore"/>). Where nothing it was told shows a newer instance, what the one that answers has pruned stops it
/// (I-6, I-7, K-1, decision 148). Nor does such a restore lower its mark, whoever answers, until it holds the row and the
/// peer's current incarnation reports again (K-1). With <see cref="Rejoin"/> and loaded rows that hold the peer deregistered,
/// the restore asks the peer nothing, is left with no peer, and opens, not degraded, over whatever waits in its buffer; what
/// waits there for a missing dependency it reports as <see cref="AlertKind.LostHistory"/> from its opening (K-4, I-7, D-10,
/// decision 157).
/// </summary>
public sealed record RestoreBackup(BackupRef Backup) : SimulationAction<RestoreReport>
{
    public bool Rejoin { get; init; }

    /// <summary>Phase 1A: skip the reset of site-local credentials.</summary>
    public bool KeepSiteCredentials { get; init; }

    /// <summary>
    /// Stop after adoption and, with <see cref="Rejoin"/>, after the pruned-history check, before the
    /// replay: the high-water mark is captured before the action returns, unless the peer is out of
    /// reach or answers by an instance that the site knows to be an older one of it alone (I-6), the instance is in
    /// maintenance, the test replays with explicit pulls in the order it chooses, and
    /// <see cref="CompleteRestore"/> opens it.
    /// </summary>
    public bool StopBeforeReplay { get; init; }

    /// <summary>
    /// The earlier instance is stopped first and the new one takes its links. Without it the earlier
    /// instance keeps running (a stale instance, I-8), and the new one takes the links that the
    /// instance the backup was taken from (<see cref="BackupRef.Site"/>) has at that moment.
    /// </summary>
    public bool ReplaceInstance { get; init; } = true;

    /// <summary>
    /// With <see cref="Rejoin"/> and the peer unreachable: the operator's acknowledgement to open degraded. It counts only
    /// with <see cref="Rejoin"/>. Given without, it counts for nothing, also after an <see cref="EnableReplication"/>: the site
    /// then replays until the peer's current incarnation answers (I-6, decision 148).
    /// </summary>
    public bool OpenDegradedIfUnreachable { get; init; }

    /// <summary>
    /// The wall-clock offset, from world time, of the machine the new instance runs on. Null keeps the
    /// replaced instance's clocks (same machine) or, without replacement, uses world time.
    /// </summary>
    public TimeSpan? WallClockOffset { get; init; }
}

/// <summary>
/// <c>replication enable</c> after an isolated restore: the read-only incarnation call; on its answer the
/// comparison that shows whether the instance has gone back (I-10), then the pruned-history check (I-7), then a fresh
/// adoption if the peer holds a higher incarnation of this site (I-6), which alone judges the clock and the counter (decision
/// 165); then the replay and opening as <see cref="RestoreBackup"/> does, or a stop before the replay. A refused
/// enable changes nothing but for the record of a stop: refused for pruned history, the instance stays opened
/// isolated and the alert says why (dispute 3; ruling of P0-17, finding 69), its report gives
/// <see cref="RestoreStep.PrunedHistory"/> with the incarnation that the site goes on writing under and no refusal, and nothing of what
/// the peer reported in that answer is kept (K-2, I-10, decision 168); and refused because it has gone
/// back, it stops, as below. That record stores the running-time counter, each time an enabling is refused so;
/// one refused for anything else, or that cannot reach its peer, records and stores nothing (T-5, K-2, decision
/// 140), but for a refusal as deregistered: that fences the instance at once, open as it is, with the alert, and stores
/// the counter; it is recorded also where another enabling has meanwhile taken the instance out of open isolated (K-4,
/// decision 162). The fence refuses no enabling. One that is answered ends that alert, and that of a refusal as not
/// registered where the peer's current incarnation answers, and leaves the fence until an exchange completes: where it
/// enables the instance, where it is refused at pruned history, after which the instance may be enabled again, and where
/// it finds that the instance has gone back. An answer that only an instance gives which the site knows to be an older one
/// of its peer, judged as if what it says were merged, is excepted: unless it shows that the instance has gone back, it is
/// no answer to an enabling. The enabling then does as one that cannot reach its peer: it records and stores nothing, takes in
/// nothing of the answer, ends no alert and registers nothing, and the instance stays open isolated;
/// <see cref="RestoreReport.PeerCall"/> says that this is why (I-6, K-4, decision 146). One refused at its
/// fresh adoption keeps both alert and fence (K-4, I-9, decision 142). One that the peer refuses as not registered is as one that cannot reach its peer: it records and stores
/// nothing, raises no alert and ends none, and the instance stays as it was, open isolated;
/// <see cref="RestoreReport.PeerCall"/> says which it was (K-4, decision 143). An enable refused at its fresh adoption reports the
/// step the instance stays at, <c>OpenIsolated</c>, with the refusal and the incarnation the instance
/// keeps. It registers the peer, as a restore that rejoins does, where the instance holds no row for it
/// (K-4, decision 95), and only where it enables the instance: one that is refused, for whatever reason, registers nothing, and
/// the instance waits on for the registration as it did from its load on, purging and pruning nothing by retention (K-4,
/// decision 145). Where it enables an instance that a refusal as deregistered has fenced and adopts nothing afresh, the
/// exchange that lifts the fence registers the peer, in the transaction that lifts it (K-4, decision 146).
/// An instance that has gone back, isolated or not, answers an enabling for that,
/// before any other reason: <see cref="RestoreStep.GoneBack"/> with the refusal its writes meet. One whose restore or seed load
/// has stopped at pruned history, and which is not open isolated, answers as a completion there does:
/// <see cref="RestoreStep.PrunedHistory"/>, with the incarnation where one was adopted and no refusal. At any other that is not
/// open isolated the enabling is refused as invalid. In all three it asks the peer nothing, and records and stores nothing
/// (K-2, decisions 164 and 165). An
/// enabling that finds it of the loaded rows stops the instance, and reports and shows the same
/// step, as a restore that rejoins does (I-10, decision 97). It opens as a restore that rejoins does,
/// only after the peer's current incarnation has reported to it (I-10, decision 98), but never degraded: an
/// acknowledgement given with the isolated load counts for nothing, and an enabling has none of its own (I-6, decision 148).
/// An enabling of an instance whose rows hold the peer deregistered asks nobody and opens as a restore with no peer does,
/// over whatever waits in the buffer (K-4, decisions 155 and 157).
/// </summary>
public sealed record EnableReplication(SiteRef Site) : SimulationAction<RestoreReport>
{
    public bool StopBeforeReplay { get; init; }
}

/// <summary>
/// Ends a restore or seed stopped before its replay: checks that the cursors reached the high-water
/// mark and nothing below it is buffered (or, at a seed, only what its exporter holds waiting for a
/// missing dependency too: I-7, decision 106; and at a restore left with no peer whatever it is: K-4, decision 157), and opens the instance; otherwise reports
/// <see cref="RestoreStep.Replaying"/> and leaves it in maintenance. A restore that has received everything up
/// to its mark, some of it waiting in the buffer, is replaying: what its peer has pruned does not stop it
/// (I-7, decision 140). An instance that learned
/// during its replay that its incarnation is retired does not open: it reports
/// <see cref="RestoreStep.Replaying"/> with the refusal read-only, incarnation retired, and
/// completing it again answers the same (I-8). Completing a restore or seed that is loaded and not
/// adopted attempts the adoption again; while it is still refused the report is
/// <see cref="RestoreStep.Replaying"/> with the refusal, as the load's was. A start of the service
/// attempts it too, as the load did, with every check an adoption makes; one refused by the
/// pruned-history check is not attempted again (T-5, decision 83). A completion whose mark is
/// pending, or whose adoption was refused, asks the peer over the instance's link. An instance that the site knows to be an
/// older one of its peer, judged as if what it answers were merged, gives a restore no mark: its answer does all else that an
/// answer does, and the mark stays pending. A mark that an instance gave before the site knew that is pending again from the
/// moment it learns it, at a restore that has not opened; where the answer to a completion shows it, that answer gives the
/// mark, unless it is from such an instance too (I-6, decision 146). The link reaches the
/// instance of the peer site that last answered a pull of this instance with any result but
/// unreachable, a refusal included; where none has answered since, it reaches the one its restore,
/// its seed or its enabling was given. The link lasts for the life of the instance, across a stop and
/// a start. Completing an instance that is open when the completion begins answers <see cref="RestoreStep.Open"/> and
/// changes nothing: it records nothing and stores nothing (K-2, decision 79). Completing one that had
/// stopped before, because it has gone back (I-10) or at pruned history (I-7), answers
/// <see cref="RestoreStep.GoneBack"/> or <see cref="RestoreStep.PrunedHistory"/> and nothing more: it asks
/// nothing of the peer, takes no mark that is pending, clears no stop though the peer could serve again, and
/// stores nothing. Any other completion of a restore that has adopted stores the running-time counter, the one
/// at which the restore stops included (K-2, decision 140).
/// Where the peer refuses the call as deregistered, the completion records the fence and the alert of that refusal,
/// which takes the place of the alert of a refusal as not registered, stores the counter, leaves the mark pending, and
/// answers as one whose peer is out of reach: <see cref="RestoreStep.Replaying"/> with no refusal, or
/// <see cref="RestoreStep.OpenDegraded"/> where the operator acknowledged that at the load. Any answer to the call ends
/// the alert and leaves the fence, whatever becomes of the restore: only an exchange that completes lifts it, so an
/// instance may open under it. An instance in maintenance shows no alert of it. A completion of a restore
/// that had stopped asks nothing, and so records neither; one of a restore that learned in its replay that its
/// incarnation is retired still asks while its mark is pending (K-4, decision 142). What the peer answers the call is
/// recorded also where the instance then adopts nothing, at the load and at each later attempt, so a backup of the
/// instance holds it. A refusal as not registered is no answer: it raises no alert, ends none, and is as a peer out of
/// reach. Where the peer reports a later incarnation of the site and the fresh adoption is refused, for the clock (T-5)
/// or as any write may be, the completion reports <see cref="RestoreStep.Replaying"/> with that refusal, leaves the mark
/// pending, and does not open degraded, whatever the operator has acknowledged; the alert has ended all the same (I-6,
/// K-4, decision 143).
/// A restore that rejoins, or an enabling, whose
/// mark is reached but to which the peer's current incarnation has not reported since the load reports <see cref="RestoreStep.Replaying"/>
/// (I-6, I-10, decision 98). Where its peer is out of reach besides, because nobody answered this completion's call or because
/// the last to answer is an instance that the site knows to be an older one, a restore opens degraded where the operator
/// acknowledged that at the load. It does so whatever its mark says: reached, not reached, or pending, also where this
/// completion asked and the mark that the answer gave is pending by its end; but not where the completion found a mark
/// standing, and so asked nobody, and that mark is pending by its end (I-6, decisions 146 and 148). A restore that holds no
/// row of the peer's site judges by what it was told whether the last to answer is an older one: the reports it has kept and
/// that answer, merged in their order; it counts no report as the current incarnation's, so there the last answer alone
/// decides, and an answer not shown to be an older instance's brings the peer back in reach (I-6, I-7, decision 148). But an
/// answer to a completion's call that finds a mark standing, as another attempt may have taken one meanwhile, never puts the
/// peer out of reach, whoever gave it, since it may be older than the one that came with the mark (I-6, decision 162). What
/// such an older instance has pruned does not stop it there either, and its answer gives the mark all the same. Where the peer's current
/// incarnation has reported and the mark stands, the restore opens at its mark or waits for that incarnation, also with the
/// acknowledgement and whoever answers meanwhile. An instance that was enabled never opens degraded: it replays until the
/// peer's current incarnation answers.
/// So does a restore, with the acknowledgement too, whose mark was given by an instance that is then lost for good: it opens
/// degraded once it is made again, since its call then reaches nobody (I-6, decision 149).
/// The answer to a completion's call is checked for what the peer has pruned at a restore, also where it finds a mark that
/// another attempt has taken meanwhile, and stops it for what its replay still needs by then. At a seed it is not checked: a
/// completion answers <see cref="RestoreStep.Replaying"/>, also one whose answer finds the seed adopted meanwhile, until a
/// handshake shows what was pruned (I-7, decision 149).
/// </summary>
public sealed record CompleteRestore(SiteRef Site) : SimulationAction<RestoreReport>;

/// <summary>
/// Takes a seed export at an instance through the product's seed procedure: replicated rows and starting cursors, each
/// with the identifier of the change there where the exporter holds it, in its row, with its own cursor or at the
/// stream's log start (I-10). It carries no log start of the exporter's (K-1).
/// A seed carries rows and, for each current source its exporter holds, live or not, the chunks of its lexically active generation and the vectors on them (G-6, the data model); it carries nothing of
/// a superseded source. A row that a purge removed at the exporter before the seed was taken never reaches the seeded site, which records no removal for it: the record of removals at an instance names
/// rows that instance held (decision 55, findings 124 and 133).
/// Defined only for an instance that has adopted an incarnation and has not gone back (I-10); on any other it is outside the contract (the
/// action cannot carry a refusal, and the product refuses it, as not adopted or as gone back), and tests and generators do not do it.
/// </summary>
public sealed record ExportSeed(SiteRef Exporter) : SimulationAction<SeedRef>;

/// <summary>
/// A copy of a seed export in which the chunk set of one generation is another: as many chunks as it carries of the
/// generation, each at its ordinal. The generation's row, its recorded hash, the vectors on the chunks and all else
/// are the seed's, and the seed it is made from stays as it is. A member of a chunk that must have a value may be
/// null, and so may a whole chunk; where every chunk is, the seed carries none of the generation's (G-8, decision 142).
/// Defined for a generation whose chunks the seed carries. Several generations are put at fault by forging the copy again.
/// </summary>
public sealed record ForgeSeed(SeedRef Seed, EntityRef Generation, ValueList<ChunkContent> Chunks) : SimulationAction<SeedRef>
{
    /// <summary>
    /// The output hash that the generation's row records in the copy; null leaves the seed's. Given the hash of the
    /// forged chunks, it leaves the set no other fault than the one put into a chunk.
    /// </summary>
    public ContentHash? RecordedHash { get; init; }
}

/// <summary>
/// Rebuilds one of the world's two sites from a seed export taken at the other into a new instance
/// (phase 0 worlds have two sites, ruling Q2): the earlier instance of that site is stopped, the new
/// one starts with empty site-local tables but for the exporter, which its adoption registers as an
/// enabled peer (K-4), serves no embedding space, loads the rows and starting cursors, of which each
/// above zero is the log start of its stream there (K-1), adopts a fresh incarnation, then catches up and opens, or stops before catching up with the high-water
/// mark captured. The adoption is judged by T-5 against the seed's HLC: a time beyond the skew
/// bound is accepted on the operating system's flag or on the exporter's clock in the incarnation
/// answer, and otherwise the adoption is refused as uncorroborated, once the answer has not shown that the rows have gone
/// back (I-10, decision 165). The cursor of the rebuilt
/// site's own retired incarnation starts at what the seed holds, and its fence and the high-water
/// mark at the highest sequence known (I-7). If the exporter had deregistered the rebuilt site, an
/// operator registers it again there first (a test does so with <c>ConfigurePeer</c>; this action
/// registers nothing at the exporter). If it is not registered again, the read-only incarnation
/// call meets the deregistered refusal: the load treats the exporter as a peer it cannot reach,
/// adopts and opens, and the instance is fenced as deregistered from the moment it opens until
/// the exporter registers it again and an exchange completes (K-4). An exporter that is out of
/// reach, or never registered the rebuilt site and refuses the call as not registered, is a peer
/// the load cannot reach, and the seed opens, not degraded (K-4, I-6).
/// A load whose rows are shown to have gone back (I-10), because the peer that answers names another change at a sequence of a
/// stream of the rebuilt site, or says that it holds another where the replay asks from, stops as a restore does: before its adoption at the answer to the load's
/// call, or in its replay, with <see cref="RestoreStep.GoneBack"/>. The remedy is a seed exported afterwards (decision 161).
/// A seed is checked for pruned history at its handshakes alone: where the answer to the load's call shows already that the
/// exporter has pruned what the seed needs, it adopts all the same, and the first handshake that shows it stops it, whether
/// or not the exporter is an older instance of its site (I-7, decision 149).
/// The load judges each chunk set the seed carries (G-8, decision 129), and its report names the generations of
/// those at fault (<see cref="RestoreReport.ChunkSetsAtFault"/>), which the site holds as ones whose chunks it lacks.
/// A generation whose recorded output is empty lacks nothing: it is held as empty, whatever chunks the seed carries for
/// it, none of which is stored (G-6, G-8, decision 143).
/// </summary>
public sealed record SeedSite(SeedRef Seed, SiteRef Rebuild) : SimulationAction<RestoreReport>
{
    public bool StopBeforeReplay { get; init; }

    /// <summary>The wall-clock offset of the seeded instance's machine, from world time; null keeps the rebuilt one's.</summary>
    public TimeSpan? WallClockOffset { get; init; }
}

/// <summary>Stops an instance, as a crash or a shutdown does.</summary>
public sealed record StopInstance(SiteRef Site) : SimulationAction<Done>;

/// <summary>
/// What a running instance does at the interval of K-2: it stores its running-time counter, in a transaction of
/// its own, where it has stored nothing for five minutes, and otherwise stores nothing, as it does where it has
/// adopted no incarnation (decisions 116 and 120). The harness runs no interval of its own, so an instance does
/// this only when a test says so. What is stored is seen in a backup, which holds the counter as last stored.
/// </summary>
public sealed record StoreRunningTime(SiteRef Site) : SimulationAction<Done>;

/// <summary>Starts a stopped instance within the same boot (a service restart with no elapsed downtime).</summary>
public sealed record StartInstance(SiteRef Site) : SimulationAction<Done>;

// ---- Races -----------------------------------------------------------------------------------

/// <summary>
/// Two actions to run against each other, <see cref="Repetitions"/> times. <see cref="Prepare"/> runs
/// before each repetition, outside the race, may act freely to build that repetition's state, and
/// returns the two actions. <see cref="Verify"/>, if given, runs after each repetition and must only
/// observe; it throws to fail the repetition. Each repetition's schedule is drawn from its own seed,
/// reported in <see cref="RaceRun{TFirst,TSecond}.Seed"/>, so a failing one can be replayed alone with
/// <c>Repetitions = 1</c> and that <see cref="Seed"/>.
/// </summary>
public sealed record RaceSpec<TFirst, TSecond>(
    string Name,
    Func<ISimulation, int, Task<RacePair<TFirst, TSecond>>> Prepare)
{
    public int Repetitions { get; init; } = 100;

    public ulong Seed { get; init; } = 1;

    public Func<ISimulation, RaceRun<TFirst, TSecond>, Task>? Verify { get; init; }
}

public sealed record RacePair<TFirst, TSecond>(SimulationAction<TFirst> First, SimulationAction<TSecond> Second);

/// <summary>
/// One repetition: its seed, the interleaving the scheduler chose, described, and both outcomes. The description names
/// the action of each turn in order, F for the first and S for the second, with a space between. A turn ends where its
/// action waits to begin a transaction, or has ended. A + after a turn says that the other action was let go on before
/// that turn was over; no other turn is.
/// </summary>
public sealed record RaceRun<TFirst, TSecond>(int Repetition, ulong Seed, string Schedule, TFirst First, TSecond Second);

public sealed record RaceReport<TFirst, TSecond>(ValueList<RaceRun<TFirst, TSecond>> Runs);
