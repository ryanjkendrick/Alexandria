using System.Collections.Concurrent;
using System.Diagnostics;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Tests.Product;
using Alexandria.Simulation.Product;
using Alexandria.Testing;
using Microsoft.Data.Sqlite;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// One writer (decision 112; question 8 of P1A-1-decisions.md): the writes of a process go through one queue in
// front of the counter, first come, first served, each waiting no longer than CounterLockTimeout; and two
// processes meet at the start of a write transaction, which waits as long as the driver's default timeout.
//
// The waits here are real ones, because the lock is the database's. Each has a wide margin on both sides, and
// a time limit after which the test fails rather than hangs.
public sealed class WriterQueueTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // A race, whose proof is the queue removed: the second write then waits for the file itself, by the driver's
    // default timeout of one second here, and fails while the first still holds it.
    [SubjectFact(Subjects.WriterQueue, "T-1", "112", ProductOnly = true)]
    public async Task Two_writers_of_one_process_are_queued_and_neither_fails()
    {
        await using var site = await FileSite.Create(f => Settings(f, bound: TimeSpan.FromSeconds(50), defaultTimeout: 1));
        var inside = new TaskCompletionSource();
        var first = Task.Run(() => site.Write(async cancel =>
        {
            inside.SetResult();
            await Task.Delay(TimeSpan.FromSeconds(7), cancel);
        }));
        await inside.Task.WaitAsync(Limit, Cancel);

        // Queued for longer than the busy timeout, the default one of 5 seconds included.
        var project = await site.Site.CreateProject(site.Administrator, "second", "Second", Cancel).WaitAsync(Limit, Cancel);

        project.AssertCommitted();
        Assert.True(await first);
    }

    [SubjectFact(Subjects.WriterQueue, "112", ProductOnly = true)]
    public async Task Writers_are_served_in_the_order_they_came()
    {
        await using var site = await FileSite.Create(f => Settings(f, bound: TimeSpan.FromSeconds(50)));
        await using var holder = await Holder.Of(site);
        var order = new ConcurrentQueue<int>();
        var waiting = new List<Task>();
        for (var i = 0; i < 12; i++)
        {
            var number = i;
            waiting.Add(Task.Run(() => site.Write(_ =>
            {
                order.Enqueue(number);
                return Task.CompletedTask;
            })));

            // Long enough apart that each has joined the queue before the next comes.
            await Task.Delay(TimeSpan.FromMilliseconds(100), Cancel);
        }

        await holder.Release();
        await Task.WhenAll(waiting).WaitAsync(Limit, Cancel);
        Assert.Equal(Enumerable.Range(0, 12), order);
    }

    [SubjectFact(Subjects.WriterQueue, "112", ProductOnly = true)]
    public async Task A_writer_that_waits_longer_than_the_bound_fails_with_the_retryable_error_and_leaves_the_queue()
    {
        await using var site = await FileSite.Create(f => Settings(f, bound: TimeSpan.FromSeconds(1)));
        await using var holder = await Holder.Of(site);
        var waited = Stopwatch.StartNew();

        await Assert.ThrowsAsync<CounterUnavailableException>(() => Task.Run(() => site.Write(_ => Task.CompletedTask)).WaitAsync(Limit, Cancel));

        Assert.InRange(waited.Elapsed, TimeSpan.FromSeconds(0.8), TimeSpan.FromSeconds(4));
        await holder.Release();
        Assert.True(await site.Write(_ => Task.CompletedTask).WaitAsync(Limit, Cancel));
    }

    [SubjectFact(Subjects.WriterQueue, "112", ProductOnly = true)]
    public async Task A_writer_that_is_cancelled_leaves_the_queue_at_once_and_is_in_nobodys_way()
    {
        await using var site = await FileSite.Create(f => Settings(f, bound: TimeSpan.FromSeconds(50)));
        await using var holder = await Holder.Of(site);
        using var cancelled = new CancellationTokenSource();
        var ran = false;
        var second = Task.Run(() => site.Write(
            _ =>
            {
                ran = true;
                return Task.CompletedTask;
            },
            cancellationToken: cancelled.Token));
        await Task.Delay(TimeSpan.FromMilliseconds(200), Cancel);
        var third = Task.Run(() => site.Write(_ => Task.CompletedTask));
        await Task.Delay(TimeSpan.FromMilliseconds(200), Cancel);

        var since = Stopwatch.StartNew();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.WaitAsync(Limit, Cancel));

        // It ended while the first still held the queue, and not when its turn came.
        Assert.True(since.Elapsed < TimeSpan.FromSeconds(3), $"The cancelled writer left after {since.Elapsed}.");
        Assert.False(third.IsCompleted);
        await holder.Release();
        Assert.True(await third.WaitAsync(Limit, Cancel));
        Assert.False(ran);
    }

    [SubjectFact(Subjects.WriterQueueHeld, "112", ProductOnly = true)]
    public async Task A_writer_that_fails_is_in_nobodys_way()
    {
        await using var site = await FileSite.Create();
        await Assert.ThrowsAsync<InvalidOperationException>(() => site.Write(_ => throw new InvalidOperationException("The write fails.")).WaitAsync(Limit, Cancel));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            site.Write(_ => Task.CompletedTask, prepare: _ => throw new InvalidOperationException("The write fails before its turn.")).WaitAsync(Limit, Cancel));

        Assert.True(await site.Write(_ => Task.CompletedTask).WaitAsync(Limit, Cancel));
    }

    // "One that starts a second write from inside its own transaction is refused at once, as the single committer
    // refuses it", which is with InvalidOperationException: it is a fault of the program and not to be tried again.
    [SubjectFact(Subjects.WriterQueue, "112", ProductOnly = true)]
    public async Task A_write_started_inside_a_write_is_refused_at_once()
    {
        await using var site = await FileSite.Create(f => Settings(f, bound: TimeSpan.FromSeconds(50)));
        var refused = await site.Store.Transactions.Run(
            new Work<Exception?>(async (_, counter, _) =>
            {
                var since = Stopwatch.StartNew();
                var failure = await Record.ExceptionAsync(() => site.Write(_ => Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(10), Cancel));
                Assert.True(since.Elapsed < TimeSpan.FromSeconds(3), $"The nested write ended after {since.Elapsed}.");
                return TransactionEnd<Exception?>.Committed(failure, counter);
            }),
            Cancel);

        Assert.IsType<InvalidOperationException>(refused);
        Assert.True(await site.Write(_ => Task.CompletedTask).WaitAsync(Limit, Cancel));
    }

    // The proof: with the pause removed, the second write fails after the second its bound allows.
    [SubjectFact(Subjects.WriterQueue, "112", ProductOnly = true)]
    public async Task While_a_backup_holds_the_queue_the_bound_does_not_run()
    {
        await using var site = await FileSite.Create(f => Settings(f, bound: TimeSpan.FromSeconds(1)));
        var inside = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var backup = Task.Run(() => ProductSlice.HoldQueueAsBackup(
            site.Store,
            async cancel =>
            {
                inside.SetResult();
                await release.Task.WaitAsync(Limit, cancel);
            },
            Cancel));
        await await Task.WhenAny(inside.Task, backup).WaitAsync(Limit, Cancel);

        var write = Task.Run(() => site.Write(_ => Task.CompletedTask));
        await Task.Delay(TimeSpan.FromSeconds(4), Cancel);
        Assert.False(write.IsCompleted, "The write did not wait for the backup.");
        release.SetResult();

        Assert.True(await write.WaitAsync(Limit, Cancel));
        await backup;
    }

    // ---- Two processes on one file (question 9) ----------------------------------------------------------

    // BEGIN IMMEDIATE: the write lock is held from the start of the transaction, before anything is read.
    [SubjectFact(Subjects.WriterQueueHeld, "T-1", "112", ProductOnly = true)]
    public async Task A_write_transaction_holds_the_file_from_its_start()
    {
        await using var site = await FileSite.Create();
        await using var other = await site.File.Another();
        await site.Write(_ => Task.CompletedTask, prepare: async _ =>
        {
            var refused = await Assert.ThrowsAsync<SqliteException>(() => RawDatabase.Query(other, "BEGIN IMMEDIATE"));
            Assert.Equal(5, refused.SqliteErrorCode);
        });
        await RawDatabase.Query(other, "BEGIN IMMEDIATE");
        await RawDatabase.Query(other, "ROLLBACK");
    }

    // The wait is the driver's default timeout and ends in the one retryable error, on a connection the pool has
    // used before as on a new one: set by the pragma alone, the driver would go on for its own thirty seconds.
    [SubjectTheory(Subjects.WriterQueue, "112", ProductOnly = true)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_write_refused_the_file_by_another_process_ends_in_the_retryable_error_at_the_busy_timeout(bool usedBefore)
    {
        await using var site = await FileSite.Create(f => Settings(f, bound: TimeSpan.FromSeconds(50), defaultTimeout: 3));
        if (usedBefore)
        {
            await site.Write(_ => Task.CompletedTask);
        }
        else
        {
            using var pool = new SqliteConnection(site.File.Connect(defaultTimeout: 3));
            SqliteConnection.ClearPool(pool);
        }

        await using var other = await site.File.Another();
        await RawDatabase.Query(other, "BEGIN IMMEDIATE");
        var waited = Stopwatch.StartNew();

        await Assert.ThrowsAsync<CounterUnavailableException>(() => Task.Run(() => site.Write(_ => Task.CompletedTask)).WaitAsync(Limit, Cancel));

        Assert.InRange(waited.Elapsed, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(15));
        await RawDatabase.Query(other, "ROLLBACK");
        Assert.True(await site.Write(_ => Task.CompletedTask).WaitAsync(Limit, Cancel));
    }

    [SubjectFact(Subjects.WriterQueueHeld, "112", ProductOnly = true)]
    public async Task A_write_that_gets_the_file_from_another_process_within_the_busy_timeout_commits()
    {
        await using var site = await FileSite.Create();
        await using var other = await site.File.Another();
        await RawDatabase.Query(other, "BEGIN IMMEDIATE");
        var write = Task.Run(() => site.Write(_ => Task.CompletedTask));
        await Task.Delay(TimeSpan.FromSeconds(2), Cancel);
        Assert.False(write.IsCompleted);
        await RawDatabase.Query(other, "COMMIT");

        Assert.True(await write.WaitAsync(Limit, Cancel));
    }

    private static SiteDatabaseSettings Settings(SqliteFile file, TimeSpan bound, int? defaultTimeout = null) =>
        new(SiteDatabaseProviders.Sqlite, file.Connect(defaultTimeout: defaultTimeout)) { CounterLockTimeout = bound };

    /// <summary>A write that holds the queue until the test releases it.</summary>
    private sealed class Holder(Task<bool> write, TaskCompletionSource release) : IAsyncDisposable
    {
        public static async Task<Holder> Of(FileSite site)
        {
            var inside = new TaskCompletionSource();
            var release = new TaskCompletionSource();
            var write = Task.Run(() => site.Write(async cancel =>
            {
                inside.SetResult();
                await release.Task.WaitAsync(Limit, cancel);
            }));
            await inside.Task.WaitAsync(Limit, Cancel);
            return new Holder(write, release);
        }

        public async Task Release()
        {
            release.TrySetResult();
            Assert.True(await write);
        }

        public async ValueTask DisposeAsync()
        {
            release.TrySetResult();
            await Record.ExceptionAsync(() => write);
        }
    }
}
