using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// K-1 and X-3, an acknowledgement after the peer is restored (the second review of P0-16, N1): an
// acknowledgement counts only while the incarnation of the peer that reported it is the peer's
// current one as this site knows it. Once that incarnation is known to be retired, the peer has
// acknowledged nothing until its current incarnation reports. Before this site learns of the
// restore, the origin's own acknowledgement and the last report still stand, and what K-1 prunes
// then ends, at the restored peer, in the report of pruned history.
public sealed class RestoredAcknowledgementTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // X-3 (pins that a retired incarnation's acknowledgement is not the peer's; the review's S1): B is
    // backed up; A then deletes p, B acknowledges the delete, and p ages. B is restored from the
    // backup while A is out of reach and opens degraded, holding p live; B#2 renames p and attaches a
    // file to it. A pulls from B#2, finds it current and learns that B#1 is retired, before B#2 has
    // pulled from A. A purges nothing, and once they settle neither holds p purged.
    [Fact]
    public async Task A_purge_waits_for_the_acknowledgement_of_the_peers_current_incarnation()
    {
        await using var w = await SpecWorld.TwoSites();
        var (page, backup) = await DeletedAfterABackupOfB(w);
        await w.Cut(w.A, w.B);
        var b2 = await RestoredDegraded(w, backup);
        AssertSetup(!(await w.Projections(b2)).Content[page.Id].IsDeleted, "B#2 to hold p live");
        await w.ActAssertCommitted(new UpdatePage(b2, w.Admin, page) { Title = "work of B#2" });
        await w.ActAssertCommitted(new AddAttachment(b2, w.Admin, page, "b2.txt", "attached at B#2"));

        await w.Heal(w.A, b2);
        await w.Pull(w.A, b2);
        var siteB = (await w.Replication(b2)).Site;
        AssertSetup((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent, "B to be current at A, its last pull fresh");
        Assert.Empty((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);

        await w.Settle();
        Assert.False((await w.Registers(w.A)).PurgeSet.ContainsKey(page.Id));
        Assert.False((await w.Registers(b2)).PurgeSet.ContainsKey(page.Id));
    }

    // X-3 (pins the same when this site is restored too; the review's S2): after the delete has aged,
    // A is backed up, its backup recording B#1's acknowledgement. Apart, B is restored from its
    // older backup and A from its own, both opened degraded, and B#2 renames p. A#2 pulls from B#2,
    // learns that B#1 is retired, and purges nothing on what its backup records.
    [Fact]
    public async Task A_restored_site_purges_nothing_on_an_acknowledgement_its_backup_records_from_a_retired_incarnation()
    {
        await using var w = await SpecWorld.TwoSites();
        var (page, backupB) = await DeletedAfterABackupOfB(w);
        var backupA = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var b2 = await RestoredDegraded(w, backupB);
        var a2 = await RestoredDegraded(w, backupA);
        await w.ActAssertCommitted(new UpdatePage(b2, w.Admin, page) { Title = "work of B#2" });

        await w.Heal(a2, b2);
        await w.Pull(a2, b2);
        Assert.Empty((await w.RunJob(a2, SiteJob.Retention)).PurgesIssued);
    }

    // K-1 (pins both outcomes of a restore of the peer for pruning; the review's S3): B is backed up,
    // and A writes three pages after it, which B acknowledges and which age. B is restored from the
    // backup, apart from A, and opens degraded. If A prunes before it has heard of B#2, it prunes on
    // B#1's acknowledgement, which is all it knows, and B#2, taking from A, is told of pruned history.
    // If A first pulls from B#2 and learns that B#1 is retired, it prunes nothing B#2 still needs,
    // and B#2 catches up with nothing reported.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pruning_on_a_restored_peers_acknowledgement_holds_once_the_restore_is_known_and_is_reported_if_it_was_not(bool learnsFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        for (var i = 0; i < 3; i++)
        {
            await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, $"after the backup {i}", "Text"));
        }

        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        await w.Cut(w.A, w.B);
        var b2 = await RestoredDegraded(w, backup);
        await w.Heal(w.A, b2);
        if (learnsFirst)
        {
            await w.Pull(w.A, b2);
        }

        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        await w.Pull(b2, w.A);
        var report = await w.Report(b2);
        if (learnsFirst)
        {
            report.AssertNoActiveAlert(AlertKind.PrunedHistory);
            Assert.Equal((await w.Registers(w.A)).Pages.Count, (await w.Registers(b2)).Pages.Count);
        }
        else
        {
            report.AssertAlertActive(AlertKind.PrunedHistory);
        }
    }

    // K-1 and X-3 (pins that pruning and retention resume once the restored peer's current
    // incarnation reports): as above, B#2 is restored from a backup older than A's delete of p. A
    // pulls from B#2 and holds back: no purge, and none of its rows B#2 has not acknowledged pruned.
    // Once B#2 has pulled from A and reported, A purges p and prunes what B#2 acknowledged.
    [Fact]
    public async Task Pruning_and_retention_resume_once_the_restored_peers_current_incarnation_reports()
    {
        await using var w = await SpecWorld.TwoSites();
        var (page, backup) = await DeletedAfterABackupOfB(w);
        var streamA = await w.CurrentStream(w.A);
        await w.Cut(w.A, w.B);
        var b2 = await RestoredDegraded(w, backup);
        await w.Heal(w.A, b2);
        await w.Pull(w.A, b2);
        Assert.Empty((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
        var held = (await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned;
        Assert.DoesNotContain(held, c => c.Coordinates.Stream == streamA);

        await w.Settle();
        Assert.Contains(page, (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        Assert.Contains((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Coordinates.Stream == streamA);
        await w.AssertFreshOk(w.A, b2);
    }

    // K-4's dashboard figure (pins that it counts only the current incarnation's report): A's early
    // rows are pruned; B is backed up; A writes x, which B#1 acknowledges, and ten days pass. B is
    // restored from the backup, opens degraded, and A pulls from it. B#2 holds back x, ten days old,
    // though B#1 had acknowledged it.
    [Fact]
    public async Task The_dashboard_shows_what_a_restored_peer_holds_back_by_its_current_incarnations_report()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"));
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(10));
        await w.Cut(w.A, w.B);
        var b2 = await RestoredDegraded(w, backup);
        await w.Heal(w.A, b2);
        await w.Pull(w.A, b2);

        var siteB = (await w.Replication(b2)).Site;
        var held = (await w.Report(w.A)).OldestHeldBackByPeer;
        Assert.True(held.TryGetValue(siteB, out var age) && age == TimeSpan.FromDays(10), $"K-4: B#2 holds back x, ten days old, but the figure is {age}.");
    }

    /// <summary>
    /// B backed up; then A deletes p, B acknowledges the delete, and 91 days pass at both sites with
    /// the world settled: B#1's last report acknowledges the delete.
    /// </summary>
    private static async Task<(EntityRef Page, BackupRef BackupOfB)> DeletedAfterABackupOfB(SpecWorld w)
    {
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        return (page, backup);
    }

    private static async Task<SiteRef> RestoredDegraded(SpecWorld w, BackupRef backup)
    {
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"the restore to open degraded ({restored.Step})");
        return restored.Instance;
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
