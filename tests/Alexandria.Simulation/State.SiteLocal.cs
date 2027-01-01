using ChunkContent = Alexandria.Core.Storage.ChunkContent;

namespace Alexandria.Simulation;

/// <summary>
/// One instance's replication machinery: mode, clocks, incarnations and fences, cursors, the
/// buffer and its peers. Site-local; two sites are not expected to agree on it. Its
/// <see cref="CurrentIncarnation"/> is the incarnation this instance writes under, or wrote under
/// before it was fenced (I-8).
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

    /// <summary>
    /// The site's HLC: the highest it stamped or took from a received change that passed the skew
    /// check, applied or not (T-3; ruling N1 says which changes move it).
    /// </summary>
    public Hlc? LastHlc { get; init; }

    /// <summary>
    /// Every incarnation of every site this instance knows: the current one of each site, where
    /// one is current, with its adoption HLC, and the retired ones with their fences (I-3 to I-5;
    /// ruling M3). None of a site is current when a request retired its incarnation before the
    /// site's new one is known (I-5). A fenced instance lists its own incarnation as retired, with
    /// the raised fence (I-8).
    /// </summary>
    public ValueList<KnownIncarnation> Incarnations { get; init; } = ValueList<KnownIncarnation>.Empty;

    /// <summary>Per origin incarnation, current and retired, the site's own retired ones included (D-5, I-7).</summary>
    public ValueMap<OriginStream, StreamCursor> Cursors { get; init; } = ValueMap<OriginStream, StreamCursor>.Empty;

    /// <summary>
    /// Where this site's log of each stream starts (K-1, decision 122), of its own streams and of its peer's, current
    /// and retired. A stream that the site has written or received from its first change, and of which it has pruned
    /// nothing, has none and is not listed.
    /// </summary>
    public ValueMap<OriginStream, LogStart> LogStarts { get; init; } = ValueMap<OriginStream, LogStart>.Empty;

    public ValueList<BufferEntry> Buffer { get; init; } = ValueList<BufferEntry>.Empty;

    public ValueList<PeerView> Peers { get; init; } = ValueList<PeerView>.Empty;

    /// <summary>
    /// Where a restore or seed state machine stands, while one is in progress or after it ended. A
    /// load whose adoption was refused shows `Replaying`, as its report does, until an adoption
    /// succeeds.
    /// </summary>
    public RestoreStep? RestoreStep { get; init; }

    /// <summary>
    /// The high-water mark a restore's replay drains to, captured when the replay began. While the mark
    /// is pending (I-6) it shows nothing: because the peer was out of reach, because only an instance answered that
    /// the site knows to be an older one of its peer, or because the instance that gave the mark is known to be one
    /// since; a mark shown before is then shown no more, from the moment the site learns it, until another is captured.
    /// To learn that makes a mark pending only at a restore that has not opened yet: one that has opened goes on showing the
    /// mark it opened on. A mark that was pending when the restore opened, degraded, stays so, and is not shown afterwards
    /// either. A seed shows the mark its exporter gave, whichever instance that was and whatever the site learns of it
    /// (decision 146), until that mark falls, as I-7 has it. It shows the mark once captured. An isolated
    /// restore captures none (ruling of P0-17, findings 60 and 66). Once an answer gives the marks,
    /// they are what it said, whether or not the same answer retires the instance's
    /// incarnation: the instance then ends fenced and replaying with the marks shown (decision 55, finding 131).
    /// A captured mark names every stream the site then keeps a cursor for; a stream of which nothing
    /// was received is named at zero. A mark falls with the report of the peer's current incarnation where that
    /// reports less of a stream than the mark asks for, no longer reports it, or reports it without knowing its
    /// incarnation: to what it reports, or to nothing, and never below what the site has received (I-7, decision 154).
    /// It does not fall while the site holds no <c>Site</c> row of the peer, nor in the transaction that applies that
    /// row, but with the next such report (K-1).
    /// </summary>
    public ValueMap<OriginStream, Sequence> HighWaterMark { get; init; } = ValueMap<OriginStream, Sequence>.Empty;
}

public enum SiteMode
{
    Open,

    /// <summary>A restore or seed between adoption and <see cref="CompleteRestore"/>.</summary>
    Maintenance,

    OpenIsolated,
    OpenDegraded,
    Stopped,

    /// <summary>
    /// The instance has gone back (I-10) and stopped for good: it goes on serving readers, refuses
    /// every write (<see cref="ReadOnlyReason.GoneBack"/>, or not adopted where it adopted nothing),
    /// takes part in no exchange, so that whatever calls it finds it out of reach, purges and prunes
    /// nothing, and raises <see cref="AlertKind.GoneBack"/>. Its incarnation is not retired by this,
    /// and it lists it as it did: the restore or seed that replaces it retires it. A restore that
    /// stopped for it shows this mode too, with <see cref="RestoreStep.GoneBack"/>. Stopped and started
    /// again, it is in this mode again: nothing lifts it.
    /// </summary>
    GoneBack,
}

/// <summary>
/// An instance's clocks as it reads them now: the wall clock, the two monotonic readings of the
/// current boot (ruling Q6), the running-time counter, the operating system's flag as the machine
/// reports it, which the site reads only while a time awaits corroboration (T-5), and the
/// wall-clock and suspend-counting readings taken at the last corroboration: a first start, a time
/// accepted after a reboot, or an exchange whose peer's clock agreed (T-5, T-8; rulings Q5, M4).
/// The running-time counter is stored with every transaction the site commits and when its service
/// stops, and a backup holds it as last stored: time a site ran without committing anything before a
/// backup is not counted after a restore, which delays removals and loses nothing, and no reading the
/// restored site holds exceeds its counter (K-2; ruling of P0-17, finding 72). A job that runs to its end
/// commits, whether it found anything to do or nothing, an exchange commits each of its steps that
/// records anything (a refusal recorded included), and a local write that is not refused but keeps
/// nothing commits too, and so does a change of build that carries the re-projection step (decision
/// 76); each stores the counter. A change of build that leaves the rule version of the stored
/// projections as it is commits nothing. A write that is refused stores nothing, nor does an
/// instance that has adopted no incarnation, a responder serving batches, chunk sets or the incarnation
/// call, or a start's re-projection and its acceptance of a clock (decision 58). Which completion of a restore
/// and which enabling store it is said at <see cref="CompleteRestore"/> and <see cref="EnableReplication"/>
/// (decision 140).
/// </summary>
public sealed record ClockReadings(
    DateTimeOffset WallClock,
    BootId Boot,
    TimeSpan SinceBootIncludingSuspend,
    TimeSpan SinceBootAwake,
    RunningTime RunningTime,
    bool OperatingSystemSynchronised)
{
    public DateTimeOffset? LastCorroboratedWallClock { get; init; }

    public TimeSpan? LastCorroboratedSinceBoot { get; init; }
}

/// <summary>An incarnation known to a site: current, with its adoption HLC, or retired, with its fence.</summary>
public sealed record KnownIncarnation(SiteId Site, IncarnationId Incarnation, bool IsCurrent)
{
    public Hlc? AdoptionHlc { get; init; }

    /// <summary>Present when retired (I-2, I-3); zero is nothing accepted (I-1).</summary>
    public Sequence? Fence { get; init; }
}

/// <summary>
/// The two cursors of D-5 for one origin incarnation. Both start at zero, which means none: an
/// applied watermark of zero is nothing applied. The first change of an incarnation has sequence 1
/// (I-1).
/// </summary>
public sealed record StreamCursor(Sequence Received, Sequence Applied);

/// <summary>
/// The log start of a stream at a site (K-1): the last change below the site's rows of it, which is the last one
/// pruned or the one a seed's starting cursor names. <paramref name="Change"/> is null where the seed named none;
/// that is no evidence of anything (I-10).
/// </summary>
public sealed record LogStart(Sequence Sequence, ChangeId? Change);

/// <summary>
/// A buffered change and why it waits. That a change waits on an entity named by a purge buffered as
/// unknown is not stored (it keeps <see cref="BufferReason.MissingDependencies"/>); the report works
/// it out (D-10, <see cref="AlertKind.WaitingForUnknownPurge"/>).
/// <see cref="ReceivedAt"/> and <see cref="ReceivedRunTime"/> are the time D-10's bound runs from: the
/// receipt, or, for a change that first waited as unknown or for skew, the moment it began to wait for a
/// missing dependency.
/// </summary>
public sealed record BufferEntry(ChangeRef Change, ChangeType Type, BufferReason Reason, DateTimeOffset ReceivedAt, RunningTime ReceivedRunTime)
{
    /// <summary>
    /// What the change waits for. A change buffered as unknown (D-9, step 3) or for skew (T-4, step 2) has not been judged for dependencies (step 4) and lists none: a build that cannot read an
    /// operation cannot know what it depends on (decision 55, finding 126).
    /// </summary>
    public ValueSet<EntityRef> MissingDependencies { get; init; } = ValueSet<EntityRef>.Empty;
}

/// <summary>A registered peer as this site sees it (K-4, X-3).</summary>
public sealed record PeerView(SiteId Peer, PeerStatus Status)
{
    /// <summary>
    /// X-3: when this site last had an exchange that the peer's current incarnation answered; an
    /// answer from any other instance records nothing. <see cref="ReportedHeads"/> are those of that
    /// exchange; <see cref="ReportedRules"/> may have come later and from elsewhere. Whether that pull has
    /// completed is judged when a decision reads it: the peer is current only if this site has applied up to
    /// those heads, so a later answer whose heads are not yet applied makes the peer not current,
    /// though an earlier pull completed inside the window (ruling of P0-17, findings 11 and 22).
    /// At a site that holds no <c>Site</c> row of the peer it is the last exchange that any instance of the peer
    /// answered. When the row arrives, a pull that it shows an older instance to have answered goes whole, with its
    /// time and its heads (K-1, decision 162).
    /// A pull can stay recorded, with its time and its heads, and count no more for retention until the next has
    /// completed; <see cref="IsCurrent"/> is then false. So it is from a start on a build of another rule version
    /// (<see cref="SetBuild"/>, decision 163), and where the row shows the acknowledgement kept to be an older
    /// instance's, whoever answered the pull (K-1, decision 162).
    /// </summary>
    public DateTimeOffset? LastSuccessAt { get; init; }

    /// <summary>
    /// What the peer last acknowledged as applied (<c>LastReportedWatermarks</c>). One kept at a site without the peer's
    /// <c>Site</c> row goes when that row shows an older instance to have given it (K-1, decision 162).
    /// </summary>
    public ValueMap<OriginStream, Sequence> AcknowledgedWatermarks { get; init; } = ValueMap<OriginStream, Sequence>.Empty;

    /// <summary>The head sequences the peer reported in its last answered exchange, <see cref="LastSuccessAt"/>, with which they stay or go (ruling M15).</summary>
    public ValueMap<OriginStream, Sequence> ReportedHeads { get; init; } = ValueMap<OriginStream, Sequence>.Empty;

    /// <summary>
    /// The rule versions this site heard last of the peer (rulings N9, M15): in the answer of an exchange
    /// (<see cref="LastSuccessAt"/>), in the peer's own pull request if that came later, or in a request or an answer that
    /// this site refused for them (P-9), which may come from an instance it has not heard of. Nothing says which gave them.
    /// An instance that the site knows to be an older one of the peer gives none, and neither does a request that names no
    /// incarnation, unless it is refused for its versions. Those that one gave before the peer's
    /// <c>Site</c> row arrived stay when the row shows it to be older, until a message that records others (K-1, decision 162).
    /// </summary>
    public RuleVersions? ReportedRules { get; init; }

    /// <summary>X-3's "current" condition as this site evaluates it now. A stopped instance takes part in no exchange and counts no peer as current (ruling of P0-17, finding 9). Where a recorded pull counts no more it is said at <see cref="LastSuccessAt"/>.</summary>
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
/// claimed to converge: where two embedding sets for one chunk and space meet at a site, the
/// origin's wins there (G-4), but a site that never receives the origin's set, because it
/// discarded it and embedded for itself, keeps its own vectors.
/// </summary>
public sealed record DerivedDataState
{
    /// <summary>Per generation row: whether this site holds its chunks, and under which hash (G-6, G-8).</summary>
    public ValueMap<EntityId, HeldGeneration> Generations { get; init; } = ValueMap<EntityId, HeldGeneration>.Empty;

    public ValueMap<ChunkInSpace, EmbeddingView> Embeddings { get; init; } = ValueMap<ChunkInSpace, EmbeddingView>.Empty;

    /// <summary>
    /// Per source and space: the semantically active generation here (P-8, G-6), over the spaces this site serves only. Selection and keeping are two things: a site that has
    /// not yet been told what it serves has no semantically active generation and offers nothing to a semantic search, while it removes nothing on the ground of what it
    /// serves (decision 44), so the chunks and vectors its seed carried stay until it is told (decision 53, finding 114). A generation is semantically active in a space only while its source is
    /// embeddable there (G-5), whether or not the reconciler has yet removed its vectors (decision 55, finding 129).
    /// </summary>
    public ValueMap<SourceInSpace, EntityRef> SemanticallyActive { get; init; } = ValueMap<SourceInSpace, EntityRef>.Empty;

    /// <summary>
    /// What the reconciler has queued for local embedding (G-7): what its last pass decided, less the entries the site's own publication of their vectors has since answered
    /// and those whose source has since been purged; vectors received meanwhile leave an entry to the next pass (decision 78). A pass queues a source only where the
    /// site holds the chunks of its lexically active generation (decision 79).
    /// </summary>
    public ValueSet<SourceInSpace> DueForLocalEmbedding { get; init; } = ValueSet<SourceInSpace>.Empty;

    /// <summary>
    /// The role each space has here, and the profile run for it. A seeded site serves none until
    /// told; a restored site serves what its backup says it served.
    /// </summary>
    public ValueMap<EntityId, SpaceAtSite> Spaces { get; init; } = ValueMap<EntityId, SpaceAtSite>.Empty;
}

/// <summary>
/// A generation held at a site. <paramref name="FullTextIndexed"/>: a generation has full-text entries at a site exactly when it is the lexically active generation (P-8) of a
/// source that is current and live and the site holds its chunks (G-6's first sentence). What a site may keep beyond that is rows, such as the chunks of a deleted page's
/// current revision while the page is held; the full-text index is what search reads, and a deleted page is not found by search (decision 53, finding 116).
/// </summary>
public sealed record HeldGeneration(EntityRef Generation, bool ChunksPresent, bool FullTextIndexed)
{
    /// <summary>The hash of the chunks held, when they are.</summary>
    public ContentHash? ChunksHash { get; init; }

    /// <summary>
    /// The chunks this site holds, each with every field as its row has it, in ordinal order; empty where the output
    /// is empty and the site holds that empty set (G-6); null where it holds no chunks of the generation, and where
    /// the host does not show them yet.
    /// </summary>
    public ValueList<ChunkContent>? Chunks { get; init; }
}

/// <summary>One stored vector (an <c>Embedding</c> row), with the coordinates recorded for its set (ruling M9).</summary>
public sealed record EmbeddingView(EntityId Chunk, EntityRef Space, SiteId OriginSiteId, ContentHash OutputHash, ContentHash Vector, Coordinates Origin);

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

/// <summary>
/// One removal of a replicated row at a site, recorded at run time with its cause (K-3; C-060). The reference of an <c>Embedding</c> row's removal is derived by each implementation
/// from the chunk and the space, since an embedding has no identifier of its own (it is keyed by both): it is not compared across implementations, and a test compares the kind of
/// the row, the cause and the number of removals (decision 53, finding 117). A record of removals names rows the instance held: a stub row of a purged revision, removed by the purge of its page
/// at the exporter before a seed was taken, never reaches the seeded site, which records no removal for it (decision 55, finding 124).
/// The record names rows that leave a site: replaced is not removed (decision 54, finding 123). A derived row rewritten under its own identifier has not left: a chunk at an ordinal
/// the winning text also has (a chunk's identifier is its generation and ordinal, G-1), or a vector for the same chunk and space (G-4). When a generation's text is replaced (G-3), by a
/// publication received or by a local one, each chunk at an ordinal the winner lacks is removed and recorded, each chunk at an ordinal the winner has is rewritten and records nothing,
/// and each vector of the losing text is discarded and recorded, all as derived rows. Each removal is recorded as it happens, so a row that is written again under the same identifier and
/// leaves again is recorded twice.
/// </summary>
public sealed record RowRemoval(string Table, RemovalKind Cause)
{
    public EntityRef? Row { get; init; }

    /// <summary>The purge, when the cause is one.</summary>
    public EntityRef? PurgedEntity { get; init; }
}

// ---- The replicated model, for the schema checks -----------------------------------------------

/// <summary>
/// The replicated model, read from the product's EF Core model and its handlers' registrations,
/// never declared by hand: a column of a replicated table without a role is reported as
/// <see cref="ColumnRole.Undeclared"/>, which every schema check fails on (finding M13).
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
    Undeclared,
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

    /// <summary>Derived from what the row is or relates (N-2), by <see cref="DerivedIdentifier"/>; a global setting's from its name.</summary>
    Derived,

    /// <summary>Keyed by what it belongs to: a project's policy, a profile's access, a principal's credential, a site (N-2, ruling M10).</summary>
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

/// <summary>
/// A path by which a handler removes a replicated row, and which removal of K-3 it is. A handler that
/// applies a change type is named by that type's text, the entity and operation as
/// <see cref="ChangeType"/> prints them (<c>Conversation.Purge</c>; decision 73).
/// </summary>
public sealed record RowRemovalDescription(string Handler, string Table, RemovalKind Kind);

public enum RemovalKind
{
    Purge,
    ActivityAuditRetention,
    DerivedRows,
    Other,
}
