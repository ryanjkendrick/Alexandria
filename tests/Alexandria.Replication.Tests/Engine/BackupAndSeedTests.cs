using Alexandria.Core;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Engine.Worlds;

namespace Alexandria.Replication.Tests.Engine;

// The engine's own tests (P0-5): backups, restores, seeds and new instances. The fake writes each
// write's text into its database, so a marker in a project's key shows which database holds it.
// They name no rule and no case.
public class BackupAndSeedTests
{
    private static async Task<int> Found(ISimulation world, TextScope scope, string marker) =>
        (await world.Observe.FindText(scope, marker)).Found.Count;

    [Fact]
    public async Task A_backup_holds_the_database_as_it_was_when_taken_and_a_restore_starts_from_it()
    {
        var (world, _) = await Create();
        await using var _ = world;
        await world.Act(Project(world, A, "M1"));
        var backup = await world.Act(new TakeBackup(A));
        await world.Act(Project(world, A, "M2"));

        Assert.Equal((1, 0), (await Found(world, new TextScope.Backup(backup), "M1"), await Found(world, new TextScope.Backup(backup), "M2")));
        Assert.Equal((1, 1), (await Found(world, new TextScope.Site(A), "M1"), await Found(world, new TextScope.Site(A), "M2")));

        var restored = (await world.Act(new RestoreBackup(backup) { Rejoin = true })).Instance;
        Assert.Equal((1, 0), (await Found(world, new TextScope.Site(restored), "M1"), await Found(world, new TextScope.Site(restored), "M2")));
        Assert.Equal(1, await Found(world, new TextScope.Backup(backup), "M1"));
        Assert.Equal(0, await Found(world, new TextScope.Site(B), "M1"));
    }

    [Fact]
    public async Task Putting_an_instance_back_overwrites_its_database_in_place_and_starts_it_again_on_the_same_machine()
    {
        var (world, site) = await Create();
        await using var _ = world;
        await world.Act(Project(world, A, "M1"));
        var backup = await world.Act(new TakeBackup(A));
        await world.Act(Project(world, A, "M2"));
        await world.Act(new ChangeClock(null, new ClockStep.Elapse(TimeSpan.FromMinutes(5))));
        var host = site[A];
        var before = await Clocks(world, A);

        var mark = site.Journal.Count;
        await world.Act(new PutBack(backup));

        Assert.Equal([A, B], world.Sites);
        Assert.Same(host, site[A]);
        Assert.True(host.IsRunning);
        Assert.Equal(["A stop", "A start"], site.Journal.Skip(mark).Select(e => e.Split(':')[0]));
        var after = await Clocks(world, A);
        Assert.Equal(
            (before.WallClock, before.Boot, before.SinceBootIncludingSuspend, before.SinceBootAwake),
            (after.WallClock, after.Boot, after.SinceBootIncludingSuspend, after.SinceBootAwake));
        Assert.Equal((1, 0), (await Found(world, new TextScope.Site(A), "M1"), await Found(world, new TextScope.Site(A), "M2")));
        Assert.Equal(1, await Found(world, new TextScope.Backup(backup), "M1"));

        // The backup is kept, and a stopped instance is started again too.
        await world.Act(Project(world, A, "M3"));
        await world.Act(new StopInstance(A));
        await world.Act(new PutBack(backup));
        Assert.True(host.IsRunning);
        Assert.Equal((1, 0), (await Found(world, new TextScope.Site(A), "M1"), await Found(world, new TextScope.Site(A), "M3")));
    }

    [Fact]
    public async Task A_restore_adopts_then_replays_from_the_peer_and_completes_unless_it_stops_before_the_replay()
    {
        var (world, site) = await Create();
        await using var _ = world;
        var backup = await world.Act(new TakeBackup(A));

        var mark = site.Journal.Count;
        var report = await world.Act(new RestoreBackup(backup) { Rejoin = true });
        Assert.Equal(new RestoreReport(new SiteRef("A", 2), RestoreStep.Open), report);
        Assert.Equal(
            ["A stop", "A#2 starts in RestoreBackup", "B answers 'incarnations, from A#2'", "A#2 restores, peer B answered",
                "A#2 pulls everything from B", "A#2 opens a pull from B",
                "B answers 'hello from A#2'", "A#2 asks B for chunk sets", "A#2 completes"],
            site.Journal.Skip(mark).Select(e => e.Split(':')[0]));

        mark = site.Journal.Count;
        var stopped = await world.Act(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(new RestoreReport(new SiteRef("A", 3), RestoreStep.Adopted), stopped);
        Assert.DoesNotContain(site.Journal.Skip(mark), e => e.Contains("opens a pull", StringComparison.Ordinal) || e.Contains("completes", StringComparison.Ordinal));
        Assert.Equal(new RestoreReport(new SiteRef("A", 3), RestoreStep.Open), await world.Act(new CompleteRestore(new SiteRef("A", 3))));
    }

    [Fact]
    public async Task Replacing_stops_the_most_recent_instance_of_the_site_and_without_replacement_it_keeps_running()
    {
        var (world, site) = await Create();
        await using var _ = world;
        var backup = await world.Act(new TakeBackup(A));

        var second = (await world.Act(new RestoreBackup(backup))).Instance;
        var third = (await world.Act(new RestoreBackup(backup))).Instance;
        var fourth = (await world.Act(new RestoreBackup(backup) { ReplaceInstance = false })).Instance;

        Assert.Equal([A, second, third, fourth, B], world.Sites);
        Assert.Equal([false, false, true, true], world.Sites.Take(4).Select(s => site[s].IsRunning));
    }

    [Fact]
    public async Task A_new_instance_keeps_the_replaced_wall_clock_or_takes_world_time_plus_its_offset_on_a_new_boot()
    {
        var spec = new WorldSpec(new ValueList<SiteSpec>([new SiteSpec("A") { OperatingSystemSynchronised = false }, new SiteSpec("B")]));
        var (world, _) = await Create(spec);
        await using var _ = world;
        var backup = await world.Act(new TakeBackup(A));
        await world.Act(new ChangeClock(null, new ClockStep.Elapse(TimeSpan.FromHours(1))));
        await world.Act(new ChangeClock(A, new ClockStep.JumpWallClock(TimeSpan.FromMinutes(10))));
        var replaced = await Clocks(world, A);

        var same = (await world.Act(new RestoreBackup(backup))).Instance;
        var offset = (await world.Act(new RestoreBackup(backup) { WallClockOffset = TimeSpan.FromMinutes(-30) })).Instance;
        var noReplacement = (await world.Act(new RestoreBackup(backup) { ReplaceInstance = false })).Instance;

        var sameClocks = await Clocks(world, same);
        Assert.Equal(replaced.WallClock, sameClocks.WallClock);
        Assert.NotEqual(replaced.Boot, sameClocks.Boot);
        Assert.Equal(TimeSpan.Zero, sameClocks.SinceBootIncludingSuspend);
        Assert.False(sameClocks.OperatingSystemSynchronised);
        Assert.Equal(spec.Start + TimeSpan.FromMinutes(30), (await Clocks(world, offset)).WallClock);
        Assert.Equal(spec.Start + TimeSpan.FromHours(1), (await Clocks(world, noReplacement)).WallClock);
    }

    [Fact]
    public async Task A_seed_rebuilds_the_other_site_into_a_new_instance_and_can_be_observed()
    {
        var (world, site) = await Create();
        await using var _ = world;
        var seed = await world.Act(new ExportSeed(A));

        var report = await world.Act(new SeedSite(seed, B) { StopBeforeReplay = true });

        Assert.Equal(new RestoreReport(new SiteRef("B", 2), RestoreStep.Adopted), report);
        Assert.False(site[B].IsRunning);
        Assert.Contains("B#2 loads 'seed exported at A', peer A answered", site.Journal);
        Assert.Equal(1, await Found(world, new TextScope.SeedExport(seed), "exported at A"));
        Assert.NotNull(await world.Observe.Seed(seed));
        await Assert.ThrowsAsync<InvalidOperationException>(() => world.Act(new SeedSite(seed, A)));
    }

    [Fact]
    public async Task Enabling_replication_replays_and_completes_unless_it_stops_before_the_replay()
    {
        var (world, site) = await Create();
        await using var _ = world;

        var mark = site.Journal.Count;
        Assert.Equal(RestoreStep.Open, (await world.Act(new EnableReplication(A))).Step);
        Assert.Single(site.Journal.Skip(mark), e => e.StartsWith("A opens a pull from B", StringComparison.Ordinal));

        Assert.Equal(RestoreStep.Adopted, (await world.Act(new EnableReplication(A) { StopBeforeReplay = true })).Step);
    }

    // An enabling at a restore that has adopted and waits is refused, and reports the step that the restore stands at.
    // Catches: the restore replayed and completed by the world, and the refusal lost with it.
    [Fact]
    public async Task A_refused_enabling_is_left_as_it_is_whatever_its_step()
    {
        var (world, site) = await Create();
        await using var _ = world;
        var refusal = new Refusal(RefusalKind.Invalid);
        site[A].EnablingRefusal = refusal;
        var mark = site.Journal.Count;

        Assert.Equal(new RestoreReport(A, RestoreStep.Adopted) { Refusal = refusal }, await world.Act(new EnableReplication(A)));

        Assert.DoesNotContain(site.Journal.Skip(mark), e => e.Contains("opens a pull", StringComparison.Ordinal) || e.Contains("completes", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_second_restore_without_replacement_takes_the_links_of_the_backed_up_instance_not_of_the_first_restore()
    {
        var (world, site) = await Create();
        await using var _ = world;
        var backup = await world.Act(new TakeBackup(A));
        var first = (await world.Act(new RestoreBackup(backup) { ReplaceInstance = false })).Instance;
        await world.Act(SetLink.Partition(first, B));

        var second = (await world.Act(new RestoreBackup(backup) { ReplaceInstance = false })).Instance;

        Assert.Contains($"{second} restores, peer B answered", site.Journal);
    }

    [Fact]
    public async Task A_restore_talks_to_the_most_recent_running_instance_of_the_peer_whose_link_is_up()
    {
        var (world, site) = await Create();
        await using var _ = world;
        var stale = (await world.Act(new RestoreBackup(await world.Act(new TakeBackup(B))) { ReplaceInstance = false })).Instance;
        await world.Act(SetLink.Partition(A, stale));

        var restored = (await world.Act(new RestoreBackup(await world.Act(new TakeBackup(A))))).Instance;
        Assert.Contains($"{restored} restores, peer B answered", site.Journal);

        await world.Act(SetLink.Heal(restored, stale));
        var again = (await world.Act(new RestoreBackup(await world.Act(new TakeBackup(restored))))).Instance;
        Assert.Contains($"{again} restores, peer {stale} answered", site.Journal);
    }

    [Fact]
    public async Task A_seeded_instance_takes_the_links_and_wall_clock_of_the_instance_it_rebuilds()
    {
        var (world, site) = await Create();
        await using var _ = world;
        var seed = await world.Act(new ExportSeed(A));
        await world.Act(SetLink.Partition(A, B));
        await world.Act(new ChangeClock(B, new ClockStep.JumpWallClock(TimeSpan.FromMinutes(10))));
        var rebuiltClock = (await Clocks(world, B)).WallClock;

        var seeded = (await world.Act(new SeedSite(seed, B) { StopBeforeReplay = true })).Instance;

        Assert.Contains($"{seeded} loads 'seed exported at A', peer A unreachable", site.Journal);
        Assert.Equal(rebuiltClock, (await Clocks(world, seeded)).WallClock);
    }

    [Fact]
    public async Task World_time_moves_only_with_steps_on_every_instance()
    {
        var (world, _) = await Create();
        await using var _ = world;
        var backup = await world.Act(new TakeBackup(A));
        await world.Act(new ChangeClock(A, new ClockStep.Elapse(TimeSpan.FromHours(1))));
        await world.Act(new ChangeClock(B, new ClockStep.Elapse(TimeSpan.FromHours(1))));

        var restored = (await world.Act(new RestoreBackup(backup) { ReplaceInstance = false })).Instance;
        Assert.Equal(world.Spec.Start, (await Clocks(world, restored)).WallClock);

        await world.Act(new ChangeClock(null, new ClockStep.Suspend(TimeSpan.FromHours(2))));
        var later = (await world.Act(new RestoreBackup(backup) { ReplaceInstance = false })).Instance;
        Assert.Equal(world.Spec.Start + TimeSpan.FromHours(2), (await Clocks(world, later)).WallClock);
    }
}
