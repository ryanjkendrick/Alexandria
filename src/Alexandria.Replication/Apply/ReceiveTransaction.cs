using Alexandria.Core;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Apply;

/// <summary>
/// Told of each change of a batch as it is judged, inside the transaction and before it commits:
/// for progress and metrics. An exception it throws abandons the batch, which rolls back whole.
/// </summary>
public interface IBatchObserver
{
    void Judged(int count, int total);
}

/// <summary>What a batch did: every change received, and the buffered changes that left the buffer.</summary>
public sealed record BatchResult(IReadOnlyList<ReceivedChange> Received, IReadOnlyList<ReceivedChange> FromBuffer)
{
    public static BatchResult Empty { get; } = new([], []);

    /// <summary>The instance took no part: it had stopped when the batch came to be applied, and applied nothing (I-9, I-10).</summary>
    public bool TookNoPart { get; init; }

    /// <summary>
    /// The transaction ended before the changes it was given: it committed a part of what the stream had
    /// deferred for skew, and they come in a later one (X-4).
    /// </summary>
    public bool EndedBeforeBatch { get; init; }

    /// <summary>What the next transaction of the batch goes on with.</summary>
    internal BufferTurns Turns { get; init; } = BufferTurns.None;
}

/// <summary>
/// One transaction of a batch through the allocator's exclusion (D-7): first the changes of the batch's
/// stream held for skew, judged again once for the whole batch, in coordinate order (T-4); then each change
/// admitted or turned away and judged, in the order given; the received cursor of the batch's
/// stream moved over what it delivered, unless the changes came from no stream (a forgery); the
/// buffer judged again for what the batch made exist; the applied watermarks; and the clock, which
/// took the HLC of every change that passed the skew check (T-3). A purge released from what was held bounds
/// the transaction, as one of the batch does (X-4): the transaction then ends before the changes it was given,
/// and the caller runs it again with <see cref="BatchResult.Turns"/> until it does not. What is released before
/// a purge of the batch never shares its transaction; what is released before other changes does, and what waited for
/// it is judged after them (D-5).
/// </summary>
internal sealed class ReceiveTransaction(
    IReadOnlyList<ChangeEnvelope> changes,
    OriginStream? stream,
    BuildProfile build,
    TimeSpan skewBound,
    Func<DateTimeOffset> wallClock,
    Func<RunningTime> runTime,
    IBatchObserver? observer) : ISiteTransaction<BatchResult>
{
    /// <summary>
    /// Whether the batch's changes are admitted at all, judged under the exclusion before any is
    /// (I-10, decision 98); where not, nothing is applied and nothing is stored.
    /// </summary>
    public Func<ISiteWriter, SiteCounter, CancellationToken, Task<bool>>? Admits { get; init; }

    /// <summary>What the transaction before this one of the same batch left to do; null in the first, which finds it.</summary>
    public BufferTurns? Turns { get; init; }

    /// <summary>What the exchange this is part of has to judge at the transaction's end, once what it brought of incarnations is merged (K-1, I-5); null for nothing.</summary>
    public Func<ApplyContext, Task>? AtEnd { get; init; }

    public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task<TransactionEnd<BatchResult>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
    {
        // An instance that has adopted no incarnation receives nothing (I-9): its clock stays at the
        // last HLC its loaded rows hold, which its adoption is judged against (T-5).
        if (counter?.Incarnation is null)
        {
            return TransactionEnd<BatchResult>.RolledBack(BatchResult.Empty);
        }

        // An instance that has gone back applies nothing of an exchange that was under way when it
        // stopped (I-10, finding 162): the batch was asked for before it stopped, and answered after. No
        // more does a restore or a seed load that the pruned-history check has stopped (I-9, decision 146).
        if (StoppedInstance.Is(await writer.State(cancellationToken)))
        {
            return TransactionEnd<BatchResult>.RolledBack(BatchResult.Empty with { TookNoPart = true });
        }

        if (Admits is { } admits && !await admits(writer, counter, cancellationToken))
        {
            return TransactionEnd<BatchResult>.RolledBack(BatchResult.Empty);
        }

        var context = new ApplyContext(writer, counter, cancellationToken) { Fetched = stream };
        var receiver = new Receiver(context, build, skewBound, wallClock(), runTime());

        // The stream's changes held for skew go first, so that no later change of the stream passes
        // the skew check while an earlier one is held by it (T-4, D-7).
        var turns = Turns ?? (stream is { } ofStream ? await receiver.TurnsOfDeferred(ofStream) : BufferTurns.None);
        var (next, released) = await receiver.Take(turns, alone: true);
        if (!next.AreOver || (receiver.HasAltered && (receiver.TookPurge || changes.Any(c => c.Operation == OperationKind.Purge))))
        {
            return await End([], released, before: true);
        }

        // A change rejected as above a fence ends the batch: the received cursor does not pass it,
        // since a fence can rise later (I-3) and the change must then be admitted (D-5). A change
        // rejected at admission for another reason is recorded, and the cursor may pass it.
        var received = new List<ReceivedChange>();
        var passed = new List<ChangeEnvelope>();
        foreach (var change in changes)
        {
            var outcome = await receiver.Receive(change);
            received.Add(outcome);
            observer?.Judged(received.Count, changes.Count);
            if (outcome.Disposition is { Kind: DispositionKind.Rejected, Rejection: RejectionReason.AboveFence })
            {
                break;
            }

            passed.Add(change);
        }

        if (stream is { } fetched)
        {
            await receiver.AdvanceReceived(fetched, passed);
        }

        return await End(received, released, before: false);

        async Task<TransactionEnd<BatchResult>> End(IReadOnlyList<ReceivedChange> judged, IReadOnlyList<ReceivedChange> left, bool before)
        {
            var fromBuffer = await receiver.JudgeWaitingAgain();
            await receiver.UpdateWatermarks();
            await (AtEnd?.Invoke(context) ?? Task.CompletedTask);
            await receiver.RefreshActivity();
            var result = new BatchResult(judged, [.. left, .. fromBuffer]) { EndedBeforeBatch = before, Turns = receiver.After(next) };
            return TransactionEnd<BatchResult>.Committed(result, context.Counter);
        }
    }
}
