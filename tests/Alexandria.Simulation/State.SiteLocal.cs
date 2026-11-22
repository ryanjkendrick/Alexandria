namespace Alexandria.Simulation;

/// <summary>
/// One site's replication machinery: mode, clocks, incarnations and fences, cursors, the buffer
/// and its peers. Site-local; two sites are not expected to agree on it.
/// </summary>
public sealed record ReplicationState(
    SiteId Site,
    SiteRef Instance,
    SiteMode Mode,
    IncarnationId CurrentIncarnation,
    ClockReadings Clocks,
    RuleVersions Rules,
    SiteBuild Build)
{
    /// <summary>Why writes are refused, when they are.</summary>
    public ReadOnlyReason? ReadOnly { get; init; }

    /// <summary>The HLC of the site's last stamped write or applied change (T-3).</summary>
    public Hlc? LastHlc { get; init; }

    /// <summary>Every incarnation of every site this site knows, with adoption HLC and fence (I-3 to I-5).</summary>
    public ValueList<KnownIncarnation> Incarnations { get; init; } = ValueList<KnownIncarnation>.Empty;

    /// <summary>Per origin incarnation, current and retired, the site's own retired ones included (D-5, I-7).</summary>
    public ValueMap<OriginStream, StreamCursor> Cursors { get; init; } = ValueMap<OriginStream, StreamCursor>.Empty;

    public ValueList<BufferEntry> Buffer { get; init; } = ValueList<BufferEntry>.Empty;

    public ValueList<PeerView> Peers { get; init; } = ValueList<PeerView>.Empty;

    /// <summary>Where a restore or seed state machine stands, while one is in progress or after it ended.</summary>
    public RestoreStep? RestoreStep { get; init; }
}

public enum SiteMode
{
    Open,
    Maintenance,
    OpenIsolated,
    OpenDegraded,
    Stopped,
}

/// <summary>A site's clocks as it reads them now.</summary>
public sealed record ClockReadings(
    DateTimeOffset WallClock,
    BootId Boot,
    TimeSpan SinceBoot,
    RunningTime RunningTime,
    bool OperatingSystemSynchronised);

/// <summary>An incarnation known to a site: a candidate, the current one, or retired with its fence.</summary>
public sealed record KnownIncarnation(SiteId Site, IncarnationId Incarnation, bool IsCurrent)
{
    public Hlc? AdoptionHlc { get; init; }

    /// <summary>Present when retired (I-2, I-3).</summary>
    public Sequence? Fence { get; init; }

    /// <summary>The head sequence last reported for it.</summary>
    public Sequence? HeadSequence { get; init; }
}

/// <summary>The two cursors of D-5 for one origin incarnation.</summary>
public sealed record StreamCursor(Sequence Received, Sequence Applied);

/// <summary>A buffered change and why it waits.</summary>
public sealed record BufferEntry(ChangeRef Change, ChangeType Type, BufferReason Reason, DateTimeOffset ReceivedAt)
{
    public ValueSet<EntityRef> MissingDependencies { get; init; } = ValueSet<EntityRef>.Empty;

    /// <summary>For a <c>PublishEmbeddings</c>: the step of D-4 it waits at (2 or 9).</summary>
    public int? EmbeddingStep { get; init; }

    /// <summary>D-10: the purge, buffered as unknown, that names an entity this change waits for.</summary>
    public ChangeRef? WaitingForPurge { get; init; }
}

/// <summary>A registered peer as this site sees it (K-4, X-3).</summary>
public sealed record PeerView(SiteId Peer, PeerStatus Status)
{
    public DateTimeOffset? LastSuccessAt { get; init; }

    /// <summary>What the peer last acknowledged as applied (<c>LastReportedWatermarks</c>).</summary>
    public ValueMap<OriginStream, Sequence> AcknowledgedWatermarks { get; init; } = ValueMap<OriginStream, Sequence>.Empty;

    /// <summary>The head sequences the peer reported in the last completed pull.</summary>
    public ValueMap<OriginStream, Sequence> ReportedHeads { get; init; } = ValueMap<OriginStream, Sequence>.Empty;

    /// <summary>X-3's "current" condition as this site evaluates it now.</summary>
    public bool IsCurrent { get; init; }
}

public enum PeerStatus
{
    Enabled,
    Disabled,
    Deregistered,
}

/// <summary>
/// Derived rows a site keeps by its own predicate (G-6) and the site-local decisions about them. Not
/// claimed to converge, except that vectors two sites both hold for a chunk and space have the same
/// origin (G-4).
/// </summary>
public sealed record DerivedDataState
{
    /// <summary>Per generation row: whether this site holds its chunks, and under which hash (G-6, G-8).</summary>
    public ValueMap<EntityId, HeldGeneration> Generations { get; init; } = ValueMap<EntityId, HeldGeneration>.Empty;

    public ValueMap<ChunkInSpace, EmbeddingView> Embeddings { get; init; } = ValueMap<ChunkInSpace, EmbeddingView>.Empty;

    /// <summary>Per source and space: the semantically active generation here (P-8, G-6).</summary>
    public ValueMap<SourceInSpace, EntityRef> SemanticallyActive { get; init; } = ValueMap<SourceInSpace, EntityRef>.Empty;

    /// <summary>What the reconciler has queued for local embedding (G-7).</summary>
    public ValueSet<SourceInSpace> DueForLocalEmbedding { get; init; } = ValueSet<SourceInSpace>.Empty;

    /// <summary>The role each space has here, and the profile run for it.</summary>
    public ValueMap<EntityId, SpaceAtSite> Spaces { get; init; } = ValueMap<EntityId, SpaceAtSite>.Empty;
}

public sealed record HeldGeneration(EntityRef Generation, bool ChunksPresent, bool FullTextIndexed)
{
    /// <summary>The hash of the chunks held, when they are.</summary>
    public ContentHash? ChunksHash { get; init; }
}

/// <summary>One stored vector (an <c>Embedding</c> row).</summary>
public sealed record EmbeddingView(EntityId Chunk, EntityRef Space, SiteId OriginSiteId, ContentHash OutputHash, ContentHash Vector);

public sealed record SpaceAtSite(EntityRef Space, EntityRef Profile, EmbeddingSpaceRole Role);

public readonly record struct SourceInSpace(EntityRef Source, EntityRef Space) : IComparable<SourceInSpace>
{
    public int CompareTo(SourceInSpace other)
    {
        var bySource = Source.CompareTo(other.Source);
        return bySource != 0 ? bySource : Space.CompareTo(other.Space);
    }
}

public readonly record struct ChunkInSpace(EntityId Chunk, EntityRef Space) : IComparable<ChunkInSpace>
{
    public int CompareTo(ChunkInSpace other)
    {
        var byChunk = Chunk.CompareTo(other.Chunk);
        return byChunk != 0 ? byChunk : Space.CompareTo(other.Space);
    }
}

// ---- The replicated model, for the schema checks -----------------------------------------------

/// <summary>
/// The replicated model as the product's own metadata describes it: tables and the role of every
/// column, how each change type's purge scope is formed, and every handler path that removes a
/// replicated row. The schema-check cases assert over this.
/// </summary>
public sealed record ReplicatedModelDescription(
    ValueList<TableDescription> Tables,
    ValueList<ChangeTypeDescription> ChangeTypes,
    ValueList<RowRemovalDescription> Removals);

public sealed record TableDescription(string Name, bool IsReplicated, IdentityKind Identity, ValueList<ColumnDescription> Columns)
{
    public RelationDescription? Relation { get; init; }
}

public sealed record ColumnDescription(string Name, ColumnRole Role)
{
    /// <summary>The column holds a collection whose members each grant an access or permit a flow (R-8).</summary>
    public bool Grants { get; init; }
}

public enum ColumnRole
{
    Key,
    Coordinates,
    Register,
    FieldClocks,
    GrowOnlySet,
    History,
    Reference,
    Projection,
    Payload,
    ListRegister,
    StubFlag,
    Count,
    SiteFact,
}

public enum IdentityKind
{
    /// <summary>A UUID v7 made at the origin (N-1).</summary>
    Random,

    /// <summary>Derived from what the row is or relates (N-2).</summary>
    Derived,

    /// <summary>Keyed by another row's identifier (one row per project, per profile, per key).</summary>
    KeyedByOwner,
}

/// <summary>What a relation row's identifier is derived from, and its removal register and removed value (R-3).</summary>
public sealed record RelationDescription(ValueList<string> DerivedFrom, string RemovalColumn, string RemovedValue);

/// <summary>A change type and the row of the X-9 table that forms its purge scope.</summary>
public sealed record ChangeTypeDescription(ChangeType Type, PurgeScopeRow ScopeRow);

/// <summary>The rows of the X-9 table.</summary>
public enum PurgeScopeRow
{
    Project,
    ProjectMembershipOrPolicy,
    PageOrDocument,
    RevisionOrVersion,
    Attachment,
    DerivedData,
    LabelAssignment,
    ConversationOrMessage,
    Purge,
    Empty,
}

/// <summary>A path by which a handler removes a replicated row, and which removal of K-3 it is.</summary>
public sealed record RowRemovalDescription(string Handler, string Table, RemovalKind Kind);

public enum RemovalKind
{
    Purge,
    ActivityAuditRetention,
    DerivedRows,
    Other,
}
