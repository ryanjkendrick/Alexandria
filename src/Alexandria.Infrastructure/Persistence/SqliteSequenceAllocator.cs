using Alexandria.Core.Storage;

namespace Alexandria.Infrastructure.Persistence;

/// <summary>
/// What SQLite needs around either mechanism of <see cref="ISequenceAllocator"/> (decision 112): the writes of
/// the process in one queue (<see cref="SqliteWriterQueue"/>), unless the mechanism is a queue itself, as the
/// single committer is, each taking its turn as its transaction begins; and, on a file, the log truncated after a transaction that applied a purge has
/// committed (<see cref="SqliteLog"/>). The write that purged does not wait for that and does not fail with it:
/// it hands its turn on, so that no other write of the process stands in the way meanwhile.
/// </summary>
internal sealed class SqliteSequenceAllocator(ISequenceAllocator inner, SqliteWriterQueue? queue, SqliteLog? log) : ISequenceAllocator, IAsyncDisposable
{
    private readonly Lock _lock = new();
    private Task _truncating = Task.CompletedTask;

    public async Task<T> Run<T>(ISiteTransaction<T> transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        var observed = queue is null ? new Observed<T>(transaction) : new Queued<T>(transaction, queue);
        queue?.Enter(observed.Place);
        try
        {
            var result = await inner.Run(observed, cancellationToken);
            if (log is not null && observed.CommitsPurge)
            {
                TruncateAfter(log, observed.Place.Turn?.HandOn());
            }

            return result;
        }
        finally
        {
            observed.Place.Turn?.Dispose();
        }
    }

    /// <summary>Runs <paramref name="work"/> with the queue's turn, as a backup, while no other's bound runs.</summary>
    public async Task HoldAsBackup(Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        if (queue is null)
        {
            throw new NotSupportedException("The single committer has no queue a backup could hold.");
        }

        using var turn = await queue.Take(isBackup: true, cancellationToken);
        queue.Enter(new SqliteWriterQueue.Place { Turn = turn });
        await work(cancellationToken);
    }

    /// <summary>Tries to truncate the log once the writes before it have ended, as a command that purged does after its last transaction.</summary>
    public async Task<LogTruncation> TruncateLog(CancellationToken cancellationToken)
    {
        if (log is null)
        {
            return LogTruncation.NotApplicable;
        }

        // The purges stand by now, so nothing that ends the wait is an error of theirs.
        try
        {
            using var turn = queue is null ? null : await queue.Take(isBackup: false, cancellationToken);
            return log.Truncate();
        }
        catch (Exception e) when (e is CounterUnavailableException or OperationCanceledException)
        {
            return log.GivenUp();
        }
    }

    /// <summary>The try of each minute, which gives up at once where a write of this process has the turn.</summary>
    public void TruncateAgain()
    {
        if (log is null)
        {
            return;
        }

        using var turn = queue?.TryTake();
        if (queue is not null && turn is null)
        {
            log.GivenUp();
        }
        else
        {
            log.Truncate();
        }
    }

    public async ValueTask DisposeAsync()
    {
        log?.Dispose();
        Task truncating;
        lock (_lock)
        {
            truncating = _truncating;
        }

        await truncating.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (inner is IAsyncDisposable committer)
        {
            await committer.DisposeAsync();
        }
    }

    private void TruncateAfter(SqliteLog file, SqliteWriterQueue.Turn? turn)
    {
        lock (_lock)
        {
            var before = _truncating;
            _truncating = Task.Run(async () =>
            {
                using (turn)
                {
                    // Each is tried whatever became of the one before it.
                    await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    file.Truncate();
                }
            });
        }
    }

    /// <summary>A transaction, and whether it is to commit with a purge it applied.</summary>
    private class Observed<T>(ISiteTransaction<T> transaction) : ISiteTransaction<T>
    {
        public SqliteWriterQueue.Place Place { get; } = new();

        public bool CommitsPurge { get; private set; }

        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => transaction.Prepare(writer, cancellationToken);

        public async Task<TransactionEnd<T>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var end = await transaction.UnderExclusion(writer, counter, cancellationToken);
            CommitsPurge = end.Commit && writer is SiteDataAccess { AppliedPurge: true };
            return end;
        }
    }

    /// <summary>A transaction that takes its turn in the queue as it begins, and is inside it from then on.</summary>
    private sealed class Queued<T>(ISiteTransaction<T> transaction, SqliteWriterQueue queue) : Observed<T>(transaction), IQueuedTransaction
    {
        public async Task TakeTurn(CancellationToken cancellationToken) => Place.Turn = await queue.Take(isBackup: false, cancellationToken);
    }
}

/// <summary>A transaction whose turn among the writers is taken as it begins (<see cref="SiteDbContext.BeforeTransaction"/>).</summary>
internal interface IQueuedTransaction
{
    /// <summary>Waits for the turn, at the last moment before the transaction asks for the file's lock.</summary>
    /// <exception cref="CounterUnavailableException">The bound of the wait passed first.</exception>
    Task TakeTurn(CancellationToken cancellationToken);
}
