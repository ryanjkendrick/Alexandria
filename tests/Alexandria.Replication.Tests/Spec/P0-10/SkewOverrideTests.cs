using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_10;

// Rules T-4 and T-6, case C-004, and the rule tests of T-6 beyond it, attached to C-004 (the case
// that exercises the override). The example test of C-004 is in Spec/Support/Examples; these build
// beside it: the override applies every deferred change of the origin unaltered and
// advances the receiver's HLC to them; it passes them the skew check and nothing else (an unknown
// operation is then buffered as unknown, and a change buffered for another reason is left as it
// was); by T-4's reference time the origin accepts the receiver's later writes without a second
// override even when its own wall clock has been put right; and the override is not a standing
// permission: a later change more than the bound past the receiver's reference time is deferred again.
public sealed class SkewOverrideTests
{
    private static readonly TimeSpan Bound = new ReplicationSettings().SkewBound;

    [CaseFact("C-004", "T-4", "T-6")]
    public async Task C004_the_override_applies_every_deferred_change_unaltered_and_advances_the_receivers_hlc_to_them()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var streamA = await w.CurrentStream(w.A);

        await w.Skew(w.A, TimeSpan.FromHours(1));
        var a1 = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "1" })).Last();
        var a2 = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Position = "z" })).Last();
        var a3 = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "3" })).Last();
        await w.Pull(w.B, w.A);
        var deferring = await w.Replication(w.B);
        foreach (var change in new[] { a1, a2, a3 })
        {
            deferring.AssertBufferHolds(change, BufferReason.ClockSkew);
        }

        await w.ActAssertCommitted(new AcceptSkew(w.B, w.Admin, w.A));

        foreach (var change in new[] { a1, a2, a3 })
        {
            (await w.Disposition(w.B, change)).AssertDisposition(ChangeDisposition.Applied, $"A's deferred change {change.Coordinates.Sequence} at B");
            var stored = (await w.StoredChange(w.B, change))!;
            Assert.True(stored.Envelope.Hlc == change.Hlc, "T-6: the override applies a deferred change as it is: its HLC is not altered.");
            Assert.Equal(change.Coordinates, stored.Envelope.Coordinates);
        }

        var registers = (await w.Registers(w.B)).Pages[page.Id];
        Assert.Equal(new Register<string>("3", a3.Hlc), registers.Title);
        Assert.Equal(new Register<string>("z", a2.Hlc), registers.Position);
        var accepted = await w.Replication(w.B);
        accepted.AssertBufferEmpty();
        Assert.True(AssertAppliedOf(accepted, streamA) >= a3.Coordinates.Sequence, "D-5: the watermark passes every change the override applied.");
        Assert.True(accepted.LastHlc >= a3.Hlc, "T-6: the override advances the receiver's HLC to the changes it applies, the last included.");
        var report = await w.Report(w.B);
        report.AssertAlertActive(AlertKind.SkewAccepted);
        report.AssertNoActiveAlert(AlertKind.ClockSkewDeferred);

        var audit = Assert.Single((await w.Registers(w.B)).AuditEvents.Values, e => e.Action == AuditActions.SkewAccepted);
        Assert.Equal(siteB, audit.Site);
        Assert.Equal(AuditClass.Administrative, audit.Class);

        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
        Assert.Single((await w.Registers(w.A)).AuditEvents.Values, e => e.Action == AuditActions.SkewAccepted);
    }

    [CaseFact("C-004", "T-4", "T-6")]
    public async Task C004_the_override_passes_deferred_changes_the_skew_check_and_nothing_else_so_an_unknown_one_waits_as_unknown_and_nothing_is_lost()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var streamA = await w.CurrentStream(w.A);
        var titleBefore = (await w.Registers(w.B)).Pages[page.Id].Title;
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Page, OperationKind.Update));

        // Buffered for another reason before any skew: an operation B does not know.
        var unknownBefore = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Position = "before" })).Last();
        (await w.Pull(w.B, w.A)).Got(unknownBefore).AssertBuffered(BufferReason.UnknownOperation, "setup: an unknown operation within the bound");

        await w.Skew(w.A, TimeSpan.FromHours(1));
        var known = (await w.ActAssertCommitted(new UpdateProject(w.A, w.Admin, project) { Name = "renamed" })).Last();
        var unknownAhead = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "after" })).Last();
        var pull = await w.Pull(w.B, w.A);
        pull.Got(known).AssertBuffered(BufferReason.ClockSkew, "setup: a known change an hour ahead");
        pull.Got(unknownAhead).AssertBuffered(BufferReason.ClockSkew, "setup: an unknown operation an hour ahead, judged for skew first");

        await w.ActAssertCommitted(new AcceptSkew(w.B, w.Admin, w.A));

        (await w.Disposition(w.B, known)).AssertDisposition(ChangeDisposition.Applied, "the known deferred change at B");
        Assert.Equal(new Register<string>("renamed", known.Hlc), (await w.Registers(w.B)).Projects[project.Id].Name);
        var accepted = await w.Replication(w.B);
        accepted.AssertBufferHolds(unknownAhead, BufferReason.UnknownOperation);
        accepted.AssertBufferHolds(unknownBefore, BufferReason.UnknownOperation);
        Assert.DoesNotContain(accepted.Buffer, e => e.Reason == BufferReason.ClockSkew);
        Assert.True(accepted.LastHlc >= unknownAhead.Hlc, "T-6: every deferred change passed the skew check under the override, so the clock advances to the last of them.");
        Assert.True(AssertAppliedOf(accepted, streamA) < unknownBefore.Coordinates.Sequence, "D-5: a change still buffered as unknown holds the watermark.");
        Assert.Equal(titleBefore, (await w.Registers(w.B)).Pages[page.Id].Title);

        await w.SetBuild(w.B, SiteBuild.Current);
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
        Assert.Equal(new Register<string>("after", unknownAhead.Hlc), (await w.Registers(w.B)).Pages[page.Id].Title);
    }

    [CaseFact("C-004", "T-4", "T-6")]
    public async Task C004_an_origin_whose_wall_clock_was_put_right_accepts_the_receivers_later_writes_without_a_second_override()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();

        await w.Skew(w.A, TimeSpan.FromHours(1));
        var a = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "a" })).Last();
        (await w.Pull(w.B, w.A)).Got(a).AssertBuffered(BufferReason.ClockSkew, "setup: A's write at B");

        // A's wall clock is put right; its HLC is never moved back (T-3, T-5).
        await w.Clock(w.A, new ClockStep.JumpWallClock(-TimeSpan.FromHours(1)));
        await w.ActAssertCommitted(new AcceptSkew(w.B, w.Admin, w.A));

        var b = (await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Title = "b" })).Last();
        Assert.True(b.Hlc > a.Hlc, "T-6: after the override the receiver stamps after the changes it accepted.");
        var atA = await w.Replication(w.A);
        AssertSetup(
            b.Hlc.PhysicalMilliseconds - atA.Clocks.WallClock.ToUnixTimeMilliseconds() > Bound.TotalMilliseconds,
            "B's write is beyond the bound of A's wall clock, so only the last-HLC term of A's reference time admits it");

        (await w.Pull(w.A, w.B)).Got(b).AssertDisposition(ChangeDisposition.Applied, "B's write at A, without a second override").AssertMovedClock(true);
        (await w.Replication(w.A)).AssertBufferEmpty();
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.ClockSkewDeferred);

        // A keeps stamping from its last HLC, and B, whose clock is now there, takes that at once too.
        var a2 = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Position = "x" })).Last();
        (await w.Pull(w.B, w.A)).Got(a2).AssertDisposition(ChangeDisposition.Applied, "A's later write at B");

        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.Equal(new Register<string>("b", b.Hlc), registers.Pages[page.Id].Title);
            Assert.Equal(new Register<string>("x", a2.Hlc), registers.Pages[page.Id].Position);
            Assert.Single(registers.AuditEvents.Values, e => e.Action == AuditActions.SkewAccepted);
        }
    }

    [CaseFact("C-004", "T-4", "T-6")]
    public async Task C004_after_the_override_a_change_within_the_bound_of_the_receivers_hlc_is_accepted_and_one_more_than_the_bound_past_it_is_deferred_again()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;

        await w.Skew(w.A, TimeSpan.FromHours(1));
        var a1 = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "1" })).Last();
        (await w.Pull(w.B, w.A)).Got(a1).AssertBuffered(BufferReason.ClockSkew, "setup: A's write at B");
        await w.ActAssertCommitted(new AcceptSkew(w.B, w.Admin, w.A));

        var a2 = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "2" })).Last();
        (await w.Pull(w.B, w.A)).Got(a2).AssertDisposition(ChangeDisposition.Applied, "A's next write at B, within the bound of B's advanced HLC").AssertMovedClock(true);

        // Two minutes with no traffic: B's HLC stays where the override put it; A's clock runs on.
        await w.Elapse(TimeSpan.FromMinutes(2));
        var a3 = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "3" })).Last();
        var atB = await w.Replication(w.B);
        var reference = Math.Max(atB.Clocks.WallClock.ToUnixTimeMilliseconds(), atB.LastHlc!.Value.PhysicalMilliseconds);
        AssertSetup(a3.Hlc.PhysicalMilliseconds - reference > Bound.TotalMilliseconds, "A's write is more than the bound past B's reference time");

        (await w.Pull(w.B, w.A)).Got(a3).AssertBuffered(BufferReason.ClockSkew, "A's write after a quiet spell, beyond the bound again").AssertMovedClock(false);
        Assert.Contains((await w.Report(w.B)).AssertAlertActive(AlertKind.ClockSkewDeferred), alert => alert.Origin == siteA);
        Assert.Equal(new Register<string>("2", a2.Hlc), (await w.Registers(w.B)).Pages[page.Id].Title);
    }

    private static Sequence AssertAppliedOf(ReplicationState replication, OriginStream stream)
    {
        var cursor = replication.CursorOf(stream);
        Assert.NotNull(cursor);
        return cursor.Applied;
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the clocks did not move as the test arranged.");
}
