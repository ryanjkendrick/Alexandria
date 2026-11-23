using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_8;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_9;

// Rule T-5 where it meets the exchange, case C-119 (placed at P0-9, which first has the exchange).
// The sentences these tests cover:
// - the guard's first reference is the last HLC the site itself stamped in this boot: a received
//   change raises the site's HLC and is no evidence about its own clock;
// - a received change applied while a rebooted time awaits corroboration is no evidence either: the
//   site goes on awaiting corroboration;
// - a corroboration by an exchange later in the boot moves the readings of T-8 and not the guard's
//   second reference, the time accepted when the boot began;
// - a time awaiting corroboration is accepted when an exchange shows the peer's clock agreeing
//   within the bound, the bound included, on either side of the exchange, and not a millisecond
//   beyond it.
// Spec/P0-8/CorroborationTests.cs already shows on C-119 that the puller and the responder are
// each corroborated by an exchange whose clocks agree, that a peer two hours apart corroborates
// nothing, and that a peer exactly the bound behind the puller does; the theory below adds the
// rows it lacks: a millisecond beyond the bound on each side, and the bound on the responder's side.
//
// Times are relative to T, the world's start, at which both sites first started; m is a site's
// monotonic reading since its boot began. The skew bound is the default 60 seconds: more than the
// bound ahead is refused, exactly the bound is accepted, and agreement within the bound includes it.
public sealed class ClockAtExchangeTests
{
    private static readonly TimeSpan TwoHours = TimeSpan.FromHours(2);

    // A stamps a write at T (m = 0). B's clock runs 50 s ahead after a reboot, which B accepts at
    // once (within the bound of its last HLC), and B writes at T + 50. A pulls it: 50 s ahead of
    // A's reference time T, within the skew bound, so it is applied and raises A's HLC to T + 50.
    // A's wall clock then jumps by x, with no time passing (m = 0):
    //
    //   x = 60 s       60 s ahead of A's own last stamp T and of the boot's time T     -> accepted
    //   x = 60.001 s   60.001 s ahead of both                                          -> refused
    //                  (10.001 s ahead of the received HLC T + 50, which an engine that
    //                  measured from the site's HLC would accept)
    [CaseTheory("C-119", "T-5")]
    [InlineData(60_000, true)]
    [InlineData(60_001, false)]
    public async Task C119_a_received_change_raises_the_hlc_but_the_guard_measures_from_the_last_hlc_the_site_itself_stamped(int jumpMilliseconds, bool accepted)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var own = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "own", "Stamped at A"));
        await w.Skew(w.B, TimeSpan.FromSeconds(50));
        var received = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ahead", "Stamped at B, 50 s ahead"))).Last();
        Assert.Equal(own.Hlc!.Value.PhysicalMilliseconds + 50_000, received.Hlc.PhysicalMilliseconds);

        (await w.Pull(w.A, w.B)).Got(received)
            .AssertDisposition(ChangeDisposition.Applied, "B's change, 50 s ahead of A's reference time")
            .AssertMovedClock(true, "B's change, applied");
        Assert.True((await w.Replication(w.A)).LastHlc >= received.Hlc, "T-3: A's HLC advanced to the received change.");

        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromMilliseconds(jumpMilliseconds)));
        var write = await w.Act(new CreateProject(w.A, w.Admin, "after-the-jump", "After the jump"));

        if (accepted)
        {
            write.AssertCommitted("a write exactly the bound ahead of A's own last stamp");
        }
        else
        {
            write.AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockJumped);
            (await w.Report(w.A)).AssertAlertActive(AlertKind.ClockJumped);
        }
    }

    // A reboots for two hours with its flag off while B's clock stands still: A's wall clock is
    // T + 2 h, two hours ahead of its last HLC, so its time awaits corroboration. B accepts a
    // reboot two hours ahead on its flag, stamps a change at T + 2 h, and its clock is then set
    // back to T. A pulls the change:
    //
    //   B's wall clock in the answer        T, two hours apart from A's     -> no corroboration
    //   the change's HLC                    T + 2 h, 0 s ahead of A's reference time T + 2 h
    //                                       -> applied, and A's HLC rises to T + 2 h
    //
    // The received HLC agrees with A's wall clock exactly, but it is no evidence about A's own
    // clock: A still refuses writes as uncorroborated. Once B's clock is put right, an exchange
    // corroborates A's time and A writes.
    [CaseFact("C-119", "T-5")]
    public async Task C119_a_change_applied_while_a_rebooted_time_awaits_corroboration_is_no_evidence_and_the_site_goes_on_awaiting()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.Clock(w.A, new ClockStep.Reboot(TwoHours, OperatingSystemSynchronised: false));
        (await w.Act(new CreateProject(w.A, w.Admin, "awaiting", "Awaiting")))
            .AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated);

        await w.Skew(w.B, TwoHours);
        var received = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "from-b", "Stamped two hours ahead"))).Last();
        await w.Clock(w.B, new ClockStep.JumpWallClock(-TwoHours));

        (await w.Pull(w.A, w.B)).Got(received)
            .AssertDisposition(ChangeDisposition.Applied, "B's change, stamped at A's own wall clock")
            .AssertMovedClock(true, "B's change, applied");
        Assert.True((await w.Replication(w.A)).LastHlc >= received.Hlc, "T-3: A's HLC advanced to the received change.");

        (await w.Act(new CreateProject(w.A, w.Admin, "still-awaiting", "Still awaiting")))
            .AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated);
        Assert.Equal(ReadOnlyReason.ClockUncorroborated, (await w.Replication(w.A)).ReadOnly);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.ClockUncorroborated);

        await w.Clock(w.B, new ClockStep.JumpWallClock(TwoHours));
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await ClockGuardTests.AssertCorroboratedNow(w, w.A);
        (await w.Act(new CreateProject(w.A, w.Admin, "corroborated", "Corroborated"))).AssertCommitted("a write once the peer's clock agreed");
    }

    // A stamps a write at T (m = 0). Its wall clock then jumps 50 s, with no write, and a
    // handshake with B (whose clock reads T) shows the two clocks 50 s apart, within the bound: a
    // corroboration, which moves A's readings of T-8 to T + 50. The clock jumps 50 s more:
    //
    //   wall T + 100, m = 0   own last stamp T: 100 s ahead   boot's time T: 100 s ahead -> refused
    //                         (an engine that re-based the second reference on the corroboration,
    //                         at T + 50, would find it 50 s ahead and accept)
    [CaseFact("C-119", "T-5")]
    public async Task C119_a_corroboration_by_an_exchange_later_in_the_boot_moves_the_readings_of_t8_and_not_the_time_the_guard_measures_from()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "own", "Stamped at A"));

        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromSeconds(50)));
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await ClockGuardTests.AssertCorroboratedNow(w, w.A);

        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromSeconds(50)));
        (await w.Act(new CreateProject(w.A, w.Admin, "jumped", "Jumped")))
            .AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockJumped);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.ClockJumped);
    }

    // One site reboots for two hours with its flag off while the other's clock stands still; the
    // other's clock then runs on until it is d behind. A pulls from B in a handshake, so the site
    // awaiting corroboration is the puller (A) or the responder (B):
    //
    //   side        d           the clocks in the exchange       the awaiting site
    //   puller      60.001 s    60.001 s apart                   goes on refusing
    //   responder   60 s        exactly the bound apart          accepts its time and writes
    //   responder   60.001 s    60.001 s apart                   goes on refusing
    //
    // Agreement is two-sided: a peer whose clock is ahead of the awaiting site's by more than the
    // bound corroborates nothing either. A negative d makes the other's clock run on past the
    // awaiting site's by that much:
    //
    //   puller      -60.001 s   the peer 60.001 s ahead          goes on refusing
    //   responder   -60 s       the peer exactly the bound ahead accepts its time and writes
    [CaseTheory("C-119", "T-5")]
    [InlineData(true, 60_001, false)]
    [InlineData(false, 60_000, true)]
    [InlineData(false, 60_001, false)]
    [InlineData(true, -60_001, false)]
    [InlineData(false, -60_000, true)]
    public async Task C119_a_time_awaiting_corroboration_is_accepted_when_either_side_of_an_exchange_shows_the_peers_clock_within_the_bound_and_not_a_millisecond_beyond(
        bool awaitingSiteIsPuller, int behindMilliseconds, bool accepted)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (awaiting, other) = awaitingSiteIsPuller ? (w.A, w.B) : (w.B, w.A);

        await w.Clock(awaiting, new ClockStep.Reboot(TwoHours, OperatingSystemSynchronised: false));
        await w.Elapse(other, TwoHours - TimeSpan.FromMilliseconds(behindMilliseconds));
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        var write = await w.Act(new CreateProject(awaiting, w.Admin, "after-the-exchange", "After the exchange"));

        if (accepted)
        {
            await ClockGuardTests.AssertCorroboratedNow(w, awaiting);
            write.AssertCommitted("a write once the peer's clock agreed within the bound, the bound included");
        }
        else
        {
            write.AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated);
            (await w.Report(awaiting)).AssertAlertActive(AlertKind.ClockUncorroborated);
        }
    }
}
