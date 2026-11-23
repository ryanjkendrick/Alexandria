using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_8;

// Rule T-5 (an origin does not stamp a write from a jumped clock), case C-129, which passes at
// P0-8: within one boot the guard has two references, the last HLC the site stamped and the time
// accepted when the boot began, each carried forward by the time elapsed on the monotonic clock
// that counts suspend, and it measures from whichever puts the wall clock less far ahead. These
// tests use only site A, its clock steps and the creation of projects, and read the outcomes, the
// HLCs and the alerts: no exchange.
//
// Times are written relative to T, the wall clock at A's first start when the world was built,
// which is also the time accepted when A's boot began; m is A's monotonic reading since that boot
// began, which starts at 0. The skew bound is the default 60 seconds: more than the bound ahead is
// refused, exactly the bound is accepted. A clock step on A alone moves A only.
//
// That a corroboration by an exchange later in the boot does not move the second reference needs
// the exchange (P0-9); it belongs on C-119, the case of P0-9 that lists T-5, and is not here.
public sealed class ClockSetBackTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(60);

    // The clock is set back 90 s and a write is made a minute later. The HLC continues on its
    // logical counter (T-5 needs no guard for a backward jump), so the last HLC is still T, but it
    // was taken at m = 60. Three minutes later the clock is put right and overshoots by 10 s:
    //
    //   wall                                  T + 150 + 100 = T + 250, at m = 240
    //   last HLC, carried forward             T + (240 - 60) = T + 180  -> 70 s ahead: refused alone
    //   boot's accepted time, carried forward T + 240                   -> 10 s ahead: accepted
    //
    // so the write is accepted. Then a real jump of 120 s: the last HLC is now that write, T + 250
    // at m = 240, so the wall clock T + 370 is 120 s ahead of it and 130 s ahead of T + 240: refused
    // under both.
    [CaseFact("C-129", "T-5")]
    public async Task C129_a_clock_set_back_a_write_time_passing_and_the_clock_put_right_is_accepted_and_a_real_jump_beyond_the_bound_is_still_refused()
    {
        await using var w = await SpecWorld.TwoSites();
        var first = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "first", "First"));

        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromSeconds(-90)));
        await w.Elapse(w.A, TimeSpan.FromSeconds(60));
        var behind = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "behind", "Behind"));
        AssertStampedOnTheLogicalCounter(first, behind);

        await w.Elapse(w.A, TimeSpan.FromSeconds(180));
        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromSeconds(100)));
        var putRight = await w.Act(new CreateProject(w.A, w.Admin, "put-right", "Put right"));

        putRight.AssertCommitted("a write 70 s ahead of the last HLC but 10 s ahead of the time accepted when the boot began, each carried forward");
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.ClockJumped);

        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromSeconds(120)));
        (await w.Act(new CreateProject(w.A, w.Admin, "jumped", "Jumped")))
            .AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockJumped);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.ClockJumped);
    }

    // The same set-back, write and three minutes, the clock then put right to T + 150 + x:
    //
    //   x = 150 s       wall T + 300: 60 s ahead of T + 240 (exactly the bound), 120 s ahead of T + 180
    //   x = 150.001 s   wall T + 300.001: 60.001 s ahead of T + 240, 120.001 s ahead of T + 180
    //
    // The first is accepted, the second refused: the rule measures from the boot's reference here,
    // and exactly the bound is accepted.
    [CaseTheory("C-129", "T-5")]
    [InlineData(150_000, true)]
    [InlineData(150_001, false)]
    public async Task C129_a_clock_put_right_to_exactly_the_bound_ahead_of_the_time_accepted_when_the_boot_began_is_accepted_and_a_millisecond_more_is_refused(int putRightMilliseconds, bool accepted)
    {
        await using var w = await SpecWorld.TwoSites();
        var first = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "first", "First"));
        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromSeconds(-90)));
        await w.Elapse(w.A, TimeSpan.FromSeconds(60));
        var behind = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "behind", "Behind"));
        AssertStampedOnTheLogicalCounter(first, behind);
        await w.Elapse(w.A, TimeSpan.FromSeconds(180));

        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromMilliseconds(putRightMilliseconds)));
        var write = await w.Act(new CreateProject(w.A, w.Admin, "put-right", "Put right"));

        if (accepted)
        {
            write.AssertCommitted("a write exactly the bound ahead of the time accepted when the boot began, carried forward");
            (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.ClockJumped);
        }
        else
        {
            write.AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockJumped);
            (await w.Report(w.A)).AssertAlertActive(AlertKind.ClockJumped);
        }
    }

    // The other side of "whichever puts the wall clock less far ahead": a clock that gains 50 s, a
    // write, ten minutes of running, 50 s more, a write.
    //
    //   gain 1: wall T + 50, m = 0      last HLC T: 50 s ahead                boot's T: 50 s ahead
    //           -> accepted, stamps T + 50 at m = 0
    //   ten minutes: wall T + 650, m = 600
    //   gain 2: wall T + 700, m = 600   last HLC carried forward T + 650: 50 s ahead -> accepted
    //           (boot's time carried forward T + 600: 100 s ahead; the last HLC not carried
    //           forward, T + 50: 650 s ahead; either alone would refuse)
    //           -> stamps T + 700 at m = 600
    //   jump:   wall T + 761, m = 600   last HLC T + 700: 61 s ahead          boot's T + 600: 161 s
    //           -> refused under both
    //
    // A clock that gains a little at a time passes the guard while it writes; T-8 reports it.
    [CaseFact("C-129", "T-5")]
    public async Task C129_a_clock_that_gains_within_the_bound_before_each_write_is_measured_from_the_last_hlc_so_no_write_is_refused_until_a_jump_beyond_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var first = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "first", "First"));

        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromSeconds(50)));
        var gained = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "gained", "Gained once"));
        Assert.Equal(first.Hlc!.Value.PhysicalMilliseconds + (long)TimeSpan.FromSeconds(50).TotalMilliseconds, gained.Hlc!.Value.PhysicalMilliseconds);
        await w.Elapse(w.A, TimeSpan.FromMinutes(10));

        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromSeconds(50)));
        (await w.Act(new CreateProject(w.A, w.Admin, "gained-again", "Gained twice")))
            .AssertCommitted("a write 50 s ahead of the last HLC carried forward, 100 s ahead of the time accepted when the boot began, and 650 s ahead of the last HLC not carried forward");
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.ClockJumped);

        await w.Clock(w.A, new ClockStep.JumpWallClock(Bound + TimeSpan.FromSeconds(1)));
        (await w.Act(new CreateProject(w.A, w.Admin, "jumped", "Jumped")))
            .AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockJumped);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.ClockJumped);
    }

    // A write after the clock was set back is stamped on the logical counter: its HLC keeps the
    // earlier physical time and is above the earlier HLC (T-3, T-5). So the last HLC is still T,
    // taken at the time of this write.
    private static void AssertStampedOnTheLogicalCounter(WriteOutcome<EntityRef> earlier, WriteOutcome<EntityRef> later)
    {
        Assert.Equal(earlier.Hlc!.Value.PhysicalMilliseconds, later.Hlc!.Value.PhysicalMilliseconds);
        Assert.True(later.Hlc > earlier.Hlc, "A write after a backward jump is stamped above the last HLC, on its logical counter.");
    }
}
