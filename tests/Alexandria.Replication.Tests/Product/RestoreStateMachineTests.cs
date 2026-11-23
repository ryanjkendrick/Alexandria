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

    // The reviewer's probe of the high-water mark (lead's ruling). A stale instance writes three
    // changes, fences itself in B's handshake at its head, and B's batch then rolls back, so B holds
    // the fence and not the changes; the stale instance is lost. A later rejoin's mark is what some
    // holder in reach has received, B's head, and not the fence nobody holds the changes for: it
    // opens at B's head, and the fence is still raised to the highest known.
    [Fact]
    public async Task A_rejoin_drains_to_what_a_holder_in_reach_has_received_and_not_to_a_fence_whose_changes_were_lost_with_their_instance()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var original = await w.CurrentStream(w.A);
        var backup = await w.TakeBackup(w.A);
        var head = (await w.Replication(w.B)).CursorOf(original)!.Received;
        Assert.Equal(RestoreStep.Open, (await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false })).Step);
        ChangeRef lost = default;
        for (var i = 1; i <= 3; i++)
        {
            lost = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = $"lost {i}" })).Last();
        }

        var crashed = await w.Pull(w.B, w.A, new PullSelection.Everything(), p => p with { StopAfterApplying = 1 });
        Assert.Equal(ExchangeResult.PullerStopped, crashed.Result);
        await w.StartInstance(w.B);
        await w.StopInstance(w.A);
        var atB = await w.Replication(w.B);
        Assert.Equal(lost.Coordinates.Sequence, atB.IncarnationOf(original.Incarnation)?.Fence);
        Assert.Equal(head, atB.CursorOf(original)?.Received);
        await w.Settle();

        var again = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });

        var adopted = await w.Replication(again.Instance);
        Assert.Equal(head, adopted.HighWaterMark[original]);
        Assert.Equal(lost.Coordinates.Sequence, adopted.IncarnationOf(original.Incarnation)?.Fence);
        await w.CompleteAssertOpen(again.Instance, w.B);
        await w.Settle();
        await w.AssertRegistersEqual(again.Instance, w.B);
    }

    // The two terms of the mark that remain (lead's ruling): what the loaded rows hold, where the
    // backup holds more of a stream than the peer received (A's own stream: five changes, of which
    // B took three); and the head the peer reports, where it holds more (B's own stream, written
    // after the backup).
    [Fact]
    public async Task The_high_water_mark_takes_of_each_stream_what_the_loaded_rows_hold_or_the_peer_has_received_whichever_is_higher()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var original = await w.CurrentStream(w.A);
        var written = new List<ChangeRef>();
        for (var i = 1; i <= 5; i++)
        {
            written.Add((await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"k{i}", $"Project {i}"))).Last());
        }

        await w.PullBatch(w.B, w.A, original, 3);
        var backup = await w.TakeBackup(w.A);
        var atB = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "b", "Written at B after the backup"))).Last();

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });

        var mark = (await w.Replication(restored.Instance)).HighWaterMark;
        Assert.Equal(written[4].Coordinates.Sequence, mark[original]);
        Assert.Equal(atB.Coordinates.Sequence, mark[atB.Coordinates.Stream]);
        await w.CompleteAssertOpen(restored.Instance, w.B);
    }

    // Step 3 (lead's ruling). B is re-seeded from A after A's backup and after A wrote twice more,
    // which B took: B holds A's stream from its seed's starting cursor and no log below it. A
    // restore of that backup that rejoins reports pruned history and writes nothing; the same backup
    // with a peer that still holds the log replays and opens.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_rejoin_from_a_backup_older_than_the_peers_seed_point_reports_pruned_history_and_writes_nothing_and_otherwise_replays_and_opens(bool peerReseeded)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var original = await w.CurrentStream(w.A);
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "after the backup 1" });
        var last = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "after the backup 2" })).Last();
        await w.Settle();
        var peer = w.B;
        if (peerReseeded)
        {
            peer = (await w.SeedFrom(w.A, w.B)).Instance;
            Assert.Null(await w.StoredChange(peer, last));
        }

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });

        if (!peerReseeded)
        {
            Assert.Equal(RestoreStep.Open, restored.Step);
            Assert.Equal(ChangeDisposition.Applied, await w.Disposition(restored.Instance, last));
            return;
        }

        Assert.Equal(RestoreStep.PrunedHistory, restored.Step);
        Assert.Null(restored.Incarnation);
        var r = await w.Replication(restored.Instance);
        Assert.Equal((SiteMode.Maintenance, RestoreStep.PrunedHistory, default(IncarnationId)), (r.Mode, r.RestoreStep, r.CurrentIncarnation));
        Assert.All(
            (await w.Log(restored.Instance)).Changes.Where(c => c.Envelope.Coordinates.Origin == original.Site),
            c => Assert.Equal(original.Incarnation, c.Envelope.Coordinates.Incarnation));
        (await w.Report(restored.Instance)).AssertAlertActive(AlertKind.PrunedHistory);
        Assert.Equal(RestoreStep.PrunedHistory, (await w.Act(new CompleteRestore(restored.Instance))).Step);
        (await w.Act(new CreateProject(restored.Instance, w.Admin, "refused", "Refused"))).AssertRefused(RefusalKind.NotAdopted);
    }

    // Step 3 judges only what the site needs: a holder whose only row of a stream lies above what it
    // has received (a forged change held in its buffer, at coordinates the origin never reaches)
    // serves that stream from far above, but holds no more of it than the restoring site does, so a
    // healthy restore is not stopped for pruned history.
    [Fact]
    public async Task A_holder_whose_only_rows_of_a_stream_lie_above_what_it_received_does_not_stop_a_restore_that_needs_nothing_of_it()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var last = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "last of A's stream" })).Last();
        await w.Settle();
        var b2 = (await w.SeedFrom(w.A, w.B)).Instance;
        var backup = await w.TakeBackup(w.A);
        var absent = new EntityRef(EntityKind.Page, new EntityId(Guid.Parse("01900000-0000-7000-8000-0000000b0001")));
        (await w.DeliverForged(b2, last, new Forgery.ExtraDependency(absent))).Delivered.Single()
            .AssertBuffered(BufferReason.MissingDependencies, "a forged change of A's stream, held in B's buffer far above what B received");
        Assert.Null(await w.StoredChange(b2, last));

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });

        Assert.Equal(RestoreStep.Open, restored.Step);
        (await w.Report(restored.Instance)).AssertNoActiveAlert(AlertKind.PrunedHistory);
    }

    // A restore that rejoins with its peer out of reach and no acknowledgement waits with its mark
    // pending. When completing it reaches the peer, the peer (re-seeded meanwhile) can serve the
    // site's own earlier stream only from above what the backup holds: the capture records pruned
    // history, and the restore reports it whenever it is completed again, writing nothing more.
    [Fact]
    public async Task A_pending_mark_captured_when_the_peer_cannot_serve_the_site_records_pruned_history_and_the_restore_writes_nothing_more()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "after the backup" });
        await w.Settle();
        var b2 = (await w.SeedFrom(w.A, w.B)).Instance;
        await w.Cut(w.A, b2);

        var waiting = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        Assert.Equal(RestoreStep.Replaying, waiting.Step);
        await w.Heal(waiting.Instance, b2);
        var logBefore = (await w.Log(waiting.Instance)).Changes;

        var captured = await w.Act(new CompleteRestore(waiting.Instance));
        var again = await w.Act(new CompleteRestore(waiting.Instance));

        Assert.Equal((RestoreStep.PrunedHistory, RestoreStep.PrunedHistory), (captured.Step, again.Step));
        var r = await w.Replication(waiting.Instance);
        Assert.Equal((SiteMode.Maintenance, RestoreStep.PrunedHistory), (r.Mode, r.RestoreStep));
        (await w.Report(waiting.Instance)).AssertAlertActive(AlertKind.PrunedHistory);
        Assert.Equal(logBefore, (await w.Log(waiting.Instance)).Changes);
    }

    // Enabling replication after an isolated restore, where the peer (re-seeded meanwhile) can serve
    // the site's own earlier stream only from above what the backup holds, is refused for pruned
    // history: the site stays opened isolated, and its state keeps the finding, which its report
    // shows afterwards.
    [Fact]
    public async Task Enabling_replication_that_meets_pruned_history_keeps_the_site_isolated_and_records_the_finding_in_its_state()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "after the backup" });
        await w.Settle();
        var b2 = (await w.SeedFrom(w.A, w.B)).Instance;
        var isolated = await w.Restore(new RestoreBackup(backup));
        Assert.Equal(RestoreStep.OpenIsolated, isolated.Step);
        (await w.Report(isolated.Instance)).AssertNoActiveAlert(AlertKind.PrunedHistory);

        var enabled = await w.Act(new EnableReplication(isolated.Instance));

        Assert.Equal(RestoreStep.PrunedHistory, enabled.Step);
        Assert.Equal(SiteMode.OpenIsolated, (await w.Replication(isolated.Instance)).Mode);
        (await w.Report(isolated.Instance)).AssertAlertActive(AlertKind.PrunedHistory);
        Assert.Null(await w.StoredChange(isolated.Instance, (await w.Log(b2)).Changes.Last().Ref));
    }

    // The same position met by a site already open (lead's question): A is restored from the old
    // backup while B is out of reach and opens degraded; B was re-seeded meanwhile, and took one
    // more change of A's earlier stream after its seed point. When the link returns, A's own earlier
    // stream cannot advance from B, which holds it only from its seed point: A does not take it,
    // so the change above the gap is not applied across it, the pruned-history alert names B and
    // stands, and everything else of the exchange goes on in both directions.
    [Fact]
    public async Task A_site_open_degraded_whose_peer_can_serve_a_stream_only_from_above_what_it_holds_does_not_take_it_and_reports_pruned_history()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var original = await w.CurrentStream(w.A);
        var backup = await w.TakeBackup(w.A);
        var after = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "after the backup" })).Last();
        await w.Settle();
        var b2 = (await w.SeedFrom(w.A, w.B)).Instance;
        var beyond = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "after the seed" })).Last();
        (await w.Pull(b2, w.A)).Got(beyond).AssertDisposition(ChangeDisposition.Applied, "A's change after the seed point, at the re-seeded B");
        await w.Cut(w.A, b2);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        Assert.Equal(RestoreStep.OpenDegraded, restored.Step);
        var a2 = restored.Instance;
        var held = (await w.Replication(a2)).CursorOf(original)!.Received;
        var degraded = (await w.ActAssertCommitted(new CreateProject(a2, w.Admin, "degraded", "Written while degraded"))).Last();
        await w.Heal(a2, b2);
        await w.Settle();

        var r = await w.Replication(a2);
        var siteB = (await w.Replication(b2)).Site;
        Assert.Equal(held, r.CursorOf(original)?.Received);
        Assert.Null(await w.StoredChange(a2, after));
        Assert.Null(await w.StoredChange(a2, beyond));
        Assert.Contains((await w.Report(a2)).AssertAlertActive(AlertKind.PrunedHistory), a => a.Origin == siteB);
        Assert.Equal(ChangeDisposition.Applied, await w.Disposition(b2, degraded));
        Assert.Equal(SiteMode.OpenDegraded, r.Mode);
        Assert.Null(r.ReadOnly);
    }

    // Ruling 3: a restore that adopted on a slow clock while its peer was out of reach, and has no
    // acknowledgement to open degraded, waits. When completing it reaches the peer, which now holds
    // a later restore's incarnation adopted above it, it adopts afresh as enabling does, above that
    // incarnation, instead of losing the contest and fencing itself before it opens.
    [Fact]
    public async Task A_restore_waiting_for_its_peer_that_finds_a_higher_incarnation_of_its_site_there_adopts_afresh_above_it_and_opens()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var backup = await w.TakeBackup(w.A);
        await w.Elapse(TimeSpan.FromMinutes(10));
        var first = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        Assert.Equal(RestoreStep.Open, first.Step);
        await w.Settle();
        var firstHlc = Assert.NotNull((await w.Replication(first.Instance)).IncarnationOf(first.Incarnation!.Value)?.AdoptionHlc);
        await w.Cut(first.Instance, w.B);
        await w.Cut(w.A, w.B);

        var waiting = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, WallClockOffset = TimeSpan.FromHours(-1) });

        Assert.Equal(RestoreStep.Replaying, waiting.Step);
        var slow = (await w.Replication(waiting.Instance)).CurrentIncarnation;
        Assert.True((await w.Replication(waiting.Instance)).IncarnationOf(slow)?.AdoptionHlc < firstHlc);
        await w.Heal(waiting.Instance, w.B);

        Assert.Equal(RestoreStep.Replaying, (await w.Act(new CompleteRestore(waiting.Instance))).Step);
        var fresh = await w.Replication(waiting.Instance);
        Assert.NotEqual(slow, fresh.CurrentIncarnation);
        Assert.True(fresh.IncarnationOf(fresh.CurrentIncarnation)?.AdoptionHlc > firstHlc);
        Assert.Equal(fresh.IncarnationOf(slow)?.Fence, fresh.CursorOf(new OriginStream(siteA, slow))?.Received);
        await w.CompleteAssertOpen(waiting.Instance, w.B);
        Assert.Null((await w.Replication(waiting.Instance)).ReadOnly);

        await w.Heal(first.Instance, w.B);
        await w.Settle();
        foreach (var observer in new[] { w.B, waiting.Instance })
        {
            var r = await w.Replication(observer);
            Assert.Equal(fresh.CurrentIncarnation, Assert.Single(r.Incarnations, i => i.Site == siteA && i.IsCurrent).Incarnation);
        }

        Assert.Equal(ReadOnlyReason.IncarnationRetired, (await w.Replication(first.Instance)).ReadOnly);
        await w.AssertRegistersEqual(waiting.Instance, w.B);
    }

    // Fix 3 (lead's ruling on I-6). B is re-seeded on a machine an hour ahead, so its new
    // incarnation is adopted an hour ahead. A restore of A that rejoins merges only the adoption
    // HLCs of A's own incarnations: its clock is not carried an hour ahead, and B's stream, stamped
    // an hour ahead, is deferred for skew as T-4 says.
    [Fact]
    public async Task A_restore_merges_the_adoption_hlcs_of_its_own_sites_incarnations_only_and_another_sites_stream_stamped_ahead_is_deferred_for_skew()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var seeded = await w.Act(new SeedSite(await w.ExportSeed(w.A), w.B) { WallClockOffset = TimeSpan.FromHours(1) });
        Assert.Equal(RestoreStep.Open, seeded.Step);
        var b2 = seeded.Instance;

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });

        Assert.Equal(RestoreStep.Adopted, restored.Step);
        var r = await w.Replication(restored.Instance);
        var ahead = r.LastHlc!.Value.PhysicalMilliseconds - r.Clocks.WallClock.ToUnixTimeMilliseconds();
        Assert.True(ahead < 60_000, $"The restored instance's clock is carried {ahead} ms ahead of its wall clock.");
        var streamOfB2 = await w.CurrentStream(b2);
        var pulled = await w.Pull(restored.Instance, b2);
        var ofB2 = pulled.Delivered.Where(d => d.Change.Coordinates.Stream == streamOfB2).ToList();
        Assert.NotEmpty(ofB2);
        Assert.All(ofB2, d => Assert.Equal(BufferReason.ClockSkew, d.Buffered));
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
