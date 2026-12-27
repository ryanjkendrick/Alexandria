namespace Alexandria.Simulation.Reference;

// The judging of the buffer (D-5, T-4, X-4): at a handshake, before a batch of a stream, and by the override of skew (T-6). It runs in parts, each a transaction, because each
// purge it releases is applied in a transaction of its own; the host runs them one after another, and a site that stops in between has the parts that were committed.

internal sealed partial class SiteLogic
{
    /// <summary>
    /// Where one judging of the buffer stands across its transactions. D-5: each change has one turn, in <see cref="BufferOrder"/>. A judging at a handshake gives one to every
    /// buffered change; the one before a batch of a stream and the override's give one only to what is deferred for skew, and only of that stream, or of the changes the
    /// override passes.
    /// </summary>
    public sealed class JudgingProgress
    {
        /// <summary>T-4: the judging before a batch of this stream.</summary>
        public OriginStream? OfStream { get; init; }

        /// <summary>T-6: the override's judging, of these changes.</summary>
        public IReadOnlySet<ChangeId>? Overridden { get; init; }

        /// <summary>The first part has run.</summary>
        public bool Started { get; set; }

        /// <summary>I-9, I-10: a part found that the instance takes part in no exchange any more; it judged nothing, and none follows.</summary>
        public bool Stopped { get; set; }

        /// <summary>Every change has had its turn.</summary>
        public bool Done { get; set; }

        /// <summary>The change whose turn was the last so far.</summary>
        public ChangeRecord? Last { get; set; }

        /// <summary>
        /// D-5: "A change that the skew check holds at its turn has had its turn: it is held until the buffer is judged for skew again (T-4), though the clock has moved
        /// meanwhile, and so is every later change of its stream whose HLC is no lower". By stream, the lowest HLC held. It outlives the parts, and the batch the judging came before.
        /// </summary>
        public Dictionary<OriginStream, Hlc> Held { get; } = [];

        public bool OfTheWholeBuffer => OfStream is null && Overridden is null;
    }

    /// <summary>D-5: what the judging before the batch now being applied held back for skew, and what the batch itself has; null where no batch is applied.</summary>
    private JudgingProgress? _batchHolds;

    /// <summary>T-6: the judging that follows the transaction of an override just accepted; the host runs its parts.</summary>
    public JudgingProgress? AcceptedOverride { get; private set; }

    /// <summary>T-6: how many of the changes an override accepted are deferred for skew still.</summary>
    public long StillDeferredOf(JudgingProgress accepted) => Store.Records.Count(r => r.Deferred && accepted.Overridden!.Contains(r.Envelope.Id));

    /// <summary>
    /// T-4, D-5: the skew check of a change at its turn. One held is noted, so that no part that follows, and nothing that arrives in the batch, lets it or a later change of its
    /// stream pass because the clock has moved meanwhile. A change claiming a later sequence and a lower HLC than one held passes on its own time.
    /// </summary>
    private bool PassesTheSkewCheck(ChangeEnvelope change, JudgingProgress? judging)
    {
        var stream = change.Coordinates.Stream;
        if (judging is not null && judging.Held.TryGetValue(stream, out var held) && change.Hlc >= held)
        {
            return false;
        }

        if (!BeyondSkew(change.Hlc))
        {
            return true;
        }

        if (judging is not null)
        {
            judging.Held[stream] = change.Hlc; // lower than any held before it.
        }

        return false;
    }

    /// <summary>
    /// Runs one part of a judging, up to where a purge it releases bounds it (X-4): "What was released before the purge is committed first ...; then the purge alone, with what
    /// waited only for the entity it puts in the purge set (D-2); and the judging then goes on with the next change in the order. A purge that goes on waiting bounds nothing."
    /// What waited is judged by the caller, at the end of the transaction (<see cref="JudgeWhatWaited"/>). <paramref name="began"/>: the transaction already holds something that
    /// a purge must not share. Returns whether the transaction holds anything now, and whether it is that of a purge.
    /// </summary>
    private (bool Began, bool OfAPurge) JudgePart(JudgingProgress judging, List<DeliveredChange> fromBuffer, HashSet<ChangeRecord> released, bool began)
    {
        judging.Started = true;
        var ofAPurge = false;
        var turns = Store.Records
            .Where(r => !r.Own && !r.Excluded && r.Disposition is null && (judging.OfTheWholeBuffer
                || (r.Deferred && (judging.OfStream is { } stream ? r.Stream == stream : judging.Overridden!.Contains(r.Envelope.Id)))))
            .Where(r => judging.Last is not { } last || BufferOrder.Compare(r, last) > 0)
            .Order(BufferOrder).ToList();
        foreach (var record in turns)
        {
            if (record.Disposition is not null)
            {
                judging.Last = record;
                continue; // X-2: a purge judged before it made it a no-op, which leaves the skew buffer too without passing the check; or it was judged with what waited.
            }

            var change = record.Envelope;

            if (record.Awaiting && !record.Deferred && !(Recomputation.IsUnknown(record, Build) && Recomputation.IsUnknown(change, Build)))
            {
                // D-4, D-5: a set that waits for its generation has its turn as any change has, and is judged "after the last round" of the part in which the turn came. X-4: so a purge
                // released after it is of the next part, and so is a set whose turn comes after a purge: the purge is "alone, with what waited only for the entity it puts in the
                // purge set". Decision 142: the turn counts so "though it may go on waiting, or though the build can no longer read it and it waits as unknown from then on (D-9)"; until
                // then it waits for its generation, as it was last judged. One already recorded as unknown, which this build cannot read either, goes on waiting and bounds nothing.
                if (ofAPurge)
                {
                    return (true, true);
                }

                record.Judged(Build);
                _setsAtTheirTurn.Add(record);
                judging.Last = record;
                began = true;
                continue;
            }

            // D-7: the skew check, then whether the build reads it, then its dependencies. What waits after them waits as it did, judged under this build (D-9, T-4).
            var passes = !record.Deferred || PassesTheSkewCheck(change, judging);
            var isJudged = passes && !record.Awaiting && !Recomputation.IsUnknown(change, Build) && Recomputation.MissingDependencies(change, JoinedEntities(Joined())).Count == 0;
            if (!isJudged && !(passes && record.Deferred))
            {
                if (judging.OfTheWholeBuffer)
                {
                    record.Judged(Build);
                }

                judging.Last = record;
                continue;
            }

            var isPurge = isJudged && change.Operation == OperationKind.Purge;
            if (ofAPurge || (isPurge && began))
            {
                return (true, ofAPurge); // X-4: its turn is the first of the next part.
            }

            if (record.Deferred)
            {
                record.Deferred = false;
                AdvanceTo(change.Hlc); // T-3
                released.Add(record);
            }

            record.Judged(Build);
            if (isJudged)
            {
                Rejudge(null, fromBuffer, released, [record]);
            }

            judging.Last = record;
            began = true;
            ofAPurge |= isPurge;
        }

        judging.Done = true;
        return (began, ofAPurge);
    }

    /// <summary>
    /// D-5: at the end of a transaction, what waited for a dependency that the transaction brought or released is judged, "after every change that had its turn there": all that is
    /// ready, in <see cref="BufferOrder"/>, and then what waited for one of those, "in the same way, until nothing more is released". What waits for skew or as unknown keeps
    /// its turn, since it does not wait for a dependency yet. An embedding set that waits for a generation is judged "after the last round": one whose turn came in this part, and one
    /// for whose source this transaction published or embedded a generation (D-4), and no other.
    /// </summary>
    private void JudgeWhatWaited(List<DeliveredChange> fromBuffer, HashSet<ChangeRecord>? released = null)
    {
        while (true)
        {
            var existing = JoinedEntities(Joined());
            // X-4: a purge has a transaction of its own, at its turn. No origin gives one a dependency; a forged one that waited for something is taken at the next exchange.
            var ready = Pending(Counted())
                .Where(r => r.Envelope.Operation != OperationKind.Purge && Recomputation.MissingDependencies(r.Envelope, existing).Count == 0).ToList();
            if (ready.Count == 0)
            {
                break;
            }

            Rejudge(null, fromBuffer, released, ready);
        }

        RetryAwaiting(fromBuffer, released);
        NoteWaitedFor();
    }

    /// <summary>
    /// A part after the first of a judging at a handshake, or any part of the override's: a transaction of its own. I-10: "Each part asks again ... that the instance has adopted
    /// and has not gone back". Decision 146: "and that the pruned-history check has not stopped it (I-9). Where the handshake itself stops a restore at pruned history (I-7), its
    /// transaction is finished as any is, the first part of the judging included, and the parts after it do not run: what they would have judged stays in the buffer."
    /// </summary>
    public void GoOnJudging(JudgingProgress judging, List<DeliveredChange> fromBuffer)
    {
        if (TakesPartInNoExchange)
        {
            judging.Stopped = judging.Done = true;
            return;
        }

        var released = new HashSet<ChangeRecord>();
        JudgePart(judging, fromBuffer, released, began: false);
        JudgeWhatWaited(fromBuffer, released);
    }

    /// <summary>The changes that have joined: this site's own, and every received one that was judged and counts.</summary>
    private List<ChangeRecord> Joined() => [.. Counted().Where(r => r.Own || r.Disposition is not null)];
}
