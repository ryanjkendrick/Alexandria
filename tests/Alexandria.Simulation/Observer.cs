namespace Alexandria.Simulation;

/// <summary>
/// Read-only observations. Each returns an immutable snapshot with value equality and changes
/// nothing, so observing never alters an outcome and two snapshots compare with one equality. A
/// stopped instance can still be observed. Where a fact can be read in two places, Semantics.cs says
/// which a test asserts.
/// </summary>
public interface ISimulationObserver
{
    /// <summary>
    /// What the rules claim converges: registers, sets, graphs and the purge set
    /// (<see cref="ReplicatedState.Registers"/>), and the projections as the site maintains them
    /// incrementally (<see cref="ReplicatedState.Projections"/>).
    /// </summary>
    Task<ReplicatedState> State(SiteRef site);

    /// <summary>
    /// Every projection recomputed from scratch from the site's registers, sets and graphs by the
    /// product's re-projection procedure (P-1's oracle, P-9's re-projection).
    /// </summary>
    Task<ProjectionState> RecomputedProjections(SiteRef site);

    /// <summary>Derived rows a site keeps by its own predicate (G-6): chunks held, vectors, semantic activity.</summary>
    Task<DerivedDataState> Derived(SiteRef site);

    /// <summary>Incarnations, fences, cursors, watermarks, the buffer, peers, clocks and mode.</summary>
    Task<ReplicationState> Replication(SiteRef site);

    /// <summary>Every change row the site stores, in what form, and what the site did with it.</summary>
    Task<ChangeLogState> Log(SiteRef site);

    /// <summary>Alerts and dashboard figures.</summary>
    Task<SiteReport> Report(SiteRef site);

    /// <summary>Every removal of a replicated row at the site so far, with its cause (K-3).</summary>
    Task<ValueList<RowRemoval>> Removals(SiteRef site);

    /// <summary>
    /// Every place a marker string is stored: any column of any row, any change payload, in a site's
    /// database, a seed export or a backup. Tests put unique markers in content to assert that a
    /// purge left none behind.
    /// </summary>
    Task<TextOccurrences> FindText(TextScope scope, string marker);

    /// <summary>What a seed export contains.</summary>
    Task<SeedContents> Seed(SeedRef seed);

    /// <summary>The replicated model, read from the product's own model and handlers, for the schema checks.</summary>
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

/// <summary>
/// One place a marker was found: a table and column, with the row or the change. The text of a chunk
/// row a site holds is found at <c>Chunk.Text</c>, and a change's payload at <c>Change.Payload</c>
/// (decision 73). How any other place is named is not fixed: an implementation names it after its
/// own store, and a test reads only that a marker is found there or is not.
/// </summary>
public sealed record TextOccurrence(string Place)
{
    public EntityRef? Row { get; init; }

    public ChangeRef? Change { get; init; }
}

/// <summary>A seed export: its replicated rows and the cursors the seeded site starts from.</summary>
public sealed record SeedContents(RegisterState Registers, ValueMap<OriginStream, Sequence> StartingCursors);

// ---- The site's change log -------------------------------------------------------------------

/// <summary>Every change row the site stores, ordered by stream and sequence.</summary>
public sealed record ChangeLogState(ValueList<StoredChange> Changes);

/// <summary>
/// One stored change row: the envelope as stored now (on a stub <c>Payload</c> is null, and a revision
/// stub's payload of graph fields is <c>RevisionGraph</c>, as <see cref="ChangeEnvelope"/> says), its form, the site's
/// own <c>StoredAt</c> and <c>StoredRunTime</c>, and its <c>Disposition</c> (ruling M8): null for
/// the site's own writes and for a change still in the buffer.
/// K-2 (decision 55, finding 130): what is stored when applied is the record a decision ages: a delete record, and an audit event. A record that waited in the buffer (a delete deferred for skew,
/// say) is stored when it is applied, because the minimum age is the time the site's users had to see the deletion and undo it, and they saw it only once it was applied. A change row in the log, which
/// is what <c>StoredAt</c> and <c>StoredRunTime</c> here are, is stored when it is received and is aged from then for pruning; it is kept while it waits in the buffer, whatever its age.
/// </summary>
public sealed record StoredChange(
    ChangeEnvelope Envelope,
    StoredForm Form,
    DateTimeOffset StoredAt,
    RunningTime StoredRunTime)
{
    public ChangeRef Ref => new(Envelope.Id, Envelope.Coordinates, Envelope.Hlc);

    public ChangeDisposition? Disposition { get; init; }
}

/// <summary>The form a stored change row is in. The forms do not overlap.</summary>
public enum StoredForm
{
    Whole,

    /// <summary>Payload removed because an entity in its scope is purged (X-2, X-5, X-8).</summary>
    Stub,

    /// <summary>A message's change in the redacted form, after an expunge of a source it drew on (X-7).</summary>
    Redacted,

    /// <summary>
    /// A message's change with the quoted text of a citation blank, whose source is purged without an expunge, at a site that
    /// holds that purge (X-5). A redaction is marked in the message and a blank text is not: a site that is served the change
    /// so before the purge reaches it cannot tell it from one whose citation was written without a text, and shows it as
    /// <see cref="Whole"/> until it holds the purge (decision 145).
    /// </summary>
    QuotedTextBlanked,
}

// ---- Alerts and dashboard --------------------------------------------------------------------

/// <summary>Alerts and dashboard figures at one site.</summary>
public sealed record SiteReport(ValueList<Alert> Alerts)
{
    /// <summary>
    /// Lag per origin incarnation (T-7, ruling Q15): zero when the stream's applied watermark has
    /// reached the head the peer last reported; otherwise the site's wall clock less the creation
    /// time of the change at the applied watermark, or zero if that is negative. It is read from
    /// wall-clock fields, never from an HLC. A stream of which nothing is applied has no entry.
    /// </summary>
    public ValueMap<OriginStream, TimeSpan> Lag { get; init; } = ValueMap<OriginStream, TimeSpan>.Empty;

    /// <summary>
    /// T-8: the site's own HLC less its wall clock, the figure of the first condition, which the
    /// dashboard always shows, whatever its size and whether or not its alert stands. The figure of
    /// the second condition is carried by its alert only.
    /// </summary>
    public TimeSpan? HlcAheadOfWallClock { get; init; }

    /// <summary>P-9: the dashboard says projections may differ from the peer's.</summary>
    public bool ProjectionsMayDiffer { get; init; }

    /// <summary>X-2: content whose project is purged.</summary>
    public ValueSet<EntityRef> Orphaned { get; init; } = ValueSet<EntityRef>.Empty;

    /// <summary>X-8: conversations flagged for a further request, each with the request that flags it.</summary>
    public ValueSet<FlaggedConversation> ConversationsFlaggedForFurtherRequest { get; init; } = ValueSet<FlaggedConversation>.Empty;

    /// <summary>
    /// K-4: for each registered peer, the age of the oldest change row in any stream that the peer
    /// has not acknowledged by K-1's rule (its own current stream counted as acknowledged; a report
    /// counted only while tied to both current incarnations), whatever else may also be keeping the
    /// row; a peer that has acknowledged every row held is absent. The age is K-2's wall-clock age
    /// of the row: the site's wall clock less the latest of the row's creation time, its HLC's
    /// physical time and this site's storing of it, so a forged copy just stored is not ninety-one
    /// days old (ruling of P0-17, findings 32 and 38).
    /// </summary>
    public ValueMap<SiteId, TimeSpan> OldestHeldBackByPeer { get; init; } = ValueMap<SiteId, TimeSpan>.Empty;
}

/// <summary>A conversation flagged by a request (the request's audit event), until a further request or a dismissal.</summary>
public readonly record struct FlaggedConversation(EntityRef Conversation, EntityRef Request) : IComparable<FlaggedConversation>
{
    public int CompareTo(FlaggedConversation other)
    {
        var byConversation = Conversation.CompareTo(other.Conversation);
        return byConversation != 0 ? byConversation : Request.CompareTo(other.Request);
    }
}

public sealed record Alert(AlertKind Kind, bool IsActive)
{
    /// <summary>
    /// The origin an alert names (T-4, G-3); for the first condition of T-8, the origin of the
    /// received change that last carried the site's clock ahead of its wall clock, or the site
    /// itself when its own stamping put it there.
    /// </summary>
    public SiteId? Origin { get; init; }

    public ValueSet<EntityRef> Subjects { get; init; } = ValueSet<EntityRef>.Empty;

    public ValueSet<ChangeRef> Changes { get; init; } = ValueSet<ChangeRef>.Empty;

    /// <summary>A figure the alert carries: for each condition of T-8, its own figure.</summary>
    public TimeSpan? Figure { get; init; }

    /// <summary>
    /// <see cref="AlertKind.StreamParted"/>: the stream the older instance told of, and the lowest
    /// sequence it was told of (I-10). <see cref="AlertKind.OwnChangesLacked"/>: the stream, and the first
    /// sequence of it that the site lacks (I-10).
    /// </summary>
    public Coordinates? Position { get; init; }
}

/// <summary>
/// The alerts the rules require. Where a rule asks for an audit event instead (T-5 with no peer) or
/// for the owner to be told (P-3), that is observed as the audit event or the projection, not here.
/// </summary>
public enum AlertKind
{
    /// <summary>
    /// T-4: an origin's changes are deferred for skew. It names the origin, stands while a change
    /// of that origin is deferred for skew, and clears when none is. A change waiting past the bound
    /// of lost history for an entity named by a purge of that origin deferred for skew is among its
    /// <see cref="Alert.Changes"/>, and no other report is made of it (D-10, decision 73). Nothing is
    /// reported twice (D-10, decision 75): where purges of both kinds name what it waits for, it is in
    /// the <see cref="WaitingForUnknownPurge"/> alert and not here; where purges deferred for skew of
    /// more than one origin name it, it is in the alert of the first of them in the order in which the
    /// buffer is taken (D-5: site, then incarnation, then sequence).
    /// </summary>
    ClockSkewDeferred,

    /// <summary>
    /// T-5: the wall clock jumped ahead while running; writes refused. Judged at each write, not
    /// latched.
    /// </summary>
    ClockJumped,

    /// <summary>
    /// T-5: after a reboot, a restore or a seed, nothing has corroborated the time yet; writes
    /// refused. Not latched: it stands while a write now would be refused for it, judged at every
    /// observation, so a wall clock put back within the bound ends it (decision 58, finding n87).
    /// </summary>
    ClockUncorroborated,

    /// <summary>T-5: the logical counter would overflow.</summary>
    LogicalCounterExhausted,

    /// <summary>
    /// T-6: the override was run, and its consequence explained. <see cref="Alert.Origin"/> names the
    /// origin whose deferred changes were accepted. It stands until the site's wall clock has passed
    /// the HLC of the override's audit event, which is stamped after everything the override
    /// accepted: until then the site's clock runs ahead because of it. It does not depend on the
    /// change log. <see cref="Alert.Subjects"/> holds that origin's site as well (ruling of P0-17,
    /// findings 12, 23 and 34).
    /// </summary>
    SkewAccepted,

    /// <summary>
    /// T-8, first condition: the site's own HLC is ahead of its wall clock by more than the bound.
    /// <see cref="Alert.Origin"/> names the origin of the received change that last carried the
    /// clock ahead, or the site itself; a change that never moved the clock raises nothing here.
    /// Not latched: it stands while the condition holds and clears when it no longer does.
    /// </summary>
    HlcAheadOfWallClock,

    /// <summary>
    /// T-8, second condition: the wall clock has parted from the suspend-counting monotonic clock
    /// by more than the bound since the last corroboration, in either direction, whatever the
    /// operating system's flag says meanwhile. Not latched: it stands while the condition holds.
    /// </summary>
    WallClockParted,

    /// <summary>I-8: this instance's incarnation is retired; it raised its fence to what it wrote and is read-only.</summary>
    SelfFenced,

    /// <summary>
    /// K-4: the peer refused this site as deregistered; it is read-only. The alert stands at an instance that has an incarnation and
    /// is not in maintenance for as long as its peer's last answer was that refusal, whatever else refuses its writes; a later answer
    /// of any other kind, a refusal included, ends it (decisions 57 and 58, findings 145 and n134), and so does an answer to the
    /// call of an enabling or of a completion, but for an enabling refused at its fresh adoption (decision 142). It ends too where the instance stops because it has
    /// gone back, whichever instance of the peer showed it and whichever side asked (I-10, decision 143); the fence stands then.
    /// A refusal as not registered of a load's, a restore's or an enabling's call does not end it. The fence itself lifts only when the
    /// peer has registered the site again and an exchange with it completes (K-4). A refusal recorded once the site has itself deregistered
    /// the peer, and not registered it again, raises neither the alert nor the fence (decision 153). At a site that holds no
    /// <c>Site</c> row of the peer the alert ends as anywhere, at the next answer of another kind, an older instance's too; the
    /// fence stands until the transaction that applies that row, and lifts there only where the peer's current incarnation
    /// answered the exchange (K-1).
    /// </summary>
    DeregisteredByPeer,

    /// <summary>
    /// K-4: raised at a running site when its peer refuses a replication request of it as not
    /// registered (<see cref="ExchangeResult.NotRegistered"/>). It stands while the last exchange
    /// with that peer was so refused, and clears when an exchange with it succeeds, or a read-only
    /// incarnation call is answered (decision 142), by the peer's current incarnation: an old
    /// instance's answer says nothing of whether the current one has registered this site (K-1;
    /// decision 58, finding c42). It clears too at an exchange refused in another way; at such a call
    /// refused as deregistered, whose alert takes its place; and where the site stops because it has
    /// gone back, whichever instance of the peer showed it and whichever side asked (I-10, decision
    /// 143); and when the site deregisters that peer, after which such a refusal does not raise it
    /// until the peer is registered again (decision 153). A load, a restore and an enabling so refused
    /// neither raise it nor end it. At a site that holds no <c>Site</c> row of the peer no answer is credited to the peer's
    /// current incarnation, so the alert stands until the transaction that applies that row, which judges the answer of its own
    /// exchange; of the answers only one that shows that the site has gone back, and one that the site refuses for the rule
    /// version, end it there before that (K-1, decision 161). A refusal by the peer of another kind, in an exchange or at a
    /// call as said above, ends it there as anywhere, whichever instance refuses (decision 162). The site does
    /// not fence itself: the peer has not registered it yet, which is configuration, not a fault.
    /// </summary>
    PeerNotRegistered,

    /// <summary>
    /// D-10: a change buffered for a missing dependency beyond the bound. One alert for each origin of the waiting changes,
    /// naming that origin in <see cref="Alert.Origin"/>; its <see cref="Alert.Subjects"/> are the missing identifiers those
    /// changes wait for, all of them, and its <see cref="Alert.Changes"/> the waiting changes (decision 56, finding 141).
    /// A seed that opened over such changes, its exporter holding each waiting too, reports them from its opening, without
    /// waiting for the bound (decision 106). So does a restore that rejoins, or an enabling, that was left with no peer because
    /// its rows hold the peer deregistered, whatever waits there for a missing dependency; but what waits for an entity of a purge that is itself buffered as unknown or for
    /// clock skew is reported with that purge, and of that nothing is said here (K-4, D-10, decision 157). The report of a change ends when
    /// the change leaves the buffer.
    /// </summary>
    LostHistory,

    /// <summary>D-9: a change buffered as unknown, awaiting an upgrade.</summary>
    BufferedUnknown,

    /// <summary>
    /// D-10: a change waiting for an entity named by a purge that is buffered as unknown, with that purge, after the bound of
    /// lost history. It has lost history's shape: one alert for each origin of the waiting changes, naming that origin in
    /// <see cref="Alert.Origin"/>; its <see cref="Alert.Subjects"/> are the missing identifiers those changes wait for, all of
    /// them (not only the entity the purge names); its <see cref="Alert.Changes"/> are the waiting changes and each buffered
    /// purge that names one of those identifiers (decision 56, finding 141).
    /// </summary>
    WaitingForUnknownPurge,

    /// <summary>
    /// D-10: changes received as stubs, once the bound has passed in running time and no entity of
    /// their purge scope is in the purge set. <see cref="Alert.Subjects"/> holds the entities of
    /// their purge scopes and <see cref="Alert.Changes"/> the stubs (ruling D1, C-116). While a
    /// purge naming an entity of a stub's scope waits in the buffer, as unknown or for skew, the
    /// stub is reported with that purge instead: in its <see cref="BufferedUnknown"/> or
    /// <see cref="ClockSkewDeferred"/> alert, whose changes then include the stub. A stub joins that
    /// purge's alert only once the bound has passed, as it would start its own alert: until then
    /// nothing is owed about it (decision 56, finding 136). Where more than one such purge waits, the
    /// stub is reported with one of them and with no other: the first in the order in which the buffer
    /// is taken (D-5), by site, then incarnation, then sequence, whether it waits as unknown or for
    /// skew; and a stub that a purge in the purge set accounts for is owed no report, so it joins
    /// none, though a purge that waits names another entity of its scope (D-10, decision 75). The alert names
    /// the origin of the stub's change in <see cref="Alert.Origin"/>, one alert for each origin, as the
    /// alert of lost history names the origin of the waiting change (decision 54, finding 122).
    /// </summary>
    StubWithoutPurge,

    /// <summary>
    /// D-10, X-7: messages held in the redacted form that no expunge accounts for. It starts when
    /// the bound has passed in running time since the site stored the message's creation, which for
    /// a creation that waited in the buffer is when it was applied: a creation waiting in the buffer,
    /// for skew or for anything else, is not held (decision 56, finding 144; at a
    /// seeded site, since the import, K-2) and none of the message's prompt sources, nor the page
    /// or document one belongs to, has a purge row with the expunged flag. <see cref="Alert.Subjects"/>
    /// holds each such message itself and its prompt sources, as the message names them and not the
    /// page or document one belongs to; <see cref="Alert.Changes"/> holds the creations the change
    /// log has (a message that arrived in a seed has none, and is named only in the subjects). It stands while the condition holds and stops
    /// when an expunge of one of those entities reaches the site, whose purge row then accounts for
    /// the message. While a purge naming one of those entities waits in the buffer, as unknown or
    /// for skew, the message is reported with that purge instead: its creation is in the
    /// <see cref="Alert.Changes"/> of the <see cref="BufferedUnknown"/> or <see cref="ClockSkewDeferred"/>
    /// alert of that purge, or, where the site holds none, the message is in its
    /// <see cref="Alert.Subjects"/>, once the bound has passed as for this alert (decision 56, finding 136);
    /// where more than one waits, with the first of them, as a stub is, and a message an expunge in the
    /// purge set accounts for joins no report (D-10, decision 75). The
    /// redaction is never undone, so nothing else stops it. The alert names the origin of the message's
    /// creation in <see cref="Alert.Origin"/>, one alert for each origin, as the alerts of lost history and of
    /// an unaccounted stub do; for a message that arrived in a seed the origin is the one its row records
    /// (N-3; decision 55, finding 135).
    /// </summary>
    RedactionWithoutExpunge,

    /// <summary>
    /// K-1, D-4: a row of the change log kept only because an embedding set waits in it under step 9
    /// of D-4 (<see cref="BufferReason.AwaitingGeneration"/>). It starts once every registered peer has
    /// acknowledged the row and the minimum age has passed on both clocks (K-2), which is when
    /// pruning would otherwise take it. <see cref="Alert.Changes"/> holds the sets and
    /// <see cref="Alert.Subjects"/> their sources. It stands while the set is in the buffer and the
    /// row is acknowledged and aged, and stops when the set leaves the buffer (it is judged again
    /// and ends at another step, or the site is upgraded and it is read as unknown, D-9), or when
    /// an acknowledgement falls so that a peer no longer has acknowledged the row. It names the origin of
    /// the waiting set's change in <see cref="Alert.Origin"/>, one alert for each origin, as the reports of
    /// D-10 do (decision 58, finding n38).
    /// </summary>
    RowKeptForEmbeddingSet,

    /// <summary>
    /// A change rejected, whichever rule turned it away: above a fence (I-2), a second write to
    /// history (R-5), a publication for its text, its form or its hash (R-9, G-3), or a fault of D-7. Every rejection is reported; its disposition says why. One
    /// alert stands for each rejected change: <see cref="Alert.Origin"/> names its origin,
    /// <see cref="Alert.Subjects"/> the entity it concerned and <see cref="Alert.Changes"/> the change
    /// (ruling of P0-17, finding 17). It is read from what the site recorded at the rejection, not
    /// from the change log, so pruning the change's row does not end it; it ends only when a change
    /// rejected as above a fence is later admitted. A seeded site starts with none (decision 55).
    /// </summary>
    ChangeRejected,

    /// <summary>
    /// G-3: two publications of one generation with different output hashes. It stands while that
    /// generation is the lexically active one of its source; a newer generation, which is the remedy
    /// (G-8), ends it (ruling of P0-17, finding 64). It is read from what the site holds, not from the
    /// change log: pruning the change rows does not end it (decision 55, finding 125).
    /// </summary>
    GenerationOutputDiffers,

    /// <summary>
    /// G-8: no site can supply chunks with the recorded hash. It stands at a site while the generation is the lexically active one
    /// of its source (P-8), the site holds no chunks under the hash the generation's row records, the site's own derivation of the
    /// generation gave another hash, and its peer, asked since, did not supply chunks with the recorded hash; a newer generation of
    /// the source, which is the remedy, ends it, as it ends the alert of G-3 (decision 59, n2 and its group). That no site holds the
    /// chunks is not enough (decision 56, finding 134), and a site that holds the recorded chunks has nothing to be supplied
    /// (decision 58, finding n2).
    /// </summary>
    NoChunksWithRecordedHash,

    /// <summary>
    /// P-9: a peer's rule version is below this site's minimum compatible version. It stands
    /// whenever the peer's last report is below the minimum the site now runs, so it appears as soon
    /// as the site is upgraded; the refusal is made in the handshake. <see cref="Alert.Origin"/> names the peer
    /// (ruling of P0-17, finding 26).
    /// </summary>
    PeerBelowMinimumRuleVersion,

    /// <summary>
    /// Restore step 3: the peer no longer holds history this site needs. At an open site it reads what an older instance of
    /// the peer has said of from where it serves the stream it writes under itself, which no report of the current one
    /// replaces once the site holds the peer's <c>Site</c> row, and which the arrival of that row leaves where it was the last
    /// one kept (K-1, decisions 102 and 162), and the peer's last report, made in
    /// its pull request or its answer (K-1): a responder learns it from its puller's request as a puller does from an answer
    /// (decision 51, finding 96; decision 56, finding 139). <see cref="Alert.Origin"/> names the peer that answered, also at a site
    /// that has not registered it and at one that holds no <c>Site</c> row of it, as where the peer has pruned that row (K-1).
    /// </summary>
    PrunedHistory,

    /// <summary>
    /// I-10: this instance has gone back. An exchange, on either side, or the answer to the read-only
    /// incarnation call of a restore, of the load of a seed, of a completion, of an enabling or of a start, showed that its peer has received more of the stream it writes
    /// under than it has written, or a change other than the one it holds at a sequence of a stream of
    /// its own site; or the peer said that it holds another change at the sequence this instance asked
    /// from. That holds of a stream whose incarnation the peer does not know as well (decision 154).
    /// <see cref="Alert.Origin"/> names the peer whose report or answer showed it. It stands for
    /// good, while the instance is stopped and after it starts again, as the instance stays stopped
    /// for good (<see cref="SiteMode.GoneBack"/>); a restore or a seed replaces the instance, and the
    /// new instance starts without it. The instance tells the peer nothing of it.
    /// </summary>
    GoneBack,

    /// <summary>
    /// I-10 (decision 98): an older instance of the peer, one this instance knows is not the peer's
    /// current incarnation, told it in an exchange, on either side, of a stream of its own site that it
    /// does not write under, at a sequence where it holds another change: in what that instance reports
    /// it has received, in a request that asks the stream from there, or in an answer that it holds
    /// another change where this instance asked from. The instance goes on, and neither serves the
    /// other anything of that stream. From somewhere at or below that sequence on, the older instance
    /// holds other changes than this site, and they are lost with it unless they are carried over by
    /// hand. One alert for each stream: <see cref="Alert.Origin"/> names the peer and
    /// <see cref="Alert.Position"/> the stream and the lowest sequence it was told of. It stands for
    /// good, since nothing the site can see ends it; dismissing it is an operator's, which the contract
    /// does not hold. Nothing is refused on it.
    /// </summary>
    StreamParted,

    /// <summary>
    /// I-10 (decision 154): the last report of the peer's current incarnation names, of a stream of this
    /// instance's own site that it does not write under, more than the instance has received, and the
    /// peer does not know the stream's incarnation, so that it offers the site nothing of it: the
    /// instance lacks changes that its own site made, and no exchange brings them. It is no going back,
    /// and the instance goes on. One alert for each stream: <see cref="Alert.Origin"/> names the peer and
    /// <see cref="Alert.Position"/> the stream and the first sequence that the instance lacks. An instance
    /// shows it once it is open, and only where it knows the one that
    /// reported as the peer's current incarnation, and so holds the <c>Site</c> row of the peer's site. It
    /// is no one's to dismiss. It goes on standing where the instance then stops because it has gone back; one that
    /// stops so before it has opened, in the replay of an enabling too, shows none (decision 162). It stands while that is the peer's last report and the instance has received
    /// less, and so ends where the peer reports less of the stream, or reports it knowing the incarnation,
    /// or has been seeded from the site and has reported. Nothing is refused on it.
    /// </summary>
    OwnChangesLacked,
}
