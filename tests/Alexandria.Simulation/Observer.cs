namespace Alexandria.Simulation;

/// <summary>
/// Read-only observations. Each returns an immutable snapshot with value equality and changes
/// nothing, so observing never alters an outcome and two snapshots compare with one equality.
/// </summary>
public interface ISimulationObserver
{
    /// <summary>
    /// What the rules claim converges: registers with their HLCs, grow-only sets, revision graphs,
    /// the purge set, and every projection computed from them. Two sites with the same inputs and
    /// the same rule version return equal values (P-1).
    /// </summary>
    Task<ReplicatedState> State(SiteRef site);

    /// <summary>
    /// The same state recomputed from scratch from registers, sets and graphs (P-1's oracle and
    /// P-9's re-projection), for comparison with <see cref="State"/>.
    /// </summary>
    Task<ReplicatedState> RecomputedState(SiteRef site);

    /// <summary>Derived rows a site keeps by its own predicate (G-6): chunks held, vectors, semantic activity.</summary>
    Task<DerivedDataState> Derived(SiteRef site);

    /// <summary>Incarnations, fences, cursors, watermarks, the buffer, peers, clocks and mode.</summary>
    Task<ReplicationState> Replication(SiteRef site);

    /// <summary>Every change row the site stores, and in what form.</summary>
    Task<ChangeLogState> Log(SiteRef site);

    /// <summary>Alerts and dashboard figures.</summary>
    Task<SiteReport> Report(SiteRef site);

    /// <summary>
    /// Every place a marker string is stored: any column of any row, any change payload, in a site's
    /// database, a seed export or a backup. Tests put unique markers in content to assert that a
    /// purge left none behind.
    /// </summary>
    Task<TextOccurrences> FindText(TextScope scope, string marker);

    /// <summary>What a seed export contains.</summary>
    Task<SeedContents> Seed(SeedRef seed);

    /// <summary>The replicated model, described from the product's own metadata, for the schema checks.</summary>
    Task<ReplicatedModelDescription> Model();
}

public abstract record TextScope
{
    private TextScope()
    {
    }

    public sealed record Site(SiteRef Instance) : TextScope;

    public sealed record SeedExport(SeedRef Seed) : TextScope;

    public sealed record Backup(BackupRef Taken) : TextScope;
}

public sealed record TextOccurrences(ValueList<TextOccurrence> Found)
{
    public bool IsEmpty => Found.Count == 0;
}

/// <summary>One place a marker was found: a table and column, with the row or the change.</summary>
public sealed record TextOccurrence(string Place)
{
    public EntityRef? Row { get; init; }

    public ChangeRef? Change { get; init; }
}

/// <summary>A seed export: its replicated rows and the cursors the seeded site starts from.</summary>
public sealed record SeedContents(ReplicatedState State, ValueMap<OriginStream, Sequence> StartingCursors);

// ---- The site's change log -------------------------------------------------------------------

public sealed record ChangeLogState(ValueList<StoredChange> Changes);

/// <summary>
/// One stored change row: the envelope as stored now (a stub has no payload), its form, the
/// receiver's own <c>StoredAt</c> and <c>StoredRunTime</c>, and what the receiver did with it.
/// </summary>
public sealed record StoredChange(
    ChangeEnvelope Envelope,
    StoredForm Form,
    DateTimeOffset StoredAt,
    RunningTime StoredRunTime)
{
    public ChangeRef Ref => new(Envelope.Id, Envelope.Coordinates);

    /// <summary>For a change received from another stream: its disposition. Null for the site's own writes.</summary>
    public ApplyDisposition? Disposition { get; init; }
}

public enum StoredForm
{
    Whole,

    /// <summary>Payload removed because an entity in its scope is purged (X-2, X-5, X-8).</summary>
    Stub,

    /// <summary>A message's change after an expunge of a source it drew on (X-7), or with blanked quoted text (X-5).</summary>
    Redacted,
}

// ---- Alerts and dashboard --------------------------------------------------------------------

/// <summary>Alerts and dashboard figures at one site.</summary>
public sealed record SiteReport(ValueList<Alert> Alerts)
{
    /// <summary>Lag per origin incarnation: the site's wall clock minus <c>CreatedAt</c> at the applied watermark.</summary>
    public ValueMap<OriginStream, TimeSpan> Lag { get; init; } = ValueMap<OriginStream, TimeSpan>.Empty;

    /// <summary>T-8: how far the site's own HLC is ahead of its wall clock, as the dashboard shows it.</summary>
    public TimeSpan? HlcAheadOfWallClock { get; init; }

    /// <summary>P-9: the dashboard says projections may differ from the peer's.</summary>
    public bool ProjectionsMayDiffer { get; init; }

    /// <summary>X-2: content whose project is purged.</summary>
    public ValueSet<EntityRef> Orphaned { get; init; } = ValueSet<EntityRef>.Empty;

    /// <summary>X-8: conversations of a principal that arrived after a request for all of them.</summary>
    public ValueSet<EntityRef> ConversationsFlaggedForFurtherRequest { get; init; } = ValueSet<EntityRef>.Empty;

    /// <summary>K-4: per peer, the age of the oldest change it is holding back.</summary>
    public ValueMap<SiteId, TimeSpan> OldestHeldBackByPeer { get; init; } = ValueMap<SiteId, TimeSpan>.Empty;
}

public sealed record Alert(AlertKind Kind, bool IsActive)
{
    /// <summary>The origin an alert names (T-4, G-3).</summary>
    public SiteId? Origin { get; init; }

    public ValueSet<EntityRef> Subjects { get; init; } = ValueSet<EntityRef>.Empty;

    public ValueSet<ChangeRef> Changes { get; init; } = ValueSet<ChangeRef>.Empty;

    /// <summary>A figure the alert carries, such as the drift of T-8.</summary>
    public TimeSpan? Figure { get; init; }
}

public enum AlertKind
{
    /// <summary>T-4: an origin's changes are deferred for skew.</summary>
    ClockSkewDeferred,

    /// <summary>T-5: the wall clock jumped ahead while running; writes refused.</summary>
    ClockJumped,

    /// <summary>T-5: after a reboot nothing corroborates the time; writes refused.</summary>
    ClockUncorroborated,

    /// <summary>T-5: a site with no peer accepted an uncorroborated time (an audit event too).</summary>
    ClockAcceptedWithoutPeer,

    /// <summary>T-5: the logical counter would overflow.</summary>
    LogicalCounterExhausted,

    /// <summary>T-6: the override was run.</summary>
    SkewAccepted,

    /// <summary>T-8: an HLC, own or received, is ahead of the wall clock by more than the bound.</summary>
    HlcAheadOfWallClock,

    /// <summary>T-8: the wall clock has parted from the monotonic clock since last corroborated.</summary>
    WallClockParted,

    /// <summary>I-8: this instance's incarnation is retired; it is read-only.</summary>
    SelfFenced,

    /// <summary>K-4: the peer refused this site as deregistered; it is read-only.</summary>
    DeregisteredByPeer,

    /// <summary>D-10: a change buffered for a missing dependency beyond the bound.</summary>
    LostHistory,

    /// <summary>D-9: a change buffered as unknown, awaiting an upgrade.</summary>
    BufferedUnknown,

    /// <summary>D-10: a change waiting for an entity named by a purge that is buffered as unknown.</summary>
    WaitingForUnknownPurge,

    /// <summary>D-7 case 3 and R-5: a change rejected as a fault.</summary>
    ApplyFault,

    /// <summary>G-3: two publications of one generation with different output hashes.</summary>
    GenerationOutputDiffers,

    /// <summary>G-8: no site can supply chunks with the recorded hash.</summary>
    NoChunksWithRecordedHash,

    /// <summary>P-3: a project's requested key was taken; the holder is not named.</summary>
    KeyTaken,

    /// <summary>P-9: a peer's rule version is below this site's minimum compatible version.</summary>
    PeerBelowMinimumRuleVersion,

    /// <summary>Restore step 3: the peer no longer holds history this site needs.</summary>
    PrunedHistory,
}
