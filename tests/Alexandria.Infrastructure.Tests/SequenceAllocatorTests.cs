using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using Alexandria.Core;
using Alexandria.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static Alexandria.Infrastructure.Tests.AllocatorKit;

namespace Alexandria.Infrastructure.Tests;

// The two mechanisms of ISequenceAllocator through the same tests wherever a test applies to both:
// the order sequences and HLCs take, what a rollback and a failure keep, and the order of the two
// parts of a transaction. What only the single committer does (batches, delivery after the commit,
// cancellation, disposal) is in SingleCommitterTests.
public sealed class SequenceAllocatorTests
{
    public static IEnumerable<object[]> Both() => Mechanisms();

    // The isolation of a writer's transaction is stated, not left to the driver or the server's default
    // (P0-19, part 1, item 5; the server's side of it is shown by WriterTransactionTests on PostgreSQL).
    // Before it was stated the writer asked for no level: Unspecified.
    [Theory]
    [MemberData(nameof(Both))]
    public async Task A_writers_transaction_asks_for_read_committed(SequenceMechanism mechanism)
    {
        var asked = new IsolationAsked();
        await using var database = await Database.Open(mechanism, interceptors: [asked]);
        asked.Levels.Clear(); // the schema's creation, which is no writer's, runs in a transaction of its own

        await database.Store.Transactions.Run(new ProjectWrite(1), TestContext.Current.CancellationToken);
        await database.Store.Transactions.Run(new ProjectWrite(2) { Ends = Ending.RollBack }, TestContext.Current.CancellationToken);

        Assert.NotEmpty(asked.Levels);
        Assert.All(asked.Levels, level => Assert.Equal(IsolationLevel.ReadCommitted, level));
    }

    [Theory]
    [MemberData(nameof(Both))]
    public async Task Transactions_that_contend_for_the_counter_take_gap_free_sequences_in_the_order_of_their_hlcs(SequenceMechanism mechanism)
    {
        await using var database = await Database.Open(mechanism);
        var store = database.Store;

        // Every writer reads the same wall clock, so only the logical counter separates them. Each
        // keeps what its own writes were given, to show that the order a writer sees is the order of
        // the log.
        var writers = Enumerable.Range(0, 4).Select(w => Task.Run(async () =>
        {
            var own = new List<Stamped>();
            for (var i = 0; i < 10; i++)
            {
                own.Add((await store.Transactions.Run(new ProjectWrite((w * 100) + i + 1), TestContext.Current.CancellationToken))!);
            }

            return own;
        }));
        var given = await Within(Task.WhenAll(writers));

        var (changes, projects, counter) = await Stored(store);
        Assert.Equal(40, changes.Count);
        AssertGapFreeAndRising(changes);
        Assert.Equal(80, projects.Count);
        Assert.Equal(new Sequence(41), counter!.NextSequence);
        Assert.Equal(changes.Select(c => c.Hlc), given.SelectMany(g => g).OrderBy(s => s.Sequence).Select(s => s.Hlc));
        foreach (var own in given)
        {
            Assert.Equal(own.OrderBy(s => s.Sequence), own);
            Assert.Equal(own.OrderBy(s => s.Hlc), own);
        }
    }

    [Theory]
    [MemberData(nameof(Both))]
    public async Task A_transaction_that_ends_without_committing_keeps_nothing_and_takes_no_sequence(SequenceMechanism mechanism)
    {
        await using var database = await Database.Open(mechanism);
        var store = database.Store;
        var first = await store.Transactions.Run(new ProjectWrite(1), TestContext.Current.CancellationToken);

        var refused = new ProjectWrite(2) { Ends = Ending.RollBack };
        Assert.Null(await store.Transactions.Run(refused, TestContext.Current.CancellationToken));
        var third = await store.Transactions.Run(new ProjectWrite(3), TestContext.Current.CancellationToken);

        Assert.Equal(first!.Sequence + 1, third!.Sequence);
        Assert.Equal(first.Sequence + 1, refused.SawNext);
        var (changes, projects, counter) = await Stored(store);
        AssertGapFreeAndRising(changes);
        Assert.Equal([Id(1), Id(3)], changes.Select(c => c.EntityId));
        Assert.Equal(
            new HashSet<EntityId> { Id(1), Id(3), new ProjectWrite(1).PreparedId, new ProjectWrite(3).PreparedId },
            projects.Select(p => p.Id).ToHashSet());
        Assert.DoesNotContain(projects, p => p.Id == refused.PreparedId);
        Assert.Equal(new Sequence(third.Sequence + 1), counter!.NextSequence);
    }

    [Theory]
    [MemberData(nameof(Both))]
    public async Task A_transaction_that_throws_keeps_nothing_takes_no_sequence_and_its_caller_gets_the_error(SequenceMechanism mechanism)
    {
        await using var database = await Database.Open(mechanism);
        var store = database.Store;
        var first = await store.Transactions.Run(new ProjectWrite(1), TestContext.Current.CancellationToken);

        var thrower = new ProjectWrite(2) { Ends = Ending.Throw };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => store.Transactions.Run(thrower, TestContext.Current.CancellationToken));
        Assert.Equal("The write failed.", error.Message);
        var third = await store.Transactions.Run(new ProjectWrite(3), TestContext.Current.CancellationToken);

        Assert.Equal(first!.Sequence + 1, third!.Sequence);
        var (changes, projects, _) = await Stored(store);
        AssertGapFreeAndRising(changes);
        Assert.Equal([Id(1), Id(3)], changes.Select(c => c.EntityId));
        Assert.DoesNotContain(projects, p => p.Id == Id(2) || p.Id == thrower.PreparedId);
    }

    [Theory]
    [MemberData(nameof(Both))]
    public async Task A_transaction_that_throws_in_its_preparation_keeps_nothing_and_takes_no_sequence(SequenceMechanism mechanism)
    {
        await using var database = await Database.Open(mechanism);
        var store = database.Store;
        var first = await store.Transactions.Run(new ProjectWrite(1), TestContext.Current.CancellationToken);

        var thrower = new ProjectWrite(2) { Ends = Ending.ThrowInPrepare };
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.Transactions.Run(thrower, TestContext.Current.CancellationToken));
        var third = await store.Transactions.Run(new ProjectWrite(3), TestContext.Current.CancellationToken);

        Assert.Equal(first!.Sequence + 1, third!.Sequence);
        Assert.False(thrower.Started.Task.IsCompleted, "the part under the exclusion never began");
        var (changes, projects, _) = await Stored(store);
        Assert.Equal([Id(1), Id(3)], changes.Select(c => c.EntityId));
        Assert.DoesNotContain(projects, p => p.Id == thrower.PreparedId);
    }

    [Theory]
    [MemberData(nameof(Both))]
    public async Task Preparation_runs_before_the_part_under_the_exclusion_and_its_rows_are_written_by_then(SequenceMechanism mechanism)
    {
        await using var database = await Database.Open(mechanism);
        var write = new ProjectWrite(1);

        await database.Store.Transactions.Run(write, TestContext.Current.CancellationToken);

        // The part under the exclusion reads the unstamped row the preparation added (it asserts that
        // itself), and the two ran in this order.
        Assert.Equal(["prepare", "exclusion"], write.Trace);
        Assert.Equal(1, write.SawNext);
        var (_, projects, _) = await Stored(database.Store);
        Assert.Equal(2, projects.Count);
    }

    [Fact]
    public async Task Both_mechanisms_give_the_same_log_to_the_same_writes_in_the_same_order()
    {
        var logs = new List<IReadOnlyList<(long Sequence, string Entity)>>();
        foreach (var mechanism in new[] { SequenceMechanism.RowLock, SequenceMechanism.SingleCommitter })
        {
            await using var database = await Database.Open(mechanism);
            var endings = new[] { Ending.Commit, Ending.RollBack, Ending.Commit, Ending.Throw, Ending.Commit };
            for (var i = 0; i < endings.Length; i++)
            {
                try
                {
                    await database.Store.Transactions.Run(new ProjectWrite(i + 1) { Ends = endings[i] }, TestContext.Current.CancellationToken);
                }
                catch (InvalidOperationException)
                {
                    // The failing write's own error.
                }
            }

            var (changes, _, _) = await Stored(database.Store);
            logs.Add([.. changes.Select(c => (c.Sequence.Value, c.EntityId.ToString()))]);
        }

        Assert.Equal(logs[0], logs[1]);
        Assert.Equal(3, logs[0].Count);
    }

    /// <summary>The isolation level each transaction the store begins asks for.</summary>
    private sealed class IsolationAsked : DbTransactionInterceptor
    {
        public ConcurrentQueue<IsolationLevel> Levels { get; } = new();

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection,
            TransactionStartingEventData eventData,
            InterceptionResult<DbTransaction> result,
            CancellationToken cancellationToken = default)
        {
            Levels.Enqueue(eventData.IsolationLevel);
            return ValueTask.FromResult(result);
        }
    }
}
