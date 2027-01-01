using System.Collections.Concurrent;
using System.Collections.Immutable;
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

    /// <summary>
    /// The contract's PutBack (I-10): the database is put back in place to what the snapshot holds. The store keeps its key, and the host on it keeps the same object,
    /// so the snapshot's content is copied into it and nothing written since stays. The snapshot is kept.
    /// </summary>
    public Task PutBack(SiteDatabase database, DatabaseSnapshot snapshot)
    {
        var target = StoreOf(database);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot is not ReferenceSnapshot reference)
        {
            throw new ArgumentException("The snapshot was not taken by this provider.", nameof(snapshot));
        }

        // The contract on PutBack: the instance keeps its machine's build; only what the database stored goes back. Where that build's rule version is not the one the
        // put back projections were computed under, its start re-projects them, as any start of a build does (P-9); the model records the rule version alone.
        var build = target.Build;
        var copy = StoreOf(reference.Copy).Clone();
        var under = copy.ProjectedUnder ?? copy.Build?.Rules.Current;
        target.CopyFrom(copy);
        if (build is not null)
        {
            target.Build = build;
            if (under is { } projected && projected != build.Rules.Current)
            {
                target.Reproject(build.Rules.Current);
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// For the model's own tests only, never the fuzzer's or the specification's: sets the last HLC that a backup of the reference model holds to the largest logical counter
    /// of the millisecond <paramref name="at"/>, as a change forged at that counter leaves it, so that the adoption of a restore from it cannot stamp (T-5; P0-17, round
    /// thirteen, l62). No step of the contract can stamp so many times in one millisecond, and the contract's forgery kinds hold none at that counter.
    /// </summary>
    public static void SetLastHlcAtLargestCounter(DatabaseSnapshot backup, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(backup);
        var store = backup is ReferenceSnapshot reference
            ? StoreOf(reference.Copy)
            : throw new ArgumentException("The snapshot was not taken by this provider.", nameof(backup));
        var last = store.LastHlc ?? throw new InvalidOperationException("The backup holds no HLC.");
        store.LastHlc = new Hlc(at.ToUnixTimeMilliseconds(), uint.MaxValue, last.Site, last.Incarnation);
    }

    /// <summary>
    /// For the model's own tests only, never the fuzzer's or the specification's: sets the last HLC of the site that <paramref name="database"/> holds to the largest logical
    /// counter of the millisecond of <paramref name="at"/>, as a forged change at that counter, received and rejected as a fault, moves the clock (T-5; P0-17, round
    /// fifteen, M23). No step of the contract can stamp so many times in one millisecond, and the contract's forgery kinds hold none at that counter. Returns whether it
    /// set one; a database closed since, or one that holds no HLC, holds none.
    /// </summary>
    public static bool SetLastHlcAtLargestCounter(SiteDatabase database, DateTimeOffset at)
    {
        if (database is not ReferenceDatabase reference || !s_stores.TryGetValue(reference.Key, out var store) || store.LastHlc is not { } last)
        {
            return false;
        }

        store.LastHlc = new Hlc(at.ToUnixTimeMilliseconds(), uint.MaxValue, last.Site, last.Incarnation);
        return true;
    }

    /// <summary>
    /// For the model's own tests only, never the fuzzer's or the specification's: sets the HLC of every change that <paramref name="database"/> holds deferred for skew to the
    /// largest logical counter of its millisecond, as a change forged at that counter would arrive, so that the override of T-6, which advances the site's HLC to each, cannot
    /// stamp its audit event after them (T-5; P0-17, round fourteen, F-91d). No step of the contract can stamp so many times in one millisecond, and the contract's forgery
    /// kinds hold none at that counter. Returns how many changes it set; a database closed since holds none.
    /// </summary>
    public static int SetDeferredAtLargestCounter(SiteDatabase database)
    {
        if (database is not ReferenceDatabase reference || !s_stores.TryGetValue(reference.Key, out var store))
        {
            return 0;
        }

        var set = 0;
        foreach (var record in store.Records.Where(r => r.Deferred))
        {
            var change = record.Envelope;
            record.Envelope = new ChangeEnvelope(
                change.Id,
                change.Coordinates,
                new Hlc(change.Hlc.PhysicalMilliseconds, uint.MaxValue, change.Hlc.Site, change.Hlc.Incarnation),
                change.CreatedAt,
                change.EntityType,
                change.EntityId,
                change.PurgeScope,
                change.Operation,
                change.Payload,
                change.Dependencies,
                change.ActorId,
                change.BlobHashes,
                change.IsStub,
                change.RevisionGraph);
            set++;
        }

        return set;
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

    /// <summary>The change as stored. A purge replaces the stored envelope by a stub, or by the redacted form of a message (X-2, X-5, X-7).</summary>
    public ChangeEnvelope Envelope
    {
        get => _envelope;
        set
        {
            _envelope = value;
            _body = null;
        }
    }

    private ChangeEnvelope _envelope = envelope;

    public bool Own { get; } = own;

    /// <summary>The order in which this site stored the change: the order of arrival.</summary>
    public long Arrival { get; } = arrival;

    public DateTimeOffset StoredAt { get; } = storedAt;

    public RunningTime StoredRunTime { get; } = storedRunTime;

    /// <summary>What the site did with the change: null for its own writes and while the change waits.</summary>
    public ChangeDisposition? Disposition { get; set; }

    public StoredForm Form { get; set; } = StoredForm.Whole;

    /// <summary>
    /// The build this change was last judged under: at its arrival, at the arrival of what it waited for, at every exchange of its site and at the override
    /// of skew (T-4, D-9, decision 74). This is the one place the model is not a pure function of the set of changes: a build is not part of the set, and a
    /// change of build judges nothing (Semantics.cs: the buffer is judged again in an exchange, never when a build changes), so what a waiting change is shown
    /// as waiting for stays as it was until it is next judged.
    /// </summary>
    public SiteBuild? JudgedUnder { get; set; }

    /// <summary>
    /// D-9 (decision 74), X-7: the purges that passed this waiting change by: the entities in the purge set at a transaction whose build could not read it.
    /// A purge acts on a waiting change in its own transaction, under the build the site runs then; one that passed it by is not made up for by a change of
    /// build or by a later purge of another entity, only by a judgement of the change under a build that reads it, which gives it the form of the whole purge
    /// set. Cleared by such a judgement (<see cref="Judged"/>).
    /// </summary>
    public ImmutableHashSet<EntityRef> PassedPurged { get; set; } = [];

    /// <summary>The entities among <see cref="PassedPurged"/> whose purge row carried the expunged flag when they passed this change by (X-7).</summary>
    public ImmutableHashSet<EntityRef> PassedExpunged { get; set; } = [];

    /// <summary>
    /// D-5 (decision 75): the dependencies this received change was missing when it was last judged and went on waiting; null while it has not been judged to
    /// wait for any. A write of the site's own judges nothing in the buffer: where the site itself creates a row the change waits for, the change goes on
    /// waiting, and shows as it did, until it is next judged: at the arrival, received, of something it waited for (<see cref="Recomputation.Counted"/>), or
    /// at the start of an exchange or the override of skew (<see cref="Judged"/>).
    /// </summary>
    public ImmutableHashSet<EntityRef>? WaitedFor { get; set; }

    /// <summary>
    /// D-9 (decision 74): the change is judged under <paramref name="build"/>. If that build reads it, the purges that passed it by are forgotten and its form
    /// is that of the whole purge set; a judgement under a build that cannot read it gives it no form, so the whole purge set has passed it by (Scrub adds it).
    /// </summary>
    public void Judged(SiteBuild build)
    {
        JudgedUnder = build;
        WaitedFor = null;
        if (!Recomputation.IsUnknown(Envelope, build))
        {
            PassedPurged = [];
            PassedExpunged = [];
        }
    }

    /// <summary>A change turned away by its own rule or a no-op never counts in the set.</summary>
    public bool Excluded => Form == StoredForm.Stub || Disposition is { Kind: DispositionKind.Rejected or DispositionKind.NoOpStub or DispositionKind.NoOpPurged or DispositionKind.Discarded };

    public OriginStream Stream => Envelope.Coordinates.Stream;

    /// <summary>The payload read as JSON. The payload of a change is immutable, so this is a reading, not a cache of a derived value.</summary>
    public JsonObject Body => _body ??= Envelope.Payload is { } text && JsonNode.Parse(text) is JsonObject parsed ? parsed : [];

    /// <summary>T-4: stored and not applied because its HLC was beyond the skew bound of the reference time. Cleared when it passes the check again, or by the override.</summary>
    public bool Deferred { get; set; }

    /// <summary>D-4 step 9: an embedding set waiting for its generation, judged again when a generation of its source is published, embedded or collected.</summary>
    public bool Awaiting { get; set; }

    /// <summary>D-10: when, in running time, the change began to wait for a missing dependency. Time buffered as unknown or for skew does not count towards the bound: it runs from this.</summary>
    public RunningTime? WaitingSince { get; set; }

    /// <summary>D-10: the wall-clock time at <see cref="WaitingSince"/>; a buffered change shows the two as the time its bound runs from.</summary>
    public DateTimeOffset? WaitingSinceAt { get; set; }

    /// <summary>D-10, I-7 (decision 106): a seed opened over this change, and reports it as lost history from then, without waiting for the bound, while it goes on waiting for the dependency.</summary>
    public bool ReportedAtOpening { get; set; }

    /// <summary>K-2, D-10, decision 56 (144): when, in running time, a received change was applied: what a decision ages from its application ages from this.</summary>
    public RunningTime? AppliedRunTime { get; set; }

    /// <summary>
    /// The harness forged this change and delivered it here (<see cref="SiteLogic.ReceiveForged"/>). Semantics.cs (I-10): "A forged change moves no cursor and is no
    /// part of what is reported"; nor is it part of its stream where this site compares what a peer reports with its own log.
    /// </summary>
    public bool Forged { get; init; }

    /// <summary>
    /// The contract on ForgeInLog: what the row of the log says of this change where a test made it say something else, as a faulty build of this instance would have logged it.
    /// Nothing the site computes reads it: it is what the log shows and what is served. Null where the row is as the change was stored.
    /// </summary>
    public ChangeEnvelope? ForgedRow { get; set; }

    /// <summary>The row of the log: what is shown of it, served to a peer and searched for a text.</summary>
    public ChangeEnvelope LogRow => ForgedRow ?? Envelope;

    /// <summary>The form of <see cref="LogRow"/>; that of a forged one is its own, since a purge gives it its form as it does every change in the log (X-5, X-7).</summary>
    public StoredForm LogForm => ForgedRow is null ? Form : ForgedForm;

    /// <summary>The form of <see cref="ForgedRow"/>.</summary>
    public StoredForm ForgedForm { get; set; }

    /// <summary>
    /// The form of a stored change at a site whose purge set, as far as it acts on the change, is <paramref name="purged"/>. A stub, and a message's change in the redacted form
    /// (X-7), say so themselves. A quoted text that is blank is not marked, and "counts as blanked by a purge only once the site holds that purge itself" (X-5, decision 145).
    /// </summary>
    public static StoredForm FormOf(ChangeEnvelope change, HashSet<EntityRef> purged)
    {
        if (change.IsStub)
        {
            return StoredForm.Stub;
        }

        if (change.EntityType != EntityKind.Message || change.Payload is null)
        {
            return StoredForm.Whole;
        }

        var body = (JsonObject)JsonNode.Parse(change.Payload)!;
        if (body["Redacted"] is { } said && (bool)said)
        {
            return StoredForm.Redacted;
        }

        return purged.Count != 0 && (body["Citations"] as JsonArray)?.OfType<JsonObject>().Any(c => Payload.Str(c, "QuotedText").Length == 0
            && (purged.Contains(Payload.Reference(c, "Source")) || purged.Contains(Payload.Reference(c, "Root")))) == true ? StoredForm.QuotedTextBlanked : StoredForm.Whole;
    }

    public ChangeRecord Copy() => new(Envelope, Own, Arrival, StoredAt, StoredRunTime)
    {
        ForgedRow = ForgedRow,
        ForgedForm = ForgedForm,
        Forged = Forged,
        Disposition = Disposition,
        Form = Form,
        JudgedUnder = JudgedUnder,
        PassedPurged = PassedPurged,
        PassedExpunged = PassedExpunged,
        WaitedFor = WaitedFor,
        Deferred = Deferred,
        Awaiting = Awaiting,
        WaitingSince = WaitingSince,
        WaitingSinceAt = WaitingSinceAt,
        ReportedAtOpening = ReportedAtOpening,
        AppliedRunTime = AppliedRunTime,
    };
}

/// <summary>X-6, K-3: what a site recorded when it removed a revision, version or attachment row with its page or document: the entity it belonged to and, for a revision or version, the stub fields.</summary>
internal sealed record RemovedRow(EntityId Id, EntityRef Owner, RevisionStub? Stub);

/// <summary>
/// P0-11: an adoption refused (T-5: uncorroborated, or a logical counter that cannot stamp) is attempted again when the restore is completed, with what the load
/// had and the peer's answer to the call made at that completion (decision 61); the answer of the last attempt is kept for a completion that has no link to ask.
/// What the peer last answered is not kept here but in the store, the fence and the alert of a refusal as deregistered each for itself (K-4, decision 142).
/// </summary>
internal sealed record PendingAdoption(PeerAnswer? Peer, Hlc? LastLoaded, bool Seeded, SiteId? Exporter, RestoreBackup? Restore);

/// <summary>I-5: what one report said of the incarnations of <paramref name="Of"/>, a site whose row was not held when it came.</summary>
internal sealed record KeptReport(SiteId Of, IReadOnlyList<IncarnationEntry> Entries);

/// <summary>D-5: a change turned away at admission as above a fence, with the entity it concerned.</summary>
internal sealed record AdmissionRejection(ChangeRef Change, EntityRef Entity);

/// <summary>
/// K-3: the record of removals at a site. It records only a removal whose cause and table the model's own list declares (<see cref="ReferenceModel.AssertDeclared"/>): any
/// other is a fault of the model, and is thrown, so that the list stays true in every history run through the model.
/// </summary>
internal sealed class RemovalRecord : IEnumerable<RowRemoval>
{
    private readonly List<RowRemoval> _removals;

    public RemovalRecord() => _removals = [];

    private RemovalRecord(List<RowRemoval> removals) => _removals = removals;

    public void Add(RowRemoval removal)
    {
        ReferenceModel.AssertDeclared(removal);
        _removals.Add(removal);
    }

    /// <summary>Adds each in turn, so that a filter over this record sees the ones added before it.</summary>
    public void AddRange(IEnumerable<RowRemoval> removals)
    {
        foreach (var removal in removals)
        {
            Add(removal);
        }
    }

    public RemovalRecord Copy() => new([.. _removals]);

    public IEnumerator<RowRemoval> GetEnumerator() => _removals.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>A registered peer (K-4): site-local.</summary>
internal sealed class PeerRecord
{
    public PeerStatus Status { get; set; } = PeerStatus.Enabled;

    public DateTimeOffset? LastSuccessAt { get; set; }

    /// <summary>G-7: the running-time reading when this peer last answered a handshake: how long its origin has been out of reach is measured from it.</summary>
    public RunningTime? LastReachedRun { get; set; }

    public Dictionary<OriginStream, Sequence> Acknowledged { get; set; } = [];

    public Dictionary<OriginStream, Sequence> ReportedHeads { get; set; } = [];

    /// <summary>P-9, K-1 (decision 162): the rule versions last heard, in a report or in a message refused for them. Nothing names who gave them, and they stand until a message that records others.</summary>
    public RuleVersions? ReportedRules { get; set; }

    public bool RefusedAsNotRegistered { get; set; }

    /// <summary>K-1: the incarnation of the peer that reported the acknowledgement above (credited to the one the reporting instance writes under), and the incarnation of this site that recorded it.</summary>
    public IncarnationId? AcknowledgedBy { get; set; }

    public IncarnationId? AcknowledgedUnder { get; set; }

    /// <summary>X-3: the last exchange the peer's current incarnation answered: when (both clocks), under which incarnation of this site, answered by which of the peer. The heads it reported then are <see cref="ReportedHeads"/>; whether the pull has completed is judged when a decision reads it.</summary>
    public RunningTime? LastSuccessRun { get; set; }

    public IncarnationId? LastSuccessUnder { get; set; }

    public IncarnationId? LastSuccessBy { get; set; }

    /// <summary>P-9: the rule version of the peer's last report, in an answer or in its own request, even when it was refused.</summary>
    public RuleVersions? LastRules { get; set; }

    /// <summary>
    /// I-7: for each stream the peer's last credited report showed it serves only from above what this site then held, where it serves the stream from and how far this
    /// site needed it: this site is never sent changes across that gap. Decision 83 (M87): what the site needs is judged against what it holds when it is asked
    /// (<see cref="PrunedStream.StillNeeded"/>), not when the report arrived.
    /// </summary>
    public Dictionary<OriginStream, PrunedStream> Pruned { get; set; } = [];

    /// <summary>
    /// K-1: the instance of the peer that gave <see cref="Pruned"/>, which counts as no older one until the peer's <c>Site</c> row shows it. Decision 168: shown so later, at a site that holds the row, its
    /// report raises the alert whole until the next one that is kept. It stops no restore (I-7).
    /// </summary>
    public IncarnationId? PrunedBy { get; set; }

    /// <summary>
    /// K-1 (decision 102): the one thing an older instance of the peer says that is kept beside the report of the peer's current incarnation, on either side of an
    /// exchange: from where it serves the stream it writes under itself, where this site has not received every change below that. The current incarnation's reports neither
    /// clear nor replace it; what that instance says of the stream later does (decision 168). What it said there as the peer's current one goes here as its report is
    /// replaced, or cleared by a registration again, once this site knows it as an older one. It raises the alert of pruned history while this site needs any of those changes (<see cref="PrunedStream.StillNeeded"/>),
    /// and does nothing else: it acknowledges nothing, holds no retention and stops nothing (I-7 reads <see cref="Pruned"/> alone). It is kept with the peer's row, so a
    /// backup holds it and a restore keeps it, and it stays when the peer is deregistered and registered again; a seed starts a new row, which holds none.
    /// </summary>
    public Dictionary<OriginStream, PrunedStream> PrunedByOlder { get; set; } = [];

    /// <summary>P-9: the peer's rule version is below this site's minimum compatible version; cleared when an exchange succeeds.</summary>
    public bool BelowMinimum { get; set; }

    /// <summary>
    /// K-4 (decisions 91 and 94): the number of entities this site has purged by retention since it deregistered this peer, which registering it again must acknowledge.
    /// Counted at each purge retention issues while the peer is deregistered; a registration makes a new record, which starts at none.
    /// </summary>
    public long PurgedSinceDeregistered { get; set; }

    /// <summary>X-3 (decisions 162 and 163): the last pull counts no more for retention. When it was and the heads it reported stay, for T-7, K-4 and G-7.</summary>
    public void LastPullCountsNoMore() => LastSuccessUnder = null;

    public PeerRecord Copy() => new()
    {
        PurgedSinceDeregistered = PurgedSinceDeregistered,
        Status = Status,
        LastSuccessAt = LastSuccessAt,
        LastReachedRun = LastReachedRun,
        Acknowledged = new(Acknowledged),
        ReportedHeads = new(ReportedHeads),
        ReportedRules = ReportedRules,
        RefusedAsNotRegistered = RefusedAsNotRegistered,
        AcknowledgedBy = AcknowledgedBy,
        AcknowledgedUnder = AcknowledgedUnder,
        LastSuccessRun = LastSuccessRun,
        LastSuccessUnder = LastSuccessUnder,
        LastSuccessBy = LastSuccessBy,
        LastRules = LastRules,
        Pruned = new(Pruned),
        PrunedBy = PrunedBy,
        PrunedByOlder = new(PrunedByOlder),
        BelowMinimum = BelowMinimum,
    };
}

/// <summary>
/// I-7: a stream the peer reported it serves only from <paramref name="Low"/>, which the peer holds to <paramref name="Through"/>, the head it reported.
/// </summary>
internal readonly record struct PrunedStream(Sequence Low, Sequence Through)
{
    /// <summary>
    /// I-7, decision 83 (M87): "What a site needs is judged against what it holds when it is asked, not against what it held when the report arrived: once it has received
    /// those changes, from whichever instance served them and whether or not that instance's answer is credited to the peer, it needs them no longer." And "of a retired
    /// incarnation's stream it needs nothing above the fence it knows when it is asked (I-2), whatever head the report gives, and the need begins when that fence rises".
    /// </summary>
    public bool StillNeeded(Sequence received, Sequence? fence) =>
        received < Through && (fence is not { } bound || received < bound) && received.Value + 1 < Low.Value;
}

/// <summary>
/// The received cursor of one stream (D-5). The applied watermark is not stored: it is read from the set. I-10: <paramref name="ReceivedId"/> is the identifier of the
/// change received at <paramref name="Received"/>, kept with the cursor because the change may since have been pruned: the one that moved the cursor there, whether it
/// was applied, buffered or rejected (D-5). Null where none is known (nothing received, or a seed that could name none); nothing is concluded from a report without one.
/// </summary>
internal sealed record CursorRecord(Sequence Received, DateTimeOffset? AppliedCreatedAt, ChangeId? ReceivedId = null);

/// <summary>The chunks a site holds of one generation, with the output hash they were stored under (G-6, G-8).</summary>
internal sealed record HeldChunks(ContentHash Hash, IReadOnlyList<HeldChunk> Chunks);

/// <summary>
/// N-3, D-7, R-1 (round fourteen, M8, M12): what the rules read of a row that the contract's views do not show. The origin a keyed row records where its view has no
/// origin field (a setting, a profile's access row, a credential, a site's own row) and a model profile's, each the creation that comes first, the lowest site and
/// then the lowest HLC; and a project's archived register. They are part of the row: kept where the log is pruned and carried by a seed, as the rows are (N-4: no
/// rule needs the change log to be evaluated).
/// </summary>
internal sealed record HiddenRows(ImmutableDictionary<EntityRef, (Coordinates Origin, Hlc Hlc)> Origins, ImmutableDictionary<EntityId, Register<bool>> Archived)
{
    /// <summary>
    /// N-2, N-3: for each row with a derived identifier whose view shows its origin coordinates, the HLC of the creation that has them, by those coordinates. Two creations from
    /// one site are told apart by it, so it goes with the row wherever the coordinates go.
    /// </summary>
    public ImmutableDictionary<Coordinates, Hlc> Creations { get; init; } = ImmutableDictionary<Coordinates, Hlc>.Empty;

    public static HiddenRows Empty { get; } = new(ImmutableDictionary<EntityRef, (Coordinates Origin, Hlc Hlc)>.Empty, ImmutableDictionary<EntityId, Register<bool>>.Empty);
}

/// <summary>Everything one instance keeps. A restore or a backup copies exactly this and nothing derived.</summary>
internal sealed class ReferenceStore
{
    public List<ChangeRecord> Records { get; private set; } = [];

    public long NextArrival { get; set; }

    /// <summary>The rows a seed delivered. A seeded site has no log of what came before, so its rows enter the recomputation as they are.</summary>
    public RegisterState? BaseRows { get; set; }

    /// <summary>What the rules read of the rows that the contract's views do not show, folded with <see cref="BaseRows"/> where the log is pruned and carried by a seed.</summary>
    public HiddenRows? BaseHidden { get; set; }

    public Dictionary<OriginStream, CursorRecord> Cursors { get; private set; } = [];

    /// <summary>
    /// K-1 (decision 122): the log start of each stream, its own and the copies of its peer's alike: the sequence and the identifier of "the last change below the site's rows of
    /// it: the last one pruned, or the one a seed's starting cursor names". Null of an identifier is a seed that named no change there. It never falls, neither deregistering nor
    /// registering a peer changes it, and a backup holds it and a restore keeps it. Only the comparison of I-10 (<see cref="SiteLogic.HeldAt"/>), a seed's cursors and the number
    /// that a registration again must acknowledge (K-4) read it; the admission of a received change reads the rows alone (D-7).
    /// </summary>
    public Dictionary<OriginStream, LogStart> LogStarts { get; private set; } = [];

    /// <summary>The current incarnation of each site and its adoption HLC (I-4, I-5).</summary>
    public Dictionary<SiteId, (IncarnationId Incarnation, Hlc Hlc)> CurrentIncarnations { get; private set; } = [];

    /// <summary>I-5: what was the current incarnation of a site last, where an update has retired it and named no other: the <c>Site</c> row goes on showing it. Read only while none is current.</summary>
    public Dictionary<SiteId, (IncarnationId Incarnation, Hlc Hlc)> LastCurrent { get; private set; } = [];

    /// <summary>The retired map with its fences (I-3), and the site each retired incarnation belonged to.</summary>
    public Dictionary<IncarnationId, (SiteId Site, Sequence Fence)> Retired { get; private set; } = [];

    public IncarnationId? Incarnation { get; set; }

    public long OwnSequence { get; set; }

    /// <summary>
    /// I-10: the identifier of the change this site wrote at <see cref="OwnSequence"/>, kept as a cursor keeps the one it received, since the row may since have been
    /// pruned. A seed carries it with the exporter's own cursor, and an adoption with the cursor of the incarnation it retires. Null while nothing is written.
    /// </summary>
    public ChangeId? OwnHeadId { get; set; }

    /// <summary>
    /// I-10: the peer whose report, request or answer showed that this instance has gone back, set when it stops for good (<see cref="SiteMode.GoneBack"/>). The
    /// alert names it.
    /// </summary>
    public SiteId? GoneBackFrom { get; set; }

    /// <summary>
    /// K-4 (decision 91): a restore that rejoins, whose loaded rows hold no row for the peer it was pointed at, and whose incarnation call that peer did not answer. It
    /// registers the peer when the peer first answers; until then it is not a site with no peer, and purges and prunes nothing by retention.
    /// </summary>
    public SiteId? PeerToRegister { get; set; }

    /// <summary>
    /// I-10 (decision 98): what the peer's current incarnation, as this site knew it then, last reported of the streams of this site, each at the sequence it has
    /// received; null until such a report has come since the instance's load. Until then, and while it has received less of a stream than this shows, the instance asks
    /// an older instance of the peer for nothing of a stream of its own site that it does not write under, and a restore that rejoins does not open.
    /// </summary>
    public Dictionary<OriginStream, Sequence>? CurrentPeerReport { get; set; }

    /// <summary>I-10 (decision 99): the peer and the incarnation of it that gave <see cref="CurrentPeerReport"/>, which counts while that incarnation is the peer's current one.</summary>
    public (SiteId Peer, IncarnationId By)? CurrentPeerReportBy { get; set; }

    /// <summary>
    /// I-7, I-10 (decision 106): the changes that the same report, of the same incarnation as <see cref="CurrentPeerReport"/>, named as held in the buffer for a missing
    /// dependency, of whatever stream. A seed may open over them.
    /// </summary>
    public HashSet<(OriginStream Stream, Sequence Sequence, ChangeId Id)> CurrentPeerWaiting { get; set; } = [];

    /// <summary>I-10 (decision 154): the streams of this site that the same report named without knowing their incarnation.</summary>
    public HashSet<OriginStream> CurrentPeerUnknown { get; set; } = [];

    /// <summary>I-10: the instance that has gone back had not opened when it stopped.</summary>
    public bool StoppedUnopened { get; set; }

    /// <summary>I-7 (decision 106): the exporter, where this instance was loaded from a seed; null at a restore from a backup, a backup of a seeded instance included.</summary>
    public SiteId? SeededFrom { get; set; }

    /// <summary>I-10 (decision 98): the instance is a restore that rejoins, or an enabling after an isolated restore, which opens only after such a report.</summary>
    public bool Rejoins { get; set; }

    /// <summary>I-6 (decision 98): the last report came from an instance this site knows to be an older one of the peer, so that the peer is out of reach.</summary>
    public bool LastReportByOlder { get; set; }

    /// <summary>I-10 (decision 98): each stream of this site that an older instance of the peer told of a change other than the one held, with that peer and the lowest sequence told.</summary>
    public Dictionary<OriginStream, (SiteId Peer, Sequence Sequence)> Parted { get; private set; } = [];

    public Hlc? LastHlc { get; set; }

    /// <summary>T-5: the last HLC this site itself stamped. A received change raises LastHlc and is no evidence for the guard, so the guard's first reference is this one.</summary>
    public Hlc? LastStamped { get; set; }

    /// <summary>
    /// I-9, T-5: a load whose adoption was refused, as uncorroborated or because the counter cannot stamp: read-only in maintenance, no mark shown, no incarnation
    /// reported, and completing it answers as the refused load did while the adoption is still refused (decision 61).
    /// </summary>
    public bool AdoptionRefused { get; set; }

    public BootId? GuardBoot { get; set; }

    public TimeSpan GuardMono { get; set; }

    public DateTimeOffset? CorroboratedWall { get; set; }

    public BootId? CorroboratedBoot { get; set; }

    /// <summary>T-5: the second reference of the guard, the time accepted when the boot began (a first start, an acceptance after a reboot, an adoption), with its boot and monotonic reading.</summary>
    public DateTimeOffset? AcceptedWall { get; set; }

    public BootId? AcceptedBoot { get; set; }

    public TimeSpan AcceptedMono { get; set; }

    /// <summary>T-5: after a reboot, a restore or a seed, the time is further ahead than the bound and nothing has corroborated it.</summary>

    /// <summary>
    /// T-5, decision 65 (round fifteen, M23): a site with no peer has to accept the time of a reboot with an audit event, and that event cannot be stamped yet (the logical
    /// counter of the last HLC's millisecond exhausted, the wall clock not past it). The site refuses writes for the exhausted counter meanwhile, not as uncorroborated, and
    /// accepts the time, with that event first, in the first write it can stamp.
    /// </summary>
    public bool AcceptanceOwed { get; set; }
    public bool Awaiting { get; set; }

    /// <summary>D-10: when, in running time, the change began to wait for a missing dependency. Time buffered as unknown or for skew does not count towards the bound: it runs from this.</summary>
    public RunningTime? WaitingSince { get; set; }

    /// <summary>T-8: the origin of the received change that last carried the HLC ahead of the wall clock, or this site.</summary>
    public SiteId? ClockAheadOrigin { get; set; }

    /// <summary>A rejoining restore that could not reach its peer: the high-water mark is not known yet.</summary>
    public bool HwmUnknown { get; set; }

    /// <summary>
    /// I-6 (decision 146): the peer and the incarnation of it whose answer gave this restore its mark, kept also where the site holds no row of the peer's site yet. A mark
    /// whose giver this site knows by now to be an older instance is pending again (<see cref="SiteLogic.MarkPending"/>). Null while the mark is pending, at an isolated restore
    /// and at a seed, where no peer was asked, and where the answer named no incarnation.
    /// </summary>
    public (SiteId Peer, IncarnationId By)? MarkGivenBy { get; set; }

    /// <summary>Site-local (G-6): the chunks this site holds, by generation. Which it holds is its own predicate, not a function of the set.</summary>
    public Dictionary<EntityId, HeldChunks> Chunks { get; private set; } = [];

    /// <summary>The contract on ForgeServedChunks: the chunk sets a test makes this instance serve, whatever it holds.</summary>
    public Dictionary<EntityId, IReadOnlyList<HeldChunk>> ForgedServed { get; private set; } = [];

    /// <summary>Site-local (G-4, G-6): the vectors this site holds, and the generation each was computed for.</summary>
    public Dictionary<ChunkInSpace, EmbeddingView> Vectors { get; private set; } = [];

    public Dictionary<ChunkInSpace, EntityId> VectorGeneration { get; private set; } = [];

    /// <summary>
    /// N-3, G-4 (decision 143): the HLC of the embedding set each vector held came with, which is recorded with the set's coordinates and which the contract's view does not show. It is
    /// part of the row and not of the log: a seed and a backup carry it, and pruning the change leaves it.
    /// </summary>
    public Dictionary<ChunkInSpace, Hlc> VectorHlc { get; private set; } = [];

    /// <summary>Site-local (SiteEmbeddingSpaceState): the role each space has here and the profile run for it.</summary>
    public Dictionary<EntityId, SpaceAtSite> Spaces { get; private set; } = [];

    /// <summary>Site-local (GenerationStore): since when, on both clocks of K-2, a held generation has been neither lexically nor semantically active.</summary>
    public Dictionary<EntityId, (DateTimeOffset Wall, RunningTime Run)> Inactive { get; private set; } = [];

    /// <summary>
    /// Site-local (G-7, decision 78): the running-time counter's reading when this site first held each generation's row (published here, applied, or given by a seed, at
    /// the import), kept while it holds the row, whether or not its chunks are collected. The grace period of a source runs from this for its lexically active generation.
    /// </summary>
    public Dictionary<EntityId, RunningTime> FirstHeld { get; private set; } = [];

    /// <summary>Site-local (G-7): what the reconciler queued for local embedding at its last pass, less what decision 78 takes off between passes.</summary>
    public HashSet<SourceInSpace> Due { get; private set; } = [];

    /// <summary>Site-local (G-8): generations whose chunk set this site asks its peer for, and those no site could supply.</summary>
    public HashSet<EntityId> Want { get; private set; } = [];

    public HashSet<EntityId> Unsupplied { get; private set; } = [];

    /// <summary>G-8, decision 56 (134): the generations this site derived again with another hash than the row records, until it holds chunks under the recorded hash.</summary>
    public HashSet<EntityId> DerivedOtherHash { get; private set; } = [];

    /// <summary>Site-local (K-2, Receipt): when this site stored each delete record, on both clocks, kept apart from the change row.</summary>
    public Dictionary<Coordinates, (DateTimeOffset Stored, RunningTime Run)> Receipts { get; private set; } = [];

    /// <summary>Site-local (K-2): when, in running time, a seed was imported that holds each message in the redacted form; the age of a redaction there runs from the import.</summary>
    public Dictionary<EntityId, RunningTime> SeededRedacted { get; private set; } = [];

    /// <summary>X-6: the rows removed with their page or document, with what an expunge of them still needs; kept apart from the change rows, which pruning folds away.</summary>
    public Dictionary<EntityId, RemovedRow> RemovedRows { get; private set; } = [];

    public PendingAdoption? PendingAdoption { get; set; }

    /// <summary>K-2, K-3 (b): for each audit event, the origin's CreatedAt and when this site stored it on both clocks (a seed's: the import), kept apart from the change row.</summary>
    public Dictionary<Coordinates, (DateTimeOffset CreatedAt, DateTimeOffset Stored, RunningTime Run)> AuditStored { get; private set; } = [];

    /// <summary>K-3 (b): the activity audit events this site has removed, on its own schedule; nothing replicates the removal.</summary>
    public HashSet<EntityId> RemovedAudit { get; private set; } = [];

    /// <summary>N-2: the identifiers of the directory principals whose creation pruning has folded away, or which a seed delivered.</summary>
    public HashSet<EntityId> DirectoryPrincipals { get; private set; } = [];

    /// <summary>
    /// X-8, K-1 (round fourteen, F-36): the details of each audit event row whose change pruning has folded away, or which a seed delivered: a request's principal and
    /// limits, a dismissal's conversation and request. The contract's view of an audit event does not show them, and a flag is computed from them (X-8).
    /// </summary>
    public Dictionary<EntityId, string> AuditDetails { get; private set; } = [];

    /// <summary>
    /// X-8, K-1 (round fourteen, F-36): for each message row whose change pruning has folded away, or which a seed delivered, its conversation and when it was written (the
    /// origin's CreatedAt): whether a conversation falls within a request's period is read from its messages (X-8, decision 61).
    /// </summary>
    public Dictionary<EntityId, (EntityId Conversation, DateTimeOffset WrittenAt)> MessagesWritten { get; private set; } = [];

    /// <summary>I-5 (decision 148): what was said of the incarnations of sites whose row this site does not hold, every report in the order it came, merged in that order when the row arrives.</summary>
    public List<KeptReport> KeptReports { get; private set; } = [];

    /// <summary>
    /// Decision 49: forgeries delivered here, so that each is given coordinates of its own: its sequence is drawn from this count. A backup carries it, so a restored
    /// instance never gives a new forgery the coordinates of one it holds.
    /// </summary>
    public long Forgeries { get; set; }

    /// <summary>
    /// K-1 (decision 122): what the sites that this one has not registered last said of where they serve their streams from, which the alert of pruned history reads as it reads a
    /// registered peer's. Only <see cref="PeerRecord.Pruned"/>, who gave it, and <see cref="PeerRecord.PrunedByOlder"/> are kept here; a registration moves them to the peer's row.
    /// </summary>
    public Dictionary<SiteId, PeerRecord> Unregistered { get; private set; } = [];

    /// <summary>K-4, K-1: how many refusals as deregistered, and how many as not registered, were recorded here: an answer judged later than it came undoes none that came after it.</summary>
    public (long Deregistered, long NotRegistered) Refusals { get; set; }

    /// <summary>
    /// K-1 (decision 162): how many exchanges were answered here, by any instance of any peer, one whose answer this site refused for its rule version among them. The answer to a call, and a
    /// refusal by the peer, are none.
    /// </summary>
    public long ExchangesAnswered { get; set; }

    /// <summary>I-6: this site was restored isolated and has not yet enabled replication: completing the restore leaves it opened isolated.</summary>
    public bool IsolatedRestore { get; set; }

    /// <summary>I-7: a refused `replication enable` left the instance opened isolated, and the alert says why.</summary>
    public bool EnableRefusedAsPruned { get; set; }

    /// <summary>I-7: the peer whose pruned history made the last restore or enable refuse.</summary>
    public SiteId? PrunedFrom { get; set; }

    /// <summary>A restore refused by the pruned-history check before its adoption: no incarnation is adopted, and the instance takes part in no exchange.</summary>
    public bool NotAdopted { get; set; }

    /// <summary>G-3: the generations of which two publications of different text were held; read from what the site holds, so that pruning the change rows does not end the alert.</summary>
    public HashSet<EntityId> ContestedGenerations { get; private set; } = [];

    /// <summary>I-6: the operator gave the acknowledgement to open degraded when the restore started, with a load that rejoins (decision 148).</summary>
    public bool AcknowledgedDegraded { get; set; }

    /// <summary>K-4: the peer refused this site as deregistered; it is read-only.</summary>
    public bool DeregisteredByPeer { get; set; }

    /// <summary>K-4, I-6 (decision 72): the peer site a restore or an enable was pointed at, whose answer to a completion's call gives a pending mark.</summary>
    public SiteId? RestorePeer { get; set; }

    /// <summary>
    /// K-4, decisions 57 and 58 (145, n134): the peer's last answer was the refusal as deregistered. The alert reads this, not the fence: a later answer of any other kind, a
    /// refusal included, ends the alert, while the fence lifts only when an exchange with the peer completes.
    /// </summary>
    public bool LastAnswerDeregistered { get; set; }

    /// <summary>K-3: the record, made at run time, of removals whose rows pruning has folded away: what was removed and by what cause.</summary>
    public RemovalRecord RemovalLog { get; private set; } = new();

    public TimeSpan? CorroboratedSinceBoot { get; set; }

    public TimeSpan RunTimeBase { get; set; }

    public TimeSpan AwakeAtStart { get; set; }

    public bool Running { get; set; }

    public Dictionary<SiteId, PeerRecord> Peers { get; private set; } = [];

    public SiteMode Mode { get; set; } = SiteMode.Open;

    public RestoreStep? RestoreStep { get; set; }

    public Dictionary<OriginStream, Sequence> HighWaterMark { get; private set; } = [];

    /// <summary>Changes turned away at admission: they leave no log row, and the report names them.</summary>
    public List<AdmissionRejection> AdmissionRejections { get; private set; } = [];

    /// <summary>
    /// D-7, decision 55: the changes judged rejected whose rows pruning has folded away: the alert of a rejected change is read from what the site recorded at the rejection, not from
    /// the log. None is ever admitted later (only a change rejected above a fence is, and that one left no row), and a seed carries none.
    /// </summary>
    public List<AdmissionRejection> PrunedRejections { get; private set; } = [];

    public SiteBuild? Build { get; set; }

    /// <summary>
    /// P-9: the rule version the stored projections were computed under, set by a re-projection step; null until the first, the projections being computed under the
    /// build the site ran from its start.
    /// </summary>
    public RuleVersion? ProjectedUnder { get; set; }

    /// <summary>
    /// P-9, X-3 (decision 163): the re-projection step, of which the model stores the rule version alone. "Wherever that step runs", on an earlier version or a later one and on a state put back as
    /// well, "the last pull from each peer counts no more for retention from then on".
    /// </summary>
    public void Reproject(RuleVersion under)
    {
        ProjectedUnder = under;
        foreach (var peer in Peers.Values)
        {
            peer.LastPullCountsNoMore();
        }
    }

    public ReferenceStore Clone() => new()
    {
        Records = [.. Records.Select(r => r.Copy())],
        NextArrival = NextArrival,
        BaseRows = BaseRows,
        BaseHidden = BaseHidden,
        Cursors = new(Cursors),
        LogStarts = new(LogStarts),
        CurrentIncarnations = new(CurrentIncarnations),
        LastCurrent = new(LastCurrent),
        Retired = new(Retired),
        Incarnation = Incarnation,
        OwnSequence = OwnSequence,
        OwnHeadId = OwnHeadId,
        GoneBackFrom = GoneBackFrom,
        PeerToRegister = PeerToRegister,
        CurrentPeerReport = CurrentPeerReport is null ? null : new(CurrentPeerReport),
        CurrentPeerReportBy = CurrentPeerReportBy,
        CurrentPeerWaiting = [.. CurrentPeerWaiting],
        CurrentPeerUnknown = [.. CurrentPeerUnknown],
        StoppedUnopened = StoppedUnopened,
        SeededFrom = SeededFrom,
        Rejoins = Rejoins,
        LastReportByOlder = LastReportByOlder,
        Parted = new(Parted),
        LastHlc = LastHlc,
        LastStamped = LastStamped,
        AdoptionRefused = AdoptionRefused,
        GuardBoot = GuardBoot,
        GuardMono = GuardMono,
        CorroboratedWall = CorroboratedWall,
        CorroboratedSinceBoot = CorroboratedSinceBoot,
        CorroboratedBoot = CorroboratedBoot,
        AcceptedWall = AcceptedWall,
        AcceptedBoot = AcceptedBoot,
        AcceptedMono = AcceptedMono,
        Awaiting = Awaiting,
        AcceptanceOwed = AcceptanceOwed,
        ClockAheadOrigin = ClockAheadOrigin,
        HwmUnknown = HwmUnknown,
        MarkGivenBy = MarkGivenBy,
        Chunks = new(Chunks),
        ForgedServed = new(ForgedServed),
        Vectors = new(Vectors),
        VectorGeneration = new(VectorGeneration),
        VectorHlc = new(VectorHlc),
        Spaces = new(Spaces),
        Inactive = new(Inactive),
        FirstHeld = new(FirstHeld),
        Due = new(Due),
        Want = new(Want),
        Unsupplied = new(Unsupplied),
        DerivedOtherHash = new(DerivedOtherHash),
        Receipts = new(Receipts),
        Forgeries = Forgeries,
        IsolatedRestore = IsolatedRestore,
        EnableRefusedAsPruned = EnableRefusedAsPruned,
        PrunedFrom = PrunedFrom,
        NotAdopted = NotAdopted,
        ContestedGenerations = new(ContestedGenerations),
        AcknowledgedDegraded = AcknowledgedDegraded,
        KeptReports = [.. KeptReports],
        Unregistered = Unregistered.ToDictionary(p => p.Key, p => p.Value.Copy()),
        Refusals = Refusals,
        ExchangesAnswered = ExchangesAnswered,
        DirectoryPrincipals = new(DirectoryPrincipals),
        AuditDetails = new(AuditDetails),
        MessagesWritten = new(MessagesWritten),
        AuditStored = new(AuditStored),
        RemovedAudit = new(RemovedAudit),
        RemovedRows = new(RemovedRows),
        PendingAdoption = PendingAdoption,
        SeededRedacted = new(SeededRedacted),
        DeregisteredByPeer = DeregisteredByPeer,
        RestorePeer = RestorePeer,
        LastAnswerDeregistered = LastAnswerDeregistered,
        RemovalLog = RemovalLog.Copy(),
        RunTimeBase = RunTimeBase,
        AwakeAtStart = AwakeAtStart,
        Running = Running,
        Peers = Peers.ToDictionary(p => p.Key, p => p.Value.Copy()),
        Mode = Mode,
        RestoreStep = RestoreStep,
        HighWaterMark = new(HighWaterMark),
        AdmissionRejections = [.. AdmissionRejections],
        PrunedRejections = [.. PrunedRejections],
        Build = Build,
        ProjectedUnder = ProjectedUnder,
    };

    /// <summary>Replaces this store's content by another's: the commit of a transaction that worked on a copy.</summary>
    /// <summary>
    /// T-5, decision 68: puts back the clock's acceptance as <paramref name="other"/> holds it: whether a time awaits or an acceptance without a peer is owed, the time
    /// accepted and the corroboration readings. For a write that commits no change, which accepts no time.
    /// </summary>
    public void TakeClockAcceptanceFrom(ReferenceStore other)
    {
        ArgumentNullException.ThrowIfNull(other);
        Awaiting = other.Awaiting;
        AcceptanceOwed = other.AcceptanceOwed;
        AcceptedWall = other.AcceptedWall;
        AcceptedBoot = other.AcceptedBoot;
        AcceptedMono = other.AcceptedMono;
        CorroboratedWall = other.CorroboratedWall;
        CorroboratedSinceBoot = other.CorroboratedSinceBoot;
        CorroboratedBoot = other.CorroboratedBoot;
    }

    public void CopyFrom(ReferenceStore other)
    {
        ArgumentNullException.ThrowIfNull(other);
        Records = other.Records;
        NextArrival = other.NextArrival;
        BaseRows = other.BaseRows;
        BaseHidden = other.BaseHidden;
        Cursors = other.Cursors;
        LogStarts = other.LogStarts;
        CurrentIncarnations = other.CurrentIncarnations;
        LastCurrent = other.LastCurrent;
        Retired = other.Retired;
        Incarnation = other.Incarnation;
        OwnSequence = other.OwnSequence;
        OwnHeadId = other.OwnHeadId;
        GoneBackFrom = other.GoneBackFrom;
        PeerToRegister = other.PeerToRegister;
        CurrentPeerReport = other.CurrentPeerReport;
        CurrentPeerReportBy = other.CurrentPeerReportBy;
        CurrentPeerWaiting = other.CurrentPeerWaiting;
        CurrentPeerUnknown = other.CurrentPeerUnknown;
        StoppedUnopened = other.StoppedUnopened;
        SeededFrom = other.SeededFrom;
        Rejoins = other.Rejoins;
        LastReportByOlder = other.LastReportByOlder;
        Parted = other.Parted;
        LastHlc = other.LastHlc;
        LastStamped = other.LastStamped;
        AdoptionRefused = other.AdoptionRefused;
        GuardBoot = other.GuardBoot;
        GuardMono = other.GuardMono;
        CorroboratedWall = other.CorroboratedWall;
        CorroboratedSinceBoot = other.CorroboratedSinceBoot;
        CorroboratedBoot = other.CorroboratedBoot;
        AcceptedWall = other.AcceptedWall;
        AcceptedBoot = other.AcceptedBoot;
        AcceptedMono = other.AcceptedMono;
        Awaiting = other.Awaiting;
        AcceptanceOwed = other.AcceptanceOwed;
        ClockAheadOrigin = other.ClockAheadOrigin;
        HwmUnknown = other.HwmUnknown;
        MarkGivenBy = other.MarkGivenBy;
        Chunks = other.Chunks;
        ForgedServed = other.ForgedServed;
        Vectors = other.Vectors;
        VectorGeneration = other.VectorGeneration;
        VectorHlc = other.VectorHlc;
        Spaces = other.Spaces;
        Inactive = other.Inactive;
        FirstHeld = other.FirstHeld;
        Due = other.Due;
        Want = other.Want;
        Unsupplied = other.Unsupplied;
        DerivedOtherHash = other.DerivedOtherHash;
        Receipts = other.Receipts;
        Forgeries = other.Forgeries;
        IsolatedRestore = other.IsolatedRestore;
        EnableRefusedAsPruned = other.EnableRefusedAsPruned;
        PrunedFrom = other.PrunedFrom;
        NotAdopted = other.NotAdopted;
        ContestedGenerations = other.ContestedGenerations;
        AcknowledgedDegraded = other.AcknowledgedDegraded;
        KeptReports = other.KeptReports;
        Unregistered = other.Unregistered;
        Refusals = other.Refusals;
        ExchangesAnswered = other.ExchangesAnswered;
        DirectoryPrincipals = other.DirectoryPrincipals;
        AuditDetails = other.AuditDetails;
        MessagesWritten = other.MessagesWritten;
        AuditStored = other.AuditStored;
        RemovedAudit = other.RemovedAudit;
        RemovedRows = other.RemovedRows;
        PendingAdoption = other.PendingAdoption;
        SeededRedacted = other.SeededRedacted;
        DeregisteredByPeer = other.DeregisteredByPeer;
        RestorePeer = other.RestorePeer;
        LastAnswerDeregistered = other.LastAnswerDeregistered;
        RemovalLog = other.RemovalLog;
        RunTimeBase = other.RunTimeBase;
        AwakeAtStart = other.AwakeAtStart;
        Running = other.Running;
        Peers = other.Peers;
        Mode = other.Mode;
        RestoreStep = other.RestoreStep;
        HighWaterMark = other.HighWaterMark;
        AdmissionRejections = other.AdmissionRejections;
        PrunedRejections = other.PrunedRejections;
        Build = other.Build;
        ProjectedUnder = other.ProjectedUnder;
    }
}
