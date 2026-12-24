using Alexandria.Core.Storage;

namespace Alexandria.Infrastructure.Persistence;

/// <summary>
/// The one queue the writes of a process to a SQLite database pass through before they ask for the file's lock
/// (decision 112), which has no order of its own: first come, first served, strictly. A write waits in it no
/// longer than its bound and then fails with the retryable error; the bound does not run while a backup has
/// the turn, which may be for tens of seconds. One that is cancelled leaves at once and holds up nobody.
/// </summary>
/// <param name="bound">How long a write waits for its turn; zero is no bound, as for the server's timeouts.</param>
/// <param name="time">The clock the bound is measured by.</param>
internal sealed class SqliteWriterQueue(TimeSpan bound, TimeProvider time)
{
    private readonly Lock _lock = new();
    private readonly LinkedList<Waiter> _waiting = new();
    private readonly AsyncLocal<Place?> _inside = new();
    private Turn? _current;

    /// <summary>Marks what the calling asynchronous method goes on to call as running inside the turn <paramref name="place"/> has, once it has one.</summary>
    /// <exception cref="InvalidOperationException">The caller runs inside a turn that has not ended.</exception>
    public void Enter(Place place)
    {
        RefuseInside();
        _inside.Value = place;
    }

    /// <summary>The turn, if nobody has it.</summary>
    public Turn? TryTake()
    {
        lock (_lock)
        {
            return _current is null ? _current = new Turn(this, isBackup: false) : null;
        }
    }

    /// <summary>Waits for the turn.</summary>
    /// <param name="isBackup">Whether the turn is a backup's, during which no other's bound runs.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <exception cref="CounterUnavailableException">The bound passed first.</exception>
    /// <exception cref="InvalidOperationException">The caller runs inside a turn that has not ended, and would wait for itself.</exception>
    public async Task<Turn> Take(bool isBackup, CancellationToken cancellationToken)
    {
        RefuseInside();
        cancellationToken.ThrowIfCancellationRequested();
        Waiter waiter;
        lock (_lock)
        {
            if (_current is null)
            {
                return _current = new Turn(this, isBackup);
            }

            waiter = new Waiter(isBackup, bound);
            waiter.Place = _waiting.AddLast(waiter);
            if (bound > TimeSpan.Zero)
            {
                waiter.Timer = time.CreateTimer(_ => BoundPassed(waiter), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                if (!_current.IsBackup)
                {
                    RunBound(waiter);
                }
            }
        }

        await using var cancelled = cancellationToken.UnsafeRegister(_ => Leave(waiter, () => waiter.Turn.TrySetCanceled(cancellationToken)), null);
        return await waiter.Turn.Task;
    }

    private void RefuseInside()
    {
        if (_inside.Value is { Turn.HasEnded: false })
        {
            throw new InvalidOperationException(
                "A write transaction asked the same store for another: it would wait for itself, and every write at the site behind it. Run it after the first has ended.");
        }
    }

    private void BoundPassed(Waiter waiter)
    {
        lock (_lock)
        {
            // A timer that fired as a backup took the turn: it runs again when the backup has ended.
            if (waiter.RunningSince is null)
            {
                return;
            }
        }

        Leave(waiter, () => waiter.Turn.TrySetException(new CounterUnavailableException(
            "The write waited for the writes before it for as long as it may; it kept nothing and took no sequence, and may be tried again.")));
    }

    private void Leave(Waiter waiter, Action end)
    {
        lock (_lock)
        {
            if (waiter.Place.List is null)
            {
                return;
            }

            _waiting.Remove(waiter.Place);
            waiter.Timer?.Dispose();
        }

        end();
    }

    private void Ended(Turn turn)
    {
        Waiter? next;
        Turn? given = null;
        lock (_lock)
        {
            next = _waiting.First?.Value;
            if (next is not null)
            {
                _waiting.RemoveFirst();
                next.Timer?.Dispose();
                given = new Turn(this, next.IsBackup);
            }

            _current = given;
            if (turn.IsBackup != (given?.IsBackup ?? false))
            {
                foreach (var waiter in _waiting)
                {
                    if (turn.IsBackup)
                    {
                        RunBound(waiter);
                    }
                    else
                    {
                        PauseBound(waiter);
                    }
                }
            }
        }

        next?.Turn.SetResult(given!);
    }

    private Turn HandedOn(bool isBackup)
    {
        lock (_lock)
        {
            return _current = new Turn(this, isBackup);
        }
    }

    private void RunBound(Waiter waiter)
    {
        waiter.RunningSince = time.GetTimestamp();
        waiter.Timer?.Change(waiter.Left, Timeout.InfiniteTimeSpan);
    }

    private void PauseBound(Waiter waiter)
    {
        if (waiter.RunningSince is { } since)
        {
            var left = waiter.Left - time.GetElapsedTime(since);
            waiter.Left = left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }

        waiter.RunningSince = null;
        waiter.Timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>One write, or one backup, and the turn it has been given; null until then.</summary>
    internal sealed class Place
    {
        public Turn? Turn { get; set; }
    }

    /// <summary>The turn of one write, or of a backup, until it is disposed.</summary>
    internal sealed class Turn(SqliteWriterQueue queue, bool isBackup) : IDisposable
    {
        private int _ended;

        public bool IsBackup => isBackup;

        public bool HasEnded => Volatile.Read(ref _ended) != 0;

        /// <summary>
        /// Ends this turn and gives its place in front of the queue to another, for work that follows it: what the
        /// write started and left running may then write like any other, in the order of the queue.
        /// </summary>
        public Turn HandOn() => Interlocked.Exchange(ref _ended, 1) == 0
            ? queue.HandedOn(isBackup)
            : throw new InvalidOperationException("The turn has ended.");

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0)
            {
                queue.Ended(this);
            }
        }
    }

    private sealed class Waiter(bool isBackup, TimeSpan bound)
    {
        public bool IsBackup => isBackup;

        public TaskCompletionSource<Turn> Turn { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public LinkedListNode<Waiter> Place { get; set; } = null!;

        public ITimer? Timer { get; set; }

        /// <summary>What was left of the bound as it last began to run.</summary>
        public TimeSpan Left { get; set; } = bound;

        /// <summary>When the bound last began to run; null while it does not.</summary>
        public long? RunningSince { get; set; }
    }
}
