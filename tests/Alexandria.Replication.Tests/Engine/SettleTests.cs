using Alexandria.Core;
using Alexandria.Simulation;
using Alexandria.Simulation.Hosting;
using static Alexandria.Replication.Tests.Engine.Worlds;

namespace Alexandria.Replication.Tests.Engine;

// The engine's own tests (P0-5): Settle's pairs, their order and its stop condition. They name no
// rule and no case.
public class SettleTests
{
    private static string Pairs(IEnumerable<DeliveryReport> reports) =>
        string.Join(" ", reports.Select(r => $"{r.Puller}<-{r.Responder}"));

    [Fact]
    public async Task Settle_pulls_every_pair_of_open_instances_by_site_name_then_instance_puller_first()
    {
        var (world, _) = await Create();
        await using var _ = world;
        var backup = await world.Act(new TakeBackup(A));
        await world.Act(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false });

        var reports = await world.Act(new Settle());

        Assert.Equal("A<-B A#2<-B B<-A B<-A#2", Pairs(reports));
        Assert.All(reports, r => Assert.Equal(ExchangeResult.Completed, r.Result));
    }

    [Fact]
    public async Task Settle_leaves_out_instances_stopped_in_maintenance_isolated_or_gone_back_links_down_and_peers_not_enabled()
    {
        var (world, site) = await Create();
        await using var _ = world;
        var backup = await world.Act(new TakeBackup(A));
        var restored = (await world.Act(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false })).Instance;

        site[restored].Mode = SiteMode.Maintenance;
        Assert.Equal("A<-B B<-A", Pairs(await world.Act(new Settle())));

        site[restored].Mode = SiteMode.GoneBack;
        Assert.Equal("A<-B B<-A", Pairs(await world.Act(new Settle())));

        site[restored].Mode = SiteMode.OpenIsolated;
        site[A].EnabledPeers = [];
        Assert.Equal("B<-A", Pairs(await world.Act(new Settle())));

        await world.Act(SetLink.Partition(A, B));
        Assert.Empty(await world.Act(new Settle()));

        await world.Act(SetLink.Heal(A, B));
        await world.Act(new StopInstance(B));
        Assert.Empty(await world.Act(new Settle()));
    }

    [Fact]
    public async Task Settle_stops_after_a_round_that_brought_nothing()
    {
        var (world, _) = await Create(configure: host => host.Selection = h =>
        {
            var stream = new OriginStream(h.Context.Directory.IdOf(h.Me.Name == "A" ? "B" : "A"), new IncarnationId(new Guid("00000000-0000-4000-8000-0000000000c1")));
            return [new StreamExtent(stream, new Sequence(h.Held(stream)), new Sequence(5))];
        });
        await using var _ = world;

        var reports = await world.Act(new Settle());

        Assert.Equal("A<-B B<-A A<-B B<-A", Pairs(reports));
        Assert.Equal([5, 5, 0, 0], reports.Select(r => r.Delivered.Count));
    }

    [Fact]
    public async Task Settle_goes_on_while_an_exchange_reports_a_fence_and_stops_at_its_round_limit()
    {
        var (world, site) = await Create(configure: host =>
        {
            if (host.Me.Name == "A")
            {
                host.ResponderFenced = n => n == 1;
            }
        });
        await using var _ = world;

        Assert.Equal("A<-B B<-A A<-B B<-A", Pairs(await world.Act(new Settle())));

        site[A].ResponderFenced = _ => true;
        Assert.Equal("A<-B B<-A A<-B B<-A A<-B B<-A", Pairs(await world.Act(new Settle { MaxRounds = 3 })));
    }

    [Fact]
    public async Task Every_pull_of_Settle_is_the_product_loop()
    {
        var (world, site) = await Create();
        await using var _ = world;

        var reports = await world.Act(new Settle());

        Assert.Equal(reports.Count, site.Entries("pulls everything from").Count);
    }
}
