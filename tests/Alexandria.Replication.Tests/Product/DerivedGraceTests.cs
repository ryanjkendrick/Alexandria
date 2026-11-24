using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// G-7's grace period, and its timeout for an origin out of reach, are measured on the running-time
// counter, not the wall clock (decision 44): a wall clock stepped back does not lengthen a site's
// wait for the origin's vectors, and one stepped forward does not shorten it. A, the origin of r,
// serves the space and has not embedded r; B holds r's generation and waits for A.
public sealed class DerivedGraceTests
{
    private static readonly TimeSpan Grace = TimeSpan.FromHours(1);

    // Decision 44 (G-7): B's wall clock steps back thirty days; B still waits one grace period of
    // running time, and no longer, the origin in reach throughout.
    [Fact]
    public async Task A_wall_clock_stepped_back_leaves_the_grace_period_one_period_of_running_time()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await HeldAtBWhileAServes(w);
        await w.Clock(w.B, new ClockStep.JumpWallClock(TimeSpan.FromDays(-30)));

        await w.Elapse(Grace / 2);
        await w.Settle();
        Assert.DoesNotContain((await w.RunJob(w.B, SiteJob.EmbeddingReconciler)).QueuedForLocalEmbedding, q => q.Source == d.Revision);

        await w.Elapse(Grace / 2 + TimeSpan.FromMinutes(1));
        await w.Settle();
        Assert.Contains(
            new SourceInSpace(d.Revision, d.Space),
            (await w.RunJob(w.B, SiteJob.EmbeddingReconciler)).QueuedForLocalEmbedding);
    }

    // Decision 44 (G-7): B's wall clock steps forward two hours and its running time does not move:
    // neither the grace period nor the origin's timeout has run, so B does not embed early.
    [Fact]
    public async Task A_wall_clock_stepped_forward_neither_ends_the_grace_period_nor_puts_the_origin_out_of_reach()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await HeldAtBWhileAServes(w);
        await w.Clock(w.B, new ClockStep.JumpWallClock(TimeSpan.FromHours(2)));

        var reconciled = await w.RunJob(w.B, SiteJob.EmbeddingReconciler);
        Assert.DoesNotContain(reconciled.QueuedForLocalEmbedding, q => q.Source == d.Revision);
    }

    // K-2 and G-7 (pins the counter stored with every reading): no running-time reading a site stores exceeds the counter it stores. B
    // holds r's generation ten days after its last stamped write; restored from a backup taken then,
    // by a rejoin or isolated, it embeds for itself one grace period after the restore, not ten days
    // more.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_site_restored_from_a_backup_waits_one_grace_period_for_the_origin_and_no_more(bool rejoin)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        await w.Elapse(TimeSpan.FromDays(10));
        await w.Settle();
        await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("text"));
        await w.Settle();
        AssertSetup(
            !(await w.RunJob(w.B, SiteJob.EmbeddingReconciler)).QueuedForLocalEmbedding.Any(q => q.Source == d.Revision),
            "B to wait for the origin at first");

        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = rejoin });
        var b2 = restored.Instance;
        AssertSetup(restored.Step is RestoreStep.Open or RestoreStep.OpenIsolated, $"B#2 to open ({restored.Step})");
        await w.Elapse(Grace + TimeSpan.FromMinutes(5));
        await w.Settle();
        Assert.Contains(
            new SourceInSpace(d.Revision, d.Space),
            (await w.RunJob(b2, SiteJob.EmbeddingReconciler)).QueuedForLocalEmbedding);
    }

    // K-2 and G-7 (pins the counter stored with every reading): a peer row restored from a backup does not count the origin as reached
    // later than the counter the backup holds. B last reached A ten days after its last stamped
    // write; restored isolated from a backup taken then, it counts A out of reach once the timeout has
    // run, within a grace period long enough not to have run.
    [Fact]
    public async Task A_peer_row_restored_from_a_backup_counts_the_origin_out_of_reach_once_the_timeout_has_run()
    {
        await using var w = await SpecWorld.Create(WorldSpec.TwoSites with
        {
            Settings = new ReplicationSettings { EmbeddingGracePeriod = TimeSpan.FromDays(30), OriginUnreachableTimeout = TimeSpan.FromHours(1) },
        });
        var d = await CreateAssertCommitted(w, w.A, w.B);
        await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("text"));
        await w.Settle();
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "stamped", "Stamped at B"));
        await w.Elapse(TimeSpan.FromDays(10));
        await w.Settle();

        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)));
        var b2 = restored.Instance;
        AssertSetup(restored.Step == RestoreStep.OpenIsolated, $"B#2 to open isolated ({restored.Step})");
        await w.Elapse(TimeSpan.FromHours(2));
        Assert.Contains(
            new SourceInSpace(d.Revision, d.Space),
            (await w.RunJob(b2, SiteJob.EmbeddingReconciler)).QueuedForLocalEmbedding);
    }

    // K-2 and G-7 (pins a clean stop's keeping of the counter): the same lag, without a restore: B
    // stops cleanly and starts again, and embeds for itself one grace period later.
    [Fact]
    public async Task A_clean_restart_keeps_the_grace_period()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        await w.Elapse(TimeSpan.FromDays(10));
        await w.Settle();
        await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("text"));
        await w.Settle();
        await w.RestartServiceWhileOtherRuns(w.B, w.A, TimeSpan.FromMinutes(1));
        await w.Elapse(Grace + TimeSpan.FromMinutes(5));
        await w.Settle();
        Assert.Contains(
            new SourceInSpace(d.Revision, d.Space),
            (await w.RunJob(w.B, SiteJob.EmbeddingReconciler)).QueuedForLocalEmbedding);
    }

    // G-7 (pins a received generation's holding on the running time it arrived at): the grace period
    // runs from when B first held the row, not from when B started. B has run two hours when A
    // publishes, and still waits for A.
    [Fact]
    public async Task The_grace_period_runs_from_the_holding_not_from_the_start()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        await w.Elapse(TimeSpan.FromHours(2));
        await w.Settle();
        await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("text"));
        await w.Settle();
        var reconciled = await w.RunJob(w.B, SiteJob.EmbeddingReconciler);
        Assert.DoesNotContain(reconciled.QueuedForLocalEmbedding, q => q.Source == d.Revision);
    }

    /// <summary>
    /// Both sites serve the space; A publishes r's generation and does not embed it; settled, so B
    /// holds it and has just reached A. B's reconciler queues nothing yet: it waits for A.
    /// </summary>
    private static async Task<Spec.P0_15.DerivedWorld> HeldAtBWhileAServes(SpecWorld w)
    {
        var d = await CreateAssertCommitted(w, w.A, w.B);
        await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("text"));
        await w.Settle();
        AssertSetup(
            !(await w.RunJob(w.B, SiteJob.EmbeddingReconciler)).QueuedForLocalEmbedding.Any(q => q.Source == d.Revision),
            "B to wait for the origin's vectors at first");
        return d;
    }
}
