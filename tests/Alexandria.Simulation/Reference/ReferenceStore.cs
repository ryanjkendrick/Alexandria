using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Reference;

// The reference model of the convergence rules (package P0-7). A site holds only what is not a
// function of the set of changes it has received: the changes themselves, its cursors, its clock
// readings, its incarnations and its peers. Every register and projection is recomputed from that
// set each time it is asked for (see World.cs). Nothing here is derived, indexed or cached.

/// <summary>
/// The provider of the reference model: a "database" is only a key to an in-memory store; a snapshot
/// copies the store, and a restore gives a new store holding the copy.
/// </summary>
public sealed class ReferenceDatabaseProvider : ISiteDatabaseProvider
{
    public const string ProviderName = "Reference";

    private static readonly ConcurrentDictionary<string, ReferenceStore> s_stores = new();
    private static long s_last;

    public string Name => ProviderName;

    public bool RunsWritersConcurrently => false;

    internal static ReferenceStore StoreOf(SiteDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);
        return database is ReferenceDatabase reference && s_stores.TryGetValue(reference.Key, out var store)
            ? store
            : throw new ArgumentException("The database was not created by the reference provider.", nameof(database));
    }

    public Task<SiteDatabase> Create() => Task.FromResult<SiteDatabase>(Open(new ReferenceStore()));

    public Task<DatabaseSnapshot> Snapshot(SiteDatabase database) =>
        Task.FromResult<DatabaseSnapshot>(new ReferenceSnapshot(Open(StoreOf(database).Clone())));

    public Task<SiteDatabase> Restore(DatabaseSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return snapshot is ReferenceSnapshot reference
            ? Task.FromResult<SiteDatabase>(Open(StoreOf(reference.Copy).Clone()))
            : throw new ArgumentException("The snapshot was not taken by this provider.", nameof(snapshot));
    }

    private static ReferenceDatabase Open(ReferenceStore store)
    {
        var key = "reference-" + Interlocked.Increment(ref s_last).ToString(CultureInfo.InvariantCulture);
        s_stores[key] = store;
        return new ReferenceDatabase(key);
    }

    private sealed class ReferenceDatabase(string key) : SiteDatabase
    {
        public string Key { get; } = key;

        public override string Provider => ProviderName;

        public override string ConnectionString => Key;

        public override ValueTask DisposeAsync()
        {
            s_stores.TryRemove(Key, out _);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ReferenceSnapshot(SiteDatabase copy) : DatabaseSnapshot
    {
        public SiteDatabase Copy { get; } = copy;

        public override ValueTask DisposeAsync() => Copy.DisposeAsync();
    }
}

/// <summary>One change a site holds, with what the site recorded when it stored it.</summary>
internal sealed class ChangeRecord(ChangeEnvelope envelope, bool own, long arrival, DateTimeOffset storedAt, RunningTime storedRunTime)
{
    private JsonObject? _body;

    public ChangeEnvelope Envelope { get; } = envelope;

    public bool Own { get; } = own;

    /// <summary>The order in which this site stored the change: the order of arrival.</summary>
    public long Arrival { get; } = arrival;

    public DateTimeOffset StoredAt { get; } = storedAt;

    public RunningTime StoredRunTime { get; } = storedRunTime;

    /// <summary>What the site did with the change: null for its own writes and while the change waits.</summary>
    public ChangeDisposition? Disposition { get; set; }

    public StoredForm Form { get; set; } = StoredForm.Whole;

    /// <summary>
    /// The build this change was last judged under: at its arrival, and at every exchange of its site (T-4, D-9).
    /// This is the one place the model is not a pure function of the set of changes: a build is not part of
    /// the set, and a change that has joined stays joined when the build changes (Semantics.cs: the buffer is
    /// judged again in an exchange, never when a build changes).
    /// </summary>
    public SiteBuild? JudgedUnder { get; set; }

    /// <summary>A change turned away by its own rule or a no-op never counts in the set.</summary>
    public bool Excluded => Disposition is { Kind: DispositionKind.Rejected or DispositionKind.NoOpStub or DispositionKind.NoOpPurged or DispositionKind.Discarded };

    public OriginStream Stream => Envelope.Coordinates.Stream;

    /// <summary>The payload read as JSON. The payload of a change is immutable, so this is a reading, not a cache of a derived value.</summary>
    public JsonObject Body => _body ??= Envelope.Payload is { } text && JsonNode.Parse(text) is JsonObject parsed ? parsed : [];

    public ChangeRecord Copy() => new(Envelope, Own, Arrival, StoredAt, StoredRunTime) { Disposition = Disposition, Form = Form, JudgedUnder = JudgedUnder };
}

/// <summary>A registered peer (K-4): site-local.</summary>
internal sealed class PeerRecord
{
    public PeerStatus Status { get; set; } = PeerStatus.Enabled;

    public DateTimeOffset? LastSuccessAt { get; set; }

    public Dictionary<OriginStream, Sequence> Acknowledged { get; set; } = [];

    public Dictionary<OriginStream, Sequence> ReportedHeads { get; set; } = [];

    public RuleVersions? ReportedRules { get; set; }

    public bool RefusedAsNotRegistered { get; set; }

    /// <summary>P-9: the peer's rule version is below this site's minimum compatible version; cleared when an exchange succeeds.</summary>
    public bool BelowMinimum { get; set; }

    public PeerRecord Copy() => new()
    {
        Status = Status,
        LastSuccessAt = LastSuccessAt,
        Acknowledged = new(Acknowledged),
        ReportedHeads = new(ReportedHeads),
        ReportedRules = ReportedRules,
        RefusedAsNotRegistered = RefusedAsNotRegistered,
        BelowMinimum = BelowMinimum,
    };
}

/// <summary>The received cursor of one stream (D-5). The applied watermark is not stored: it is read from the set.</summary>
internal sealed record CursorRecord(Sequence Received, DateTimeOffset? AppliedCreatedAtOfSeed);

/// <summary>Everything one instance keeps. A restore or a backup copies exactly this and nothing derived.</summary>
internal sealed class ReferenceStore
{
    public List<ChangeRecord> Records { get; private set; } = [];

    public long NextArrival { get; set; }

    /// <summary>The rows a seed delivered. A seeded site has no log of what came before, so its rows enter the recomputation as they are.</summary>
    public RegisterState? BaseRows { get; set; }

    public Dictionary<OriginStream, CursorRecord> Cursors { get; private set; } = [];

    /// <summary>The current incarnation of each site and its adoption HLC (I-4, I-5).</summary>
    public Dictionary<SiteId, (IncarnationId Incarnation, Hlc Hlc)> CurrentIncarnations { get; private set; } = [];

    /// <summary>The retired map with its fences (I-3), and the site each retired incarnation belonged to.</summary>
    public Dictionary<IncarnationId, (SiteId Site, Sequence Fence)> Retired { get; private set; } = [];

    public IncarnationId? Incarnation { get; set; }

    public long OwnSequence { get; set; }

    public Hlc? LastHlc { get; set; }

    public BootId? GuardBoot { get; set; }

    public TimeSpan GuardMono { get; set; }

    public DateTimeOffset? CorroboratedWall { get; set; }

    public TimeSpan? CorroboratedSinceBoot { get; set; }

    public TimeSpan RunTimeBase { get; set; }

    public TimeSpan AwakeAtStart { get; set; }

    public bool Running { get; set; }

    public Dictionary<SiteId, PeerRecord> Peers { get; private set; } = [];

    public SiteMode Mode { get; set; } = SiteMode.Open;

    public RestoreStep? RestoreStep { get; set; }

    public Dictionary<OriginStream, Sequence> HighWaterMark { get; private set; } = [];

    /// <summary>Changes turned away at admission: they leave no log row, and the report names them.</summary>
    public List<ChangeRef> AdmissionRejections { get; private set; } = [];

    public SiteBuild? Build { get; set; }

    public ReferenceStore Clone() => new()
    {
        Records = [.. Records.Select(r => r.Copy())],
        NextArrival = NextArrival,
        BaseRows = BaseRows,
        Cursors = new(Cursors),
        CurrentIncarnations = new(CurrentIncarnations),
        Retired = new(Retired),
        Incarnation = Incarnation,
        OwnSequence = OwnSequence,
        LastHlc = LastHlc,
        GuardBoot = GuardBoot,
        GuardMono = GuardMono,
        CorroboratedWall = CorroboratedWall,
        CorroboratedSinceBoot = CorroboratedSinceBoot,
        RunTimeBase = RunTimeBase,
        AwakeAtStart = AwakeAtStart,
        Running = Running,
        Peers = Peers.ToDictionary(p => p.Key, p => p.Value.Copy()),
        Mode = Mode,
        RestoreStep = RestoreStep,
        HighWaterMark = new(HighWaterMark),
        AdmissionRejections = [.. AdmissionRejections],
        Build = Build,
    };

    /// <summary>Replaces this store's content by another's: the commit of a transaction that worked on a copy.</summary>
    public void CopyFrom(ReferenceStore other)
    {
        ArgumentNullException.ThrowIfNull(other);
        Records = other.Records;
        NextArrival = other.NextArrival;
        BaseRows = other.BaseRows;
        Cursors = other.Cursors;
        CurrentIncarnations = other.CurrentIncarnations;
        Retired = other.Retired;
        Incarnation = other.Incarnation;
        OwnSequence = other.OwnSequence;
        LastHlc = other.LastHlc;
        GuardBoot = other.GuardBoot;
        GuardMono = other.GuardMono;
        CorroboratedWall = other.CorroboratedWall;
        CorroboratedSinceBoot = other.CorroboratedSinceBoot;
        RunTimeBase = other.RunTimeBase;
        AwakeAtStart = other.AwakeAtStart;
        Running = other.Running;
        Peers = other.Peers;
        Mode = other.Mode;
        RestoreStep = other.RestoreStep;
        HighWaterMark = other.HighWaterMark;
        AdmissionRejections = other.AdmissionRejections;
        Build = other.Build;
    }
}
