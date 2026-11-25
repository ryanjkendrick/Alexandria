using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// Rules K-1 (an acknowledgement counts only while the incarnation of the peer that reported it is
// the peer's current one as the site knows it, and only while the incarnation of this site that
// recorded it is current; a pull of an instance that is not the peer's current one records nothing;
// pruning takes each stream from its start and stops at the first row it keeps, and keeps a stub
// that no purge accounts for and a row in which an embedding set waits under step 9 of D-4), D-4 and
// D-5 (a set waiting under step 9 holds neither the applied watermark nor anything else but that
// pruning) and X-3 (a pull of an instance that is not the peer's current one makes no peer current).
// Alert RowKeptForEmbeddingSet (K-1, D-4).
//
// Unless a test says otherwise, 91 days are elapsed on every clock (past the 90-day minimum age).
public sealed class RetentionModelTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // ---- K-1: whose acknowledgement counts --------------------------------------------------------

    // B has acknowledged x. B is restored, and A learns that B's earlier incarnation is retired: what
    // that incarnation reported counts for nothing, so A keeps x, past the age, until B's current
    // incarnation has reported.
    [RuleFact("K-1")]
    public async Task K1_an_acknowledgement_counts_only_while_the_incarnation_of_the_peer_that_reported_it_is_current()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var x = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"))).Last();
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, "the restore to open degraded, its peer out of reach");
        var b2 = restored.Instance;
        await w.Heal(w.A, b2);
        await w.Pull(w.A, b2);
        await w.Elapse(PastTheAge);

        Assert.DoesNotContain((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);
        Assert.NotNull(await w.StoredChange(w.A, x));

        await w.Pull(b2, w.A);
        Assert.Contains((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);
    }

    // A is backed up after B acknowledged x, and restored. The restored instance counts no
    // acknowledgement its loaded rows record: x, now in A's retired stream, is kept past the age
    // until B has reported to the restored instance, and pruned once it has.
    [RuleFact("K-1")]
    public async Task K1_a_restored_site_counts_no_acknowledgement_its_loaded_rows_record_and_waits_for_the_peers_next_report()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var x = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"))).Last();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, "the restore to stop before its replay");
        var a2 = restored.Instance;
        await w.CompleteAssertOpen(a2, w.B);
        await w.Elapse(PastTheAge);

        Assert.DoesNotContain((await w.RunJob(a2, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);
        Assert.NotNull(await w.StoredChange(a2, x));

        await w.Pull(w.B, a2);
        Assert.Contains((await w.RunJob(a2, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);
    }

    // ---- X-3, K-1: a pull of an instance that is not the peer's current one ------------------------

    // B is restored and its earlier instance goes on running. A pulls from the restored instance,
    // which is B's current incarnation, and four minutes later from the old instance, whose pull is
    // delivered and records nothing of the peer. Six minutes after the first pull B is not current:
    // the old instance's pull did not renew it.
    [RuleFact("X-3", "K-1")]
    public async Task X3_a_pull_answered_by_an_instance_that_is_not_the_peers_current_one_does_not_renew_its_freshness()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Open, "the restore to replay and open");
        await w.Pull(w.A, restored.Instance);
        AssertSetup((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent, "B to be current at A after a pull from its current incarnation");

        await w.Elapse(TimeSpan.FromMinutes(4));
        await w.Pull(w.A, w.B);
        await w.Elapse(TimeSpan.FromMinutes(2));

        Assert.False((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent, "X-3: only the pull of B's current incarnation counts, and it is six minutes old.");
    }

    // ---- K-1: what pruning keeps ----------------------------------------------------------------

    // B holds the two stubs of a page A expunged and not the purge: no purge accounts for them, so
    // they are kept however old and acknowledged. Once the purge has arrived they are pruned like
    // any other row.
    [RuleFact("K-1", "X-2")]
    public async Task K1_a_stub_that_no_purge_accounts_for_is_kept_whatever_its_age_and_pruned_once_the_purge_arrives()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var created = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "text"));
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(created.Value.Page), "removed"));
        var streamA = await w.CurrentStream(w.A);
        await w.PullBatch(w.B, w.A, streamA, 2);
        AssertSetup((await w.StoredChange(w.B, created.Changes[0]))?.Form == StoredForm.Stub, "B to hold the creation as a stub");
        await w.Elapse(PastTheAge);

        var kept = (await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned;
        Assert.DoesNotContain(kept, c => c.Id == created.Changes[0].Id);
        Assert.DoesNotContain(kept, c => c.Id == created.Changes[1].Id);
        Assert.NotNull(await w.StoredChange(w.B, created.Changes[0]));
        Assert.NotNull(await w.StoredChange(w.B, created.Changes[1]));

        await w.Pull(w.B, w.A);
        var pruned = (await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned;
        Assert.Contains(pruned, c => c.Id == created.Changes[0].Id);
        Assert.Contains(pruned, c => c.Id == created.Changes[1].Id);
    }

    // ---- D-4, D-5, K-1: an embedding set waiting under step 9 -------------------------------------

    // A is restored while B is out of reach and opens degraded; it then pulls B's stream and not its
    // own old stream, so B's set e finds no generation row and waits under step 9, at an open site; B's later change x applies. The set holds nothing: the
    // applied watermark of B's stream passes it (D-5). It holds the pruning of its stream at its row
    // and nothing else: the rows before it are pruned, x and e are kept, and once e is acknowledged
    // and aged the site reports the row kept for the set, with the set and its source. When the
    // generation arrives e is applied, the report stops, and the rest is pruned.
    [RuleFact("D-4", "D-5", "K-1")]
    public async Task D4_a_set_waiting_under_step_9_holds_no_watermark_and_stops_the_pruning_of_its_stream_at_its_row_which_is_reported()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var backup = await w.TakeBackup(w.A);
        var g = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"));
        await w.Settle();
        var e = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g.Value.Generation, d.Space)).Last();
        var x = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "later", "Later"))).Last();
        await w.Settle();
        var streamB = await w.CurrentStream(w.B);

        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, "the restore to open degraded, its peer out of reach");
        var a2 = restored.Instance;
        await w.Heal(a2, w.B);
        var report = await w.PullThrough(a2, w.B, x);
        report.Got(e).AssertBuffered(BufferReason.AwaitingGeneration, "B's set at A#2, which holds no generation row yet (step 9)");
        report.Got(x).AssertDisposition(ChangeDisposition.Applied, "B's later change at A#2");
        var replicating = await w.Replication(a2);
        replicating.AssertBufferHolds(e, BufferReason.AwaitingGeneration);
        Assert.True(replicating.CursorOf(streamB)!.Applied >= x.Coordinates.Sequence, "D-5: a set waiting under step 9 does not hold the applied watermark.");
        await w.Elapse(PastTheAge);

        var alerts = (await w.Report(a2)).AssertAlertActive(AlertKind.RowKeptForEmbeddingSet);
        Assert.Contains(alerts.SelectMany(a => a.Changes), c => c.Id == e.Id);
        Assert.Contains(alerts.SelectMany(a => a.Subjects), s => s == d.Revision);
        var pruned = (await w.RunJob(a2, SiteJob.ChangeLogPruning)).ChangesPruned;
        Assert.DoesNotContain(pruned, c => c.Id == e.Id);
        Assert.DoesNotContain(pruned, c => c.Id == x.Id);
        Assert.Contains(pruned, c => c.Coordinates.Stream == streamB && c.Coordinates.Sequence < e.Coordinates.Sequence);
        Assert.NotNull(await w.StoredChange(a2, e));
        Assert.NotNull(await w.StoredChange(a2, x));

        await w.Pull(a2, w.B);
        (await w.Disposition(a2, e)).AssertDisposition(ChangeDisposition.Applied, "B's set, judged again once the generation is there");
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.RowKeptForEmbeddingSet);
        var prunedLater = (await w.RunJob(a2, SiteJob.ChangeLogPruning)).ChangesPruned;
        Assert.Contains(prunedLater, c => c.Id == e.Id);
        Assert.Contains(prunedLater, c => c.Id == x.Id);
    }

    // ---- K-1: a site in maintenance prunes nothing ------------------------------------------------

    // A is restored and stopped before its replay, in maintenance, and 91 days pass. B's rows it holds
    // are acknowledged by B and past the age, but a site in maintenance prunes nothing, as it purges
    // nothing by retention (X-3) and removes no audit event (K-3): the jobs that remove wait until it
    // has opened. Once it has opened, the same job prunes them.
    [RuleFact("K-1", "X-3")]
    public async Task K1_a_site_in_maintenance_prunes_nothing_until_it_has_opened()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var y = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "y", "Y"))).Last();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, "the restore to stop before its replay");
        var a2 = restored.Instance;
        await w.Elapse(PastTheAge);

        Assert.Empty((await w.RunJob(a2, SiteJob.ChangeLogPruning)).ChangesPruned);
        Assert.NotNull(await w.StoredChange(a2, y));

        await w.CompleteAssertOpen(a2, w.B);
        Assert.Contains((await w.RunJob(a2, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == y.Id);
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the world did not reach the state the test arranged.");
}
