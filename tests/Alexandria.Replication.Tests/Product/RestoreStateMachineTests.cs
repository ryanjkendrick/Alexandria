using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// The restore state machine of P0-11 driven through the simulation, for what the specification
// tests do not reach: the restore of a restore, whose peer holds the second incarnation beyond the
// backup's head; an adoption refused as uncorroborated that later succeeds, and the observation of
// an instance loaded and not adopted; the override of T-6 on an instance that is replaying, for an
// incarnation of the site itself that it has retired; two streams at one receiver, one held for
// skew until a change of the other moves the receiver's clock; and the implicit dependency of an
// update on its own row, which a restore can deliver before the creation it follows.
public sealed class RestoreStateMachineTests
{
    // A#1 writes w1, is backed up (bk1), writes w2. A#2 is restored from bk1 and writes x1; it is
    // backed up (bk2) and writes x2 and x3, which B takes. A#3 is restored from bk2: its database
    // holds A#2's stream to x1 only, while B holds it to x3, so the fence of A#2's incarnation and
    // the high-water mark are B's head, above the cursor that starts at what the backup holds (I-7),
    // and the replay pulls x2 and x3 before A#3 opens. Three incarnations of one site end with one
    // current at both sites, and the two retired ones fenced at what B received of each.
    [Fact]
    public async Task A_restore_of_a_restore_retires_both_earlier_incarnations_at_what_the_peer_holds_and_pulls_the_gap_above_its_backup_before_it_opens()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var original = await w.CurrentStream(w.A);
        var bk1 = await w.TakeBackup(w.A);
        var w2 = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "w2" })).Last();
        await w.Settle();

        var a2 = await w.Restore(new RestoreBackup(bk1) { Rejoin = true });
        Assert.Equal(RestoreStep.Open, a2.Step);
        await w.Settle();
        var second = await w.CurrentStream(a2.Instance);
        var x1 = (await w.ActAssertCommitted(new UpdatePage(a2.Instance, w.Admin, page) { Position = "x1" })).Last();
        await w.Settle();
        var bk2 = await w.TakeBackup(a2.Instance);
        await w.ActAssertCommitted(new UpdatePage(a2.Instance, w.Admin, page) { Position = "x2" });
        var x3 = (await w.ActAssertCommitted(new UpdatePage(a2.Instance, w.Admin, page) { Position = "x3" })).Last();
        await w.Settle();
        Assert.Equal(x3.Coordinates.Sequence, (await w.Replication(w.B)).CursorOf(second)?.Received);

        var a3 = await w.Restore(new RestoreBackup(bk2) { Rejoin = true, StopBeforeReplay = true });

        Assert.Equal(RestoreStep.Adopted, a3.Step);
        var adopted = await w.Replication(a3.Instance);
        var third = new OriginStream(original.Site, adopted.CurrentIncarnation);
        Assert.Equal(3, new[] { original, second, third }.Distinct().Count());
        Assert.Equal(new StreamCursor(x1.Coordinates.Sequence, x1.Coordinates.Sequence), adopted.CursorOf(second));
        Assert.Equal(x3.Coordinates.Sequence, adopted.HighWaterMark[second]);
        Assert.Equal(x3.Coordinates.Sequence, adopted.IncarnationOf(second.Incarnation)?.Fence);
        Assert.Equal(w2.Coordinates.Sequence, adopted.IncarnationOf(original.Incarnation)?.Fence);
        var early = await w.Act(new CompleteRestore(a3.Instance));
        Assert.Equal((RestoreStep.Replaying, null), (early.Step, early.Refusal));

        await w.CompleteAssertOpen(a3.Instance, w.B);
        await w.Settle();

        Assert.Equal(new StreamCursor(x3.Coordinates.Sequence, x3.Coordinates.Sequence), (await w.Replication(a3.Instance)).CursorOf(second));
        Assert.Equal(ChangeDisposition.Applied, await w.Disposition(a3.Instance, x3));
        foreach (var observer in new[] { w.B, a3.Instance })
        {
            var r = await w.Replication(observer);
            Assert.Equal(third.Incarnation, Assert.Single(r.Incarnations, i => i.Site == original.Site && i.IsCurrent).Incarnation);
            Assert.Equal(w2.Coordinates.Sequence, r.IncarnationOf(original.Incarnation)?.Fence);
            Assert.Equal(x3.Coordinates.Sequence, r.IncarnationOf(second.Incarnation)?.Fence);
        }

        Assert.Equal(new Register<string>("x3", x3.Hlc), (await w.Registers(a3.Instance)).Pages[page.Id].Position);
        await w.AssertRegistersEqual(a3.Instance, w.B);
    }

    // Two hours pass after the backup, so A's machine is two hours past the last HLC the backup
    // holds; its operating system's flag is off and the peer is out of reach: the adoption is
    // refused as uncorroborated (T-5), the instance stays loaded, observed with no incarnation, and
    // writes nothing; completing it again is refused again. Once the flag is set, completing it
    // adopts, and with the operator's acknowledgement and the peer still out of reach the restore
    // opens degraded.
    [Fact]
    public async Task An_adoption_refused_as_uncorroborated_is_attempted_again_when_the_restore_is_completed_and_succeeds_once_the_time_is_corroborated()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with
        {
            Sites = new ValueList<SiteSpec>([new SiteSpec("A") { OperatingSystemSynchronised = false }, new SiteSpec("B")]),
        });
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var backup = await w.TakeBackup(w.A);
        await w.Elapse(TimeSpan.FromHours(2));
        await w.Cut(w.A, w.B);

        var refused = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });

        var uncorroborated = new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.ClockUncorroborated };
        Assert.Equal((RestoreStep.Replaying, uncorroborated, (IncarnationId?)null), (refused.Step, refused.Refusal, refused.Incarnation));
        var loaded = await w.Replication(refused.Instance);
        Assert.Equal(default, loaded.CurrentIncarnation);
        Assert.Equal(SiteMode.Maintenance, loaded.Mode);
        (await w.Act(new CreateProject(refused.Instance, w.Admin, "refused", "Refused"))).AssertRefused(RefusalKind.NotAdopted);
        var again = await w.Act(new CompleteRestore(refused.Instance));
        Assert.Equal((RestoreStep.Replaying, uncorroborated), (again.Step, again.Refusal));
        var logBefore = (await w.Log(refused.Instance)).Changes;

        await w.Clock(refused.Instance, new ClockStep.SetOperatingSystemSynchronised(true));
        var completed = await w.Act(new CompleteRestore(refused.Instance));

        Assert.Equal(RestoreStep.OpenDegraded, completed.Step);
        Assert.Null(completed.Refusal);
        var adopted = await w.Replication(refused.Instance);
        Assert.NotEqual(default, adopted.CurrentIncarnation);
        var own = (await w.Log(refused.Instance)).Changes.Where(c => c.Envelope.Coordinates.Origin == siteA).Except(logBefore).ToList();
        Assert.All(own, c => Assert.Equal(adopted.CurrentIncarnation, c.Envelope.Coordinates.Incarnation));
        Assert.Contains(own, c => c.Envelope.EntityType == EntityKind.Site && c.Envelope.Coordinates.Sequence == new Sequence(1));
        var written = (await w.ActAssertCommitted(new CreateProject(refused.Instance, w.Admin, "after", "After the adoption"))).Last();
        Assert.Equal(adopted.CurrentIncarnation, written.Coordinates.Incarnation);

        await w.Heal(refused.Instance, w.B);
        await w.Settle();
        Assert.Equal(ChangeDisposition.Applied, await w.Disposition(w.B, written));
        await w.AssertRegistersEqual(refused.Instance, w.B);
    }

    // A#1's clock is two minutes ahead (its flag corroborates it) and it writes w after the backup;
    // B holds w deferred for skew, and has received it. A#2, restored on a machine at world time and
    // stopped before its replay, pulls A#1's stream, its own retired incarnation, from B: w is
    // deferred at A#2 too, so the replay cannot reach its mark. The override runs on the instance
    // that is replaying and names the site itself, whose retired stream is an ordinary stream (T-6,
    // I-7): w passes, and the restore opens.
    [Fact]
    public async Task The_override_runs_on_an_instance_that_is_replaying_and_for_a_retired_incarnation_of_the_site_itself()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var original = await w.CurrentStream(w.A);
        var backup = await w.TakeBackup(w.A);
        await w.Skew(w.A, TimeSpan.FromMinutes(2));
        var ahead = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "two minutes ahead" })).Last();
        (await w.Pull(w.B, w.A)).Got(ahead).AssertBuffered(BufferReason.ClockSkew, "A's write two minutes ahead, at B");

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, WallClockOffset = TimeSpan.Zero });
        Assert.Equal(RestoreStep.Adopted, restored.Step);
        var a2 = restored.Instance;
        Assert.Equal(ahead.Coordinates.Sequence, (await w.Replication(a2)).HighWaterMark[original]);
        (await w.Pull(a2, w.B)).Got(ahead).AssertBuffered(BufferReason.ClockSkew, "A's write two minutes ahead, replayed at A#2");
        Assert.Equal(RestoreStep.Replaying, (await w.Act(new CompleteRestore(a2))).Step);

        var accepted = await w.Act(new AcceptSkew(a2, w.Admin, w.A));

        accepted.AssertCommitted("the override on an instance that is replaying, naming its own retired incarnation's origin");
        Assert.Equal(ChangeDisposition.Applied, await w.Disposition(a2, ahead));
        (await w.Replication(a2)).AssertBufferEmpty();
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
        Assert.Equal(new Register<string>("two minutes ahead", ahead.Hlc), (await w.Registers(a2)).Pages[page.Id].Title);
        Assert.True(accepted.Hlc > ahead.Hlc, "T-6: the override's audit event is stamped above the change it passed.");

        // With nothing of the site's retired streams deferred any more, naming it is invalid.
        (await w.Act(new AcceptSkew(a2, w.Admin, w.A))).AssertRefused(RefusalKind.Invalid);
    }

    // A restored instance A#2 replays two streams from B, stream by stream: B's own, stamped ninety
    // seconds ahead of A#2's clock, and A#1's, its own retired incarnation, with a change stamped
    // fifty-nine seconds ahead. B's first change b1 is held for skew; A#1's change x is within the
    // bound and moves A#2's clock, so that b1 is now within it; and B's next change b2 must not
    // overtake b1. Before the batch that brings b2, the stream's held change is judged again and
    // released first (T-4, D-7), though what moved the reference was a change of another stream.
    [Fact]
    public async Task A_change_held_for_skew_is_released_before_a_later_change_of_its_stream_when_a_change_of_another_stream_moves_the_receivers_clock()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.Skew(w.A, TimeSpan.FromSeconds(59));
        await w.Skew(w.B, TimeSpan.FromSeconds(90));
        var b1 = (await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Title = "b1" })).Last();
        var b2 = (await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Title = "b2" })).Last();
        var x = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Position = "x" })).Last();
        (await w.Pull(w.B, w.A)).Got(x).AssertDisposition(ChangeDisposition.Applied, "A's change at B, whose clock is further ahead");

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, WallClockOffset = TimeSpan.Zero });
        Assert.Equal(RestoreStep.Adopted, restored.Step);
        var a2 = restored.Instance;

        var report = (await w.PullInOrder(a2, w.B, b1, x, b2)).AssertExchange(ExchangeResult.Completed);

        report.Got(b1).AssertBuffered(BufferReason.ClockSkew, "b1, ninety seconds ahead of A#2");
        report.Got(x).AssertDisposition(ChangeDisposition.Applied, "x, fifty-nine seconds ahead, which moves A#2's clock");
        report.FromBufferOf(b1).AssertDisposition(ChangeDisposition.Applied, "b1, released before the batch that brings b2");
        report.Got(b2).AssertDisposition(ChangeDisposition.Applied, "b2, after b1");
        (await w.Replication(a2)).AssertBufferEmpty();
        Assert.Equal(new Register<string>("b2", b2.Hlc), (await w.Registers(a2)).Pages[page.Id].Title);
        Assert.Equal(new StreamCursor(b2.Coordinates.Sequence, b2.Coordinates.Sequence), (await w.Replication(a2)).CursorOf(b2.Coordinates.Stream));
    }

    // A creates a page after the backup and B renames it. The restored instance replays B's stream
    // first: the rename is an update, which needs its own row (D-1), and waits for the page; when
    // A#1's stream brings the page's creation, the rename leaves the buffer in that exchange.
    [Fact]
    public async Task An_update_delivered_before_the_creation_of_its_row_waits_for_the_row_and_applies_when_the_creation_arrives()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var page = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"));
        await w.Settle();
        var rename = (await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page.Value.Page) { Title = "Renamed at B" })).Last();
        await w.Settle();

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        var a2 = restored.Instance;
        var first = await w.PullThrough(a2, w.B, rename);

        first.Got(rename).AssertBuffered(BufferReason.MissingDependencies, "the rename, before the page it renames");
        Assert.Equal(
            new ValueSet<EntityRef>([page.Value.Page]),
            (await w.Replication(a2)).AssertBufferHolds(rename, BufferReason.MissingDependencies).MissingDependencies);
        Assert.False((await w.Registers(a2)).Pages.ContainsKey(page.Value.Page.Id));

        var second = await w.PullThrough(a2, w.B, page.Changes[0]);

        second.Got(page.Changes[0]).AssertDisposition(ChangeDisposition.Applied, "the page's creation");
        second.FromBufferOf(rename).AssertDisposition(ChangeDisposition.Applied, "the rename, once its row exists");
        Assert.Equal(new Register<string>("Renamed at B", rename.Hlc), (await w.Registers(a2)).Pages[page.Value.Page.Id].Title);
        await w.CompleteAssertOpen(a2, w.B);
        await w.Settle();
        await w.AssertRegistersEqual(a2, w.B);
    }
}
