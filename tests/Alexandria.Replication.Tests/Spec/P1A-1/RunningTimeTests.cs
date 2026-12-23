using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Product;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// The running time of a site where two processes write (K-2; decision 116): the web process and the
// command-line tool, each measuring from the counter it found when it started. The second is started from a
// counter the first has not stored for an hour, so it is an hour behind. Both read one machine's clock.
//
// The race these tests stand for is of two processes; here the order is fixed by the test, because what
// matters is which of the two commits last and not how close they are. The engineer's proof: with the
// comparison under the lock removed, so that a transaction takes its own process's reading, the counter falls
// from 1:00:00 to 0:00:00 in the first and the second test and the rows of the third carry 0:00:00; with
// "goes on measuring from it" removed, the fourth stands still at 1:00:00.
public sealed class RunningTimeTests
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [SubjectFact(Subjects.RunningTime, "K-2", "116")]
    public async Task The_counter_does_not_fall_when_the_process_that_is_behind_commits_last()
    {
        await using var site = await DirectSite.Create();
        var (web, tool, administrator) = await TwoProcesses(site);

        (await web.CreateProject(administrator, "web", "Web", Cancel)).AssertCommitted();
        Assert.Equal(Hour, await Counter(site));
        (await tool.CreateProject(administrator, "tool", "Tool", Cancel)).AssertCommitted();

        Assert.Equal(Hour, await Counter(site));
    }

    [SubjectFact(Subjects.RunningTime, "K-2", "116")]
    public async Task The_counter_does_not_fall_when_the_process_that_is_behind_is_stopped()
    {
        await using var site = await DirectSite.Create();
        var (web, tool, administrator) = await TwoProcesses(site);

        (await web.CreateProject(administrator, "web", "Web", Cancel)).AssertCommitted();
        await tool.Stop(Cancel);

        Assert.Equal(Hour, await Counter(site));
    }

    [SubjectFact(Subjects.RunningTime, "K-2", "K-3", "116")]
    public async Task Every_row_the_process_that_is_behind_writes_carries_the_greater_reading()
    {
        await using var site = await DirectSite.Create();
        var (web, tool, administrator) = await TwoProcesses(site);

        (await web.CreateProject(administrator, "web", "Web", Cancel)).AssertCommitted();
        var before = (await site.Read(r => r.Changes(Cancel))).Select(c => c.Id).ToHashSet();
        var written = (await tool.WriteAuditEvent(administrator, AuditClass.Administrative, "looked", null, Cancel)).AssertCommitted();
        (await tool.CreateProject(administrator, "tool", "Tool", Cancel)).AssertCommitted();

        var changes = (await site.Read(r => r.Changes(Cancel))).Where(c => !before.Contains(c.Id)).ToList();
        Assert.True(changes.Count >= 2, $"Expected the changes of two writes, and there are {changes.Count}.");
        Assert.All(changes, c => Assert.Equal(Hour, c.StoredRunTime.Elapsed));
        var receipt = await site.Read(r => r.Receipt(ReceiptKind.AuditEvent, ReceiptKeys.Audit(written.Id), Cancel));
        Assert.Equal(Hour, receipt!.StoredRunTime.Elapsed);
    }

    [SubjectFact(Subjects.RunningTime, "K-2", "116")]
    public async Task A_process_that_has_read_a_higher_counter_goes_on_measuring_from_it()
    {
        await using var site = await DirectSite.Create();
        var (web, tool, administrator) = await TwoProcesses(site);
        (await web.CreateProject(administrator, "web", "Web", Cancel)).AssertCommitted();
        (await tool.CreateProject(administrator, "tool", "Tool", Cancel)).AssertCommitted();

        site.Clock.Advance(TimeSpan.FromMinutes(10));
        (await tool.CreateProject(administrator, "later", "Later", Cancel)).AssertCommitted();

        Assert.Equal(Hour + TimeSpan.FromMinutes(10), await Counter(site));
        var last = (await site.Read(r => r.Changes(Cancel))).MaxBy(c => c.Hlc)!;
        Assert.Equal(Hour + TimeSpan.FromMinutes(10), last.StoredRunTime.Elapsed);
    }

    // "No reading a site stores exceeds the counter it stores", whichever of the two wrote it.
    [SubjectFact(Subjects.RunningTime, "K-2", "116")]
    public async Task No_row_holds_a_reading_above_the_counter_after_any_commit_of_either()
    {
        await using var site = await DirectSite.Create();
        var (web, tool, administrator) = await TwoProcesses(site);
        for (var i = 0; i < 4; i++)
        {
            (await (i % 2 == 0 ? web : tool).WriteAuditEvent(administrator, AuditClass.Activity, "looked", null, Cancel)).AssertCommitted();
            var counter = await Counter(site);
            Assert.All(await site.Read(r => r.Changes(Cancel)), c => Assert.True(c.StoredRunTime.Elapsed <= counter, $"A reading of {c.StoredRunTime.Elapsed} above the counter's {counter}."));
            site.Clock.Advance(TimeSpan.FromMinutes(1));
        }
    }

    [SubjectFact(Subjects.RunningTime, "K-2", "116")]
    public async Task A_process_that_has_stored_nothing_for_five_minutes_stores_the_counter_when_called()
    {
        await using var site = await DirectSite.Create();
        await site.Site.Initialise(Cancel);
        var stored = await Counter(site);
        site.Clock.Advance(TimeSpan.FromMinutes(5));

        await ProductSlice.StoreRunningTime(site.Site, Cancel);

        Assert.Equal(stored + TimeSpan.FromMinutes(5), await Counter(site));
    }

    [SubjectFact(Subjects.RunningTime, "K-2", "116")]
    public async Task A_process_that_stored_something_in_the_last_five_minutes_stores_nothing_when_called()
    {
        await using var site = await DirectSite.Create();
        var administrator = (await site.Site.Initialise(Cancel)).Administrator;
        site.Clock.Advance(TimeSpan.FromMinutes(4));
        (await site.Site.CreateProject(administrator, "project", "Project", Cancel)).AssertCommitted();
        var stored = await Counter(site);
        site.Clock.Advance(TimeSpan.FromMinutes(4));

        // Eight minutes after the first store and four after the last: the interval runs from the last.
        await ProductSlice.StoreRunningTime(site.Site, Cancel);
        Assert.Equal(stored, await Counter(site));

        site.Clock.Advance(TimeSpan.FromMinutes(2));
        await ProductSlice.StoreRunningTime(site.Site, Cancel);
        Assert.Equal(stored + TimeSpan.FromMinutes(6), await Counter(site));
    }

    // What the other process has stored is not this one's: each stores at least every five minutes.
    [SubjectFact(Subjects.RunningTime, "K-2", "116")]
    public async Task Another_process_that_stored_does_not_count_for_this_one()
    {
        await using var site = await DirectSite.Create();
        var (web, tool, administrator) = await TwoProcesses(site);
        (await web.CreateProject(administrator, "web", "Web", Cancel)).AssertCommitted();
        site.Clock.Advance(TimeSpan.FromMinutes(6));
        (await tool.CreateProject(administrator, "tool", "Tool", Cancel)).AssertCommitted();
        Assert.Equal(Hour, await Counter(site));
        site.Clock.Advance(TimeSpan.FromMinutes(1));

        // The tool stored a minute ago and the web process seven minutes ago.
        await ProductSlice.StoreRunningTime(web, Cancel);

        Assert.Equal(Hour + TimeSpan.FromMinutes(7), await Counter(site));
    }

    [SubjectFact(Subjects.RunningTime, "K-2", "116")]
    public async Task An_instance_that_has_adopted_no_incarnation_stores_nothing_when_called()
    {
        var (a, b, _) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await using var restored = await a.Backup();
        using var interruption = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => restored.Site.RestoreBackup(
            new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: true), new Interrupted(interruption), interruption.Token));
        var stored = await restored.Read(r => r.Counter(Cancel));
        Assert.True(stored is { Incarnation: null }, "Setup: the restored instance was expected to have adopted no incarnation.");
        restored.Clock.Advance(Hour);

        await ProductSlice.StoreRunningTime(restored.Site, Cancel);

        Assert.Equal(stored, await restored.Read(r => r.Counter(Cancel)));
    }

    [SubjectFact(Subjects.RunningTimeHeld, "K-2", "116")]
    public async Task A_refused_write_stores_no_running_time()
    {
        await using var site = await DirectSite.Create();
        var administrator = (await site.Site.Initialise(Cancel)).Administrator;
        var stored = await Counter(site);
        site.Clock.Advance(TimeSpan.FromMinutes(3));

        var outcome = await site.Site.CreateProject(administrator, "not a key", "Name", Cancel);

        Assert.False(outcome.IsCommitted);
        Assert.Equal(stored, await Counter(site));
    }

    /// <summary>The site's web process, an hour after its start and its last store, and a tool that has just started: the tool is an hour behind.</summary>
    private static async Task<(SiteService Web, SiteService Tool, EntityRef Administrator)> TwoProcesses(DirectSite site)
    {
        var web = site.Site;
        var administrator = (await web.Initialise(Cancel)).Administrator;
        Assert.Equal(TimeSpan.Zero, await Counter(site));
        var tool = new SiteService(web.Environment, new EfSiteStore(new SiteDatabaseSettings(
            TestDatabases.OnPostgreSql ? SiteDatabaseProviders.PostgreSql : SiteDatabaseProviders.Sqlite, site.ConnectionString)));

        // The tool has read the counter as it stands before the web process stores its hour.
        site.Clock.Advance(Hour);
        await tool.Start(Cancel);
        Assert.Equal(TimeSpan.Zero, await Counter(site));
        return (web, tool, administrator);
    }

    /// <summary>A peer whose first request interrupts the restore that makes it, so that the instance stays loaded and adopts nothing.</summary>
    private sealed class Interrupted(CancellationTokenSource source) : IPeerLink
    {
        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken)
        {
            await source.CancelAsync();
            throw new OperationCanceledException(source.Token);
        }
    }

    private static async Task<TimeSpan> Counter(DirectSite site) => (await site.Read(r => r.Counter(Cancel)))!.RunTime.Elapsed;
}
