using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// The retention purge (X-3) beyond the specification tests: an instance opened isolated is never
// current, whatever its backup's last pull; orphaned content is never purged by retention; the
// conditions are read under the exclusion, so a local restore raced against the job either keeps
// the page or is refused as purged; and the chunks of a deleted page's current revision, which
// collection keeps while the page is held, go with the page's retention purge (decision 44, X-5).
public sealed class RetentionPurgeTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // X-3 (pins that a site opened isolated is never current): A is backed up right after a fresh
    // settle, its delete acknowledged and aged, and restored isolated at once. The backup's pull
    // from B is within the window on both clocks, its heads covered and nothing buffered; still B is
    // not current at the isolated instance, which purges nothing.
    [Fact]
    public async Task An_instance_restored_isolated_purges_nothing_though_its_backups_last_pull_is_within_the_window()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        AssertSetup((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent, "B to be current at A when the backup is taken");
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup));
        AssertSetup(restored.Step == RestoreStep.OpenIsolated, "the restore to open isolated");
        var a2 = restored.Instance;
        Assert.False((await w.Replication(a2)).PeerOf(siteB)?.IsCurrent ?? false, "X-3: no peer is current at an instance opened isolated.");
        Assert.Empty((await w.RunJob(a2, SiteJob.Retention)).PurgesIssued);
        Assert.False((await w.Registers(a2)).PurgeSet.ContainsKey(page.Id));
    }

    // X-3 and K-2 (pins that freshness is read on both clocks): p deleted, acknowledged and aged,
    // the last pull from B fresh. Then A is switched off for a day, so that its running time since
    // that pull is nothing and its wall clock a day; or ten minutes pass and A's wall clock is set
    // back nine, so that its wall clock says a minute and its running time ten. Either way B is not
    // current and nothing is purged, until A pulls from B again.
    [Theory]
    [InlineData("switched off")]
    [InlineData("wall clock set back")]
    public async Task A_pull_stale_on_either_clock_does_not_make_the_peer_current(string how)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        if (how == "switched off")
        {
            await w.StopInstance(w.A);
            await w.Elapse(TimeSpan.FromDays(1));
            await w.StartInstance(w.A);
        }
        else
        {
            await w.Elapse(TimeSpan.FromMinutes(10));
            await w.Clock(w.A, new ClockStep.JumpWallClock(-TimeSpan.FromMinutes(9)));
        }

        Assert.False((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent, $"X-3: the last pull from B is stale on one clock ({how}).");
        Assert.Empty((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
        await w.Pull(w.A, w.B);
        Assert.Equal(new[] { page }, (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
    }

    // X-2 and X-3 (pins that orphaned content is never purged by retention): during a partition B
    // creates q in P and deletes it, while A expunges P. Settled, q is orphaned and deleted at both;
    // 91 days later, B current and the delete acknowledged, neither site's retention purges it.
    [Fact]
    public async Task Orphaned_content_is_never_purged_by_retention()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        var q = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Late", "Text"))).Value.Page;
        await w.ActAssertCommitted(new Delete(w.B, w.Admin, q));
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(project), "removed"));
        await w.Heal(w.A, w.B);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            AssertSetup((await w.Report(site)).Orphaned.Contains(q), $"q to be orphaned at {site}");
            AssertSetup((await w.Projections(site)).Content[q.Id].IsDeleted, $"q to be deleted at {site}");
        }

        await w.Elapse(PastTheAge);
        await w.Settle();
        Assert.Empty((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
        Assert.Empty((await w.RunJob(w.B, SiteJob.Retention)).PurgesIssued);
        Assert.False((await w.Registers(w.A)).PurgeSet.ContainsKey(q.Id));
        await w.AssertFreshOk(w.A, w.B);
    }

    // X-3 and T-2 (pins that retention reads its conditions under the exclusion): a local restore of
    // p raced against A's retention, p deleted, acknowledged and aged in each repetition. Either the
    // restore commits first and nothing is purged, or the purge commits first and the restore is
    // refused as purged; never both, never neither.
    [Fact]
    public async Task A_local_restore_raced_against_retention_either_keeps_the_page_or_is_refused_as_purged()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var pages = new Dictionary<int, EntityRef>();
        var (kept, purged) = (0, 0);

        await w.Race<WriteOutcome<Done>, JobReport>(
            "a local restore of p against A's retention",
            async (world, repetition) =>
            {
                var page = (await world.ActAssertCommitted(new CreatePage(world.A, world.Admin, project, $"Page {repetition}", "Text"))).Value.Page;
                await world.ActAssertCommitted(new Delete(world.A, world.Admin, page));
                await world.Settle();
                await world.Elapse(PastTheAge);
                await world.Settle();
                pages[repetition] = page;
                return new RacePair<WriteOutcome<Done>, JobReport>(new Restore(world.A, world.Admin, page), new RunJob(world.A, SiteJob.Retention));
            },
            async (world, run) =>
            {
                var page = pages[run.Repetition];
                var registers = await world.Registers(world.A);
                if (run.Second.PurgesIssued.Contains(page))
                {
                    run.First.AssertRefused(RefusalKind.Purged);
                    Assert.True(registers.PurgeSet.ContainsKey(page.Id));
                    purged++;
                }
                else
                {
                    run.First.AssertCommitted($"the restore, which committed before the purge (schedule {run.Schedule})");
                    Assert.False(registers.PurgeSet.ContainsKey(page.Id));
                    Assert.False((await world.Projections(world.A)).Content[page.Id].IsDeleted);
                    kept++;
                }
            },
            repetitions: 30);

        Assert.True(kept > 0 && purged > 0, $"The race exercised one order only ({kept} restored, {purged} purged).");
        await w.AssertFreshOk(w.A, w.B);
    }

    // Decision 44, G-6 and X-5 (pins that the chunks of a deleted page's current revision are kept
    // while the page is held, and that the retention purge of the page is what removes them): past
    // the minimum age collection keeps them at both sites; retention purges p, and its generation
    // goes with it, each removal naming the purge.
    [Fact]
    public async Task The_chunks_of_a_deleted_pages_current_revision_are_kept_until_its_retention_purge_removes_them()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("current text"))).Value;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, d.Page));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.DoesNotContain(g.Generation, (await w.RunJob(site, SiteJob.ChunkCollection)).GenerationsCollected);
            await AssertChunksHeld(w, site, g.Generation, g.OutputHash);
        }

        Assert.Equal(new[] { d.Page }, (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.False((await w.Derived(site)).Generations.ContainsKey(g.Generation.Id), $"X-5: the generation goes with its page at {site}.");
            Assert.Contains(await w.Removals(site), r => r.Table == "Chunk" && r.Cause == RemovalKind.Purge && r.PurgedEntity == d.Page);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // X-3 (pins that a document is purged only while it is deleted; the review's X16c): a document
    // deleted and then restored keeps its delete record, and is live; however old the record, it is
    // never purged by retention.
    [Fact]
    public async Task A_document_deleted_and_restored_is_never_purged_by_retention()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Doc", "f.txt", "bytes"))).Value.Document;
        await w.Settle();
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, document));
        await w.Settle();
        await w.ActAssertCommitted(new Restore(w.A, w.Admin, document));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();

        Assert.Empty((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
        Assert.False((await w.Registers(w.A)).PurgeSet.ContainsKey(document.Id));
    }

    // X-3 and X-2 (pins that an orphaned deleted document is never purged by retention; the review's
    // X18): apart, A expunges project one while B moves a document into it and deletes it. Once they
    // converge the document is orphaned and deleted at both, and neither purges it by retention.
    [Fact]
    public async Task An_orphaned_deleted_document_is_never_purged_by_retention()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var one = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "one", "One"))).Value;
        var two = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "two", "Two"))).Value;
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, two, "Doc", "f.txt", "bytes"))).Value.Document;
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(one), "gone"));
        await w.ActAssertCommitted(new Move(w.B, w.Admin, document, one));
        await w.ActAssertCommitted(new Delete(w.B, w.Admin, document));
        await w.Heal(w.A, w.B);
        await w.Settle();
        Assert.True((await w.Report(w.A)).Orphaned.Contains(document), "Setup: the document is orphaned at A.");
        Assert.True((await w.Projections(w.A)).Content[document.Id].IsDeleted, "Setup: and deleted.");
        await w.Elapse(PastTheAge);
        await w.Settle();

        Assert.Empty((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
        Assert.Empty((await w.RunJob(w.B, SiteJob.Retention)).PurgesIssued);
    }

    // X-3 and K-2 (pins the wall-clock reading of the receipt of a delete record; the review's X23a):
    // B deletes p while apart from A; 100 days on, A takes it with its wall clock 30 days ahead, then
    // the clock is put right. 91 days later the record was made 191 days ago, but A stored it 61 days
    // ago on its wall clock, and K-2 takes the latest reading: nothing is purged. 30 days more, and p
    // is.
    [Fact]
    public async Task Retention_measures_the_wall_clock_from_this_sites_receipt_of_the_delete_record()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.B)).Page;
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new Delete(w.B, w.Admin, page));
        await w.Elapse(TimeSpan.FromDays(100));
        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromDays(30)));
        await w.Heal(w.A, w.B);
        await w.Pull(w.A, w.B);
        await w.Clock(w.A, new ClockStep.JumpWallClock(-TimeSpan.FromDays(30)));
        await w.Elapse(PastTheAge);
        await w.Settle();

        Assert.Empty((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
        await w.Elapse(TimeSpan.FromDays(30));
        await w.Settle();
        Assert.Contains(page, (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
    }

    // X-3 and K-1 (pins that a peer acknowledges only its current incarnation's changes of its own;
    // the review's X27): B deletes p and A takes it; B is restored from a backup taken before, while
    // A is out of reach, and opens degraded; its handshake tells A it holds B#1's stream only to the
    // backup, below the delete. Past the age, A, current with B#2, purges nothing: B#2 has not seen
    // the delete, and B#1's stream is retired.
    [Fact]
    public async Task A_delete_of_the_peers_retired_incarnation_needs_the_peers_own_acknowledgement()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new Delete(w.B, w.Admin, page));
        await w.Settle();
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        Assert.Equal(RestoreStep.OpenDegraded, restored.Step);
        var b2 = restored.Instance;
        await w.Heal(w.A, b2);
        await w.Handshake(b2, w.A);
        await w.Elapse(PastTheAge);
        await w.Pull(w.A, b2);

        Assert.DoesNotContain(page, (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
    }

    // K-1, X-3, K-3 and decision 46 (pins that a site in maintenance prunes nothing, purges nothing by
    // retention and removes no audit event): p deleted and an activity audit event written at A,
    // both acknowledged, and 731 days pass with the world settled; B is then backed up and restored,
    // stopped before its replay, so that it is in maintenance, and replays from A, a pull of its own.
    // There, though A's rows, its delete record and its event are acknowledged by their origin and
    // past every age on both clocks, and B#2's own pull from A is fresh, pruning takes nothing,
    // retention purges nothing and the event stays. Once B#2 has opened and exchanged with A, it
    // prunes A's rows, purges p and removes the event.
    [Fact]
    public async Task A_site_in_maintenance_prunes_nothing_purges_nothing_and_removes_no_audit_event()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.ActAssertCommitted(new WriteAuditEvent(w.A, w.Admin, AuditClass.Activity, "viewed"));
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(731));
        await w.Settle();
        var streamA = await w.CurrentStream(w.A);
        var backup = await w.TakeBackup(w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.True(restored.Step == RestoreStep.Adopted, $"Setup: expected B#2 to stop before its replay, in maintenance ({restored.Step}).");
        var b2 = restored.Instance;
        await w.Pull(b2, w.A);
        Assert.Equal(SiteMode.Maintenance, (await w.Replication(b2)).Mode);
        var activity = await ActivityEvents(w, b2);
        Assert.True(activity >= 1, "Setup: expected B#2 to hold A's activity event.");

        Assert.Empty((await w.RunJob(b2, SiteJob.ChangeLogPruning)).ChangesPruned);
        Assert.Empty((await w.RunJob(b2, SiteJob.Retention)).PurgesIssued);
        Assert.Equal(activity, await ActivityEvents(w, b2));

        await w.CompleteAssertOpen(b2, w.A);
        await w.Settle();
        Assert.Contains((await w.RunJob(b2, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Coordinates.Stream == streamA);
        Assert.Contains(page, (await w.RunJob(b2, SiteJob.Retention)).PurgesIssued);
        Assert.Equal(0, await ActivityEvents(w, b2));
    }

    private static async Task<int> ActivityEvents(SpecWorld w, SiteRef site) =>
        (await w.Registers(site)).AuditEvents.Values.Count(a => a.Class == AuditClass.Activity);
}
