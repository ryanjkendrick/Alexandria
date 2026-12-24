using Alexandria.Core;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Sites;

/// <summary>What an event of the index feed says, and of what (decision 110).</summary>
public sealed record IndexFeedEvent(IndexChangeKind Kind, EntityRef Target);

// The index feed (decision 110): the durable events every process with an in-memory index reads.
public sealed partial class SiteService
{
    /// <summary>
    /// Appends events to the index feed, in their order, in one site-local write transaction: it takes no
    /// sequence of changes and no HLC, logs no change, and stores the running time as every other does (K-2;
    /// decision 116). Where <paramref name="events"/> fails as it is read, nothing is appended.
    /// </summary>
    public Task AppendIndexEvents(IEnumerable<IndexFeedEvent> events, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(events);
        return _transactions.Run(new IndexAppend(_environment, events), cancellationToken);
    }

    private sealed class IndexAppend(SiteEnvironment environment, IEnumerable<IndexFeedEvent> events) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken) =>
            Task.FromResult(TransactionEnd<bool>.Committed(
                true,
                IndexFeed.Append(
                    writer,
                    counter ?? throw new InvalidOperationException("A database without a site has no index feed: it holds no counter."),
                    events,
                    environment.WallClock.GetUtcNow())));
    }
}

/// <summary>The one method that appends to the index feed.</summary>
internal static class IndexFeed
{
    /// <summary>
    /// Appends <paramref name="events"/> in their order and returns the counter that the transaction must
    /// store: each takes the next sequence of the feed from it. It is called under the exclusion the change
    /// sequence is taken under, with the counter read there, so that the feed is in the order of the commits
    /// and has no gap; a transaction that rolls back takes its events and their sequences with it.
    /// </summary>
    public static SiteCounter Append(ISiteWriter writer, SiteCounter counter, IEnumerable<IndexFeedEvent> events, DateTimeOffset now)
    {
        var next = counter.NextIndexSequence.Value;
        foreach (var one in events)
        {
            writer.AddIndexChange(new IndexChangeRow { Sequence = new Sequence(next++), Kind = one.Kind, Target = one.Target, CreatedAt = now });
        }

        return counter with { NextIndexSequence = new Sequence(next) };
    }
}
