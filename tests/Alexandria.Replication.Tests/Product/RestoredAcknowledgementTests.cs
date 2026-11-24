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

    // K-1 and X-3 (pins that a fenced instance acknowledges nothing for its site's current
    // incarnation; the recheck's R1): B is restored from a backup older than A's delete of p without
    // replacing B#1, which keeps running; B#2 opens degraded and renames p. A pulls from B#2 and takes
    // its report. B#1 then pulls from A, learns of B#2 and fences itself (I-8); its next request names
    // B#2 as its site's current incarnation but carries B#1's own watermarks, the delete among them.
    // They are credited to B#1, which writes them, and count for nothing: A purges nothing.
    [Fact]
    public async Task A_fenced_stale_instance_acknowledges_nothing_for_its_sites_current_incarnation()
    {
        await using var w = await SpecWorld.TwoSites();
        var (page, backup) = await DeletedAfterABackupOfB(w);
        await w.Cut(w.A, w.B);
        var b2 = await RestoredDegraded(w, backup, replace: false);
        await w.ActAssertCommitted(new UpdatePage(b2, w.Admin, page) { Title = "work of B#2" });
        await w.Heal(w.A, b2);
        await w.Pull(w.A, b2);
        await w.Handshake(b2, w.A);
        Assert.Empty((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);

        await w.Heal(w.A, w.B);
        await w.Handshake(w.B, w.A);
        AssertSetup((await w.Replication(w.B)).ReadOnly is not null, "B#1 to have fenced itself on learning of B#2");
        await w.Handshake(w.B, w.A);
        await w.Pull(w.A, b2);
        Assert.Empty((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
        await w.Pull(b2, w.A);
        Assert.False((await w.Registers(b2)).PurgeSet.ContainsKey(page.Id));
    }

    // K-1 and X-3 (pins that alternating pulls of a stale instance and the current one never make the
    // stale report count; the recheck's longer probe): as above, B#1 keeps running. A takes B#2's
    // report; B#1, stale and then fenced, and B#2 pull from A in turn; A purges nothing at any point.
    // Once B#2 has replayed the delete from A and reported it, A purges p, as X-3 allows.
    [Fact]
    public async Task Alternating_pulls_of_a_stale_instance_and_the_current_one_never_make_the_stale_report_count()
    {
        await using var w = await SpecWorld.TwoSites();
        var (page, backup) = await DeletedAfterABackupOfB(w);
        await w.Cut(w.A, w.B);
        var b2 = await RestoredDegraded(w, backup, replace: false);
        await w.Heal(w.A, b2);
        await w.Handshake(w.A, b2);
        await w.Handshake(b2, w.A);
        await w.Pull(w.A, b2);
        Assert.Empty((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);

        await w.Heal(w.A, w.B);
        await w.Handshake(w.B, w.A);
        await w.Pull(w.A, b2);
        Assert.Empty((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
        await w.Handshake(w.B, w.A);
        await w.Handshake(b2, w.A);
        await w.Handshake(w.B, w.A);
        await w.Pull(w.A, b2);
        Assert.Empty((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
        Assert.False((await w.Registers(b2)).PurgeSet.ContainsKey(page.Id));

        await w.Pull(b2, w.A);
        await w.Handshake(b2, w.A);
        await w.Handshake(w.B, w.A);
        await w.Pull(w.A, b2);
        Assert.Contains(page, (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
    }

    // K-1 and X-3 (pins that a stale instance's report replaces nothing, so that pruning and retention
    // go on from the current incarnation's): B#2, restored beside a running B#1, has replayed the
    // delete from A and reported it, and A has pulled from B#2. B#1, not yet fenced, then pulls from
    // A, naming itself current with its own report; A knows it retired, keeps B#2's report, purges p
    // and prunes what B#2 acknowledged.
    [Fact]
    public async Task A_stale_instances_report_replaces_nothing_and_retention_and_pruning_go_on()
    {
        await using var w = await SpecWorld.TwoSites();
        var (page, backup) = await DeletedAfterABackupOfB(w);
        var streamA = await w.CurrentStream(w.A);
        await w.Cut(w.A, w.B);
        var b2 = await RestoredDegraded(w, backup, replace: false);
        await w.Heal(w.A, b2);
        await w.Pull(b2, w.A);
        await w.Handshake(b2, w.A);
        await w.Pull(w.A, b2);
        AssertSetup((await w.Replication(w.B)).ReadOnly is null, "B#1 not yet to have fenced itself");

        await w.Heal(w.A, w.B);
        await w.Handshake(w.B, w.A);
        Assert.Contains(page, (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
        Assert.Contains((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Coordinates.Stream == streamA);
    }

    // K-1 (pins that a report from an incarnation this site learns of in the same request counts at
    // once): A's early rows age; B is backed up and A writes x after it. B#2, restored from the
    // backup and opened degraded, first reaches A with a handshake, whose request names it and
    // reports what its backup holds of A's stream. A, which learns of B#2 from that request, prunes
    // at once the rows B#2 holds, and keeps x.
    [Fact]
    public async Task A_report_from_an_incarnation_learned_in_the_same_request_counts_at_once()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        var streamA = await w.CurrentStream(w.A);
        var backup = await w.TakeBackup(w.B);
        var x = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"));
        await w.Settle();
        await w.Cut(w.A, w.B);
        var b2 = await RestoredDegraded(w, backup);
        await w.Heal(w.A, b2);
        await w.Handshake(b2, w.A);

        var pruned = (await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned;
        Assert.Contains(pruned, c => c.Coordinates.Stream == streamA);
        Assert.DoesNotContain(pruned, c => x.Changes.Any(l => l.Id == c.Id));
    }

    // X-3 and P-9 (pins that a stale instance's rule version neither stops nor allows a purge): as
    // above, B#2 has replayed and reported the delete, and B#1 still runs, each on a build of its
    // own. Only the rule version B#2 states decides: A, on version 1, purges p when B#2 runs version
    // 1, whatever B#1 runs, and does not when B#2 runs version 2.
    [Theory]
    [InlineData(1, 2, true)]
    [InlineData(2, 1, false)]
    public async Task A_stale_instances_rule_version_neither_stops_nor_allows_a_purge(int currentRuns, int staleRuns, bool purges)
    {
        await using var w = await SpecWorld.TwoSites();
        var (page, backup) = await DeletedAfterABackupOfB(w);
        await w.Cut(w.A, w.B);
        var b2 = await RestoredDegraded(w, backup, replace: false);
        await w.SetBuild(b2, Builds.Rules(currentRuns, 1));
        await w.SetBuild(w.B, Builds.Rules(staleRuns, 1));
        await w.Heal(w.A, b2);
        await w.Pull(b2, w.A);
        await w.Handshake(b2, w.A);
        await w.Pull(w.A, b2);

        await w.Heal(w.A, w.B);
        await w.Handshake(w.B, w.A);
        Assert.Equal(purges, (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued.Contains(page));
    }

    // X-3 (pins that a pull answered by a stale instance of the peer does not make the peer current):
    // B#2, restored beside a running B#1 from a backup older than A's delete of p, replays the delete,
    // reports it, and A pulls from B#2. B#2 then restores p, which A has not seen. A pulls from B#1,
    // whose answer reports heads that know nothing of B#2's restore. A, whose last pull from the
    // peer's current incarnation reported less than B#2 holds, purges nothing.
    [Fact]
    public async Task A_pull_answered_by_a_stale_instance_does_not_make_the_peer_current()
    {
        await using var w = await SpecWorld.TwoSites();
        var (page, backup) = await DeletedAfterABackupOfB(w);
        await w.Cut(w.A, w.B);
        var b2 = await RestoredDegraded(w, backup, replace: false);
        await w.Heal(w.A, b2);
        await w.Pull(b2, w.A);
        await w.Handshake(b2, w.A);
        await w.Pull(w.A, b2);
        await w.ActAssertCommitted(new Restore(b2, w.Admin, page));
        await w.Handshake(w.A, b2);

        await w.Heal(w.A, w.B);
        await w.Pull(w.A, w.B);
        Assert.Empty((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
        await w.Settle();
        Assert.False((await w.Registers(b2)).PurgeSet.ContainsKey(page.Id));
    }

    // K-3 (pins activity audit retention after the peer's restore; the recheck's 3c): A writes an
    // activity event and B#1 acknowledges it; B is restored from a backup taken before, opened
    // degraded. Past the period A keeps the event while B#2 has not reported it, and removes it once
    // B#2 has replayed it and reported.
    [Fact]
    public async Task Activity_audit_retention_waits_for_the_restored_peers_own_acknowledgement()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new WriteAuditEvent(w.A, w.Admin, AuditClass.Activity, "probe.activity"));
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(731));
        await w.Settle();
        await w.Cut(w.A, w.B);
        var b2 = await RestoredDegraded(w, backup);
        await w.Heal(w.A, b2);
        await w.Handshake(w.A, b2);
        await w.Handshake(b2, w.A);
        await w.RunJob(w.A, SiteJob.Retention);
        Assert.Equal(1, (await w.Registers(w.A)).AuditEvents.Values.Count(a => a.Class == AuditClass.Activity));

        await w.Pull(b2, w.A);
        await w.Handshake(b2, w.A);
        await w.RunJob(w.A, SiteJob.Retention);
        Assert.Equal(0, (await w.Registers(w.A)).AuditEvents.Values.Count(a => a.Class == AuditClass.Activity));
    }

    // X-3 (pins that a completed pull counts only while the incarnation that answered it is current;
    // the last check's R2): A deletes p, B acknowledges it, and B is backed up; 91 days on, A
    // completes a pull from B#1. B is then restored from the backup, rejoins and replays from A, so
    // that A knows B#1 retired and B#2 current; B#2 restores p. A, which has pulled nothing from
    // B#2, is not current with B on the pull B#1 answered, and purges nothing.
    [Fact]
    public async Task A_pull_answered_by_an_incarnation_since_known_retired_makes_no_peer_current()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        await w.Elapse(PastTheAge);
        await w.Settle();
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, $"B#2 to rejoin and open ({restored.Step})");
        var b2 = restored.Instance;
        await w.ActAssertCommitted(new Restore(b2, w.Admin, page));

        var siteB = (await w.Replication(b2)).Site;
        Assert.False((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent, "X-3: the pull B#1 answered no longer counts.");
        Assert.Empty((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
        await w.Settle();
        Assert.False((await w.Registers(b2)).PurgeSet.ContainsKey(page.Id));
        Assert.False((await w.Projections(w.A)).Content[page.Id].IsDeleted, "B#2's restore of p reaches A.");
    }

    // X-3 and K-1 with two instances of the peer running (the last check's 24 orders): A deletes p and
    // q, B#1 acknowledges both, and B is backed up; 91 days on, B is restored from the backup beside
    // the running B#1, rejoins and replays from A, and B#2 restores p. The four exchanges, A from
    // B#1, A from B#2, B#1 from A and B#2 from A, run in every order, with retention and pruning at A
    // after each. A never purges p; once B#2 has reported and answered a pull, A purges q.
    public static TheoryData<int> Orders()
    {
        var orders = new TheoryData<int>();
        for (var order = 0; order < 24; order++)
        {
            orders.Add(order);
        }

        return orders;
    }

    [Theory]
    [MemberData(nameof(Orders))]
    public async Task Two_instances_of_the_peer_in_every_order_never_lose_the_current_ones_restore(int order)
    {
        await using var w = await SpecWorld.TwoSites();
        var (b2, p, q) = await TwoInstancesOfB(w);
        var exchanges = new (SiteRef Puller, SiteRef Responder)[] { (w.A, w.B), (w.A, b2), (w.B, w.A), (b2, w.A) };
        var purgedQ = false;
        foreach (var index in Permutation(order, exchanges.Length))
        {
            await w.Pull(exchanges[index].Puller, exchanges[index].Responder);
            var purged = (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued;
            await w.RunJob(w.A, SiteJob.ChangeLogPruning);
            Assert.DoesNotContain(p, purged);
            purgedQ |= purged.Contains(q);
        }

        await w.Cut(w.A, w.B);
        await w.Pull(b2, w.A);
        await w.Pull(w.A, b2);
        await w.Handshake(b2, w.A);
        var last = (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued;
        Assert.DoesNotContain(p, last);
        Assert.True(purgedQ || last.Contains(q), "X-3: retention goes on once B's current incarnation has reported and answered a pull.");
        Assert.False((await w.Registers(b2)).PurgeSet.ContainsKey(p.Id));
        Assert.False((await w.Projections(w.A)).Content[p.Id].IsDeleted, "B#2's restore of p reaches A.");
    }

    // X-3 (pins that a stale instance's answer refreshes no freshness; the last check's Q12): with two
    // instances of B running, A pulls from B#2 and B#2 reports to A; ten minutes pass, so that pull is
    // no longer fresh, and B#2 restores q. A pull answered by B#1 then refreshes nothing: A purges
    // neither q nor p.
    [Fact]
    public async Task A_stale_instances_answer_refreshes_no_freshness()
    {
        await using var w = await SpecWorld.TwoSites();
        var (b2, p, q) = await TwoInstancesOfB(w);
        await w.Pull(w.A, b2);
        await w.Pull(b2, w.A);
        await w.Handshake(b2, w.A);
        await w.Elapse(TimeSpan.FromMinutes(10));
        await w.ActAssertCommitted(new Restore(b2, w.Admin, q));

        await w.Pull(w.A, w.B);
        var purged = (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued;
        Assert.DoesNotContain(q, purged);
        Assert.DoesNotContain(p, purged);
    }

    // K-4 (pins that only the peer's current incarnation lifts a deregistered fence; the last check's
    // Q13): with two instances of B running, B#2 deregisters A, and A's pull meets the refusal: A is
    // fenced. B#2 registers A again. A pull answered by B#1, which never deregistered A, leaves the
    // fence; one answered by B#2 lifts it.
    [Fact]
    public async Task Only_the_current_incarnations_answer_lifts_a_deregistered_fence()
    {
        await using var w = await SpecWorld.TwoSites();
        var (b2, _, _) = await TwoInstancesOfB(w);
        await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Deregister));
        await w.Pull(w.A, b2);
        AssertSetup((await w.Replication(w.A)).ReadOnly is not null, "A to be fenced by B#2's refusal");
        await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Register));

        await w.Pull(w.A, w.B);
        Assert.NotNull((await w.Replication(w.A)).ReadOnly);
        await w.Pull(w.A, b2);
        Assert.Null((await w.Replication(w.A)).ReadOnly);
    }

    // K-1 (pins that a restored site counts no acknowledgement its loaded rows record): A's early rows
    // age and B acknowledges them; A is backed up and restored at once, rejoining B, and its replay
    // pulls from B. Until B has reported to A#2, A#2 prunes none of the rows of A's earlier stream on
    // what its backup says B acknowledged; once B has pulled from A#2, it does.
    [Fact]
    public async Task A_restored_site_counts_no_acknowledgement_its_loaded_rows_record()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        var earlier = await w.CurrentStream(w.A);
        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, $"A#2 to rejoin and open ({restored.Step})");
        var a2 = restored.Instance;

        Assert.DoesNotContain((await w.RunJob(a2, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Coordinates.Stream == earlier);
        await w.Pull(w.B, a2);
        Assert.Contains((await w.RunJob(a2, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Coordinates.Stream == earlier);
    }

    /// <summary>
    /// A deletes p and q; B#1 acknowledges both, and B is backed up; 91 days on, B is restored from
    /// the backup beside the running B#1, rejoins and replays from A, and opens; B#2 restores p.
    /// </summary>
    private static async Task<(SiteRef B2, EntityRef P, EntityRef Q)> TwoInstancesOfB(SpecWorld w)
    {
        await w.Settle();
        var (project, p, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var q = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "q", "Text"))).Value.Page;
        await w.Settle();
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, p));
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, q));
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        await w.Elapse(PastTheAge);
        await w.Settle();
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Open, $"B#2 to rejoin and open ({restored.Step})");
        await w.ActAssertCommitted(new Restore(restored.Instance, w.Admin, p));
        return (restored.Instance, p, q);
    }

    /// <summary>The permutation of 0 to <paramref name="count"/> - 1 whose rank is <paramref name="rank"/>, in lexical order.</summary>
    private static IEnumerable<int> Permutation(int rank, int count)
    {
        var left = Enumerable.Range(0, count).ToList();
        var block = Enumerable.Range(1, count - 1).Aggregate(1, (a, b) => a * b);
        for (var position = 0; position < count; position++)
        {
            var pick = rank / block;
            rank %= block;
            yield return left[pick];
            left.RemoveAt(pick);
            if (position < count - 1)
            {
                block /= count - 1 - position;
            }
        }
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

    private static async Task<SiteRef> RestoredDegraded(SpecWorld w, BackupRef backup, bool replace = true)
    {
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true, ReplaceInstance = replace });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"the restore to open degraded ({restored.Step})");
        return restored.Instance;
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
