using Alexandria.Core;
using Alexandria.Core.Clocks;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Sites;

/// <summary>
/// A local write through a domain handler, in one transaction. First, outside the exclusion, the
/// handler's reads and validation. Then, under the exclusion: the site's own refusals (a restore in
/// progress, no adopted incarnation), the clock guard and the HLC (T-5, T-3), the handler's own
/// refusal, which ranks after them (finding H3), and only then the stamped rows and their changes.
/// A refused write rolls back: it takes no sequence and leaves the log and the clock as they were
/// (T-1). When the guard accepts a rebooted time because the site has no peer, the acceptance is
/// recorded by an audit event in the same transaction (T-5).
/// </summary>
public abstract class LocalWrite<T> : ISiteTransaction<LocalWriteOutcome<T>>
{
    private bool _hasPeer;
    private WriteRefusal? _refusal;

    protected LocalWrite(SiteEnvironment environment, Func<RunningTime> runTime)
    {
        Environment = environment ?? throw new ArgumentNullException(nameof(environment));
        RunTime = runTime ?? throw new ArgumentNullException(nameof(runTime));
    }

    protected SiteEnvironment Environment { get; }

    protected Func<RunningTime> RunTime { get; }

    public async Task Prepare(ISiteWriter writer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        _hasPeer = (await writer.Peers(cancellationToken)).Any(p => p.IsPeer);
        _refusal = await Validate(writer, cancellationToken);
    }

    public async Task<TransactionEnd<LocalWriteOutcome<T>>> UnderExclusion(
        ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if ((await writer.State(cancellationToken))?.Mode == ServiceMode.Maintenance)
        {
            return Refuse(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.Maintenance));
        }

        if (counter is null)
        {
            return Refuse(WriteRefusal.NotAdopted);
        }

        var decision = Stamp.Decide(counter, Environment.Now(), Environment.SkewBound, () => Environment.Synchronisation.IsSynchronised, _hasPeer);
        if (decision.Stamp is not { } stamp)
        {
            return Refuse(SiteRules.RefusalOf(decision.Refusal!.Value));
        }

        if (_refusal is { } refusal)
        {
            return Refuse(refusal);
        }

        var runTime = RunTime();
        var stamped = new StampedWriter(Environment, writer, stamp, runTime);
        if (stamp.Corroborated == CorroborationSource.NoPeer)
        {
            stamped.Audit(AuditClass.Administrative, AuditActions.ClockAcceptedWithoutPeer, null, null, new { Source = "NoPeer" });
        }

        var result = await Write(stamped, cancellationToken);
        if (!ShouldCommit(stamped))
        {
            return TransactionEnd<LocalWriteOutcome<T>>.RolledBack(new LocalWriteOutcome<T>(result, null, [], null));
        }

        var outcome = new LocalWriteOutcome<T>(result, null, stamped.Logged, stamped.Logged.Count == 0 ? null : stamp.Hlc);
        return TransactionEnd<LocalWriteOutcome<T>>.Committed(outcome, stamp.Complete(runTime));
    }

    /// <summary>The handler's own validation, before the exclusion: null to proceed.</summary>
    protected virtual Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken) =>
        Task.FromResult<WriteRefusal?>(null);

    /// <summary>The handler's stamped rows and changes.</summary>
    protected abstract Task<T> Write(StampedWriter writer, CancellationToken cancellationToken);

    /// <summary>Whether a write that reached its stamped part commits; one that wrote nothing may roll back.</summary>
    protected virtual bool ShouldCommit(StampedWriter writer) => true;

    private static TransactionEnd<LocalWriteOutcome<T>> Refuse(WriteRefusal refusal) =>
        TransactionEnd<LocalWriteOutcome<T>>.RolledBack(LocalWriteOutcome<T>.Refused(refusal));
}

/// <summary>Mappings from the kernel's decisions to the site's refusals and alerts.</summary>
internal static class SiteRules
{
    public static WriteRefusal RefusalOf(StampRefusal refusal) => refusal switch
    {
        StampRefusal.NotAdopted => WriteRefusal.NotAdopted,
        StampRefusal.ClockJumped => WriteRefusal.ReadOnlyBecause(ReadOnlyCause.ClockJumped),
        StampRefusal.ClockUncorroborated => WriteRefusal.ReadOnlyBecause(ReadOnlyCause.ClockUncorroborated),
        StampRefusal.LogicalCounterExhausted => WriteRefusal.ReadOnlyBecause(ReadOnlyCause.LogicalCounterExhausted),
        _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, null),
    };

    public static SiteAlertKind? AlertOf(ReadOnlyCause? cause) => cause switch
    {
        ReadOnlyCause.ClockJumped => SiteAlertKind.ClockJumped,
        ReadOnlyCause.ClockUncorroborated => SiteAlertKind.ClockUncorroborated,
        ReadOnlyCause.LogicalCounterExhausted => SiteAlertKind.LogicalCounterExhausted,
        _ => null,
    };
}
