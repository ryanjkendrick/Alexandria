using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;

namespace Alexandria.Replication.Sites;

/// <summary>What the <c>accept-skew</c> override did: how many deferred changes it passed, and those that left the buffer.</summary>
public sealed record SkewAccepted(int Passed, IReadOnlyList<ReceivedChange> FromBuffer);

// The override of T-6, run at the deferring site.
public sealed partial class SiteService
{
    /// <summary>
    /// The audited <c>accept-skew</c> override for <paramref name="origin"/> (T-6): every change of that
    /// site deferred for skew passes the skew check as it is and its judgement continues (D-7); the
    /// clock advances to each (T-3); the applied watermarks move over what it applied (D-5); and an
    /// administrative audit event records it, stamped after the changes it passed. Refused as a write
    /// is refused (read-only, not adopted), and as invalid for this site itself or for an origin of
    /// which nothing is deferred for skew.
    /// </summary>
    public Task<LocalWriteOutcome<SkewAccepted>> AcceptSkew(EntityRef actor, SiteId origin, CancellationToken cancellationToken = default) =>
        _store.Transactions.Run(new AcceptSkewWrite(this, actor.Id, origin), cancellationToken);

    /// <summary>
    /// The override in one transaction under the exclusion. The guard is judged first, from the
    /// counter as it stands, so that a site that may not write passes nothing (T-5). The changes are
    /// then passed; the transaction's one HLC is taken after them, from the clock they advanced, so
    /// that the audit event, like every later write here, is stamped above every change the override
    /// accepted (T-3, T-6).
    /// </summary>
    private sealed class AcceptSkewWrite(SiteService site, EntityId actor, SiteId origin) : ISiteTransaction<LocalWriteOutcome<SkewAccepted>>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<LocalWriteOutcome<SkewAccepted>>> UnderExclusion(
            ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var environment = site._environment;
            if ((await writer.State(cancellationToken))?.Mode == ServiceMode.Maintenance)
            {
                return Refuse(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.Maintenance));
            }

            if (counter is null)
            {
                return Refuse(WriteRefusal.NotAdopted);
            }

            var hasPeer = (await writer.Peers(cancellationToken)).Any(p => p.IsPeer);
            var now = environment.Now();
            var guard = Stamp.Decide(counter, now, environment.SkewBound, () => environment.Synchronisation.IsSynchronised, hasPeer);
            if (guard.Refusal is { } refused)
            {
                return Refuse(SiteRules.RefusalOf(refused));
            }

            // P0-11 lifts this refusal for changes of a retired incarnation of this site (its own
            // retired stream is an ordinary stream, I-7), and the refusal in maintenance above for an
            // instance that has adopted and is replaying, whose catch-up may meet a change beyond the
            // bound (lead's ruling on choice c of P0-10).
            if (origin == environment.Site)
            {
                return Refuse(WriteRefusal.Invalid);
            }

            var runTime = site.CurrentRunTime();
            var context = new ApplyContext(writer, counter, cancellationToken);
            var receiver = new Receiver(context, site._build, environment.SkewBound, now.WallClock, runTime);
            var (left, passed) = await receiver.AcceptSkew(origin);
            if (passed == 0)
            {
                return Refuse(WriteRefusal.Invalid);
            }

            await receiver.UpdateWatermarks();
            var decision = Stamp.Decide(context.Counter, now, environment.SkewBound, () => environment.Synchronisation.IsSynchronised, hasPeer);
            if (decision.Stamp is not { } stamp)
            {
                return Refuse(SiteRules.RefusalOf(decision.Refusal!.Value));
            }

            var stamped = await StampedWriter.Open(environment, writer, stamp, runTime, cancellationToken);
            await stamped.Audit(
                AuditClass.Administrative,
                AuditActions.SkewAccepted,
                actor,
                new EntityRef(EntityKind.Site, new EntityId(origin.Value)),
                new { Origin = origin, Passed = passed });
            var outcome = new LocalWriteOutcome<SkewAccepted>(new SkewAccepted(passed, left), null, stamped.Logged, stamp.Hlc);
            return TransactionEnd<LocalWriteOutcome<SkewAccepted>>.Committed(outcome, stamp.Complete(runTime));
        }

        private static TransactionEnd<LocalWriteOutcome<SkewAccepted>> Refuse(WriteRefusal refusal) =>
            TransactionEnd<LocalWriteOutcome<SkewAccepted>>.RolledBack(LocalWriteOutcome<SkewAccepted>.Refused(refusal));
    }
}
