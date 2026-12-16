using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// Finding 158 (I-3, I-5; decision 86): what exchanges said of a site's incarnations before its row
// was held is merged at the end of the transaction that applies the row, after every change that
// transaction brings, so that a fence the merge sets counts all of them and turns none of them away.
// The history: A holds no row of B's site. B's site is seeded again from A, and the new instance (B#2)
// asks A for changes, so A keeps what it said of itself; B's first instance, which B#2's report does
// not name, is started again, and A pulls its stream from it. The first change of that stream is B's
// row.
public sealed class KeptReportMergeTests
{
    // The whole stream comes in one batch: all of it is applied, with no rejection and no alert; B's
    // first incarnation is retired with a fence of all it wrote, which is A's received cursor for it,
    // and B#2's is current. Fails without the fix: the second change was rejected above a fence of
    // zero, set below the cursor the same transaction committed.
    [Fact]
    public async Task A_rows_transaction_merges_what_was_kept_after_every_change_of_its_batch()
    {
        await using var w = await SpecWorld.TwoSites();
        var (siteB, first, head) = await FirstInstanceWithAStream(w);
        var second = await SeedAgainAndAsk(w);
        await w.Act(new StartInstance(w.B));

        var pulled = await w.Pull(w.A, w.B);

        AssertAllApplied(pulled, head);
        Assert.Empty((await w.Report(w.A)).ActiveAlerts(AlertKind.ChangeRejected));
        await AssertRetiredAt(w, siteB, first, head);
        AssertCurrent(await w.Replication(w.A), siteB, second);
    }

    // The row's transaction brings the row alone: A pulls B's first stream through its first change,
    // so the merge retires B's first incarnation with a fence of one, which is the received cursor
    // that transaction commits and never below it. At A's next pull from the old instance, the
    // instance finds its incarnation retired in A's request and fences itself at all it wrote before
    // it answers (I-8); A merges that fence and applies the rest, with no rejection and no alert.
    // Fails without the fix: the fence was zero, below the received cursor of one. (A pull with a
    // batch limit of one, which also brings the row alone, cannot be driven here: within one pull the
    // harness takes a rejected change as reached and asks again for what it was given.)
    [Fact]
    public async Task A_transaction_that_brings_the_row_alone_sets_the_fence_at_its_received_cursor()
    {
        await using var w = await SpecWorld.TwoSites();
        var (siteB, first, head) = await FirstInstanceWithAStream(w);
        var second = await SeedAgainAndAsk(w);
        await w.Act(new StartInstance(w.B));
        var stream = new OriginStream(siteB, first);
        var row = (await w.Log(w.B)).Changes.Single(c => c.Envelope.Coordinates.Stream == stream && c.Envelope.Coordinates.Sequence == new Sequence(1)).Ref;

        var through = await w.PullThrough(w.A, w.B, row);

        Assert.Single(through.Delivered);
        Assert.Equal(new Sequence(1), (await w.Replication(w.A)).Cursors[stream].Received);
        await AssertRetiredAt(w, siteB, first, 1);
        AssertCurrent(await w.Replication(w.A), siteB, second);

        var pulled = await w.Pull(w.A, w.B);

        Assert.True(pulled.ResponderFenced, "The old instance finds its incarnation retired in A's request and fences itself.");
        Assert.Equal(ReadOnlyReason.IncarnationRetired, (await w.Replication(w.B)).ReadOnly);
        Assert.All(pulled.Delivered, d => Assert.NotEqual(DispositionKind.Rejected, d.Disposition?.Kind));
        await AssertRetiredAt(w, siteB, first, head);
        Assert.Equal(new Sequence(head), (await w.Replication(w.A)).Cursors[stream].Received);
        Assert.Empty((await w.Report(w.A)).ActiveAlerts(AlertKind.ChangeRejected));
    }

    // Two kept reports, of two later instances, then the old instance's own at the pull: each is
    // merged in the order it came. B#2's incarnation, current after the first, is retired by the
    // second, whose B#3 is current at the end; B's first incarnation is retired at all it wrote.
    // Fails without the fix, as the first case does.
    [Fact]
    public async Task Every_kept_report_is_merged_in_order_at_the_end_of_the_rows_transaction()
    {
        await using var w = await SpecWorld.TwoSites();
        var (siteB, first, head) = await FirstInstanceWithAStream(w);
        var second = await SeedAgainAndAsk(w);
        var third = await SeedAgainAndAsk(w);
        await w.Act(new StartInstance(w.B));

        var pulled = await w.Pull(w.A, w.B);

        AssertAllApplied(pulled, head);
        await AssertRetiredAt(w, siteB, first, head);
        await AssertRetiredAt(w, siteB, second, 0);
        AssertCurrent(await w.Replication(w.A), siteB, third);
        Assert.Empty((await w.Report(w.A)).ActiveAlerts(AlertKind.ChangeRejected));
    }

    // The row released from the buffer by another transaction. B's site is seeded from A on a clock
    // two hours ahead (B#2), which creates B's row anew in its own stream, and B#2 writes until its
    // stream holds three changes or more; it is seeded again three hours ahead (B#3), which asks A.
    // B#2 is started again and A pulls its stream: all of it waits at A for skew, received. A accepts
    // B's skew, and the write that releases the row merges what was kept at its end: B#2's
    // incarnation is retired at all it wrote. Passes without the fix too: the changes were counted as
    // received when they were buffered.
    [Fact]
    public async Task A_row_released_by_the_skew_override_merges_what_was_kept_at_the_end_of_that_write()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteB = (await w.Replication(w.B)).Site;
        var older = (await w.Act(new SeedSite(await w.ExportSeed(w.A), w.B) { WallClockOffset = TimeSpan.FromHours(2) })).Instance;
        var stream = await w.CurrentStream(older);
        while (await HeadAt(w, older, stream) < 3)
        {
            await w.ActAssertCommitted(new CreateLabel(older, w.Admin, $"label-{await HeadAt(w, older, stream)}"));
        }

        var head = await HeadAt(w, older, stream);
        var later = (await w.Act(new SeedSite(await w.ExportSeed(w.A), w.B) { WallClockOffset = TimeSpan.FromHours(3) })).Instance;
        await w.Pull(later, w.A);
        var current = (await w.Replication(later)).CurrentIncarnation;
        await w.Act(new StartInstance(older));
        await w.Pull(w.A, older);
        AssertSetup(!(await w.Registers(w.A)).SiteRows.ContainsKey(siteB), "B's row to wait at A for skew");

        await w.ActAssertCommitted(new AcceptSkew(w.A, w.Admin, w.B));

        await AssertRetiredAt(w, siteB, stream.Incarnation, head);
        AssertCurrent(await w.Replication(w.A), siteB, current);
        Assert.Equal(new Sequence(head), (await w.Replication(w.A)).Cursors[stream].Received);
        Assert.Empty((await w.Report(w.A)).ActiveAlerts(AlertKind.ChangeRejected));
    }

    // The control: no later instance asked A, so only the old instance's own report is kept, at the
    // pull. Its stream is applied whole and its incarnation is current at A, nothing retired.
    [Fact]
    public async Task With_no_later_instance_reported_the_stream_is_applied_and_its_incarnation_is_current()
    {
        await using var w = await SpecWorld.TwoSites();
        var (siteB, first, head) = await FirstInstanceWithAStream(w);

        var pulled = await w.Pull(w.A, w.B);

        AssertAllApplied(pulled, head);
        var row = (await w.Registers(w.A)).SiteRows[siteB];
        Assert.Equal(first, row.CurrentIncarnation);
        Assert.Empty(row.RetiredIncarnations);
        Assert.Empty((await w.Report(w.A)).ActiveAlerts(AlertKind.ChangeRejected));
    }

    /// <summary>B writes until its stream holds three changes, its row the first; A holds no row of B.</summary>
    private static async Task<(SiteId Site, IncarnationId First, long Head)> FirstInstanceWithAStream(SpecWorld w)
    {
        var stream = await w.CurrentStream(w.B);
        while (await Head(w, stream) < 3)
        {
            await w.ActAssertCommitted(new CreateLabel(w.B, w.Admin, $"label-{await Head(w, stream)}"));
        }

        var head = await Head(w, stream);
        AssertSetup(head == 3, "B's stream to hold three changes");
        AssertSetup(!(await w.Registers(w.A)).SiteRows.ContainsKey(stream.Site), "A to hold no row of B's site");
        return (stream.Site, stream.Incarnation, head);
    }

    /// <summary>B's site is seeded again from A a minute later; the new instance asks A for changes. Returns its incarnation.</summary>
    private static async Task<IncarnationId> SeedAgainAndAsk(SpecWorld w)
    {
        await w.Elapse(TimeSpan.FromMinutes(1));
        var seeded = (await w.SeedFrom(w.A, w.B)).Instance;
        await w.Pull(seeded, w.A);
        AssertSetup(!(await w.Registers(w.A)).SiteRows.ContainsKey((await w.Replication(seeded)).Site), "A to hold no row of B's site");
        return (await w.Replication(seeded)).CurrentIncarnation;
    }

    private static Task<long> Head(SpecWorld w, OriginStream stream) => HeadAt(w, w.B, stream);

    private static async Task<long> HeadAt(SpecWorld w, SiteRef instance, OriginStream stream) =>
        (await w.Log(instance)).Changes.Where(c => c.Envelope.Coordinates.Stream == stream).Select(c => c.Envelope.Coordinates.Sequence.Value).DefaultIfEmpty(0).Max();

    private static void AssertAllApplied(DeliveryReport pulled, long head)
    {
        Assert.Equal(head, pulled.Delivered.Count);
        Assert.All(pulled.Delivered, d => Assert.NotEqual(DispositionKind.Rejected, d.Disposition?.Kind));
    }

    private static async Task AssertRetiredAt(SpecWorld w, SiteId site, IncarnationId incarnation, long fence)
    {
        var row = (await w.Registers(w.A)).SiteRows[site];
        Assert.True(row.RetiredIncarnations.TryGetValue(incarnation, out var held), $"{incarnation} is retired in A's row of B.");
        Assert.Equal(new Sequence(fence), held);
        var cursor = (await w.Replication(w.A)).Cursors.TryGetValue(new OriginStream(site, incarnation), out var c) ? c.Received : Sequence.Zero;
        Assert.True(held >= cursor, $"The fence {held} is not below A's received cursor {cursor} (I-3).");
    }

    private static void AssertCurrent(ReplicationState replication, SiteId site, IncarnationId incarnation) =>
        Assert.Contains(replication.Incarnations, i => i.Site == site && i.Incarnation == incarnation && i.IsCurrent);

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
