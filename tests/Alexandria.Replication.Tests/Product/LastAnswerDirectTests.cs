using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// K-4 (decisions 142 and 143): what a peer answers a read-only incarnation call is recorded whatever becomes of the
// attempt that made it, where C-182 to C-187 do not reach.
public sealed class LastAnswerDirectTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // The attempt at adoption that a start makes (T-5): at a loaded instance whose adoption is refused as uncorroborated, at
    // its load and at its start. The simulation counts an instance as running only once its start has returned, so there its
    // call reaches nobody.
    // Catches: an answer, or a refusal as deregistered, dropped because the start adopts nothing, so that a backup of the
    // instance opens under an alert that has ended, or without a fence that it has met.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_the_peer_answers_the_attempt_of_a_start_is_recorded_though_its_adoption_is_refused(bool answered)
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await a.PullFrom(b);
        if (answered)
        {
            (await b.Site.DeregisterPeer(administrator, DirectSite.SiteA, Cancel)).AssertCommitted();
            Assert.Equal(ExchangeOutcome.RefusedDeregistered, (await a.PullFrom(b)).Outcome);
            (await b.Site.RegisterPeer(administrator, DirectSite.SiteA, Cancel)).AssertCommitted();
        }

        await using var restored = await a.Backup();
        if (!answered)
        {
            (await b.Site.DeregisterPeer(administrator, DirectSite.SiteA, Cancel)).AssertCommitted();
        }

        restored.Clock.IsSynchronised = false;
        restored.Clock.JumpWall(TimeSpan.FromHours(1));
        var loaded = await restored.Site.RestoreBackup(new RestoreOptions(true, false, false), null, Cancel);
        Assert.Equal((RestorePhase.Loaded, ReadOnlyCause.ClockUncorroborated), (loaded.Phase, loaded.Refusal?.ReadOnly));
        Assert.Equal((answered, answered), await FencedAndAlerted());
        await restored.Site.Stop(Cancel);

        await restored.Site.Start(new DirectLink(b.Site, DirectSite.SiteA), Cancel);

        Assert.Null((await restored.Read(r => r.Counter(Cancel)))!.Incarnation);
        Assert.Equal((true, !answered), await FencedAndAlerted());

        async Task<(bool Fenced, bool Alerted)> FencedAndAlerted()
        {
            var peer = Assert.Single(await restored.Read(r => r.Peers(Cancel)));
            return (peer.FencedAsDeregistered, peer.LastError == PeerError.Deregistered);
        }
    }

    // I-6: "A restore that a pull has told, before a completion of its own is answered, that its incarnation is retired does
    // not adopt afresh: it stays retired (I-8)". Here the site was restored a third time since, so the peer's answer names an
    // incarnation above even the one that retired it.
    // Catches: a retired instance brought back by a completion, with everything it wrote below its fence and above.
    [Fact]
    public async Task A_restore_that_a_pull_has_told_it_is_retired_adopts_nothing_afresh_when_the_peer_names_a_later_incarnation_still()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        await w.Elapse(TimeSpan.FromMinutes(1));
        await RestoredBeside();
        await w.Heal(restored.Instance, w.B);
        (await w.Handshake(restored.Instance, w.B)).AssertPullerFenced();
        await w.Elapse(TimeSpan.FromMinutes(1));
        await RestoredBeside();
        var before = (await w.Registers(restored.Instance)).SiteRows;

        var completed = await w.Act(new CompleteRestore(restored.Instance));

        Assert.Equal((RestoreStep.Replaying, ReadOnlyReason.IncarnationRetired), (completed.Step, completed.Refusal?.ReadOnlyReason));
        Assert.Equal(before, (await w.Registers(restored.Instance)).SiteRows);

        async Task RestoredBeside()
        {
            var later = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
            await w.Heal(later.Instance, w.B);
            await w.Handshake(w.B, later.Instance);
        }
    }
}
