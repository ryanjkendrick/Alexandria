using System.Data.Common;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static Alexandria.Infrastructure.Tests.AllocatorKit;

namespace Alexandria.Infrastructure.Tests;

// The lowest change of a stream that waits for one of the reasons given, which every transaction that touched the
// stream's buffer asks for the applied watermark (D-5). The database finds it: the buffer of the stream, which may be
// long, is not read into memory to do so.
public sealed class LowestBufferedTests
{
    private static readonly OriginStream s_stream = new(Site, Incarnation);

    [Fact]
    public async Task It_is_the_lowest_of_the_stream_that_waits_for_one_of_the_reasons_and_none_where_there_is_none()
    {
        var statements = new Statements(answer: true);
        await using var database = await Database.Open(SequenceMechanism.RowLock, interceptors: [statements]);
        var other = new OriginStream(Site, new IncarnationId(Guid.Parse("0b000000-0000-0000-0000-000000000002")));

        // 9 and 10 are in the order of numbers and not in that of their digits.
        await database.Store.Transactions.Run(
            new Write(
            [
                (s_stream, 10, BufferReason.ClockSkew), (s_stream, 9, BufferReason.UnknownOperation), (s_stream, 2, BufferReason.AwaitingGeneration),
                (other, 1, BufferReason.ClockSkew), (other, 3, BufferReason.MissingDependencies),
            ]),
            TestContext.Current.CancellationToken);

        Assert.Equal(new Sequence(9), await Lowest(database.Store, BufferReason.ClockSkew, BufferReason.UnknownOperation, BufferReason.MissingDependencies));
        Assert.Equal(new Sequence(10), await Lowest(database.Store, BufferReason.ClockSkew));
        Assert.Equal(new Sequence(2), await Lowest(database.Store, BufferReason.AwaitingGeneration, BufferReason.ClockSkew));
        Assert.Null(await Lowest(database.Store, BufferReason.MissingDependencies));
        Assert.Equal(4, statements.Sent.Count);
        Assert.All(statements.Sent, AssertAsksForOneRow);
    }

    // What the provider for PostgreSQL makes of the question, seen without a server: nothing is connected to, and the
    // statement is stopped as it is sent.
    [Fact]
    public async Task On_PostgreSQL_the_database_is_asked_for_one_row_too()
    {
        var statements = new Statements(answer: false);
        await using var store = new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.PostgreSql, "Host=unused.invalid")
        {
            Interceptors = [new ConnectsToNothing(), statements],
        });

        await Assert.ThrowsAnyAsync<Exception>(() => Lowest(store, BufferReason.ClockSkew, BufferReason.UnknownOperation));

        AssertAsksForOneRow(Assert.Single(statements.Sent));
    }

    private static void AssertAsksForOneRow(string sql)
    {
        TestContext.Current.TestOutputHelper?.WriteLine(sql);
        Assert.Contains("\"Reason\"", sql[sql.IndexOf("WHERE", StringComparison.Ordinal)..], StringComparison.Ordinal);
        Assert.Contains("ORDER BY b.\"Sequence\"", sql.Replace("\"b\"", "b", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("LIMIT 1", sql, StringComparison.Ordinal);
    }

    private static Task<Sequence?> Lowest(EfSiteStore store, params BufferReason[] reasons) =>
        store.Read(r => r.LowestBuffered(s_stream, reasons, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);

    private sealed class Write(IReadOnlyList<(OriginStream Stream, long Sequence, BufferReason Reason)> entries) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var number = 0;
            foreach (var (stream, sequence, reason) in entries)
            {
                await writer.Put(
                    new BufferedChangeRow
                    {
                        ChangeId = new ChangeId(Id(++number).Value),
                        OriginSite = stream.Site,
                        OriginIncarnation = stream.Incarnation,
                        Sequence = new Sequence(sequence),
                        Reason = reason,
                        MissingDependencies = ValueSet<EntityRef>.Empty,
                        ReceivedAt = Start,
                        BufferedRunTime = RunningTime.Zero,
                    },
                    cancellationToken);
            }

            await writer.Flush(cancellationToken);
            return TransactionEnd<bool>.Committed(true, null);
        }
    }

    /// <summary>The statements that ask the buffer for a sequence; where they are not answered, each is stopped as it is sent.</summary>
    private sealed class Statements(bool answer) : DbCommandInterceptor
    {
        public List<string> Sent { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("SELECT b.\"Sequence\"", StringComparison.Ordinal)
                || command.CommandText.StartsWith("SELECT \"b\".\"Sequence\"", StringComparison.Ordinal))
            {
                Sent.Add(command.CommandText);
            }

            return answer ? ValueTask.FromResult(result) : throw new InvalidOperationException("The statement is not sent.");
        }
    }

    private sealed class ConnectsToNothing : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(InterceptionResult.Suppress());
    }
}
