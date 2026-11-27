using System.Threading.Channels;
using Alexandria.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Alexandria.Infrastructure.Persistence;

/// <summary>
/// The single-committer mechanism of <see cref="ISequenceAllocator"/> (T-1, T-2): group commit at the
/// application level. Callers queue their transactions and wait. One committer task takes what is
/// queued, up to a bound, and runs it one transaction after another on one connection, in one
/// database transaction, then commits once. It reads no clock and waits for nothing but the queue:
/// it never holds a batch open to let it fill, so under light load a batch is one transaction and the
/// price of the mechanism is the hand-over between the caller and the committer, and under heavy load
/// the flush at commit is shared by the whole batch.
/// <para>
/// <b>Order.</b> Transactions run one at a time, in the order they were taken from the queue, each
/// given the counter as the last transaction that kept anything left it, so sequences are gap-free
/// and HLCs rise in the order the transactions ran. That order is the order in which they become
/// visible, because they become visible together: a batch is one database transaction and commits as
/// a whole (T-1, T-2).
/// </para>
/// <para>
/// <b>What a caller learns, and when.</b> Nothing is delivered before the batch's commit has
/// returned. A caller then learns what happened to its own transaction: its result, a refusal (a
/// transaction that ended with <see cref="TransactionEnd{T}.Commit"/> false), or the error it threw.
/// A batch that fails to commit fails every caller in it with that error, and takes no sequence; the
/// committer goes on with the next batch, which reads the counter afresh.
/// </para>
/// <para>
/// <b>One transaction's failure is its own.</b> Each transaction runs inside a savepoint. One that
/// ends without committing, or throws, is rolled back to its savepoint, its tracked entities are
/// forgotten, and the transaction after it is given the counter as the last kept one left it. An
/// error that leaves the batch unable to go on (the savepoint cannot be rolled back, the counter
/// cannot be taken) is not one transaction's: it fails the whole batch.
/// </para>
/// <para>
/// <b>Where <see cref="ISiteTransaction{T}.Prepare"/> runs.</b> On the committer's own connection,
/// inside the transaction's savepoint, and not on the caller's. A transaction's unstamped rows must
/// commit or vanish with its stamped ones (a transaction that ends without committing keeps nothing),
/// and two connections cannot be committed as one, so the committer's connection is the only place they
/// can be written. The price is that a bulky <c>Prepare</c> is no longer written in parallel with other
/// transactions' work, as it is under the row lock, and runs one after another in the committer, which
/// the numbers of the load tool show. <c>Prepare</c> still runs before the transaction's
/// <see cref="ISiteTransaction{T}.UnderExclusion"/>, its rows are saved before that, and it reads
/// nothing a decision depends on (the interface's rule): what it could see of the batch's earlier
/// transactions' uncommitted rows is no reason to rely on it. The counter is taken once for the whole
/// batch, as its database transaction begins and before any savepoint (a rollback to a savepoint
/// releases the locks taken after it), so that for the first transaction of a batch the counter is
/// held before its <c>Prepare</c> and not after it, which is what a batch costs the other writers of
/// the same database, if there are any.
/// </para>
/// <para>
/// <b>Cancellation.</b> A caller that cancels while its transaction is queued is removed: its task is
/// cancelled at once and the committer skips it. From the moment its turn begins the transaction runs
/// to its end whatever the caller does, and the caller learns what happened to it; the token it gave
/// reaches the transaction's own work, which may stop itself and so end as an error of its own.
/// </para>
/// <para>
/// <b>Disposal</b> stops the committer: what is still queued fails with an
/// <see cref="ObjectDisposedException"/>, and the batch in progress, if any, finishes and delivers.
/// </para>
/// </summary>
internal sealed class SingleCommitterSequenceAllocator : ISequenceAllocator, IAsyncDisposable
{
    private readonly Func<SiteDbContext> _contexts;
    private readonly string _provider;
    private readonly int _batchLimit;
    private readonly Channel<Request> _queue = Channel.CreateUnbounded<Request>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _committer;
    private int _disposed;

    public SingleCommitterSequenceAllocator(Func<SiteDbContext> contexts, string provider, int batchLimit)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchLimit, 1);
        _contexts = contexts;
        _provider = provider;
        _batchLimit = batchLimit;
        _committer = Task.Run(Commit);
    }

    public Task<T> Run<T>(ISiteTransaction<T> transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(cancellationToken);
        }

        var request = new Request<T>(transaction, cancellationToken);
        request.Watch();
        if (!_queue.Writer.TryWrite(request))
        {
            request.Abandon();
            return Task.FromException<T>(new ObjectDisposedException(nameof(SingleCommitterSequenceAllocator)));
        }

        return request.Result;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _queue.Writer.TryComplete();
        await _stopping.CancelAsync();
        await _committer;
        _stopping.Dispose();
    }

    private async Task Commit()
    {
        var batch = new List<Request>(_batchLimit);
        try
        {
            while (await _queue.Reader.WaitToReadAsync(_stopping.Token))
            {
                batch.Clear();
                while (batch.Count < _batchLimit && _queue.Reader.TryRead(out var next))
                {
                    batch.Add(next);
                }

                await RunBatch(batch);
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
            // Stopped: what is still queued is failed below.
        }
        finally
        {
            var stopped = new ObjectDisposedException(nameof(SingleCommitterSequenceAllocator));
            while (_queue.Reader.TryRead(out var queued))
            {
                queued.FailIfQueued(stopped);
            }
        }
    }

    /// <summary>
    /// Runs one batch in one database transaction and settles every transaction that started: after the
    /// commit has returned, each caller learns its own; if the batch could not commit, each learns why.
    /// </summary>
    private async Task RunBatch(List<Request> batch)
    {
        var started = new List<Request>(batch.Count);
        SiteDbContext? context = null;
        IDbContextTransaction? database = null;
        Exception? failure = null;
        try
        {
            SiteDataAccess? data = null;
            SiteCounter? counter = null;
            foreach (var request in batch)
            {
                if (!request.TryStart())
                {
                    continue;
                }

                started.Add(request);
                if (database is null)
                {
                    context = _contexts();
                    database = await context.Database.BeginTransactionAsync(CancellationToken.None);
                    data = new SiteDataAccess(context);

                    // The counter is taken once, as the batch begins and outside every savepoint: a
                    // rollback to a savepoint releases the locks taken after it, and the counter must
                    // stay held until the batch commits.
                    counter = await TakeCounter(context, data);
                }

                var savepoint = "committer_" + started.Count;
                await database.CreateSavepointAsync(savepoint, CancellationToken.None);
                try
                {
                    await request.Prepare(data!);
                    if (context!.ChangeTracker.HasChanges())
                    {
                        await context.SaveChangesAsync(CancellationToken.None);
                    }

                    var end = await request.UnderExclusion(data!, counter);
                    if (!end.Commit)
                    {
                        await Undo(database, context, savepoint);
                        continue;
                    }

                    var stored = end.Counter is { } next && !next.Equals(counter);
                    if (stored)
                    {
                        data!.PutCounter(end.Counter!, exists: counter is not null);
                    }

                    await context.SaveChangesAsync(CancellationToken.None);
                    await database.ReleaseSavepointAsync(savepoint, CancellationToken.None);
                    context.Forget();
                    if (stored)
                    {
                        counter = await data!.Counter(CancellationToken.None);
                    }
                }
                catch (Exception e) when (e is not BatchFailure)
                {
                    // This transaction's own failure: it keeps nothing and the others of the batch keep
                    // everything. If the savepoint cannot be rolled back, the batch cannot go on.
                    await Undo(database, context!, savepoint, e);
                    request.Fail(e);
                }
            }

            if (database is not null)
            {
                await database.CommitAsync(CancellationToken.None);
            }
        }
        catch (Exception e)
        {
            failure = e is BatchFailure { InnerException: { } cause } ? cause : e;
        }
        finally
        {
            await Release(database, context);
        }

        if (failure is null)
        {
            foreach (var request in started)
            {
                request.Deliver();
            }

            return;
        }

        // Every caller of the batch learns why it failed: those whose turn had come, and those the
        // failure stopped before their turn (a caller that cancelled has its answer already).
        foreach (var request in batch)
        {
            request.AbortBatchMember(failure);
        }
    }

    private async Task<SiteCounter?> TakeCounter(SiteDbContext context, SiteDataAccess data)
    {
        try
        {
            return await CounterExclusion.Take(context, data, _provider, CancellationToken.None);
        }
        catch (Exception e)
        {
            throw new BatchFailure(e);
        }
    }

    /// <summary>
    /// Rolls the batch back to a transaction's savepoint and forgets what it tracked. If that cannot be
    /// done the connection is gone and the batch fails; its callers are told what went wrong first, the
    /// error of the transaction that was running when the connection was lost if there was one.
    /// </summary>
    private static async Task Undo(IDbContextTransaction database, SiteDbContext context, string savepoint, Exception? cause = null)
    {
        try
        {
            await database.RollbackToSavepointAsync(savepoint, CancellationToken.None);
        }
        catch (Exception e)
        {
            throw new BatchFailure(cause ?? e);
        }

        context.Forget();
    }

    private static async Task Release(IDbContextTransaction? database, SiteDbContext? context)
    {
        try
        {
            if (database is not null)
            {
                await database.DisposeAsync();
            }

            if (context is not null)
            {
                await context.DisposeAsync();
            }
        }
        catch (Exception)
        {
            // Nothing is left to decide: the batch has committed or has been rolled back.
        }
    }

    /// <summary>An error that fails the whole batch and not one transaction of it.</summary>
    private sealed class BatchFailure(Exception cause) : Exception(cause.Message, cause);

    private readonly record struct Ended(bool Commit, SiteCounter? Counter);

    /// <summary>One queued transaction and the promise its caller waits on.</summary>
    private abstract class Request
    {
        private const int Queued = 0;
        private const int Running = 1;
        private const int Closed = 2;

        private int _state;

        /// <summary>Takes the request for its turn; false when its caller cancelled it while it was queued.</summary>
        public bool TryStart() => Interlocked.CompareExchange(ref _state, Running, Queued) == Queued;

        public abstract Task Prepare(ISiteWriter writer);

        public abstract Task<Ended> UnderExclusion(ISiteWriter writer, SiteCounter? counter);

        /// <summary>Records the transaction's own failure, to be delivered with the batch's commit.</summary>
        public abstract void Fail(Exception error);

        /// <summary>The batch committed: the caller learns what happened to its transaction.</summary>
        public abstract void Deliver();

        /// <summary>The batch did not commit: the caller learns why.</summary>
        public abstract void Abort(Exception error);

        /// <summary>The batch the request was taken in did not commit: it learns why, whether or not its turn had come.</summary>
        public void AbortBatchMember(Exception error)
        {
            var state = Interlocked.CompareExchange(ref _state, Closed, Queued);
            if (state == Queued || state == Running)
            {
                Abort(error);
            }
        }

        /// <summary>Fails a request that is still queued, as the committer stops.</summary>
        public void FailIfQueued(Exception error)
        {
            if (Interlocked.CompareExchange(ref _state, Closed, Queued) == Queued)
            {
                Abort(error);
            }
        }

        protected bool CloseIfQueued() => Interlocked.CompareExchange(ref _state, Closed, Queued) == Queued;
    }

    private sealed class Request<T> : Request
    {
        private readonly ISiteTransaction<T> _transaction;
        private readonly CancellationToken _token;
        private readonly TaskCompletionSource<T> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private CancellationTokenRegistration _registration;
        private T? _result;
        private Exception? _error;

        public Request(ISiteTransaction<T> transaction, CancellationToken cancellationToken)
        {
            _transaction = transaction;
            _token = cancellationToken;
        }

        public Task<T> Result => _completion.Task;

        /// <summary>Removes the request from the queue, as far as that is still possible, when its caller cancels.</summary>
        public void Watch()
        {
            if (_token.CanBeCanceled)
            {
                _registration = _token.Register(
                    static state =>
                    {
                        var self = (Request<T>)state!;
                        if (self.CloseIfQueued())
                        {
                            self._completion.TrySetCanceled(self._token);
                        }
                    },
                    this);
            }
        }

        public void Abandon() => _registration.Dispose();

        public override Task Prepare(ISiteWriter writer) => _transaction.Prepare(writer, _token);

        public override async Task<Ended> UnderExclusion(ISiteWriter writer, SiteCounter? counter)
        {
            var end = await _transaction.UnderExclusion(writer, counter, _token);
            _result = end.Result;
            return new Ended(end.Commit, end.Counter);
        }

        public override void Fail(Exception error) => _error = error;

        public override void Deliver()
        {
            _registration.Dispose();
            if (_error is OperationCanceledException cancelled)
            {
                _completion.TrySetCanceled(cancelled.CancellationToken);
            }
            else if (_error is not null)
            {
                _completion.TrySetException(_error);
            }
            else
            {
                _completion.TrySetResult(_result!);
            }
        }

        public override void Abort(Exception error)
        {
            _registration.Dispose();
            _completion.TrySetException(error);
        }
    }
}
