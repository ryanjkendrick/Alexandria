using System.Data.Common;
using Alexandria.Core;
using Alexandria.Core.Logging;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;

namespace Alexandria.Replication.Sites;

/// <summary>
/// What the <c>accept-skew</c> override did: how many deferred changes it accepted, those that left the buffer,
/// and how many of the accepted are deferred for skew still, because a part of their judging failed (T-6).
/// </summary>
public sealed record SkewAccepted(int Passed, IReadOnlyList<ReceivedChange> FromBuffer, int StillDeferred);

// The override of T-6, run at the deferring site.
public sealed partial class SiteService
{
    /// <summary>
    /// The audited <c>accept-skew</c> override for <paramref name="origin"/> (T-6), in two stages (decision
    /// 139). One transaction advances the clock over every change of that site deferred for skew and records an
    /// administrative audit event, stamped after them; the override is refused there or not at all. Those changes
    /// are then judged in parts, a purge among them in a transaction of its own (X-4): each passes the skew
    /// check as it is, since the reference time has reached it (T-4), and its judgement continues (D-7). A failure
    /// of the store in a part is no refusal: the outcome then says how many are deferred still, which the next exchange
    /// judges, or the override run again. Refused as a write
    /// is refused (fenced, not adopted, deregistered, the clock guard), but not in maintenance once
    /// the instance has adopted and is replaying, which lifts that refusal and no other, and which a
    /// restore or a seed load stopped at pruned history is not; and refused
    /// as invalid for an origin of which nothing is deferred for skew. The origin may be this site,
    /// for the stream of an incarnation of its own that it has retired (T-6, I-7).
    /// </summary>
    public async Task<LocalWriteOutcome<SkewAccepted>> AcceptSkew(EntityRef actor, SiteId origin, CancellationToken cancellationToken = default)
    {
        var (outcome, turns) = await _transactions.Run(new AcceptSkewWrite(this, actor.Id, origin), cancellationToken);
        if (!outcome.IsCommitted)
        {
            return outcome;
        }

        var accepted = turns;
        var fromBuffer = new List<ReceivedChange>();
        try
        {
            while (!turns.AreOver)
            {
                var part = await JudgePart(turns, null, cancellationToken);
                if (part.TookNoPart)
                {
                    break;
                }

                fromBuffer.AddRange(part.FromBuffer);
                turns = part.Next;
            }
        }
        catch (Exception failure) when (IsOfTheStore(failure))
        {
            // What is committed stands, the event among it; the outcome says what is left (T-6), and the log why.
            LogInterrupted(origin, OverrideStage.Judging, failure);
        }

        var still = turns.AreOver ? 0 : await StillDeferred(origin, accepted, turns, cancellationToken);
        return outcome with { Result = new SkewAccepted(accepted.Remaining.Count, fromBuffer, still) };
    }

    /// <summary>
    /// How many of the changes the override accepted are deferred for skew still, as the buffer says; where the store
    /// fails here too, those whose turn did not come.
    /// </summary>
    private async Task<int> StillDeferred(SiteId origin, BufferTurns accepted, BufferTurns left, CancellationToken cancellationToken)
    {
        try
        {
            var deferred = await _store.Read(r => r.BufferedOf(origin, BufferReason.ClockSkew, cancellationToken), cancellationToken);
            return deferred.Select(e => e.ChangeId).Intersect(accepted.Remaining).Count();
        }
        catch (Exception failure) when (IsOfTheStore(failure))
        {
            LogInterrupted(origin, OverrideStage.Counting, failure);
            return left.Remaining.Count;
        }
    }

    private void LogInterrupted(SiteId origin, OverrideStage stage, Exception failure) =>
        _environment.Log.Write(ReplicationEvents.OverrideInterrupted, LogValue.Of(origin), LogValue.Enumerated(stage), LogValue.Failure(failure));

    /// <summary>Whether the database failed, or what reads and writes it because the database did, or gave up waiting for the counter; a cancellation is none, nor is a fault of this code.</summary>
    private static bool IsOfTheStore(Exception? failure) =>
        failure is not OperationCanceledException && (failure is DbException or CounterUnavailableException || (failure?.InnerException is { } inner && IsOfTheStore(inner)));

    /// <summary>
    /// The override's first transaction, under the exclusion. The guard is judged first, from the
    /// counter as it stands, so that a site that may not write accepts nothing (T-5). The clock then
    /// advances over the changes; the transaction's one HLC is taken after them, so that the audit
    /// event, like every later write here, is stamped above every change the override
    /// accepted (T-3, T-6). It gives the turns of the judging that follows.
    /// </summary>
    private sealed class AcceptSkewWrite(SiteService site, EntityId actor, SiteId origin)
        : ISiteTransaction<(LocalWriteOutcome<SkewAccepted> Outcome, BufferTurns Turns)>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<(LocalWriteOutcome<SkewAccepted> Outcome, BufferTurns Turns)>> UnderExclusion(
            ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var environment = site._environment;

            // The override is refused as a write is (fenced, not adopted, deregistered), and in
            // maintenance only before the adoption: an instance that has adopted and is replaying may
            // run it, since a catch-up that meets a change beyond the bound could otherwise not open
            // until time passes (T-6, the lead's ruling on choice c of P0-10). That lifts the refusal
            // of maintenance and no other: whatever would refuse a write were the instance open, a
            // fence of I-8 or K-4 among them, refuses the override for that cause (decision 63, the
            // fuzzer's 268). The check judges each cause as it would at an open instance, so a cause
            // that ranks below maintenance is not passed over with it. A restore or a seed load that the
            // pruned-history check has stopped is not replaying: no exchange would come to judge what the
            // override leaves, and it refuses as in maintenance (T-6, I-9; decision 146).
            var state = await writer.State(cancellationToken);
            var replaying = state?.RestorePhase is RestorePhase.Adopted or RestorePhase.Replaying && !StoppedAtPrunedHistory(state);
            if (await SiteRules.RefusalBeforeStamp(writer, counter, environment.Site, cancellationToken, liftMaintenance: replaying) is { } before)
            {
                return Refuse(before);
            }

            var hasPeer = SiteRules.HasPeer(await writer.Peers(cancellationToken), state);
            var now = environment.Now();
            var guard = Stamp.Decide(counter!, now, environment.SkewBound, () => environment.Synchronisation.IsSynchronised, hasPeer);
            if (guard.Refusal is { } refused)
            {
                return Refuse(SiteRules.RefusalOf(refused));
            }

            // The origin may be this site itself: the changes of an incarnation of its own that it
            // has retired come in an ordinary stream (I-7) and may be deferred for skew. Its own
            // current stream is never received, so nothing of it is deferred, and naming the site is
            // invalid exactly when nothing of a retired incarnation of it is deferred either.
            var runTime = site.CurrentRunTime();
            var deferred = await writer.BufferedOf(origin, BufferReason.ClockSkew, cancellationToken);
            if (deferred.Count == 0)
            {
                return Refuse(WriteRefusal.Invalid);
            }

            var raised = counter!;
            foreach (var entry in deferred)
            {
                var change = await writer.ChangeById(entry.ChangeId, cancellationToken)
                    ?? throw new InvalidOperationException($"The buffered change {entry.ChangeId} has no row in the log.");
                raised = raised.Observed(change.Hlc, now.WallClock);
            }

            var decision = Stamp.Decide(raised, now, environment.SkewBound, () => environment.Synchronisation.IsSynchronised, hasPeer);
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
                new { Origin = origin, Passed = deferred.Count });
            var turns = BufferTurns.Of(deferred);
            var outcome = new LocalWriteOutcome<SkewAccepted>(new SkewAccepted(deferred.Count, [], deferred.Count), null, stamped.Logged, stamp.Hlc);
            return TransactionEnd<(LocalWriteOutcome<SkewAccepted>, BufferTurns)>.Committed((outcome, turns), stamp.Complete(runTime));
        }

        private static TransactionEnd<(LocalWriteOutcome<SkewAccepted> Outcome, BufferTurns Turns)> Refuse(WriteRefusal refusal) =>
            TransactionEnd<(LocalWriteOutcome<SkewAccepted>, BufferTurns)>.RolledBack((LocalWriteOutcome<SkewAccepted>.Refused(refusal), BufferTurns.None));
    }
}
