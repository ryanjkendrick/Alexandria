using System.Data.Common;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static Alexandria.Infrastructure.Tests.AllocatorKit;

namespace Alexandria.Infrastructure.Tests;

// The lowest sequence of every stream of the change log (P0-19, part 3). It was one statement that grouped the
// whole log, read in both handshakes under the counter; it is now a walk of the index on the stream's
// coordinates, one probe for each stream and each origin. These show it returns what grouping the log gives,
// on the run's database, for streams of several origins and incarnations, with gaps, rows stored out of order
// and a stream no site row names; and that it sends a probe for each stream and each origin and no statement
// that reads the log whole.
public sealed class LowestChangesTests
{
    [Fact]
    public async Task Every_stream_has_the_lowest_sequence_grouping_the_whole_log_gives_by_one_probe_for_each_stream_and_origin()
    {
        var statements = new StatementCounter();
        await using var database = await Database.Open(SequenceMechanism.RowLock, interceptors: [statements]);
        var store = database.Store;
        var random = new Random(19);
        var origins = Enumerable.Range(0, 3).Select(_ => new SiteId(NewGuid(random))).ToList();
        var streams = origins.SelectMany(o => Enumerable.Range(0, 1 + random.Next(3)).Select(_ => new OriginStream(o, new IncarnationId(NewGuid(random))))).ToList();
        streams.Add(new OriginStream(new SiteId(NewGuid(random)), new IncarnationId(NewGuid(random))));
        var rows = streams
            .SelectMany(s => Enumerable.Range(0, 1 + random.Next(6)).Select(_ => new Coordinates(s.Site, s.Incarnation, new Sequence(1 + random.Next(1000)))))
            .DistinctBy(c => c)
            .OrderBy(_ => random.Next())
            .ToList();
        await store.Transactions.Run(new Write(rows), TestContext.Current.CancellationToken);

        statements.Reset();
        var lowest = await store.Read(r => r.LowestChanges(default), TestContext.Current.CancellationToken);
        var sent = statements.Sent;

        var log = await store.Read(r => r.Changes(default), TestContext.Current.CancellationToken);
        var grouped = log.GroupBy(c => c.Coordinates.Stream).ToDictionary(g => g.Key, g => g.Min(c => c.Sequence));
        Assert.Equal(grouped.OrderBy(e => e.Key), lowest.OrderBy(e => e.Key));
        Assert.Equal(streams.Count, lowest.Count);
        var originCount = streams.Select(s => s.Site).Distinct().Count();
        Assert.Equal(1 + streams.Count + originCount, sent.Count);
        Assert.All(sent, s => Assert.DoesNotContain("GROUP BY", s, StringComparison.OrdinalIgnoreCase));
        Assert.All(sent, s => Assert.Contains("LIMIT", s, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task An_empty_log_has_no_stream_and_costs_one_probe()
    {
        var statements = new StatementCounter();
        await using var database = await Database.Open(SequenceMechanism.RowLock, interceptors: [statements]);
        var store = database.Store;
        await store.Transactions.Run(new Write([]), TestContext.Current.CancellationToken);

        statements.Reset();
        Assert.Empty(await store.Read(r => r.LowestChanges(default), TestContext.Current.CancellationToken));
        Assert.Single(statements.Sent);
    }

    private static Guid NewGuid(Random random)
    {
        var bytes = new byte[16];
        random.NextBytes(bytes);
        return new Guid(bytes);
    }

    private sealed class Write(IReadOnlyList<Coordinates> rows) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var n = 0;
            foreach (var coordinates in rows)
            {
                n++;
                var change = new ChangeEnvelope(
                    new ChangeId(new Guid(n, 0, 0x7000, [0x80, 0, 0, 0, 0, 0, 0, 3])), coordinates,
                    new Hlc(1, (uint)n, coordinates.Origin, coordinates.Incarnation), Start, EntityKind.Project, Id(n),
                    new PurgeScope([new EntityRef(EntityKind.Project, Id(n))]), OperationKind.Create, "{}",
                    ValueSet<EntityRef>.Empty, null, ValueSet<ContentHash>.Empty, isStub: false);
                writer.AddChange(ChangeRow.From(change, Start, new RunningTime(TimeSpan.FromTicks(99))));
            }

            await writer.Flush(cancellationToken);
            return TransactionEnd<bool>.Committed(true, null);
        }
    }

    /// <summary>The statements sent that read the change log, since the last reset.</summary>
    private sealed class StatementCounter : DbCommandInterceptor
    {
        private readonly List<string> _sent = [];

        public IReadOnlyList<string> Sent
        {
            get
            {
                lock (_sent)
                {
                    return [.. _sent];
                }
            }
        }

        public void Reset()
        {
            lock (_sent)
            {
                _sent.Clear();
            }
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM \"Change\"", StringComparison.Ordinal))
            {
                lock (_sent)
                {
                    _sent.Add(command.CommandText);
                }
            }

            return ValueTask.FromResult(result);
        }
    }
}
