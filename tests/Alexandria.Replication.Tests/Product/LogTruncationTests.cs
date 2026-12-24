using Alexandria.Core.Logging;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Tests.Spec.P1A_1;
using Microsoft.Data.Sqlite;

namespace Alexandria.Replication.Tests.Product;

/// <summary>What the truncation of a file's log does where it is asked of a store that has read nothing, and where its warning cannot be written (decision 112).</summary>
public sealed class LogTruncationTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // The first warning comes from the minute's timer, which would end the process with it; the later ones from
    // the truncation after a purge, whose failure the next one, and the store's end, would have awaited.
    [Fact]
    public async Task A_warning_that_cannot_be_written_fails_neither_the_timer_nor_a_purge_nor_the_end_of_the_store()
    {
        var time = new ManualTime();
        var log = new Refusing();
        await using var file = new SqliteFile();
        var store = new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, file.Connect()) { Log = log }, time);
        await store.CreateSchema(Cancel);
        var site = FileSite.Service(store);
        var administrator = (await site.Initialise(Cancel)).Administrator;
        var project = (await site.CreateProject(administrator, "project", "Project", Cancel)).AssertCommitted();
        var (first, _) = (await site.CreatePage(administrator, project.Id, "First", "Text", null, null, Cancel)).AssertCommitted();
        var (second, _) = (await site.CreatePage(administrator, project.Id, "Second", "Text", null, null, Cancel)).AssertCommitted();
        await using var reader = await file.Another();
        await RawDatabase.Query(reader, "BEGIN");
        await RawDatabase.Query(reader, "SELECT count(*) FROM \"Change\"");

        for (var minute = 0; minute < 62; minute++)
        {
            time.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.True(log.Refused >= 1, "Setup: an hour blocked was expected to warn.");
        var before = log.Refused;
        var purged = await site.Expunge(administrator, [first], "asked for", Cancel);
        purged.AssertCommitted();
        Assert.Equal(LogTruncation.Blocked, purged.LogTruncation);
        Assert.True(log.Refused > before, "Setup: the truncation after the purge was expected to warn, since no warning has been written.");

        await RawDatabase.Query(reader, "ROLLBACK");
        purged = await site.Expunge(administrator, [second], "asked for", Cancel);
        purged.AssertCommitted();
        Assert.Equal(LogTruncation.Truncated, purged.LogTruncation);
        Assert.Equal(0, file.LogLength);
        await store.DisposeAsync().AsTask().WaitAsync(Limit, Cancel);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_store_that_has_opened_no_connection_looks_at_the_file_before_it_answers(bool blocked)
    {
        await using var site = await FileSite.Create();
        await using var reader = await site.File.Another();
        await RawDatabase.Query(reader, "SELECT count(*) FROM \"Change\"");
        if (blocked)
        {
            await RawDatabase.Query(reader, "BEGIN");
            await RawDatabase.Query(reader, "SELECT count(*) FROM \"Change\"");
        }

        Assert.True(site.File.LogLength > 0, "Setup: a log was expected.");
        await using var store = new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, site.File.Connect()));

        Assert.Equal(blocked ? LogTruncation.Blocked : LogTruncation.Truncated, await store.TruncateLog(Cancel));

        Assert.Equal(blocked, site.File.LogLength > 0);
    }

    [Fact]
    public async Task Where_there_is_no_file_none_is_made_and_nothing_is_said_to_be_truncated()
    {
        var directory = Directory.CreateTempSubdirectory("alexandria-truncation-");
        try
        {
            var path = Path.Combine(directory.FullName, "site.db");
            await using var store = new EfSiteStore(new SiteDatabaseSettings(
                SiteDatabaseProviders.Sqlite, new SqliteConnectionStringBuilder { DataSource = path }.ToString()));

            Assert.Equal(LogTruncation.Blocked, await store.TruncateLog(Cancel));

            Assert.Empty(directory.GetFiles());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>A sink that can write nothing.</summary>
    private sealed class Refusing : IProductLog
    {
        private int _refused;

        public int Refused => Volatile.Read(ref _refused);

        public void Write(ProductEvent what, params LogValue[] values)
        {
            Interlocked.Increment(ref _refused);
            throw new IOException("The disk of the log is full.");
        }
    }
}
