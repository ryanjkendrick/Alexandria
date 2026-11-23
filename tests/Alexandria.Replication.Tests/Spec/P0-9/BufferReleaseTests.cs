using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_9;

// A change buffered for a missing dependency (D-1) leaves the buffer in the same exchange in which
// its dependency arrives, in a later batch, and the applied watermark of its stream passes it then
// (D-5), with no further exchange between. Attached to C-017 (D-5), the case of P0-9 that runs
// today and lists D-5. The rule the release itself rests on is D-1, which among the cases of P0-9
// only C-032 lists, and C-032 waits for a restore (P0-11).
//
// With two sites, one pull carries the responder's own stream and nothing else of interest, and in
// one stream an entity always comes before what depends on it. Two streams at one responder need
// a site that holds the puller's own earlier incarnation: here a seeded instance of B, which pulls
// from A both A's stream and B's earlier stream, in the order the test names.
public sealed class BufferReleaseTests
{
    // 1. Settled; a seed is exported at A. A's stream then stands at hA and B's at hB, and the seed
    //    starts each there. (The seed's contents are observed from P0-11 on, so hA and hB are read
    //    from the cursors.)
    // 2. A creates project P (A's stream, hA + 1); B takes it and creates page q in P (B's stream,
    //    hB + 1 the page, hB + 2 its first revision); A takes q.
    // 3. B is rebuilt from the earlier seed and stopped before its replay: it holds neither P nor q.
    // 4. One pull from A, naming q's page first and then P. The first batch is B's earlier stream up
    //    to q's page: the page waits for P, buffered for a missing dependency. The second batch is
    //    A's stream up to P: P is applied, and the page, waiting for it, leaves the buffer in this
    //    same exchange and is applied. The page's revision was not asked for and stays at A.
    // Before the pull the buffer is empty and both cursors stand at the seed's; after it the buffer
    //    is empty again and both streams are applied to what the pull brought.
    [CaseFact("C-017", "D-5")]
    public async Task C017_a_change_waiting_for_a_dependency_leaves_the_buffer_in_the_same_pull_in_which_the_dependency_arrives_in_a_later_batch()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var streamOfA = await w.CurrentStream(w.A);
        var earlierStreamOfB = await w.CurrentStream(w.B);

        // After the settle B holds all of A's stream and A all of B's, so A's head hA and A's applied
        // watermark of B's stream hB are where the seed starts each (the exporter's own counter, and
        // its applied watermark of every other stream).
        var hA = Assert.IsType<StreamCursor>((await w.Replication(w.B)).CursorOf(streamOfA)).Received;
        var hB = Assert.IsType<StreamCursor>((await w.Replication(w.A)).CursorOf(earlierStreamOfB)).Applied;
        var export = await w.ExportSeed(w.A);

        var project = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "late", "Created after the export"));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        var page = await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project.Value, "Q", "Text"));
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        var p = Assert.Single(project.Changes);
        var q = page.Changes[0];
        Assert.Equal(hA.Value + 1, p.Coordinates.Sequence.Value);
        Assert.Equal(hB.Value + 1, q.Coordinates.Sequence.Value);

        var seeded = await w.SeedFrom(export, w.B, stop: true);
        Assert.Equal(RestoreStep.Adopted, seeded.Step);
        var b2 = seeded.Instance;
        var before = await w.Replication(b2);
        before.AssertBufferEmpty();
        Assert.Equal(new StreamCursor(hA, hA), before.CursorOf(streamOfA));
        Assert.Equal(new StreamCursor(hB, hB), before.CursorOf(earlierStreamOfB));

        var report = (await w.PullInOrder(b2, w.A, q, p)).AssertExchange(ExchangeResult.Completed);

        report.Got(q).AssertBuffered(BufferReason.MissingDependencies, "q's page, delivered before its project");
        Assert.Contains(report.Delivered, d => d.Change.Id == p.Id && d.Disposition == ChangeDisposition.Applied);
        report.FromBufferOf(q).AssertDisposition(ChangeDisposition.Applied, "q's page, released in the exchange that brought its project");
        Assert.DoesNotContain(report.Delivered, d => d.Change.Id == page.Changes[1].Id);

        var after = await w.Replication(b2);
        after.AssertBufferEmpty();
        Assert.Equal(new StreamCursor(p.Coordinates.Sequence, p.Coordinates.Sequence), after.CursorOf(streamOfA));
        Assert.Equal(new StreamCursor(q.Coordinates.Sequence, q.Coordinates.Sequence), after.CursorOf(earlierStreamOfB));
        Assert.True((await w.Registers(b2)).Pages.ContainsKey(page.Value.Page.Id), "q's page is applied.");
    }
}
