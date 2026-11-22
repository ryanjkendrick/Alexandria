namespace Alexandria.Simulation;

/// <summary>
/// The outcome of a local write: committed with its result and the changes it logged, or refused.
/// A refused write kept nothing it wrote in its transaction (X-2).
/// </summary>
public sealed record WriteOutcome<T>(T? Result, Refusal? Refusal, ValueList<ChangeRef> Changes)
{
    public bool IsCommitted => Refusal is null;

    /// <summary>The result of a committed write; reading it from a refused write is a test error.</summary>
    public T Value => IsCommitted
        ? Result!
        : throw new InvalidOperationException($"The write was refused: {Refusal}.");
}

/// <summary>Why a write was refused: an outcome the rules require, not a failure.</summary>
public sealed record Refusal(RefusalKind Kind)
{
    /// <summary>For <see cref="RefusalKind.Purged"/>: the purged entity in the write's scope or references.</summary>
    public EntityRef? Entity { get; init; }

    /// <summary>For <see cref="RefusalKind.ReadOnly"/>: why the site is read-only.</summary>
    public ReadOnlyReason? ReadOnlyReason { get; init; }
}

public enum RefusalKind
{
    /// <summary>An entity in the write's purge scope, or one of its purge references, is purged (X-2).</summary>
    Purged,

    /// <summary>The site refuses all writes for now (T-5, I-8, K-4, maintenance).</summary>
    ReadOnly,

    /// <summary>A restored or seeded site has not yet adopted its new incarnation (I-9).</summary>
    NotAdopted,

    /// <summary>Ordinary validation: the target is absent here, of the wrong kind, or the request is malformed.</summary>
    Invalid,

    /// <summary>The actor may not do this, by the permissions checked at the origin.</summary>
    Forbidden,
}

public enum ReadOnlyReason
{
    /// <summary>The wall clock is ahead of the last HLC plus elapsed monotonic time by more than the bound (T-5).</summary>
    ClockJumped,

    /// <summary>After a reboot, the new time is not yet corroborated (T-5).</summary>
    ClockUncorroborated,

    /// <summary>The logical counter would overflow (T-5).</summary>
    LogicalCounterExhausted,

    /// <summary>This instance learned that its incarnation is retired (I-8).</summary>
    IncarnationRetired,

    /// <summary>The peer answered with the deregistration refusal (K-4).</summary>
    DeregisteredByPeer,

    /// <summary>The site is in maintenance mode during a restore or seed.</summary>
    Maintenance,

    /// <summary>The instance is stopped.</summary>
    Stopped,
}

/// <summary>What one pull exchange did: its result, and the disposition of every change it brought.</summary>
public sealed record DeliveryReport(
    SiteRef Puller,
    SiteRef Responder,
    ExchangeResult Result,
    ValueList<DeliveredChange> Delivered)
{
    /// <summary>Buffered changes that applied during this exchange because something they waited for arrived.</summary>
    public ValueList<DeliveredChange> AppliedFromBuffer { get; init; } = ValueList<DeliveredChange>.Empty;

    /// <summary>The blobs the puller fetched in this exchange (a stub names none, X-2).</summary>
    public ValueSet<ContentHash> BlobsFetched { get; init; } = ValueSet<ContentHash>.Empty;

    /// <summary>The generations whose chunk sets the puller obtained under G-8.</summary>
    public ValueList<EntityRef> ChunkSetsObtained { get; init; } = ValueList<EntityRef>.Empty;
}

public sealed record DeliveredChange(ChangeRef Change, ChangeType Type, ApplyDisposition Disposition)
{
    public BufferReason? BufferReason { get; init; }
}

public enum ExchangeResult
{
    Completed,

    /// <summary>The link is down or the responder is stopped.</summary>
    Unreachable,

    /// <summary>The responder has deregistered the puller (K-4).</summary>
    RefusedDeregistered,

    /// <summary>One side's rule version is below the other's minimum compatible version (P-9).</summary>
    RefusedRuleVersion,

    /// <summary>The responder does not have the puller registered as a peer.</summary>
    NotRegistered,

    /// <summary>The puller stopped mid-batch (<see cref="Pull.StopAfterApplying"/>).</summary>
    PullerStopped,
}

/// <summary>What the receiver did with one change.</summary>
public enum ApplyDisposition
{
    /// <summary>Applied and won, or created what it creates.</summary>
    Applied,

    /// <summary>Applied as superseded: a register already held a higher HLC (R-1).</summary>
    Superseded,

    /// <summary>A recorded no-op because an entity in its purge scope is purged (X-2).</summary>
    NoOpPurged,

    /// <summary>A stub, a recorded no-op wherever it is received (X-2).</summary>
    NoOpStub,

    /// <summary>Already seen by <c>Change.Id</c> (D-7).</summary>
    SkippedSeen,

    /// <summary>The row is present with the same origin coordinates (D-7 case 1).</summary>
    SkippedReplay,

    /// <summary>An independent creation of a derived-id row, resolved by its row's rule (D-7 case 2, N-2, G-3, G-4).</summary>
    Resolved,

    /// <summary>Held in the buffer; see the buffer reason (D-1, D-4, D-9, T-4).</summary>
    Buffered,

    /// <summary>Discarded and recorded by a step of D-4.</summary>
    Discarded,

    /// <summary>Rejected and reported as a fault (D-7 case 3, R-5).</summary>
    Rejected,

    /// <summary>A purge merged into the purge set (X-1).</summary>
    Merged,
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

/// <summary>Where a restore or seed ended, with the instance it produced.</summary>
public sealed record RestoreReport(SiteRef Instance, RestoreStep Step)
{
    /// <summary>The incarnation adopted, once step 2 is done.</summary>
    public IncarnationId? Incarnation { get; init; }

    /// <summary>A refusal, when the state machine stopped (pruned history, or the command refused).</summary>
    public Refusal? Refusal { get; init; }
}

/// <summary>The steps of the restore state machine (backup document) as observed.</summary>
public enum RestoreStep
{
    Loaded,
    Adopted,
    PrunedHistory,
    Replaying,
    WaitingForBreakGlassPasswords,
    Open,
    OpenIsolated,
    OpenDegraded,
}
