using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_16;

// Rule K-2 (a destructive age must pass on two clocks: the deciding site's wall clock less the
// latest of the record's CreatedAt, the site's own StoredAt and the physical part of its HLC; and
// the site's running time, which counts neither downtime nor suspend, less its reading when it
// stored the record), as retention (X-3) and change-log pruning (K-1) read it.
// Cases: C-006 (K-2, X-3), C-061 (T-7, K-2), C-070 (K-2, T-5).
// Rule tests of K-2 beyond the cases: downtime, a service restart and suspend are not counted, and
// rows that arrived in a seed count as stored at the import (on C-006, naming K-2 and X-3, since
// they run retention); suspend and a wall clock jump do not hasten pruning (on C-070, naming K-2).
//
// Every age below is worked out in its comment. T0 is the world time when the record was stored
// at the deciding site; no time passes between actions unless a test elapses it. Bounds are never
// probed exactly: "has passed" is checked an hour either side, so no test turns on whether the
// bound itself counts. Every retention run is made right after a settle, so that the peer is
// current (X-3) and has acknowledged the delete: the age is the only condition that can be
// missing.
public sealed class RetentionAgeTests
{
    private static readonly TimeSpan MinimumAge = new ReplicationSettings().MinimumAge;
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    // ---- C-006 -----------------------------------------------------------------------------------

    // A's wall clock is set back 100 days and A deletes p. A backward jump needs no guard (T-5): A
    // stamps on from its last HLC, so the delete's HLC is at T0 while its CreatedAt is T0 - 100 d.
    // B stores it at T0. At B: wall age = B's wall - max(CreatedAt T0-100d, StoredAt T0, HLC T0)
    // = time since T0; running age = time since T0. A site that measured from CreatedAt alone would
    // see 100 days at once and purge; B waits the full 90 days.
    //   T0 + 1 h:           wall 1 h,         running 1 h          -> nothing
    //   T0 + 90 d - 1 h:    wall 90 d - 1 h,  running 90 d - 1 h   -> nothing
    //   T0 + 90 d + 1 h:    both past 90 d                         -> p
    [CaseFact("C-006", "K-2", "X-3")]
    public async Task C006_after_a_backward_clock_jump_at_the_origin_the_peer_waits_the_full_minimum_age_from_storing_the_delete()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();

        await w.Clock(w.A, new ClockStep.JumpWallClock(-TimeSpan.FromDays(100)));
        var delete = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, page))).Last();
        await w.Settle();
        var stored = await w.StoredChange(w.B, delete);
        Assert.NotNull(stored);
        AssertSetup(stored.StoredAt - stored.Envelope.CreatedAt >= TimeSpan.FromDays(99), "the delete's CreatedAt to be 100 days before B stored it");
        AssertSetup(stored.Envelope.Hlc.PhysicalMilliseconds <= stored.StoredAt.ToUnixTimeMilliseconds(), "the delete's HLC (A's last HLC, carried on) to be no later than B's StoredAt");

        await w.Elapse(Hour);
        AssertNoPurge(await RetentionAfterSettle(w, w.B), "at B an hour after it stored the delete, though its CreatedAt is 100 days old");
        AssertNoPurge(await RetentionAfterSettle(w, w.A), "at A, whose wall clock is behind its own HLC");

        await w.Elapse(MinimumAge - (2 * Hour));
        AssertNoPurge(await RetentionAfterSettle(w, w.B), "at B an hour before 90 days since it stored the delete");

        await w.Elapse(2 * Hour);
        AssertPurges(await RetentionAfterSettle(w, w.B), "at B once 90 days have passed on both clocks since it stored the delete", page);

        // B's purge is stamped at B's clock, 100 days past A's wall clock and A's HLC, so A would
        // defer it for skew (T-4). A's clock is put right before the sites are compared; the guard
        // of T-5 measures from the last HLC plus the time elapsed, so the jump forward is accepted.
        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromDays(100)));
        await w.AssertFreshOk(w.A, w.B);
    }

    // The same jump, and the deciding site is A itself. A stored the delete at its wall clock
    // T0 - 100 d, with its HLC at T0. At A: wall age = A's wall (T0 - 100 d + e) - max(T0 - 100 d,
    // T0 - 100 d, T0) = e - 100 d; running age = e. This is the row in which one clock has passed
    // the age and the other has not: from e = 90 d running time has passed and the wall clock has
    // not, until e = 190 d.
    //   e = 90 d + 1 h:   running 90 d + 1 h (passed), wall -10 d + 1 h      -> nothing
    //   e = 190 d - 1 h:  running passed, wall 90 d - 1 h                    -> nothing
    //   e = 190 d + 1 h:  both passed                                        -> p
    [CaseFact("C-006", "K-2", "X-3")]
    public async Task C006_at_the_origin_whose_clock_was_set_back_the_purge_waits_until_its_wall_clock_has_passed_the_age_from_the_delete_hlc_too()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();

        await w.Clock(w.A, new ClockStep.JumpWallClock(-TimeSpan.FromDays(100)));
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();

        await w.Elapse(MinimumAge + Hour);
        AssertNoPurge(await RetentionAfterSettle(w, w.A), "at A when its running time has passed the age and its wall clock is still behind the delete's HLC");

        await w.Elapse(TimeSpan.FromDays(100) - (2 * Hour));
        AssertNoPurge(await RetentionAfterSettle(w, w.A), "at A an hour before its wall clock has passed 90 days since the delete's HLC");

        await w.Elapse(2 * Hour);
        AssertPurges(await RetentionAfterSettle(w, w.A), "at A once both clocks have passed the age", page);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-006: rule tests of K-2 ----------------------------------------------------------------

    // A deletes p at T0; B acknowledges it. A is then out of service for 60 days while B runs: its
    // machine suspended, its service restarted after 60 days of downtime within one boot, or the
    // instance stopped and started again. Its wall clock moves 60 days; its running time does not
    // (K-2; ruling Q6). Then 31 days pass everywhere.
    //   wall age 91 d (passed), running age 31 d          -> nothing
    //   + 59 d - 1 h: running 90 d - 1 h                  -> nothing
    //   + 2 h:        running 90 d + 1 h                  -> p
    [CaseTheory("C-006", "K-2", "X-3")]
    [InlineData("suspend")]
    [InlineData("restart")]
    [InlineData("stopped")]
    public async Task C006_time_a_site_spends_suspended_or_out_of_service_is_not_counted_in_the_age_of_a_retention_purge(string downtime)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();

        // A hundred days of running first, so that A's counter is far from zero when it stores the
        // delete: an engine reading the bare counter, or one whose counter restarts from zero at a
        // service start, does not pass for one that measures the counter less its reading at the
        // store. The arithmetic below counts from that store.
        await w.Elapse(TimeSpan.FromDays(100));
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        var runningBefore = (await w.Replication(w.A)).Clocks.RunningTime;

        var sixtyDays = TimeSpan.FromDays(60);
        switch (downtime)
        {
            case "suspend":
                await w.Clock(w.A, new ClockStep.Suspend(sixtyDays));
                await w.Elapse(w.B, sixtyDays);
                break;
            case "restart":
                await w.RestartServiceWhileOtherRuns(w.A, w.B, sixtyDays);
                break;
            default:
                await w.StopInstance(w.A);
                await w.Elapse(sixtyDays);
                await w.StartInstance(w.A);
                break;
        }

        AssertSetup((await w.Replication(w.A)).Clocks.RunningTime == runningBefore, $"A's running time not to move while {downtime}");

        await w.Elapse(TimeSpan.FromDays(31));
        AssertNoPurge(await RetentionAfterSettle(w, w.A), "with 91 days on A's wall clock and 31 days of its running time");

        await w.Elapse(TimeSpan.FromDays(59) - Hour);
        AssertNoPurge(await RetentionAfterSettle(w, w.A), "an hour before 90 days of A's running time");

        await w.Elapse(2 * Hour);
        AssertPurges(await RetentionAfterSettle(w, w.A), "once 90 days of A's running time have passed", page);
        await w.AssertFreshOk(w.A, w.B);
    }

    // A deletes p at T0; 60 days later B is seeded from A. The seed carries the delete record as a
    // row, which counts as stored at the import, at T0 + 60 d (K-2). At B#2: wall age = B#2's
    // wall - max(CreatedAt T0, StoredAt T0 + 60 d, HLC T0) = time since the import; running age =
    // time since the import. A site that measured from the record's own times would purge 31 days
    // after the import, 91 days after the delete.
    //   import + 31 d:          both 31 d               -> nothing
    //   import + 90 d - 1 h:    both 90 d - 1 h         -> nothing
    //   import + 90 d + 1 h:    both passed             -> p
    [CaseFact("C-006", "K-2", "X-3")]
    public async Task C006_a_delete_record_that_arrived_in_a_seed_counts_as_stored_at_the_import()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();

        await w.Elapse(TimeSpan.FromDays(60));
        var seeded = await w.SeedFrom(w.A, w.B);
        AssertSetup(seeded.Step == RestoreStep.Open, "the seeded instance to open");
        var b2 = seeded.Instance;

        await w.Elapse(TimeSpan.FromDays(31));
        AssertNoPurge(await RetentionAfterSettle(w, b2), "at the seeded site 31 days after the import, 91 days after the delete");

        await w.Elapse(TimeSpan.FromDays(59) - Hour);
        AssertNoPurge(await RetentionAfterSettle(w, b2), "an hour before 90 days since the import");

        await w.Elapse(2 * Hour);
        AssertPurges(await RetentionAfterSettle(w, b2), "once 90 days have passed on both clocks since the import", page);
        await w.AssertFreshOk(w.A, b2);
    }

    // ---- C-061 -----------------------------------------------------------------------------------

    // A's clock is 30 days ahead (a reboot with no downtime; the operating system's flag
    // corroborates the time, T-5). A writes a1 and a2. B pulls through a1, defers it for skew and
    // accepts it by the override (T-6), so its applied watermark is a1 and A reported its head a2.
    // Lag is then B's wall clock less a1's CreatedAt, which is 30 days in the future, so it is zero,
    // never negative (T-7). The stream that is ahead is reported by T-8: B's HLC is 30 days ahead of
    // its wall clock.
    //
    // A then deletes p, at A's wall clock T0 + 30 d. B stores it at T0. At B: wall age = B's wall -
    // max(CreatedAt T0 + 30 d, StoredAt T0, HLC T0 + 30 d) = e - 30 d; running age = e. The wrong
    // timestamp delays the removal and never hastens it:
    //   e = 90 d + 1 h:    running passed, wall 60 d + 1 h      -> nothing
    //   e = 120 d - 1 h:   wall 90 d - 1 h                      -> nothing
    //   e = 120 d + 1 h:   both passed                          -> p
    [CaseFact("C-061", "T-7", "K-2")]
    public async Task C061_a_stream_stamped_in_the_future_and_accepted_by_override_reports_no_negative_lag_and_only_delays_the_purge()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var streamA = await w.CurrentStream(w.A);

        await w.Skew(w.A, TimeSpan.FromDays(30));
        var a1 = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "1" })).Last();
        var a2 = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "2" })).Last();
        (await w.PullThrough(w.B, w.A, a1)).Got(a1).AssertBuffered(BufferReason.ClockSkew, "setup: A's write 30 days ahead at B");
        await w.ActAssertCommitted(new AcceptSkew(w.B, w.Admin, w.A));
        (await w.Disposition(w.B, a1)).AssertDisposition(ChangeDisposition.Applied, "setup: A's write accepted by the override");

        var atB = await w.Replication(w.B);
        AssertSetup(atB.CursorOf(streamA)?.Applied == a1.Coordinates.Sequence, "B's applied watermark of A's stream to be a1");
        AssertSetup(
            atB.PeerOf(siteA)?.ReportedHeads.TryGetValue(streamA, out var head) == true && head >= a2.Coordinates.Sequence,
            "A to have reported its head a2, which B has not applied");
        var report = await w.Report(w.B);
        Assert.True(report.Lag.TryGetValue(streamA, out var lag), "T-7: a stream of which something is applied has a lag.");
        Assert.True(lag == TimeSpan.Zero, $"T-7: lag is never negative; B's wall clock is 30 days behind the CreatedAt at its watermark, so the lag is zero, but it is {lag}.");
        report.AssertAlertActive(AlertKind.HlcAheadOfWallClock);
        Assert.True(report.HlcAheadOfWallClock >= TimeSpan.FromDays(29), "T-7: the stream that is ahead is reported by T-8: B's HLC is 30 days ahead of its wall clock.");

        (await w.Pull(w.B, w.A)).Got(a2).AssertDisposition(ChangeDisposition.Applied, "A's next write, within the bound of B's HLC");
        Assert.Equal(TimeSpan.Zero, (await w.Report(w.B)).Lag[streamA]);

        var delete = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, page))).Last();
        await w.Settle();
        (await w.Disposition(w.B, delete)).AssertDisposition(ChangeDisposition.Applied, "setup: A's delete at B");
        var stored = (await w.StoredChange(w.B, delete))!;
        AssertSetup(stored.Envelope.CreatedAt - stored.StoredAt >= TimeSpan.FromDays(29), "the delete's CreatedAt to be 30 days after B stored it");

        await w.Elapse(MinimumAge + Hour);
        AssertNoPurge(await RetentionAfterSettle(w, w.B), "at B after 90 days of running time, while its wall clock is 60 days past the delete's CreatedAt");

        await w.Elapse(TimeSpan.FromDays(30) - (2 * Hour));
        AssertNoPurge(await RetentionAfterSettle(w, w.B), "at B an hour before its wall clock is 90 days past the delete's CreatedAt and HLC");

        await w.Elapse(2 * Hour);
        AssertPurges(await RetentionAfterSettle(w, w.B), "at B once both clocks have passed the age: delayed, not lost", page);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-070 -----------------------------------------------------------------------------------

    // A deletes p at T0 and stores it at running time R. A day later A reboots with its wall clock
    // 100 days fast; the operating system's flag corroborates the time and T-5 accepts it, so A
    // writes again. A's own rows are 101 days old on its wall clock and 1 day old in its running
    // time: the row in which one clock has passed the age and the other has not. Nothing is purged
    // and nothing is pruned (K-1 reads K-2 too). B defers A's later write for skew meanwhile, which
    // retention at A does not read: B has acknowledged the delete and A's pulls from B are current.
    //   R + 1 d:          wall 101 d, running 1 d             -> nothing purged, nothing pruned
    //   R + 90 d - 1 h:   running 90 d - 1 h                  -> nothing purged, nothing pruned
    //   R + 90 d + 1 h:   running passed                      -> p purged; p's creation pruned
    [CaseFact("C-070", "K-2", "T-5")]
    public async Task C070_a_site_that_reboots_a_hundred_days_fast_and_accepts_the_time_purges_and_prunes_nothing_until_the_window_has_passed_in_running_time()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var other = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Other", "Text"))).Value.Page;
        var created = (await w.Log(w.A)).Changes.Single(c => c.Envelope.EntityId == page.Id && c.Envelope.Operation == OperationKind.Create).Ref;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        await w.Elapse(Day);

        await w.Skew(w.A, TimeSpan.FromDays(100));
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, other) { Title = "after the reboot" });
        Assert.Null((await w.Replication(w.A)).ReadOnly);

        AssertNoPurge(await RetentionAfterSettle(w, w.A), "with 101 days on A's wall clock and 1 day of its running time");
        Assert.Empty((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned);

        await w.Elapse(TimeSpan.FromDays(89) - Hour);
        AssertNoPurge(await RetentionAfterSettle(w, w.A), "an hour before 90 days of A's running time since it stored the delete");
        Assert.Empty((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned);

        await w.Elapse(2 * Hour);
        await w.Settle();
        Assert.Contains((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == created.Id);
        AssertPurges(await w.RunJob(w.A, SiteJob.Retention), "once 90 days of A's running time have passed since it stored the delete", page);
    }

    // ---- C-070: rule tests of K-2 ----------------------------------------------------------------

    // A writes x at T0; B acknowledges it. A's wall clock then moves 60 days ahead of its running
    // time, by a suspend of the machine (while B runs on) or by a jump of the wall clock alone, and
    // 31 days pass everywhere. x is 91 days old on A's wall clock and 31 days in its running time:
    // it is not pruned until 90 days of running time have passed.
    [CaseTheory("C-070", "K-2")]
    [InlineData("suspend")]
    [InlineData("jump")]
    public async Task C070_suspend_and_a_wall_clock_jump_do_not_hasten_the_pruning_of_a_change_row(string step)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var x = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"))).Last();
        await w.Settle();

        if (step == "suspend")
        {
            await w.Clock(w.A, new ClockStep.Suspend(TimeSpan.FromDays(60)));
            await w.Elapse(w.B, TimeSpan.FromDays(60));
        }
        else
        {
            await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromDays(60)));
        }

        await w.Elapse(TimeSpan.FromDays(31));
        Assert.DoesNotContain((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);

        await w.Elapse(TimeSpan.FromDays(59) - Hour);
        Assert.DoesNotContain((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);

        await w.Elapse(2 * Hour);
        Assert.Contains((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);
        Assert.Null(await w.StoredChange(w.A, x));
    }

    // ---- helpers ---------------------------------------------------------------------------------

    private static async Task<JobReport> RetentionAfterSettle(SpecWorld w, SiteRef site)
    {
        await w.Settle();
        return await w.RunJob(site, SiteJob.Retention);
    }

    private static void AssertNoPurge(JobReport report, string when)
    {
        if (report.PurgesIssued.Count != 0)
        {
            Assert.Fail($"Expected retention to issue no purge {when}: the minimum age must have passed on both clocks of K-2. It issued {string.Join(", ", report.PurgesIssued)}.");
        }
    }

    private static void AssertPurges(JobReport report, string when, params EntityRef[] expected)
    {
        if (!report.PurgesIssued.SequenceEqual(expected))
        {
            Assert.Fail($"Expected retention to purge {string.Join(", ", expected)} {when} (X-3, K-2), but it issued [{string.Join(", ", report.PurgesIssued)}].");
        }
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the clocks or the exchange did not move as the test arranged.");
}
