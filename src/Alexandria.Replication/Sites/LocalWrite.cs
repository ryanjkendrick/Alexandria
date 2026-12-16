using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;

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

    /// <summary>
    /// The build a write that publishes, embeds or collects a generation judges the waiting embedding
    /// sets of its source again by (D-4); null for every other write.
    /// </summary>
    protected virtual BuildProfile? Build => null;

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

        var hasPeer = SiteRules.HasPeer(await writer.Peers(cancellationToken), await writer.State(cancellationToken));
        var decision = Stamp.Decide(counter!, Environment.Now(), Environment.SkewBound, () => Environment.Synchronisation.IsSynchronised, hasPeer);
        if (decision.Stamp is not { } stamp)
        {
            return Refuse(SiteRules.RefusalOf(decision.Refusal!.Value));
        }

        // The purge check (X-2), after the site's own refusals and before the handler's validation
        // (finding H3), under the exclusion that every purge is applied under too: no purge of an
        // entity the write names commits between this check and the write's commit. It reads the
        // purge set whether or not the entity's rows remain.
        foreach (var entity in await PurgeChecked(writer, cancellationToken))
        {
            if (await writer.Find<PurgedEntityRow>(entity.Id, cancellationToken) is not null)
            {
                return Refuse(WriteRefusal.PurgedBecause(entity));
            }
        }

        if (await Validate(writer, cancellationToken) is { } refusal)
        {
            return Refuse(refusal);
        }

        var runTime = RunTime();
        var stamped = await StampedWriter.Open(Environment, writer, stamp, runTime, cancellationToken);
        var result = await Write(stamped, cancellationToken);
        if (RefusedWhileWriting is { } late)
        {
            return Refuse(late);
        }

        await stamped.Settle(Build);
        if (!IsWrite || (!stamped.AcceptsWithoutPeer && !ShouldCommit(stamped)))
        {
            return TransactionEnd<LocalWriteOutcome<T>>.RolledBack(new LocalWriteOutcome<T>(result, null, [], null) { KeptNothing = true });
        }

        var outcome = new LocalWriteOutcome<T>(result, null, stamped.Logged, stamped.Logged.Count == 0 ? null : stamp.Hlc);
        return TransactionEnd<LocalWriteOutcome<T>>.Committed(outcome, stamp.Complete(runTime));
    }

    /// <summary>
    /// A refusal the handler reached while writing, where only what it would write decides it (a
    /// local publication of embeddings that would write no vector, D-4); the transaction keeps
    /// nothing, as for any refusal.
    /// </summary>
    protected WriteRefusal? RefusedWhileWriting { get; set; }

    /// <summary>The handler's own validation, under the exclusion: null to proceed.</summary>
    protected virtual Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken) =>
        Task.FromResult<WriteRefusal?>(null);

    /// <summary>
    /// The entities the purge check reads for this write (X-2): those of the purge scopes of the
    /// changes it would log that exist before it (an entity it creates is new, and cannot be purged),
    /// and its purge references that refuse it (the project a page or document is created in or moved
    /// into). Read under the exclusion; none by default.
    /// </summary>
    protected virtual Task<IReadOnlyList<EntityRef>> PurgeChecked(ISiteReader reader, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<EntityRef>>([]);

    /// <summary>
    /// The purge check's entities for a write about an existing entity: the entity, and for an
    /// attachment its page, which the attachment's scope holds (X-9). Where the attachment's row is
    /// gone, removed with its page, the record of removals names the purge that removed it, and so
    /// its page: the write is refused as purged whether or not the rows remain.
    /// </summary>
    protected static async Task<IReadOnlyList<EntityRef>> ScopeOfExisting(ISiteReader reader, EntityRef entity, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (entity.Kind != EntityKind.Attachment)
        {
            return [entity];
        }

        if (await reader.Find<AttachmentRow>(entity.Id, cancellationToken) is { } attachment)
        {
            return [entity, new EntityRef(EntityKind.Page, attachment.PageId)];
        }

        var removedBy = (await reader.RemovalsOf(entity, cancellationToken))
            .Select(r => r.PurgedEntity)
            .OfType<EntityRef>()
            .Where(p => p.Kind == EntityKind.Page);
        return [entity, .. removedBy];
    }

    /// <summary>The handler's stamped rows and changes.</summary>
    protected abstract Task<T> Write(StampedWriter writer, CancellationToken cancellationToken);

    /// <summary>
    /// Whether what the write's own part did, a change logged or an unstamped row kept, is to be
    /// kept; one that kept nothing rolls back (K-2; decision 58), and its time is not accepted. The
    /// event of a time a site with no peer accepts is a change of its own, logged before the write's
    /// (<see cref="StampedWriter.AcceptsWithoutPeer"/>): a write that carries it commits whatever
    /// this says, the event its only change where the write changed nothing else, and the time is
    /// accepted there (T-5; decision 68).
    /// </summary>
    protected virtual bool ShouldCommit(StampedWriter writer) => true;

    /// <summary>
    /// Whether this transaction, as it found things under the exclusion, is a write: read once it has
    /// written. One that is not keeps nothing whatever it found, the event of a time a site with no
    /// peer accepts included; that time is accepted, with its event first, in the first write that
    /// follows (T-5; decision 68, "the first write it can stamp"). Two are not: the check that opens a
    /// write of several transactions (an expunge, a request on a principal's conversations), which
    /// judges that write's refusals, the guard among them, so that a write refused before its first
    /// transaction commits keeps nothing; and a step of a job that finds nothing to do, as a pass of
    /// retention that finds nothing to purge.
    /// </summary>
    protected virtual bool IsWrite => true;

    private static TransactionEnd<LocalWriteOutcome<T>> Refuse(WriteRefusal refusal) =>
        TransactionEnd<LocalWriteOutcome<T>>.RolledBack(LocalWriteOutcome<T>.Refused(refusal));
}

/// <summary>Mappings from the kernel's decisions to the site's refusals and alerts.</summary>
internal static class SiteRules
{
    /// <summary>
    /// The site's own refusals of a write, read under the exclusion before anything is stamped, in
    /// their order: an instance that has gone back writes nothing, for good, unless it has adopted no
    /// incarnation, which is refused as that (I-10, I-9); an instance that fenced itself writes
    /// nothing of its own, for good (I-8); one
    /// that has adopted no incarnation writes nothing before it does (I-9); one between its
    /// adoption and the open check is in maintenance; and one a peer refused as deregistered writes
    /// nothing that would reach nobody, until the peer registers it again and an exchange with it
    /// completes (K-4). Null when none applies, and then the counter has an incarnation. With
    /// <paramref name="liftMaintenance"/> the refusal of maintenance alone is lifted, and every
    /// other is judged as it would be were the instance open (T-6, decision 63).
    /// </summary>
    public static async Task<WriteRefusal?> RefusalBeforeStamp(
        ISiteReader reader, SiteCounter? counter, SiteId self, CancellationToken cancellationToken, bool liftMaintenance = false)
    {
        var state = await reader.State(cancellationToken);
        if (state?.GoneBack == true && counter?.Incarnation is not null)
        {
            return WriteRefusal.ReadOnlyBecause(ReadOnlyCause.GoneBack);
        }

        if (await IncarnationMerge.IsFenced(reader, counter, self, cancellationToken))
        {
            return WriteRefusal.ReadOnlyBecause(ReadOnlyCause.IncarnationRetired);
        }

        if (counter?.Incarnation is null)
        {
            return WriteRefusal.NotAdopted;
        }

        if (state?.Mode == ServiceMode.Maintenance && !liftMaintenance)
        {
            return WriteRefusal.ReadOnlyBecause(ReadOnlyCause.Maintenance);
        }

        return IsDeregistered(await reader.Peers(cancellationToken), state) ? WriteRefusal.ReadOnlyBecause(ReadOnlyCause.DeregisteredByPeer) : null;
    }

    /// <summary>
    /// K-4: whether a peer's refusal of this site as deregistered fences it. The fence is written
    /// under the exclusion as the refusal arrives and cleared by the next exchange with that peer
    /// that completes, which it can only once the peer has registered the site again; a later
    /// refusal of another kind completes nothing and leaves it (decision 59, the fuzzer's n134). A
    /// site that holds no row for the site that refused it keeps the fence on its state (decision
    /// 61, the fuzzer's l59): the reason, that anything it wrote would reach nobody, is the same.
    /// </summary>
    public static bool IsDeregistered(IEnumerable<ReplicationPeerRow> peers, SiteStateRow? state) =>
        peers.Any(p => p.IsPeer && p.FencedAsDeregistered) || state?.FencedAsDeregisteredWithoutPeerRow == true;

    /// <summary>
    /// K-4: whether a peer of this site answered it last with the deregistered refusal, which the
    /// alert follows (decisions 57 and 58, the fuzzer's 145 and n134); for a site that holds no row
    /// for the site that refused it, as its state keeps it (decision 61, the fuzzer's l59).
    /// </summary>
    /// <summary>
    /// Whether the site has a peer, for the clock guard (T-5) and retention: a registered one, or the
    /// one a restore that rejoins has yet to register, until it does (K-4).
    /// </summary>
    public static bool HasPeer(IEnumerable<ReplicationPeerRow> peers, SiteStateRow? state) =>
        peers.Any(p => p.IsPeer) || state?.PeerToRegister is not null;

    public static bool LastAnsweredDeregistered(IEnumerable<ReplicationPeerRow> peers, SiteStateRow? state) =>
        peers.Any(p => p.IsPeer && p.LastError == PeerError.Deregistered) || state?.LastAnsweredDeregisteredWithoutPeerRow == true;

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
        ReadOnlyCause.DeregisteredByPeer => SiteAlertKind.DeregisteredByPeer,
        _ => null,
    };
}
