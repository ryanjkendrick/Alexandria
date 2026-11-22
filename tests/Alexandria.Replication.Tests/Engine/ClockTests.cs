using Alexandria.Core;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Engine.Worlds;

namespace Alexandria.Replication.Tests.Engine;

// The engine's own tests (P0-5): every clock step moves exactly what Semantics.cs says, read back
// through the sources the instance's host was given. Running time is the product's and is not
// here. They name no rule and no case.
public class ClockTests
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private static Task<Done> Clock(ISimulation world, SiteRef? site, ClockStep step) => world.Act(new ChangeClock(site, step));

    [Fact]
    public async Task Elapse_moves_the_wall_clock_and_both_readings_of_a_running_instance()
    {
        var (world, _) = await Create();
        await using var _ = world;
        var before = await Clocks(world, A);

        await Clock(world, A, new ClockStep.Elapse(Hour));

        var after = await Clocks(world, A);
        Assert.Equal(before.WallClock + Hour, after.WallClock);
        Assert.Equal(before.SinceBootIncludingSuspend + Hour, after.SinceBootIncludingSuspend);
        Assert.Equal(before.SinceBootAwake + Hour, after.SinceBootAwake);
        Assert.Equal(before.Boot, after.Boot);
    }

    [Fact]
    public async Task Elapse_moves_the_same_on_a_stopped_instance_and_leaves_it_stopped()
    {
        var (world, site) = await Create();
        await using var _ = world;
        await world.Act(new StopInstance(A));
        var before = await Clocks(world, A);

        await Clock(world, A, new ClockStep.Elapse(Hour));

        var after = await Clocks(world, A);
        Assert.Equal(before.WallClock + Hour, after.WallClock);
        Assert.Equal(before.SinceBootIncludingSuspend + Hour, after.SinceBootIncludingSuspend);
        Assert.Equal(before.SinceBootAwake + Hour, after.SinceBootAwake);
        Assert.False(site[A].IsRunning);
    }

    [Fact]
    public async Task Jumping_or_setting_the_wall_clock_moves_it_alone()
    {
        var (world, _) = await Create();
        await using var _ = world;
        var before = await Clocks(world, A);

        await Clock(world, A, new ClockStep.JumpWallClock(-Hour));
        var jumped = await Clocks(world, A);
        var value = new DateTimeOffset(2030, 6, 1, 12, 0, 0, TimeSpan.Zero);
        await Clock(world, A, new ClockStep.SetWallClock(value));
        var set = await Clocks(world, A);

        Assert.Equal(before.WallClock - Hour, jumped.WallClock);
        Assert.Equal(value, set.WallClock);
        Assert.Equal(before with { WallClock = value }, set);
    }

    [Fact]
    public async Task Suspend_moves_the_wall_clock_and_the_suspend_counting_reading_only()
    {
        var (world, _) = await Create();
        await using var _ = world;
        var before = await Clocks(world, A);

        await Clock(world, A, new ClockStep.Suspend(Hour));

        var after = await Clocks(world, A);
        Assert.Equal(before.WallClock + Hour, after.WallClock);
        Assert.Equal(before.SinceBootIncludingSuspend + Hour, after.SinceBootIncludingSuspend);
        Assert.Equal(before.SinceBootAwake, after.SinceBootAwake);
    }

    [Fact]
    public async Task Restarting_the_service_stops_it_moves_both_readings_and_starts_it_in_the_same_boot()
    {
        var (world, site) = await Create();
        await using var _ = world;
        var before = await Clocks(world, A);
        var journalBefore = site.Journal.Count;

        await Clock(world, A, new ClockStep.RestartService(Hour));

        var after = await Clocks(world, A);
        Assert.Equal(before.WallClock + Hour, after.WallClock);
        Assert.Equal(before.SinceBootIncludingSuspend + Hour, after.SinceBootIncludingSuspend);
        Assert.Equal(before.SinceBootAwake + Hour, after.SinceBootAwake);
        Assert.Equal(before.Boot, after.Boot);
        var steps = site.Journal.Skip(journalBefore).ToList();
        Assert.Equal("A stop", steps[0]);
        Assert.StartsWith($"A start: wall {after.WallClock:O}", steps[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_step_that_starts_the_service_starts_a_named_stopped_instance()
    {
        var (world, site) = await Create();
        await using var _ = world;
        await world.Act(new StopInstance(A));

        await Clock(world, A, new ClockStep.RestartService(Hour));
        Assert.True(site[A].IsRunning);

        await world.Act(new StopInstance(A));
        await Clock(world, A, new ClockStep.Reboot(Hour, true));
        Assert.True(site[A].IsRunning);
    }

    [Fact]
    public async Task Reboot_starts_a_new_boot_at_zero_with_the_wall_clock_moved_by_downtime_and_error()
    {
        var (world, site) = await Create();
        await using var _ = world;
        await Clock(world, A, new ClockStep.Elapse(Hour));
        var before = await Clocks(world, A);

        await Clock(world, A, new ClockStep.Reboot(Hour, OperatingSystemSynchronised: false) { WallClockError = TimeSpan.FromSeconds(90) });

        var after = await Clocks(world, A);
        Assert.Equal(before.WallClock + Hour + TimeSpan.FromSeconds(90), after.WallClock);
        Assert.NotEqual(before.Boot, after.Boot);
        Assert.Equal(TimeSpan.Zero, after.SinceBootIncludingSuspend);
        Assert.Equal(TimeSpan.Zero, after.SinceBootAwake);
        Assert.False(after.OperatingSystemSynchronised);
        Assert.Equal(["A stop", $"A start: wall {after.WallClock:O}, boot {after.Boot}, 0/0"], site.Journal.TakeLast(2));
    }

    [Fact]
    public async Task Setting_the_operating_system_flag_changes_it_alone()
    {
        var (world, _) = await Create();
        await using var _ = world;
        var before = await Clocks(world, A);

        await Clock(world, A, new ClockStep.SetOperatingSystemSynchronised(false));

        Assert.Equal(before with { OperatingSystemSynchronised = false }, await Clocks(world, A));
    }

    [Fact]
    public async Task A_step_on_one_instance_moves_that_instance_only()
    {
        var (world, _) = await Create();
        await using var _ = world;
        var b = await Clocks(world, B);

        await Clock(world, A, new ClockStep.Elapse(Hour));
        await Clock(world, A, new ClockStep.Reboot(Hour, true));

        Assert.Equal(b, await Clocks(world, B));
    }

    [Fact]
    public async Task A_step_on_every_instance_moves_stopped_ones_too_and_restarts_only_those_running()
    {
        var (world, site) = await Create();
        await using var _ = world;
        await world.Act(new StopInstance(B));
        var (a, b) = (await Clocks(world, A), await Clocks(world, B));

        await Clock(world, null, new ClockStep.Elapse(Hour));
        Assert.Equal(a.WallClock + Hour, (await Clocks(world, A)).WallClock);
        Assert.Equal(b.WallClock + Hour, (await Clocks(world, B)).WallClock);

        await Clock(world, null, new ClockStep.Reboot(Hour, true));
        Assert.Equal(TimeSpan.Zero, (await Clocks(world, B)).SinceBootAwake);
        Assert.True(site[A].IsRunning);
        Assert.False(site[B].IsRunning);
    }

    [Fact]
    public async Task A_duration_of_time_passing_is_never_negative()
    {
        var (world, _) = await Create();
        await using var _ = world;
        var before = await Clocks(world, A);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Clock(world, null, new ClockStep.Elapse(-Hour)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Clock(world, A, new ClockStep.Suspend(-Hour)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Clock(world, A, new ClockStep.Reboot(-Hour, true)));
        Assert.Equal(before, await Clocks(world, A));
    }

    [Fact]
    public async Task Identifiers_and_time_reach_the_product_only_through_the_instance_sources()
    {
        var (world, _) = await Create();
        await using var _ = world;
        await Clock(world, A, new ClockStep.SetWallClock(new DateTimeOffset(2031, 1, 1, 0, 0, 0, TimeSpan.Zero)));

        var outcome = await world.Act(Project(world, A, "k"));

        // The fake stamps its change with the wall clock it was given and an identifier from its source.
        Assert.Equal(new DateTimeOffset(2031, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(), outcome.Hlc!.Value.PhysicalMilliseconds);
        Assert.Equal(7, outcome.Changes[0].Id.Value.Version);
    }
}
