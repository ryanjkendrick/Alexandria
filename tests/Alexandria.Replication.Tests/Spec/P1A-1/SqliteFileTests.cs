using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Tests.Product;
using Alexandria.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// SQLite as a file (decision 112; data-model.md, "SQLite specifics"): the journal mode when the store opens
// the file, what belongs to every connection, and consistent reads beside a writer. The queue of writers is
// in WriterQueueTests and the checkpoint in CheckpointTests.
public sealed class SqliteFileTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // A file made by VACUUM INTO, as a backup is, does not have the write-ahead log. The store sets it once,
    // before its first read, whatever that read is.
    [SubjectTheory(Subjects.SqliteFile, "112", ProductOnly = true)]
    [InlineData("read")]
    [InlineData("consistent read")]
    [InlineData("write")]
    public async Task A_file_without_a_write_ahead_log_has_one_after_the_first_use_of_the_store(string use)
    {
        await using var site = await FileSite.Create();
        await using var copy = new SqliteFile();
        await using (var raw = await site.File.Another())
        {
            await RawDatabase.Query(raw, $"VACUUM INTO '{copy.Path.Replace("'", "''", StringComparison.Ordinal)}'");
        }

        Assert.Equal("delete", await JournalMode(copy));
        await using var store = new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, copy.Connect()));
        switch (use)
        {
            case "read":
                Assert.NotNull(await store.Read(r => r.Counter(Cancel), Cancel));
                break;
            case "consistent read":
                Assert.NotNull(await store.ReadConsistent(r => r.Counter(Cancel), Cancel));
                break;
            default:
                await store.Transactions.Run(new Work<bool>((_, counter, _) => Task.FromResult(Core.Storage.TransactionEnd<bool>.Committed(true, counter))), Cancel);
                break;
        }

        Assert.Equal("wal", await JournalMode(copy));
    }

    // The three settings belong to the connection, so they are read back on the store's own, at every statement
    // the store sends: pooled connections, taken again after another use, and new ones. A flush at every commit
    // (synchronous=FULL, which is 2) is what the driver's SQLite does unasked today, so that part fails only
    // where the product sets another, as NORMAL under the write-ahead log.
    [SubjectTheory(Subjects.SqliteFile, "I-10", "112", "122", ProductOnly = true)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Every_connection_of_the_store_deletes_securely_keeps_no_log_file_and_flushes_each_commit(bool pooling)
    {
        var observer = new ConnectionSettings();
        await using var site = await FileSite.Create(f => new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, f.Connect(pooling)) { Interceptors = [observer] });
        observer.Seen.Clear();
        for (var round = 0; round < 2; round++)
        {
            Assert.NotNull(await site.Store.Read(r => r.Counter(Cancel), Cancel));
            Assert.NotNull(await site.Store.ReadConsistent(r => r.Counter(Cancel), Cancel));
            (await site.Site.CreateProject(site.Administrator, $"project-{round}", "Project", Cancel)).AssertCommitted();
            await site.Store.FindText("nothing holds this", Cancel);
        }

        // Several at once, so that the pool has to open more than the one connection it has.
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => site.Store.Read(
            async r =>
            {
                await r.Counter(Cancel);
                await Task.Delay(TimeSpan.FromMilliseconds(100), Cancel);
                return await r.State(Cancel);
            },
            Cancel))));

        Assert.True(observer.Seen.Count > 10, $"Only {observer.Seen.Count} statements were seen.");
        Assert.All(observer.Seen, s => Assert.Equal(("1", "0", "2"), (s.SecureDelete, s.LogLimit, s.Synchronous)));
    }

    // "Consistent reads open a deferred transaction, which under the write-ahead log sees one state throughout
    // and holds off no writer." A race: the proof is the immediate transaction put back, with which the write
    // waits for the read, that waits for the write, and the test fails at its time limit.
    [SubjectFact(Subjects.SqliteFile, "112", ProductOnly = true)]
    public async Task A_consistent_read_holds_off_no_writer_and_sees_one_state_throughout()
    {
        await using var site = await FileSite.Create();
        (await site.Site.CreateProject(site.Administrator, "before", "Before", Cancel)).AssertCommitted();

        var (first, second) = await site.Store.ReadConsistent(
            async r =>
            {
                var before = (await r.Changes(Cancel)).Count;
                (await Task.Run(() => site.Site.CreateProject(site.Administrator, "during", "During", Cancel), Cancel)
                    .WaitAsync(TimeSpan.FromSeconds(20), Cancel)).AssertCommitted();
                return (before, (await r.Changes(Cancel)).Count);
            },
            Cancel);

        Assert.Equal(first, second);
        Assert.True((await site.Store.Read(r => r.Changes(Cancel), Cancel)).Count > second, "The write made beside the read is not there.");
    }

    // The other way round: a read made while a writer holds the file waits for nothing and sees what was committed.
    [SubjectFact(Subjects.SqliteFile, "112", ProductOnly = true)]
    public async Task A_consistent_read_does_not_wait_for_a_writer()
    {
        await using var site = await FileSite.Create();
        var before = (await site.Store.Read(r => r.Changes(Cancel), Cancel)).Count;
        await site.Write(async _ =>
        {
            var held = Stopwatch.StartNew();
            var seen = await Task.Run(() => site.Store.ReadConsistent(r => r.Changes(Cancel), Cancel), Cancel).WaitAsync(TimeSpan.FromSeconds(20), Cancel);
            Assert.Equal(before, seen.Count);
            Assert.True(held.Elapsed < TimeSpan.FromSeconds(3), $"The read took {held.Elapsed}, as if it waited for the lock.");
        });
    }

    private static async Task<string> JournalMode(SqliteFile file)
    {
        await using var connection = await file.Another();
        return Assert.Single(await RawDatabase.Query(connection, "PRAGMA journal_mode"));
    }

    /// <summary>Reads the three settings back on the connection of every statement the store sends.</summary>
    private sealed class ConnectionSettings : DbCommandInterceptor
    {
        public ConcurrentQueue<(string SecureDelete, string LogLimit, string Synchronous)> Seen { get; } = new();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Read(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Read(command);
            return ValueTask.FromResult(result);
        }

        private void Read(DbCommand command)
        {
            if (command.CommandText.Contains("PRAGMA", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Seen.Enqueue((Value(command, "PRAGMA secure_delete"), Value(command, "PRAGMA journal_size_limit"), Value(command, "PRAGMA synchronous")));
        }

        private static string Value(DbCommand command, string pragma)
        {
            using var read = ((SqliteConnection)command.Connection!).CreateCommand();
            read.Transaction = (SqliteTransaction?)command.Transaction;
            read.CommandText = pragma;
            return Convert.ToString(read.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture)!;
        }
    }
}
