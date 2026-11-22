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
}

/// <summary>A refusal: an outcome the rules require, not a failure.</summary>
public sealed record WriteRefusal(WriteRefusalKind Kind)
{
    public ReadOnlyCause? ReadOnly { get; init; }

    public static WriteRefusal ReadOnlyBecause(ReadOnlyCause cause) => new(WriteRefusalKind.ReadOnly) { ReadOnly = cause };

    public static WriteRefusal NotAdopted { get; } = new(WriteRefusalKind.NotAdopted);

    public static WriteRefusal Invalid { get; } = new(WriteRefusalKind.Invalid);
}

/// <summary>
/// The outcome of a local write: committed with its result, the changes it logged in order and the
/// one HLC of its transaction; or refused, keeping nothing.
/// </summary>
public sealed record LocalWriteOutcome<T>(T? Result, WriteRefusal? Refusal, IReadOnlyList<ChangeEnvelope> Changes, Hlc? Hlc)
{
    public bool IsCommitted => Refusal is null;

    public static LocalWriteOutcome<T> Refused(WriteRefusal refusal) => new(default, refusal, [], null);
}

/// <summary>What initialising a first site created.</summary>
public sealed record SiteBootstrapResult(EntityRef Administrator, EntityRef Jobs);

/// <summary>Where a restore or seed stands after a step of it.</summary>
public sealed record RestoreProgress(RestorePhase Phase)
{
    /// <summary>The incarnation adopted, once adoption is done.</summary>
    public IncarnationId? Incarnation { get; init; }

    public WriteRefusal? Refusal { get; init; }
}

/// <summary>An incarnation this site knows: the current one of a site with its adoption HLC, or a retired one with its fence.</summary>
public sealed record IncarnationReport(SiteId Site, IncarnationId Incarnation, bool IsCurrent, Sequence Head)
{
    public Hlc? AdoptionHlc { get; init; }

    public Sequence? Fence { get; init; }

    public OriginStream Stream => new(Site, Incarnation);
}

/// <summary>An alert the site raises. Each stands while its condition holds.</summary>
public enum SiteAlertKind
{
    ClockJumped,
    ClockUncorroborated,
    LogicalCounterExhausted,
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

    public IReadOnlyList<ReplicationPeerRow> Peers { get; init; } = [];

    public RestorePhase? RestorePhase { get; init; }

    public ValueMap<OriginStream, Sequence> HighWaterMark { get; init; } = ValueMap<OriginStream, Sequence>.Empty;

    public IReadOnlyList<SiteAlertKind> Alerts { get; init; } = [];
}
