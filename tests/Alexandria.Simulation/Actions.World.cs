namespace Alexandria.Simulation;

// ---- Administration --------------------------------------------------------------------------

/// <summary>
/// Registers, enables, disables or deregisters a peer at a site (K-4). Deregistering reports how
/// many of the peer's changes have not been received; it is audited.
/// </summary>
public sealed record ConfigurePeer(SiteRef Site, EntityRef Actor, SiteRef Peer, PeerAction Action)
    : SiteWrite<PeerResult>(Site, Actor);

public enum PeerAction
{
    Register,
    Enable,
    Disable,
    Deregister,
}

public sealed record PeerResult(long UnreceivedChanges);

/// <summary>The audited <c>accept-skew</c> override for a deferred origin, run at the deferring site (T-6).</summary>
public sealed record AcceptSkew(SiteRef Site, EntityRef Actor, SiteRef Origin) : SiteWrite<Done>(Site, Actor);

/// <summary>
/// Runs one pass of a site's background job now, to completion. Jobs never run on their own in
/// the simulation: time passing does nothing until a test runs the job.
/// </summary>
public sealed record RunJob(SiteRef Site, SiteJob Job) : SimulationAction<JobReport>;

public enum SiteJob
{
    /// <summary>Issues the purges X-3 allows, one transaction each (X-4).</summary>
    Retention,

    /// <summary>Prunes change rows K-1 allows.</summary>
    ChangeLogPruning,

    /// <summary>Removes the chunks of generations G-6 no longer keeps.</summary>
    ChunkCollection,

    /// <summary>Removes vectors of sources no longer embeddable and decides what is due for local embedding (G-5, G-7).</summary>
    EmbeddingReconciler,
}

/// <summary>
/// Replaces the build a site instance runs, as an upgrade or a downgrade does: its rule versions,
/// the change types it does not know and its removal versions (P-9, D-9). A raised rule version
/// runs the re-projection step.
/// </summary>
public sealed record SetBuild(SiteRef Site, SiteBuild Build) : SimulationAction<Done>;

// ---- Clocks ----------------------------------------------------------------------------------

/// <summary>Moves one site's clocks, or every site's when <paramref name="Site"/> is null.</summary>
public sealed record ChangeClock(SiteRef? Site, ClockStep Step) : SimulationAction<Done>;

/// <summary>
/// A step of a site's clocks. A site has three: the wall clock, the suspend-counting monotonic
/// clock of the current boot, and the running-time counter of K-2 kept from it while the service
/// runs. Each step says which of them move.
/// </summary>
public abstract record ClockStep
{
    private ClockStep()
    {
    }

    /// <summary>Time passes with the service running: all three advance together.</summary>
    public sealed record Elapse(TimeSpan Duration) : ClockStep;

    /// <summary>The wall clock alone jumps, forward or backward, while the service runs (T-5).</summary>
    public sealed record JumpWallClock(TimeSpan Offset) : ClockStep;

    /// <summary>The wall clock alone is set to a value.</summary>
    public sealed record SetWallClock(DateTimeOffset Value) : ClockStep;

    /// <summary>
    /// The machine is suspended: the wall clock and the monotonic clock advance. Whether the
    /// running-time counter counts the interval is open (see the coverage file, rule questions).
    /// </summary>
    public sealed record Suspend(TimeSpan Duration) : ClockStep;

    /// <summary>The service stops and starts within one boot: the boot and its evidence survive (T-5).</summary>
    public sealed record RestartService(TimeSpan Downtime) : ClockStep;

    /// <summary>
    /// The machine reboots: a new boot, the monotonic clock starts again, the running-time counter
    /// does not advance for <paramref name="Downtime"/>, and the wall clock comes back
    /// <paramref name="Downtime"/> later plus <see cref="WallClockError"/>. Corroboration (T-5) is
    /// the operating system's flag here and, separately, the peer's clock on the next handshake.
    /// </summary>
    public sealed record Reboot(TimeSpan Downtime, bool OperatingSystemSynchronised) : ClockStep
    {
        public TimeSpan WallClockError { get; init; }
    }

    /// <summary>The operating system's synchronised flag changes.</summary>
    public sealed record SetOperatingSystemSynchronised(bool IsSynchronised) : ClockStep;
}

// ---- Network and delivery --------------------------------------------------------------------

/// <summary>Brings the link between two sites up or down (partition and heal). Links start as the world says.</summary>
public sealed record SetLink(SiteRef A, SiteRef B, bool IsUp) : SimulationAction<Done>
{
    public static SetLink Partition(SiteRef a, SiteRef b) => new(a, b, false);

    public static SetLink Heal(SiteRef a, SiteRef b) => new(a, b, true);
}

/// <summary>
/// One pull exchange, as the product's puller makes it: the handshake (protocol and rule versions,
/// the responder's wall clock, every incarnation it knows with head sequences, adoption HLCs and
/// fences, the puller's applied watermarks as its acknowledgement), then the selected changes,
/// with their blobs, applied in batches, then any generation chunk sets the puller asks for under
/// G-8 and the peer holds under the recorded hash. Changes of one origin incarnation are always applied in
/// sequence order (T-1, D-7): naming a change delivers whatever of its stream precedes it first.
/// The order across streams is the test's to choose.
/// </summary>
public sealed record Pull(SiteRef Puller, SiteRef Responder, PullSelection Selection) : SimulationAction<DeliveryReport>
{
    /// <summary>The batch limit of the pull; null is the product's default.</summary>
    public int? BatchSize { get; init; }

    /// <summary>Each batch is delivered and applied a second time, as after a lost acknowledgement (D-7).</summary>
    public bool DeliverTwice { get; init; }

    /// <summary>
    /// The puller's instance stops after applying this many changes of a batch, before the batch
    /// commits, as a crash does. <see cref="StartInstance"/> brings it back (D-7).
    /// </summary>
    public int? StopAfterApplying { get; init; }

    public static Pull Everything(SiteRef puller, SiteRef responder) => new(puller, responder, new PullSelection.Everything());
}

public abstract record PullSelection
{
    private PullSelection()
    {
    }

    /// <summary>Every stream the responder holds, to its head.</summary>
    public sealed record Everything : PullSelection;

    /// <summary>The handshake only: incarnations, fences, clocks and acknowledgements, no changes.</summary>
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
/// Every connected pair of peers pulls from each other until an exchange brings nothing new, or
/// until <see cref="MaxRounds"/>. Buffered changes that cannot apply stay buffered.
/// </summary>
public sealed record Settle : SimulationAction<ValueList<DeliveryReport>>
{
    public int MaxRounds { get; init; } = 100;
}

/// <summary>
/// Delivers to a site a change that no correct stream would carry, built from an existing change:
/// a faulty or hostile peer (D-7 case 3, R-5), or a replay with other coordinates. It is applied
/// outside any stream's order and does not move a cursor.
/// </summary>
public sealed record DeliverForged(SiteRef Receiver, ChangeRef Original, Forgery Forgery) : SimulationAction<DeliveryReport>;

public abstract record Forgery
{
    private Forgery()
    {
    }

    /// <summary>A new change id naming the same row with altered content, at the original's coordinates or not.</summary>
    public sealed record OtherContent(bool KeepCoordinates) : Forgery;

    /// <summary>A new change id naming the same row with the same content at other coordinates.</summary>
    public sealed record OtherCoordinates(Coordinates Coordinates) : Forgery;

    /// <summary>
    /// The same change under a new id, also depending on an entity that will never arrive: the
    /// shape lost history takes (D-10) without building the loss it comes from.
    /// </summary>
    public sealed record ExtraDependency(EntityRef Dependency) : Forgery;
}

// ---- Backup, restore, seed, instances --------------------------------------------------------

/// <summary>Takes a backup of a site instance: database with its change log, counters and cursors.</summary>
public sealed record TakeBackup(SiteRef Site) : SimulationAction<BackupRef>;

/// <summary>
/// Runs the restore state machine from a backup into a new instance of the backed-up site. Isolated
/// unless <see cref="Rejoin"/>; the peer is reachable or not as the links say. With
/// <see cref="ReplaceInstance"/> the earlier instance is stopped first; without it the earlier
/// instance keeps running (a stale instance, I-8) and two restores of one backup may coexist (I-5).
/// </summary>
public sealed record RestoreBackup(BackupRef Backup) : SimulationAction<RestoreReport>
{
    public bool Rejoin { get; init; }

    public bool KeepSiteCredentials { get; init; }

    public bool ReplaceInstance { get; init; } = true;

    /// <summary>With <see cref="Rejoin"/> and the peer unreachable: the operator's acknowledgement to open degraded.</summary>
    public bool OpenDegradedIfUnreachable { get; init; }

    /// <summary>
    /// The wall-clock offset of the machine the new instance runs on, from world time. Null keeps the
    /// replaced instance's clocks (same machine) or, without replacement, uses world time.
    /// </summary>
    public TimeSpan? WallClockOffset { get; init; }
}

/// <summary>
/// <c>replication enable</c> after an isolated restore: the read-only incarnation call, a fresh
/// incarnation if the peer holds a higher one (I-6), the pruned-history check, replay, open.
/// </summary>
public sealed record EnableReplication(SiteRef Site) : SimulationAction<RestoreReport>;

/// <summary>Takes a seed export at a site: replicated tables only, with the cursors a new site starts from.</summary>
public sealed record ExportSeed(SiteRef Exporter) : SimulationAction<SeedRef>;

/// <summary>Creates a site instance from a seed export (a new site or a rebuilt one) and catches up.</summary>
public sealed record SeedSite(SeedRef Seed, SeedTarget Target) : SimulationAction<RestoreReport>
{
    /// <summary>The wall-clock offset of the seeded instance's machine, from world time.</summary>
    public TimeSpan? WallClockOffset { get; init; }
}

public abstract record SeedTarget
{
    private SeedTarget()
    {
    }

    public sealed record NewSite(string Name) : SeedTarget;

    public sealed record Rebuild(SiteRef Site) : SeedTarget;
}

/// <summary>Stops an instance, as a crash or a shutdown does.</summary>
public sealed record StopInstance(SiteRef Site) : SimulationAction<Done>;

/// <summary>Starts a stopped instance within the same boot (a service restart).</summary>
public sealed record StartInstance(SiteRef Site) : SimulationAction<Done>;

// ---- Races -----------------------------------------------------------------------------------

/// <summary>
/// Two actions to run against each other. <see cref="Prepare"/> builds the state for one repetition
/// and returns the two actions; <see cref="Verify"/>, if given, inspects the world after each
/// repetition and throws to fail it.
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

/// <summary>One repetition: the interleaving the scheduler chose, described, and both outcomes.</summary>
public sealed record RaceRun<TFirst, TSecond>(int Repetition, string Schedule, TFirst First, TSecond Second);

public sealed record RaceReport<TFirst, TSecond>(ValueList<RaceRun<TFirst, TSecond>> Runs);
