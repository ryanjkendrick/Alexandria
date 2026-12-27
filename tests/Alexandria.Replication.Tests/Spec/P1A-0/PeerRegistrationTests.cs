using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P1A_1;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P1A_1.AnswerToTheCallTests;
using static Alexandria.Replication.Tests.Spec.P1A_1.RefusedCompletionTests;
using static Alexandria.Replication.Tests.Spec.P1A_1.StoppedRestoreTests;

namespace Alexandria.Replication.Tests.Spec.P1A_0;

// Rule K-4 (only a registered peer holds retention), with X-3 and K-1: registering again a peer
// this site deregistered is refused, with the number of entities this site has purged by retention
// since it deregistered the peer, until the request acknowledges that number, and not where the
// number is none; and a restore that rejoins a peer its loaded rows hold no row for registers it, in
// its adoption where the peer answers the incarnation call and otherwise when the peer first answers,
// purging and pruning nothing by retention until then.
// Cases: C-134 (K-4, X-3), C-135 (K-4, X-3, K-1, I-7), C-137 (an isolated restore pointed at a peer its loaded
// rows hold no row for waits for it from its load on, for its retention as for its clock; K-4, X-3, K-1).
//
// K-4 also says the deregistering site asks for confirmation when it deregisters: the contract's
// ConfigurePeer has no such step, so that clause is not asserted (as in Spec/P0-16).
public sealed class PeerRegistrationTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // ---- C-134 -----------------------------------------------------------------------------------

    // A deletes page p and B receives the delete. During a partition B restores p and works on it, and
    // A deregisters B. With no registered peer A waits for nobody: once the minimum age has passed,
    // retention purges p, which B had restored. Registering B again is refused with the number 1, and
    // the refusal keeps nothing: B stays deregistered. A request that acknowledges 1 registers B. A
    // further purge after an acknowledgement is not covered by it: the next request is refused with the
    // new number.
    [CaseFact("C-134", "K-4", "X-3", Phase = "1A")]
    public async Task C134_registering_again_a_peer_deregistered_while_retention_purged_what_it_had_restored_is_refused_with_the_number_until_it_is_acknowledged()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var siteB = (await w.Replication(w.B)).Site;
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new Restore(w.B, w.Admin, page));
        await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Title = "worked on at B" });

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        await w.Elapse(PastTheAge);
        AssertSetup((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued.SequenceEqual([page]), "retention at A, with no registered peer, to purge p");

        var refused = (await w.Act(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register))).AssertRefused(RefusalKind.Unacknowledged);
        Assert.Equal(1, refused.PurgedEntities);
        Assert.Equal(PeerStatus.Deregistered, (await w.Replication(w.A)).PeerOf(siteB)?.Status);
        (await w.Act(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register) { AcknowledgedPurges = 0 }))
            .AssertRefused(RefusalKind.Unacknowledged);
        Assert.Equal(1, (await w.Act(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register) { AcknowledgedPurges = 2 }))
            .AssertRefused(RefusalKind.Unacknowledged).PurgedEntities);

        // A second page, deleted at A after the refusal and purged once it is old enough, makes the
        // number 2: the acknowledgement of 1 no longer covers it.
        var second = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Second", "Text"))).Value.Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, second));
        await w.Elapse(PastTheAge);
        AssertSetup((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued.SequenceEqual([second]), "retention at A to purge the second page");
        var stale = (await w.Act(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register) { AcknowledgedPurges = 1 }))
            .AssertRefused(RefusalKind.Unacknowledged);
        Assert.Equal(2, stale.PurgedEntities);
        Assert.Equal(PeerStatus.Deregistered, (await w.Replication(w.A)).PeerOf(siteB)?.Status);

        var registered = await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register) { AcknowledgedPurges = 2 });
        Assert.Equal(PeerStatus.Enabled, (await w.Replication(w.A)).PeerOf(siteB)?.Status);
        Assert.Contains(
            (await w.Registers(w.A)).AuditEvents.Values,
            e => e.Action == AuditActions.PeerChanged && e.Site == siteA && e.Class == AuditClass.Administrative && e.Hlc == registered.Hlc);
    }

    // Deregistered and registered again with nothing purged meanwhile: nothing is asked, as before.
    // A purge by retention before the deregistration is not counted: the number is of the purges
    // since it.
    [CaseFact("C-134", "K-4", "X-3", Phase = "1A")]
    public async Task C134_registering_again_a_peer_deregistered_when_nothing_was_purged_since_is_not_refused()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        AssertSetup((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued.SequenceEqual([page]), "retention at A, with B current, to purge p before the deregistration");

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        await w.Elapse(TimeSpan.FromDays(1));
        Assert.Empty((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        Assert.Equal(PeerStatus.Enabled, (await w.Replication(w.A)).PeerOf(siteB)?.Status);
    }

    // ---- C-135 -----------------------------------------------------------------------------------

    // A has no peer when it is backed up: B was seeded from it and registered it, but A never
    // registered B. A then registers B. The backup is restored with rejoin while B answers: the
    // restore's loaded rows hold no row for B, so the adoption registers B, as an enabled peer, with
    // the audit event any registration writes, under the new incarnation.
    [CaseFact("C-135", "K-4", "X-3", "K-1", Phase = "1A")]
    public async Task C135_a_backup_from_before_the_peer_was_registered_restored_with_rejoin_registers_the_peer_in_its_adoption()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var siteA = (await w.Replication(w.A)).Site;
        var siteB = (await w.Replication(w.B)).Site;
        AssertSetup((await w.Replication(w.A)).PeerOf(siteB) is null, "A to hold no row for B");
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await w.Settle();

        var report = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, report.Step);
        var a2 = report.Instance;
        Assert.Equal(PeerStatus.Enabled, (await w.Replication(a2)).PeerOf(siteB)?.Status);
        var incarnation = Assert.IsType<IncarnationId>(report.Incarnation);
        Assert.Contains(
            (await w.Registers(a2)).AuditEvents.Values,
            e => e.Action == AuditActions.PeerChanged && e.Site == siteA && e.Origin.Stream == new OriginStream(siteA, incarnation));

        await w.Pull(a2, w.B); // I-10 (decision 98): the backup holds no row of B, so the restore opens only after one exchange more once that row has arrived.
        await w.CompleteAssertOpen(a2, w.B);
        Assert.Equal(PeerStatus.Enabled, (await w.Replication(a2)).PeerOf(siteB)?.Status);
        await w.AssertFreshOk(w.B, a2);
    }

    // The same backup restored with rejoin while B is out of reach opens degraded on the operator's
    // acknowledgement, and holds no row for B yet. It is not a site with no peer: a page it deletes,
    // past the minimum age, is not purged, and no change row is pruned. When B first answers it, the
    // restored site registers B.
    [CaseFact("C-135", "K-4", "X-3", "K-1", Phase = "1A")]
    public async Task C135_a_backup_from_before_the_peer_was_registered_restored_while_the_peer_is_out_of_reach_purges_and_prunes_nothing_until_the_peer_answers()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await w.Settle();
        await w.Cut(w.A, w.B);

        var report = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        Assert.Equal(RestoreStep.OpenDegraded, report.Step);
        var a2 = report.Instance;
        Assert.Null((await w.Replication(a2)).PeerOf(siteB));

        var page = (await w.CreateProjectWithPageAssertCommitted(a2)).Page;
        await w.ActAssertCommitted(new Delete(a2, w.Admin, page));
        await w.Elapse(PastTheAge);
        Assert.Empty((await w.RunJob(a2, SiteJob.Retention)).PurgesIssued);
        Assert.Empty((await w.RunJob(a2, SiteJob.ChangeLogPruning)).ChangesPruned);
        Assert.Null((await w.Replication(a2)).PeerOf(siteB));

        await w.Heal(a2, w.B);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(PeerStatus.Enabled, (await w.Replication(a2)).PeerOf(siteB)?.Status);
    }

    /// <summary>What B's first answer meets.</summary>
    public enum FirstAnswer
    {
        ToACompletion,
        ToAPull,
    }

    // B has pruned a project that A wrote after its backup and that the restore needs. In the second history a later
    // instance of A's has met B since the restore adopted, so B's answer names it.
    // Catches: the registration left out, or rolled back, because the restore stops, so that the site goes on as one that
    // has no peer; the peer registered under an incarnation that a later one has replaced.
    [CaseTheory("C-135", "K-4", "I-7", Phase = "1A")]
    [InlineData(FirstAnswer.ToACompletion, false)]
    [InlineData(FirstAnswer.ToAPull, false)]
    [InlineData(FirstAnswer.ToACompletion, true)]
    [InlineData(FirstAnswer.ToAPull, true)]
    public async Task C135_a_first_answer_that_stops_the_restore_at_pruned_history_has_registered_the_peer_unless_it_names_a_later_incarnation(FirstAnswer answer, bool later)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var (siteA, siteB) = ((await w.Replication(w.A)).Site, (await w.Replication(w.B)).Site);
        var (backup, _) = await PrunedAtBSinceABackupWithoutIt(w);
        var a2 = await PendingAssertReplaying(w, backup);
        Assert.Null((await w.Replication(a2)).PeerOf(siteB));
        if (later)
        {
            await w.Elapse(TimeSpan.FromMinutes(1));
            await InstanceBesideHeardOfBy(w, backup, w.B);
        }

        await w.Heal(a2, w.B);

        if (answer == FirstAnswer.ToACompletion)
        {
            Assert.Equal(RestoreStep.PrunedHistory, (await w.Act(new CompleteRestore(a2))).Step);
        }
        else
        {
            await w.Pull(a2, w.B);
        }

        var stopped = await w.Replication(a2);
        Assert.Equal((RestoreStep.PrunedHistory, SiteMode.Maintenance), (stopped.RestoreStep, stopped.Mode));
        Assert.Equal(later ? null : PeerStatus.Enabled, stopped.PeerOf(siteB)?.Status);
        Assert.Equal(!later, await RegisteredUnder(w, a2, new OriginStream(siteA, stopped.CurrentIncarnation)));
    }

    // B holds a later incarnation of A's, so its first answer makes the restore adopt afresh. In the second history the
    // restore's wall clock has jumped when it asks, and is put right afterwards.
    // Catches: the peer registered before the fresh adoption, under the incarnation that the adoption replaces, or left
    // registered where the adoption is then refused.
    [CaseTheory("C-135", "K-4", Phase = "1A")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C135_a_first_answer_that_names_a_later_incarnation_registers_the_peer_only_in_the_fresh_adoption(bool refusedFirst)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var (siteA, siteB) = ((await w.Replication(w.A)).Site, (await w.Replication(w.B)).Site);
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await w.Settle();
        var a2 = await PendingAssertReplaying(w, backup);
        var first = (await w.Replication(a2)).CurrentIncarnation;
        await w.Elapse(TimeSpan.FromMinutes(1));
        await InstanceBesideHeardOfBy(w, backup, w.B);
        await w.Heal(a2, w.B);
        if (refusedFirst)
        {
            await w.Clock(a2, new ClockStep.JumpWallClock(TimeSpan.FromMinutes(10)));
            var refused = await w.Act(new CompleteRestore(a2));
            Assert.Equal((RestoreStep.Replaying, ReadOnlyReason.ClockJumped), (refused.Step, refused.Refusal?.ReadOnlyReason));
            Assert.Null((await w.Replication(a2)).PeerOf(siteB));
            Assert.False(await RegisteredUnder(w, a2, new OriginStream(siteA, first)));
            await w.Clock(a2, new ClockStep.JumpWallClock(TimeSpan.FromMinutes(-10)));
        }

        Assert.Null((await w.Act(new CompleteRestore(a2))).Refusal);

        var adopted = await w.Replication(a2);
        Assert.NotEqual(first, adopted.CurrentIncarnation);
        Assert.Equal(PeerStatus.Enabled, adopted.PeerOf(siteB)?.Status);
        Assert.True(await RegisteredUnder(w, a2, new OriginStream(siteA, adopted.CurrentIncarnation)), "K-4: B is registered in the fresh adoption.");
        Assert.False(await RegisteredUnder(w, a2, new OriginStream(siteA, first)), "K-4: B is not registered before it.");
    }

    // The page is deleted before the enabling and is past its age after it.
    // Catches: the peer registered by a call that enabled nothing; a site taken for one with no peer, or one that waits for
    // nobody, because its enabling was refused.
    [CaseFact("C-135", "K-4", "X-3", "K-1", "I-7", Phase = "1A")]
    public async Task C135_an_enabling_refused_at_pruned_history_registers_nothing_and_the_site_purges_and_prunes_nothing_until_it_is_enabled()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var siteB = (await w.Replication(w.B)).Site;
        var (backup, beforePruning) = await PrunedAtBSinceABackupWithoutIt(w);
        await w.Cut(w.A, w.B);
        var a2 = await IsolatedAssertOpen(w, backup);
        var page = (await w.CreateProjectWithPageAssertCommitted(a2)).Page;
        await w.ActAssertCommitted(new Delete(a2, w.Admin, page));
        await w.Heal(a2, w.B);
        var log = (await w.Log(a2)).Changes;

        Assert.Equal(RestoreStep.PrunedHistory, (await w.Act(new EnableReplication(a2))).Step);

        Assert.Equal((SiteMode.OpenIsolated, null), ((await w.Replication(a2)).Mode, (await w.Replication(a2)).PeerOf(siteB)));
        Assert.Equal(log, (await w.Log(a2)).Changes);
        await w.Elapse(PastTheAge);
        Assert.Empty((await w.RunJob(a2, SiteJob.Retention)).PurgesIssued);
        Assert.Empty((await w.RunJob(a2, SiteJob.ChangeLogPruning)).ChangesPruned);

        await w.PutBack(beforePruning);
        var enabled = await w.Act(new EnableReplication(a2) { StopBeforeReplay = true });
        Assert.Equal((RestoreStep.Adopted, null), (enabled.Step, enabled.Refusal));
        Assert.Equal(PeerStatus.Enabled, (await w.Replication(a2)).PeerOf(siteB)?.Status);
    }

    /// <summary>A backup of A from before it registered B, a project that A wrote since and B has pruned, and B as it was before it pruned.</summary>
    private static async Task<(BackupRef Backup, BackupRef BeforePruning)> PrunedAtBSinceABackupWithoutIt(SpecWorld w)
    {
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        return (backup, (await PrunedAtB(w)).BeforePruning);
    }

    // The isolated A is refused as deregistered, and B registers A again. An enabling that adopts nothing leaves the fence
    // and registers nobody. In the first history A holds no row of B's site, and the pull that brings it lifts the fence; in
    // the second A holds that row, and the handshake alone lifts it.
    // Catches: the registration left to the exchange after the one that lifts the fence, which nothing asks for: the site
    // then opens with no row of its peer.
    [SubjectTheory(Subjects.RegisteredWhereTheFenceIsLifted, "K-4", "I-5", "146")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C135_the_exchange_that_lifts_the_fence_of_a_refused_enabling_registers_the_peer(bool holdsItsRow)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var siteB = (await w.Replication(w.B)).Site;
        if (holdsItsRow)
        {
            await w.Pull(w.A, w.B);
            AssertSetup((await w.Replication(w.A)).Incarnations.Any(i => i.Site == siteB), "A to hold the row of B's site");
        }

        var a2 = await RefusedAsDeregisteredAndRegisteredAgain(w, await w.TakeBackup(w.A), beforeItIsRegistered: null);
        Assert.Null((await w.Act(new EnableReplication(a2) { StopBeforeReplay = true })).Refusal);
        Assert.Null((await w.Replication(a2)).PeerOf(siteB));
        Assert.True((await HeldOfTheLastAnswer(w, a2, w.B)).Fence, "K-4: an enabling leaves the fence.");

        (await (holdsItsRow ? w.Handshake(a2, w.B) : w.Pull(a2, w.B))).AssertExchange(ExchangeResult.Completed);

        var lifted = await w.Replication(a2);
        Assert.Equal(PeerStatus.Enabled, lifted.PeerOf(siteB)?.Status);
        Assert.True(await RegisteredUnder(w, a2, await w.CurrentStream(a2)), "K-4: the registration is written under the incarnation in use, once the fence is lifted.");
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        await w.CompleteAssertOpen(a2, w.B);
        await w.ActAssertCommitted(new CreateProject(a2, w.Admin, "after", "After"));
    }

    // As above, but B has heard of a later instance of A's by the time it registers A again, so the enabling adopts afresh:
    // the adoption registers B, though the fence stands until an exchange completes.
    // Catches: the registration of an adoption refused by the fence that the adoption does not lift.
    [CaseFact("C-135", "K-4", Phase = "1A")]
    public async Task C135_an_enabling_that_adopts_afresh_registers_the_peer_under_the_fence()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);
        var a2 = await RefusedAsDeregisteredAndRegisteredAgain(w, backup, beforeItIsRegistered: async () =>
        {
            await w.Elapse(TimeSpan.FromMinutes(1));
            await InstanceBesideHeardOfBy(w, backup, w.B);
        });
        var isolated = (await w.Replication(a2)).CurrentIncarnation;

        Assert.Null((await w.Act(new EnableReplication(a2) { StopBeforeReplay = true })).Refusal);

        var enabled = await w.Replication(a2);
        AssertSetup(enabled.CurrentIncarnation != isolated, "the enabling to adopt afresh");
        Assert.Equal(PeerStatus.Enabled, enabled.PeerOf(siteB)?.Status);
        Assert.True((await HeldOfTheLastAnswer(w, a2, w.B)).Fence, "K-4: an adoption leaves the fence.");
    }

    /// <summary>
    /// The backup of A restored isolated, its enabling refused by B as deregistered, and A then registered at B again. What is
    /// to happen before that registration happens while A is out of reach of B.
    /// </summary>
    private static async Task<SiteRef> RefusedAsDeregisteredAndRegisteredAgain(SpecWorld w, BackupRef backup, Func<Task>? beforeItIsRegistered)
    {
        await w.Cut(w.A, w.B);
        var isolated = await w.Restore(new RestoreBackup(backup));
        AssertSetup(isolated.Step == RestoreStep.OpenIsolated, "A#2 to open isolated");
        var a2 = isolated.Instance;
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.Heal(a2, w.B);
        AssertSetup((await w.Act(new EnableReplication(a2))).Step == RestoreStep.OpenIsolated, "the enabling to be refused");
        AssertSetup((await w.Replication(a2)).ReadOnly == ReadOnlyReason.DeregisteredByPeer, "the refusal as deregistered to fence A#2");
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        if (beforeItIsRegistered is not null)
        {
            await w.Cut(a2, w.B);
            await beforeItIsRegistered();
            await w.Heal(a2, w.B);
        }

        return a2;
    }

    /// <summary>Whether the instance holds the audit event of a registration of its peer that it wrote in this stream.</summary>
    private static async Task<bool> RegisteredUnder(SpecWorld w, SiteRef instance, OriginStream stream) =>
        (await w.Registers(instance)).AuditEvents.Values.Any(e => e.Action == AuditActions.PeerChanged && e.Origin.Stream == stream);

    // ---- C-137 -----------------------------------------------------------------------------------

    // A has no row for B when it is backed up, then registers B, and B receives page p. The backup is
    // restored isolated (A#2), pointed at B as every restore is. It waits for B from its load on: a
    // page it deletes, past the minimum age, is not purged, and no change row is pruned, while B goes
    // on writing to p. Replication is then enabled: B is registered, and what B wrote to p is not lost
    // at either site once they have exchanged.
    [CaseFact("C-137", "K-4", "X-3", "K-1", Phase = "1A")]
    public async Task C137_an_isolated_restore_from_a_backup_from_before_the_peer_was_registered_purges_and_prunes_nothing_and_loses_nothing_of_the_peers_when_enabled()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var siteB = (await w.Replication(w.B)).Site;
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await w.Settle();
        AssertSetup((await w.Registers(w.B)).Pages.ContainsKey(page.Id), "B to hold p");

        var isolated = await w.Restore(new RestoreBackup(backup));
        Assert.Equal(RestoreStep.OpenIsolated, isolated.Step);
        var a2 = isolated.Instance;
        Assert.Null((await w.Replication(a2)).PeerOf(siteB));
        await w.ActAssertCommitted(new Delete(a2, w.Admin, page));
        await w.Elapse(PastTheAge);
        var work = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, revision, "B's work"))).Value;
        Assert.Empty((await w.RunJob(a2, SiteJob.Retention)).PurgesIssued);
        Assert.Empty((await w.RunJob(a2, SiteJob.ChangeLogPruning)).ChangesPruned);

        Assert.Null((await w.Act(new EnableReplication(a2))).Refusal);
        await w.CompleteAssertOpen(a2, w.B);
        Assert.Equal(PeerStatus.Enabled, (await w.Replication(a2)).PeerOf(siteB)?.Status);
        await w.Settle();
        foreach (var instance in new[] { a2, w.B })
        {
            var registers = await w.Registers(instance);
            Assert.True(registers.Pages.ContainsKey(page.Id), $"K-4: p is not purged at {instance}.");
            Assert.True(registers.Revisions.ContainsKey(work.Id), $"K-4: what B wrote to p meanwhile is not lost at {instance}.");
        }
    }

    // The clock's side of it (T-5): until the peer is registered the isolated restore is not a site
    // with no peer. A#2 reboots with its wall clock two hours on and the operating system's flag off: a
    // site with no peer would accept that time with an audit event; A#2 refuses writes as
    // uncorroborated, and writes no such event.
    [CaseFact("C-137", "K-4", Phase = "1A")]
    public async Task C137_an_isolated_restore_waiting_for_its_peer_is_not_a_site_with_no_peer_for_its_clock()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        var isolated = await w.Restore(new RestoreBackup(backup));
        AssertSetup(isolated.Step == RestoreStep.OpenIsolated, "A#2 to open isolated");
        var a2 = isolated.Instance;

        await w.Clock(a2, new ClockStep.Reboot(TimeSpan.FromHours(2), OperatingSystemSynchronised: false));

        (await w.Act(new CreateProject(a2, w.Admin, "after", "After the reboot"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated);
        Assert.DoesNotContain((await w.Registers(a2)).AuditEvents.Values, e => e.Action == AuditActions.ClockAcceptedWithoutPeer);
    }

    // What must not wait: a restore whose loaded rows hold the peer deregistered asks nothing of it,
    // and is a site with no peer (K-4). A deregisters B and is backed up; restored isolated, a page it
    // deletes is purged once the minimum age has passed.
    [CaseFact("C-137", "K-4", "X-3", Phase = "1A")]
    public async Task C137_an_isolated_restore_whose_rows_hold_the_peer_deregistered_waits_for_no_one()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        var backup = await w.TakeBackup(w.A);

        var isolated = await w.Restore(new RestoreBackup(backup));
        AssertSetup(isolated.Step == RestoreStep.OpenIsolated, "A#2 to open isolated");
        var a2 = isolated.Instance;
        await w.ActAssertCommitted(new Delete(a2, w.Admin, page));
        await w.Elapse(PastTheAge);

        Assert.True((await w.RunJob(a2, SiteJob.Retention)).PurgesIssued.SequenceEqual([page]), "K-4: with the peer deregistered in its rows, retention waits for no one.");
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}.");
}
