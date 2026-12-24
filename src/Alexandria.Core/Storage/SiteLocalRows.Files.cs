namespace Alexandria.Core.Storage;

// The site-local rows over the blob store (R-7, K-5): which bytes this site holds, what keeps them from
// being collected, and where each backup stands. Never in a seed and never replicated.

/// <summary>
/// <c>Blob</c>: a row exists exactly when this site holds the bytes and has verified their hash. A blob
/// is condemned on both clocks of K-2, and its grace period has passed only when both say so (K-5).
/// </summary>
public sealed record BlobRow
{
    public required ContentHash Hash { get; init; }

    public required long SizeBytes { get; init; }

    public required string MediaType { get; init; }

    public required DateTimeOffset StoredAt { get; init; }

    /// <summary>When the first phase of the collection, or an expunge, condemned it; null while it is not condemned.</summary>
    public DateTimeOffset? CondemnedAt { get; init; }

    /// <summary>The same moment on the running-time counter.</summary>
    public RunningTime? CondemnedRunTime { get; init; }

    /// <summary>An expunge condemned it, so no grace period is waited for (X-7); cleared with the condemnation.</summary>
    public required bool WithoutGrace { get; init; }

    /// <summary>Set by the transaction that makes the final decision to delete; whoever finds it set treats the blob as absent.</summary>
    public DateTimeOffset? SweepingAt { get; init; }
}

/// <summary>What pins a blob against collection.</summary>
public enum BlobPinOwner
{
    Backup,
    Prefetch,
    Upload,
    SeedExport,
}

/// <summary><c>BlobPin</c>: one blob held by one owner. It has expired only when both clocks have passed it (K-5).</summary>
public sealed record BlobPinRow
{
    public required BlobPinOwner OwnerKind { get; init; }

    public required EntityId OwnerId { get; init; }

    public required ContentHash BlobHash { get; init; }

    public required DateTimeOffset ExpiresAt { get; init; }

    public required RunningTime ExpiresRunTime { get; init; }
}

/// <summary>Where a backup stands. Every step is a write, and no lapse of time stands for one (K-5).</summary>
public enum BackupStep
{
    /// <summary>Committed before the snapshot; no blob is swept while a record stands here.</summary>
    Barrier,

    /// <summary>Written in the transaction that writes the pins.</summary>
    Pinned,

    /// <summary>The manifest is written and verified.</summary>
    Completed,

    /// <summary>The backup gave up, or was given up.</summary>
    Failed,
}

/// <summary><c>BackupRecord</c>: one backup taken at this site, with the lease it runs under, counted on the running time (K-2).</summary>
public sealed record BackupRecordRow
{
    public required EntityId Id { get; init; }

    public required BackupStep Step { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public required RunningTime StartedRunTime { get; init; }

    /// <summary>Set with the barrier, renewed while the backup runs, and left as it is when it ends.</summary>
    public required RunningTime LeaseExpiresRunTime { get; init; }

    public DateTimeOffset? CompletedAt { get; init; }

    public required string Location { get; init; }

    /// <summary>The SHA-256 of the manifest file; null until it is written.</summary>
    public ContentHash? Manifest { get; init; }

    public required bool Verified { get; init; }
}
