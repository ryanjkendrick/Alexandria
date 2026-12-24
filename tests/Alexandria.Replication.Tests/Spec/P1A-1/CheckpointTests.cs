using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Text;
using Alexandria.Core;
using Alexandria.Core.Logging;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Product;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;
using Alexandria.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// The truncating checkpoint after a purge (decisions 112 and 120; question 11 of P1A-1-decisions.md), and what
// it is for: that what was purged is in no byte of the file or of its log. A connection of the test's own stays
// open beside the store in every test, as the web process's does beside the command-line tool's: the last
// connection to close would otherwise truncate the log by itself.
//
// Two of the things these tests rest on the design lists as "to be run, not judged by reading", and they are
// judged here for the first time: that secure delete reaches a row that needed overflow pages, and that a
// checkpoint returns at once beside an open reader whatever the driver's timeout.
public sealed class CheckpointTests
{
    private static readonly string Marker = "zqmarker-of-what-was-purged";

    // Many times the size of a database page, so that the row is kept in overflow pages.
    private static readonly string LongText = string.Join(' ', Enumerable.Repeat(Marker, 2_000));

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // ---- What a purge leaves ---------------------------------------------------------------------------

    [SubjectTheory(Subjects.Checkpoint, "X-5", "X-7", "X-8", "X-3", "112", ProductOnly = true)]
    [InlineData("expunge")]
    [InlineData("conversation deleted")]
    [InlineData("received from the peer")]
    [InlineData("retention")]
    public async Task What_was_purged_is_in_no_byte_of_the_file_or_its_log_and_the_log_is_truncated(string purge)
    {
        var provider = new SqliteFileProvider();
        var (a, b, administrator) = await DirectSite.CreatePair(databases: provider);
        await using var first = a;
        await using var second = b;
        var file = provider.Files[purge == "received from the peer" ? 1 : 0];
        await using var beside = await file.Another();
        await RawDatabase.Query(beside, "SELECT count(*) FROM \"Change\"");
        var project = (await a.Site.CreateProject(administrator, "project", "Project", Cancel)).AssertCommitted();
        var (page, _) = (await a.Site.CreatePage(administrator, project.Id, "Page", LongText, null, null, Cancel)).AssertCommitted();
        var conversation = (await a.Site.CreateConversation(administrator, ConversationKind.General, "Conversation", null, Cancel)).AssertCommitted();
        if (purge == "conversation deleted")
        {
            (await a.Site.Expunge(administrator, [page], "setup", Cancel)).AssertCommitted();
            (await a.Site.AddMessage(administrator, new MessageRequest(conversation.Id, MessageRole.User, LongText), Cancel)).AssertCommitted();
        }

        for (var i = 0; i < 6; i++)
        {
            (await a.Site.CreatePage(administrator, project.Id, $"Other {i}", new string('x', 60_000), null, null, Cancel)).AssertCommitted();
        }

        await b.PullFrom(a);
        await a.PullFrom(b);
        Assert.True(await Holds(file, Marker), "Setup: the text was expected in the file or its log.");
        var before = file.LogLength;
        Assert.True(before > 400_000, $"Setup: a log of some length was expected, and it has {before} bytes.");

        switch (purge)
        {
            case "conversation deleted":
                (await a.Site.DeleteConversation(administrator, conversation.Id, Cancel)).AssertCommitted();
                break;
            case "retention":
                (await a.Site.Delete(administrator, page, Cancel)).AssertCommitted();
                await b.PullFrom(a);
                a.Clock.Advance(TimeSpan.FromDays(91));
                b.Clock.Advance(TimeSpan.FromDays(91));
                await b.PullFrom(a);
                await a.PullFrom(b);
                Assert.Contains(page, (await a.Site.RunRetention(Cancel)).Purged);
                break;
            default:
                (await a.Site.Expunge(administrator, [page], "asked for", Cancel)).AssertCommitted();
                if (purge == "received from the peer")
                {
                    await b.PullFrom(a);
                }

                break;
        }

        // What the site writes after the purge, as the record of a job or of an exchange, begins a new, short log.
        await Eventually(() => Task.FromResult(file.LogLength < before / 3), () => $"The log still has {file.LogLength} bytes of {before}.");
        await Eventually(async () => !await Holds(file, Marker), () => "The purged text is still in the file or its log.");
    }

    // Two handlers report the result, those an operator reads it from (decision 123): the expunge, and the request
    // for every conversation of a principal.
    [SubjectTheory(Subjects.Checkpoint, "X-7", "X-8", "112", "120", "123", ProductOnly = true)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_handler_says_that_its_checkpoint_truncated_the_log(bool conversations)
    {
        await using var world = await World.Create();
        Assert.Equal((true, CheckpointResult.Truncated), await (conversations ? world.ExpungeConversations() : world.Expunge()));
        Assert.Equal(0, world.Site.File.LogLength);
    }

    // The result speaks for the checkpoint after the command's last transaction, which is the audit event's: one
    // that succeeds then leaves nothing of the earlier transactions either, and one that is blocked then leaves
    // what they wrote, whatever became of the tries before it (decision 121).
    [SubjectTheory(Subjects.Checkpoint, "X-4", "X-7", "X-8", "112", "120", "121", "123", ProductOnly = true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task The_result_of_a_purge_of_two_speaks_for_the_checkpoint_after_its_last_transaction(bool blockedAtFirst, bool conversations)
    {
        var commits = new Commits();
        await using var world = await World.Create(commits);
        if (blockedAtFirst)
        {
            await world.Block();
            commits.At(2, () => world.Unblock().GetAwaiter().GetResult());
        }
        else
        {
            commits.At(1, () => world.Block().GetAwaiter().GetResult());
        }

        var outcome = await (conversations ? world.ExpungeConversations() : world.Expunge(both: true));

        Assert.True(commits.Count >= 3, $"Setup: two purges and an audit event were expected to commit, and {commits.Count} transactions did.");
        Assert.Equal((true, blockedAtFirst ? CheckpointResult.Truncated : CheckpointResult.Blocked), outcome);
        Assert.Equal(blockedAtFirst, world.Site.File.LogLength == 0);
    }

    // ---- A checkpoint something stands in the way of ---------------------------------------------------

    [SubjectFact(Subjects.Checkpoint, "X-7", "112", "120", ProductOnly = true)]
    public async Task A_purge_beside_a_reader_neither_waits_nor_fails_and_the_checkpoint_is_tried_again_after_a_minute()
    {
        await using var world = await World.Create();
        await world.Block();
        var since = Stopwatch.StartNew();

        var outcome = await world.Expunge();

        // The driver's timeout is thirty seconds here: a try that waited by it would show.
        Assert.True(since.Elapsed < TimeSpan.FromSeconds(5), $"The purge took {since.Elapsed} beside a reader.");
        Assert.Equal((true, CheckpointResult.Blocked), outcome);
        var blocked = world.Site.File.LogLength;
        Assert.True(blocked > 0, "The log was truncated under a reader.");

        // The next try is a minute after, also where the reader has gone meanwhile.
        await world.Unblock();
        world.Time.Advance(TimeSpan.FromSeconds(30));
        await Task.Delay(TimeSpan.FromMilliseconds(500), Cancel);
        Assert.Equal(blocked, world.Site.File.LogLength);
        await world.AMinute();

        await Eventually(() => Task.FromResult(world.Site.File.LogLength == 0), () => $"The log still has {world.Site.File.LogLength} bytes.");
    }

    [SubjectFact(Subjects.Checkpoint, "112", ProductOnly = true)]
    public async Task It_is_tried_every_minute_for_as_long_as_it_is_blocked_and_each_try_holds_off_no_writer()
    {
        await using var world = await World.Create();
        await world.Block();
        await world.Expunge();
        for (var minute = 0; minute < 5; minute++)
        {
            world.Time.Advance(TimeSpan.FromMinutes(1));
            var since = Stopwatch.StartNew();
            Assert.True(await world.Site.Write(_ => Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(60), Cancel));
            Assert.True(since.Elapsed < TimeSpan.FromSeconds(3), $"A write beside a try took {since.Elapsed}.");
            await Task.Delay(TimeSpan.FromMilliseconds(50), Cancel);
            Assert.True(world.Site.File.LogLength > 0, "The log was truncated under a reader.");
        }

        await world.Unblock();
        await world.AMinute();
        await Eventually(() => Task.FromResult(world.Site.File.LogLength == 0), () => $"The log still has {world.Site.File.LogLength} bytes.");
    }

    // "That also covers a purge made by the CLI beside a running site": the site made none itself.
    [SubjectFact(Subjects.Checkpoint, "112", ProductOnly = true)]
    public async Task A_log_another_process_left_is_truncated_by_the_running_site_within_a_minute()
    {
        await using var world = await World.Create();
        await world.AMinute();
        await Eventually(() => Task.FromResult(world.Site.File.LogLength == 0), () => $"Setup: the log still has {world.Site.File.LogLength} bytes.");
        await WriteFrom(world.Beside);
        Assert.True(world.Site.File.LogLength > 0, "Setup: the other process was expected to leave a log.");

        await world.AMinute();

        await Eventually(() => Task.FromResult(world.Site.File.LogLength == 0), () => $"The log still has {world.Site.File.LogLength} bytes.");
    }

    // Decisions 120 and 121: an event of the product log, once when an hour has passed since the first try that was
    // blocked since the last checkpoint that succeeded, and not again until one has succeeded. The first purge is
    // tried, and blocked, at once; what the other process writes is tried at the next minute. The event is the
    // engine's to name; it is known here by being of a severity that asks for someone's attention, which nothing
    // else in these tests is. The alert itself is waited for, so that a slow machine makes the test slower only.
    [SubjectFact(Subjects.Checkpoint, "112", "120", ProductOnly = true)]
    public async Task An_hour_blocked_raises_one_alert_and_another_only_after_a_checkpoint_has_succeeded()
    {
        await using var world = await World.Create();
        await world.Block();
        await world.Expunge();
        await world.Minutes(59);
        Assert.Empty(world.Log.Alerts);

        await world.UntilAlerts(world.Log, 1);
        await world.Minutes(75);
        Assert.Single(world.Log.Alerts);

        await world.Unblock();
        await world.AMinute();
        await Eventually(() => Task.FromResult(world.Site.File.LogLength == 0), () => $"The log still has {world.Site.File.LogLength} bytes.");

        // Half an hour with nothing to truncate is no part of the next hour.
        await world.Minutes(30);
        await world.Block();
        await WriteFrom(world.Beside);
        await world.Minutes(60);
        Assert.Single(world.Log.Alerts);
        await world.UntilAlerts(world.Log, 2);
        Assert.Single(world.Log.Alerts.Distinct());
    }

    // Decision 123: each process counts the hour for itself, from its own first blocked try, and knows nothing of
    // another's. The second opens the file half an hour after the first was blocked, and is blocked at the opening.
    [SubjectFact(Subjects.Checkpoint, "112", "120", "123", ProductOnly = true)]
    public async Task A_process_that_opens_the_file_later_counts_an_hour_of_its_own()
    {
        await using var world = await World.Create();
        await world.Block();
        await world.Expunge();
        await world.Minutes(30);
        var log = new RecordingLog();
        await using var second = ProductSlice.OpenStore(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, world.Site.File.Connect()) { Log = log }, world.Time);
        Assert.NotNull(await second.Read(r => r.Counter(Cancel), Cancel));

        await world.Minutes(29);
        Assert.Empty(world.Log.Alerts);
        await world.UntilAlerts(world.Log, 1);
        Assert.Empty(log.Alerts);

        await world.Minutes(25);
        Assert.Empty(log.Alerts);
        await world.UntilAlerts(log, 1, within: 8);
        Assert.Single(world.Log.Alerts);
    }

    // ---- When the store opens the file -----------------------------------------------------------------

    // A crash between a purge and its checkpoint leaves the log: here its files are copied as they lie while
    // the site still has them open. The store's first read finds the log, whatever that read is for.
    [SubjectFact(Subjects.Checkpoint, "X-5", "112", ProductOnly = true)]
    public async Task One_runs_when_a_process_opens_the_file_and_none_for_each_connection_after_that()
    {
        await using var site = await FileSite.Create();
        await using var crashed = new SqliteFile();
        File.WriteAllBytes(crashed.Path, []);
        var files = await site.File.Bytes();
        Assert.True(files is [_, { Length: > 0 }], "Setup: a file and a log that is not empty were expected.");
        File.WriteAllBytes(crashed.Path, files[0]);
        File.WriteAllBytes(crashed.Log, files[1]);
        await using var beside = await crashed.Another();
        await RawDatabase.Query(beside, "SELECT count(*) FROM \"Change\"");
        Assert.True(crashed.LogLength > 0, "Setup: the test's own connection was not expected to touch the log.");

        await using var store = ProductSlice.OpenStore(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, crashed.Connect(pooling: false)), new ManualTime());
        Assert.NotNull(await store.Read(r => r.Counter(Cancel), Cancel));
        await Eventually(() => Task.FromResult(crashed.LogLength == 0), () => $"The log still has {crashed.LogLength} bytes.");

        await WriteFrom(beside);
        var left = crashed.LogLength;
        Assert.True(left > 0, "Setup: the other process was expected to leave a log.");
        for (var i = 0; i < 3; i++)
        {
            Assert.NotNull(await store.Read(r => r.Counter(Cancel), Cancel));
        }

        await Task.Delay(TimeSpan.FromMilliseconds(300), Cancel);
        Assert.Equal(left, crashed.LogLength);
    }

    // ---- Where there is no such log --------------------------------------------------------------------

    // On the run's own provider: in memory, or on PostgreSQL in a run on it. That no statement of a checkpoint is
    // sent is not looked for: SQLite's is a pragma that a memory database answers harmlessly, and nobody would see
    // it. What would be seen is a command that says it truncated a log there is none of, or could not.
    [SubjectFact(Subjects.Checkpoint, "112", "123", ProductOnly = true)]
    public async Task In_memory_and_on_PostgreSQL_the_result_is_not_applicable_and_no_alert_is_raised()
    {
        await using var database = await TestDatabases.Provider.Create();
        var log = new RecordingLog();
        var time = new ManualTime();
        var settings = ProductSite.SettingsOf(database, checkWriterOrder: false);
        await using var store = ProductSlice.OpenStore(settings with { Log = log }, time);
        await store.CreateSchema(Cancel);
        var site = FileSite.Service(store);
        var administrator = (await site.Initialise(Cancel)).Administrator;
        var project = (await site.CreateProject(administrator, "project", "Project", Cancel)).AssertCommitted();
        var (page, _) = (await site.CreatePage(administrator, project.Id, "Page", Marker, null, null, Cancel)).AssertCommitted();

        (await site.CreateConversation(administrator, ConversationKind.General, "Conversation", null, Cancel)).AssertCommitted();
        Assert.Equal((true, CheckpointResult.NotApplicable), await ProductSlice.Expunge(site, administrator, [page], "asked for", Cancel));
        Assert.Equal(
            (true, CheckpointResult.NotApplicable),
            await ProductSlice.ExpungeConversationsOf(site, administrator, new ConversationRequest(administrator.Id), "asked for", Cancel));
        for (var minute = 0; minute < 125; minute++)
        {
            time.Advance(TimeSpan.FromMinutes(1));
            await Task.Yield();
        }

        await Task.Delay(TimeSpan.FromMilliseconds(200), Cancel);
        Assert.Empty(log.Alerts);
    }

    private static async Task<bool> Holds(SqliteFile file, string text) =>
        (await file.Bytes()).Any(b => b.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0);

    /// <summary>
    /// A write by another process, which leaves its pages in the log: to a table of the test's own, since a row
    /// updated to the bytes it has is not written at all.
    /// </summary>
    private static async Task WriteFrom(SqliteConnection other)
    {
        await RawDatabase.Query(other, "CREATE TABLE IF NOT EXISTS \"OfTheTest\" (\"N\" INTEGER)");
        await RawDatabase.Query(other, "INSERT INTO \"OfTheTest\" VALUES (1)");
    }

    // The checkpoint runs after the commit and nothing waits for it, so its effect is looked for, not timed.
    private static async Task Eventually(Func<Task<bool>> holds, Func<string> otherwise)
    {
        var since = Stopwatch.StartNew();
        while (!await holds())
        {
            Assert.True(since.Elapsed < TimeSpan.FromSeconds(10), otherwise());
            await Task.Delay(TimeSpan.FromMilliseconds(50), Cancel);
        }
    }

    /// <summary>A site on a file with a page to expunge, on a clock the test moves, and another process beside it that can hold a reader open.</summary>
    private sealed class World(FileSite site, ManualTime time, RecordingLog log, SqliteConnection beside, SqliteConnection reader, EntityRef[] pages) : IAsyncDisposable
    {
        public FileSite Site => site;

        public ManualTime Time => time;

        public RecordingLog Log => log;

        public SqliteConnection Beside => beside;

        public static async Task<World> Create(Commits? commits = null)
        {
            var time = new ManualTime();
            var log = new RecordingLog();
            var site = await FileSite.Create(f => new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, f.Connect(defaultTimeout: 30)) { Log = log, Interceptors = commits is null ? [] : [commits] }, time);
            var project = (await site.Site.CreateProject(site.Administrator, "project", "Project", Cancel)).AssertCommitted();
            var (page, _) = (await site.Site.CreatePage(site.Administrator, project.Id, "Page", LongText, null, null, Cancel)).AssertCommitted();
            var (other, _) = (await site.Site.CreatePage(site.Administrator, project.Id, "Other", LongText, null, null, Cancel)).AssertCommitted();
            for (var i = 0; i < 2; i++)
            {
                var conversation = (await site.Site.CreateConversation(site.Administrator, ConversationKind.General, "Conversation", null, Cancel)).AssertCommitted();
                (await site.Site.AddMessage(site.Administrator, new MessageRequest(conversation.Id, MessageRole.User, LongText), Cancel)).AssertCommitted();
            }

            commits?.Begin();
            return new World(site, time, log, await site.File.Another(), await site.File.Another(), [page, other]);
        }

        public Task<(bool Committed, CheckpointResult Checkpoint)> Expunge(bool both = false) =>
            ProductSlice.Expunge(site.Site, site.Administrator, both ? pages : pages[..1], "asked for", Cancel);

        /// <summary>The request for every conversation of the administrator, who has two (X-8).</summary>
        public Task<(bool Committed, CheckpointResult Checkpoint)> ExpungeConversations() =>
            ProductSlice.ExpungeConversationsOf(site.Site, site.Administrator, new ConversationRequest(site.Administrator.Id), "asked for", Cancel);

        /// <summary>Opens a read transaction on the state the file has now, which no checkpoint may truncate the log under.</summary>
        public async Task Block()
        {
            await RawDatabase.Query(reader, "BEGIN");
            await RawDatabase.Query(reader, "SELECT count(*) FROM \"Change\"");
        }

        public Task Unblock() => RawDatabase.Query(reader, "ROLLBACK");

        public Task AMinute() => Minutes(1);

        /// <summary>Lets minutes pass one by one, each with time for a try to end and to wait for the next.</summary>
        public async Task Minutes(int count)
        {
            for (var minute = 0; minute < count; minute++)
            {
                time.Advance(TimeSpan.FromMinutes(1));
                await Task.Delay(TimeSpan.FromMilliseconds(40), Cancel);
            }
        }

        /// <summary>Lets minutes pass until the log has that many alerts, waiting for it within each, and fails where it has more or takes more minutes than given.</summary>
        public async Task UntilAlerts(RecordingLog of, int count, int within = 4)
        {
            for (var minute = 0; minute < within && of.Alerts.Count < count; minute++)
            {
                time.Advance(TimeSpan.FromMinutes(1));
                var since = Stopwatch.StartNew();
                while (of.Alerts.Count < count && since.Elapsed < TimeSpan.FromSeconds(2))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(20), Cancel);
                }
            }

            Assert.Equal(count, of.Alerts.Count);
        }

        public async ValueTask DisposeAsync()
        {
            await reader.DisposeAsync();
            await beside.DisposeAsync();
            await site.DisposeAsync();
        }
    }

    /// <summary>Does something as a transaction of the store has committed, before the store goes on.</summary>
    private sealed class Commits : DbTransactionInterceptor
    {
        private readonly Dictionary<int, Action> _at = [];
        private bool _counting;

        public int Count { get; private set; }

        public void Begin() => _counting = true;

        public void At(int nth, Action action) => _at[nth] = action;

        public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) => Committed();

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            Committed();
            return Task.CompletedTask;
        }

        private void Committed()
        {
            if (_counting && _at.TryGetValue(++Count, out var action))
            {
                action();
            }
        }
    }

    private sealed class RecordingLog : IProductLog
    {
        private readonly ConcurrentQueue<ProductEvent> _written = new();

        public IReadOnlyList<ProductEvent> Alerts => [.. _written.Where(e => e.Severity >= EventSeverity.Warning)];

        public void Write(ProductEvent what, params LogValue[] values)
        {
            what.Render(values);
            _written.Enqueue(what);
        }
    }
}
