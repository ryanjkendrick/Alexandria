using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_0;

// Rule K-4 (only a registered peer holds retention), with X-3 and K-1: registering again a peer
// this site deregistered is refused, with the number of entities this site has purged by retention
// since it deregistered the peer, until the request acknowledges that number, and not where the
// number is none; and a restore that rejoins a peer its loaded rows hold no row for registers it, in
// its adoption where the peer answers the incarnation call and otherwise when the peer first answers,
// purging and pruning nothing by retention until then.
// Cases: C-134 (K-4, X-3), C-135 (K-4, X-3, K-1).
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

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}.");
}
