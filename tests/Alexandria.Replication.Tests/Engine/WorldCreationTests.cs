using Alexandria.Core;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Engine.Worlds;

namespace Alexandria.Replication.Tests.Engine;

// The engine's own tests (P0-5): how a world is built. They name no rule and no case.
public class WorldCreationTests
{
    [Fact]
    public async Task The_first_site_is_initialised_registers_the_second_and_the_second_is_seeded_from_it_which_registers_the_first()
    {
        var (world, site) = await Create();
        await using var _ = world;

        Assert.Equal(
            [
                "A starts in Initialise", "A initialise", "A ConfigurePeer transaction 1", "A exports a seed", "B starts in LoadSeed",
                "B loads 'seed exported at A'", "B completes",
            ],
            site.Journal.Where(e => !e.Contains("answers", StringComparison.Ordinal)).Select(e => e.Split([':', ','])[0]));
        Assert.Equal([A, B], world.Sites);
        Assert.Equal(EntityKind.Principal, world.Administrator.Kind);
        Assert.NotEqual(world.Administrator, world.Jobs);
        Assert.Contains("B loads 'seed exported at A', peer A answered", site.Journal);
    }

    [Fact]
    public async Task Without_registered_peers_the_engine_registers_no_peer_and_without_a_connection_the_link_ends_down()
    {
        var (world, site) = await Create(WorldSpec.TwoSites with { RegisterPeers = false, Connected = false });
        await using var _ = world;

        Assert.Empty(site.Entries("ConfigurePeer"));
        Assert.Contains("B loads 'seed exported at A', peer A answered", site.Journal);
        Assert.Equal(ExchangeResult.Unreachable, (await world.Act(Pull.Everything(B, A))).Result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task With_the_second_site_initialised_both_are_initialised_nothing_is_seeded_or_registered_and_each_has_its_own_administrator(bool connected)
    {
        var (world, site) = await Create(WorldSpec.TwoSites with { SecondSiteInitialised = true, Connected = connected });
        await using var _ = world;

        Assert.Equal(
            ["A starts in Initialise", "A initialise", "B starts in Initialise", "B initialise"],
            site.Journal.Where(e => !e.Contains("answers", StringComparison.Ordinal)).Select(e => e.Split([':', ','])[0]));
        Assert.Equal([A, B], world.Sites);
        Assert.Equal(world.Administrator, world.AdministratorOf(A));
        Assert.NotEqual(world.Administrator, world.AdministratorOf(B));
        Assert.Equal(world.AdministratorOf(B), world.AdministratorOf(new SiteRef("B", 2)));
        Assert.Equal(connected, (await world.Act(Pull.Everything(B, A))).Result != ExchangeResult.Unreachable);
    }

    [Fact]
    public async Task With_the_second_site_seeded_one_administrator_acts_at_both()
    {
        var (world, _) = await Create();
        await using var _1 = world;

        Assert.Equal(world.Administrator, world.AdministratorOf(A));
        Assert.Equal(world.Administrator, world.AdministratorOf(B));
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

    [Fact]
    public async Task The_second_site_must_open_while_the_world_is_built()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Create(configure: host => host.CompletionStep = RestoreStep.Replaying));
        Assert.Contains("CompleteRestore answered Replaying", error.Message, StringComparison.Ordinal);

        var (world, site) = await Create(configure: host => host.AdoptionStep = RestoreStep.Open);
        await using var _ = world;
        Assert.Empty(site.Entries("completes"));
    }

    [Fact]
    public async Task No_new_instance_is_started_with_Start_its_procedure_starts_it()
    {
        var (world, site) = await Create();
        await using var _ = world;
        var backup = await world.Act(new TakeBackup(A));
        await world.Act(new RestoreBackup(backup) { Rejoin = true });
        await world.Act(new SeedSite(await world.Act(new ExportSeed(new SiteRef("A", 2))), B));

        Assert.Equal(
            ["A starts in Initialise", "B starts in LoadSeed", "A#2 starts in RestoreBackup", "B#2 starts in LoadSeed"],
            site.Entries("start").Select(e => e.Split(':')[0]));
    }

    [Fact]
    public async Task Disposing_the_world_disposes_every_host_even_when_one_fails()
    {
        var (world, site) = await Create();
        site[A].ThrowOnDispose = true;

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await world.DisposeAsync());

        Assert.Equal(["A disposed", "B disposed"], site.Entries("disposed"));
    }
}
