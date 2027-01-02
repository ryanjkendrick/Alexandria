using System.Globalization;
using Alexandria.Core;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Sites;

/// <summary>Why a local write is refused. When several apply, the first in this order is given (finding H3).</summary>
public enum WriteRefusalKind
{
    ReadOnly,
    NotAdopted,
    Purged,
    Forbidden,
    Invalid,

    /// <summary>
    /// K-4: registering again a peer this site deregistered, where the request does not acknowledge what
    /// this site has done without it: how many entities its retention has purged since
    /// (<see cref="WriteRefusal.PurgedEntities"/>), and how many changes of its own streams it has pruned
    /// that the peer never acknowledged (<see cref="WriteRefusal.PrunedChanges"/>).
    /// </summary>
    Unacknowledged,
}

/// <summary>Why a site refuses every write for now.</summary>
public enum ReadOnlyCause
{
    /// <summary>T-5: the wall clock jumped ahead.</summary>
    ClockJumped,

    /// <summary>T-5: after a reboot, the time awaits corroboration.</summary>
    ClockUncorroborated,

    /// <summary>T-5: the logical counter would overflow.</summary>
    LogicalCounterExhausted,

    /// <summary>A restore or seed is between its adoption and the open check.</summary>
    Maintenance,

    /// <summary>I-8: this instance learned that its incarnation is retired and fenced itself, for good.</summary>
    IncarnationRetired,

    /// <summary>
    /// K-4: a peer answered this site with the deregistered refusal, so anything it wrote would reach
    /// nobody. Not the retirement of I-8: it lifts once the peer has registered the site again and an
    /// exchange with that peer completes.
    /// </summary>
    DeregisteredByPeer,

    /// <summary>I-10: this instance has gone back, and is stopped for good.</summary>
    GoneBack,
}

/// <summary>A refusal: an outcome the rules require, not a failure.</summary>
public sealed record WriteRefusal(WriteRefusalKind Kind)
{
    public ReadOnlyCause? ReadOnly { get; init; }

    /// <summary>For <see cref="WriteRefusalKind.Purged"/>: the purged entity of the write's scope or purge references (X-2).</summary>
    public EntityRef? Entity { get; init; }

    /// <summary>
    /// For <see cref="WriteRefusalKind.Unacknowledged"/>: the purges to acknowledge, counted as the request
    /// was judged (K-4). Null where there is none, which is not asked for; given wherever it is, also where
    /// the request had it right and was refused for the other number.
    /// </summary>
    public long? PurgedEntities { get; init; }

    /// <summary>
    /// For <see cref="WriteRefusalKind.Unacknowledged"/>: the changes of this site's own streams that it no
    /// longer holds and the peer never acknowledged, to be acknowledged as <see cref="PurgedEntities"/> are
    /// (K-4, decisions 122 and 152).
    /// </summary>
    public long? PrunedChanges { get; init; }

    /// <summary>
    /// For <see cref="WriteRefusalKind.Unacknowledged"/>: what the refusal tells the operator and asks (K-4),
    /// for each number that is to be acknowledged; null for any other refusal.
    /// </summary>
    public string? ToAcknowledge
    {
        get
        {
            if (Kind != WriteRefusalKind.Unacknowledged)
            {
                return null;
            }

            var parts = new List<string>();
            if (PurgedEntities is { } purged)
            {
                parts.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Entities that this site's retention has purged since it deregistered the peer: {purged}. What the peer has done with them meanwhile is lost."));
            }

            if (PrunedChanges is { } pruned)
            {
                parts.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Changes of this site that it no longer holds and that the peer has not acknowledged: {pruned}. The peer will have to be seeded, or this site seeded from it, unless the peer has received them all the same. Was this site put back to an earlier state since the two last exchanged? Then the peer may hold the only copy of what this site lost, and a peer that is seeded at once never shows it."));
            }

            parts.Add("The peer is registered once the request acknowledges each number given here.");
            return string.Join(' ', parts);
        }
    }

    public static WriteRefusal ReadOnlyBecause(ReadOnlyCause cause) => new(WriteRefusalKind.ReadOnly) { ReadOnly = cause };

    /// <summary>The refusal of a write with <paramref name="entity"/>, which is purged, in its scope or among its purge references (X-2).</summary>
    public static WriteRefusal PurgedBecause(EntityRef entity) => new(WriteRefusalKind.Purged) { Entity = entity };

    public static WriteRefusal NotAdopted { get; } = new(WriteRefusalKind.NotAdopted);

    public static WriteRefusal Invalid { get; } = new(WriteRefusalKind.Invalid);
}

/// <summary>
/// The outcome of a local write: committed with its result, the changes it logged in order and the
/// one HLC of its transaction; or refused, keeping nothing. An expunge, whose purges commit each in
/// a transaction of its own, may instead be stopped after some of them: its outcome then carries the
/// refusal that stopped it together with the purges it issued and the changes it committed, and no
/// HLC, as its changes span transactions.
/// </summary>
public sealed record LocalWriteOutcome<T>(T? Result, WriteRefusal? Refusal, IReadOnlyList<ChangeEnvelope> Changes, Hlc? Hlc)
{
    public bool IsCommitted => Refusal is null;

    /// <summary>The write was not refused and found nothing to keep, so its transaction kept nothing; the counter is stored apart (K-2; decision 58).</summary>
    public bool KeptNothing { get; init; }

    /// <summary>
    /// For an expunge and for a request on a principal's conversations that purged something: what became of
    /// truncating the database's write-ahead log after the command's last transaction (decisions 112, 121 and
    /// 123). Null for every other write, and where nothing was purged.
    /// </summary>
    public LogTruncation? LogTruncation { get; init; }

    public static LocalWriteOutcome<T> Refused(WriteRefusal refusal) => new(default, refusal, [], null);
}

/// <summary>What initialising a first site created.</summary>
public sealed record SiteBootstrapResult(EntityRef Administrator, EntityRef Jobs);

/// <summary>
/// A seed export, or its refusal: an instance that has adopted no incarnation, one loaded whose
/// adoption was refused or one stopped by the pruned-history check, exports nothing and is refused as
/// not adopted (I-9; decision 49, the fuzzer's 59).
/// </summary>
public sealed record SeedExport(byte[]? Seed, WriteRefusal? Refusal)
{
    public bool IsExported => Refusal is null;
}

/// <summary>Why the read-only incarnation call of an enabling brought no answer that counts (K-4, I-6).</summary>
public enum PeerCallFailure
{
    /// <summary>The peer is out of reach: no answer came, or none that says anything of this site.</summary>
    Unreachable,

    /// <summary>The peer refuses this site as not registered. The remedy is to have it register the site.</summary>
    NotRegistered,

    /// <summary>
    /// The call was answered, by an instance that this site knows to be an older one of its peer, which to an
    /// enabling is no answer (I-6; decision 146). The remedy is to stop that instance, or cut it off, and to enable
    /// once the peer's current one is in reach.
    /// </summary>
    OlderInstanceAlone,
}

/// <summary>
/// Where a restore or seed stands after a step of it, with the mode it left the instance in: an
/// ended restore is open, opened isolated or opened degraded. An adoption refused after a load
/// stands at <see cref="RestorePhase.Loaded"/> with its refusal; a restore that learned during its
/// replay that its incarnation is retired stands at <see cref="RestorePhase.Replaying"/>, refused
/// as read-only for that reason (I-8).
/// </summary>
public sealed record RestoreProgress(RestorePhase Phase)
{
    /// <summary>The incarnation adopted, once adoption is done.</summary>
    public IncarnationId? Incarnation { get; init; }

    public WriteRefusal? Refusal { get; init; }

    public ServiceMode Mode { get; init; } = ServiceMode.Maintenance;

    /// <summary>
    /// The pruned-history check (step 3) stopped the state machine: the peer can no longer serve a
    /// stream from where this site holds it; nothing was replayed, and the site is to be seeded.
    /// </summary>
    public bool PrunedHistory { get; init; }

    /// <summary>The restore found that its loaded rows have gone back, and stopped where it stood (I-10).</summary>
    public bool GoneBack { get; init; }

    /// <summary>
    /// Set where an enabling left the site opened isolated because its peer gave no answer: whether the
    /// peer was out of reach, has not registered the site, or was answered for only by an older instance
    /// of it. Nothing is recorded of any of them and no alert tells the last two, so the command that
    /// enables says it from here (K-4, I-6; decisions 143 and 146).
    /// </summary>
    public PeerCallFailure? PeerCall { get; init; }

    /// <summary>
    /// Set where a completion leaves the restore replaying because only an instance answered that the site
    /// knows to be an older one of its peer: it waits for the peer's current instance, as for a peer out of
    /// reach, and the restore tool says that it waits for that one (I-6, I-7; decision 146).
    /// </summary>
    public bool WaitsForCurrentInstance { get; init; }

    /// <summary>
    /// The generations whose chunk set the load of a seed did not store, because it was at fault (G-8): the
    /// site holds each as one whose chunks it lacks. Given by the load itself, and by no later step.
    /// </summary>
    public ValueSet<EntityRef> ChunkSetsAtFault { get; init; } = ValueSet<EntityRef>.Empty;
}

/// <summary>An incarnation this site knows: the current one of a site with its adoption HLC, or a retired one with its fence.</summary>
public sealed record IncarnationReport(SiteId Site, IncarnationId Incarnation, bool IsCurrent, Sequence Head)
{
    public Hlc? AdoptionHlc { get; init; }

    public Sequence? Fence { get; init; }

    /// <summary>The lowest sequence of the stream this site can serve (restore step 3).</summary>
    public Sequence Lowest { get; init; } = new(1);

    /// <summary>The identifier of the change this site holds or received at <see cref="Head"/>, where it has one (I-10).</summary>
    public ChangeId? HeadChangeId { get; init; }

    public OriginStream Stream => new(Site, Incarnation);
}

/// <summary>An alert the site raises. Each stands while its condition holds.</summary>
public enum SiteAlertKind
{
    ClockJumped,
    ClockUncorroborated,
    LogicalCounterExhausted,

    /// <summary>A change was rejected, whichever rule turned it away (D-7). It stands as the record of it.</summary>
    ChangeRejected,

    /// <summary>A peer refused this site as not registered in the last exchange with it (K-4).</summary>
    PeerNotRegistered,

    /// <summary>
    /// Changes are buffered as unknown, awaiting an upgrade (D-9). Past the bound of D-10 it names
    /// besides the stubs and redacted messages a purge among them accounts for.
    /// </summary>
    BufferedUnknown,

    /// <summary>
    /// An origin's changes are deferred for skew (T-4), one alert per origin, while any is. Past the
    /// bound of D-10 it names besides the stubs and redacted messages a purge among them accounts
    /// for, and the changes waiting for an entity such a purge names.
    /// </summary>
    ClockSkewDeferred,

    /// <summary>
    /// The override was run here for an origin (T-6): its consequence stands, this site's clock
    /// carried to the accepted changes, until the wall clock has passed the HLC of its audit event,
    /// which was stamped above every change it accepted (decision 47). It names the origin.
    /// </summary>
    SkewAccepted,

    /// <summary>T-8, first condition: the site's HLC is ahead of its wall clock by more than the bound.</summary>
    HlcAheadOfWallClock,

    /// <summary>T-8, second condition: the wall clock has parted from the suspend-counting clock since the last corroboration.</summary>
    WallClockParted,

    /// <summary>
    /// I-8: this instance's incarnation is retired; it raised its fence to what it had written and
    /// writes nothing of its own. It stands while the instance is fenced, which is for good.
    /// </summary>
    SelfFenced,

    /// <summary>
    /// Restore step 3: the peer no longer holds history this site needs. It stands while a restore
    /// stopped there, and at a site that runs while the peer's last report shows a stream it cannot
    /// serve from where this site holds it, which therefore cannot advance from that peer.
    /// </summary>
    PrunedHistory,

    /// <summary>
    /// P-9: a peer's rule version, as it last reported it, is below this site's minimum compatible
    /// version; this site refuses to replicate with it. It names the peer, and stands until the
    /// peer reports a version this site replicates with.
    /// </summary>
    PeerBelowMinimumRuleVersion,

    /// <summary>
    /// G-3: two publications of one generation with different output hashes met at this site. It
    /// names the source, and stands while that generation is its source's lexically active one, which
    /// the remedy (the extraction fixed and the tool-chain version raised) ends.
    /// </summary>
    GenerationOutputDiffers,

    /// <summary>
    /// G-8: this site derived a generation with another hash than its row records, does not hold its
    /// chunks, and its peer, asked for the chunk set, could not supply it under the recorded hash. It
    /// names the source, and stands while the generation is its source's lexically active one and its
    /// chunks are not held here.
    /// </summary>
    NoChunksWithRecordedHash,

    /// <summary>
    /// K-4: a peer refused this site as deregistered; it is read-only until the peer registers it
    /// again and an exchange with it completes. It names the peer.
    /// </summary>
    DeregisteredByPeer,

    /// <summary>
    /// D-10: a change has waited for a missing dependency longer than the bound, in running time from
    /// when it began to wait for one, and no purge waiting in the buffer names what it misses. It
    /// names the change and the identifiers still missing.
    /// </summary>
    LostHistory,

    /// <summary>
    /// D-10: a change has waited longer than the bound for an entity named by a purge that waits in
    /// the buffer as unknown (D-9). It names the change and that purge, and is not lost history.
    /// </summary>
    WaitingForUnknownPurge,

    /// <summary>
    /// D-10: changes received as stubs, the bound past since they were stored, of which no entity of
    /// the purge scope is in the purge set. It names the stubs and the entities of their scopes.
    /// </summary>
    StubWithoutPurge,

    /// <summary>
    /// D-10: a message held in the redacted form, the bound past since it was stored, of which no
    /// prompt source, nor the page or document one belongs to, has a purge row with the expunged
    /// flag. It names the message and its prompt sources as the message names them, not the page or
    /// document a source belongs to, and the message's change where this site holds one.
    /// </summary>
    RedactionWithoutExpunge,

    /// <summary>
    /// K-1: a change row pruning would otherwise take, acknowledged by every registered peer and past
    /// the minimum age on both clocks of K-2, kept because an embedding set waits in it under step 9
    /// of D-4. It names the set's change, and the set's source among its subjects, and stands until
    /// the set leaves the buffer. Pruning takes each stream from its start, so the rows above it are
    /// kept too.
    /// </summary>
    PruningHeldByWaitingSet,

    /// <summary>
    /// I-10: this instance has gone back, and is stopped for good. It names the peer whose report or
    /// answer showed it, and stands for good.
    /// </summary>
    GoneBack,

    /// <summary>
    /// I-10 (decision 98): an older instance of the peer told this instance, in an exchange, of other
    /// changes of a stream of this site than it holds: from somewhere at or below the sequence told
    /// on, they are lost with that instance unless carried over by hand. One per stream, naming the
    /// peer and, as its position, the stream and the lowest sequence told. It stands for good.
    /// </summary>
    StreamParted,

    /// <summary>
    /// I-10 (decision 154): the peer's current incarnation has received more of a retired stream of this site than this
    /// instance holds, and does not know the stream's incarnation, so no exchange with it can bring the rest. One per
    /// stream, naming the peer and, as its position, the stream and the first sequence lacked. It stands while that is the
    /// peer's last report; the peer is to be seeded from this site.
    /// </summary>
    OwnChangesLacked,
}

/// <summary>A change an alert names, by its identifier, coordinates and HLC.</summary>
public readonly record struct ChangeKey(ChangeId Id, Coordinates Coordinates, Hlc Hlc);

/// <summary>An alert with what it names: the origin, the entities and the changes concerned.</summary>
public sealed record SiteAlert(SiteAlertKind Kind)
{
    public SiteId? Origin { get; init; }

    public IReadOnlyList<EntityRef> Subjects { get; init; } = [];

    public IReadOnlyList<ChangeKey> Changes { get; init; } = [];

    /// <summary>The figure of the alert's own condition, for each condition of T-8.</summary>
    public TimeSpan? Figure { get; init; }

    /// <summary>
    /// For <see cref="SiteAlertKind.StreamParted"/>: the stream, and the lowest sequence told of it. For
    /// <see cref="SiteAlertKind.OwnChangesLacked"/>: the stream, and the first sequence this site lacks of it.
    /// </summary>
    public Coordinates? Position { get; init; }
}

/// <summary>The form a change row is stored in at a site (X-2, X-5, X-7).</summary>
public enum StoredChangeForm
{
    Whole,

    /// <summary>Its payload removed because an entity in its scope is purged (X-2, X-5).</summary>
    Stub,

    /// <summary>A message's change in the redacted form of an expunge (X-7): no content and no quoted text.</summary>
    Redacted,

    /// <summary>A message's change whose citations' quoted text is blank, its source purged (X-5).</summary>
    QuotedTextBlanked,
}

/// <summary>A change row as this site stores it, with its form.</summary>
public sealed record LoggedChange(ChangeRow Row, StoredChangeForm Form);

/// <summary>A buffered change, with the HLC and type of its change.</summary>
public sealed record BufferedObservation(BufferedChangeRow Entry, Hlc Hlc, ChangeType Type);

/// <summary>Alerts and dashboard figures at one site.</summary>
public sealed record SiteReportObservation(IReadOnlyList<SiteAlert> Alerts)
{
    /// <summary>Lag per stream of which something is applied (T-7).</summary>
    public ValueMap<OriginStream, TimeSpan> Lag { get; init; } = ValueMap<OriginStream, TimeSpan>.Empty;

    /// <summary>
    /// T-8: the site's HLC less its wall clock, the figure of the first condition, which the
    /// dashboard always shows whatever its size; null before the site has an HLC.
    /// </summary>
    public TimeSpan? HlcAheadOfWallClock { get; init; }

    /// <summary>
    /// P-9: a registered peer last reported a rule version other than the one this site runs, so the
    /// claim that the two sites' projections are equal is suspended, and the dashboard says so.
    /// </summary>
    public bool ProjectionsMayDiffer { get; init; }

    /// <summary>X-8: the conversations flagged for a further request, each with the request's audit event that flags it.</summary>
    public IReadOnlyList<ConversationFlag> ConversationFlags { get; init; } = [];

    /// <summary>
    /// K-4: per registered peer, how long the oldest change row it holds back from pruning has been
    /// stored here, on the wall clock: the oldest row of a stream this site holds above what the peer
    /// has acknowledged of it. A peer holding nothing back is not listed.
    /// </summary>
    public ValueMap<SiteId, TimeSpan> OldestHeldBackByPeer { get; init; } = ValueMap<SiteId, TimeSpan>.Empty;
}

/// <summary>An instance's clocks as it reads them now, with the readings of the last corroboration.</summary>
public sealed record ClockObservation(
    DateTimeOffset WallClock,
    BootId Boot,
    TimeSpan SinceBootIncludingSuspend,
    TimeSpan SinceBootAwake,
    RunningTime RunningTime,
    bool OperatingSystemSynchronised,
    DateTimeOffset? LastCorroboratedWallClock,
    TimeSpan? LastCorroboratedSinceBoot);

/// <summary>One instance's replication machinery, as it stands now.</summary>
public sealed record ReplicationObservation(
    SiteId Site,
    bool IsRunning,
    ServiceMode Mode,
    IncarnationId? CurrentIncarnation,
    ClockObservation Clocks)
{
    public ReadOnlyCause? ReadOnly { get; init; }

    public Hlc? LastHlc { get; init; }

    public IReadOnlyList<IncarnationReport> Incarnations { get; init; } = [];

    public IReadOnlyList<ReplicationCursorRow> Cursors { get; init; } = [];

    /// <summary>Where this site's log of each stream starts (K-1): none for a stream it holds from its first change.</summary>
    public IReadOnlyList<ChangeLogStartRow> LogStarts { get; init; } = [];

    public IReadOnlyList<ReplicationPeerRow> Peers { get; init; } = [];

    /// <summary>The registered peers that are current as X-3 says, as this site evaluates it now.</summary>
    public IReadOnlySet<SiteId> CurrentPeers { get; init; } = new HashSet<SiteId>();

    public IReadOnlyList<BufferedObservation> Buffer { get; init; } = [];

    public RestorePhase? RestorePhase { get; init; }

    /// <summary>The restore stopped at the pruned-history check (step 3).</summary>
    public bool PrunedHistory { get; init; }

    /// <summary>The instance has gone back, and is stopped for good (I-10).</summary>
    public bool GoneBack { get; init; }

    public ValueMap<OriginStream, Sequence> HighWaterMark { get; init; } = ValueMap<OriginStream, Sequence>.Empty;

    public IReadOnlyList<SiteAlertKind> Alerts { get; init; } = [];
}
