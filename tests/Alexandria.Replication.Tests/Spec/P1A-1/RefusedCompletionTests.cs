using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.StoppedRestoreTests;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// C-182 (K-4, I-6, K-2, T-6; decision 142): the call of a completion that the peer refuses as deregistered, and one that
// it answers after it. The restore is of A; it adopts while B is out of reach, and its mark is pending.
//
// An instance in maintenance shows no alert of K-4, and refuses most writes for that. What it has recorded of its peer's
// last answer is read as a restore of its backup shows it, which takes no answer itself (HeldOfTheLastAnswer).
public sealed class RefusedCompletionTests
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    // B is put back, without the restore tool, to its state before it deregistered A. The restore holds all that B had
    // then, and nothing is deferred.
    // Catches: the fence lifted by an answer that is no exchange, so that the site writes what its peer has not said it
    // will take; the alert left standing, or raised again, at a site whose peer has answered it since.
    [CaseFact("C-182", "K-4", "I-6", Phase = "1A")]
    public async Task C182_an_answered_completion_that_finds_its_mark_reached_opens_the_site_under_the_fence_without_the_alert()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Operations"));
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var beforeDeregistration = await w.TakeBackup(w.B);
        var a2 = await PendingAssertReplaying(w, backup);
        AssertSetup((await w.Replication(a2)).HighWaterMark.Count == 0, "the mark to be pending");
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.Heal(a2, w.B);

        var refused = await w.Act(new CompleteRestore(a2));

        Assert.Equal((RestoreStep.Replaying, null), (refused.Step, refused.Refusal));
        Assert.Empty((await w.Replication(a2)).HighWaterMark);
        await w.PutBack(beforeDeregistration);

        var answered = await w.Act(new CompleteRestore(a2));

        Assert.Equal(RestoreStep.Open, answered.Step);
        Assert.Equal(SiteMode.Open, (await w.Replication(a2)).Mode);
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        await AssertFenced(w, a2);

        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        await AssertWritesAgain(w, a2);
        await w.AssertFreshOk(a2, w.B);
    }

    // Catches: a refused completion taken for one whose peer is out of reach and no more, so that the site opens and
    // writes; the counter not stored.
    [CaseFact("C-182", "K-4", "I-6", "K-2", Phase = "1A")]
    public async Task C182_a_completion_refused_as_deregistered_opens_an_acknowledged_restore_degraded_and_fenced_until_an_exchange_completes()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, $"the restore to have adopted and be interrupted ({restored.Step})");
        var a2 = restored.Instance;
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.Heal(a2, w.B);
        await w.Elapse(Hour);
        var reading = await Reading(w, a2);

        var refused = await w.Act(new CompleteRestore(a2));

        Assert.Equal(RestoreStep.OpenDegraded, refused.Step);
        Assert.Empty((await w.Replication(a2)).HighWaterMark);
        Assert.Equal(reading, await Stored(w, a2));
        await AssertFenced(w, a2);
        (await w.Report(a2)).AssertAlertActive(AlertKind.DeregisteredByPeer);

        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        await AssertFenced(w, a2);
        (await w.Report(a2)).AssertAlertActive(AlertKind.DeregisteredByPeer);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);

        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        await AssertWritesAgain(w, a2);
    }

    // B's clock runs an hour ahead for a moment, so that A's backup holds a project of B's deferred for skew.
    // Catches: the refusal not recorded while the instance is in maintenance, or shown as the completion's own refusal; a
    // mark taken from a refusal; the fence lifted by the answer to the completion; the alert kept after it.
    [CaseFact("C-182", "K-4", "I-6", "K-2", "T-6", Phase = "1A")]
    public async Task C182_without_the_acknowledgement_the_override_is_refused_for_the_fence_until_an_exchange_completes()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var deferred = await DeferredAtA(w);
        var a2 = await PendingAssertReplaying(w, await w.TakeBackup(w.A));
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.Heal(a2, w.B);
        await w.Elapse(TimeSpan.FromMinutes(5));
        var reading = await Reading(w, a2);

        var refused = await w.Act(new CompleteRestore(a2));

        Assert.Equal((RestoreStep.Replaying, null), (refused.Step, refused.Refusal));
        Assert.Empty((await w.Replication(a2)).HighWaterMark);
        Assert.Equal(reading, await Stored(w, a2));
        await AssertOverrideRefused(w, a2);
        Assert.Equal((true, true), await HeldOfTheLastAnswer(w, a2, w.B));

        var registered = (await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register))).Last();
        var answered = await w.Act(new CompleteRestore(a2));

        Assert.Equal((RestoreStep.Replaying, null), (answered.Step, answered.Refusal));
        Assert.Equal(registered.Coordinates.Sequence, (await w.Replication(a2)).HighWaterMark[registered.Coordinates.Stream]);
        await AssertOverrideRefused(w, a2);
        Assert.Equal((true, false), await HeldOfTheLastAnswer(w, a2, w.B));

        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        await w.ActAssertCommitted(new AcceptSkew(a2, w.Admin, w.B));
        (await w.Disposition(a2, deferred)).AssertDisposition(ChangeDisposition.Applied, "the deferred project, which the override accepts");
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        await AssertWritesAgain(w, a2);
        await w.AssertFreshOk(a2, w.B);
    }

    // A has not registered B, whose rows hold that refusal when it is backed up. A registers B, and in the second history
    // deregisters it again.
    // Catches: the alert left by an answer that only a peer that has registered the site gives; both alerts at once,
    // though the peer's last answer was one of the two refusals.
    [CaseTheory("C-182", "K-4", Phase = "1A")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C182_the_alert_that_the_peer_has_not_registered_the_site_ends_at_the_call_of_a_completion(bool deregisteredAgain)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.NotRegistered);
        (await w.Report(w.B)).AssertAlertActive(AlertKind.PeerNotRegistered);
        var backup = await w.TakeBackup(w.B);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, $"the restore to have adopted and be interrupted ({restored.Step})");
        var b2 = restored.Instance;
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await w.Heal(b2, w.A);
        if (!deregisteredAgain)
        {
            Assert.Equal(RestoreStep.Replaying, (await w.Act(new CompleteRestore(b2))).Step);
            Assert.Equal((false, false), await HeldOfTheLastAnswer(w, b2, w.A, AlertKind.PeerNotRegistered));
            return;
        }

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        Assert.Equal(RestoreStep.OpenDegraded, (await w.Act(new CompleteRestore(b2))).Step);

        var report = await w.Report(b2);
        report.AssertAlertActive(AlertKind.DeregisteredByPeer);
        report.AssertNoActiveAlert(AlertKind.PeerNotRegistered);
        await AssertFenced(w, b2);
    }

    // B has pruned what A needs. The completion that B answers after the refusal stops the restore. B then deregisters A
    // again, and is asked nothing by the next completion.
    // Catches: the alert left where the answer only stops the restore; the fence lifted by it; a completion of a stopped
    // restore that asks its peer, and records the refusal.
    [CaseFact("C-182", "K-4", "K-2", Phase = "1A")]
    public async Task C182_an_answer_that_stops_the_restore_ends_the_alert_and_a_completion_after_it_asks_and_records_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        var a2 = await PendingAssertReplaying(w, (await PrunedAtB(w)).Backup);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.Heal(a2, w.B);
        Assert.Equal(RestoreStep.Replaying, (await w.Act(new CompleteRestore(a2))).Step);
        Assert.Equal((true, true), await HeldOfTheLastAnswer(w, a2, w.B));
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));

        Assert.Equal(RestoreStep.PrunedHistory, (await w.Act(new CompleteRestore(a2))).Step);

        Assert.Equal((true, false), await HeldOfTheLastAnswer(w, a2, w.B));
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        var stored = await Stored(w, a2);
        await w.Elapse(Hour);

        Assert.Equal(RestoreStep.PrunedHistory, (await w.Act(new CompleteRestore(a2))).Step);

        Assert.Equal((true, false), await HeldOfTheLastAnswer(w, a2, w.B));
        Assert.Equal(stored, await Stored(w, a2));
    }

    // A's machine runs five minutes ahead of B, and nothing corroborates its clock, so the adoption is refused at the load
    // and at each completion until the operating system vouches for it. By then B is out of reach again.
    // Catches: a refusal or an answer recorded only by an instance that has adopted: the site then opens without the fence,
    // or with an alert that an answer has ended.
    [CaseTheory("C-182", "K-4", "I-6", Phase = "1A")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C182_what_the_peer_last_answered_is_kept_where_the_adoption_is_refused_again(bool answeredSince)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with
        {
            Sites = new ValueList<SiteSpec>(spec.Sites.Select(s => s.Name == "A" ? s with { OperatingSystemSynchronised = false } : s)),
        });
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.Elapse(TimeSpan.FromHours(2));
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true, WallClockOffset = TimeSpan.FromMinutes(5) });
        AssertRefusedForTheClock(restored);
        var a2 = restored.Instance;
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.Heal(a2, w.B);
        AssertRefusedForTheClock(await w.Act(new CompleteRestore(a2)));
        if (answeredSince)
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
            AssertRefusedForTheClock(await w.Act(new CompleteRestore(a2)));
        }

        await w.Cut(a2, w.B);
        await w.Clock(a2, new ClockStep.SetOperatingSystemSynchronised(true));

        Assert.Equal(RestoreStep.OpenDegraded, (await w.Act(new CompleteRestore(a2))).Step);

        await AssertFenced(w, a2);
        Assert.Equal(!answeredSince, (await w.Report(a2)).Alerts.Any(a => a.IsActive && a.Kind == AlertKind.DeregisteredByPeer));

        static void AssertRefusedForTheClock(RestoreReport report) =>
            Assert.Equal(
                (RestoreStep.Replaying, ReadOnlyReason.ClockUncorroborated, (IncarnationId?)null),
                (report.Step, report.Refusal?.ReadOnlyReason, report.Incarnation));
    }

    /// <summary>A project that B writes an hour ahead and A holds deferred. B's clock is right again afterwards.</summary>
    internal static async Task<ChangeRef> DeferredAtA(SpecWorld w)
    {
        await w.Skew(w.B, Hour);
        var ahead = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ahead", "Ahead"))).Last();
        await w.Pull(w.A, w.B);
        (await w.Replication(w.A)).AssertBufferHolds(ahead, BufferReason.ClockSkew);
        await w.Skew(w.B, TimeSpan.Zero);
        return ahead;
    }

    /// <summary>
    /// What the instance has recorded of its peer's last answer: the fence of a refusal as deregistered, and its alert, or
    /// that of a refusal as not registered. A restore of its backup, isolated and with the peer out of reach, keeps both as its loaded rows hold them (K-4) and,
    /// being open, shows them.
    /// </summary>
    internal static async Task<(bool Fence, bool Alert)> HeldOfTheLastAnswer(
        SpecWorld w, SiteRef instance, SiteRef peer, AlertKind kind = AlertKind.DeregisteredByPeer)
    {
        await w.Cut(instance, peer);
        var copy = await w.Restore(new RestoreBackup(await w.TakeBackup(instance)) { ReplaceInstance = false });
        AssertSetup(copy.Step == RestoreStep.OpenIsolated, $"the copy to open isolated ({copy.Step})");
        var fence = (await w.Replication(copy.Instance)).ReadOnly == ReadOnlyReason.DeregisteredByPeer;
        var alert = (await w.Report(copy.Instance)).Alerts.Any(a => a.IsActive && a.Kind == kind);
        await w.StopInstance(copy.Instance);
        await w.Heal(instance, peer);
        return (fence, alert);
    }

    internal static async Task AssertFenced(SpecWorld w, SiteRef instance)
    {
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(instance)).ReadOnly);
        (await w.Act(new CreateProject(instance, w.Admin, "refused", "Refused"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.DeregisteredByPeer);
    }

    internal static async Task AssertOverrideRefused(SpecWorld w, SiteRef instance) =>
        (await w.Act(new AcceptSkew(instance, w.Admin, w.B))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.DeregisteredByPeer);

    internal static async Task AssertWritesAgain(SpecWorld w, SiteRef instance)
    {
        Assert.Null((await w.Replication(instance)).ReadOnly);
        await w.ActAssertCommitted(new CreateProject(instance, w.Admin, "again", "Again"));
    }
}
