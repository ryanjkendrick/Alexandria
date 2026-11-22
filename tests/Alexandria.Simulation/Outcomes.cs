namespace Alexandria.Simulation;

/// <summary>
/// The outcome of a local write: committed with its result, the changes it logged in order, and the
/// one HLC its transaction stamped them with (ruling N10); or refused, keeping nothing (X-2).
/// </summary>
public sealed record WriteOutcome<T>(T? Result, Refusal? Refusal, ValueList<ChangeRef> Changes)
{
    public bool IsCommitted => Refusal is null;

    /// <summary>The HLC of the write's transaction; null when refused. Several transactions have several (X-4).</summary>
    public Hlc? Hlc { get; init; }

    /// <summary>The result of a committed write; reading it from a refused write is a test error.</summary>
    public T Value => IsCommitted
        ? Result!
        : throw new InvalidOperationException($"The write was refused: {Refusal}.");
}

/// <summary>
/// Why a write was refused: an outcome the rules require, not a failure. When several apply, the
/// first in this order is given (finding H3): <see cref="RefusalKind.ReadOnly"/> or
/// <see cref="RefusalKind.NotAdopted"/>; then <see cref="RefusalKind.Purged"/>, whenever an entity in
/// the write's purge scope or among its purge references is in the purge set, whether or not its
/// rows remain; then <see cref="RefusalKind.Forbidden"/>; then <see cref="RefusalKind.Invalid"/>.
/// </summary>
public sealed record Refusal(RefusalKind Kind)
{
    /// <summary>For <see cref="RefusalKind.Purged"/>: the purged entity.</summary>
    public EntityRef? Entity { get; init; }

    /// <summary>For <see cref="RefusalKind.ReadOnly"/>: why the site is read-only.</summary>
    public ReadOnlyReason? ReadOnlyReason { get; init; }
}

public enum RefusalKind
{
    /// <summary>The site refuses all writes for now (T-5, I-8, K-4, maintenance, stopped).</summary>
    ReadOnly,

    /// <summary>A restored or seeded site has not yet adopted its new incarnation (I-9).</summary>
    NotAdopted,

    /// <summary>An entity in the write's purge scope, or one of its purge references, is purged (X-2).</summary>
    Purged,

    /// <summary>The actor may not do this, by the permissions checked at the origin (phase 1A).</summary>
    Forbidden,

    /// <summary>
    /// Ordinary validation: the target is absent or of the wrong kind, the request is malformed, or
    /// the target project is deleted here (ruling N11).
    /// </summary>
    Invalid,
}

public enum ReadOnlyReason
{
    /// <summary>The wall clock is ahead of the last HLC plus elapsed monotonic time by more than the bound (T-5).</summary>
    ClockJumped,

    /// <summary>After a reboot, the new time is more than the bound ahead and not yet corroborated (T-5, ruling N8).</summary>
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

    /// <summary>The generations whose chunk sets the puller obtained under G-8 (phase 3 over a transport).</summary>
    public ValueList<EntityRef> ChunkSetsObtained { get; init; } = ValueList<EntityRef>.Empty;
}

/// <summary>
/// What became of one change: a recorded <see cref="Disposition"/> (including
/// <see cref="DispositionKind.Replayed"/> for a change skipped as already held, and the rejections
/// made at admission), or, while it waits, its <see cref="Buffered"/> reason; exactly one of the two.
/// <see cref="MovedClock"/> says whether it advanced the receiver's HLC: every change that passed
/// the skew check does, whatever became of it afterwards (applied, merged, superseded, discarded,
/// rejected by its own rule, or buffered for an unknown type, a dependency or a generation); a
/// change turned away at admission, a no-op of X-2, a stub and a change buffered for skew do not
/// (T-3, T-4, D-7).
/// </summary>
public sealed record DeliveredChange(ChangeRef Change, ChangeType Type)
{
    public ChangeDisposition? Disposition { get; init; }

    public BufferReason? Buffered { get; init; }

    public bool MovedClock { get; init; }
}

public enum ExchangeResult
{
    Completed,

    /// <summary>The link is down, or either instance is stopped.</summary>
    Unreachable,

    /// <summary>The responder has deregistered the puller's site (K-4); the puller fenced itself.</summary>
    RefusedDeregistered,

    /// <summary>One side's rule version is below the other's minimum compatible version (P-9).</summary>
    RefusedRuleVersion,

    /// <summary>The responder does not have the puller's site registered as a peer.</summary>
    NotRegistered,

    /// <summary>
    /// The puller holds the responder's current incarnation as retired (ruling N3): it took nothing,
    /// and the responder, told so in the handshake, fenced itself (I-8).
    /// </summary>
    ResponderRetired,

    /// <summary>The responder reported the puller's incarnation as retired: the puller fenced itself (I-8) and took nothing.</summary>
    PullerRetired,

    /// <summary>The puller stopped mid-batch (<see cref="Pull.StopAfterApplying"/>); the batch rolled back.</summary>
    PullerStopped,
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
    /// <summary>The incarnation adopted, once adoption is done.</summary>
    public IncarnationId? Incarnation { get; init; }

    /// <summary>A refusal, when the state machine stopped (pruned history, or the command refused).</summary>
    public Refusal? Refusal { get; init; }
}

/// <summary>The steps of the restore state machine as observed. Semantics.cs says which exist in phase 0.</summary>
public enum RestoreStep
{
    /// <summary>Adopted, stopped before the replay (<c>StopBeforeReplay</c>): the test drives the replay with pulls.</summary>
    Adopted,

    /// <summary>Step 3 failed: the peer no longer holds history this site needs. Nothing was replayed.</summary>
    PrunedHistory,

    /// <summary>Replaying: the high-water mark is not yet reached, or something below it is buffered.</summary>
    Replaying,

    /// <summary>Phase 1A: waiting for <c>account set-password</c> for each break-glass account.</summary>
    WaitingForBreakGlassPasswords,

    Open,
    OpenIsolated,
    OpenDegraded,
}
