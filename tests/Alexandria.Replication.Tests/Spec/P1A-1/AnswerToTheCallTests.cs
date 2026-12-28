using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.StoppedRestoreTests;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// What a restore or an isolated site takes in of an answer to the read-only incarnation call (I-5, decision 145): of its
// own incarnations nothing but in an adoption made on the answer; of the peer's as from an exchange, unless the answer
// stops it, refuses the enabling or meets a load that adopts nothing. A is the site restored and B its peer.
public sealed class AnswerToTheCallTests
{
    private static readonly TimeSpan TenMinutes = TimeSpan.FromMinutes(10);

    // ---- C-192 -----------------------------------------------------------------------------------------

    // B was restored after A's backup, and the restored B has written a project; the older B still runs and lacks it.
    // Catches: the older instance taken for the peer's current one, because the answer to the call was not merged, so that
    // the peer's part of the mark falls to what the older one reports and the restore opens without the project.
    [CaseTheory("C-192", "I-5", "I-6", "I-7", "I-10", Phase = "1A")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C192_a_restore_answered_by_its_peers_current_instance_and_then_by_an_older_one_opens_only_with_what_the_current_one_holds(bool enabled)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var current = await RestoredBesideAssertOpen(w, w.B);
        var written = (await w.ActAssertCommitted(new CreateProject(current, w.Admin, "since", "Since the backup"))).Last();
        await w.Cut(w.A, w.B);
        await w.Cut(w.A, current);
        var a2 = enabled ? await IsolatedAssertOpen(w, backup) : await RestoredAssertReplaying(w, backup);
        AssertSetup((await w.Replication(a2)).HighWaterMark.Count == 0, "no mark to be taken yet");
        await w.Heal(a2, current);

        var answered = enabled
            ? await w.Act(new EnableReplication(a2) { StopBeforeReplay = true })
            : await w.Act(new CompleteRestore(a2));

        Assert.Equal((enabled ? RestoreStep.Adopted : RestoreStep.Replaying, null), (answered.Step, answered.Refusal));
        var mark = (await w.Replication(a2)).HighWaterMark;
        Assert.Equal(written.Coordinates.Sequence, mark[written.Coordinates.Stream]);

        await w.Cut(a2, current);
        await w.Heal(a2, w.B);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);

        var after = (await w.Replication(a2)).HighWaterMark;
        Assert.All(mark, m => Assert.True(after.TryGetValue(m.Key, out var now) && now >= m.Value, $"I-7: the mark of {m.Key} does not fall."));
        Assert.Equal((RestoreStep.Replaying, null), await StepAndRefusal(w, a2));
        Assert.Equal(SiteMode.Maintenance, (await w.Replication(a2)).Mode);

        await w.Cut(a2, w.B);
        await w.Heal(a2, current);
        (await w.Pull(a2, current)).AssertExchange(ExchangeResult.Completed);

        Assert.Equal((RestoreStep.Open, null), await StepAndRefusal(w, a2));
        Assert.Contains(written.Coordinates, (await w.Log(a2)).Changes.Select(c => c.Envelope.Coordinates));
    }

    // As the history above, with the operator's acknowledgement and the current instance answering the call of the load.
    // Catches: the older instance's answer taken for a peer out of reach, though the current one has reported and the mark is
    // its own: the site would open to its users without the project, which waiting brings.
    [CaseFact("C-192", "I-6", "I-7", "I-10", Phase = "1A")]
    public async Task C192_a_restore_whose_load_its_peers_current_instance_answered_does_not_open_degraded_after_an_older_one_has_answered()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var current = await RestoredBesideAssertOpen(w, w.B);
        var written = (await w.ActAssertCommitted(new CreateProject(current, w.Admin, "since", "Since the backup"))).Last();
        await w.Cut(w.A, w.B);
        await w.Heal(w.A, current);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, $"the restore to adopt and stop ({restored.Step})");
        var a2 = restored.Instance;
        var mark = (await w.Replication(a2)).HighWaterMark;
        AssertSetup(mark.TryGetValue(written.Coordinates.Stream, out var asked) && asked == written.Coordinates.Sequence, "the current instance to answer the call of the load");
        await w.Cut(a2, current);
        await w.Heal(a2, w.B);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);

        Assert.Equal((RestoreStep.Replaying, null), await StepAndRefusal(w, a2));

        var after = await w.Replication(a2);
        Assert.Equal(SiteMode.Maintenance, after.Mode);
        Assert.All(mark, m => Assert.True(after.HighWaterMark.TryGetValue(m.Key, out var now) && now >= m.Value, $"I-7: the mark of {m.Key} does not fall."));

        await w.Cut(a2, w.B);
        await w.Heal(a2, current);
        (await w.Pull(a2, current)).AssertExchange(ExchangeResult.Completed);

        Assert.Equal((RestoreStep.Open, null), await StepAndRefusal(w, a2));
        Assert.Contains(written.Coordinates, (await w.Log(a2)).Changes.Select(c => c.Envelope.Coordinates));
    }

    // ---- What the answer says of the peer's incarnations -------------------------------------------------

    /// <summary>What becomes of the answer. By each but the last four the site merges what it says of its peer.</summary>
    public enum Outcome
    {
        CompletionAnswered,
        CompletionRefusedAtItsFreshAdoption,
        EnablingAnswered,
        CompletionStoppedAtPrunedHistory,
        EnablingRefusedAtPrunedHistory,
        EnablingRefusedAtItsFreshAdoption,
        LoadThatAdoptsNothing,
    }

    // B was restored after A's backup, so its answer names an incarnation of B's that A has not heard of.
    // Catches: a completion or an enabling that judges the answer and forgets who gave it.
    [SubjectTheory(Subjects.PeersIncarnationsOfAnAnswer, "I-5", "I-6", "145")]
    [InlineData(Outcome.CompletionAnswered)]
    [InlineData(Outcome.CompletionRefusedAtItsFreshAdoption)]
    [InlineData(Outcome.EnablingAnswered)]
    public async Task A_completion_that_is_not_stopped_and_an_enabling_that_is_not_refused_merge_what_the_answer_says_of_the_peers_incarnations(Outcome outcome)
    {
        await using var w = await WorldFor(outcome);
        var (a2, before, current) = await Answered(w, outcome);

        var after = await w.Replication(a2);
        Assert.True(after.IncarnationOf(current)?.IsCurrent, "I-5: the incarnation that answered is the peer's current one.");
        var older = after.IncarnationOf(before);
        Assert.Equal((false, true), (older?.IsCurrent, older?.Fence is not null));
    }

    // Catches: what the answer says merged though the answer stopped the restore, or the enabling was refused, or nothing
    // was adopted.
    [SubjectTheory(Subjects.IncarnationsOfAnAnswerHeld, "I-5", "I-6", "145")]
    [InlineData(Outcome.CompletionStoppedAtPrunedHistory)]
    [InlineData(Outcome.EnablingRefusedAtPrunedHistory)]
    [InlineData(Outcome.EnablingRefusedAtItsFreshAdoption)]
    [InlineData(Outcome.LoadThatAdoptsNothing)]
    public async Task A_completion_that_is_stopped_an_enabling_that_is_refused_and_a_load_that_adopts_nothing_merge_none_of_the_answer(Outcome outcome)
    {
        await using var w = await WorldFor(outcome);
        var (a2, before, current) = await Answered(w, outcome);

        var after = await w.Replication(a2);
        Assert.Null(after.IncarnationOf(current));
        Assert.True(after.IncarnationOf(before)?.IsCurrent, "I-5: the peer's current incarnation is the one the loaded rows hold.");
    }

    // A holds no row of B's site: B was never pulled from. The older instance of B then brings the row.
    // Catches: the answer dropped because there is no row to merge it into, so that the older instance is taken for the
    // peer's current one once the row has come.
    [SubjectTheory(Subjects.PeersIncarnationsOfAnAnswer, "I-5", "K-1", "145")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_the_answer_says_of_a_peer_whose_row_the_site_does_not_hold_is_kept_until_the_row_comes(bool enabled)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        var current = await RestoredBesideAssertOpen(w, w.B);
        await w.Cut(w.A, w.B);
        await w.Cut(w.A, current);
        var a2 = enabled ? await IsolatedAssertOpen(w, backup) : await RestoredAssertReplaying(w, backup);
        var ofB = (await w.Replication(w.B)).Site;
        AssertSetup((await w.Replication(a2)).Incarnations.All(i => i.Site != ofB), "A to hold no row of B's site");
        await w.Heal(a2, current);
        var answered = enabled
            ? await w.Act(new EnableReplication(a2) { StopBeforeReplay = true })
            : await w.Act(new CompleteRestore(a2));
        AssertSetup(answered.Refusal is null && answered.Step is RestoreStep.Adopted or RestoreStep.Replaying, $"the answer to be taken ({answered.Step})");
        await w.Cut(a2, current);
        await w.Heal(a2, w.B);

        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);

        var after = await w.Replication(a2);
        Assert.True(after.IncarnationOf((await w.Replication(current)).CurrentIncarnation)?.IsCurrent, "I-5: the answer was kept, and is merged when the row is applied.");
        Assert.False(after.IncarnationOf((await w.Replication(w.B)).CurrentIncarnation)?.IsCurrent);
    }

    /// <summary>For the load, nothing corroborates the clock of A's machine, which is two hours after the backup and five minutes from B's.</summary>
    private static Task<SpecWorld> WorldFor(Outcome outcome) => SpecWorld.TwoSites(spec => outcome != Outcome.LoadThatAdoptsNothing ? spec : spec with
    {
        Sites = new ValueList<SiteSpec>(spec.Sites.Select(s => s.Name == "A" ? s with { OperatingSystemSynchronised = false } : s)),
    });

    /// <summary>The site after the answer, the incarnation of B that its loaded rows hold, and the one that answered.</summary>
    private static async Task<(SiteRef Instance, IncarnationId Before, IncarnationId Current)> Answered(SpecWorld w, Outcome outcome)
    {
        var prunes = outcome is Outcome.CompletionStoppedAtPrunedHistory or Outcome.EnablingRefusedAtPrunedHistory;
        var refusedAdoption = outcome is Outcome.CompletionRefusedAtItsFreshAdoption or Outcome.EnablingRefusedAtItsFreshAdoption;
        var enabling = outcome is Outcome.EnablingAnswered or Outcome.EnablingRefusedAtPrunedHistory or Outcome.EnablingRefusedAtItsFreshAdoption;
        await w.Settle();
        var backup = prunes ? (await PrunedAtB(w)).Backup : await w.TakeBackup(w.A);
        var before = (await w.Replication(w.B)).CurrentIncarnation;
        var current = await RestoredBesideAssertOpen(w, w.B);
        await w.StopInstance(w.B);
        var incarnation = (await w.Replication(current)).CurrentIncarnation;
        await w.Cut(w.A, current);
        if (outcome == Outcome.LoadThatAdoptsNothing)
        {
            await w.Elapse(TimeSpan.FromHours(2));
            await w.Heal(w.A, current);
            var refused = await w.Restore(new RestoreBackup(backup) { Rejoin = true, WallClockOffset = TimeSpan.FromMinutes(5) });
            AssertSetup(refused is { Step: RestoreStep.Replaying, Incarnation: null, Refusal: not null }, $"the load to adopt nothing ({refused.Step})");
            return (refused.Instance, before, incarnation);
        }

        var a2 = enabling ? await IsolatedAssertOpen(w, backup) : await RestoredAssertReplaying(w, backup);
        if (refusedAdoption)
        {
            await w.Elapse(TimeSpan.FromMinutes(1));
            await InstanceBesideHeardOfBy(w, backup, current);
            await w.Clock(a2, new ClockStep.JumpWallClock(TenMinutes));
        }

        await w.Heal(a2, current);
        var report = enabling
            ? await w.Act(new EnableReplication(a2) { StopBeforeReplay = true })
            : await w.Act(new CompleteRestore(a2));
        var step = outcome switch
        {
            Outcome.EnablingAnswered => RestoreStep.Adopted,
            Outcome.EnablingRefusedAtItsFreshAdoption => RestoreStep.OpenIsolated,
            _ => prunes ? RestoreStep.PrunedHistory : null as RestoreStep?,
        };
        AssertSetup(step is null || report.Step == step, $"the answer to end as asked ({report.Step})");
        AssertSetup(report.Refusal?.ReadOnlyReason == (refusedAdoption ? ReadOnlyReason.ClockJumped : null), $"no other refusal ({report.Refusal})");
        return (a2, before, incarnation);
    }

    // ---- What the answer says of the site's own incarnations ---------------------------------------------

    // An instance of A was restored before the one that asks, and B has taken its changes; A has not heard of it. It is no
    // later one, so nothing is adopted on the answer that names it.
    // Catches: the whole answer merged by an enabling or a completion that adopts nothing.
    [SubjectTheory(Subjects.IncarnationsOfAnAnswerHeld, "I-5", "145")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_enabling_or_a_completion_that_adopts_nothing_learns_of_the_sites_own_incarnations_only_at_its_next_exchange(bool enabled)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var earlier = await InstanceBesideHeardOfBy(w, backup, w.B);
        await w.Elapse(TimeSpan.FromMinutes(1));
        var a2 = enabled ? await IsolatedAssertOpen(w, backup) : await RestoredAssertReplaying(w, backup);
        var own = (await w.Replication(a2)).CurrentIncarnation;
        await w.Heal(a2, w.B);

        var answered = enabled
            ? await w.Act(new EnableReplication(a2) { StopBeforeReplay = true })
            : await w.Act(new CompleteRestore(a2));

        Assert.Null(answered.Refusal);
        var after = await w.Replication(a2);
        AssertSetup(after.CurrentIncarnation == own, "nothing to be adopted afresh");
        AssertSetup(after.HighWaterMark.Count != 0, "the mark to be taken from the answer");
        Assert.Null(after.IncarnationOf(earlier));

        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);

        after = await w.Replication(a2);
        Assert.Equal((false, true), (after.IncarnationOf(earlier)?.IsCurrent, after.IncarnationOf(earlier)?.Fence is not null));
        Assert.Equal((own, true), (after.CurrentIncarnation, after.IncarnationOf(own)?.IsCurrent));
        Assert.Equal((RestoreStep.Open, null), await StepAndRefusal(w, a2));
    }

    // ---- An enabling that is refused registers no peer -----------------------------------------------------

    // A holds no row of B when it is backed up. C-135 has the refusal at pruned history.
    // Once the peer has registered the site again, an enabling that adopts nothing registers nobody either, under the fence;
    // C-135 has the exchange that lifts it, and the enabling that adopts afresh.
    // Catches: the peer registered as soon as it answers, by an enabling that is then refused at its fresh adoption, or
    // because its refusal as deregistered is recorded.
    [SubjectTheory(Subjects.IncarnationsOfAnAnswerHeld, "K-4", "145")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_enabling_refused_as_deregistered_or_at_its_fresh_adoption_registers_no_peer(bool deregistered)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var ofB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var a2 = await IsolatedAssertOpen(w, backup);
        if (deregistered)
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        }
        else
        {
            await w.Elapse(TimeSpan.FromMinutes(1));
            await InstanceBesideHeardOfBy(w, backup, w.B);
            await w.Clock(a2, new ClockStep.JumpWallClock(TenMinutes));
        }

        await w.Heal(a2, w.B);

        var refused = await w.Act(new EnableReplication(a2));

        Assert.Equal((RestoreStep.OpenIsolated, deregistered ? null : ReadOnlyReason.ClockJumped), (refused.Step, refused.Refusal?.ReadOnlyReason));
        Assert.Null((await w.Replication(a2)).PeerOf(ofB));

        if (deregistered)
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        }
        else
        {
            await w.Clock(a2, new ClockStep.JumpWallClock(-TenMinutes));
        }

        Assert.Null((await w.Act(new EnableReplication(a2) { StopBeforeReplay = true })).Refusal);
        Assert.Equal(deregistered ? null : PeerStatus.Enabled, (await w.Replication(a2)).PeerOf(ofB)?.Status);
    }

    // ---- The setup -------------------------------------------------------------------------------------

    /// <summary>A new instance of a site restored beside it, with its peer in reach.</summary>
    internal static async Task<SiteRef> RestoredBesideAssertOpen(SpecWorld w, SiteRef site)
    {
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(site)) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Open, $"the restored {site} to open ({restored.Step})");
        return restored.Instance;
    }

    /// <summary>A restored with rejoin, its peer out of reach: the operator has acknowledged no degraded opening.</summary>
    private static async Task<SiteRef> RestoredAssertReplaying(SpecWorld w, BackupRef backup)
    {
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Replaying && restored.Incarnation is not null, $"the restore to have adopted and wait ({restored.Step})");
        return restored.Instance;
    }

    /// <summary>An instance of A restored beside the others, which has exchanged with B and stopped. Gives its incarnation.</summary>
    internal static async Task<IncarnationId> InstanceBesideHeardOfBy(SpecWorld w, BackupRef backup, SiteRef peer)
    {
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"the instance beside to open degraded ({restored.Step})");
        var incarnation = (await w.Replication(restored.Instance)).CurrentIncarnation;
        await w.Heal(restored.Instance, peer);
        await w.Handshake(restored.Instance, peer);
        await w.StopInstance(restored.Instance);
        await w.Cut(restored.Instance, peer);
        AssertSetup((await w.Replication(peer)).IncarnationOf(incarnation)?.IsCurrent == true, $"{peer} to know the instance beside as A's current one");
        return incarnation;
    }

    private static async Task<(RestoreStep Step, Refusal? Refusal)> StepAndRefusal(SpecWorld w, SiteRef instance)
    {
        var report = await w.Act(new CompleteRestore(instance));
        return (report.Step, report.Refusal);
    }
}
