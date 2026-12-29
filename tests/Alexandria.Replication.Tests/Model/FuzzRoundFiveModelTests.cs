using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the fifth round of the fuzzer of P0-17 showed wrong, one test for each
// change, through the contract only. For findings 70, 72 and 55 the history is the fuzzer's own, step
// for step, with its site identifiers (the lower is 00000000-...-0001, the higher ffffffff-...-0001).
public sealed class FuzzRoundFiveModelTests
{
    private static readonly EntityRef NeverArrives = new(EntityKind.Page, new EntityId(Guid.Parse("0190a000-0000-7000-8000-0000000017e1")));

    // ---- 70: D-7, N-3 ------------------------------------------------------------------------------

    // The fuzzer's seed 54, A with the lower site identifier: A and B each create the policy row of the
    // project (A with a field, B with none); B's reaches A first; A's reaches B, whose registers are
    // already at B's higher HLC. What A's creation changes at B is the row's origin coordinates, which
    // the lowest site identifier wins (N-3): it has altered the row and is recorded as applied.
    [RuleFact("D-7", "N-3")]
    public async Task F70_a_received_creation_that_changes_only_the_origin_coordinates_of_a_row_is_applied()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("A");
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var fromA = (await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = false }))).Changes[0];
        var fromB = (await w.ActAssertCommitted(new SetPolicy(w.B, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = false }))).Changes[0];

        await w.Settle();

        (await w.Disposition(w.B, fromA)).AssertDisposition(ChangeDisposition.Applied, "A's creation of the policy row at B");
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(fromA.Coordinates, (await w.Registers(site)).ProjectModelPolicies[project.Id].Origin);
        }

        Assert.NotEqual(fromA.Coordinates, fromB.Coordinates);
    }

    // ---- 72: K-2 ---------------------------------------------------------------------------------

    // The fuzzer's seed 109, B with the lower identifier: B reboots an hour ahead with the operating
    // system's flag off, so that its writes are refused; 25 hours pass; the audit write is refused;
    // B is backed up and restored isolated, stopped. Nothing committed after the reboot, so the
    // backup holds the counter as the build last stored it, and the restored instance starts from it.
    [RuleFact("K-2")]
    public async Task F72_a_refused_write_stores_nothing_and_the_backup_holds_the_counter_as_last_stored()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("B");
        await w.Clock(w.B, new ClockStep.Reboot(TimeSpan.Zero, false) { WallClockError = TimeSpan.FromHours(1) });
        var stored = (await w.Replication(w.B)).Clocks.RunningTime;
        await w.Elapse(TimeSpan.FromSeconds(90000));
        (await w.Act(new WriteAuditEvent(w.B, w.Admin, AuditClass.Activity, "Viewed"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated);
        var backup = await w.TakeBackup(w.B);

        var restored = await w.Restore(new RestoreBackup(backup) { StopBeforeReplay = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });

        Assert.Equal(TimeSpan.Zero, (await w.Replication(restored.Instance)).Clocks.RunningTime - stored);
    }

    // ---- 55: I-7 ---------------------------------------------------------------------------------

    // The fuzzer's seed 40, B with the lower identifier: A deregisters B (its row 8), 91 days pass, A
    // prunes rows 1 to 8, and the sites meet again with B registered (row 9). B's cursor is 7 and the
    // lowest row A holds is 9: B learns what it needs was pruned from the pruned-history check, which
    // names A in an alert, and it is left behind.
    [RuleFact("I-7", "K-1")]
    public async Task F55_a_puller_that_needs_what_its_peer_pruned_learns_it_from_the_pruned_history_check_at_the_handshake()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("B");
        var siteA = (await w.Replication(w.A)).Site;
        var streamA = await w.CurrentStream(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        await w.Elapse(TimeSpan.FromSeconds(7862400));
        var pruned = (await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned;
        AssertSetup(pruned.Count == 8, "A to prune rows 1 to 8");
        await w.Heal(w.A, w.B);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register) { AcknowledgedPrunedChanges = 8 }); // K-4: B has not asked A yet, so it has acknowledged none.

        await w.Settle();

        var atB = await w.Replication(w.B);
        Assert.Equal(7, atB.CursorOf(streamA)!.Received.Value);
        Assert.Contains((await w.Report(w.B)).AssertAlertActive(AlertKind.PrunedHistory), a => a.Origin == siteA);
    }

    // ---- 82: D-10 --------------------------------------------------------------------------------

    [RuleFact("D-10")]
    public async Task F82_the_lost_history_alert_names_the_origin_of_the_waiting_change()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("B");
        var siteA = (await w.Replication(w.A)).Site;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Last();
        var forged = Assert.Single((await w.DeliverForged(w.A, project, new Forgery.ExtraDependency(NeverArrives))).Delivered);
        forged.AssertBuffered(BufferReason.MissingDependencies, "the forged lost-history change");

        await w.Elapse(TimeSpan.FromSeconds(90000));

        var alerts = (await w.Report(w.A)).AssertAlertActive(AlertKind.LostHistory);
        Assert.Contains(alerts, a => a.Origin == siteA && a.Changes.Contains(forged.Change));
    }

    // ---- 84: D-1 ---------------------------------------------------------------------------------

    [RuleFact("D-1", "X-8")]
    public async Task F84_expunging_the_conversations_of_a_principal_the_site_does_not_hold_is_refused_as_invalid()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("B");
        var principal = (await w.ActAssertCommitted(new CreatePrincipal(w.B, w.Admin, new PrincipalSpec.LocalUser("Sam")))).Value;

        (await w.Act(new Expunge(w.A, w.Admin, new ExpungeTarget.ConversationsOf(principal), "removed"))).AssertRefused(RefusalKind.Invalid);
    }

    // ---- 85: D-4 ---------------------------------------------------------------------------------

    [RuleFact("D-4")]
    public async Task F85_a_local_publication_of_embeddings_that_would_write_no_vector_is_refused_as_invalid()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g = await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("chunk one", "chunk two"));
        await w.ActAssertCommitted(new PublishEmbeddings(w.B, w.Jobs, d.Revision, d.Page, g.Value.Generation, d.Space) { VectorSeed = 1 });

        (await w.Act(new PublishEmbeddings(w.B, w.Jobs, d.Revision, d.Page, g.Value.Generation, d.Space) { VectorSeed = 3 })).AssertRefused(RefusalKind.Invalid);
    }

    // ---- 88: I-6 ---------------------------------------------------------------------------------

    // The fuzzer's seed 8: the link is down, B is backed up and restored rejoining, stopped, with the
    // operator's acknowledgement given at the start. Completing it opens it degraded.
    [RuleFact("I-6")]
    public async Task F88_a_rejoining_restore_whose_peer_cannot_be_reached_opens_degraded_when_completed_if_the_operator_acknowledged_at_the_start()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("B");
        await w.Cut(w.A, w.B);
        var backup = await w.TakeBackup(w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, "the restore to stop before its replay");

        var completed = await w.Act(new CompleteRestore(restored.Instance));

        Assert.Equal(RestoreStep.OpenDegraded, completed.Step);
    }

    // ---- 89: T-7 ---------------------------------------------------------------------------------

    // The fuzzer's seed 71: the sites settle, the link goes down, an hour passes, A exports a seed and B is
    // rebuilt from it. The seed's cursors carry the creation time of the change at each watermark: the
    // lag of the freshly seeded site is measured from it.
    [RuleFact("T-7")]
    public async Task F89_a_seeds_cursors_carry_the_creation_time_of_the_change_at_each_watermark()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("B");
        await w.Settle();
        var streamA = await w.CurrentStream(w.A);
        await w.Cut(w.A, w.B);
        await w.Elapse(TimeSpan.FromHours(1));
        var seed = await w.ExportSeed(w.A);

        var seeded = await w.SeedFrom(seed, w.B);

        Assert.Equal(TimeSpan.FromHours(1), (await w.Report(seeded.Instance)).Lag[streamA]);
    }

    // ---- 93: R-1 ---------------------------------------------------------------------------------

    // The fuzzer's seed 123: a forged copy, at other coordinates, of a site's update is a write whose
    // HLC equals the stored one: recorded as replayed.
    [RuleFact("R-1")]
    public async Task F93_a_received_write_whose_hlc_equals_the_stored_one_is_recorded_as_replayed_a_forged_copy_included()
    {
        await using var w = await SpecWorld.TwoSites();
        var space = (await w.ActAssertCommitted(new CreateEmbeddingSpace(w.A, w.Admin, new EmbeddingSpaceSpec(ModelBackend.Builtin, "model-0", "mean-pooling", 8)))).Value;
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(w.A, w.Admin, new ModelProfileSpec("embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0") { EmbeddingSpace = space }))).Value;
        var role = await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));

        var forged = Assert.Single((await w.DeliverForged(w.A, role.Changes[0], new Forgery.OtherCoordinates())).Delivered);

        forged.AssertDisposition(ChangeDisposition.Replayed, "a copy of the site's update, with the same HLC");
    }

    // ---- 96: I-7, decision 50 (69) --------------------------------------------------------------------

    // The fuzzer's seed 85: A is backed up, 91 days pass, B prunes, A is restored isolated; enabling
    // replication is refused for pruned history: the instance stays opened isolated and the alert
    // stands, naming B.
    [RuleFact("I-7", "I-6")]
    public async Task F96_after_a_refused_replication_enable_the_instance_stays_opened_isolated_and_the_alert_stands()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("B");
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);
        await w.Elapse(TimeSpan.FromSeconds(7862400));
        await w.Settle();
        await w.RunJob(w.B, SiteJob.ChangeLogPruning);
        var restored = await w.Restore(new RestoreBackup(backup) { StopBeforeReplay = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup((await w.Act(new CompleteRestore(restored.Instance))).Step == RestoreStep.OpenIsolated, "the isolated restore to open isolated");

        var enabled = await w.Act(new EnableReplication(restored.Instance));

        Assert.Equal(RestoreStep.PrunedHistory, enabled.Step);
        Assert.Equal(SiteMode.OpenIsolated, (await w.Replication(restored.Instance)).Mode);
        Assert.Contains((await w.Report(restored.Instance)).AssertAlertActive(AlertKind.PrunedHistory), a => a.Origin == siteB);
    }

    // ---- 90: K-4 ---------------------------------------------------------------------------------

    // A restore replaying in maintenance that meets its peer's refusal as deregistered is fenced from the
    // moment it opens, not before: it raises no alert while it is stopped before its replay.
    [RuleFact("K-4")]
    public async Task F90_a_restore_stopped_before_its_replay_that_meets_the_refusal_as_deregistered_raises_no_alert_until_it_opens()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("B");
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));

        (await w.Pull(restored.Instance, w.B)).AssertExchange(ExchangeResult.RefusedDeregistered);

        (await w.Report(restored.Instance)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the world did not reach the state the test arranged.");
}
