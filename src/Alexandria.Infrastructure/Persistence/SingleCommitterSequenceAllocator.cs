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
/// <b>Not yet fit to be chosen.</b> Nothing selects this mechanism: the row lock is the default and the
/// choice is made on the owner's figures. Three things are missing that must be done before it may be
/// chosen, each recorded in the load tool's document: a deadline for each transaction, so that code
/// that never returns cannot stop every write at the site for as long as it does (a stuck
/// <c>Prepare</c> or <c>UnderExclusion</c> is waited for, and the server's timeouts cannot return
/// it); a deadline for a request from when it is queued, with a bound on the queue, so that a caller
/// that cannot be served fails with the retryable error and is not left waiting (<c>lock_timeout</c>
/// applies only to the batch's own statement that takes the counter); and a decision on how a whole
/// request is bounded (<c>lock_timeout</c> bounds each wait for a lock, not a request). A transaction
/// that calls <see cref="Run{T}"/> from inside its own part is refused at once, since it would wait
/// for itself; work it starts that writes after the transaction has ended is not. A nested call made
/// with the flow of control suppressed (<c>ExecutionContext.SuppressFlow</c>), or from a worker that
/// already exists and that the transaction waits for, cannot be recognised by any guard: it waits for
/// itself, and only the deadline for each transaction ends it.
/// </para>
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
/// transaction that ended with <see cref="TransactionEnd{T}.Commit"/> false), or the error it threw,
/// and no one else's. If the batch cannot go on before its commit is attempted (the counter cannot be
/// taken, a savepoint cannot be rolled back, the connection is lost) nothing was committed and no
/// sequence was taken, and every caller taken into it learns that with a
/// <see cref="CounterUnavailableException"/>, which is retryable and holds the first error as its
/// inner exception. That includes a caller whose transaction had been kept and one whose transaction
/// had been refused, since a refusal is computed from the writes of the earlier members, which did
/// not commit. The one exception is the caller whose own transaction threw the error that ended the
/// batch: it learns its own exception. If the commit itself throws, every caller learns the commit's
/// exception, as a caller of the row lock does: its outcome may be unknown, so it is not mapped to the
/// retryable error. The committer goes on with the next batch, which reads the counter afresh.
/// </para>
/// <para>
/// <b>One transaction's failure is its own.</b> Each transaction runs inside a savepoint. One that
/// ends without committing, or throws, is rolled back to its savepoint, its tracked entities are
/// forgotten, and the transaction after it is given the counter as the last kept one left it.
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
/// to its end whatever the caller does, and the caller learns what happened to it. The caller's token
/// is not given to <c>Prepare</c> or <c>UnderExclusion</c> from then on: they run on the connection
/// the whole batch shares, and a token that cancels a statement there can break the connection, which
/// would fail every other caller of the batch for one caller's cancellation.
/// </para>
/// <para>
/// <b>One committer per allocator.</b> A store owns one, and so a process owns one per site database it
/// opens; a site's web process and its worker each have their own against the one database. Each batch
/// takes the counter row's lock, so two committers are two writers under the same exclusion and the
/// order holds; they contend on the row as row-lock writers do.
/// </para>
/// <para>
/// <b>Disposal</b> stops the committer: what is still queued fails with an
/// <see cref="ObjectDisposedException"/>, and the batch in progress, if any, finishes and delivers. If
/// the committer's own loop ever fails, the queue is closed and everything queued, and every request
/// that arrives later, fails with an <see cref="InvalidOperationException"/> holding the cause, so that
/// nothing waits for a committer that is not running.
/// </para>
/// </summary>
internal sealed class SingleCommitterSequenceAllocator : ISequenceAllocator, IAsyncDisposable
{
    /// <summary>
    /// The request whose transaction the committer is running on this flow of control, if any: what makes
    /// a nested <c>Run</c> known. It is set only around the request's own turn, and a <c>Run</c> is refused
    /// only while that request is still running, so that work a transaction starts and which writes after
    /// the transaction has ended is queued like any other write.
    /// </summary>
    private static readonly AsyncLocal<Request?> Inside = new();

    private readonly Func<SiteDbContext> _contexts;
    private readonly string _provider;
    private readonly int _batchLimit;
    private readonly Channel<Request> _queue = Channel.CreateUnbounded<Request>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _committer;
    private int _disposed;
    private Exception? _loopFailure;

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
        if (Inside.Value is { } running && running.IsRunningFor(this))
        {
            throw new InvalidOperationException(
                "A transaction of the single committer asked the same committer to run another: it would wait for itself, and every write at the site behind it. Run it after the first has ended.");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(cancellationToken);
        }

        var request = new Request<T>(transaction, cancellationToken);
        request.Watch();
        if (!_queue.Writer.TryWrite(request))
        {
            request.Abandon();
            return Task.FromException<T>(Stopped());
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

    /// <summary>What a request that cannot be served because the committer is not running learns.</summary>
    private Exception Stopped() =>
        Volatile.Read(ref _loopFailure) is { } failure
            ? new InvalidOperationException("The single committer stopped because its own loop failed; nothing was written.", failure)
            : new ObjectDisposedException(nameof(SingleCommitterSequenceAllocator));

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
                batch.Clear();
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
            // Stopped: what is still queued is failed below.
        }
        catch (Exception e)
        {
            // The loop itself failed, which nothing in a batch should be able to do: nothing may be
            // left waiting for a committer that is no longer running.
            Volatile.Write(ref _loopFailure, e);
        }
        finally
        {
            _queue.Writer.TryComplete();
            var stopped = Stopped();
            foreach (var request in batch)
            {
                request.FailIfNotAnswered(stopped);
            }

            while (_queue.Reader.TryRead(out var queued))
            {
                queued.FailIfNotAnswered(stopped);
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
        BatchEnd? failure = null;
        try
        {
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
                        database = await context.Database.BeginTransactionAsync(SiteDatabaseProviders.WriterIsolation, CancellationToken.None);
                        data = new SiteDataAccess(context);

                        // The counter is taken once, as the batch begins and outside every savepoint: a
                        // rollback to a savepoint releases the locks taken after it, and the counter must
                        // stay held until the batch commits.
                        counter = await TakeCounter(context, data);
                    }

                    var savepoint = "committer_" + started.Count;
                    await database.CreateSavepointAsync(savepoint, CancellationToken.None);
                    request.BeginRun(this);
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
                        await context.CheckFencesBeforeCommit(CancellationToken.None);
                        // A part that lifted the writer's limits (a seed load) has them put back before the
                        // next part runs in the same database transaction (P0-19, part 3).
                        await data!.PutBackLimits(CancellationToken.None);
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
                        // everything. If the savepoint cannot be rolled back, the batch cannot go on, and
                        // this transaction's error is the one that ended it.
                        await Undo(database, context!, savepoint, e, request);
                        request.Fail(e);
                    }
                    finally
                    {
                        request.EndRun();
                    }
                }
            }
            catch (Exception e)
            {
                failure = e is BatchFailure b ? new BatchEnd(b.InnerException!, b.Owner, AtCommit: false) : new BatchEnd(e, null, AtCommit: false);
            }

            if (failure is null && database is not null)
            {
                try
                {
                    await database.CommitAsync(CancellationToken.None);
                }
                catch (Exception e)
                {
                    failure = new BatchEnd(e, null, AtCommit: true);
                }
            }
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
            request.AbortBatchMember(failure.AtCommit || ReferenceEquals(request, failure.Owner) ? failure.Cause : Retryable(failure.Cause));
        }
    }

    /// <summary>The error of a batch that ended before its commit was attempted: nothing was committed, and the write may be tried again.</summary>
    private static CounterUnavailableException Retryable(Exception first) =>
        new("The batch this write was taken into could not go on before its commit; the write kept nothing and took no sequence, and may be tried again.", first);

    private async Task<SiteCounter?> TakeCounter(SiteDbContext context, SiteDataAccess data)
    {
        try
        {
            return await CounterExclusion.Take(context, data, _provider, CancellationToken.None);
        }
        catch (Exception e)
        {
            throw new BatchFailure(e, null);
        }
    }

    /// <summary>
    /// Rolls the batch back to a transaction's savepoint and forgets what it tracked. If that cannot be
    /// done the connection is gone and the batch fails; the error of the transaction that was running
    /// when the connection was lost is the one the batch's callers are told of first, if there was one.
    /// </summary>
    private static async Task Undo(IDbContextTransaction database, SiteDbContext context, string savepoint, Exception? cause = null, Request? owner = null)
    {
        try
        {
            await database.RollbackToSavepointAsync(savepoint, CancellationToken.None);
        }
        catch (Exception e)
        {
            throw new BatchFailure(cause ?? e, cause is null ? null : owner);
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

    /// <summary>An error that fails the whole batch and not one transaction of it; the owner is the request whose own transaction threw it, if any.</summary>
    private sealed class BatchFailure(Exception cause, Request? owner) : Exception(cause.Message, cause)
    {
        public Request? Owner { get; } = owner;
    }

    /// <summary>How a batch ended without committing: the first error, the request whose transaction threw it, and whether it was the commit.</summary>
    private sealed record BatchEnd(Exception Cause, Request? Owner, bool AtCommit);

    private readonly record struct Ended(bool Commit, SiteCounter? Counter);

    /// <summary>One queued transaction and the promise its caller waits on.</summary>
    private abstract class Request
    {
        private const int Queued = 0;
        private const int Running = 1;
        private const int Closed = 2;

        private int _state;
        private SingleCommitterSequenceAllocator? _runningFor;

        /// <summary>The committer begins to run the request's transaction: a <c>Run</c> on that committer from the flow of control that runs it would wait for itself.</summary>
        public void BeginRun(SingleCommitterSequenceAllocator committer)
        {
            Volatile.Write(ref _runningFor, committer);
            Inside.Value = this;
        }

        /// <summary>The request's turn is over; work it started that goes on may <c>Run</c> as any other caller.</summary>
        public void EndRun()
        {
            Volatile.Write(ref _runningFor, null);
            Inside.Value = null;
        }

        public bool IsRunningFor(SingleCommitterSequenceAllocator committer) => ReferenceEquals(Volatile.Read(ref _runningFor), committer);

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

        /// <summary>Fails a request that has not been answered, as the committer stops.</summary>
        public void FailIfNotAnswered(Exception error)
        {
            var state = Interlocked.CompareExchange(ref _state, Closed, Queued);
            if (state == Queued || state == Running)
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

        // The caller's token is not given on once the turn has begun: see the class's remarks.
        public override Task Prepare(ISiteWriter writer) => _transaction.Prepare(writer, CancellationToken.None);

        public override async Task<Ended> UnderExclusion(ISiteWriter writer, SiteCounter? counter)
        {
            var end = await _transaction.UnderExclusion(writer, counter, CancellationToken.None);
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
