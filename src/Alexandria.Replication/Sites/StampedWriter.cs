using Alexandria.Core;
using Alexandria.Core.Clocks;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;

namespace Alexandria.Replication.Sites;

/// <summary>
/// The writes of one stamped transaction: every row it creates records the coordinates of the
/// change that created it (N-3), every change and register carries the transaction's one HLC (T-2),
/// and every change is logged in the same transaction as its rows, in the order logged, each taking
/// the next sequence (T-1). Every stamped path opens one with <see cref="Open"/>, which records an
/// acceptance of a rebooted time by a site with no peer before anything else (T-5).
/// </summary>
public sealed class StampedWriter
{
    private readonly List<ChangeEnvelope> _logged = [];

    private StampedWriter(SiteEnvironment environment, ISiteWriter writer, Stamp stamp, RunningTime runTime)
    {
        Environment = environment;
        Data = writer;
        Stamp = stamp;
        RunTime = runTime;
    }

    /// <summary>
    /// The writer of a stamped transaction. When the guard accepted the time because the site has no
    /// peer, the acceptance is recorded first, by an administrative audit event in the same
    /// transaction (T-5), whichever path stamped it: a start, a local write or an adoption.
    /// </summary>
    public static StampedWriter Open(SiteEnvironment environment, ISiteWriter writer, Stamp stamp, RunningTime runTime)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(stamp);
        var stamped = new StampedWriter(environment, writer, stamp, runTime);
        if (stamp.Corroborated == CorroborationSource.NoPeer)
        {
            stamped.Audit(AuditClass.Administrative, AuditActions.ClockAcceptedWithoutPeer, null, null, new { Source = "NoPeer" });
        }

        return stamped;
    }

    public SiteEnvironment Environment { get; }

    /// <summary>The transaction's reads and its unstamped writes.</summary>
    public ISiteWriter Data { get; }

    public Stamp Stamp { get; }

    public Hlc Hlc => Stamp.Hlc;

    public RunningTime RunTime { get; }

    /// <summary>The changes logged so far, in order.</summary>
    public IReadOnlyList<ChangeEnvelope> Logged => _logged;

    /// <summary>The field clocks of a row whose every field this transaction writes (R-2).</summary>
    public ValueMap<string, Hlc> FieldHlcs(params string[] fields) =>
        new(fields.Select(f => KeyValuePair.Create(f, Hlc)));

    /// <summary>
    /// Logs one change: the next sequence, the transaction's HLC, the wall clock of the stamp as its
    /// creation time, and its payload as JSON. Returns its coordinates, for the rows it created.
    /// </summary>
    public Coordinates Log<TPayload>(
        EntityRef entity,
        OperationKind operation,
        PurgeScope scope,
        TPayload payload,
        EntityId? actor,
        ValueSet<EntityRef>? dependencies = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var coordinates = Stamp.Take();
        var change = new ChangeEnvelope(
            Environment.NewChangeId(),
            coordinates,
            Hlc,
            Stamp.WallClock,
            entity.Kind,
            entity.Id,
            scope,
            operation,
            CoreJson.Serialize(payload),
            dependencies ?? ValueSet<EntityRef>.Empty,
            actor,
            ValueSet<ContentHash>.Empty,
            isStub: false);
        Data.AddChange(ChangeRow.From(change, Stamp.WallClock, RunTime));
        _logged.Add(change);
        return coordinates;
    }

    /// <summary>
    /// Records an audit event and logs its creation. Its details are identifiers and enumerated
    /// values only (X-9); its scope is empty.
    /// </summary>
    public EntityRef Audit(AuditClass auditClass, string action, EntityId? actor, EntityRef? target, object details)
    {
        var id = Environment.NewId();
        var entity = new EntityRef(EntityKind.AuditEvent, id);
        var detailText = CoreJson.Serialize(details);
        var origin = Log(
            entity,
            OperationKind.Create,
            PurgeScope.Empty,
            new AuditEventPayload(auditClass, Environment.Site, action, target?.Kind, target?.Id, detailText),
            actor);
        Data.Add(new AuditEventRow
        {
            Id = id,
            Hlc = Hlc,
            CreatedAt = Stamp.WallClock,
            Class = auditClass,
            SiteId = Environment.Site,
            ActorId = actor,
            Action = action,
            TargetType = target?.Kind,
            TargetId = target?.Id,
            Details = detailText,
            Origin = origin,
        });
        return entity;
    }
}
