namespace Alexandria.Core.Storage;

/// <summary>Where a job stands. There is no "paused": the site's mode pauses every job.</summary>
public enum JobStatus
{
    /// <summary>Waiting for a worker, from the start or after an attempt that failed in a way that may pass.</summary>
    Queued,

    Running,

    Succeeded,

    /// <summary>Final: the last permitted attempt failed.</summary>
    Failed,
}

/// <summary>
/// <c>Job</c>: one entry of the site's work queue, site-local. A lease, and the time before which a job
/// is not to run, are readings of the running-time counter (K-2), so that a wall clock that was wrong
/// when they were written holds no job. Each acquisition raises <see cref="LeaseToken"/>, which fences a
/// worker that outlived its lease.
/// </summary>
public sealed record JobRow
{
    public required EntityId Id { get; init; }

    /// <summary>The kind of work, as a code.</summary>
    public required string Type { get; init; }

    /// <summary>JSON that holds identifiers only.</summary>
    public required string Payload { get; init; }

    public required JobStatus Status { get; init; }

    public string? LeaseOwner { get; init; }

    public required long LeaseToken { get; init; }

    public RunningTime? LeaseExpiresRunTime { get; init; }

    public required int Attempts { get; init; }

    public required RunningTime RunAfterRunTime { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? FinishedAt { get; init; }

    /// <summary>A code from a fixed list, never a message or a text; null where there is none.</summary>
    public string? Error { get; init; }
}
