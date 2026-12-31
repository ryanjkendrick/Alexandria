using System.Data.Common;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static Alexandria.Infrastructure.Tests.AllocatorKit;

namespace Alexandria.Infrastructure.Tests;

// Pruning the prefix of a stream's log removes it in statements of bounded size, so that on a server
// whose writer connections end a statement that runs for too long, a log that has gone unpruned for
// long can still be pruned. What is removed is the same rows as one statement would remove.
public sealed class PruneChangesTests
{
    private const int Rows = 25_000;

    [Theory]
    [InlineData(SequenceMechanism.RowLock)]
    [InlineData(SequenceMechanism.SingleCommitter)]
    public async Task A_long_prefix_is_removed_in_statements_of_bounded_size_and_what_is_left_is_the_rest(SequenceMechanism mechanism)
    {
        var deletes = new DeleteCounter();
        await using var database = await Database.Open(mechanism, interceptors: [deletes]);
        var store = database.Store;
        var stream = new OriginStream(Site, Incarnation);

        await store.Transactions.Run(new Fill(Rows), TestContext.Current.CancellationToken);
        deletes.Reset();
        await store.Transactions.Run(new Prune(stream, new Sequence(Rows - 5)), TestContext.Current.CancellationToken);

        // Each statement starts after the sequence the one before ended at, so that none reads the rows
        // this transaction has deleted already (which on PostgreSQL stay in the index until it ends, and
        // would make the whole cost the square of its size): the lower bound moves from statement to
        // statement, from zero, and each is the upper bound of the one before.
        Assert.Equal(deletes.Rows.Count, deletes.Bounds.Count);
        Assert.Equal(0, deletes.Bounds[0].After);
        for (var i = 1; i < deletes.Bounds.Count; i++)
        {
            Assert.Equal(deletes.Bounds[i - 1].UpTo, deletes.Bounds[i].After);
            Assert.True(deletes.Bounds[i].After > deletes.Bounds[i - 1].After);
        }

        Assert.True(deletes.Rows.Count >= 3, "a prefix of this size is removed by more than one statement");
        Assert.All(deletes.Rows, rows => Assert.True(rows <= 10_000, $"a statement removed {rows} rows"));
        Assert.Equal(Rows - 5, deletes.Rows.Sum());
        var left = await store.Read(r => r.Changes(default), TestContext.Current.CancellationToken);
        Assert.Equal(Enumerable.Range(Rows - 4, 5).Select(n => (long)n), left.Select(c => c.Sequence.Value));
    }

    [Fact]
    public async Task A_prefix_of_exactly_one_statements_size_and_a_prefix_of_nothing_are_removed_as_asked()
    {
        await using var database = await Database.Open(SequenceMechanism.RowLock);
        var store = database.Store;
        var stream = new OriginStream(Site, Incarnation);
        await store.Transactions.Run(new Fill(10_001), TestContext.Current.CancellationToken);

        await store.Transactions.Run(new Prune(stream, new Sequence(10_000)), TestContext.Current.CancellationToken);
        await store.Transactions.Run(new Prune(stream, new Sequence(0)), TestContext.Current.CancellationToken);

        var left = await store.Read(r => r.Changes(default), TestContext.Current.CancellationToken);
        Assert.Equal([10_001L], left.Select(c => c.Sequence.Value));
    }

    private static ChangeId ChangeOf(long n) => new(new Guid((int)n, 0, 0x7000, [0x80, 0, 0, 0, 0, 0, 0, 2]));

    private sealed class Fill(int rows) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            for (var n = 1; n <= rows; n++)
            {
                var coordinates = new Coordinates(Site, Incarnation, new Sequence(n));
                var change = new ChangeEnvelope(
                    ChangeOf(n), coordinates, new Hlc(1, (uint)n, Site, Incarnation), Start,
                    EntityKind.Project, Id(n), new PurgeScope([new EntityRef(EntityKind.Project, Id(n))]), OperationKind.Create, "{}",
                    ValueSet<EntityRef>.Empty, null, ValueSet<ContentHash>.Empty, isStub: false);
                writer.AddChange(ChangeRow.From(change, Start, new RunningTime(TimeSpan.FromTicks(99))));
            }

            await writer.Flush(cancellationToken);
            return TransactionEnd<bool>.Committed(true, null);
        }
    }

    private sealed class Prune(OriginStream stream, Sequence through) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            await writer.PruneChanges(
                stream,
                through,
                through > Sequence.Zero
                    ? new ChangeLogStartRow { OriginSite = stream.Site, OriginIncarnation = stream.Incarnation, Sequence = through, ChangeId = ChangeOf(through.Value) }
                    : null,
                cancellationToken);
            return TransactionEnd<bool>.Committed(true, null);
        }
    }

    /// <summary>Records how many rows each delete of the change log removed.</summary>
    private sealed class DeleteCounter : DbCommandInterceptor
    {
        private readonly List<int> _rows = [];
        private readonly List<(long After, long? UpTo)> _bounds = [];

        public IReadOnlyList<int> Rows
        {
            get
            {
                lock (_rows)
                {
                    return [.. _rows];
                }
            }
        }

        /// <summary>The lower bound each delete was given and, if it had one, the upper bound it ended at.</summary>
        public IReadOnlyList<(long After, long? UpTo)> Bounds
        {
            get
            {
                lock (_rows)
                {
                    return [.. _bounds];
                }
            }
        }

        public void Reset()
        {
            lock (_rows)
            {
                _rows.Clear();
                _bounds.Clear();
            }
        }

        public override ValueTask<int> NonQueryExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase) && command.CommandText.Contains("\"Change\"", StringComparison.Ordinal))
            {
                var parameters = command.Parameters.Cast<DbParameter>().ToList();
                var after = Convert.ToInt64(parameters.Single(p => p.ParameterName.Contains("after", StringComparison.OrdinalIgnoreCase)).Value, System.Globalization.CultureInfo.InvariantCulture);
                var upTo = parameters.SingleOrDefault(p => p.ParameterName.Contains("upTo", StringComparison.OrdinalIgnoreCase))?.Value is { } value
                    ? Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture)
                    : (long?)null;
                lock (_rows)
                {
                    _rows.Add(result);
                    _bounds.Add((after, upTo));
                }
            }

            return ValueTask.FromResult(result);
        }
    }
}
