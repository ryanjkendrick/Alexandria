using Alexandria.Core;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Engine.Worlds;

namespace Alexandria.Replication.Tests.Engine;

// The engine's own tests (P0-5): links between instances, and which instances can reach each
// other. They name no rule and no case.
public class LinkTests
{
    private static int PullsOpened(FakeSite site) => site.Entries("opens a pull").Count;

    [Fact]
    public async Task A_pull_across_a_partition_is_unreachable_and_reaches_no_host_until_the_link_heals()
    {
        var (world, site) = await Create();
        await using var _ = world;

        await world.Act(SetLink.Partition(A, B));
        var cut = await world.Act(Pull.Everything(B, A));
        Assert.Equal(ExchangeResult.Unreachable, cut.Result);
        Assert.Equal(0, PullsOpened(site));

        await world.Act(SetLink.Heal(B, A));
        var healed = await world.Act(Pull.Everything(B, A));
        Assert.Equal(ExchangeResult.Completed, healed.Result);
        Assert.Equal((B, A), (healed.Puller, healed.Responder));
        Assert.Equal(1, PullsOpened(site));
    }

    [Fact]
    public async Task A_pull_with_either_instance_stopped_is_unreachable()
    {
        var (world, site) = await Create();
        await using var _ = world;

        await world.Act(new StopInstance(A));
        Assert.Equal(ExchangeResult.Unreachable, (await world.Act(Pull.Everything(B, A))).Result);
        Assert.Equal(ExchangeResult.Unreachable, (await world.Act(Pull.Everything(A, B))).Result);
        await world.Act(new StartInstance(A));
        Assert.Equal(ExchangeResult.Completed, (await world.Act(Pull.Everything(A, B))).Result);
        Assert.Equal(1, PullsOpened(site));
    }

    [Fact]
    public async Task An_instance_reaches_its_peer_from_its_start_where_the_link_is_up()
    {
        var (world, site) = await Create();
        await using var _ = world;
        var restored = (await world.Act(new RestoreBackup(await world.Act(new TakeBackup(A))) { Rejoin = true, StopBeforeReplay = true })).Instance;
        site[restored].CallsItsPeerAtStart = true;

        await world.Act(SetLink.Partition(restored, B));
        await world.Act(new StopInstance(restored));
        await world.Act(new StartInstance(restored));
        await world.Act(SetLink.Heal(restored, B));
        await world.Act(new StopInstance(restored));
        await world.Act(new StartInstance(restored));

        var calls = site.Entries("asks at its start");
        Assert.Equal(2, calls.Count);
        Assert.EndsWith("unreachable", calls[0], StringComparison.Ordinal);
        Assert.EndsWith("answered", calls[1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SiteMode.Maintenance, ExchangeResult.Unreachable, ExchangeResult.Completed)]
    [InlineData(SiteMode.OpenIsolated, ExchangeResult.Unreachable, ExchangeResult.Unreachable)]
    [InlineData(SiteMode.OpenDegraded, ExchangeResult.Completed, ExchangeResult.Completed)]
    [InlineData(SiteMode.GoneBack, ExchangeResult.Unreachable, ExchangeResult.Unreachable)]
    public async Task An_instance_in_maintenance_answers_no_one_and_one_opened_isolated_takes_part_in_nothing(
        SiteMode mode, ExchangeResult asResponder, ExchangeResult asPuller)
    {
        var (world, site) = await Create();
        await using var _ = world;
        site[A].Mode = mode;

        Assert.Equal(asResponder, (await world.Act(Pull.Everything(B, A))).Result);
        Assert.Equal(asPuller, (await world.Act(Pull.Everything(A, B))).Result);
    }

    [Fact]
    public async Task Two_instances_of_one_site_are_never_linked_and_never_pull_from_each_other()
    {
        var (world, _) = await Create();
        await using var _ = world;
        var backup = await world.Act(new TakeBackup(A));
        var restored = await world.Act(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false });

        await Assert.ThrowsAsync<InvalidOperationException>(() => world.Act(SetLink.Heal(A, restored.Instance)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => world.Act(Pull.Everything(restored.Instance, A)));
    }

    [Fact]
    public async Task A_restored_instance_takes_the_links_of_the_instance_it_replaces()
    {
        var (world, _) = await Create();
        await using var _ = world;
        var backup = await world.Act(new TakeBackup(A));
        await world.Act(SetLink.Partition(A, B));

        var restored = await world.Act(new RestoreBackup(backup) { Rejoin = true });

        Assert.Equal(new SiteRef("A", 2), restored.Instance);
        Assert.Equal(ExchangeResult.Unreachable, (await world.Act(Pull.Everything(B, restored.Instance))).Result);
        await world.Act(SetLink.Heal(restored.Instance, B));
        Assert.Equal(ExchangeResult.Completed, (await world.Act(Pull.Everything(B, restored.Instance))).Result);
    }

    [Fact]
    public async Task Without_replacement_it_takes_the_links_the_backed_up_instance_has_at_that_moment()
    {
        var (world, site) = await Create();
        await using var _ = world;
        var backup = await world.Act(new TakeBackup(A));
        await world.Act(SetLink.Partition(A, B));

        var restored = await world.Act(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false });

        Assert.True(site[A].IsRunning);
        Assert.Contains($"{restored.Instance} restores, peer B unreachable", site.Journal);
        Assert.Equal(ExchangeResult.Unreachable, (await world.Act(Pull.Everything(B, restored.Instance))).Result);
        await world.Act(SetLink.Heal(B, A));
        Assert.Equal(ExchangeResult.Unreachable, (await world.Act(Pull.Everything(B, restored.Instance))).Result);
    }

    [Fact]
    public async Task A_stopped_instance_refuses_every_write_without_reaching_its_host()
    {
        var (world, site) = await Create();
        await using var _ = world;
        await world.Act(new StopInstance(A));
        var writes = site.Entries("A CreateProject").Count;

        var outcome = await world.Act(Project(world, A, "k"));

        Assert.False(outcome.IsCommitted);
        Assert.Equal(new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.Stopped }, outcome.Refusal);
        Assert.Empty(outcome.Changes);
        Assert.Equal(writes, site.Entries("A CreateProject").Count);
    }

    [Fact]
    public async Task Other_actions_on_a_stopped_instance_are_refused_as_a_test_error()
    {
        var (world, _) = await Create();
        await using var _ = world;
        await world.Act(new StopInstance(A));

        await Assert.ThrowsAsync<InvalidOperationException>(() => world.Act(new RunJob(A, SiteJob.Retention)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => world.Act(new ExportSeed(A)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => world.Act(new SetBuild(A, SiteBuild.Current)));
        Assert.Equal(SiteMode.Stopped, (await world.Observe.Replication(A)).Mode);
    }
}
