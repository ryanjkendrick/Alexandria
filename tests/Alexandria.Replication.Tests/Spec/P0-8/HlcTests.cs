using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_8;

// Rule T-3 (an HLC is total and is never altered), attached to case C-002, the one case that lists
// it; and rule T-7 (the HLC is not a date: lag is read from wall-clock fields and is never
// negative), attached to case C-061.
public sealed class HlcTests
{
    // ---- T-3, on C-002 ---------------------------------------------------------------------

    [CaseFact("C-002", "T-3")]
    public async Task T3_every_hlc_names_the_site_and_incarnation_that_stamped_it_and_no_two_transactions_share_one()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Cut(w.A, w.B);

        // No time passes between these writes, at either site.
        var a1 = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "a1" });
        var a2 = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Position = "a2" });
        var b1 = await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Title = "b1" });

        var atA = await w.Replication(w.A);
        var atB = await w.Replication(w.B);
        foreach (var hlc in new[] { a1.Hlc!.Value, a2.Hlc!.Value })
        {
            Assert.Equal(atA.Site, hlc.Site);
            Assert.Equal(atA.CurrentIncarnation, hlc.Incarnation);
        }

        Assert.Equal(atB.Site, b1.Hlc!.Value.Site);
        Assert.Equal(atB.CurrentIncarnation, b1.Hlc!.Value.Incarnation);
        Assert.True(a2.Hlc > a1.Hlc, "T-3: two transactions at one site in the same millisecond still have distinct, ordered HLCs.");
        Assert.NotEqual(a1.Hlc, b1.Hlc);
        Assert.NotEqual(a2.Hlc, b1.Hlc);

        await w.Heal(w.A, w.B);
        await w.AssertFreshOk(w.A, w.B);
    }

    [CaseFact("C-002", "T-3")]
    public async Task T3_a_receivers_clock_advances_with_every_received_change_that_passed_the_skew_check_whether_applied_or_buffered()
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
        Assert.True(y.Hlc > x.Hlc, "T-3: B's next write is stamped above every change it received, though its wall clock is behind.");

        await w.SetBuild(w.B, SiteBuild.Current);
        await w.AssertFreshOk(w.A, w.B);
    }

    [CaseFact("C-002", "T-3")]
    public async Task T3_a_received_change_that_is_superseded_has_still_passed_the_skew_check_and_counts_as_moving_the_clock()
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
        await w.AssertFreshOk(w.A, w.B);
    }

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

    [CaseFact("C-002", "T-3")]
    public async Task T3_an_hlc_once_assigned_is_never_altered_on_the_change_or_the_row_when_the_receiver_advances_its_clock()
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
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- T-7, on C-061 ---------------------------------------------------------------------

    [CaseFact("C-061", "T-7")]
    public async Task T7_lag_is_the_receivers_wall_clock_less_the_creation_time_of_the_change_at_the_applied_watermark()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();

        var x = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "x" });
        await w.Elapse(TimeSpan.FromMinutes(10));
        (await w.Pull(w.B, w.A)).Got(x.Last()).AssertDisposition(ChangeDisposition.Applied, "A's update at B");

        var stored = await w.StoredChange(w.B, x.Last());
        Assert.NotNull(stored);
        var lag = (await w.Report(w.B)).Lag[await w.CurrentStream(w.A)];
        Assert.Equal((await w.Replication(w.B)).Clocks.WallClock - stored.Envelope.CreatedAt, lag);
        Assert.Equal(TimeSpan.FromMinutes(10), lag);
    }

    [CaseFact("C-061", "T-7")]
    public async Task T7_lag_is_read_from_the_creation_time_on_the_wall_clock_and_not_from_the_physical_component_of_the_hlc()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();

        // B's clock is thirty seconds fast, within the bound; A takes its HLC from B's change, so A's
        // next write is stamped thirty seconds ahead of A's own wall clock.
        await w.Skew(w.B, TimeSpan.FromSeconds(30));
        var z = await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Position = "from the faster site" });
        (await w.Pull(w.A, w.B)).Got(z.Last()).AssertDisposition(ChangeDisposition.Applied, "B's update at A");
        var wallAtWrite = (await w.Replication(w.A)).Clocks.WallClock;
        var y = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "stamped from the received HLC" });
        Assert.True(y.Hlc > z.Hlc, "T-3: A's clock advanced with B's change.");

        await w.Elapse(TimeSpan.FromMinutes(10));
        (await w.Pull(w.B, w.A)).Got(y.Last()).AssertDisposition(ChangeDisposition.Applied, "A's update at B");

        var stored = await w.StoredChange(w.B, y.Last());
        Assert.NotNull(stored);
        Assert.Equal(wallAtWrite, stored.Envelope.CreatedAt);
        var lag = (await w.Report(w.B)).Lag[await w.CurrentStream(w.A)];
        Assert.Equal((await w.Replication(w.B)).Clocks.WallClock - wallAtWrite, lag);
        Assert.Equal(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(30), lag);
    }

    [CaseFact("C-061", "T-7")]
    public async Task T7_lag_is_never_negative_when_the_creation_time_is_ahead_of_the_receivers_wall_clock()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();

        await w.Skew(w.A, TimeSpan.FromSeconds(30));
        var x = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "from the faster site" });
        (await w.Pull(w.B, w.A)).Got(x.Last()).AssertDisposition(ChangeDisposition.Applied, "A's update at B");

        var stored = await w.StoredChange(w.B, x.Last());
        Assert.NotNull(stored);
        Assert.True((await w.Replication(w.B)).Clocks.WallClock < stored.Envelope.CreatedAt, "The change was created ahead of B's wall clock.");
        Assert.Equal(TimeSpan.Zero, (await w.Report(w.B)).Lag[await w.CurrentStream(w.A)]);
    }
}
