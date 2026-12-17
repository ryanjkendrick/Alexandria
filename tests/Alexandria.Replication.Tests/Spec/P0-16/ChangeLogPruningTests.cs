using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_16;

// Rule K-1 (a change row is pruned only when every peer has acknowledged it and the minimum age has
// passed; a site's copies of its peer's changes likewise, and for a retired incarnation of the peer
// also only once the peer's cursor for that stream has reached the fence) and K-4 (only a registered
// peer holds retention: a seeded site's exporter is one from the start, a disabled or unreachable
// peer still holds, a request to register a peer registered already is refused).
// Cases: C-123 (N-4, K-1), C-128 (K-4, K-1).
// The test of C-123 by group P0-8 (Spec/P0-8/ReferenceTests.cs) shows that pruning changes no
// register or projection; these build beside it with rule tests of K-1 on C-123: the age and the
// acknowledgement each alone, and the retired incarnation of the peer. On C-128, a rule test of K-4:
// a disabled or unreachable peer still holds.
//
// An acknowledgement is the applied watermark a request carries (Semantics.cs, Pull): a pull that
// applies a change carries the watermark from before it, so a test that needs the change
// acknowledged lets the receiver exchange once more (a handshake, or a settle's next round).
public sealed class ChangeLogPruningTests
{
    // ---- C-123: rule tests of K-1 ----------------------------------------------------------------

    // x is acknowledged by B at once. 89 days later neither A's row nor B's copy is pruned; 91 days
    // later both are, and the registers are unchanged at both.
    [CaseFact("C-123", "K-1")]
    public async Task C123_an_acknowledged_change_row_is_pruned_at_its_origin_and_at_its_peer_only_once_the_minimum_age_has_passed()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var x = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"))).Last();
        await w.Settle();

        await w.Elapse(TimeSpan.FromDays(89));
        await w.Settle();
        Assert.DoesNotContain((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);
        Assert.DoesNotContain((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);
        Assert.NotNull(await w.StoredChange(w.A, x));
        Assert.NotNull(await w.StoredChange(w.B, x));

        await w.Elapse(TimeSpan.FromDays(2));
        await w.Settle();
        var beforeA = await w.Registers(w.A);
        var beforeB = await w.Registers(w.B);
        Assert.Contains((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);
        Assert.Contains((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);
        Assert.Null(await w.StoredChange(w.A, x));
        Assert.Null(await w.StoredChange(w.B, x));
        Assert.Equal(beforeA, await w.Registers(w.A));
        Assert.Equal(beforeB, await w.Registers(w.B));
        await w.AssertFreshOk(w.A, w.B);
    }

    // x is 91 days old and B has not pulled it: it is not pruned at A. Once B has applied it and
    // reported its watermark in a later exchange, it is.
    [CaseFact("C-123", "K-1")]
    public async Task C123_an_aged_change_row_is_not_pruned_until_every_peer_has_acknowledged_it()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var x = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"))).Last();
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Pull(w.A, w.B);

        Assert.DoesNotContain((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);
        Assert.NotNull(await w.StoredChange(w.A, x));

        (await w.Pull(w.B, w.A)).Got(x).AssertDisposition(ChangeDisposition.Applied, "x at B");
        await w.Handshake(w.B, w.A);
        Assert.Contains((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);
        await w.AssertFreshOk(w.A, w.B);
    }

    // A writes x after a backup and B takes it. A is restored from the backup and stopped before its
    // replay: its old incarnation is retired, with its fence at x, and the restored instance's cursor
    // for that stream is below the fence. It tells B so in a handshake. 91 days later B keeps its
    // copy of x, which A once acknowledged as its origin, because A replays its own retired stream
    // from it (K-1, I-7). Once the replay has taken x and the restored instance has reported its
    // cursor at the fence, B prunes it.
    [CaseFact("C-123", "K-1")]
    public async Task C123_a_copy_of_a_retired_incarnations_change_is_kept_until_the_peers_cursor_for_that_stream_has_reached_the_fence()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var x = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"))).Last();
        await w.Settle();

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, "the restore to stop before its replay");
        var a2 = restored.Instance;
        await w.Handshake(a2, w.B);
        var atB = await w.Replication(w.B);
        AssertSetup(
            atB.IncarnationOf(x.Coordinates.Incarnation) is { IsCurrent: false, Fence: { } fence } && fence >= x.Coordinates.Sequence,
            "B to know A's old incarnation retired, with its fence at x or above");

        await w.Elapse(TimeSpan.FromDays(91));
        Assert.DoesNotContain((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);
        Assert.NotNull(await w.StoredChange(w.B, x));

        await w.CompleteAssertOpen(a2, w.B);
        (await w.Disposition(a2, x)).AssertDisposition(ChangeDisposition.Applied, "x replayed to the restored instance from B's copy");
        await w.Handshake(a2, w.B);
        Assert.Contains((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);
        await w.AssertFreshOk(a2, w.B);
    }

    // ---- C-128 -----------------------------------------------------------------------------------

    // A world built without registrations: A never registered B, and B's load of its seed registered
    // A as an enabled peer, with the audit event any registration writes. B's retention therefore
    // waits for A from the start: x and the delete of p, 91 days old, are neither pruned nor purged
    // at B while A has not acknowledged them. B's pulls from A are refused as not registered, which
    // B does not take as a fence. A request at B to register A again is refused as invalid. Once A
    // registers B, A's pulls from B succeed, A acknowledges, and B prunes x and purges p.
    [CaseFact("C-128", "K-4", "K-1")]
    public async Task C128_a_seeded_sites_retention_waits_for_its_exporter_which_pulls_from_it_once_it_has_registered_it()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var siteA = (await w.Replication(w.A)).Site;
        var siteB = (await w.Replication(w.B)).Site;
        var exporter = (await w.Replication(w.B)).PeerOf(siteA);
        Assert.NotNull(exporter);
        Assert.Equal(PeerStatus.Enabled, exporter.Status);
        Assert.Null((await w.Replication(w.A)).PeerOf(siteB));
        Assert.Contains((await w.Registers(w.B)).AuditEvents.Values, e => e.Action == AuditActions.PeerChanged && e.Site == siteB);
        (await w.Act(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register))).AssertRefused(RefusalKind.Invalid);

        var x = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "x", "X"))).Last();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.B, key: "pb")).Page;
        await w.ActAssertCommitted(new Delete(w.B, w.Admin, page));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.NotRegistered);
        (await w.Report(w.B)).AssertAlertActive(AlertKind.PeerNotRegistered);
        Assert.Null((await w.Replication(w.B)).ReadOnly);

        await w.Elapse(TimeSpan.FromDays(91));
        Assert.DoesNotContain((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);
        Assert.Empty((await w.RunJob(w.B, SiteJob.Retention)).PurgesIssued);

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        var pull = await w.Pull(w.A, w.B);
        pull.AssertExchange(ExchangeResult.Completed).Got(x).AssertDisposition(ChangeDisposition.Applied, "x at A");
        await w.Settle();
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.PeerNotRegistered);

        Assert.Contains((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);
        Assert.Equal(new[] { page }, (await w.RunJob(w.B, SiteJob.Retention)).PurgesIssued);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-128: rule test of K-4 -----------------------------------------------------------------

    // x is written at A and B does not take it. B is then disabled at A, or cut off from it; 91 days
    // later x is not pruned at A: a registered peer that is disabled or unreachable still holds.
    // Once B is enabled again, or the link healed, and the sites have exchanged, x is pruned.
    [CaseTheory("C-128", "K-4", "K-1")]
    [InlineData("disabled")]
    [InlineData("unreachable")]
    public async Task C128_a_registered_peer_that_is_disabled_or_unreachable_still_holds_the_pruning_of_the_change_log(string state)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var x = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"))).Last();
        if (state == "disabled")
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Disable));
        }
        else
        {
            await w.Cut(w.A, w.B);
        }

        await w.Elapse(TimeSpan.FromDays(91));
        Assert.DoesNotContain((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);
        Assert.NotNull(await w.StoredChange(w.A, x));

        if (state == "disabled")
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Enable));
        }
        else
        {
            await w.Heal(w.A, w.B);
        }

        await w.Settle();
        Assert.Contains((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);
        await w.AssertFreshOk(w.A, w.B);
    }

    // I-7: "of a retired incarnation's stream it needs nothing above the fence it knows when it is asked
    // (I-2), whatever head the report gives". A, restored without reaching B, lacks a project of B's that
    // B has pruned, and the report of B shows it. A is restored isolated from a backup of that, and B is
    // seeded from it, which retires B's old incarnation at what A holds of it; A, isolated, hears nothing
    // of that. A is restored once more, rejoining: its rows keep the old report, and it learns the fence
    // from B's answer to its incarnation call, before any exchange.
    // It needs nothing above that fence, and raises no alert of pruned history.
    [RuleFact("I-7", "I-2")]
    public async Task A_report_kept_from_before_the_peer_was_seeded_shows_no_need_above_the_fence_learnt_since()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var early = await w.TakeBackup(w.A);
        var x = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "x", "X"))).Last();
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Settle();
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == x.Id), "B to prune x");
        await w.Cut(w.A, w.B);
        var a2 = (await w.Restore(new RestoreBackup(early) { Rejoin = true, OpenDegradedIfUnreachable = true })).Instance;
        await w.Heal(a2, w.B);
        await w.Pull(w.B, a2);
        (await w.Report(a2)).AssertAlertActive(AlertKind.PrunedHistory);

        var isolated = (await w.Restore(new RestoreBackup(await w.TakeBackup(a2)))).Instance;
        await w.Act(new SeedSite(await w.ExportSeed(isolated), w.B));
        var a3 = (await w.Restore(new RestoreBackup(await w.TakeBackup(isolated)) { Rejoin = true, StopBeforeReplay = true })).Instance;

        var r = await w.Replication(a3);
        AssertSetup(r.IncarnationOf(x.Coordinates.Incarnation)?.Fence is { } fence && fence < x.Coordinates.Sequence, $"A to know B's old incarnation retired below x {x.Coordinates} ({string.Join("; ", r.Incarnations)})");
        (await w.Report(a3)).AssertNoActiveAlert(AlertKind.PrunedHistory);
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the world did not reach the state the test arranged.");
}
