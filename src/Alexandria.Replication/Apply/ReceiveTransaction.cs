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
}

/// <summary>
/// One batch applied as one transaction through the allocator's exclusion (D-7): each change
/// admitted or turned away and judged, in the order given; the received cursor of the batch's
/// stream moved over what it delivered, unless the changes came from no stream (a forgery); the
/// buffer judged again for what the batch made exist; the applied watermarks; and the clock, which
/// took the HLC of every change that passed the skew check (T-3).
/// </summary>
internal sealed class ReceiveTransaction(
    IReadOnlyList<ChangeEnvelope> changes,
    OriginStream? stream,
    BuildProfile build,
    Func<DateTimeOffset> wallClock,
    Func<RunningTime> runTime,
    IBatchObserver? observer) : ISiteTransaction<BatchResult>
{
    public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task<TransactionEnd<BatchResult>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
    {
        if (counter is null)
        {
            return TransactionEnd<BatchResult>.RolledBack(BatchResult.Empty);
        }

        var context = new ApplyContext(writer, counter, cancellationToken);
        var receiver = new Receiver(context, build, wallClock(), runTime());
        var received = new List<ReceivedChange>();
        foreach (var change in changes)
        {
            received.Add(await receiver.Receive(change));
            observer?.Judged(received.Count, changes.Count);
        }

        if (stream is { } fetched)
        {
            await receiver.AdvanceReceived(fetched, changes);
        }

        var fromBuffer = await receiver.JudgeWaitingAgain();
        await receiver.UpdateWatermarks();
        return TransactionEnd<BatchResult>.Committed(new BatchResult(received, fromBuffer), context.Counter);
    }
}
