using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.RefusedCompletionTests;
using static Alexandria.Replication.Tests.Spec.P1A_1.StoppedRestoreTests;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// C-185 to C-187 (K-4, T-5, I-6, I-8, I-9, I-10, K-2; decision 143): what a peer last answered is recorded also where the
// instance adopts nothing, stops or is retired, and an instance that stops as gone back ends its alert of a refusal. What
// an instance in maintenance has recorded is read from a backup of it, restored isolated with the peer out of reach.
public sealed class LastAnswerTests
{
    private static readonly TimeSpan TenMinutes = TimeSpan.FromMinutes(10);

    // ---- C-185: an adoption that is refused ------------------------------------------------------------

    // Nothing corroborates the clock of A's machine at the load, two hours after the backup: in the first history the peer
    // refuses the call, and in the second it answers with a clock five minutes away. The backup of the restore is restored
    // on a machine whose clock still agrees with what the rows hold, so that its own adoption is not refused.
    // Catches: a refusal or an answer kept only with an adoption, so that a restore of a backup taken before it opens
    // unfenced, or with an alert that an answer has ended.
    [CaseTheory("C-185", "K-4", "T-5", "I-9", "I-6", Phase = "1A")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C185_what_the_peer_answers_the_load_is_recorded_though_the_adoption_is_refused_for_the_clock(bool answered)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with
        {
            Sites = new ValueList<SiteSpec>(spec.Sites.Select(s => s.Name == "A" ? s with { OperatingSystemSynchronised = false } : s)),
        });
        await w.Settle();
        if (answered)
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
            (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedDeregistered);
        }

        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, answered ? PeerAction.Register : PeerAction.Deregister));
        await w.Elapse(TimeSpan.FromHours(2));

        var refused = await w.Restore(new RestoreBackup(backup)
        {
            Rejoin = true,
            OpenDegradedIfUnreachable = true,
            WallClockOffset = answered ? TimeSpan.FromMinutes(5) : TimeSpan.Zero,
        });

        Assert.Equal(
            (RestoreStep.Replaying, ReadOnlyReason.ClockUncorroborated, (IncarnationId?)null),
            (refused.Step, refused.Refusal?.ReadOnlyReason, refused.Incarnation));
        var a2 = refused.Instance;
        var notAdopted = await w.TakeBackup(a2);
        await w.Cut(a2, w.B);
        await w.Clock(a2, new ClockStep.SetOperatingSystemSynchronised(true));
        Assert.Equal(RestoreStep.OpenDegraded, (await w.Act(new CompleteRestore(a2))).Step);
        await AssertFencedWithTheAlert(a2);

        var copy = await w.Restore(new RestoreBackup(notAdopted) { ReplaceInstance = false, WallClockOffset = TimeSpan.FromHours(-2) });
        Assert.Equal((RestoreStep.OpenIsolated, null), (copy.Step, copy.Refusal));
        await AssertFencedWithTheAlert(copy.Instance);

        async Task AssertFencedWithTheAlert(SiteRef instance)
        {
            await AssertFenced(w, instance);
            Assert.Equal(!answered, (await w.Report(instance)).Alerts.Any(a => a.IsActive && a.Kind == AlertKind.DeregisteredByPeer));
        }
    }

    // ---- C-186: a completion that opens nothing --------------------------------------------------------

    // Catches: a refusal or an answer not recorded at a restore that is retired, which can never open; the refusal shown in
    // the place of the retirement.
    [CaseFact("C-186", "K-4", "I-8", "K-2", Phase = "1A")]
    public async Task C186_a_restore_retired_in_its_replay_records_what_the_peer_answers_its_completions_and_stays_retired()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var a2 = await PendingAssertReplaying(w, backup);
        await w.Elapse(TimeSpan.FromMinutes(1));
        var later = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(later.Step == RestoreStep.OpenDegraded, $"the later restore to open degraded ({later.Step})");
        await w.Heal(later.Instance, w.B);
        await w.Handshake(w.B, later.Instance);
        await w.Heal(a2, w.B);
        (await w.Handshake(a2, w.B)).AssertPullerFenced();
        AssertSetup((await w.Replication(a2)).HighWaterMark.Count == 0, "the mark to be pending still");
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));

        await CompleteAssertRetired(w, a2);

        Assert.Equal((true, true), await HeldOfTheLastAnswer(w, a2, w.B));
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));

        await CompleteAssertRetired(w, a2);

        Assert.Equal((true, false), await HeldOfTheLastAnswer(w, a2, w.B));
    }

    private static async Task CompleteAssertRetired(SpecWorld w, SiteRef instance)
    {
        var report = await w.Act(new CompleteRestore(instance));
        Assert.Equal((RestoreStep.Replaying, ReadOnlyReason.IncarnationRetired), (report.Step, report.Refusal?.ReadOnlyReason));
    }

    // A was put back, and has given another project the sequence of one that B has.
    // Catches: the alert left beside that of an instance that has gone back, where nothing can end it any more; the fence
    // lost with it, so that a restore of the backup writes what its peer takes nothing of.
    [CaseFact("C-186", "K-4", "I-10", Phase = "1A")]
    public async Task C186_a_completion_that_finds_the_restore_gone_back_ends_the_alert_and_leaves_the_fence()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var earlier = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "lost", "Lost"));
        await w.Settle();
        await w.PutBack(earlier);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "since", "Since"));
        var a2 = await PendingAssertReplaying(w, await w.TakeBackup(w.A));
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.Heal(a2, w.B);

        var refused = await w.Act(new CompleteRestore(a2));

        Assert.Equal((RestoreStep.Replaying, null), (refused.Step, refused.Refusal));
        Assert.Equal((true, true), await HeldOfTheLastAnswer(w, a2, w.B));
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));

        Assert.Equal(RestoreStep.GoneBack, (await w.Act(new CompleteRestore(a2))).Step);

        await AssertGoneBackWithoutTheAlert(w, a2);
        Assert.Equal((true, false), await HeldOfTheLastAnswer(w, a2, w.B));
    }

    // Catches: the end of the alert rolled back with the adoption, as at an enabling; the acknowledgement taken for leave
    // to open under an incarnation that a later one has replaced, though the peer has answered; a refusal that is not said.
    [CaseFact("C-186", "K-4", "I-6", "T-5", Phase = "1A")]
    public async Task C186_a_completion_whose_fresh_adoption_is_refused_for_the_clock_ends_the_alert_and_does_not_open()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedDeregistered);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.DeregisteredByPeer);
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, $"the restore to have adopted and be interrupted ({restored.Step})");
        var a2 = restored.Instance;
        var incarnation = (await w.Replication(a2)).CurrentIncarnation;
        AssertSetup((await w.Replication(a2)).HighWaterMark.Count == 0, "the mark to be pending");
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        await w.Elapse(TimeSpan.FromMinutes(1));
        var later = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(later.Step == RestoreStep.OpenDegraded, $"the later restore to open degraded ({later.Step})");
        await w.Heal(later.Instance, w.B);
        await w.Handshake(w.B, later.Instance);
        await w.StopInstance(later.Instance);
        await w.Clock(a2, new ClockStep.JumpWallClock(TenMinutes));
        await w.Heal(a2, w.B);

        var refused = await w.Act(new CompleteRestore(a2));

        Assert.Equal((RestoreStep.Replaying, ReadOnlyReason.ClockJumped), (refused.Step, refused.Refusal?.ReadOnlyReason));
        Assert.Equal(incarnation, (await w.Replication(a2)).CurrentIncarnation);
        Assert.Empty((await w.Replication(a2)).HighWaterMark);
        Assert.Equal((true, false), await HeldOfTheLastAnswer(w, a2, w.B));

        await w.Clock(a2, new ClockStep.JumpWallClock(-TenMinutes));
        var adopted = await w.Act(new CompleteRestore(a2));

        Assert.Null(adopted.Refusal);
        Assert.NotEqual(incarnation, (await w.Replication(a2)).CurrentIncarnation);
    }

    // ---- C-187: a stop as gone back ends the alert, and an enabling refused as not registered ----------

    /// <summary>Which instance of the peer shows the site that it has gone back.</summary>
    public enum Shown
    {
        ByTheCurrentInstance,
        ByAnOlderInstance,
    }

    // B is the site and A the peer that has not registered it. An older instance of A goes on running beside the current
    // one, and is the one that then registers B and receives what it writes. Where A asks, A finds B out of reach.
    // Catches: the alert ended only by an answer that is credited, and so left for good where an older instance showed it
    // or where the peer asked and nothing was answered.
    [CaseTheory("C-187", "K-4", "I-10", Phase = "1A")]
    [InlineData(Shown.ByTheCurrentInstance, true)]
    [InlineData(Shown.ByTheCurrentInstance, false)]
    [InlineData(Shown.ByAnOlderInstance, true)]
    [InlineData(Shown.ByAnOlderInstance, false)]
    public async Task C187_a_site_that_stops_as_gone_back_ends_the_alert_that_its_peer_has_not_registered_it(Shown shown, bool theSiteAsks)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var refusing = shown == Shown.ByAnOlderInstance ? await RefusedEnablingTests.PutBackToBeforeItRegisteredB(w) : w.A;
        (await w.Pull(w.B, refusing)).AssertExchange(ExchangeResult.NotRegistered);
        (await w.Report(w.B)).AssertAlertActive(AlertKind.PeerNotRegistered);
        var copy = await w.TakeBackup(w.B);
        if (shown == Shown.ByAnOlderInstance)
        {
            await w.StopInstance(refusing);
            await w.Heal(w.A, w.B);
        }

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        var written = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "since", "Since the copy"))).Last();
        await w.Pull(w.A, w.B);
        AssertSetup((await w.Replication(w.A)).CursorOf(written.Coordinates.Stream)?.Received >= written.Coordinates.Sequence, "the instance of A to receive what B wrote");
        await w.PutBack(copy);
        (await w.Report(w.B)).AssertAlertActive(AlertKind.PeerNotRegistered);

        var report = theSiteAsks ? await w.Handshake(w.B, w.A) : await w.Handshake(w.A, w.B);

        report.AssertExchange(theSiteAsks ? ExchangeResult.GoneBack : ExchangeResult.Unreachable);
        await AssertGoneBackWithoutTheAlert(w, w.B);
    }

    // A is the site. An earlier instance of B goes on running beside the one that A knows as current; it is the one that
    // has received what A wrote, and the later one, which refused A and then registered it again, has stopped. Where B asks, it finds A out of reach.
    // Catches: the alert of a refusal as deregistered left where an older instance shows the site that it has gone back, or
    // the fence lifted because such an instance answered.
    [CaseTheory("C-187", "K-4", "I-10", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C187_a_site_that_an_older_instance_of_its_peer_shows_that_it_has_gone_back_ends_the_alert_of_its_deregistration_and_keeps_the_fence(bool theSiteAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"the restored B to open degraded ({restored.Step})");
        var current = restored.Instance;
        await w.Heal(w.A, current);
        (await w.Pull(w.A, current)).AssertExchange(ExchangeResult.Completed);
        await w.ActAssertCommitted(new ConfigurePeer(current, w.Admin, w.A, PeerAction.Deregister));
        (await w.Pull(w.A, current)).AssertExchange(ExchangeResult.RefusedDeregistered);
        var copy = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(current, w.Admin, w.A, PeerAction.Register));
        (await w.Pull(w.A, current)).AssertExchange(ExchangeResult.Completed);
        var written = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "since", "Since the copy"))).Last();
        await w.StopInstance(current);
        await w.Heal(w.A, w.B);
        await w.Pull(w.B, w.A);
        AssertSetup((await w.Replication(w.B)).CursorOf(written.Coordinates.Stream)?.Received >= written.Coordinates.Sequence, "the earlier B to receive what A wrote");
        await w.PutBack(copy);
        await AssertFenced(w, w.A);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.DeregisteredByPeer);
        AssertSetup(
            (await w.Replication(w.A)).IncarnationOf((await w.Replication(current)).CurrentIncarnation) is not null
                && (await w.Replication(w.B)).CurrentIncarnation != (await w.Replication(current)).CurrentIncarnation,
            "A to know the later instance of B");

        var report = theSiteAsks ? await w.Handshake(w.A, w.B) : await w.Handshake(w.B, w.A);

        report.AssertExchange(theSiteAsks ? ExchangeResult.GoneBack : ExchangeResult.Unreachable);
        await AssertGoneBackWithoutTheAlert(w, w.A);
        Assert.Equal((true, false), await HeldOfTheLastAnswer(w, w.A, w.B));
    }

    // Catches: the same for a refusal as deregistered, and its fence lifted with the alert.
    [CaseTheory("C-187", "K-4", "I-10", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C187_a_site_that_stops_as_gone_back_ends_the_alert_that_its_peer_deregistered_it_and_keeps_the_fence(bool theSiteAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedDeregistered);
        var copy = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "since", "Since the copy"));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.PutBack(copy);
        await AssertFenced(w, w.A);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.DeregisteredByPeer);

        var report = theSiteAsks ? await w.Handshake(w.A, w.B) : await w.Handshake(w.B, w.A);

        report.AssertExchange(theSiteAsks ? ExchangeResult.GoneBack : ExchangeResult.Unreachable);
        await AssertGoneBackWithoutTheAlert(w, w.A);
        Assert.Equal((true, false), await HeldOfTheLastAnswer(w, w.A, w.B));
    }

    // B is the site, and A has never registered it.
    // Catches: an enabling taken for an exchange of a running site, which raises the alert; an enabling so refused that
    // stores something, or leaves the site in maintenance.
    [CaseFact("C-187", "K-4", "K-2", "I-6", Phase = "1A")]
    public async Task C187_an_enabling_refused_as_not_registered_changes_nothing()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var backup = await w.TakeBackup(w.B);
        await w.Cut(w.A, w.B);
        var b2 = await IsolatedAssertOpen(w, backup);
        await w.Heal(b2, w.A);
        var stored = await Stored(w, b2);
        await w.Elapse(TenMinutes);

        var refused = await w.Act(new EnableReplication(b2));

        Assert.Equal((RestoreStep.OpenIsolated, null), (refused.Step, refused.Refusal));
        Assert.Equal(stored, await Stored(w, b2));
        Assert.Equal(SiteMode.OpenIsolated, (await w.Replication(b2)).Mode);
        (await w.Report(b2)).AssertNoActiveAlert(AlertKind.PeerNotRegistered);
        await AssertWritesAgain(w, b2);
    }

    // The two leave the site alike, and no alert tells the second, so the report has to.
    // Catches: an operator told that the peer is out of reach, or nothing, where the remedy is to have it register the site.
    [CaseTheory("C-187", "K-4", "I-6", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C187_the_report_of_an_enabling_says_whether_the_peer_was_out_of_reach_or_has_not_registered_the_site(bool inReach)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var backup = await w.TakeBackup(w.B);
        await w.Cut(w.A, w.B);
        var b2 = await IsolatedAssertOpen(w, backup);
        if (inReach)
        {
            await w.Heal(b2, w.A);
        }

        var refused = await w.Act(new EnableReplication(b2));

        Assert.Equal((RestoreStep.OpenIsolated, null), (refused.Step, refused.Refusal));
        Assert.Equal(inReach ? ExchangeResult.NotRegistered : ExchangeResult.Unreachable, refused.PeerCall);
    }

    // A is put back to its state before it first registered B.
    // Catches: a refusal as not registered taken for an answer, which ends the alert of the refusal before it, or its fence.
    [CaseFact("C-187", "K-4", "K-2", Phase = "1A")]
    public async Task C187_the_fence_and_the_alert_of_an_enabling_refused_as_deregistered_stand_after_one_refused_as_not_registered()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var beforeRegistration = await w.TakeBackup(w.A);
        var backup = await w.TakeBackup(w.B);
        await w.Cut(w.A, w.B);
        var b2 = await IsolatedAssertOpen(w, backup);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        await w.Heal(b2, w.A);
        Assert.Equal(RestoreStep.OpenIsolated, (await w.Act(new EnableReplication(b2))).Step);
        await AssertFenced(w, b2);
        (await w.Report(b2)).AssertAlertActive(AlertKind.DeregisteredByPeer);
        await w.PutBack(beforeRegistration);

        Assert.Equal((RestoreStep.OpenIsolated, null), await StepAndRefusal(w, b2));

        await AssertFenced(w, b2);
        var report = await w.Report(b2);
        report.AssertAlertActive(AlertKind.DeregisteredByPeer);
        report.AssertNoActiveAlert(AlertKind.PeerNotRegistered);
    }

    private static async Task<(RestoreStep Step, Refusal? Refusal)> StepAndRefusal(SpecWorld w, SiteRef isolated)
    {
        var report = await w.Act(new EnableReplication(isolated));
        return (report.Step, report.Refusal);
    }

    /// <summary>The instance has stopped as gone back, refuses writes for that, and shows no alert of either refusal.</summary>
    private static async Task AssertGoneBackWithoutTheAlert(SpecWorld w, SiteRef instance)
    {
        var report = await w.Report(instance);
        report.AssertAlertActive(AlertKind.GoneBack);
        report.AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        report.AssertNoActiveAlert(AlertKind.PeerNotRegistered);
        (await w.Act(new CreateProject(instance, w.Admin, "refused", "Refused"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.GoneBack);
    }
}
