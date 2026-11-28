using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Sites;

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
}

/// <summary>
/// One batch applied as one transaction through the allocator's exclusion (D-7): first the changes of
/// the batch's stream held for skew, judged again in coordinate order (T-4); then each change
/// admitted or turned away and judged, in the order given; the received cursor of the batch's
/// stream moved over what it delivered, unless the changes came from no stream (a forgery); the
/// buffer judged again for what the batch made exist; the applied watermarks; and the clock, which
/// took the HLC of every change that passed the skew check (T-3).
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
    public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task<TransactionEnd<BatchResult>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
    {
        // An instance that has adopted no incarnation receives nothing (I-9): its clock stays at the
        // last HLC its loaded rows hold, which its adoption is judged against (T-5).
        if (counter?.Incarnation is null)
        {
            return TransactionEnd<BatchResult>.RolledBack(BatchResult.Empty);
        }

        var context = new ApplyContext(writer, counter, cancellationToken);
        var receiver = new Receiver(context, build, skewBound, wallClock(), runTime());

        // The stream's changes held for skew go first, so that no later change of the stream passes
        // the skew check while an earlier one is held by it (T-4, D-7).
        var released = stream is { } ofStream ? await receiver.JudgeSkewAgain(ofStream) : [];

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

        var fromBuffer = await receiver.JudgeWaitingAgain();

        // I-5 (decision 58): a site row that arrived in this batch takes what an exchange said of
        // the site's incarnations while its row was not held.
        await IncarnationMerge.MergePending(context, counter.Site);
        await receiver.UpdateWatermarks();
        await receiver.RefreshActivity();
        return TransactionEnd<BatchResult>.Committed(new BatchResult(received, [.. released, .. fromBuffer]), context.Counter);
    }
}
