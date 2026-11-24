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
