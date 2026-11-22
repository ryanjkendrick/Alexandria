using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_9;

// Rule D-9 (unknown is buffered, never dropped; a purge of a removal version the receiver does not
// implement is an unknown operation; the purge check and the skew check come before it and the
// dependency check after it), with the order of D-7 where it places D-9.
// Cases: C-056 (D-9). The rule tests where the purge check meets D-9 need a purge and stubs
// (P0-13), so they are attached to cases of that package naming its rule: C-041 (X-1, X-2) with
// X-2, C-084 (X-2, X-1) with X-2 and C-043 (X-1) with X-1. The test that the purge check comes after
// admission is with them, on C-041.
public sealed class UnknownChangeTests
{
    private static readonly EntityRef NeverArrives =
        new(EntityKind.Page, new EntityId(Guid.Parse("0190a000-0000-7000-8000-00000000dead")));

    // ---- C-056 -----------------------------------------------------------------------------------

    [CaseFact("C-056", "D-9")]
    public async Task C056_a_change_with_an_operation_the_receiver_does_not_know_is_buffered_and_applied_after_the_upgrade()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Attachment, OperationKind.Create));

        var created = await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "content"));
        var later = new List<ChangeRef>();
        for (var i = 1; i <= 5; i++)
        {
            later.Add((await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = $"title {i}" })).Last());
        }

        var report = await w.Pull(w.B, w.A);
        report.Got(created.Last()).AssertBuffered(BufferReason.UnknownOperation, "the attachment at B").AssertMovedClock(true, "the attachment at B");
        var cursor = Assert.IsType<StreamCursor>((await w.Replication(w.B)).CursorOf(await w.CurrentStream(w.A)));
        Assert.Equal(later[^1].Coordinates.Sequence, cursor.Received);
        foreach (var change in later)
        {
            report.Got(change).AssertDisposition(ChangeDisposition.Applied, "a later write at B");
        }

        Assert.False((await w.Registers(w.B)).Attachments.ContainsKey(created.Value.Id), "D-9: a change of an unknown type is not applied.");

        await w.SetBuild(w.B, SiteBuild.Current);
        (await w.Pull(w.B, w.A)).FromBufferOf(created.Last()).AssertDisposition(ChangeDisposition.Applied, "the attachment after the upgrade");
        (await w.Replication(w.B)).AssertBufferEmpty();
        Assert.True((await w.Registers(w.B)).Attachments.ContainsKey(created.Value.Id));
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    // ---- C-056: rule tests of D-9 ----------------------------------------------------------------

    [CaseFact("C-056", "D-9")]
    public async Task C056_an_unknown_type_is_judged_before_dependencies_so_a_change_both_unknown_and_missing_a_dependency_waits_as_unknown()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "content"))).Last();
        await w.Settle();
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Attachment, OperationKind.Create));

        var report = await w.DeliverForged(w.B, attachment, new Forgery.ExtraDependency(NeverArrives));

        Assert.Single(report.Delivered).AssertBuffered(BufferReason.UnknownOperation, "a forged attachment that also needs an absent page");
    }

    [CaseFact("C-056", "D-9")]
    public async Task C056_changes_that_depend_on_a_change_of_unknown_type_wait_for_it_and_all_apply_after_the_upgrade()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Project, OperationKind.Create));

        var project = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"));
        var page = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project.Value, "Page", "Text"));
        var report = await w.Pull(w.B, w.A);

        report.Got(project.Last()).AssertBuffered(BufferReason.UnknownOperation, "the project at B");
        report.Got(page.Changes[0]).AssertBuffered(BufferReason.MissingDependencies, "the page of the unknown project at B");
        Assert.Equal(new ValueSet<EntityRef>([project.Value]), (await w.Replication(w.B)).AssertBufferHolds(page.Changes[0], BufferReason.MissingDependencies).MissingDependencies);

        await w.SetBuild(w.B, SiteBuild.Current);
        var after = await w.Pull(w.B, w.A);
        after.FromBufferOf(project.Last()).AssertDisposition(ChangeDisposition.Applied, "the project after the upgrade");
        after.FromBufferOf(page.Changes[0]).AssertDisposition(ChangeDisposition.Applied, "the page after the upgrade");
        after.FromBufferOf(page.Changes[1]).AssertDisposition(ChangeDisposition.Applied, "the first revision after the upgrade");
        (await w.Replication(w.B)).AssertBufferEmpty();
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    [CaseFact("C-056", "D-9")]
    public async Task C056_buffered_changes_of_an_unknown_type_apply_in_sequence_order_after_the_upgrade()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Page, OperationKind.Update));

        var first = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "first" })).Last();
        var second = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "second" })).Last();
        await w.Pull(w.B, w.A);
        await w.SetBuild(w.B, SiteBuild.Current);
        var report = await w.Pull(w.B, w.A);

        report.FromBufferOf(first).AssertDisposition(ChangeDisposition.Applied, "the first title, applied before the second (D-7)");
        report.FromBufferOf(second).AssertDisposition(ChangeDisposition.Applied, "the second title");
        Assert.Equal(new Register<string>("second", second.Hlc), (await w.Registers(w.B)).Pages[page.Id].Title);
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    [CaseFact("C-056", "D-9")]
    public async Task C056_a_change_buffered_as_unknown_survives_a_restart_of_the_receiver()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Attachment, OperationKind.Create));
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "content"))).Last();
        await w.Pull(w.B, w.A);

        await w.StopInstance(w.B);
        await w.StartInstance(w.B);

        (await w.Replication(w.B)).AssertBufferHolds(attachment, BufferReason.UnknownOperation);
        await w.SetBuild(w.B, SiteBuild.Current);
        (await w.Pull(w.B, w.A)).FromBufferOf(attachment).AssertDisposition(ChangeDisposition.Applied, "the attachment after the restart and the upgrade");
    }

    [CaseFact("C-056", "D-9")]
    public async Task C056_a_change_buffered_as_unknown_has_passed_the_skew_check_and_moves_the_receivers_clock()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Attachment, OperationKind.Create));
        await w.Skew(w.A, TimeSpan.FromSeconds(30));

        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "content"))).Last();
        (await w.Pull(w.B, w.A)).Got(attachment).AssertBuffered(BufferReason.UnknownOperation).AssertMovedClock(true);

        var lastHlc = (await w.Replication(w.B)).LastHlc;
        Assert.True(lastHlc >= attachment.Hlc, $"D-7: the clock moves with every change that passed the skew check (T-3); B's HLC is {lastHlc}, the change's {attachment.Hlc}.");
    }

    // ---- P0-13 cases: rule tests where the purge check meets D-9 and admission --------------------

    [CaseFact("C-041", "X-2")]
    public async Task C041_a_change_whose_purge_scope_is_purged_is_a_no_op_and_is_not_buffered_as_unknown()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Page, OperationKind.Update));
        await w.Cut(w.A, w.B);

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), "shared by mistake"));
        var late = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "late" })).Last();
        await w.Heal(w.A, w.B);

        (await w.Pull(w.B, w.A)).Got(late).AssertDisposition(ChangeDisposition.NoOpPurged, "A's late update of the purged page at B").AssertMovedClock(false);
        (await w.Replication(w.B)).AssertBufferEmpty();
    }

    [CaseFact("C-084", "X-2")]
    public async Task C084_a_stub_is_a_no_op_even_when_its_type_is_unknown_to_the_receiver()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Page, OperationKind.Update));

        var update = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "before the purge" })).Last();
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "shared by mistake"))).Changes[0];
        var report = await w.Pull(w.B, w.A);

        report.Got(update).AssertDisposition(ChangeDisposition.NoOpStub, "the stubbed update at B").AssertMovedClock(false);
        report.Got(purge).AssertDisposition(ChangeDisposition.Applied, "the purge at B");
        (await w.Replication(w.B)).AssertBufferEmpty();
    }

    [CaseFact("C-043", "X-1")]
    public async Task C043_a_receiver_that_implements_a_higher_removal_version_applies_a_purge_of_a_lower_one()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.SetBuild(w.B, Builds.Removal(EntityKind.Page, 2));

        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "shared by mistake"))).Changes[0];

        (await w.Pull(w.B, w.A)).Got(purge).AssertDisposition(ChangeDisposition.Applied, "a purge of removal version 1 at a site implementing 2");
        var registers = await w.Registers(w.B);
        Assert.True(registers.PurgeSet.ContainsKey(page.Id));
        Assert.False(registers.Pages.ContainsKey(page.Id));
    }

    [CaseFact("C-041", "X-2")]
    public async Task C041_admission_comes_before_the_purge_check_so_a_forgery_at_held_coordinates_of_a_purged_entitys_change_is_rejected_for_reused_coordinates()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var update = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "before the purge" })).Last();
        await w.Settle();
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "shared by mistake"));
        await w.Settle();

        var forged = Assert.Single((await w.DeliverForged(w.B, update, new Forgery.ReusedCoordinates())).Delivered);

        forged.AssertDisposition(
                ChangeDisposition.Rejected(RejectionReason.CoordinatesReused),
                "a forgery at the coordinates of a stored change whose page is purged")
            .AssertMovedClock(false, "a change turned away at admission");
        Assert.Contains((await w.Report(w.B)).AssertAlertActive(AlertKind.ChangeRejected), a => a.Changes.Contains(forged.Change));
    }
}
