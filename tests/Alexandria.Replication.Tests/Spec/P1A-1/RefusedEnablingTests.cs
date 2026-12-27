using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.RefusedCompletionTests;
using static Alexandria.Replication.Tests.Spec.P1A_1.StoppedRestoreTests;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// C-183 (K-4, K-2, I-7, I-9; decision 142): the call of an enabling that the peer refuses as deregistered, and one that it
// answers after it. A is restored isolated, on rows that hold B as an enabled peer, and B deregisters it.
public sealed class RefusedEnablingTests
{
    // A holds a project of B's deferred for skew, so that the override asks for the fence while the enabled site replays.
    // Where the enabling adopts afresh, B has heard of a later instance of A's.
    // Catches: a refusal at an open instance recorded only for when it opens; the fence lifted by the answer, or the
    // alert left by it, in the branch that adopts afresh or in the other.
    [CaseTheory("C-183", "K-4", "K-2", Phase = "1A")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C183_a_refused_enabling_fences_at_once_and_an_answered_one_ends_the_alert_and_leaves_the_fence_until_an_exchange_completes(bool afresh)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await DeferredAtA(w);
        var a2 = await Isolated(w, laterInstance: afresh);
        var incarnation = (await w.Replication(a2)).CurrentIncarnation;
        await AssertRefusedAsDeregistered(w, a2);

        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        await AssertFenced(w, a2);
        var enabled = await w.Act(new EnableReplication(a2) { StopBeforeReplay = true });

        Assert.Equal((RestoreStep.Adopted, null), (enabled.Step, enabled.Refusal));
        Assert.Equal(afresh, incarnation != (await w.Replication(a2)).CurrentIncarnation);
        await AssertOverrideRefused(w, a2);
        Assert.Equal((true, false), await HeldOfTheLastAnswer(w, a2, w.B));

        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        await w.ActAssertCommitted(new AcceptSkew(a2, w.Admin, w.B));
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        await AssertWritesAgain(w, a2);
    }

    // The peer serves again once it is put back to its state before it pruned, in which it had not deregistered A either.
    // Catches: the alert left by an answer that only stops the enabling; the fence lifted by it; an isolated site that the
    // check has refused once taken for a restore that it has stopped for good.
    [CaseFact("C-183", "K-4", "K-2", "I-7", "I-9", Phase = "1A")]
    public async Task C183_an_enabling_refused_at_pruned_history_ends_the_alert_and_leaves_the_fence_and_the_site_may_be_enabled_again()
    {
        await using var w = await SpecWorld.TwoSites();
        var pruned = await PrunedAtB(w);
        await w.Cut(w.A, w.B);
        var a2 = await IsolatedAssertOpen(w, pruned.Backup);
        await AssertRefusedAsDeregistered(w, a2);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));

        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(RestoreStep.PrunedHistory, (await w.Act(new EnableReplication(a2))).Step);

            Assert.Equal(SiteMode.OpenIsolated, (await w.Replication(a2)).Mode);
            var report = await w.Report(a2);
            report.AssertAlertActive(AlertKind.PrunedHistory);
            report.AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
            await AssertFenced(w, a2);
        }

        await w.PutBack(pruned.BeforePruning);
        Assert.Equal(RestoreStep.Open, (await w.Act(new EnableReplication(a2))).Step);
        await AssertWritesAgain(w, a2);
        await w.AssertFreshOk(a2, w.B);
    }

    // The restore is of A as it stood after it was put back and had written another project than the one B has at that
    // sequence.
    // Catches: the alert of the refusal left beside that of an instance that has gone back, though the peer answered.
    [CaseFact("C-183", "K-4", Phase = "1A")]
    public async Task C183_an_enabling_that_finds_the_instance_gone_back_ends_the_alert()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var earlier = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "lost", "Lost"));
        await w.Settle();
        await w.PutBack(earlier);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "since", "Since"));
        var wentBack = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var a2 = await IsolatedAssertOpen(w, wentBack);
        await AssertRefusedAsDeregistered(w, a2);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));

        Assert.Equal(RestoreStep.GoneBack, (await w.Act(new EnableReplication(a2))).Step);

        var report = await w.Report(a2);
        report.AssertAlertActive(AlertKind.GoneBack);
        report.AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        (await w.Act(new CreateProject(a2, w.Admin, "refused", "Refused"))).AssertRefused(RefusalKind.ReadOnly);
    }

    // B holds a later instance of A's, so the enabling would adopt afresh; A's machine has rebooted with a wrong clock that
    // nothing corroborates, so it cannot. The clock is then put right, and only the fence refuses writes.
    // Catches: the answer recorded though the enabling was refused after it: the alert ended, or the fence with it.
    [CaseFact("C-183", "K-4", "K-2", Phase = "1A")]
    public async Task C183_an_enabling_refused_at_its_fresh_adoption_changes_neither()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var a2 = await Isolated(w, laterInstance: true);
        await AssertRefusedAsDeregistered(w, a2);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        var incarnation = (await w.Replication(a2)).CurrentIncarnation;
        await w.StopInstance(a2);
        await w.Clock(a2, new ClockStep.Reboot(TimeSpan.Zero, OperatingSystemSynchronised: false) { WallClockError = Hour });

        var enabled = await w.Act(new EnableReplication(a2));

        Assert.Equal((RestoreStep.OpenIsolated, ReadOnlyReason.ClockUncorroborated), (enabled.Step, enabled.Refusal?.ReadOnlyReason));
        Assert.Equal(incarnation, (await w.Replication(a2)).CurrentIncarnation);
        (await w.Report(a2)).AssertAlertActive(AlertKind.DeregisteredByPeer);
        await w.Clock(a2, new ClockStep.JumpWallClock(-Hour));
        await AssertFenced(w, a2);
        (await w.Report(a2)).AssertAlertActive(AlertKind.DeregisteredByPeer);
    }

    /// <summary>What A does with B once B's rows hold that A has not registered it.</summary>
    public enum Since
    {
        Registered,
        RegisteredAndPruned,
        RegisteredAndDeregistered,
    }

    // Here B is the site restored, and A the one that had not registered it. A project of A's is what B lacks.
    // Catches: the alert that the peer has not registered the site left standing by a call that only a peer that has
    // registered it answers, most of all where the enabling is refused at pruned history, after which nothing would end it;
    // both refusals shown at once.
    [CaseTheory("C-183", "K-4", "I-7", Phase = "1A")]
    [InlineData(Since.Registered)]
    [InlineData(Since.RegisteredAndPruned)]
    [InlineData(Since.RegisteredAndDeregistered)]
    public async Task C183_the_alert_that_the_peer_has_not_registered_the_site_ends_at_the_call_of_an_enabling(Since since)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var needed = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "needed", "Needed"))).Last();
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.NotRegistered);
        var backup = await w.TakeBackup(w.B);
        if (since == Since.RegisteredAndPruned)
        {
            await w.Elapse(TimeSpan.FromDays(91));
            AssertSetup((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == needed.Id), "A to prune the project");
        }

        await w.Cut(w.A, w.B);
        var b2 = await IsolatedAssertOpen(w, backup);
        (await w.Report(b2)).AssertAlertActive(AlertKind.PeerNotRegistered);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        if (since == Since.RegisteredAndDeregistered)
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        }

        await w.Heal(b2, w.A);

        var enabled = await w.Act(new EnableReplication(b2) { StopBeforeReplay = true });

        Assert.Equal(
            since switch
            {
                Since.Registered => RestoreStep.Adopted,
                Since.RegisteredAndPruned => RestoreStep.PrunedHistory,
                _ => RestoreStep.OpenIsolated,
            },
            enabled.Step);
        Assert.False((await HeldOfTheLastAnswer(w, b2, w.A, AlertKind.PeerNotRegistered)).Alert);
        var report = await w.Report(b2);
        report.AssertNoActiveAlert(AlertKind.PeerNotRegistered);
        if (since == Since.RegisteredAndDeregistered)
        {
            report.AssertAlertActive(AlertKind.DeregisteredByPeer);
            await AssertFenced(w, b2);
        }
    }

    // B knows A's restored instance as the current one, and was refused by it. The earlier instance goes on running, has
    // registered B, and is the one that B's restored instance can reach.
    // To an enabling its answer is none (decision 146).
    // Catches: the alert ended by an answer that says nothing of whether the peer's current instance has registered B.
    [SubjectFact(Subjects.EnablingByAnOlderInstance, "K-4", "I-6", "146")]
    public async Task C183_an_enabling_that_only_an_older_instance_of_the_peer_answers_leaves_the_alert()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var current = await PutBackToBeforeItRegisteredB(w);
        (await w.Pull(w.B, current)).AssertExchange(ExchangeResult.NotRegistered);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        var backup = await w.TakeBackup(w.B);
        await w.StopInstance(current);
        await w.Cut(w.A, w.B);
        var b2 = await IsolatedAssertOpen(w, backup);
        (await w.Report(b2)).AssertAlertActive(AlertKind.PeerNotRegistered);
        await w.Heal(w.A, b2);

        await OlderInstanceTests.EnableAssertAnsweredByAnOlderInstanceAlone(w, b2);

        Assert.True((await HeldOfTheLastAnswer(w, b2, w.A, AlertKind.PeerNotRegistered)).Alert, "K-4: the alert stands.");
    }

    // What decision 146 says of an older instance is of its answer: a refusal names no sender (P-9), and is recorded
    // whichever instance gives it. In the first history A, which has never registered its peer, is refused by B's earlier
    // instance. In the second B is refused by A's earlier instance, and its rows hold the current one's refusal as not
    // registered.
    // Catches: a refusal passed over, or told as an answer of an older instance alone, because the site knows who gave it;
    // the alert of the earlier refusal left beside that of the later one; the peer registered, or anything else taken in.
    [CaseTheory("C-183", "K-4", "K-2", Phase = "1A")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C183_an_enabling_that_an_older_instance_of_the_peer_refuses_as_deregistered_fences_the_site_as_any_such_refusal(bool notRegisteredStood)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var (site, older) = notRegisteredStood ? (w.B, w.A) : (w.A, w.B);
        SiteRef current;
        if (notRegisteredStood)
        {
            current = await PutBackToBeforeItRegisteredB(w);
            (await w.Pull(site, current)).AssertExchange(ExchangeResult.NotRegistered);
            await w.ActAssertCommitted(new ConfigurePeer(older, w.Admin, site, PeerAction.Register));
        }
        else
        {
            await w.Pull(site, older);
            var ofTheOlder = await w.TakeBackup(older);
            await w.Cut(site, older);
            var beside = await w.Restore(new RestoreBackup(ofTheOlder) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
            AssertSetup(beside.Step == RestoreStep.OpenDegraded, $"the restored B to open degraded ({beside.Step})");
            current = beside.Instance;
            await w.Heal(site, current);
            (await w.Handshake(site, current)).AssertExchange(ExchangeResult.Completed);
        }

        await w.ActAssertCommitted(new ConfigurePeer(older, w.Admin, site, PeerAction.Deregister));
        var backup = await w.TakeBackup(site);
        await w.StopInstance(current);
        await w.Cut(site, older);
        var restored = await IsolatedAssertOpen(w, backup);
        var before = await w.Replication(restored);
        AssertSetup(before.IncarnationOf((await w.Replication(older)).CurrentIncarnation) is { IsCurrent: false }, "the site to know the earlier instance as an older one");
        AssertSetup(before.Peers.Count == (notRegisteredStood ? 1 : 0), "the site to hold a row of its peer in the second history alone");
        AssertSetup((await w.Report(restored)).Alerts.Any(a => a.IsActive && a.Kind == AlertKind.PeerNotRegistered) == notRegisteredStood, "the alert to stand as asked");
        var log = (await w.Log(restored)).Changes;
        await w.Heal(restored, older);

        var refused = await w.Act(new EnableReplication(restored));

        Assert.Equal(RestoreStep.OpenIsolated, refused.Step);
        Assert.False(
            refused.PeerCall is ExchangeResult.OlderInstanceAlone or ExchangeResult.Unreachable or ExchangeResult.NotRegistered,
            $"The report gives none of the three reasons for which an enabling records nothing ({refused.PeerCall}).");
        var after = await w.Replication(restored);
        Assert.Equal(SiteMode.OpenIsolated, after.Mode);
        Assert.Equal(before.Incarnations, after.Incarnations);
        Assert.Equal(before.Peers.Select(p => (p.Peer, p.Status)), after.Peers.Select(p => (p.Peer, p.Status)));
        Assert.Equal(log, (await w.Log(restored)).Changes);
        var report = await w.Report(restored);
        report.AssertAlertActive(AlertKind.DeregisteredByPeer);
        report.AssertNoActiveAlert(AlertKind.PeerNotRegistered);
        await AssertFenced(w, restored);
        Assert.Equal((true, true), await HeldOfTheLastAnswer(w, restored, older));

        // It may be enabled again: by the peer's current instance, which has the site registered.
        await w.Cut(restored, older);
        await w.StartInstance(current);
        if (notRegisteredStood)
        {
            await w.ActAssertCommitted(new ConfigurePeer(current, w.Admin, site, PeerAction.Register));
        }

        await w.Heal(restored, current);
        var enabled = await w.Act(new EnableReplication(restored) { StopBeforeReplay = true });
        Assert.Equal((RestoreStep.Adopted, null), (enabled.Step, enabled.Refusal));
        Assert.Equal((true, false), await HeldOfTheLastAnswer(w, restored, current));
    }

    /// <summary>
    /// An instance of A restored beside the one that runs, which B has heard of, and which was then put back to before B's
    /// answer had made it register B.
    /// </summary>
    internal static async Task<SiteRef> PutBackToBeforeItRegisteredB(SpecWorld w)
    {
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"the restored A to open degraded ({restored.Step})");
        var unregistered = await w.TakeBackup(restored.Instance);
        await w.Heal(restored.Instance, w.B);
        await w.Pull(restored.Instance, w.B);
        await w.PutBack(unregistered);
        AssertSetup(
            (await w.Replication(w.B)).IncarnationOf((await w.Replication(restored.Instance)).CurrentIncarnation) is not null,
            "B to know the restored instance");
        return restored.Instance;
    }

    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    /// <summary>A restored isolated, out of reach of B; where asked, B has taken the changes of a later instance of A's, which has stopped.</summary>
    private static async Task<SiteRef> Isolated(SpecWorld w, bool laterInstance)
    {
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        if (!laterInstance)
        {
            return await IsolatedAssertOpen(w, backup);
        }

        var isolated = await w.Restore(new RestoreBackup(backup) { ReplaceInstance = false });
        AssertSetup(isolated.Step == RestoreStep.OpenIsolated, $"the restore to open isolated ({isolated.Step})");
        await w.Elapse(TimeSpan.FromSeconds(1));
        var later = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true, ReplaceInstance = false });
        AssertSetup(later.Step == RestoreStep.OpenDegraded, $"the later instance to open degraded ({later.Step})");
        await w.Heal(later.Instance, w.B);
        await w.Pull(w.B, later.Instance);
        await w.StopInstance(later.Instance);
        return isolated.Instance;
    }

    /// <summary>B deregisters A and can be reached again. The enabling is refused for it, and the counter is stored.</summary>
    private static async Task AssertRefusedAsDeregistered(SpecWorld w, SiteRef isolated)
    {
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.Heal(isolated, w.B);
        await w.Elapse(TimeSpan.FromMinutes(5));
        var reading = await Reading(w, isolated);

        Assert.Equal(RestoreStep.OpenIsolated, (await w.Act(new EnableReplication(isolated))).Step);

        Assert.Equal(SiteMode.OpenIsolated, (await w.Replication(isolated)).Mode);
        (await w.Report(isolated)).AssertAlertActive(AlertKind.DeregisteredByPeer);
        Assert.Equal(reading, await Stored(w, isolated));
        await AssertFenced(w, isolated);
    }
}
