using System.Text.Json.Nodes;
using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Reference;

// Stage 3, clocks: the guard of T-5, corroboration, the skew check of T-4 and its override (T-6), and
// the figures of T-8. What a site holds for them: the last HLC with the boot and monotonic reading of
// the stamp, the time accepted when the boot began, and the readings of the last corroboration.

internal sealed partial class SiteLogic
{
    public enum GuardState
    {
        Ok,
        Jumped,
        Uncorroborated,
        CounterExhausted,
    }

    private long BoundMilliseconds => (long)Context.Settings.SkewBound.TotalMilliseconds;

    private IMonotonicClock Monotonic => Context.Sources.Monotonic;

    private long ElapsedMilliseconds(TimeSpan since) => (long)(Monotonic.SinceBootIncludingSuspend - since).TotalMilliseconds;

    /// <summary>
    /// T-5: the guard, judged now and never latched. The site's wall clock is compared with two references,
    /// each carried forward by the suspend-counting time elapsed since: the last HLC, where it was taken in
    /// this boot, and the time accepted when the boot began. The one that puts the wall clock less far
    /// ahead decides.
    /// </summary>
    public GuardState Guard()
    {
        // T-5, decision 58 (n87): not latched. A time that awaits corroboration refuses a write only while a write now would not accept it (a wall clock back within
        // the bound of the last stamped HLC, or the operating system's flag); judged at every observation, not only at the next write or exchange.
        if (Store.Awaiting && !WouldAcceptTheTimeNow())
        {
            return GuardState.Uncorroborated;
        }

        var wall = WallMilliseconds;
        long? ahead = null;
        if (Store.LastStamped is { } last && Store.GuardBoot == Monotonic.CurrentBoot)
        {
            ahead = wall - (last.PhysicalMilliseconds + ElapsedMilliseconds(Store.GuardMono));
        }

        if (Store.AcceptedWall is { } accepted && Store.AcceptedBoot == Monotonic.CurrentBoot)
        {
            var fromAccepted = wall - (accepted.ToUnixTimeMilliseconds() + ElapsedMilliseconds(Store.AcceptedMono));
            ahead = ahead is { } fromHlc ? Math.Min(fromHlc, fromAccepted) : fromAccepted;
        }

        if (ahead is { } figure && figure > BoundMilliseconds)
        {
            return GuardState.Jumped;
        }

        return CanStampAbove(Store.LastHlc) ? GuardState.Ok : GuardState.CounterExhausted;
    }

    /// <summary>
    /// T-5: whether a stamp above <paramref name="last"/> can be taken now. A stamp takes the later of the wall clock and the last HLC's millisecond; in the last HLC's
    /// millisecond it takes the next logical counter, and a counter that would overflow stops writes rather than wrapping. Every write that stamps is judged by this before
    /// it stamps, so that none ends in an exception (round fourteen, F-91d).
    /// </summary>
    private bool CanStampAbove(Hlc? last) => !(last is { IsLogicalCounterExhausted: true } held && held.PhysicalMilliseconds >= WallMilliseconds);

    /// <summary>T-5: a time is accepted; it is the second reference of the guard, and a corroboration event.</summary>
    private void Accept()
    {
        Store.Awaiting = false;
        Store.AcceptanceOwed = false;
        Store.AcceptedWall = Now;
        Store.AcceptedBoot = Monotonic.CurrentBoot;
        Store.AcceptedMono = Monotonic.SinceBootIncludingSuspend;
        Corroborate();
    }

    /// <summary>T-5, T-8: corroboration is an event; the site keeps the readings taken then, with the boot.</summary>
    private void Corroborate()
    {
        Store.CorroboratedWall = Now;
        Store.CorroboratedSinceBoot = Monotonic.SinceBootIncludingSuspend;
        Store.CorroboratedBoot = Monotonic.CurrentBoot;
    }

    /// <summary>T-5: an exchange whose peer's clock agrees with this site's within the bound, the bound included, corroborates; one that disagrees corroborates nothing.</summary>
    public void CorroborateByExchange(DateTimeOffset peerWall)
    {
        if (Math.Abs((peerWall - Now).TotalMilliseconds) > BoundMilliseconds)
        {
            return;
        }

        if (Store.Awaiting)
        {
            Accept();
        }
        else
        {
            Corroborate();
        }
    }

    /// <summary>
    /// T-5: whether the site has a peer, for the acceptance of its time without one. K-4 (decision 91): a restore that rejoins and has yet to register the peer it was
    /// pointed at is not a site with no peer until that peer has answered.
    /// </summary>
    private bool HasPeer() => Store.Peers.Values.Any(p => p.Status != PeerStatus.Deregistered) || Store.PeerToRegister is not null;

    /// <summary>
    /// K-4, decision 48, decision 58 (c146): a restore is left with no peer only when the site holds peer rows and all are deregistered. A site that holds no peer
    /// row asks the link its restore was given, and with the link down that is a peer out of reach (I-6).
    /// </summary>
    private bool LeftWithNoPeer() => Store.Peers.Count != 0 && Store.Peers.Values.All(p => p.Status == PeerStatus.Deregistered);

    /// <summary>
    /// T-5: after a reboot the elapsed-time evidence is gone. A wall clock no further ahead of the last HLC
    /// than the bound is accepted; so is one further ahead when the operating system reports its clock
    /// synchronised; a site with no peer accepts it with an audit event; otherwise the time awaits
    /// corroboration. A service restart within one boot needs none of this. T-5, decision 65 (round
    /// fifteen, M23): that acceptance is a write; where its audit event cannot be stamped (the logical
    /// counter of the last HLC's millisecond exhausted, the wall clock not yet past it) the site refuses
    /// writes for the exhausted counter, not as uncorroborated, and accepts the time, with that event
    /// first, in the first write it can stamp (<see cref="PayAcceptanceOwed"/>). Decision 66 (round
    /// sixteen, M24): that write is judged as any write is, on the operating system's flag as it stands
    /// then; the writes refused before it read nothing. Decision 69 (round seventeen, M32): "A site with no
    /// peer that may not write when it starts, its restore unfinished, accepts nothing at that start: the
    /// acceptance waits, as it does for the exhausted counter, for the first write the site makes, with
    /// the event first in it." A time the guard corroborates at a start, within the bound or on the flag,
    /// is still accepted there without a write (decision 50). Decision 83 (M85): an instance that has adopted no incarnation has no time of its own to accept at a start;
    /// the start attempts its adoption, which judges the time as the load did (<see cref="AdoptAtStart"/>).
    /// </summary>
    public void OnStart()
    {
        if (AdoptedNone || Store.AcceptedBoot == Monotonic.CurrentBoot)
        {
            return;
        }

        Store.AcceptanceOwed = false;
        if (Store.LastStamped is not { } last
            || WallMilliseconds - last.PhysicalMilliseconds <= BoundMilliseconds
            || Context.Sources.Synchronisation.IsSynchronised)
        {
            Accept();
        }
        else if (!HasPeer())
        {
            if (Store.Mode is not (SiteMode.Maintenance or SiteMode.GoneBack) && CanStampAbove(Store.LastHlc)) // I-10: one that has gone back writes nothing.
            {
                Accept();
                WriteClockAcceptedWithoutPeer();
            }
            else
            {
                Store.AcceptanceOwed = true;
            }
        }
        else
        {
            Store.Awaiting = true;
        }
    }

    /// <summary>T-5, decision 61 (c19): the audit event names the site and carries no actor: the site accepts by rule, and no principal acts (R-7).</summary>
    private void WriteClockAcceptedWithoutPeer()
    {
        var tx = new Transaction(this, Stamp(), new EntityRef(EntityKind.Principal, NewId())) { NoActor = true };
        AddClockAcceptedWithoutPeer(tx);
    }

    private void AddClockAcceptedWithoutPeer(Transaction tx) =>
        AddAudit(tx, AuditClass.Administrative, AuditActions.ClockAcceptedWithoutPeer, new EntityRef(EntityKind.Site, new EntityId(Site.Value)), noActor: true);

    /// <summary>
    /// T-5, decision 65: a site with no peer whose acceptance could not be stamped at its start accepts the time in the first write it can stamp, the audit event first in
    /// that write, in its HLC. Every write that stamps calls this before its first change (<see cref="Transaction.PaysAcceptance"/>); the guard has refused the writes before
    /// it (<see cref="GuardState.CounterExhausted"/>), and a write that appends nothing, refused after it began or writing nothing, accepts nothing.
    /// Decision 66 (round sixteen, M24): until then the time still awaits, and that write is judged as any write is, on what it finds then: where the operating system
    /// reports its clock synchronised then, the time is accepted on that report and no event is written. The flag is read here, at the write, and not at the refused
    /// writes before it. Decision 83 (M86): "and where the wall clock, set back since, is by then no further ahead of the last HLC than the skew bound, the time is
    /// accepted without corroboration, as any such time is, and no event is written either", at a site with no peer whose acceptance waited for its restore (decision 69)
    /// as at one that waited for the exhausted counter. The last HLC is the last one the site stamped before this write, as at a start (<see cref="OnStart"/>): this
    /// write's own stamp is taken by now.
    /// </summary>
    private void PayAcceptanceOwed(Transaction tx)
    {
        if (!Store.AcceptanceOwed)
        {
            return;
        }

        var withoutEvent = WouldAcceptTheOwedTimeWithoutAnEvent();
        Accept();
        if (!withoutEvent)
        {
            AddClockAcceptedWithoutPeer(tx);
        }
    }

    /// <summary>
    /// T-5, decisions 66 and 83 (M86): a write that settles an acceptance owed is judged on what it finds then: the operating system's flag, or a wall clock no further
    /// ahead than the skew bound of the last HLC the site stamped before this write. Either accepts the time with no event.
    /// </summary>
    private bool WouldAcceptTheOwedTimeWithoutAnEvent() =>
        Context.Sources.Synchronisation.IsSynchronised
        || (LastStampedBeforeThisWrite is { } last && WallMilliseconds - last.PhysicalMilliseconds <= BoundMilliseconds);

    /// <summary>The last HLC the site stamped before the first stamp of the work this logic runs: before this write's own stamp, where it has taken one.</summary>
    private Hlc? LastStampedBeforeThisWrite => _stampedAny ? _stampedBefore : Store.LastStamped;

    private bool _stampedAny;

    private Hlc? _stampedBefore;

    /// <summary>
    /// T-5: while a time awaits corroboration the site looks again at every write: a wall clock back within the bound, or the flag. Decision 66 (round sixteen, M26): "A
    /// write refused for the exhausted counter accepts no time, at a site with a peer as at one without, whatever the flag reported when it was judged: a refused write
    /// changes nothing." A time accepted at a write is the guard's newest reference, so the write would then be refused only where it cannot stamp above
    /// <paramref name="stampAbove"/> (the last HLC, or for an adoption every HLC it must be stamped above): there the look accepts nothing, neither the time nor a
    /// corroboration reading, and the time goes on awaiting, to be judged afresh at the next write. The judgement of a start and an exchange's corroboration are not writes.
    /// </summary>
    private void LookAgainAtTheTime(Hlc? stampAbove = null)
    {
        if (Store.Awaiting && WouldAcceptTheTimeNow() && CanStampAbove(stampAbove ?? Store.LastHlc))
        {
            Accept();
        }
    }

    /// <summary>T-5: a wall clock back within the bound of the last stamped HLC, or the operating system's flag, accepts an awaiting time.</summary>
    private bool WouldAcceptTheTimeNow() =>
        (Store.LastStamped is { } last && WallMilliseconds - last.PhysicalMilliseconds <= BoundMilliseconds) || Context.Sources.Synchronisation.IsSynchronised;

    /// <summary>The refusal of a write that the clock, a fence or an unfinished restore forbids, or null.</summary>
    public Refusal? ReadOnlyRefusal(bool lookAgain = true, bool replayingMayWrite = false)
    {
        if (AdoptedNone)
        {
            return new Refusal(RefusalKind.NotAdopted); // I-9: an instance that has adopted no incarnation refuses every write as not adopted, before any other refusal.
        }

        if (HasGoneBack)
        {
            return new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.GoneBack }; // I-10: stopped for good; nothing lifts it.
        }

        if (IsFenced)
        {
            return new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.IncarnationRetired };
        }

        if (Store.Mode == SiteMode.Maintenance && !(replayingMayWrite && !Store.AdoptionRefused))
        {
            return new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.Maintenance };
        }

        if (Store.DeregisteredByPeer)
        {
            return new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.DeregisteredByPeer };
        }

        if (lookAgain)
        {
            LookAgainAtTheTime();
        }

        return Guard() switch
        {
            GuardState.Jumped => new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.ClockJumped },
            GuardState.Uncorroborated => new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.ClockUncorroborated },
            GuardState.CounterExhausted => new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.LogicalCounterExhausted },
            _ => null,
        };
    }

    /// <summary>
    /// I-9: the instance has adopted no incarnation: none was ever adopted (a seed not yet loaded), the restore stopped at the pruned-history check, or the adoption of a
    /// load was refused (T-5), in which case the incarnation it holds is the one its loaded rows hold, the old instance's, and not one this instance adopted.
    /// </summary>
    public bool AdoptedNone => Store.Incarnation is null || Store.NotAdopted || Store.AdoptionRefused;

    /// <summary>I-8: an instance whose incarnation is in the retired map is fenced for good.</summary>
    public bool IsFenced => Store.Incarnation is { } incarnation && Store.Retired.ContainsKey(incarnation);

    // ---- Stamping (T-2, T-3) ----------------------------------------------------------------------

    /// <summary>
    /// K-2: the running-time counter is persisted at each transaction, so that no reading a site stores exceeds the counter
    /// it stores (a backup never holds a reading its restored site has yet to reach).
    /// </summary>
    public void Checkpoint()
    {
        if (Store.Running)
        {
            var awake = Monotonic.SinceBootAwake;
            Store.RunTimeBase += awake - Store.AwakeAtStart;
            Store.AwakeAtStart = awake;
        }
    }

    /// <summary>D-10: notes when each buffered change began to wait for a missing dependency; time waiting as unknown, for skew or as a set under step 9 does not count.</summary>
    public void NoteWaiting()
    {
        var waiting = Buffered().Where(WaitsForADependency).ToHashSet();
        foreach (var record in Store.Records)
        {
            if (!waiting.Contains(record))
            {
                (record.WaitingSince, record.WaitingSinceAt) = (null, null);
                record.ReportedAtOpening = false; // decision 106: what was reported at an opening is that wait; one that begins later has the bound of D-10.
            }
            else if (record.WaitingSince is null)
            {
                (record.WaitingSince, record.WaitingSinceAt) = (RunTime, Now);
            }
        }
    }

    /// <summary>T-2, T-3: one HLC for a transaction, above the last the site stamped or accepted.</summary>
    public Hlc Stamp()
    {
        if (!_stampedAny)
        {
            (_stampedAny, _stampedBefore) = (true, Store.LastStamped); // T-5, decision 83 (M86): what the write that settles an acceptance owed is judged against.
        }

        var last = Store.LastHlc;
        var wall = WallMilliseconds;
        var physical = Math.Max(wall, last?.PhysicalMilliseconds ?? 0);
        uint logical = 0;
        if (last is { } held && held.PhysicalMilliseconds == physical)
        {
            logical = held.IsLogicalCounterExhausted
                ? throw new InvalidOperationException("The logical counter would overflow: writes stop (T-5).")
                : held.Logical + 1;
        }

        var hlc = new Hlc(physical, logical, Site, CurrentStream.Incarnation);
        if (last is null || physical > last.Value.PhysicalMilliseconds)
        {
            // T-8 (decision 52): an own stamp that raises the physical time names the site if it is ahead of the wall clock when made, and otherwise
            // names no one: what was remembered of an earlier event lapses, and a wall clock set back afterwards leaves the site naming itself.
            // A stamp that raises only the logical counter changes nothing in who is named.
            Store.ClockAheadOrigin = physical > wall ? Site : null;
        }

        Store.LastHlc = hlc;
        Store.LastStamped = hlc;
        Store.GuardBoot = Monotonic.CurrentBoot;
        Store.GuardMono = Monotonic.SinceBootIncludingSuspend;
        return hlc;
    }

    /// <summary>T-7: the cursor keeps the creation time of the change at the applied watermark, because the log is pruned.</summary>
    public void SyncCursorTimes()
    {
        var buffered = Buffered();
        foreach (var stream in Store.Cursors.Keys.ToList())
        {
            var applied = Applied(stream, buffered);
            if (applied != Sequence.Zero && Store.Records.FirstOrDefault(r => r.Stream == stream && r.Envelope.Coordinates.Sequence == applied) is { } row
                && Store.Cursors[stream].AppliedCreatedAt != row.Envelope.CreatedAt)
            {
                Store.Cursors[stream] = Store.Cursors[stream] with { AppliedCreatedAt = row.Envelope.CreatedAt };
            }
        }
    }

    /// <summary>T-3: the site's clock advances to every received change that passed the skew check.</summary>
    private void AdvanceTo(Hlc received)
    {
        if (Store.LastHlc is { } last && last >= received)
        {
            return;
        }

        var carriedAhead = Store.LastHlc is not { } before || received.PhysicalMilliseconds > before.PhysicalMilliseconds;
        Store.LastHlc = received;
        if (carriedAhead)
        {
            // T-8 (decision 52): a received change, or a load, that raises the physical time counts only if its HLC was ahead of the wall clock when taken: then
            // its origin is named; otherwise no one is, and the site names itself should its wall clock be set back. A change that raises only the logical counter
            // changes nothing in who is named.
            Store.ClockAheadOrigin = received.PhysicalMilliseconds > WallMilliseconds ? received.Site : null;
        }
    }

    // ---- Skew (T-4, T-6) --------------------------------------------------------------------------

    /// <summary>T-4: a change whose physical time is more than the bound ahead of the reference time, the later of the wall clock and the site's own last HLC. Exactly the bound is accepted.</summary>
    private bool BeyondSkew(Hlc hlc) =>
        hlc.PhysicalMilliseconds > Math.Max(WallMilliseconds, Store.LastHlc?.PhysicalMilliseconds ?? 0) + BoundMilliseconds;

    /// <summary>T-4: the buffer is judged again in every exchange: a deferred change that passes the check now is released, and moves the clock.</summary>
    private HashSet<ChangeRecord> ReleaseDeferred(List<DeliveredChange> fromBuffer, OriginStream? only = null)
    {
        // T-4: the deferred changes of a stream are judged again in sequence order; no later change passes while an earlier one is held (D-7). D-5, decision 59 (n61): the
        // streams are taken in the order a pull takes them, ascending site identifier and then incarnation identifier, not in the order their changes came. D-5: where the
        // whole buffer is judged again, at a handshake, what else leaves it is taken in the same one order: a change that comes before a deferred one is judged before it.
        var released = new HashSet<ChangeRecord>();
        List<ChangeRecord> others = only is null ? Pending(Counted()) : [];
        foreach (var stream in Store.Records.Where(r => r.Deferred && (only is null || r.Stream == only)).Select(r => r.Stream).Distinct()
            .OrderBy(s => s.Site, IdentifierOrder.Sites).ThenBy(s => s.Incarnation, IdentifierOrder.Incarnations).ToList())
        {
            foreach (var record in Store.Records.Where(r => r.Deferred && r.Stream == stream).OrderBy(r => r.Envelope.Coordinates.Sequence).ToList())
            {
                if (!record.Deferred)
                {
                    continue; // X-2: a purge released before it in this judging made it a no-op, which leaves the skew buffer without passing the check.
                }

                if (BeyondSkew(record.Envelope.Hlc))
                {
                    break;
                }

                JudgeBefore(record, others, fromBuffer, released);
                if (!record.Deferred)
                {
                    continue; // X-2: a purge judged before it made it a no-op.
                }

                record.Deferred = false;
                AdvanceTo(record.Envelope.Hlc);
                released.Add(record);
                JudgeReleased(record, fromBuffer, released); // T-4, D-7 (finding 98): each is judged as it is released, so a revision deferred before its own purge is applied and then stubbed by it.
            }
        }

        return released;
    }

    /// <summary>D-5: judges those of <paramref name="others"/> that come before <paramref name="record"/> in the buffer's order; what waits for them is left to the end of the transaction.</summary>
    private void JudgeBefore(ChangeRecord record, List<ChangeRecord> others, List<DeliveredChange> fromBuffer, HashSet<ChangeRecord> released)
    {
        var before = others.Where(r => r.Disposition is null && BufferOrder.Compare(r, record) < 0).ToHashSet();
        if (before.Count == 0)
        {
            return;
        }

        var batch = BatchJudging;
        BatchJudging = true;
        try
        {
            Rejudge(null, fromBuffer, released, only: before);
        }
        finally
        {
            BatchJudging = batch;
        }
    }

    /// <summary>
    /// T-4, D-7 (finding 98): a change released from the skew buffer is judged as it is released, alone, where what it depends on has joined. D-5 (round fourteen, M11:
    /// n61): one that then waits for a change still in the buffer, and every change that waited for what it brings, is judged again as any change that waits for a
    /// dependency is: at the end of that transaction, after every change the judging released, by the caller's judging of the buffer.
    /// </summary>
    private void JudgeReleased(ChangeRecord record, List<DeliveredChange> fromBuffer, HashSet<ChangeRecord> released)
    {
        // D-9, T-6: a change released from the skew buffer is judged again under the build the site now runs, whichever route releases it (an exchange, which has judged the
        // whole buffer under that build already, or the override), so its form is derived from the purge set as that build reads it.
        record.Judged(Build);
        var batch = BatchJudging;
        BatchJudging = true;
        try
        {
            if (Rejudge(record, fromBuffer, released) is { Disposition: not null } judged)
            {
                fromBuffer.Add(judged);
            }
        }
        finally
        {
            BatchJudging = batch;
        }
    }

    /// <summary>T-6: the override passes the changes of one origin deferred for skew through the check as they are, moves the clock to each, and does nothing else.</summary>
    private WriteOutcome<Done> AcceptSkew(AcceptSkew write)
    {
        var origin = Context.Directory.IdOf(write.Origin);
        var held = Store.Records.Where(r => r.Deferred && r.Envelope.Coordinates.Origin == origin).OrderBy(r => r, BufferOrder).ToList();
        if (held.Count == 0)
        {
            return Refused<Done>(RefusalKind.Invalid); // T-6: the override passes only changes deferred for skew, and is refused where the named origin has none.
        }

        // T-5, T-6, round fourteen (F-91d): the site's HLC advances to every change the override passes, and its audit event is stamped after them. Where that stamp could
        // not be taken (a change it would pass holds the largest logical counter of a millisecond the wall clock has not passed), the write is refused read-only as T-5 says
        // of any write that cannot stamp, before it passes anything: a refused write keeps nothing, and the changes stay deferred.
        if (!CanStampAbove(held.Select(r => r.Envelope.Hlc).Append(Store.LastHlc ?? default).Max()))
        {
            return new WriteOutcome<Done>(default, new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.LogicalCounterExhausted }, ValueList<ChangeRef>.Empty);
        }

        // T-4, T-6, D-7 (ruling of P0-17, finding 98): the changes it passes are judged in stream order, one at a time, so that a revision deferred
        // before its own purge is applied and then stubbed by the purge; it is a no-op only if it was received as a stub.
        var released = new HashSet<ChangeRecord>();
        foreach (var record in held)
        {
            record.Deferred = false;
            AdvanceTo(record.Envelope.Hlc);
            released.Add(record);
            JudgeReleased(record, [], released);
        }

        Rejudge(null, [], released); // D-5 (round fourteen, M11): what waits is judged at the end, after every change the override released.

        var tx = Begin(write.Actor);
        AddAudit(tx, AuditClass.Administrative, AuditActions.SkewAccepted, new EntityRef(EntityKind.Site, new EntityId(origin.Value)));
        return tx.Done(default(Done));
    }

    /// <summary>
    /// D-10 (decision 75): the purges that wait in the buffer as unknown or for skew, in the order in which the buffer is taken (D-5): by site, then incarnation, then
    /// sequence.
    /// </summary>
    private List<ChangeRecord> PurgesWaitingInOrder(IEnumerable<ChangeRecord> buffered) =>
        [.. buffered.Where(r => r.Envelope.Operation == OperationKind.Purge && (r.Deferred || Recomputation.IsUnknown(r, Build))).OrderBy(r => r, BufferOrder)];

    /// <summary>D-10 (decision 75): of <paramref name="ordered"/>, the first that names one of <paramref name="entities"/>: the one purge a stub or a message is reported with.</summary>
    private static ChangeRecord? FirstNaming(IEnumerable<ChangeRecord> ordered, IEnumerable<EntityRef> entities)
    {
        var named = entities.ToHashSet();
        return ordered.FirstOrDefault(p => named.Contains(p.Envelope.Entity));
    }

    /// <summary>
    /// X-2, D-10: the stubs held whose purge scope names an entity of the given purges, which wait in the buffer, once the bound of D-10 has passed since they were stored
    /// (a stub is never deferred itself; ruling of P0-17, finding 95). Decision 75: a stub that a purge in the purge set accounts for is owed no report and joins none
    /// (M61); where more than one waiting purge names its scope, it is reported with the first of them in D-5's order and with no other (M62).
    /// </summary>
    private IEnumerable<ChangeRecord> StubsNaming(IEnumerable<ChangeRecord> purges, IEnumerable<ChangeRecord> buffered)
    {
        var taking = purges.ToHashSet();
        var ordered = PurgesWaitingInOrder(buffered);
        var purged = PurgedNow();
        return Store.Records.Where(r => !r.Own && r.Disposition is { Kind: DispositionKind.NoOpStub } && !r.Envelope.PurgeScope.Entities.Any(purged.Contains)
            && RunTime - r.StoredRunTime > Context.Settings.LostHistoryBound
            && FirstNaming(ordered, r.Envelope.PurgeScope.Entities) is { } first && taking.Contains(first));
    }

    /// <summary>
    /// D-10: the changes buffered for a missing dependency that one of these purges, waiting in the buffer, names, once the bound of lost history has passed in running time
    /// since each began to wait: reported with the purge that waits, not as lost history.
    /// </summary>
    private IEnumerable<ChangeRecord> WaitingNaming(IReadOnlyCollection<ChangeRecord> purges, IEnumerable<ChangeRecord> buffered)
    {
        var named = purges.Select(p => p.Envelope.Entity).ToHashSet();
        return named.Count == 0
            ? []
            : buffered.Where(r => !r.Deferred && r.Envelope.Operation != OperationKind.Purge && !Recomputation.IsUnknown(r, Build)
                && RunTime - (r.WaitingSince ?? r.StoredRunTime) > Context.Settings.LostHistoryBound
                && WaitsFor(r).Any(named.Contains));
    }

    /// <summary>
    /// D-10: the creations of messages held redacted, with a prompt source or its page or document named by one of these purges: reported with the purge that waits.
    /// Decision 75: one that an expunge in the purge set accounts for joins no report (M61), and where more than one waiting purge names one of those entities, it is
    /// reported with the first of them in D-5's order, as a stub is (M62).
    /// </summary>
    private IEnumerable<RedactedMessage> RedactedNaming(IEnumerable<ChangeRecord> purges, IEnumerable<ChangeRecord> buffered)
    {
        var taking = purges.ToHashSet();
        var ordered = PurgesWaitingInOrder(buffered);
        var expunged = ExpungedNow();
        return RedactedMessages().Where(m => !m.Sources.Concat(m.Roots).Any(expunged.Contains) && RunTime - m.Since > Context.Settings.LostHistoryBound
            && FirstNaming(ordered, m.Sources.Concat(m.Roots)) is { } first && taking.Contains(first));
    }

    // ---- Alerts and figures (T-4, T-5, T-8) -----------------------------------------------------------

    public IEnumerable<Alert> ClockAlerts(RegisterState rows)
    {
        // T-5, decision 61 (l62): the guard's alert is shown only at an instance that has an incarnation; an instance loaded and not adopted shows none, as for an adoption
        // refused as uncorroborated.
        switch (AdoptedNone ? GuardState.Ok : Guard())
        {
            case GuardState.Jumped:
                yield return new Alert(AlertKind.ClockJumped, true);
                break;
            case GuardState.Uncorroborated:
                yield return new Alert(AlertKind.ClockUncorroborated, true);
                break;
            case GuardState.CounterExhausted:
                yield return new Alert(AlertKind.LogicalCounterExhausted, true);
                break;
        }

        var deferred = Store.Records.Where(r => r.Deferred).ToList();
        var buffered = deferred.Any(r => r.Envelope.Operation == OperationKind.Purge) ? Buffered() : [];

        // D-10 (decision 75): a change that waits for a dependency named by purges of both kinds goes to the report beside the unknown ones (PurgeAlerts); one named
        // by purges deferred for skew only joins the report of one, the first in the order in which the buffer is taken (D-5).
        var namedByUnknown = buffered.Where(r => r.Envelope.Operation == OperationKind.Purge && !r.Deferred).Select(r => r.Envelope.Entity).ToHashSet();
        var deferredPurges = buffered.Where(r => r.Envelope.Operation == OperationKind.Purge && r.Deferred).OrderBy(r => r, BufferOrder).ToList();
        foreach (var origin in deferred.GroupBy(r => r.Envelope.Coordinates.Origin).OrderBy(g => g.Key))
        {
            // D-10 (decision 73): a change waiting past the bound for an entity a purge deferred for skew names joins that purge's report of skew.
            var purges = origin.Where(r => r.Envelope.Operation == OperationKind.Purge).ToList();
            var waiters = WaitingNaming(purges, buffered).Where(r =>
            {
                var missing = WaitsFor(r);
                return !missing.Any(namedByUnknown.Contains) && FirstNaming(deferredPurges, missing) is { } first && purges.Contains(first);
            });
            var redacted = RedactedNaming(purges, buffered).ToList();
            yield return new Alert(AlertKind.ClockSkewDeferred, true)
            {
                Origin = origin.Key,
                Changes = new ValueSet<ChangeRef>(origin
                    .Concat(waiters)
                    .Concat(StubsNaming(purges, buffered))
                    .Concat(redacted.Where(m => m.Creation is not null).Select(m => m.Creation!))
                    .Select(r => new ChangeRef(r.Envelope.Id, r.Envelope.Coordinates, r.Envelope.Hlc))),
                Subjects = new ValueSet<EntityRef>(redacted.Where(m => m.Creation is null).Select(m => new EntityRef(EntityKind.Message, m.Message))),
            };
        }

        // T-6: the override's event is stamped after everything it accepted; the alert stands until this site's wall clock has passed it, which is how long the clock runs ahead because of it.
        foreach (var audit in rows.AuditEvents.Values.Where(a => a.Action == AuditActions.SkewAccepted && a.Site == Site && a.Target is not null && WallMilliseconds <= a.Hlc.PhysicalMilliseconds))
        {
            yield return new Alert(AlertKind.SkewAccepted, true) { Origin = new SiteId(audit.Target!.Value.Id.Value), Subjects = new ValueSet<EntityRef>([audit.Target!.Value]) };
        }

        // T-8, first condition: the site's own HLC is ahead of its wall clock by more than the bound.
        if (Store.LastHlc is { } last && last.PhysicalMilliseconds - WallMilliseconds > BoundMilliseconds)
        {
            yield return new Alert(AlertKind.HlcAheadOfWallClock, true)
            {
                Origin = Store.ClockAheadOrigin ?? Site,
                Figure = TimeSpan.FromMilliseconds(last.PhysicalMilliseconds - WallMilliseconds),
            };
        }

        // T-8, second condition: the wall clock has parted from the suspend-counting clock since the last corroboration, either way.
        if (Store.CorroboratedWall is { } wall && Store.CorroboratedBoot == Monotonic.CurrentBoot && Store.CorroboratedSinceBoot is { } mono)
        {
            var parted = (Now - wall) - (Monotonic.SinceBootIncludingSuspend - mono);
            if (Math.Abs(parted.TotalMilliseconds) > BoundMilliseconds)
            {
                yield return new Alert(AlertKind.WallClockParted, true) { Figure = parted.Duration() };
            }
        }
    }
}
