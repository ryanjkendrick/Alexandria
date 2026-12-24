using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using static Alexandria.Infrastructure.Tests.AllocatorKit;

namespace Alexandria.Infrastructure.Tests;

// What only the single committer does: it runs queued transactions one after another, several in one
// database transaction, and acknowledges nothing before that transaction has committed; it keeps one
// transaction's failure to that transaction, fails a whole batch that cannot commit, drops a caller
// that cancels while queued, and fails what is queued when it is disposed. Each test queues behind a
// transaction that holds the committer, so that what it queues is taken as one batch.
public sealed class SingleCommitterTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task What_is_queued_while_the_committer_is_busy_runs_in_batches_up_to_the_bound_and_each_batch_commits_once()
    {
        var observer = new CommitObserver();
        await using var database = await Database.Open(SequenceMechanism.SingleCommitter, batchLimit: 4, interceptors: [observer]);
        var store = database.Store;
        observer.Reset();

        var gate = Signal();
        var holder = new ProjectWrite(1) { Gate = gate.Task };
        var held = store.Transactions.Run(holder, Token);
        await Within(holder.Started.Task);
        var queued = Enumerable.Range(2, 10).Select(n => store.Transactions.Run(new ProjectWrite(n), Token)).ToList();
        gate.SetResult();
        await Within(Task.WhenAll(queued.Prepend(held)));

        // The holder alone, then ten queued transactions in batches of 4, 4 and 2.
        Assert.Equal(4, observer.Committed);
        var (changes, _, counter) = await Stored(store);
        Assert.Equal(11, changes.Count);
        AssertGapFreeAndRising(changes);
        Assert.Equal(new Sequence(12), counter!.NextSequence);
        Assert.Equal(Enumerable.Range(1, 11).Select(n => (long)n), queued.Prepend(held).Select(t => t.Result!.Sequence));
    }

    [Fact]
    public async Task Nothing_is_acknowledged_and_nothing_is_visible_before_the_batch_has_committed()
    {
        var observer = new CommitObserver();
        await using var database = await Database.Open(SequenceMechanism.SingleCommitter, interceptors: [observer]);
        var store = database.Store;
        observer.Reset();

        var gate = Signal();
        var holder = new ProjectWrite(1) { Gate = gate.Task };
        var held = store.Transactions.Run(holder, Token);
        await Within(holder.Started.Task);
        var first = new ProjectWrite(2);
        var second = new ProjectWrite(3);
        var firstRun = store.Transactions.Run(first, Token);
        var secondRun = store.Transactions.Run(second, Token);

        // The holder's batch commits at once; the batch of the other two is held at its commit.
        var reached = Signal();
        var commit = Signal();
        observer.OnCommitting = number =>
        {
            if (number == 2)
            {
                reached.TrySetResult();
                return commit.Task;
            }

            return Task.CompletedTask;
        };
        gate.SetResult();
        await Within(held);
        await Within(reached.Task);

        // Both transactions have run (each saw the counter) and neither has been told, nor can be seen.
        Assert.Equal(2, first.SawNext);
        Assert.Equal(3, second.SawNext);
        await Task.Delay(300, Token);
        Assert.False(firstRun.IsCompleted);
        Assert.False(secondRun.IsCompleted);
        var (visible, _, _) = await Stored(store);
        Assert.Single(visible);

        commit.SetResult();
        Assert.Equal(2, (await Within(firstRun))!.Sequence);
        Assert.Equal(3, (await Within(secondRun))!.Sequence);
        var (changes, _, _) = await Stored(store);
        Assert.Equal(3, changes.Count);
        AssertGapFreeAndRising(changes);
    }

    [Fact]
    public async Task One_transactions_failure_is_its_own_and_the_next_is_given_the_counter_as_the_last_kept_one_left_it()
    {
        var observer = new CommitObserver();
        await using var database = await Database.Open(SequenceMechanism.SingleCommitter, interceptors: [observer]);
        var store = database.Store;
        observer.Reset();

        var gate = Signal();
        var holder = new ProjectWrite(1) { Gate = gate.Task };
        var held = store.Transactions.Run(holder, Token);
        await Within(holder.Started.Task);
        var kept = new ProjectWrite(2);
        var throws = new ProjectWrite(3) { Ends = Ending.Throw };
        var refuses = new ProjectWrite(4) { Ends = Ending.RollBack };
        var preparationThrows = new ProjectWrite(5) { Ends = Ending.ThrowInPrepare };
        var failsToSave = new ProjectWrite(6) { Ends = Ending.Duplicate, DuplicateOf = 1 };
        var lastKept = new ProjectWrite(7);
        var runs = new Task<Stamped?>[]
        {
            store.Transactions.Run(kept, Token),
            store.Transactions.Run(throws, Token),
            store.Transactions.Run(refuses, Token),
            store.Transactions.Run(preparationThrows, Token),
            store.Transactions.Run(failsToSave, Token),
            store.Transactions.Run(lastKept, Token),
        };
        gate.SetResult();
        await Within(held);
        await Within(Task.WhenAll(runs.Select(r => r.ContinueWith(_ => 0, TaskScheduler.Default))));

        Assert.Equal(2, (await runs[0])!.Sequence);
        Assert.Equal("The write failed.", (await Assert.ThrowsAsync<InvalidOperationException>(() => runs[1])).Message);
        Assert.Null(await runs[2]);
        Assert.Equal("The preparation failed.", (await Assert.ThrowsAsync<InvalidOperationException>(() => runs[3])).Message);
        await Assert.ThrowsAnyAsync<Exception>(() => runs[4]);
        Assert.Equal(3, (await runs[5])!.Sequence);

        // Each transaction was given the counter the last kept one had left.
        Assert.Equal(new long?[] { 2, 3, 3, null, 3, 3 }, new[] { kept.SawNext, throws.SawNext, refuses.SawNext, preparationThrows.SawNext, failsToSave.SawNext, lastKept.SawNext });

        // The others kept everything, in one batch; the failed ones left no row, no change and no
        // unstamped row of their preparation.
        Assert.Equal(2, observer.Committed);
        var (changes, projects, counter) = await Stored(store);
        AssertGapFreeAndRising(changes);
        Assert.Equal([Id(1), Id(2), Id(7)], changes.Select(c => c.EntityId));
        Assert.Equal(
            new HashSet<EntityId> { Id(1), Id(2), Id(7), holder.PreparedId, kept.PreparedId, lastKept.PreparedId },
            projects.Select(p => p.Id).ToHashSet());
        Assert.Equal(new Sequence(4), counter!.NextSequence);
    }

    [Fact]
    public async Task A_batch_that_fails_to_commit_fails_every_caller_in_it_and_takes_no_sequence_and_the_committer_goes_on()
    {
        var observer = new CommitObserver();
        await using var database = await Database.Open(SequenceMechanism.SingleCommitter, interceptors: [observer]);
        var store = database.Store;
        observer.Reset();

        var gate = Signal();
        var holder = new ProjectWrite(1) { Gate = gate.Task };
        var held = store.Transactions.Run(holder, Token);
        await Within(holder.Started.Task);
        var failing = new[] { new ProjectWrite(2), new ProjectWrite(3) { Ends = Ending.RollBack }, new ProjectWrite(4) };
        var runs = failing.Select(w => store.Transactions.Run(w, Token)).ToList();
        observer.OnCommitting = number => number == 2 ? throw new IOException("The commit failed.") : Task.CompletedTask;
        gate.SetResult();
        await Within(held);

        // Every caller of the batch, the one whose transaction was refused as well, learns the error.
        foreach (var run in runs)
        {
            Assert.Equal("The commit failed.", (await Assert.ThrowsAsync<IOException>(() => run)).Message);
        }

        var (changes, projects, counter) = await Stored(store);
        Assert.Equal([Id(1)], changes.Select(c => c.EntityId));
        Assert.Equal(2, projects.Count);
        Assert.Equal(new Sequence(2), counter!.NextSequence);

        // The next batch goes on from the counter as it was: no sequence was taken.
        var next = await Within(store.Transactions.Run(new ProjectWrite(5), Token));
        Assert.Equal(2, next!.Sequence);
        AssertGapFreeAndRising((await Stored(store)).Changes);
    }

    [Fact]
    public async Task A_batch_that_cannot_take_the_counter_fails_every_caller_in_it_even_those_whose_turn_never_came()
    {
        var failure = new CounterStatementFailure();
        await using var database = await Database.Open(SequenceMechanism.SingleCommitter, interceptors: [failure]);
        var store = database.Store;

        var gate = Signal();
        var holder = new ProjectWrite(1) { Gate = gate.Task };
        var held = store.Transactions.Run(holder, Token);
        await Within(holder.Started.Task);
        var runs = Enumerable.Range(2, 3).Select(n => store.Transactions.Run(new ProjectWrite(n), Token)).ToList();
        failure.Armed = true;
        gate.SetResult();
        await Within(held);

        // Nothing was committed, so each learns the retryable error, with the first error inside it.
        foreach (var run in runs)
        {
            var error = await Assert.ThrowsAsync<CounterUnavailableException>(() => Within(run));
            Assert.Equal("The counter could not be taken.", Assert.IsType<IOException>(error.InnerException).Message);
        }

        // Nothing was kept, no sequence was taken, and the committer goes on.
        Assert.Equal(2, (await Within(store.Transactions.Run(new ProjectWrite(5), Token)))!.Sequence);
        AssertGapFreeAndRising((await Stored(store)).Changes);
    }

    [Fact]
    public async Task A_batch_that_cannot_undo_a_transaction_tells_the_one_that_threw_its_own_error_and_every_other_caller_the_retryable_one()
    {
        var failure = new SavepointRollbackFailure(nth: 2);
        await using var database = await Database.Open(SequenceMechanism.SingleCommitter, interceptors: [failure]);
        var store = database.Store;

        var gate = Signal();
        var holder = new ProjectWrite(1) { Gate = gate.Task };
        var held = store.Transactions.Run(holder, Token);
        await Within(holder.Started.Task);

        // The refused one is undone; the next, which throws, is undone with a savepoint that cannot be
        // rolled back to, and its error is the one that ends the batch. Nothing the batch holds was
        // committed.
        var kept = store.Transactions.Run(new ProjectWrite(2), Token);
        var refused = store.Transactions.Run(new ProjectWrite(3) { Ends = Ending.RollBack }, Token);
        var threw = store.Transactions.Run(new ProjectWrite(4) { Ends = Ending.Throw }, Token);
        var never = store.Transactions.Run(new ProjectWrite(5), Token);
        gate.SetResult();
        await Within(held);

        foreach (var run in new[] { kept, refused, never })
        {
            var error = await Assert.ThrowsAsync<CounterUnavailableException>(() => Within(run));
            Assert.Equal("The write failed.", Assert.IsType<InvalidOperationException>(error.InnerException).Message);
        }

        Assert.Equal("The write failed.", (await Assert.ThrowsAsync<InvalidOperationException>(() => Within(threw))).Message);

        // Nothing of the batch was kept, no sequence was taken, and the committer goes on.
        var (changes, _, counter) = await Stored(store);
        Assert.Equal([Id(1)], changes.Select(c => c.EntityId));
        Assert.Equal(new Sequence(2), counter!.NextSequence);
        Assert.Equal(2, (await Within(store.Transactions.Run(new ProjectWrite(6), Token)))!.Sequence);
    }

    [Fact]
    public async Task A_caller_whose_own_transaction_threw_and_was_undone_hears_the_retryable_error_if_the_batch_later_cannot_go_on()
    {
        var failure = new SavepointRollbackFailure(nth: 2);
        await using var database = await Database.Open(SequenceMechanism.SingleCommitter, interceptors: [failure]);
        var store = database.Store;

        var gate = Signal();
        var holder = new ProjectWrite(1) { Gate = gate.Task };
        var held = store.Transactions.Run(holder, Token);
        await Within(holder.Started.Task);

        // The first to throw is undone cleanly. The refusal after it cannot be undone, which no
        // transaction's own error caused, so every caller of the batch hears the retryable error.
        var threw = store.Transactions.Run(new ProjectWrite(2) { Ends = Ending.Throw }, Token);
        var refused = store.Transactions.Run(new ProjectWrite(3) { Ends = Ending.RollBack }, Token);
        gate.SetResult();
        await Within(held);

        foreach (var run in new[] { threw, refused })
        {
            var error = await Assert.ThrowsAsync<CounterUnavailableException>(() => Within(run));
            Assert.IsType<IOException>(error.InnerException);
        }
    }

    [Fact]
    public async Task A_caller_cancelled_while_its_transaction_runs_does_not_reach_the_connection_and_no_other_caller_is_told_it_was_cancelled()
    {
        var breaker = new ConnectionBreaker();
        await using var database = await Database.Open(SequenceMechanism.SingleCommitter, interceptors: [breaker]);
        var store = database.Store;

        var gate = Signal();
        var holder = new ProjectWrite(1) { Gate = gate.Task };
        var held = store.Transactions.Run(holder, Token);
        await Within(holder.Started.Task);
        using var cancel = new CancellationTokenSource();
        var gateOfMiddle = Signal();
        var middle = new ProjectWrite(3) { Gate = gateOfMiddle.Task };
        var beforeRun = store.Transactions.Run(new ProjectWrite(2), Token);
        var middleRun = store.Transactions.Run(middle, cancel.Token);
        var afterRun = store.Transactions.Run(new ProjectWrite(4), Token);
        gate.SetResult();
        await Within(held);

        // The middle caller gives up while its transaction is in its part under the exclusion, and the
        // transaction then goes on to its statements. The caller's token must not reach them: a token
        // that cancels a statement on the batch's shared connection can break the connection, and
        // then every caller of the batch is failed for one caller's cancellation.
        await Within(middle.Started.Task);
        await cancel.CancelAsync();
        gateOfMiddle.SetResult();

        Assert.Equal(2, (await Within(beforeRun))!.Sequence);
        Assert.Equal(3, (await Within(middleRun))!.Sequence);
        Assert.Equal(4, (await Within(afterRun))!.Sequence);
        Assert.False(middle.TokenCancelledAfterGate);
        Assert.False(breaker.SawCancelledToken);
        AssertGapFreeAndRising((await Stored(store)).Changes);
    }

    [Fact]
    public async Task A_run_made_from_inside_a_transaction_of_the_committer_throws_at_once_and_the_committer_goes_on()
    {
        await using var database = await Database.Open(SequenceMechanism.SingleCommitter);
        var store = database.Store;

        foreach (var inPrepare in new[] { true, false })
        {
            var nesting = new NestingWrite(store, inPrepare);

            Assert.False(await Within(store.Transactions.Run(nesting, Token)));

            Assert.Contains("wait for itself", Assert.IsType<InvalidOperationException>(nesting.Thrown).Message);
        }

        Assert.Equal(1, (await Within(store.Transactions.Run(new ProjectWrite(1), Token)))!.Sequence);
    }

    [Fact]
    public async Task The_counter_is_taken_before_the_first_savepoint_of_each_batch()
    {
        var order = new CommandOrder();
        await using var database = await Database.Open(SequenceMechanism.SingleCommitter, interceptors: order.Interceptors);
        var store = database.Store;
        order.Clear();

        var gate = Signal();
        var holder = new ProjectWrite(1) { Gate = gate.Task };
        var held = store.Transactions.Run(holder, Token);
        await Within(holder.Started.Task);
        var second = store.Transactions.Run(new ProjectWrite(2) { Ends = Ending.RollBack }, Token);
        var third = store.Transactions.Run(new ProjectWrite(3), Token);
        gate.SetResult();
        await Within(held);
        await Within(second);
        await Within(third);

        // A rollback to a savepoint releases a lock taken after it, so the statement that takes the
        // counter must come before the first savepoint, and the first transaction of a batch that is
        // undone must not release the counter. SQLite holds its whole write lock whatever the
        // savepoints do, so only the commands sent show it. The holder's batch is the first, the
        // other two the second.
        var batches = new List<List<string>> { new() };
        foreach (var name in order.Events)
        {
            batches[^1].Add(name);
            if (name == "commit")
            {
                batches.Add([]);
            }
        }

        batches.RemoveAll(b => b.Count == 0);
        Assert.Equal(2, batches.Count);
        foreach (var batch in batches)
        {
            Assert.Equal("counter", batch[0]);
            Assert.Equal("savepoint", batch[1]);
        }
    }

    [Fact]
    public async Task Work_a_transaction_starts_that_writes_after_the_transaction_has_ended_is_queued_like_any_other_write()
    {
        await using var database = await Database.Open(SequenceMechanism.SingleCommitter);
        var store = database.Store;
        var later = Signal();
        var spawning = new SpawningWrite(store, later.Task);

        await Within(store.Transactions.Run(spawning, Token));
        later.SetResult();

        Assert.Equal(1, (await Within(spawning.Background!))!.Sequence);
    }

    [Fact]
    public async Task Removals_of_rows_made_in_one_batch_are_numbered_without_a_gap_across_a_transaction_that_is_undone()
    {
        await using var database = await Database.Open(SequenceMechanism.SingleCommitter);
        var store = database.Store;
        foreach (var n in new[] { 1, 2, 3 })
        {
            await Within(store.Transactions.Run(new ProjectWrite(n), Token));
        }

        var gate = Signal();
        var holder = new ProjectWrite(4) { Gate = gate.Task };
        var held = store.Transactions.Run(holder, Token);
        await Within(holder.Started.Task);
        var first = store.Transactions.Run(new ProjectRemoval(1), Token);
        var undone = store.Transactions.Run(new ProjectRemoval(3, keep: false), Token);
        var second = store.Transactions.Run(new ProjectRemoval(2), Token);
        gate.SetResult();
        await Within(held);
        Assert.True(await Within(first));
        Assert.False(await Within(undone));
        Assert.True(await Within(second));

        var removals = await store.Read(r => r.Removals(Token), Token);
        Assert.Equal([1L, 2L], removals.Select(r => r.Number));
        Assert.Equal([Id(1), Id(2)], removals.Select(r => r.Row.Id));
        var (_, projects, _) = await Stored(store);
        Assert.Contains(projects, p => p.Id == Id(3));
    }

    [Fact]
    public async Task A_caller_that_cancels_while_queued_is_removed_and_its_transaction_never_runs()
    {
        await using var database = await Database.Open(SequenceMechanism.SingleCommitter);
        var store = database.Store;

        var gate = Signal();
        var holder = new ProjectWrite(1) { Gate = gate.Task };
        var held = store.Transactions.Run(holder, Token);
        await Within(holder.Started.Task);
        using var cancel = new CancellationTokenSource();
        var removed = new ProjectWrite(2);
        var removedRun = store.Transactions.Run(removed, cancel.Token);
        var after = new ProjectWrite(3);
        var afterRun = store.Transactions.Run(after, Token);

        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Within(removedRun));
        Assert.False(held.IsCompleted);
        gate.SetResult();
        await Within(held);

        Assert.Equal(2, (await Within(afterRun))!.Sequence);
        Assert.Empty(removed.Trace);
        Assert.False(removed.Started.Task.IsCompleted);
        var (changes, projects, _) = await Stored(store);
        AssertGapFreeAndRising(changes);
        Assert.DoesNotContain(projects, p => p.Id == removed.Id || p.Id == removed.PreparedId);
    }

    [Fact]
    public async Task A_token_that_is_already_cancelled_queues_nothing()
    {
        await using var database = await Database.Open(SequenceMechanism.SingleCommitter);
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        var write = new ProjectWrite(2);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => database.Store.Transactions.Run(write, cancel.Token));

        Assert.Empty(write.Trace);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_caller_that_cancels_after_its_transaction_has_run_still_learns_what_happened_to_it(bool commitFails)
    {
        var observer = new CommitObserver();
        await using var database = await Database.Open(SequenceMechanism.SingleCommitter, interceptors: [observer]);
        var store = database.Store;
        observer.Reset();
        var reached = Signal();
        var commit = Signal();
        observer.OnCommitting = async _ =>
        {
            reached.TrySetResult();
            await commit.Task;
            if (commitFails)
            {
                throw new IOException("The commit failed.");
            }
        };

        using var cancel = new CancellationTokenSource();
        var write = new ProjectWrite(1);
        var run = store.Transactions.Run(write, cancel.Token);
        await Within(reached.Task);
        Assert.Equal(1, write.SawNext);

        // The transaction has run and its batch is at its commit; the caller gives up.
        await cancel.CancelAsync();
        commit.SetResult();

        if (commitFails)
        {
            Assert.Equal("The commit failed.", (await Assert.ThrowsAsync<IOException>(() => run)).Message);
            Assert.Empty((await Stored(store)).Changes);
        }
        else
        {
            Assert.Equal(1, (await Within(run))!.Sequence);
            Assert.Single((await Stored(store)).Changes);
        }
    }

    [Fact]
    public async Task Disposal_fails_what_is_still_queued_lets_the_batch_in_progress_finish_and_refuses_what_comes_after()
    {
        await using var database = await Database.Open(SequenceMechanism.SingleCommitter);
        var store = database.Store;

        var gate = Signal();
        var holder = new ProjectWrite(1) { Gate = gate.Task };
        var held = store.Transactions.Run(holder, Token);
        await Within(holder.Started.Task);
        var queued = new[] { store.Transactions.Run(new ProjectWrite(2), Token), store.Transactions.Run(new ProjectWrite(3), Token) };

        var disposing = store.DisposeAsync().AsTask();
        gate.SetResult();
        await Within(disposing);

        Assert.Equal(1, (await Within(held))!.Sequence);
        foreach (var run in queued)
        {
            await Assert.ThrowsAsync<ObjectDisposedException>(() => run);
        }

        await Assert.ThrowsAsync<ObjectDisposedException>(() => store.Transactions.Run(new ProjectWrite(4), Token));
        Assert.Single((await Stored(store)).Changes);
    }

    [Fact]
    public async Task Disposal_with_nothing_queued_stops_the_committer_and_a_second_disposal_does_nothing()
    {
        await using var database = await Database.Open(SequenceMechanism.SingleCommitter);

        await database.Store.DisposeAsync();
        await database.Store.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => database.Store.Transactions.Run(new ProjectWrite(1), Token));
    }

    [Fact]
    public void The_bound_of_a_batch_is_at_least_one()
    {
        var settings = new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, "Data Source=unused.db")
        {
            Mechanism = SequenceMechanism.SingleCommitter,
            CommitterBatchLimit = 0,
        };

        Assert.Throws<ArgumentOutOfRangeException>(() => new EfSiteStore(settings));
    }

    [Fact]
    public async Task The_row_lock_is_the_default_and_a_store_with_it_has_nothing_to_dispose()
    {
        // On PostgreSQL, where the mechanism is all there is: SQLite's queue of writers stands in front of either.
        var settings = new SiteDatabaseSettings(SiteDatabaseProviders.PostgreSql, "Host=unused.invalid");
        Assert.Equal(SequenceMechanism.RowLock, settings.Mechanism);

        await using var store = new EfSiteStore(settings);

        Assert.Equal("RowLockSequenceAllocator", store.Transactions.GetType().Name);
    }
}
