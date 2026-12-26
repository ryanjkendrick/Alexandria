using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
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

    // K-4 (decision 143 (4)): "An instance that stops because it has gone back (I-10) ends the alert of either refusal [...] as
    // it stops", for "nothing could end the alert later either". Here the refusal is on its way while another exchange shows the
    // instance that it has gone back. The simulation runs nothing between a request and its answer.
    // K-2 (decision 145): such an exchange "records the refusal and stores the counter, unless it has gone back meanwhile".
    // Catches: a refusal recorded at an instance that has stopped, whose alert then stands for good; its counter stored.
    [Theory]
    [InlineData(RefusalReason.NotRegistered)]
    [InlineData(RefusalReason.Deregistered)]
    [InlineData(RefusalReason.RuleVersion)]
    public async Task A_refusal_that_comes_to_an_instance_found_gone_back_meanwhile_is_not_recorded(RefusalReason reason)
    {
        var (a, b, _) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await a.PullFrom(b);
        var before = await a.Read(r => r.Peers(Cancel));
        var counter = await a.Read(r => r.Counter(Cancel));
        var link = RefusedMeanwhile<PullRequest>(a, b, reason);

        var pull = await a.Site.Pull(DirectSite.SiteB, link, Cancel);

        Assert.Equal((ExchangeOutcome.Unreachable, 1), (pull.Outcome, link.Met));
        Assert.Equal(before, await a.Read(r => r.Peers(Cancel)));
        Assert.Equal(counter, await a.Read(r => r.Counter(Cancel)));
    }

    // The same of the refusal that meets the call of an enabling, and that of a completion.
    // Catches: the fence and the alert recorded beside the stop, though the caller is told of the stop alone.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_refusal_of_the_call_of_an_enabling_or_a_completion_is_not_recorded_at_an_instance_found_gone_back_meanwhile(bool enabling)
    {
        var (a, b, _) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await a.PullFrom(b);
        await using var restored = await a.Backup();
        var loaded = await restored.Site.RestoreBackup(new RestoreOptions(!enabling, false, false), null, Cancel);
        Assert.Equal(enabling ? RestorePhase.Open : RestorePhase.Adopted, loaded.Phase);
        var before = await restored.Read(r => r.Peers(Cancel));
        var counter = await restored.Read(r => r.Counter(Cancel));
        var link = RefusedMeanwhile<IncarnationsRequest>(restored, b, RefusalReason.Deregistered);

        var progress = enabling ? await restored.Site.EnableReplication(link, Cancel) : await restored.Site.CompleteRestore(link, Cancel);

        Assert.Equal((true, 1), (progress.GoneBack, link.Met));
        Assert.Equal(before, await restored.Read(r => r.Peers(Cancel)));
        Assert.Equal(counter, await restored.Read(r => r.Counter(Cancel)));
        Assert.False((await restored.Read(r => r.State(Cancel)))!.FencedAsDeregisteredWithoutPeerRow);
    }

    private static Meanwhile<TRequest> RefusedMeanwhile<TRequest>(DirectSite asking, DirectSite peer, RefusalReason reason)
        where TRequest : ReplicationMessage =>
        new(new DirectLink(peer.Site, DirectSite.SiteA), _ =>
        {
            asking.HasGoneBack();
            asking.Clock.Advance(TimeSpan.FromMinutes(1));
            return Task.FromResult<byte[]?>(new RefusedAnswer(peer.Clock.GetUtcNow(), reason).ToBytes());
        });

    // I-6, K-4: a completion and a start each attempt the adoption of a loaded instance. The start, whose call reached nobody,
    // comes first and adopts with its mark pending, while the completion's call is with the peer. "The peer answers when an
    // instance of it answers the call a completion makes", and "One whose call is answered ends the alert, whatever becomes
    // of the restore, and leaves the fence"; one refused "records the fence and the alert, leaves its mark pending, and answers
    // as one whose peer is out of reach". The simulation runs the two only one after the other.
    // Catches: the answer dropped because there is nothing left to adopt, so that the restore opens degraded on the operator's
    // acknowledgement though its peer has answered, under an alert that has ended; the refusal dropped in the same way.
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task What_the_peer_answers_a_completion_is_taken_though_a_start_that_reached_nobody_adopted_meanwhile(bool answered, bool rejoins)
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
        Assert.Equal(RestorePhase.Loaded, (await restored.Site.RestoreBackup(new RestoreOptions(rejoins, true, false), null, Cancel)).Phase);
        restored.Clock.IsSynchronised = true;
        var link = new Meanwhile<IncarnationsRequest>(new DirectLink(b.Site, DirectSite.SiteA), async answer =>
        {
            await restored.Site.Start(null, Cancel);
            var adopted = (await restored.Read(r => r.State(Cancel)))!;
            Assert.Equal((RestorePhase.Adopted, rejoins), (adopted.RestorePhase, adopted.MarkPending));
            return answer;
        });

        var progress = await restored.Site.CompleteRestore(link, Cancel);

        Assert.Equal((1, (WriteRefusal?)null), (link.Met, progress.Refusal));
        var state = (await restored.Read(r => r.State(Cancel)))!;
        var peer = Assert.Single(await restored.Read(r => r.Peers(Cancel)));
        Assert.Equal(
            (rejoins && !answered, !rejoins ? ServiceMode.OpenIsolated : answered ? ServiceMode.Maintenance : ServiceMode.OpenDegraded),
            (state.MarkPending, state.Mode));
        Assert.Equal((true, !answered), (peer.FencedAsDeregistered, peer.LastError == PeerError.Deregistered));
        if (answered && rejoins)
        {
            await restored.PullFrom(b);
            Assert.Equal(ServiceMode.Open, (await restored.Site.CompleteRestore(link, Cancel)).Mode);
        }
    }

    // K-4: a restore that rejoins, whose loaded rows hold no row for the peer it was pointed at, registers it "in its adoption
    // where the peer answers the incarnation call, and otherwise at the peer's first answer at which the site may write", and "an
    // answer here is that of an exchange or of a completion's call". The answer may be the one that stops the restore at pruned
    // history (I-7); a handshake that stops there registers the peer first. Where the answer names an incarnation of the site
    // adopted above the restore's own, the site may not write: what it wrote would lie above its fence (I-2, I-6).
    // Catches: a stopped restore that waits for a peer to register that has answered it; an audit event written under an
    // incarnation that a later one has replaced.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_completion_that_stops_at_pruned_history_registers_the_peer_that_answered_it_where_the_site_may_write(bool replaced)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var siteA = (await w.Replication(w.A)).Site;
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        var written = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "x", "X"))).Last();
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Settle();
        Assert.Contains((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == written.Id);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        Assert.Equal(RestoreStep.Replaying, restored.Step);
        if (replaced)
        {
            await w.Elapse(TimeSpan.FromMinutes(1));
            var later = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
            await w.Heal(later.Instance, w.B);
            (await w.Handshake(later.Instance, w.B)).AssertExchange(ExchangeResult.Completed);
        }

        await w.Heal(restored.Instance, w.B);

        var completed = await w.Act(new CompleteRestore(restored.Instance));

        Assert.Equal(RestoreStep.PrunedHistory, completed.Step);
        Assert.Equal(replaced ? null : PeerStatus.Enabled, (await w.Replication(restored.Instance)).PeerOf(siteB)?.Status);
        var incarnation = Assert.IsType<IncarnationId>(restored.Incarnation);
        Assert.Equal(
            replaced ? 0 : 1,
            (await w.Registers(restored.Instance)).AuditEvents.Values.Count(
                e => e.Action == AuditActions.PeerChanged && e.Origin.Stream == new OriginStream(siteA, incarnation)));
    }
}
