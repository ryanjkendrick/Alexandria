using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// Finding 157 (T-5; decisions 84 and 85): the answer to the call an enable makes shows the instance
// its peer's clock whether or not the enable then adopts afresh. An instance opened isolated that
// has rebooted since, its time awaiting corroboration, accepts the time on that answer where the
// peer's clock agrees within the bound, the bound included, with no audit event, as an exchange
// accepts it; an enable that adopts nothing afresh does so as one that adopts afresh does. An enable
// that is refused, at the pruned-history check or at its fresh adoption, accepts nothing; nor does an
// enable that was given no answer, its peer out of reach or held deregistered.
public sealed class EnableCorroborationTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(60);

    // The hand-built history: B is restored isolated over itself, 91 days pass, B is stopped and
    // rebooted with the flag off, and replication is enabled at B with A in reach, A holding no later
    // incarnation of B. The enable commits at the adopted step under the incarnation B had, and the
    // time is accepted on A's clock: B's last corroboration is now, no alert of an uncorroborated
    // clock stands, and no audit event is written. Fails without the fix, at the bound as within it.
    [Theory]
    [InlineData(0)]
    [InlineData(60_000)]
    public async Task An_enable_that_adopts_nothing_afresh_accepts_an_awaiting_time_on_its_answer(int aheadOfPeerMilliseconds)
    {
        await using var w = await SpecWorld.TwoSites();
        var b2 = await IsolatedAndRebooted(w, TimeSpan.FromMilliseconds(aheadOfPeerMilliseconds));
        var incarnation = (await w.Replication(b2)).CurrentIncarnation;
        var audit = await AuditEventCount(w, b2);
        AssertSetup((await w.Report(b2)).Alerts.Any(a => a.IsActive && a.Kind == AlertKind.ClockUncorroborated), "B#2's time to await corroboration");

        var enabled = await w.Act(new EnableReplication(b2) { StopBeforeReplay = true });

        Assert.Equal(RestoreStep.Adopted, enabled.Step);
        Assert.Null(enabled.Refusal);
        Assert.Equal(incarnation, (await w.Replication(b2)).CurrentIncarnation);
        var clocks = (await w.Replication(b2)).Clocks;
        Assert.Equal(clocks.WallClock, clocks.LastCorroboratedWallClock);
        (await w.Report(b2)).AssertNoActiveAlert(AlertKind.ClockUncorroborated);
        Assert.Equal(audit, await AuditEventCount(w, b2));
    }

    // Control, passes either way: A's clock is further from B's than the bound. The time goes on
    // awaiting; the enable itself commits, as nothing about it is a write.
    [Fact]
    public async Task An_enable_whose_peer_clock_does_not_agree_leaves_the_time_awaiting()
    {
        await using var w = await SpecWorld.TwoSites();
        var b2 = await IsolatedAndRebooted(w, Bound + TimeSpan.FromMilliseconds(1));
        var before = (await w.Replication(b2)).Clocks.LastCorroboratedWallClock;

        var enabled = await w.Act(new EnableReplication(b2) { StopBeforeReplay = true });

        Assert.Equal(RestoreStep.Adopted, enabled.Step);
        Assert.Equal(before, (await w.Replication(b2)).Clocks.LastCorroboratedWallClock);
        (await w.Report(b2)).AssertAlertActive(AlertKind.ClockUncorroborated);
    }

    // Control, passes either way: the enable is stopped at the pruned-history check. B's old instance
    // runs on beside B#2 and acknowledges x, which A writes after the backup and, 91 days on, prunes:
    // A cannot serve its stream from where B#2 holds it. A refused enable changes nothing, an
    // acceptance included.
    [Fact]
    public async Task An_enable_stopped_at_the_pruned_history_check_accepts_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "P"));
        await w.Settle();
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.OpenIsolated, $"B#2 to open isolated ({restored.Step})");
        var b2 = restored.Instance;
        var x = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"))).Last();
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Settle();
        AssertSetup((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == x.Id), "A to prune x");
        await Reboot(w, b2, TimeSpan.Zero);
        var before = (await w.Replication(b2)).Clocks.LastCorroboratedWallClock;

        var enabled = await w.Act(new EnableReplication(b2) { StopBeforeReplay = true });

        AssertSetup(enabled.Step == RestoreStep.PrunedHistory, $"the enable to stop at pruned history ({enabled.Step})");
        Assert.Equal(before, (await w.Replication(b2)).Clocks.LastCorroboratedWallClock);
        (await w.Report(b2)).AssertAlertActive(AlertKind.ClockUncorroborated);
    }

    // Control, passes either way: B#2 has not rebooted, so its time does not await. The enable
    // changes nothing about its clock's acceptance: its last corroboration stays where it was.
    [Fact]
    public async Task An_enable_whose_time_does_not_await_changes_nothing_about_its_clock()
    {
        await using var w = await SpecWorld.TwoSites();
        var b2 = await OpenedIsolated(w);
        await w.Elapse(TimeSpan.FromHours(1));
        var before = (await w.Replication(b2)).Clocks.LastCorroboratedWallClock;

        var enabled = await w.Act(new EnableReplication(b2) { StopBeforeReplay = true });

        Assert.Equal(RestoreStep.Adopted, enabled.Step);
        Assert.Equal(before, (await w.Replication(b2)).Clocks.LastCorroboratedWallClock);
        (await w.Report(b2)).AssertNoActiveAlert(AlertKind.ClockUncorroborated);
    }

    // Control, passes either way: the link to A is down, so the call has no answer. B#2 stays opened
    // isolated and its time goes on awaiting.
    [Fact]
    public async Task An_enable_whose_peer_cannot_be_reached_accepts_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        var b2 = await IsolatedAndRebooted(w, TimeSpan.Zero);
        await w.Cut(b2, w.A);
        var before = (await w.Replication(b2)).Clocks.LastCorroboratedWallClock;

        var enabled = await w.Act(new EnableReplication(b2) { StopBeforeReplay = true });

        Assert.Equal(RestoreStep.OpenIsolated, enabled.Step);
        Assert.Equal(before, (await w.Replication(b2)).Clocks.LastCorroboratedWallClock);
        (await w.Report(b2)).AssertAlertActive(AlertKind.ClockUncorroborated);
    }

    // Control, passes either way: B deregistered A before the backup, so B#2's rows hold its only
    // peer deregistered and the enable asks A nothing (decision 48). B#2, left with no peer, does not
    // await corroboration in the sense of a refusal (it accepts its time with an audit event at its
    // first write); the enable, which writes nothing, accepts nothing and writes no event.
    [Fact]
    public async Task An_enable_whose_rows_hold_the_peer_deregistered_accepts_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        var b2 = await IsolatedAndRebooted(w, TimeSpan.Zero, settle: false);
        var before = (await w.Replication(b2)).Clocks.LastCorroboratedWallClock;
        var audit = await AuditEventCount(w, b2);

        var enabled = await w.Act(new EnableReplication(b2) { StopBeforeReplay = true });

        Assert.Equal(RestoreStep.Adopted, enabled.Step);
        Assert.Equal(before, (await w.Replication(b2)).Clocks.LastCorroboratedWallClock);
        Assert.Equal(audit, await AuditEventCount(w, b2));
    }

    // Decision 84's case, unchanged, passes either way: A holds a later incarnation of B (B#3,
    // restored rejoining beside B#2), so the enable adopts afresh. Where A's clock agrees the time is
    // accepted and the adoption judged as a write of a running site is; where it does not, the fresh
    // adoption is refused as uncorroborated, B#2 stays opened isolated under its incarnation, and the
    // refused enable accepts nothing.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_enable_that_adopts_afresh_accepts_on_its_answer_and_a_refused_one_accepts_nothing(bool agrees)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "P"));
        await w.Settle();
        var isolated = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { ReplaceInstance = false });
        AssertSetup(isolated.Step == RestoreStep.OpenIsolated, $"B#2 to open isolated ({isolated.Step})");
        var b2 = isolated.Instance;
        await w.Elapse(TimeSpan.FromMinutes(1));
        var current = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(current.Step == RestoreStep.Open, $"B#3 to open ({current.Step})");
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(91));
        await Reboot(w, b2, agrees ? TimeSpan.Zero : Bound + TimeSpan.FromMilliseconds(1));
        var incarnation = (await w.Replication(b2)).CurrentIncarnation;
        var before = (await w.Replication(b2)).Clocks.LastCorroboratedWallClock;

        var enabled = await w.Act(new EnableReplication(b2) { StopBeforeReplay = true });

        var clocks = (await w.Replication(b2)).Clocks;
        if (agrees)
        {
            Assert.Equal(RestoreStep.Adopted, enabled.Step);
            Assert.NotEqual(incarnation, (await w.Replication(b2)).CurrentIncarnation);
            Assert.Equal(clocks.WallClock, clocks.LastCorroboratedWallClock);
            (await w.Report(b2)).AssertNoActiveAlert(AlertKind.ClockUncorroborated);
        }
        else
        {
            Assert.Equal(RestoreStep.OpenIsolated, enabled.Step);
            Assert.Equal(ReadOnlyReason.ClockUncorroborated, enabled.Refusal?.ReadOnlyReason);
            Assert.Equal(incarnation, (await w.Replication(b2)).CurrentIncarnation);
            Assert.Equal(before, clocks.LastCorroboratedWallClock);
            (await w.Report(b2)).AssertAlertActive(AlertKind.ClockUncorroborated);
        }
    }

    /// <summary>B#2, B restored isolated over itself after a project of A's settled.</summary>
    private static async Task<SiteRef> OpenedIsolated(SpecWorld w, bool settle = true)
    {
        if (settle)
        {
            await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "P"));
            await w.Settle();
        }

        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)));
        AssertSetup(restored.Step == RestoreStep.OpenIsolated, $"B#2 to open isolated ({restored.Step})");
        return restored.Instance;
    }

    /// <summary>B#2 opened isolated, then 91 days on stopped and rebooted with the flag off, its wall clock <paramref name="aheadOfPeer"/> ahead of A's.</summary>
    private static async Task<SiteRef> IsolatedAndRebooted(SpecWorld w, TimeSpan aheadOfPeer, bool settle = true)
    {
        var b2 = await OpenedIsolated(w, settle);
        await w.Elapse(TimeSpan.FromDays(91));
        await Reboot(w, b2, aheadOfPeer);
        return b2;
    }

    /// <summary>The instance is stopped and its machine rebooted with the operating system's flag off; its time then awaits corroboration.</summary>
    private static async Task Reboot(SpecWorld w, SiteRef instance, TimeSpan wallClockError)
    {
        await w.StopInstance(instance);
        await w.Clock(instance, new ClockStep.Reboot(TimeSpan.Zero, OperatingSystemSynchronised: false) { WallClockError = wallClockError });
    }

    private static async Task<int> AuditEventCount(SpecWorld w, SiteRef site) => (await w.Registers(site)).AuditEvents.Count;

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
