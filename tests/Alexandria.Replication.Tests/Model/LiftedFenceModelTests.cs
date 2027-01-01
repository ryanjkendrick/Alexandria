using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P1A_1;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// K-4 (decision 146 (5)): "So is one that lifts the fence of a refusal as deregistered: the transaction that lifts it registers the peer once it has done so, where nothing else refuses the
// site's writes, and what the answer reports is recorded after that." A#2 is a restore whose loaded rows hold no row for B, which refused it as deregistered. On the model alone.
public sealed class LiftedFenceModelTests
{
    // One exchange is enough: it ends the refusal, registers B, and records what B reports. The control was never refused. The restore replays, or has opened degraded. Where it holds no `Site`
    // row of B either, a handshake lifts nothing and registers nobody while the fence stands (K-1, decision 122): the transaction that applies that row does.
    [RuleTheory("K-4", "K-1")]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public async Task K4_the_exchange_that_lifts_the_fence_of_a_refusal_registers_the_peer(bool refused, bool openedDegraded, bool holdsTheSiteRow)
    {
        await using var w = await World();
        var siteB = (await w.Replication(w.B)).Site;
        if (holdsTheSiteRow)
        {
            (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        }

        var a2 = await RestoredWithoutARowForB(w, refused, openedDegraded);

        (await w.Handshake(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        if (refused && !holdsTheSiteRow)
        {
            Assert.Null((await w.Replication(a2)).PeerOf(siteB));
            Assert.True((await RefusedCompletionTests.HeldOfTheLastAnswer(w, a2, w.B)).Fence);
            (await w.Report(a2)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
            (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        }

        var after = await w.Replication(a2);
        Assert.NotEqual(ReadOnlyReason.DeregisteredByPeer, after.ReadOnly);
        Assert.Equal(PeerStatus.Enabled, after.PeerOf(siteB)?.Status);
        Assert.NotNull(after.PeerOf(siteB)!.LastSuccessAt);
        Assert.NotEmpty(after.PeerOf(siteB)!.ReportedHeads);
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
    }

    // "Where nothing else refuses the site's writes": a restore whose incarnation the same exchange, or one before it, has retired registers nobody. Nor does an answer that lifts no fence: that
    // of an older instance of B.
    [RuleTheory("K-4", "I-8")]
    [InlineData("retired")]
    [InlineData("an older instance of the peer")]
    public async Task K4_no_peer_is_registered_where_the_site_may_still_not_write(string how)
    {
        await using var w = await World();
        var siteB = (await w.Replication(w.B)).Site;
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed); // A holds the `Site` row of B from here on, and has not registered B.
        var backup = await w.TakeBackup(w.A);
        if (how != "retired")
        {
            await w.Cut(w.A, w.B);
            var newer = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
            await w.Heal(w.A, newer);
            await w.Handshake(w.A, newer);
            await w.Cut(w.A, newer);
            backup = await w.TakeBackup(w.A);
            await w.Heal(w.A, w.B);
        }

        var a2 = await RestoredWithoutARowForB(w, refused: true, openedDegraded: false, backup);
        if (how == "retired")
        {
            await w.Cut(a2, w.B);
            await w.Cut(w.A, w.B);
            await w.Elapse(TimeSpan.FromMinutes(1));
            await AnswerToTheCallTests.InstanceBesideHeardOfBy(w, backup, w.B);
            await w.Heal(a2, w.B);
        }

        (await w.Handshake(a2, w.B)).AssertExchange(ExchangeResult.Completed);

        var after = await w.Replication(a2);
        Assert.Null(after.PeerOf(siteB));
        Assert.Equal(how == "retired", after.ReadOnly == ReadOnlyReason.IncarnationRetired);
        Assert.Equal(how != "retired", (await RefusedCompletionTests.HeldOfTheLastAnswer(w, a2, w.B)).Fence);
    }

    private static async Task<SpecWorld> World() =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider())
            .CreateAsync(WorldSpec.TwoSites with { RegisterPeers = false }, TestContext.Current.CancellationToken));

    /// <summary>A#2 restored with rejoin, its load's call refused by B as deregistered, or not answered; B has registered A again since.</summary>
    private static async Task<SiteRef> RestoredWithoutARowForB(SpecWorld w, bool refused, bool openedDegraded, BackupRef? backup = null)
    {
        var from = backup ?? await w.TakeBackup(w.A);
        if (refused)
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        }
        else
        {
            await w.Cut(w.A, w.B);
        }

        var restored = await w.Restore(new RestoreBackup(from) { Rejoin = true, StopBeforeReplay = !openedDegraded, OpenDegradedIfUnreachable = openedDegraded });
        var a2 = restored.Instance;
        var state = await w.Replication(a2);
        AssertSetup(state.PeerOf((await w.Replication(w.B)).Site) is null, "A#2 to hold no row for B");
        AssertSetup(state.Mode == (openedDegraded ? SiteMode.OpenDegraded : SiteMode.Maintenance), $"A#2 to replay, or to have opened ({state.Mode})");
        if (refused)
        {
            AssertSetup(state.ReadOnly == ReadOnlyReason.DeregisteredByPeer || !openedDegraded, $"the fence to stand ({state.ReadOnly})");
            await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        }
        else
        {
            await w.Heal(a2, w.B);
        }

        return a2;
    }
}
