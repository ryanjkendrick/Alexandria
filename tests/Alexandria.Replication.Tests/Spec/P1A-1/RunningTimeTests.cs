using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Product;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;
using Alexandria.Testing;
using AuditClass = Alexandria.Core.Storage.AuditClass;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// The running time of a site where two processes write (K-2; decision 116): the web process and the
// command-line tool, each measuring from the counter it found when it started. The second is started from a
// counter the first has not stored for an hour, so it is an hour behind. Both read one machine's clock.
//
// The race these tests stand for is of two processes; here the order is fixed by the test, because what
// matters is which of the two commits last and not how close they are. The engineer's proof: with the
// comparison under the lock removed, so that a transaction takes its own process's reading, the counter falls
// from 1:00:00 to 0:00:00 in the first and the second test and the rows of the third and the pull carry 0:00:00;
// with "goes on measuring from it" removed, the one that goes on stands still at 1:00:00. To see the pull fail
// alone, correct only the readings of local writes: what the receiver stores then carries 0:00:00.
//
// The contract's world has one process to an instance, so it cannot ask what two do to one database; what one
// process does it can, and those tests go through it.
public sealed class RunningTimeTests
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [SubjectFact(Subjects.RunningTime, "K-2", "116", ProductOnly = true)]
    public async Task The_counter_does_not_fall_when_the_process_that_is_behind_commits_last()
    {
        await using var site = await DirectSite.Create();
        var (web, tool, administrator) = await TwoProcesses(site);

        (await web.CreateProject(administrator, "web", "Web", Cancel)).AssertCommitted();
        Assert.Equal(Hour, await Counter(site));
        (await tool.CreateProject(administrator, "tool", "Tool", Cancel)).AssertCommitted();

        Assert.Equal(Hour, await Counter(site));
    }

    [SubjectFact(Subjects.RunningTime, "K-2", "116", ProductOnly = true)]
    public async Task The_counter_does_not_fall_when_the_process_that_is_behind_is_stopped()
    {
        await using var site = await DirectSite.Create();
        var (web, tool, administrator) = await TwoProcesses(site);

        (await web.CreateProject(administrator, "web", "Web", Cancel)).AssertCommitted();
        await tool.Stop(Cancel);

        Assert.Equal(Hour, await Counter(site));
    }

    [SubjectFact(Subjects.RunningTime, "K-2", "K-3", "116", ProductOnly = true)]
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

    // The rule is of every reading a transaction takes, not of local writes: what the receiver stores of a page, a
    // delete, an audit event, a generation and a change that waits, and the peer's last success. One too low makes
    // a row look older than it is, and it is removed before K-2 allows it.
    [SubjectFact(Subjects.RunningTime, "K-2", "K-3", "G-7", "116", ProductOnly = true)]
    public async Task Every_row_the_process_that_is_behind_receives_carries_the_greater_reading()
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        var project = (await a.Site.CreateProject(administrator, "project", "Project", Cancel)).AssertCommitted();
        var (deleted, _) = (await a.Site.CreatePage(administrator, project.Id, "Deleted", "Text", null, null, Cancel)).AssertCommitted();
        await b.PullFrom(a);
        var (page, revision) = (await a.Site.CreatePage(administrator, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var delete = Assert.Single((await a.Site.Delete(administrator, deleted, Cancel)).Changes);
        var written = (await a.Site.WriteAuditEvent(administrator, AuditClass.Activity, "looked", null, Cancel)).AssertCommitted();
        var configuration = (await a.Site.CreateChunkingConfiguration(administrator, new ChunkingSettingsRequest("words", 100, 120, 10), Cancel)).AssertCommitted();
        var generation = (await ProductSlice.PublishGeneration(a.Site, administrator, revision, page, configuration.Id, ["one"], Cancel)).AssertCommitted().Generation;
        var waiting = Assert.Single((await a.Site.CreateLabel(administrator, "Label", Cancel)).Changes);

        // An hour after the web process of B stored the counter last, the tool starts from it, and the web process stores.
        var tool = Tool(b);
        var expected = await Counter(b) + Hour;
        b.Clock.Advance(Hour);
        await tool.Start(Cancel);
        (await b.Site.CreateProject(administrator, "web", "Web", Cancel)).AssertCommitted();
        Assert.Equal(expected, await Counter(b));
        var before = (await b.Read(r => r.Changes(Cancel))).Select(c => c.Id).ToHashSet();

        // The label's change names a page that is nowhere, and so waits for it.
        var absent = new EntityRef(EntityKind.Page, new EntityId(Guid.Parse("01900000-0000-7000-8000-0000000d0001")));
        var link = new Rewriting(new DirectLink(a.Site, DirectSite.SiteB), c => c.Id == waiting.Id ? c with { Dependencies = new ValueSet<EntityRef>([.. c.Dependencies, absent]) } : c);
        Assert.Equal(ExchangeOutcome.Completed, (await tool.Pull(DirectSite.SiteA, link, Cancel)).Outcome);

        var received = (await b.Read(r => r.Changes(Cancel))).Where(c => !before.Contains(c.Id)).ToList();
        Assert.Superset(new HashSet<EntityId> { page.Id, deleted.Id, written.Id, generation.Id }, received.Select(c => c.EntityId).ToHashSet());
        Assert.All(received, c => Assert.Equal((c.EntityType, expected), (c.EntityType, c.StoredRunTime.Elapsed)));
        var ofDelete = await b.Read(r => r.Receipt(ReceiptKind.DeleteRecord, ReceiptKeys.Delete(deleted, delete.Coordinates), Cancel));
        var ofEvent = await b.Read(r => r.Receipt(ReceiptKind.AuditEvent, ReceiptKeys.Audit(written.Id), Cancel));
        Assert.Equal((expected, expected), (ofDelete!.StoredRunTime.Elapsed, ofEvent!.StoredRunTime.Elapsed));
        var buffered = Assert.Single(await b.Read(r => r.Buffer(Cancel)));
        Assert.Equal((waiting.Id, expected), (buffered.ChangeId, buffered.BufferedRunTime.Elapsed));
        Assert.Equal(expected, (await b.Read(r => r.GenerationStore(generation.Id, Cancel)))!.HeldSinceRunTime.Elapsed);
        Assert.Equal(expected, Assert.Single(await b.Read(r => r.Peers(Cancel))).LastSuccessRunTime?.Elapsed);
        Assert.Equal(expected, await Counter(b));
    }

    // A site-local write is a write transaction of the site as any other (decision 116).
    [SubjectFact(Subjects.RunningTime, "K-2", "110", "116", ProductOnly = true)]
    public async Task A_site_local_write_of_the_process_that_is_behind_stores_the_greater_reading()
    {
        await using var site = await DirectSite.Create();
        var (web, tool, administrator) = await TwoProcesses(site);
        (await web.CreateProject(administrator, "web", "Web", Cancel)).AssertCommitted();
        IndexEvent[] one = [new IndexEvent("CurrentChanged", new EntityRef(EntityKind.Page, administrator.Id))];

        await ProductSlice.AppendIndexEvents(tool, one, commit: true, Cancel);
        Assert.Equal(Hour, await Counter(site));

        site.Clock.Advance(TimeSpan.FromMinutes(1));
        await ProductSlice.AppendIndexEvents(tool, one, commit: true, Cancel);
        Assert.Equal(Hour + TimeSpan.FromMinutes(1), await Counter(site));
    }

    [SubjectFact(Subjects.RunningTime, "K-2", "116", ProductOnly = true)]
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
    [SubjectFact(Subjects.RunningTime, "K-2", "116", ProductOnly = true)]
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

    // What the other process has stored is not this one's: each stores at least every five minutes.
    [SubjectFact(Subjects.RunningTime, "K-2", "116", ProductOnly = true)]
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

    // ---- One process, through the contract -------------------------------------------------------------

    // The interval runs from the last store, which is the write's, four minutes after the site's own start; at
    // five minutes exactly the store is due (decision 120).
    [SubjectTheory(Subjects.RunningTime, "K-2", "116", "120")]
    [InlineData(4, false)]
    [InlineData(5, true)]
    [InlineData(6, true)]
    public async Task The_counter_is_stored_at_the_interval_where_nothing_was_stored_for_five_minutes(int minutes, bool due)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Elapse(TimeSpan.FromMinutes(4));
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "project", "Project"));
        var stored = await Reading(w, w.A);
        await w.Elapse(TimeSpan.FromMinutes(minutes));

        await w.Act(new StoreRunningTime(w.A));

        Assert.Equal(due ? stored + TimeSpan.FromMinutes(minutes) : stored, await Stored(w, w.A));
    }

    // The seed's adoption is refused, since nothing corroborates the clock (T-5), so the instance has adopted no
    // incarnation.
    [SubjectFact(Subjects.RunningTime, "K-2", "T-5", "116")]
    public async Task An_instance_that_has_adopted_no_incarnation_stores_nothing_at_the_interval()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with
        {
            Sites = new ValueList<SiteSpec>([new SiteSpec("A"), new SiteSpec("B") { OperatingSystemSynchronised = false }]),
        });
        var export = await w.ExportSeed(w.A);
        await w.Elapse(TimeSpan.FromHours(2));
        await w.Cut(w.A, w.B);
        var seeded = await w.Act(new SeedSite(export, w.B) { StopBeforeReplay = true });
        Assert.True(seeded.Incarnation is null, "Setup: the adoption was expected to be refused.");
        var stored = await Reading(w, seeded.Instance);
        await w.Elapse(Hour);
        Assert.Equal(stored + Hour, await Reading(w, seeded.Instance));

        await w.Act(new StoreRunningTime(seeded.Instance));

        Assert.Equal(stored, await Stored(w, seeded.Instance));
    }

    [SubjectFact(Subjects.RunningTimeHeld, "K-2", "116")]
    public async Task A_refused_write_stores_no_running_time()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "project", "Project"));
        var stored = await Reading(w, w.A);
        await w.Elapse(TimeSpan.FromMinutes(3));

        Assert.False((await w.Act(new CreateProject(w.A, w.Admin, "not a key", "Name"))).IsCommitted);

        Assert.Equal(stored, await Stored(w, w.A));
    }

    private static async Task<TimeSpan> Reading(SpecWorld w, SiteRef instance) => (await w.Replication(instance)).Clocks.RunningTime.Elapsed;

    /// <summary>The counter as the instance last stored it, which a restore of its backup starts from.</summary>
    private static async Task<TimeSpan> Stored(SpecWorld w, SiteRef instance)
    {
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(instance)) { StopBeforeReplay = true });
        return await Reading(w, restored.Instance);
    }

    /// <summary>The site's web process, an hour after its start and its last store, and a tool that has just started: the tool is an hour behind.</summary>
    private static async Task<(SiteService Web, SiteService Tool, EntityRef Administrator)> TwoProcesses(DirectSite site)
    {
        var web = site.Site;
        var administrator = (await web.Initialise(Cancel)).Administrator;
        Assert.Equal(TimeSpan.Zero, await Counter(site));
        var tool = Tool(site);

        // The tool has read the counter as it stands before the web process stores its hour.
        site.Clock.Advance(Hour);
        await tool.Start(Cancel);
        Assert.Equal(TimeSpan.Zero, await Counter(site));
        return (web, tool, administrator);
    }

    /// <summary>A second process of the site: a service and a store of its own on the site's database.</summary>
    private static SiteService Tool(DirectSite site) => new(site.Site.Environment, new EfSiteStore(new SiteDatabaseSettings(
        TestDatabases.OnPostgreSql ? SiteDatabaseProviders.PostgreSql : SiteDatabaseProviders.Sqlite, site.ConnectionString)));

    /// <summary>A link whose answers of changes have each change rewritten as the test says.</summary>
    private sealed class Rewriting(IPeerLink inner, Func<WireChange, WireChange> rewrite) : IPeerLink
    {
        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) =>
            await inner.Send(request, cancellationToken) is not { } answer ? null
                : ReplicationMessage.FromBytes(answer) is ChangesAnswer changes ? (changes with { Changes = [.. changes.Changes.Select(rewrite)] }).ToBytes()
                : answer;
    }

    private static async Task<TimeSpan> Counter(DirectSite site) => (await site.Read(r => r.Counter(Cancel)))!.RunTime.Elapsed;
}
