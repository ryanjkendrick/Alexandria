using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_8;

// Rules T-2 (one transaction, one HLC) and T-3 (an HLC is total and is never altered) once rows and
// the exchange exist: case C-118 (P0-9). The test that a change deferred for skew does not move the
// receiver's clock needs T-4, and is attached to case C-002 (T-3, T-4). The single-site statements
// of T-3 are with C-001 (CommitOrderTests).
public sealed class HlcTests
{
    // ---- C-118 ------------------------------------------------------------------------------

    [CaseFact("C-118", "T-2", "T-3")]
    public async Task C118_one_transaction_stamps_every_change_register_and_field_it_writes_with_one_hlc_at_the_origin_and_the_peer()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var created = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"));
        var project = created.Value;
        var other = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "two", "Two"))).Value;
        var page = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"));
        var moved = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Moved", "Text"));
        var update = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page.Value.Page) { Title = "Renamed", Position = "b" });
        var move = await w.ActAssertCommitted(new Move(w.A, w.Admin, moved.Value.Page, other) { WithDescendants = false });
        var user = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Member")))).Value;
        var member = await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(other, user, ProjectRole.Editor)));

        AssertOneHlc(created.Changes, created.Hlc);
        AssertOneHlc(page.Changes, page.Hlc);
        AssertOneHlc(update.Changes, update.Hlc);
        AssertOneHlc(move.Changes, move.Hlc);
        AssertOneHlc(member.Changes, member.Hlc);
        Assert.Equal(2, page.Changes.Count);
        Assert.Equal(2, member.Changes.Count);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var r = await w.Registers(site);
            var projectView = r.Projects[project.Id];
            Assert.Equal(created.Hlc, projectView.RequestedKey.Hlc);
            Assert.Equal(created.Hlc, projectView.Name.Hlc);
            Assert.Equal(created.Hlc, projectView.Visibility.Hlc);

            var pageView = r.Pages[page.Value.Page.Id];
            Assert.Equal(page.Hlc, r.Revisions[page.Value.Revision.Id].Hlc);
            Assert.Equal(page.Hlc, pageView.ProjectId.Hlc);
            Assert.Equal(page.Hlc, pageView.RequestedParent.Hlc);
            Assert.Equal(update.Hlc, pageView.Title.Hlc);
            Assert.Equal(update.Hlc, pageView.Position.Hlc);

            var movedView = r.Pages[moved.Value.Page.Id];
            Assert.Equal(new Register<EntityRef>(other, move.Hlc!.Value), movedView.ProjectId);
            Assert.Equal(move.Hlc, movedView.RequestedParent.Hlc);

            Assert.Equal(member.Hlc, r.Relations[member.Value.Id].Role?.Hlc);
            var audit = Assert.Single(r.AuditEvents.Values, e => e.Origin == member.Changes[1].Coordinates);
            Assert.Equal(member.Hlc, audit.Hlc);

            var log = await w.Log(site);
            foreach (var change in created.Changes.Concat(page.Changes).Concat(update.Changes).Concat(move.Changes).Concat(member.Changes))
            {
                Assert.Equal(change.Hlc, Assert.Single(log.Changes, c => c.Ref.Id == change.Id).Envelope.Hlc);
            }
        }

        await w.AssertRegistersEqual(w.A, w.B);
    }

    [CaseFact("C-118", "T-3")]
    public async Task C118_a_receivers_clock_advances_with_every_received_change_that_passed_the_skew_check_whether_applied_or_buffered()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Attachment, OperationKind.Create));

        await w.Skew(w.A, TimeSpan.FromSeconds(30));
        var a = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "from the faster site" });
        var x = await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "notes.txt", "Notes"));
        var pull = await w.Pull(w.B, w.A);

        pull.Got(a.Last()).AssertDisposition(ChangeDisposition.Applied, "A's update at B").AssertMovedClock(true);
        pull.Got(x.Last()).AssertBuffered(BufferReason.UnknownOperation, "A's attachment at B").AssertMovedClock(true);
        Assert.True((await w.Replication(w.B)).LastHlc >= x.Hlc, "T-3: B's clock advanced to the HLC of the buffered change.");

        var y = await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Position = "from the slower site" });
        Assert.True(y.Hlc > x.Hlc, "T-3: B's next write is stamped above every change it accepted, though its wall clock is behind.");

        await w.SetBuild(w.B, SiteBuild.Current);
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    [CaseFact("C-118", "T-3")]
    public async Task C118_a_received_change_that_is_superseded_has_still_passed_the_skew_check_and_counts_as_moving_the_clock()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Cut(w.A, w.B);

        var a = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "older" });
        await w.Elapse(TimeSpan.FromSeconds(1));
        await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Title = "newer" });
        await w.Heal(w.A, w.B);

        (await w.Pull(w.B, w.A)).Got(a.Last())
            .AssertDisposition(ChangeDisposition.Superseded, "A's older title at B")
            .AssertMovedClock(true);
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    [CaseFact("C-118", "T-3")]
    public async Task C118_an_hlc_once_assigned_is_never_altered_on_the_change_or_the_row_when_the_receiver_advances_its_clock()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();

        await w.Skew(w.A, TimeSpan.FromSeconds(30));
        var a = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "stamped ahead" });
        var revision = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "Second"));
        await w.Pull(w.B, w.A);

        var atB = await w.Registers(w.B);
        Assert.Equal(new Register<string>("stamped ahead", a.Hlc!.Value), atB.Pages[page.Id].Title);
        Assert.Equal(revision.Hlc, atB.Revisions[revision.Value.Id].Hlc);
        var stored = await w.StoredChange(w.B, a.Last());
        Assert.NotNull(stored);
        Assert.Equal(a.Last().Hlc, stored.Envelope.Hlc);

        var b = await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Position = "later" });
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.Equal(new Register<string>("stamped ahead", a.Hlc!.Value), registers.Pages[page.Id].Title);
            Assert.Equal(new Register<string>("later", b.Hlc!.Value), registers.Pages[page.Id].Position);
            Assert.Equal(revision.Hlc, registers.Revisions[revision.Value.Id].Hlc);
        }

        Assert.Equal(b.Last().Hlc, (await w.StoredChange(w.A, b.Last()))?.Envelope.Hlc);
        await w.AssertRegistersEqual(w.A, w.B);
    }

    // ---- T-3, on C-002 ----------------------------------------------------------------------

    [CaseFact("C-002", "T-3")]
    public async Task T3_a_change_deferred_for_skew_does_not_move_the_receivers_clock_so_its_next_write_is_stamped_below_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();

        await w.Skew(w.A, TimeSpan.FromSeconds(90));
        var a = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "from the fast site" });
        var lastBefore = (await w.Replication(w.B)).LastHlc;
        (await w.Pull(w.B, w.A)).Got(a.Last())
            .AssertBuffered(BufferReason.ClockSkew, "A's update at B")
            .AssertMovedClock(false);

        Assert.Equal(lastBefore, (await w.Replication(w.B)).LastHlc);
        var b = await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Position = "from the receiver" });
        Assert.True(b.Hlc < a.Hlc, "T-3: only a change that passed the skew check moves the clock.");
    }

    private static void AssertOneHlc(ValueList<ChangeRef> changes, Hlc? hlc)
    {
        Assert.NotNull(hlc);
        Assert.NotEmpty(changes);
        Assert.All(changes, c => Assert.Equal(hlc, c.Hlc));
    }
}
