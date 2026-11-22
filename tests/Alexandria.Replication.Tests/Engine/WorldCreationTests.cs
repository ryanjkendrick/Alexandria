using Alexandria.Core;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Engine.Worlds;

namespace Alexandria.Replication.Tests.Engine;

// The engine's own tests (P0-5): how a world is built. They name no rule and no case.
public class WorldCreationTests
{
    [Fact]
    public async Task The_first_site_is_initialised_registers_the_second_and_the_second_is_seeded_from_it()
    {
        var (world, site) = await Create();
        await using var _ = world;

        Assert.Equal(
            [
                "A start", "A initialise", "A ConfigurePeer transaction 1", "A exports a seed", "B start",
                "B loads 'seed exported at A'", "B completes", "B ConfigurePeer transaction 1",
            ],
            site.Journal.Where(e => !e.Contains("answers", StringComparison.Ordinal)).Select(e => e.Split([':', ','])[0]));
        Assert.Equal([A, B], world.Sites);
        Assert.Equal(EntityKind.Principal, world.Administrator.Kind);
        Assert.NotEqual(world.Administrator, world.Jobs);
        Assert.Contains("B loads 'seed exported at A', peer A answered", site.Journal);
    }

    [Fact]
    public async Task Without_registered_peers_no_site_registers_the_other_and_without_a_connection_the_link_ends_down()
    {
        var (world, site) = await Create(WorldSpec.TwoSites with { RegisterPeers = false, Connected = false });
        await using var _ = world;

        Assert.Empty(site.Entries("ConfigurePeer"));
        Assert.Contains("B loads 'seed exported at A', peer A answered", site.Journal);
        Assert.Equal(ExchangeResult.Unreachable, (await world.Act(Pull.Everything(B, A))).Result);
    }

    [Fact]
    public async Task Site_identifiers_come_from_the_spec_or_from_the_seed()
    {
        var a = new SiteId(new Guid("00000000-0000-4000-8000-00000000000a"));
        var given = new WorldSpec(new ValueList<SiteSpec>([new SiteSpec("A") { Id = a }, new SiteSpec("B")]));
        var (world, _) = await Create(given);
        await using var first = world;
        var (again, _) = await Create(given);
        await using var second = again;

        Assert.Equal(a, (await world.Observe.Replication(A)).Site);
        Assert.Equal((await world.Observe.Replication(B)).Site, (await again.Observe.Replication(B)).Site);
        Assert.NotEqual(a, (await world.Observe.Replication(B)).Site);
    }

    [Fact]
    public async Task A_world_has_two_sites_with_different_names()
    {
        var one = new WorldSpec(new ValueList<SiteSpec>([new SiteSpec("A")]));
        var same = new WorldSpec(new ValueList<SiteSpec>([new SiteSpec("A"), new SiteSpec("A")]));

        await Assert.ThrowsAsync<ArgumentException>(() => Create(one));
        await Assert.ThrowsAsync<ArgumentException>(() => Create(same));
    }

    [Fact]
    public async Task Each_site_starts_at_the_world_start_plus_its_offset_with_its_own_flag()
    {
        var spec = new WorldSpec(new ValueList<SiteSpec>(
        [
            new SiteSpec("A"),
            new SiteSpec("B") { WallClockOffset = TimeSpan.FromMinutes(5), OperatingSystemSynchronised = false },
        ]));
        var (world, _) = await Create(spec);
        await using var _ = world;

        var a = await Clocks(world, A);
        var b = await Clocks(world, B);
        Assert.Equal(spec.Start, a.WallClock);
        Assert.True(a.OperatingSystemSynchronised);
        Assert.Equal(spec.Start + TimeSpan.FromMinutes(5), b.WallClock);
        Assert.False(b.OperatingSystemSynchronised);
        Assert.NotEqual(a.Boot, b.Boot);
        Assert.Equal(TimeSpan.Zero, b.SinceBootAwake);
    }
}
