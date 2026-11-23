using Alexandria.Core;
using Alexandria.Core.Clocks;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Changes;
using Alexandria.Replication.Projections;

namespace Alexandria.Replication.Sites;

/// <summary>
/// The writes of one stamped transaction. Every change is logged in the same transaction as its
/// rows, in the order logged, each taking the next sequence (T-1) and the transaction's one HLC
/// (T-2); and its rows are written by the same rule that applies the change at a receiver
/// (<see cref="ChangeRules"/>), so that a local write and the applier decide alike and every row
/// records the coordinates of the change that created it (N-3). Every stamped path opens one with
/// <see cref="Open"/>, which records an acceptance of a rebooted time by a site with no peer before
/// anything else (T-5).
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
        _apply = new ApplyContext(writer, stamp.Counter, cancellationToken);
    }

    /// <summary>
    /// The writer of a stamped transaction. When the guard accepted the time because the site has no
    /// peer, the acceptance is recorded first, by an administrative audit event in the same
    /// transaction (T-5), whichever path stamped it: a start, a local write or an adoption.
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
            await stamped.Audit(AuditClass.Administrative, AuditActions.ClockAcceptedWithoutPeer, null, null, new { Source = "NoPeer" });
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

    /// <summary>
    /// Logs one change, with the next sequence, the transaction's HLC, the wall clock of the stamp as
    /// its creation time and its payload as JSON, and writes its rows by its rule. Returns it.
    /// </summary>
    public async Task<ChangeEnvelope> Record<TPayload>(
        EntityRef entity,
        OperationKind operation,
        PurgeScope scope,
        TPayload payload,
        EntityId? actor,
        ValueSet<EntityRef>? dependencies = null,
        RevisionGraphFields? revisionGraph = null,
        ValueSet<ContentHash>? blobHashes = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var change = new ChangeEnvelope(
            Environment.NewChangeId(),
            Stamp.Take(),
            Hlc,
            Stamp.WallClock,
            entity.Kind,
            entity.Id,
            scope,
            operation,
            CoreJson.Serialize(payload),
            dependencies ?? ValueSet<EntityRef>.Empty,
            actor,
            blobHashes ?? ValueSet<ContentHash>.Empty,
            isStub: false,
            revisionGraph);
        Data.AddChange(ChangeRow.From(change, Stamp.WallClock, RunTime));
        _logged.Add(change);
        var rule = ChangeRules.Find(change.Type)
            ?? throw new InvalidOperationException($"This build has no rule for the change it writes, {change.Type}.");
        _apply.TakeWritten();
        var disposition = await rule.Apply(_apply, change);
        if (disposition.Kind != DispositionKind.Applied)
        {
            throw new InvalidOperationException($"A site's own {change.Type} at {change.Coordinates} was {disposition}: its handler validated it, so it alters its rows.");
        }

        await Data.Flush(_apply.CancellationToken);
        await IncrementalProjection.Update(Data, _apply.TakeWritten(), _apply.CancellationToken);
        return change;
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
            PurgeScope.Empty,
            new AuditEventPayload(auditClass, Environment.Site, action, target?.Kind, target?.Id, CoreJson.Serialize(details)),
            actor);
        return entity;
    }
}
