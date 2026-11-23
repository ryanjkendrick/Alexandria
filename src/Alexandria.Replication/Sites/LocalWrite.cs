using Alexandria.Core;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Sites;

/// <summary>
/// A local write through a domain handler, in one transaction. Everything a decision reads, and
/// every decision, is under the exclusion, so that nothing it reads can change before it commits:
/// first the site's own refusals (a fenced incarnation, no adopted incarnation, a restore in
/// progress), then the clock guard and the HLC (T-5, T-3), then the handler's own validation, whose
/// refusal ranks after them (finding H3), and only then the stamped rows and their changes. A
/// refused write rolls back: it takes no sequence and leaves the log and the clock as they were
/// (T-1). The fence is read under the same exclusion as the sequence is taken, so that a write and
/// the exchange that fences the instance are ordered: the write commits first and is at or below
/// the fence the exchange then reports, or the fence comes first and the write is refused (I-8).
/// Before the exclusion a handler may only write unstamped rows that no decision reads
/// (<see cref="ISiteTransaction{T}"/>).
/// </summary>
public abstract class LocalWrite<T> : ISiteTransaction<LocalWriteOutcome<T>>
{
    protected LocalWrite(SiteEnvironment environment, Func<RunningTime> runTime)
    {
        Environment = environment ?? throw new ArgumentNullException(nameof(environment));
        RunTime = runTime ?? throw new ArgumentNullException(nameof(runTime));
    }

    protected SiteEnvironment Environment { get; }

    protected Func<RunningTime> RunTime { get; }

    /// <summary>Unstamped rows no decision reads, written before the exclusion; none by default.</summary>
    public virtual Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task<TransactionEnd<LocalWriteOutcome<T>>> UnderExclusion(
        ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (await SiteRules.RefusalBeforeStamp(writer, counter, Environment.Site, cancellationToken) is { } refused)
        {
            return Refuse(refused);
        }

        var hasPeer = (await writer.Peers(cancellationToken)).Any(p => p.IsPeer);
        var decision = Stamp.Decide(counter!, Environment.Now(), Environment.SkewBound, () => Environment.Synchronisation.IsSynchronised, hasPeer);
        if (decision.Stamp is not { } stamp)
        {
            return Refuse(SiteRules.RefusalOf(decision.Refusal!.Value));
        }

        if (await Validate(writer, cancellationToken) is { } refusal)
        {
            return Refuse(refusal);
        }

        var runTime = RunTime();
        var stamped = await StampedWriter.Open(Environment, writer, stamp, runTime, cancellationToken);
        var result = await Write(stamped, cancellationToken);
        if (!ShouldCommit(stamped))
        {
            return TransactionEnd<LocalWriteOutcome<T>>.RolledBack(new LocalWriteOutcome<T>(result, null, [], null));
        }

        var outcome = new LocalWriteOutcome<T>(result, null, stamped.Logged, stamped.Logged.Count == 0 ? null : stamp.Hlc);
        return TransactionEnd<LocalWriteOutcome<T>>.Committed(outcome, stamp.Complete(runTime));
    }

    /// <summary>The handler's own validation, under the exclusion: null to proceed.</summary>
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
    /// <summary>
    /// The site's own refusals of a write, read under the exclusion before anything is stamped, in
    /// their order: an instance that fenced itself writes nothing of its own, for good (I-8); one
    /// that has adopted no incarnation writes nothing before it does (I-9); and one between its
    /// adoption and the open check is in maintenance. Null when none applies, and then the counter
    /// has an incarnation.
    /// </summary>
    public static async Task<WriteRefusal?> RefusalBeforeStamp(ISiteReader reader, SiteCounter? counter, SiteId self, CancellationToken cancellationToken)
    {
        if (await IncarnationMerge.IsFenced(reader, counter, self, cancellationToken))
        {
            return WriteRefusal.ReadOnlyBecause(ReadOnlyCause.IncarnationRetired);
        }

        if (counter?.Incarnation is null)
        {
            return WriteRefusal.NotAdopted;
        }

        return (await reader.State(cancellationToken))?.Mode == ServiceMode.Maintenance
            ? WriteRefusal.ReadOnlyBecause(ReadOnlyCause.Maintenance)
            : null;
    }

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
        ReadOnlyCause.IncarnationRetired => SiteAlertKind.SelfFenced,
        _ => null,
    };
}
