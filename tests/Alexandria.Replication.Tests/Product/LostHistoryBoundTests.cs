using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// The reports of D-10 at the bound: each is raised one tick of running time past the bound and not
// one tick short of it, measured from when the change began to wait for what it waits for, or from
// when the stub was stored; and a stub whose purge waits in the buffer is reported with that purge.
public sealed class LostHistoryBoundTests
{
    private static readonly TimeSpan Bound = new ReplicationSettings().LostHistoryBound;
    private static readonly TimeSpan Tick = TimeSpan.FromTicks(1);
    private static readonly EntityRef NeverArrives = new(EntityKind.Page, new EntityId(Guid.Parse("0190a000-0000-7000-8000-00000000d10a")));
    private static readonly EntityRef HeadNeverArrives = new(EntityKind.PageRevision, new EntityId(Guid.Parse("0190a000-0000-7000-8000-00000000d10b")));

    // D-10 (pins the bound of lost history, in running time from the buffering, and its subjects):
    // a change waiting for a page that never arrives, after a day of running first.
    [Fact]
    public async Task A_change_waiting_for_a_missing_dependency_is_lost_history_one_tick_past_the_bound_and_not_one_tick_short()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var x = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "x" })).Last();
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(1));
        var forged = Assert.Single((await w.DeliverForged(w.B, x, new Forgery.ExtraDependency(NeverArrives))).Delivered);
        forged.AssertBuffered(BufferReason.MissingDependencies, "setup: x again, waiting for a page that never arrives");

        await w.Elapse(w.B, Bound - Tick);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.LostHistory);

        await w.Elapse(w.B, Tick + Tick);
        var lost = (await w.Report(w.B)).AssertAlertActive(AlertKind.LostHistory);
        Assert.Equal(new HashSet<EntityRef> { NeverArrives }, lost.SelectMany(a => a.Subjects).ToHashSet());
        Assert.Equal(new HashSet<ChangeId> { forged.Change.Id }, lost.SelectMany(a => a.Changes).Select(c => c.Id).ToHashSet());
    }

    // D-10 for a delete (pins that a delete waiting for a head it observed is reported as any other
    // dependency): A's delete of p again, observing besides a revision that never arrives.
    [Fact]
    public async Task A_delete_waiting_for_a_head_it_observed_is_lost_history_past_the_bound()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var delete = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, page))).Last();
        await w.Settle();
        var forged = Assert.Single((await w.DeliverForged(w.B, delete, new Forgery.ExtraDependency(HeadNeverArrives))).Delivered);
        forged.AssertBuffered(BufferReason.MissingDependencies, "setup: the delete again, observing a head that never arrives");

        await w.Elapse(w.B, Bound - Tick);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.LostHistory);

        await w.Elapse(w.B, Tick + Tick);
        var lost = (await w.Report(w.B)).AssertAlertActive(AlertKind.LostHistory);
        Assert.Contains(HeadNeverArrives, lost.SelectMany(a => a.Subjects));
        Assert.Contains(lost.SelectMany(a => a.Changes), c => c.Id == forged.Change.Id);
    }

    // D-10 (pins the report of a wait on a purge buffered as unknown, at the bound): the recipe of
    // C-101, r2 waiting for r1, whose purge B's build cannot apply.
    [Fact]
    public async Task A_change_waiting_for_an_entity_whose_purge_is_buffered_as_unknown_is_reported_with_it_one_tick_past_the_bound()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.SetBuild(w.A, Builds.Removal(EntityKind.PageRevision, 2));
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Cut(w.A, w.B);
        var r1 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "r1"));
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r1.Value), "removed"))).Changes[0];
        var r2 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r1.Value, "r2"));
        await w.Heal(w.A, w.B);
        var pull = await w.Pull(w.B, w.A);
        pull.Got(r2.Changes[0]).AssertBuffered(BufferReason.MissingDependencies, "setup: r2 at B, waiting for r1");
        pull.Got(purge).AssertBuffered(BufferReason.UnknownOperation, "setup: the purge of removal version 2 at B");

        await w.Elapse(w.B, Bound - Tick);
        var before = await w.Report(w.B);
        before.AssertNoActiveAlert(AlertKind.WaitingForUnknownPurge);
        before.AssertNoActiveAlert(AlertKind.StubWithoutPurge);
        Assert.DoesNotContain(before.AssertAlertActive(AlertKind.BufferedUnknown).SelectMany(a => a.Changes), c => c.Id == r1.Changes[0].Id);

        await w.Elapse(w.B, Tick + Tick);
        var after = await w.Report(w.B);
        var waiting = after.AssertAlertActive(AlertKind.WaitingForUnknownPurge).SelectMany(a => a.Changes).Select(c => c.Id).ToHashSet();
        Assert.Equal(new HashSet<ChangeId> { r2.Changes[0].Id, purge.Id }, waiting);
        Assert.Contains(after.AssertAlertActive(AlertKind.BufferedUnknown).SelectMany(a => a.Changes), c => c.Id == r1.Changes[0].Id);
        after.AssertNoActiveAlert(AlertKind.LostHistory);
        after.AssertNoActiveAlert(AlertKind.StubWithoutPurge);
    }

    // D-10 for stubs (pins the bound from the storing of the stubs, in running time): the recipe of
    // C-116, the instance that served the stubs stopped for good.
    [Fact]
    public async Task Stubs_no_purge_accounts_for_are_reported_one_tick_past_the_bound_and_not_one_tick_short()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var created = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"));
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(created.Value.Page), "removed"));
        await w.PullBatch(w.B, w.A, await w.CurrentStream(w.A), 2);
        await w.StopInstance(w.A);

        await w.Elapse(w.B, Bound - Tick);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.StubWithoutPurge);

        await w.Elapse(w.B, Tick + Tick);
        var stubs = (await w.Report(w.B)).AssertAlertActive(AlertKind.StubWithoutPurge);
        Assert.Equal(created.Changes.Select(c => c.Id).ToHashSet(), stubs.SelectMany(a => a.Changes).Select(c => c.Id).ToHashSet());
        Assert.Equal(new HashSet<EntityRef> { created.Value.Page, created.Value.Revision }, stubs.SelectMany(a => a.Subjects).ToHashSet());
    }

    // D-10 for stubs whose purge waits for skew (pins that they join that purge's alert at the bound,
    // and are never reported as unaccounted for meanwhile).
    [Fact]
    public async Task Stubs_whose_purge_is_deferred_for_skew_join_its_alert_one_tick_past_the_bound()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        await w.Skew(w.A, TimeSpan.FromHours(2));
        var created = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"));
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(created.Value.Page), "removed"))).Changes[0];
        (await w.Pull(w.B, w.A)).Got(purge).AssertBuffered(BufferReason.ClockSkew, "setup: the purge, two hours ahead");

        var stubs = created.Changes.Select(c => c.Id).ToHashSet();
        await w.Elapse(w.B, Bound - Tick);
        var before = await w.Report(w.B);
        before.AssertNoActiveAlert(AlertKind.StubWithoutPurge);
        var deferredBefore = before.AssertAlertActive(AlertKind.ClockSkewDeferred).SelectMany(a => a.Changes).Select(c => c.Id).ToHashSet();
        Assert.Contains(purge.Id, deferredBefore);
        Assert.False(deferredBefore.Overlaps(stubs), "D-10: no stub is reported before the bound.");

        await w.Elapse(w.B, Tick + Tick);
        var after = await w.Report(w.B);
        after.AssertNoActiveAlert(AlertKind.StubWithoutPurge);
        var deferredAfter = after.AssertAlertActive(AlertKind.ClockSkewDeferred).SelectMany(a => a.Changes).Select(c => c.Id).ToHashSet();
        Assert.Contains(purge.Id, deferredAfter);
        Assert.True(deferredAfter.IsSupersetOf(stubs), "D-10: past the bound the stubs are reported with the purge that waits for skew.");
    }
}
