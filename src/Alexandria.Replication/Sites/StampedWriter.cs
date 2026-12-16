using Alexandria.Core;
using Alexandria.Core.Clocks;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Changes;
using Alexandria.Replication.Derived;
using Alexandria.Replication.Projections;

namespace Alexandria.Replication.Sites;

/// <summary>
/// The writes of one stamped transaction. Every change is logged in the same transaction as its
/// rows, in the order logged, each taking the next sequence (T-1) and the transaction's one HLC
/// (T-2); and its rows are written by the same rule that applies the change at a receiver
/// (<see cref="ChangeRules"/>), so that a local write and the applier decide alike and every row
/// records the coordinates of the change that created it (N-3). Every change takes its purge scope
/// from the row of the X-9 table its rule declares (<see cref="ChangeRule.ScopeOf"/>), and is stored
/// in the form X-5 gives it at this site. Every stamped path opens one with <see cref="Open"/>,
/// which records an acceptance of a rebooted time by a site with no peer before anything else (T-5).
/// </summary>
public sealed class StampedWriter
{
    private readonly List<ChangeEnvelope> _logged = [];
    private readonly ApplyContext _apply;

    private StampedWriter(SiteEnvironment environment, ISiteWriter writer, Stamp stamp, RunningTime runTime, CancellationToken cancellationToken)
    {
        Environment = environment;
        Data = writer;
        Stamp = stamp;
        RunTime = runTime;
        _apply = new ApplyContext(writer, stamp.Counter, cancellationToken) { Now = stamp.WallClock, RunTime = runTime };
    }

    /// <summary>
    /// The writer of a stamped transaction. When the guard accepted the time because the site has no
    /// peer, the acceptance is recorded first, by an administrative audit event in the same
    /// transaction (T-5), whichever path stamped it: a start, a local write or an adoption. Its target
    /// is the site, as for the site's other administrative events of its own, its initialisation
    /// and an incarnation's adoption (decision 59, the fuzzer's c19).
    /// </summary>
    public static async Task<StampedWriter> Open(
        SiteEnvironment environment, ISiteWriter writer, Stamp stamp, RunningTime runTime, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(stamp);
        var stamped = new StampedWriter(environment, writer, stamp, runTime, cancellationToken);
        if (stamp.Corroborated == CorroborationSource.NoPeer)
        {
            await stamped.Audit(
                AuditClass.Administrative,
                AuditActions.ClockAcceptedWithoutPeer,
                null,
                new EntityRef(EntityKind.Site, new EntityId(environment.Site.Value)),
                new { Source = "NoPeer" });
        }

        return stamped;
    }

    public SiteEnvironment Environment { get; }

    /// <summary>The transaction's reads and its unstamped writes.</summary>
    public ISiteWriter Data { get; }

    public Stamp Stamp { get; }

    public Hlc Hlc => Stamp.Hlc;

    /// <summary>
    /// Whether <see cref="Open"/> logged the event of a time accepted because the site has no peer
    /// (T-5). That event is a change of its own: the transaction carries it whatever else the write
    /// changes, and commits it even where the write would change nothing else (decision 68).
    /// </summary>
    public bool AcceptsWithoutPeer => Stamp.Corroborated == CorroborationSource.NoPeer;

    public RunningTime RunTime { get; }

    /// <summary>The changes logged so far, in order.</summary>
    public IReadOnlyList<ChangeEnvelope> Logged => _logged;

    /// <summary>
    /// The context the transaction's rules write through: what a local write of derived data reads
    /// and writes beside its changes (G-6, G-8), and the sources it published, embedded or collected
    /// a generation of (D-4).
    /// </summary>
    internal ApplyContext Context => _apply;

    /// <summary>
    /// What follows the writes of a local transaction, in it: every embedding set waiting for a
    /// generation of a source one of whose generations the write published, embedded or collected
    /// is judged again, as <paramref name="build"/> reads it (D-4), with the applied watermarks of
    /// what left the buffer (D-5); and the record of since when the generations the write touched
    /// have not been active is brought up to date (G-6). A write that touches no derived data does
    /// nothing here.
    /// </summary>
    public async Task Settle(BuildProfile? build)
    {
        foreach (var source in _apply.GenerationEvents)
        {
            _apply.Activity.Note(source);
        }

        if (build is not null && _apply.GenerationEvents.Count != 0)
        {
            await Data.Flush(_apply.CancellationToken);
            var receiver = new Receiver(_apply, build, Environment.SkewBound, Stamp.WallClock, RunTime);
            await receiver.JudgeWaitingAgain();
            await receiver.UpdateWatermarks();
        }

        // A write that applied a site's row where none was held merges what was kept of it (I-5).
        await IncarnationMerge.MergeKept(_apply);

        await DerivedActivity.Refresh(Data, _apply.Activity, Stamp.WallClock, RunTime, _apply.CancellationToken);
    }

    /// <summary>
    /// Logs one change, with the next sequence, the transaction's HLC, the wall clock of the stamp as
    /// its creation time, its payload as JSON and the purge scope its rule's row of X-9 gives it
    /// (<paramref name="belongsTo"/> names what that row's scope holds besides the entity; a revision's
    /// page or document is its graph's owner), and writes its rows by its rule. Returns it as logged.
    /// </summary>
    public Task<ChangeEnvelope> Record<TPayload>(
        EntityRef entity,
        OperationKind operation,
        TPayload payload,
        EntityId? actor,
        ValueSet<EntityRef>? dependencies = null,
        RevisionGraphFields? revisionGraph = null,
        ValueSet<ContentHash>? blobHashes = null,
        IReadOnlyList<EntityRef>? belongsTo = null)
    {
        var rule = RuleOf(new ChangeType(entity.Kind, operation));
        var owners = belongsTo ?? (revisionGraph is { } graph ? [graph.Owner] : []);
        var change = new ChangeEnvelope(
            Environment.NewChangeId(),
            Stamp.Take(),
            Hlc,
            Stamp.WallClock,
            entity.Kind,
            entity.Id,
            rule.ScopeOf(entity, [.. owners]),
            operation,
            CoreJson.Serialize(payload),
            dependencies ?? ValueSet<EntityRef>.Empty,
            actor,
            blobHashes ?? ValueSet<ContentHash>.Empty,
            isStub: false,
            revisionGraph);
        return Log(change, rule, null);
    }

    /// <summary>
    /// Logs a purge (X-1): its scope is empty (X-9); it carries the removal version this build
    /// implements for the entity's kind (D-9), the root whose purge lock it takes and, for a revision
    /// or version, the revision's stub (X-6). Its rule merges it into the purge set and removes what
    /// X-5 lists, and its effects on the log and the buffer follow in the same transaction, as
    /// <paramref name="build"/> reads what they touch: a message waiting as a change of a type it does
    /// not know is left for its judgement again (D-9).
    /// </summary>
    public Task<ChangeEnvelope> RecordPurge(
        EntityRef entity, PurgePayload payload, EntityId? actor, BuildProfile build, EntityRef root, RevisionStub? stub)
    {
        ArgumentNullException.ThrowIfNull(build);
        var rule = RuleOf(new ChangeType(entity.Kind, OperationKind.Purge));
        var change = new ChangeEnvelope(
            Environment.NewChangeId(),
            Stamp.Take(),
            Hlc,
            Stamp.WallClock,
            entity.Kind,
            entity.Id,
            rule.ScopeOf(entity),
            OperationKind.Purge,
            CoreJson.Serialize(payload),
            ValueSet<EntityRef>.Empty,
            actor,
            ValueSet<ContentHash>.Empty,
            isStub: false,
            removalVersion: build.RemovalVersionOf(entity.Kind),
            purgeRoot: root,
            purgedRevision: stub);
        return Log(change, rule, build);
    }

    /// <summary>
    /// Records an audit event and logs its creation. Its details are identifiers and enumerated
    /// values only (X-9); its scope is empty.
    /// </summary>
    public async Task<EntityRef> Audit(AuditClass auditClass, string action, EntityId? actor, EntityRef? target, object details)
    {
        var entity = new EntityRef(EntityKind.AuditEvent, Environment.NewId());
        await Record(
            entity,
            OperationKind.Create,
            new AuditEventPayload(auditClass, Environment.Site, action, target?.Kind, target?.Id, CoreJson.Serialize(details)),
            actor);
        return entity;
    }

    private static ChangeRule RuleOf(ChangeType type) =>
        ChangeRules.Find(type) ?? throw new InvalidOperationException($"This build has no rule for the change it writes, {type}.");

    /// <summary>
    /// Stores the change in the form this site keeps it (X-5: a citation of a purged source has blank
    /// quoted text; X-7: a message that drew on an expunged source is redacted; in the row and in the
    /// payload), applies it by its rule, carries out what a purge does to the log and the buffer, as
    /// <paramref name="build"/> reads them, and brings the projections up to date (P-1).
    /// </summary>
    private async Task<ChangeEnvelope> Log(ChangeEnvelope logged, ChangeRule rule, BuildProfile? build)
    {
        var cancellationToken = _apply.CancellationToken;
        foreach (var entity in logged.PurgeScope.Entities)
        {
            if (await Data.Find<PurgedEntityRow>(entity.Id, cancellationToken) is not null)
            {
                throw new InvalidOperationException(
                    $"A site's own {logged.Type} names the purged {entity} in its scope: its handler's purge check refuses such a write first (X-2).");
            }
        }

        var change = await PurgeForms.Stored(Data, logged, null, cancellationToken);
        Data.AddChange(ChangeRow.From(change, Stamp.WallClock, RunTime));
        _logged.Add(change);
        _apply.TakeWritten();
        var disposition = await rule.Apply(_apply, change);
        var expected = disposition.Kind == DispositionKind.Applied
            || (change.Operation == OperationKind.Purge && disposition.Kind == DispositionKind.Merged);
        if (!expected)
        {
            throw new InvalidOperationException($"A site's own {change.Type} at {change.Coordinates} was {disposition}: its handler validated it, so it alters its rows.");
        }

        await Data.Flush(cancellationToken);
        if (change.Operation == OperationKind.Purge)
        {
            // Buffered changes of the purged entity leave the buffer as stubs (X-5): the applied
            // watermarks of their streams move past them now (D-5).
            var left = await PurgeLog.Apply(Data, change, build ?? throw new InvalidOperationException("A purge is logged through RecordPurge, with the build that applies it."), cancellationToken);
            await Watermarks.Update(Data, left.Select(l => l.Coordinates.Stream), cancellationToken);
        }

        var written = _apply.TakeWritten();
        await IncrementalProjection.Update(Data, written, cancellationToken);
        _apply.Activity.Note(written);
        return change;
    }
}
