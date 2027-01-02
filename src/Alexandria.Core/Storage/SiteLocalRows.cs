using Alexandria.Core.Clocks;

namespace Alexandria.Core.Storage;

// Site-local rows (data model, "Replicated versus site-local tables"): never in a seed, never
// replicated, and two sites are not expected to agree on them.

/// <summary>
/// <c>SiteCounter</c>: the single row from which a transaction takes its sequences and its HLC
/// under one exclusion (T-1, T-2), with the elapsed-time evidence of the clock guard (T-5): the last
/// HLC with its monotonic reading, and the time accepted when the current boot began; the readings
/// of the last corroboration (T-5, T-8); and the running-time counter (K-2).
/// <see cref="Incarnation"/> is null between loading a seed or a backup and adopting a new
/// incarnation, when nothing may be written (I-9).
/// </summary>
public sealed record SiteCounter
{
    public required SiteId Site { get; init; }

    /// <summary>The incarnation this instance stamps with; null while it has none adopted (I-9).</summary>
    public IncarnationId? Incarnation { get; init; }

    /// <summary>The sequence the next change of the current incarnation takes; 1 for the first (I-1).</summary>
    public required Sequence NextSequence { get; init; }

    /// <summary>The sequence the next event of the index feed takes; 1 for the first. It runs on through an adoption.</summary>
    public Sequence NextIndexSequence { get; init; } = new(1);

    /// <summary>The site's HLC: the last it stamped or observed (T-3).</summary>
    public Hlc? LastHlc { get; init; }

    /// <summary>
    /// The HLC this site itself stamped last, the guard's first reference within the boot of
    /// <see cref="LastHlcBoot"/> (T-5). A received change raises <see cref="LastHlc"/> and never
    /// this: another site's HLC is no evidence about this site's own clock. Null on an instance
    /// that loaded a seed or a backup and has stamped nothing since, which T-5 judges against the
    /// last HLC its rows hold.
    /// </summary>
    public Hlc? LastStampedHlc { get; init; }

    /// <summary>The boot during which <see cref="LastStampedHlc"/> was stamped.</summary>
    public BootId? LastHlcBoot { get; init; }

    /// <summary>The suspend-counting monotonic reading at that stamp.</summary>
    public TimeSpan? LastHlcBootClock { get; init; }

    /// <summary>The wall clock at the last corroboration.</summary>
    public DateTimeOffset? CorroboratedWallClock { get; init; }

    /// <summary>The boot of the last corroboration, without which its monotonic reading means nothing.</summary>
    public BootId? CorroboratedBoot { get; init; }

    /// <summary>The suspend-counting monotonic reading at the last corroboration.</summary>
    public TimeSpan? CorroboratedBootClock { get; init; }

    /// <summary>
    /// The wall clock accepted when the current boot began: at a first start, at an acceptance
    /// after a reboot, or at an adoption. The guard measures from it within that boot (T-5); a
    /// corroboration by an exchange later in the boot does not move it.
    /// </summary>
    public DateTimeOffset? AcceptedWallClock { get; init; }

    /// <summary>The boot that time was accepted in.</summary>
    public BootId? AcceptedBoot { get; init; }

    /// <summary>The suspend-counting monotonic reading when that time was accepted.</summary>
    public TimeSpan? AcceptedBootClock { get; init; }

    /// <summary>
    /// The origin site of the received change that last carried the site's clock ahead of its wall
    /// clock, or this site itself when its own stamping put the clock where it is, which the drift
    /// alert names (T-8). It changes whenever the physical component of <see cref="LastHlc"/> does:
    /// to the origin of a received HLC that set it ahead of the wall clock, and otherwise to this
    /// site. A step of the logical counter alone leaves it, since it carries nothing further ahead.
    /// Null until the clock first moves: this site.
    /// </summary>
    public SiteId? ClockAheadOrigin { get; init; }

    /// <summary>The persisted running-time counter of K-2, as at the last write or stop.</summary>
    public required RunningTime RunTime { get; init; }

    /// <summary>The fencing token of the one web process a site runs (ADR-0001); null while none has started.</summary>
    public Guid? WebInstanceId { get; init; }

    /// <summary>The stream this instance writes, once it has adopted an incarnation.</summary>
    public OriginStream? Stream => Incarnation is { } incarnation ? new OriginStream(Site, incarnation) : null;

    /// <summary>The highest sequence the current incarnation has taken; zero for none.</summary>
    public Sequence Head => new(NextSequence.Value - 1);

    public MonotonicReading? LastHlcAt =>
        LastHlcBoot is { } boot && LastHlcBootClock is { } clock ? new MonotonicReading(boot, clock) : null;

    public Corroboration? LastCorroboration =>
        CorroboratedWallClock is { } wall && CorroboratedBoot is { } boot && CorroboratedBootClock is { } clock
            ? new Corroboration(wall, new MonotonicReading(boot, clock))
            : null;

    /// <summary>The time accepted when the current boot began, with its readings.</summary>
    public Corroboration? AcceptedWhenBootBegan =>
        AcceptedWallClock is { } wall && AcceptedBoot is { } boot && AcceptedBootClock is { } clock
            ? new Corroboration(wall, new MonotonicReading(boot, clock))
            : null;

    /// <summary>
    /// What the guard judges from (T-5): the HLC this site stamped last with the reading at that
    /// stamp, or the site's HLC where it has stamped nothing since its rows were loaded; and the
    /// time accepted when the boot began.
    /// </summary>
    public ClockEvidence Evidence => new(LastStampedHlc ?? LastHlc, LastHlcAt, AcceptedWhenBootBegan);

    /// <summary>
    /// The counter after the time a boot begins with is accepted now (T-5): it is the guard's
    /// reference for the rest of the boot, and its acceptance is a corroboration whose readings T-8
    /// measures from.
    /// </summary>
    public SiteCounter Accepted(ClockNow now)
    {
        ArgumentNullException.ThrowIfNull(now);
        return Corroborated(now) with
        {
            AcceptedWallClock = now.WallClock,
            AcceptedBoot = now.Monotonic.Boot,
            AcceptedBootClock = now.Monotonic.SinceBoot,
        };
    }

    /// <summary>
    /// The counter after a corroboration now, such as an exchange showing the peer's clock agreeing:
    /// the readings T-8 measures from are taken, and nothing else changes, the guard's reference
    /// included.
    /// </summary>
    public SiteCounter Corroborated(ClockNow now)
    {
        ArgumentNullException.ThrowIfNull(now);
        return this with
        {
            CorroboratedWallClock = now.WallClock,
            CorroboratedBoot = now.Monotonic.Boot,
            CorroboratedBootClock = now.Monotonic.SinceBoot,
        };
    }

    /// <summary>
    /// The counter after its clock observed an HLC, received or reported (T-3, I-6), at the wall
    /// clock <paramref name="wallClock"/>: the clock moves when the observed HLC is higher, and with
    /// it the origin the drift alert names when the physical component moves (T-8). Nothing else
    /// does: another site's HLC is no evidence about this site's own clock, so the guard's references
    /// and readings stay as they are (T-5), whether or not a time awaits corroboration.
    /// </summary>
    public SiteCounter Observed(Hlc observed, DateTimeOffset wallClock)
    {
        if (LastHlc is { } last && observed <= last)
        {
            return this;
        }

        return this with { LastHlc = observed, ClockAheadOrigin = OriginAfter(observed, wallClock) };
    }

    /// <summary>
    /// The origin the drift alert names once the clock has moved to <paramref name="moved"/> (T-8):
    /// unchanged by a step of the logical counter; the HLC's own site when it puts the physical
    /// component ahead of the wall clock; otherwise this site, whose clock alone then decides whether
    /// the HLC is ahead.
    /// </summary>
    public SiteId? OriginAfter(Hlc moved, DateTimeOffset wallClock)
    {
        if (LastHlc is { } last && moved.PhysicalMilliseconds == last.PhysicalMilliseconds)
        {
            return ClockAheadOrigin;
        }

        return moved.PhysicalMilliseconds > HlcClock.PhysicalOf(wallClock) ? moved.Site : Site;
    }

    /// <summary>
    /// The origin the drift alert names after a load, of a backup or a seed (T-8; decisions 52 and
    /// 53): the site written in the highest HLC the loaded rows hold, <paramref name="highest"/>,
    /// when that HLC is ahead of the wall clock at the load, whatever raised it; and no one
    /// otherwise, so that a wall clock set back later names this site. Nothing the earlier instance
    /// remembered is carried over.
    /// </summary>
    public static SiteId? LoadedOrigin(Hlc? highest, DateTimeOffset wallClock) =>
        highest is { } loaded && loaded.PhysicalMilliseconds > HlcClock.PhysicalOf(wallClock) ? loaded.Site : null;

    /// <summary>
    /// The counter of a restored or seeded instance, which T-5 judges as after a reboot against the
    /// last HLC its rows hold: the elapsed-time evidence, the accepted time and the corroboration
    /// readings of the database it was loaded from are set aside (T-5).
    /// </summary>
    public SiteCounter AsAfterReboot() => this with
    {
        LastStampedHlc = null,
        LastHlcBoot = null,
        LastHlcBootClock = null,
        AcceptedWallClock = null,
        AcceptedBoot = null,
        AcceptedBootClock = null,
        CorroboratedWallClock = null,
        CorroboratedBoot = null,
        CorroboratedBootClock = null,
    };

    /// <summary>
    /// T-4's reference time, as Unix milliseconds: the later of the wall clock and the physical
    /// component of the site's HLC, which received changes that passed the skew check raise too.
    /// It is deliberately not <see cref="LastStampedHlc"/>, the guard's reference of T-5: a receiver
    /// whose clock is already ahead, through an earlier override or its own history, loses nothing by
    /// accepting a change that far ahead.
    /// </summary>
    public long SkewReference(DateTimeOffset wallClock)
    {
        var wall = HlcClock.PhysicalOf(wallClock);
        return LastHlc is { } last && last.PhysicalMilliseconds > wall ? last.PhysicalMilliseconds : wall;
    }

    /// <summary>
    /// Whether a received HLC is more than the skew bound ahead of the reference time (T-4); one
    /// exactly the bound ahead is accepted.
    /// </summary>
    public bool IsBeyondSkewBound(Hlc received, DateTimeOffset wallClock, TimeSpan skewBound) =>
        received.PhysicalMilliseconds - SkewReference(wallClock) > (long)skewBound.TotalMilliseconds;
}

/// <summary>What an instance is doing, as its own procedures set it.</summary>
public enum ServiceMode
{
    Open,

    /// <summary>Between loading a seed or backup and the open check (restore steps 1 to 4).</summary>
    Maintenance,

    OpenIsolated,
    OpenDegraded,
}

/// <summary>The step a restore or seed has reached (backup document, "Restore state machine").</summary>
public enum RestorePhase
{
    /// <summary>The rows are loaded; no incarnation is adopted yet (I-9).</summary>
    Loaded,

    /// <summary>A new incarnation is adopted and the high-water mark captured; the replay is next.</summary>
    Adopted,

    /// <summary>
    /// The high-water mark is not reached yet, or something below it is buffered, or no mark could be
    /// captured yet; or the instance learned during its replay that its incarnation is retired (I-8).
    /// </summary>
    Replaying,

    /// <summary>The restore or seed ended: the mode says whether open, opened isolated or opened degraded.</summary>
    Open,
}

/// <summary>What was loaded into the database a restore state machine runs on.</summary>
public enum LoadKind
{
    /// <summary>A backup of this site's own database: its site-local rows and its change log came with it.</summary>
    Backup,

    /// <summary>A seed export taken at the peer: replicated rows and starting cursors only.</summary>
    Seed,
}

/// <summary>
/// The instance's own state: its mode, and while a restore or seed runs, its step, what was loaded
/// and how the operator asked for it to go on, and the high-water mark its replay drains to. One
/// row. Everything an adoption needs besides the loaded rows themselves is kept here at the load,
/// so that an adoption refused or interrupted can be attempted again from the database alone.
/// </summary>
public sealed record SiteStateRow
{
    public required SiteId Site { get; init; }

    public required ServiceMode Mode { get; init; }

    public RestorePhase? RestorePhase { get; init; }

    /// <summary>What the running or last restore state machine loaded; null for a site that was initialised.</summary>
    public LoadKind? Loaded { get; init; }

    /// <summary>For a seed: the exporter, which the adoption registers as an enabled peer (K-4).</summary>
    public SiteId? Exporter { get; init; }

    /// <summary>
    /// For a restore: whether it rejoins the peer (replays and opens) or opens isolated, which a
    /// later <c>replication enable</c> turns into a rejoin. A seed always catches up.
    /// </summary>
    public bool Rejoin { get; init; }

    /// <summary>
    /// For a restore whose load rejoins: the operator's acknowledgement to open degraded if the peer cannot be reached
    /// (I-6). A load that does not rejoin records it as not given, and an enabling leaves it so (decision 148).
    /// </summary>
    public bool OpenDegradedIfUnreachable { get; init; }

    /// <summary>
    /// For a restore: the operator's choice to keep the site's tokens, host approvals and passwords.
    /// Kept from the load until the restore ends, because the audit event of the reset is written only
    /// with the adoption.
    /// </summary>
    public bool KeepSiteCredentials { get; init; }

    /// <summary>
    /// For a restore that rejoins: no high-water mark could be captured, because its peer was out of reach
    /// or answered only by an instance known to be an older one of it (I-6; decision 146); the restore
    /// opens degraded on the acknowledgement, or captures the mark when completing it reaches the peer. It
    /// is not the whole of it: at a restore that has not opened, a mark that <see cref="MarkGivenBy"/>
    /// gave is pending as well once the peer's <c>Site</c> row shows that instance to be an older one,
    /// whatever this says, so whoever asks whether the mark is pending asks for that too.
    /// </summary>
    public bool MarkPending { get; init; }

    /// <summary>
    /// The incarnation of the peer whose answer gave the high-water mark (I-6; decision 146); null while
    /// the mark is pending, at an isolated restore, where no peer was asked, and where the answer named
    /// none. Written together with the mark, by an adoption, an enabling and a completion. So a restore that rejoins
    /// and holds a mark that is not pending and names no giver is one that no peer was left to, where a peer's row
    /// says deregistered (K-4; decisions 48 and 155).
    /// </summary>
    public IncarnationId? MarkGivenBy { get; init; }

    /// <summary>
    /// The pruned-history check (step 3) failed: the peer can no longer serve a stream from where
    /// this site holds it, so a replay cannot make the site coherent; nothing was replayed, and the
    /// site is to be seeded instead.
    /// </summary>
    public bool PrunedHistory { get; init; }

    /// <summary>
    /// The peer whose answer stopped the restore at the pruned-history check, which its alert names
    /// on every path, a restore that holds no row of that peer included (decision 51; the fuzzer's
    /// e68); null where the answer did not say.
    /// </summary>
    public SiteId? PrunedHistoryPeer { get; init; }

    /// <summary>
    /// The sequence per stream that the replay drains to (I-7), as the last answer that gave a mark had it,
    /// but for what has fallen since. It counts only while the mark is not pending.
    /// </summary>
    public ValueMap<OriginStream, Sequence> HighWaterMark { get; init; } = ValueMap<OriginStream, Sequence>.Empty;

    /// <summary>
    /// I-10: this instance has gone back. An exchange, or the answer to a restore's incarnation call,
    /// showed that its database was put back to a state its peer has passed. It is stopped for good:
    /// it refuses every write, takes part in no exchange, gives no seed, and purges, prunes and
    /// removes nothing by retention. Nothing clears it; a restore or a seed replaces the instance.
    /// </summary>
    public bool GoneBack { get; init; }

    /// <summary>The peer whose report or answer showed that this instance has gone back, which its alert names.</summary>
    public SiteId? GoneBackPeer { get; init; }

    /// <summary>
    /// K-4: the peer a restore was pointed at, where its loaded rows hold no row for it, until it is
    /// registered: by a restore that rejoins in its adoption, or at the peer's first answer at which
    /// the site may write; by an isolated restore only when replication is enabled (decision 98); or
    /// by an operator. Until then the site is not a site with no peer (T-5) and removes nothing by
    /// retention, an isolated restore from its load on.
    /// </summary>
    public SiteId? PeerToRegister { get; init; }

    /// <summary>
    /// I-10 (decision 98): the incarnation of the peer whose report of how far it has received the
    /// streams of this site was last heard since the load, from an instance this site knew, as it
    /// compared, as the peer's current incarnation; null until one is heard. The report counts only
    /// while that incarnation is still the peer's current one, so that a newer one reports for itself.
    /// Registering again a peer this site deregistered clears it with what it gave, which the peer says
    /// again at the next exchange (K-4, decision 122); a first registration leaves both.
    /// </summary>
    public IncarnationId? PeerReportedBy { get; init; }

    /// <summary>
    /// I-10 (decision 98): what that report gave of each stream of this site, how far the peer's
    /// current incarnation had received it. Of a stream this instance does not write under, it asks
    /// an older instance of the peer for nothing, and admits nothing from one, while it has received
    /// less than this.
    /// </summary>
    public ValueMap<OriginStream, Sequence> PeerReportedHeads { get; init; } = ValueMap<OriginStream, Sequence>.Empty;

    /// <summary>
    /// I-10, I-7 (decision 106): the changes that report named as held in the peer's buffer for a
    /// missing dependency, of every stream it told of; empty where its build names none. Like the
    /// heads, they count only while the incarnation that gave the report is still the peer's current
    /// one, and a newer report replaces them. A seed opens over a change its exporter named so.
    /// </summary>
    public ValueList<WaitingChange> PeerReportedWaiting { get; init; } = ValueList<WaitingChange>.Empty;

    /// <summary>
    /// I-10 (decision 154): of the streams in <see cref="PeerReportedHeads"/>, those whose incarnation the
    /// peer did not know as it reported them; empty where it knew each. Written and replaced with the heads,
    /// and cleared with them. Of a retired stream of this site the alert for the changes it lacks is raised
    /// from this, since no exchange with that peer can bring them.
    /// </summary>
    public ValueSet<OriginStream> PeerReportedUnknown { get; init; } = ValueSet<OriginStream>.Empty;

    /// <summary>
    /// I-7, D-10 (decisions 106 and 157): the changes this site opened over, held in the buffer for a missing
    /// dependency, which it reports as lost history without waiting for the bound, while no buffered purge
    /// names what they wait for: those of a seed at or below a mark, and those of a restore or an enabling
    /// that was left with no peer.
    /// One that comes to wait for anything else is taken out, so that a wait it begins afterwards is
    /// a new one. A restore of a backup starts without.
    /// </summary>
    public ValueList<ChangeId> OpenedOver { get; init; } = ValueList<ChangeId>.Empty;

    /// <summary>
    /// I-6, I-10 (decision 98): since the load, an instance answered that this site knew to be an older
    /// one of its peer, and the peer's current incarnation has not reported: the peer is out of reach,
    /// and a restore that rejoins opens degraded on the operator's acknowledgement, or waits. Where the peer's
    /// <c>Site</c> row is not held, an older one is told by the reports kept until it arrives, and the last answer decides
    /// (decisions 148 and 162).
    /// </summary>
    public bool OlderPeerAnswered { get; init; }

    /// <summary>
    /// I-10 (decision 98): the streams of this site that an older instance of the peer told this
    /// instance, in an exchange, it holds other changes of than this site does: one for each stream,
    /// with the peer and the lowest sequence told. Each raises an alert that stands for good. Kept
    /// through a restart and a restore of a backup; a seed carries none.
    /// </summary>
    public ValueList<PartedStream> PartedStreams { get; init; } = ValueList<PartedStream>.Empty;

    /// <summary>
    /// K-4 for a site that holds no row for the site that refused it as deregistered (decision 61,
    /// the fuzzer's l59): the fence that <see cref="ReplicationPeerRow.FencedAsDeregistered"/> keeps
    /// where the row is held. Set when that refusal is recorded, at an exchange or at a restore's or
    /// an enable's incarnation call, but not where the site holds the refuser's row and has deregistered it
    /// (decision 153); and cleared only when an exchange answered by that site's
    /// current incarnation completes. Phase 0 has one other site, so the refuser is not named.
    /// </summary>
    public bool FencedAsDeregisteredWithoutPeerRow { get; init; }

    /// <summary>
    /// K-4 for a site that holds no row for the site that refused it as deregistered: whether that
    /// site's last answer was the refusal, which the alert follows, as
    /// <see cref="ReplicationPeerRow.LastError"/> does where the row is held. A later answer of
    /// another kind ends it and lifts nothing.
    /// </summary>
    public bool LastAnsweredDeregisteredWithoutPeerRow { get; init; }

    /// <summary>
    /// K-1 for a peer that this site has never registered (decisions 122, 162 and 167): what the peer's row
    /// would hold of its word on pruning, from which the alert of pruned history is judged in the same way,
    /// whether or not this site holds the peer's <c>Site</c> row. Registering the peer moves it to that row.
    /// A load of a backup keeps it, and a seed starts with none. Null until something is kept.
    /// </summary>
    public UnregisteredPeerReport? LastReportedIncarnationsWithoutPeerRow { get; init; }

    /// <summary>Why the adoption that follows a load was refused, while the site stays loaded and not adopted.</summary>
    public StampRefusal? AdoptionRefusal { get; init; }

    /// <summary>
    /// The rule version under which the projections stored on the replicated rows were computed
    /// (P-9); null when it is not known. A build that runs another version re-projects every
    /// projection when it is installed or started, and records its own.
    /// </summary>
    public int? ProjectionRuleVersion { get; init; }
}

/// <summary>
/// <c>ReplicationPeer</c>: a site this one registered (K-4), with what the exchanges with it
/// reported. Its fields are of two kinds.
/// <para>
/// The registration (<see cref="IsEnabled"/>, <see cref="RegisteredAt"/>,
/// <see cref="DeregisteredAt"/>) is this site's administrators' setting, made by a local write and
/// kept across a restore (the backup document), and no report of the peer's.
/// </para>
/// <para>
/// Everything else is a report of the peer's, and holds this invariant: every field a decision
/// reads is tied, at decision time, to the incarnation of this site that recorded it and to the
/// incarnation of the peer it came from, either directly or because the decision reads it only
/// behind a check that is; a field so tied counts only while both are current as this site knows
/// them. The completed pull is tied by <see cref="LastSuccessIncarnation"/> and
/// <see cref="LastSuccessAnsweredBy"/>, and the heads and rule versions are read only behind it
/// (X-3); the acknowledgement by <see cref="WatermarksRecordedUnder"/> and
/// <see cref="WatermarksReportedBy"/> (K-1, X-3). What no decision reads, or only the dashboard and
/// the alerts, need not be. Two reads stand apart by ruling: G-7's wait for an origin reads
/// <see cref="LastSuccessRunTime"/> untied, which can only delay embedding; and a refusal, which
/// names no incarnation, records <see cref="LastError"/> and <see cref="FencedAsDeregistered"/>
/// untied, so that an old instance's refusal can fence this site until the peer's current
/// incarnation answers a pull (phase 1A).
/// </para>
/// </summary>
public sealed record ReplicationPeerRow
{
    public required SiteId Site { get; init; }

    public required bool IsEnabled { get; init; }

    public required DateTimeOffset RegisteredAt { get; init; }

    /// <summary>Set when the peer was deregistered; a deregistered site is no longer a peer (K-4).</summary>
    public DateTimeOffset? DeregisteredAt { get; init; }

    /// <summary>When the last pull from the peer completed that its current incarnation answered.</summary>
    public DateTimeOffset? LastSuccessAt { get; init; }

    /// <summary>
    /// The same moment on this site's running-time counter, from which G-7 measures how long the
    /// origin of a source has been out of reach (decision 44).
    /// </summary>
    public RunningTime? LastSuccessRunTime { get; init; }

    /// <summary>
    /// The incarnation of this site that completed that pull. X-3 counts a pull towards the
    /// freshness window only if the incarnation now current here completed it: a restored site counts
    /// no pull its loaded rows record, and a seeded site, whose site-local rows start empty, none.
    /// Null beside a pull that is recorded says that it counts no more for X-3, which alone reads this: it is emptied for every
    /// peer where a start re-projects under another rule version (P-9; decision 163), and where the peer's
    /// <c>Site</c> row arrives and shows the acknowledgement kept to be an older instance's (K-1; decision 162).
    /// </summary>
    public IncarnationId? LastSuccessIncarnation { get; init; }

    /// <summary>
    /// The incarnation of the peer that answered that pull, the one its instance writes under, as the
    /// answer names it. A completed pull counts only while this incarnation is the peer's current one
    /// as this site knows it: once this site learns it is retired, the peer is not current until its
    /// current incarnation has answered a pull (X-3).
    /// </summary>
    public IncarnationId? LastSuccessAnsweredBy { get; init; }

    /// <summary>
    /// Why the last exchange with the peer was refused, until a pull its current incarnation answers
    /// completes (K-4, P-9). A refusal names no incarnation.
    /// </summary>
    public PeerError? LastError { get; init; }

    /// <summary>
    /// Whether the peer's refusal of this site as deregistered fences it (K-4): set when that refusal
    /// is recorded, and cleared only when a pull its current incarnation answers completes. It is
    /// apart from <see cref="LastError"/>, which the alert follows: a later refusal of another kind
    /// ends the alert, and completes no exchange, so the fence stands (decision 59, the fuzzer's
    /// n134). Never set on the row of a peer this site has deregistered (decision 153).
    /// </summary>
    public bool FencedAsDeregistered { get; init; }

    /// <summary>What the peer last acknowledged as applied, from its own pull requests (K-1, X-3).</summary>
    public ValueMap<OriginStream, Sequence> LastReportedWatermarks { get; init; } = ValueMap<OriginStream, Sequence>.Empty;

    /// <summary>
    /// The incarnation of the peer that made that report, the one its instance writes under, as its
    /// request names it. An acknowledgement counts only while this incarnation is the peer's current
    /// one as this site knows it: once it is known to be retired, the peer has acknowledged nothing
    /// until its current incarnation reports (K-1, X-3).
    /// </summary>
    public IncarnationId? WatermarksReportedBy { get; init; }

    /// <summary>
    /// The incarnation of this site that took that report. An acknowledgement counts only while it is
    /// this site's current one: a restored site counts no acknowledgement its loaded rows record, and
    /// takes the peer's next report instead (K-1, X-3).
    /// </summary>
    public IncarnationId? WatermarksRecordedUnder { get; init; }

    /// <summary>
    /// The head sequences the peer reported in the last completed pull from it, read by X-3 only
    /// behind the check of that pull (X-3, T-7).
    /// </summary>
    public ValueMap<OriginStream, Sequence> LastReportedHeads { get; init; } = ValueMap<OriginStream, Sequence>.Empty;

    /// <summary>
    /// The rule version last heard from the peer, read by X-3 only behind the check of the completed
    /// pull (P-9, X-3): its current incarnation's, or, from while this site held no <c>Site</c> row of it, that of whichever
    /// instance spoke last, which stands when the row arrives, until a message records another
    /// (K-1; decision 162).
    /// </summary>
    public int? LastReportedRuleVersion { get; init; }

    /// <summary>The minimum compatible rule version the peer reported with it (P-9).</summary>
    public int? LastReportedMinimumRuleVersion { get; init; }

    /// <summary>
    /// The incarnations the peer last reported in an exchange, as it knows them for every site: each
    /// current one with its adoption HLC, each retired one with its fence, and how far it holds each
    /// stream; with the instance that reported them, the two one value, written and replaced together
    /// (K-1; decision 165). What a report brings is merged into the site rows in the exchange that carried
    /// it (I-3, I-5); this keeps the last report for the dashboard, and the alert of pruned history is
    /// judged from it. A registration again of a peer whose <c>Site</c> row is not held leaves one entry,
    /// of the stream that instance writes under (K-4).
    /// </summary>
    public PeerReport LastReportedIncarnations { get; init; } = PeerReport.None;

    /// <summary>
    /// K-1 (decisions 102 and 168): the one thing kept of the word of an older instance of the peer, beside
    /// the report of its current incarnation and replaced by none of it: for each such instance, by
    /// the incarnation it writes under, the lowest sequence from which it serves that stream, where
    /// this site has not received every change below it. An instance's later word replaces its own
    /// entry and no other. The site raises the alert of pruned history naming the peer while it needs
    /// any change below that sequence, judged when it is asked against what it holds and the fence it
    /// knows. It acknowledges nothing, holds no retention and makes no peer current.
    /// </summary>
    public ValueMap<IncarnationId, Sequence> OlderInstancesServeFrom { get; init; } = ValueMap<IncarnationId, Sequence>.Empty;

    /// <summary>
    /// K-4: how many purges this site's retention issued since it deregistered the peer, which a
    /// request registering the peer again must acknowledge. Zero while the peer is registered.
    /// </summary>
    public long PurgedSinceDeregistered { get; init; }

    public bool IsPeer => DeregisteredAt is null;
}

/// <summary>
/// I-10 (decision 98): a stream of this site that an older instance of <paramref name="Peer"/> holds
/// other changes of, from somewhere at or below <paramref name="Sequence"/> on, the lowest it told of.
/// </summary>
public sealed record PartedStream(SiteId Peer, OriginStream Stream, Sequence Sequence);

/// <summary>
/// K-1 (decision 165): what a peer last reported of the incarnations it knows, and the incarnation that the
/// reporting instance writes under, as its message named it; none of either where no report is kept. Another
/// incarnation than that may be the one the report calls current: an instance learns that it is retired.
/// </summary>
public sealed record PeerReport(IncarnationId? GivenBy, ValueList<PeerIncarnation> Incarnations)
{
    public static PeerReport None { get; } = new(null, ValueList<PeerIncarnation>.Empty);

    /// <summary>What the instance that gave the report said of the stream it writes under.</summary>
    public PeerIncarnation? OfItsOwnStream(SiteId peer) =>
        GivenBy is { } giver ? Incarnations.FirstOrDefault(i => i.Site == peer && i.Incarnation == giver) : null;
}

/// <summary>
/// K-1 (decisions 122 and 162): the word on pruning of a peer that this site has not registered: its last
/// answer, as <see cref="ReplicationPeerRow.LastReportedIncarnations"/> keeps one, and beside it what
/// <see cref="ReplicationPeerRow.OlderInstancesServeFrom"/> keeps of older instances.
/// </summary>
public sealed record UnregisteredPeerReport(SiteId Peer, PeerReport Last, ValueMap<IncarnationId, Sequence> OlderInstancesServeFrom);

/// <summary>A change a peer named as held in its buffer for a missing dependency (I-10, decision 106).</summary>
public sealed record WaitingChange(Coordinates Coordinates, ChangeId Change);

/// <summary>
/// One incarnation as a peer reported it: current with its adoption HLC, or retired with its fence
/// (I-3 to I-5), the head of its stream as the peer holds it (I-7), and the lowest sequence of that
/// stream the peer can serve (restore step 3). A fence of zero is a fence: nothing of that
/// incarnation was accepted (I-1).
/// </summary>
public sealed record PeerIncarnation(SiteId Site, IncarnationId Incarnation, bool IsCurrent, Sequence Head)
{
    public Hlc? AdoptionHlc { get; init; }

    public Sequence? Fence { get; init; }

    /// <summary>
    /// The lowest sequence of the stream the peer can serve: the first change row it holds of it, or
    /// the sequence after what it holds where it holds no row of it, as after a seed. Absent from a
    /// report of a build that does not say it.
    /// </summary>
    public Sequence? Lowest { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public OriginStream Stream => new(Site, Incarnation);
}

/// <summary>Why the last exchange with a peer was refused.</summary>
public enum PeerError
{
    /// <summary>The peer has not registered this site (K-4): an alert, and no fence.</summary>
    NotRegistered,

    /// <summary>The peer deregistered this site (K-4).</summary>
    Deregistered,

    /// <summary>A rule version below the other side's minimum compatible one (P-9).</summary>
    RuleVersion,
}

/// <summary>
/// <c>BufferedChange</c>: a received change held until it can be judged again (D-1, D-5, D-9, T-4),
/// its row in the log beside it with no disposition. <see cref="ReceivedAt"/> and
/// <see cref="BufferedRunTime"/> are when it was first buffered, and stay while its reason changes,
/// except when it leaves a deferral for skew or unknown buffering to wait for a missing dependency:
/// they are then taken again, so that time buffered for skew or as unknown never counts towards lost
/// history (D-10). A passage from skew to unknown, or back, keeps them.
/// </summary>
public sealed record BufferedChangeRow
{
    public required ChangeId ChangeId { get; init; }

    public required SiteId OriginSite { get; init; }

    public required IncarnationId OriginIncarnation { get; init; }

    public required Sequence Sequence { get; init; }

    public required BufferReason Reason { get; init; }

    /// <summary>For <see cref="BufferReason.MissingDependencies"/>: the entities still absent.</summary>
    public required ValueSet<EntityRef> MissingDependencies { get; init; }

    public required DateTimeOffset ReceivedAt { get; init; }

    public required RunningTime BufferedRunTime { get; init; }

    public OriginStream Stream => new(OriginSite, OriginIncarnation);

    public Coordinates Coordinates => new(OriginSite, OriginIncarnation, Sequence);
}

/// <summary>
/// One entity a buffered change waits for, so that the changes waiting for an entity are found by
/// an index when it arrives instead of by reading the whole buffer (D-1).
/// </summary>
public sealed record BufferedDependencyRow
{
    public required ChangeId ChangeId { get; init; }

    public required EntityRef Dependency { get; init; }
}

/// <summary>
/// What one exchange, or one answer to the read-only incarnation call (decision 145), said of the
/// incarnations of a site whose <c>Site</c> row this site did not hold then (I-5, K-1; decision 58,
/// the fuzzer's 142): every such report is kept, numbered in the order it came for its site, and
/// merged into the row in that order, as each would have been merged had the row been held, in the
/// transaction in which the row arrives; then forgotten. Nothing else reads it.
/// </summary>
public sealed record PendingIncarnationsRow
{
    public required SiteId Site { get; init; }

    /// <summary>The report's place among those kept for its site, from 1.</summary>
    public required long Number { get; init; }

    public required ValueList<PeerIncarnation> Incarnations { get; init; }
}

/// <summary>
/// A change this site rejected, at admission or by its own rule, which the change-rejected alert
/// reports (D-7): a rejection at admission leaves no log row of its own, so it is kept here.
/// </summary>
public sealed record RejectedChangeRow
{
    public required ChangeId ChangeId { get; init; }

    public required SiteId OriginSite { get; init; }

    public required IncarnationId OriginIncarnation { get; init; }

    public required Sequence Sequence { get; init; }

    public required Hlc Hlc { get; init; }

    public required EntityKind EntityType { get; init; }

    public required EntityId EntityId { get; init; }

    public required OperationKind Operation { get; init; }

    public required RejectionReason Reason { get; init; }

    public required DateTimeOffset RejectedAt { get; init; }

    public Coordinates Coordinates => new(OriginSite, OriginIncarnation, Sequence);
}

/// <summary>Which removal of K-3 took a replicated row away (C-060).</summary>
public enum RemovalCause
{
    Purge,
    ActivityAuditRetention,
    DerivedRows,

    /// <summary>A removal no handler declared a cause for: none of the three K-3 allows.</summary>
    Other,
}

/// <summary>
/// One removal of a replicated row at this site, written by the code that stores rows whenever a
/// replicated row is deleted, with the cause its remover declared or <see cref="RemovalCause.Other"/>
/// when none did, so that no handler removes a row unrecorded. Numbered in the order recorded.
/// <para>
/// Of a revision, a version or an attachment it also keeps what a later purge of that entity needs
/// once its row is gone with its page or document and the changes that wrote it are pruned (K-1,
/// X-6, X-7): the page or document it belonged to (<see cref="Owner"/>), and for a revision or
/// version the fields of its stub (<see cref="Stub"/>): identifiers, edges, HLC and coordinates,
/// never content.
/// </para>
/// </summary>
public sealed record RowRemovalRow
{
    public required long Number { get; init; }

    public required string Table { get; init; }

    public required EntityRef Row { get; init; }

    public required RemovalCause Cause { get; init; }

    public EntityRef? PurgedEntity { get; init; }

    /// <summary>The page of a removed attachment or revision, the document of a removed version.</summary>
    public EntityRef? Owner { get; init; }

    /// <summary>JSON of the stub fields of a removed revision or version (X-6), as its row held them.</summary>
    public string? Stub { get; init; }

    /// <summary>The stub fields the record keeps, for a revision or version.</summary>
    public RevisionStub? KeptStub => Stub is { } text ? CoreJson.Deserialize<StubForm>(text).ToStub() : null;

    /// <summary>What a record of the removal of <paramref name="row"/> keeps beside it: its owner and, for a revision or version, its stub fields.</summary>
    public static (EntityRef? Owner, string? Stub) KeptOf(ReplicatedRow row) => row switch
    {
        PageRevisionRow r => (new EntityRef(EntityKind.Page, r.PageId), StubJson(new RevisionStub(
            r.Entity, new RevisionGraphFields(new EntityRef(EntityKind.Page, r.PageId), r.ParentRevisionId, r.MergedFromRevisionIds), r.Hlc, r.Origin))),
        DocumentVersionRow v => (new EntityRef(EntityKind.Document, v.DocumentId), StubJson(new RevisionStub(
            v.Entity, new RevisionGraphFields(new EntityRef(EntityKind.Document, v.DocumentId), v.ParentVersionId, v.MergedFromVersionIds), v.Hlc, v.Origin))),
        AttachmentRow a => (new EntityRef(EntityKind.Page, a.PageId), null),
        _ => (null, null),
    };

    private static string StubJson(RevisionStub stub) =>
        CoreJson.Serialize(new StubForm(stub.Revision, stub.Graph.Owner, stub.Graph.Parent, stub.Graph.MergedFrom, stub.Hlc, stub.Origin));

    private sealed record StubForm(EntityRef Revision, EntityRef Owner, EntityId? Parent, ValueSet<EntityId> MergedFrom, Hlc Hlc, Coordinates Origin)
    {
        public RevisionStub ToStub() => new(Revision, new RevisionGraphFields(Owner, Parent, MergedFrom), Hlc, Origin);
    }
}

/// <summary>
/// <c>ReplicationCursor</c>: per origin incarnation, current or retired, the received cursor and the
/// applied watermark (D-5, I-7), both zero for none (I-1), and the creation time of the change at
/// the applied watermark, from which lag is read (T-7).
/// </summary>
public sealed record ReplicationCursorRow
{
    public required SiteId OriginSite { get; init; }

    public required IncarnationId OriginIncarnation { get; init; }

    public required Sequence ReceivedSequence { get; init; }

    /// <summary>
    /// The identifier of the change received at <see cref="ReceivedSequence"/>, kept though that change
    /// is pruned since (I-10). Null where none is known, as for a cursor from before it was kept: no
    /// evidence of anything.
    /// </summary>
    public ChangeId? ReceivedChangeId { get; init; }

    public required Sequence AppliedWatermark { get; init; }

    public DateTimeOffset? AppliedCreatedAt { get; init; }

    public OriginStream Stream => new(OriginSite, OriginIncarnation);
}
