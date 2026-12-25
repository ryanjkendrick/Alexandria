using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the sixth round of the fuzzer of P0-17 showed wrong or that its rulings fixed, one test for each,
// through the contract only. The histories are the fuzzer's own (reduced), step for step; the seed is named at each test.
public sealed class FuzzRoundSixModelTests
{
    // ---- 101: G-6, decision 51 (81) ------------------------------------------------------------------

    // Seed 14: B attaches a file to A's page and deletes the page; B publishes a generation of the attachment. The publication is applied at A, and
    // its chunks are stored whatever the state of its source: only collection removes them.
    [RuleFact("G-6")]
    public async Task F101_an_applied_publication_stores_its_chunks_whatever_the_state_of_its_source()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g6", "purged 6"))).Value;
        await w.Settle();
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.B, w.Admin, page.Page, "t13.bin", "file 13"))).Value;
        await w.ActAssertCommitted(new Delete(w.B, w.Admin, page.Page));
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        await w.Settle();
        var generation = await PublishAssertCommitted(w, w.B, attachment, page.Page, configuration, Chunks("chunk 56"), 1, 2);

        await w.Settle();

        await AssertChunksHeld(w, w.A, generation.Value.Generation, generation.Value.OutputHash);
    }

    // ---- 102: I-9 ----------------------------------------------------------------------------------

    // Seed 65: A is backed up; 91 days pass; B prunes; A is restored rejoining, stopped, and refused by the pruned-history check. The instance has adopted
    // no incarnation: a write is refused as not adopted, before any other refusal.
    [RuleFact("I-9")]
    public async Task F102_an_instance_that_has_adopted_no_incarnation_refuses_a_write_as_not_adopted()
    {
        await using var w = await SpecWorld.TwoSites();
        var backup = await w.TakeBackup(w.A);
        await w.Elapse(TimeSpan.FromSeconds(7862400));
        await w.Settle();
        await w.RunJob(w.B, SiteJob.ChangeLogPruning);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true });
        AssertSetup(restored.Step == RestoreStep.PrunedHistory, "the restore to be refused by the pruned-history check");

        (await w.Act(new CreateProject(restored.Instance, w.Admin, "web", "web"))).AssertRefused(RefusalKind.NotAdopted);
    }

    // ---- 103: I-7, decision 51 (96) ---------------------------------------------------------------------

    // Seed 131: a seed is exported at B; A creates a configuration; the sites settle; 91 days pass; B prunes; A is seeded from the old seed. The pruned-history
    // check stops it: one alert for the peer, naming it.
    [RuleFact("I-7")]
    public async Task F103_a_seed_load_refused_as_pruned_raises_one_alert_naming_the_peer()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteB = (await w.Replication(w.B)).Site;
        var seed = await w.ExportSeed(w.B);
        await CreateActiveConfigurationAssertCommitted(w, w.A);
        await w.Settle();
        await w.Elapse(TimeSpan.FromSeconds(7862400));
        await w.RunJob(w.B, SiteJob.ChangeLogPruning);

        var seeded = await w.SeedFrom(seed, w.A);

        var alert = Assert.Single((await w.Report(seeded.Instance)).AssertAlertActive(AlertKind.PrunedHistory));
        Assert.Equal(siteB, alert.Origin);
    }

    // ---- 105: I-7, decision 51 (86) ---------------------------------------------------------------------

    // Seed 11: A writes an audit event; B is backed up; 91 days pass; A prunes; B is restored rejoining and refused. Pulling into the refused instance is
    // unreachable, and completing it reports no incarnation.
    [RuleFact("I-7")]
    public async Task F105_an_instance_refused_by_the_pruned_history_check_takes_part_in_no_exchange_and_reports_no_incarnation()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.ActAssertCommitted(new WriteAuditEvent(w.A, w.Admin, AuditClass.Activity, "Viewed"));
        var backup = await w.TakeBackup(w.B);
        await w.Elapse(TimeSpan.FromSeconds(7862400));
        await w.Settle();
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.PrunedHistory, "the restore to be refused by the pruned-history check");

        (await w.Pull(restored.Instance, w.A)).AssertExchange(ExchangeResult.Unreachable);
        var completed = await w.Act(new CompleteRestore(restored.Instance));

        Assert.Equal(RestoreStep.PrunedHistory, completed.Step);
        Assert.Null(completed.Incarnation);
    }

    // ---- 106: K-2 --------------------------------------------------------------------------------

    // Seed 64: ten seconds pass; A pulls from B; B is backed up and restored. Serving the pull stored the puller's report at B, a transaction that stores the counter:
    // the restored instance starts from ten seconds.
    [RuleFact("K-2")]
    public async Task F106_serving_a_pull_stores_the_running_time_counter()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Elapse(TimeSpan.FromSeconds(10));
        await w.Pull(w.A, w.B);
        var backup = await w.TakeBackup(w.B);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false, OpenDegradedIfUnreachable = true });

        Assert.Equal(TimeSpan.FromSeconds(10), (await w.Replication(restored.Instance)).Clocks.RunningTime - new RunningTime(TimeSpan.Zero));
    }

    // ---- 107: T-7, I-7, decision 51 (89) -----------------------------------------------------------------

    // Seed 71: the sites settle; 91 days pass; A prunes; the link goes down; a seed is exported at A and B is seeded from it. A seeded site's rows count as applied: the
    // stream the seed's cursor covers has a lag, measured from the creation time the cursor carries.
    [RuleFact("T-7", "I-7")]
    public async Task F107_a_seeded_site_that_never_reached_its_peer_has_a_lag_for_each_stream_its_seed_covers()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var streamA = await w.CurrentStream(w.A);
        await w.Elapse(TimeSpan.FromSeconds(7862400));
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        await w.Cut(w.A, w.B);
        var seed = await w.ExportSeed(w.A);

        var seeded = await w.SeedFrom(seed, w.B);

        Assert.True((await w.Report(seeded.Instance)).Lag.ContainsKey(streamA), "the lag of the stream the seed's cursor covers");
    }

    // ---- 109: P-9, decision 47 ---------------------------------------------------------------------

    // Seed 47: the sites converge; B is set to rules 2 with minimum 2; a seed is exported at A and B is seeded from it; B pulls from A. B holds no report from A until then,
    // and the alert that a peer is below the minimum stands from the peer's last report: there is none. A's answer carries rules 1, and B refuses it: decision 137 has an
    // answer refused for the rule version record the versions of its sender, "so that this alert can stand", which overrules the "no alert" this test once ended with.
    // It runs on the model alone, whichever implementation the run selects.
    [RuleFact("P-9")]
    public async Task F109_the_below_minimum_alert_stands_from_the_peers_last_report_and_there_is_no_alert_with_no_report()
    {
        await using var w = await ModelWorld();
        await w.Settle();
        await w.SetBuild(w.B, Builds.Rules(2, 2));
        var seed = await w.ExportSeed(w.A);
        var seeded = await w.SeedFrom(seed, w.B, stop: true);

        (await w.Report(seeded.Instance)).AssertNoActiveAlert(AlertKind.PeerBelowMinimumRuleVersion);

        (await w.Handshake(seeded.Instance, w.A)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        (await w.Report(seeded.Instance)).AssertAlertActive(AlertKind.PeerBelowMinimumRuleVersion);
    }

    // ---- 111: T-4, decision 51 (95) ---------------------------------------------------------------------

    // Seed 41: A is three hours ahead, and creates and expunges on both sides; the skew alert at B names only the changes that are deferred.
    [RuleFact("T-4", "D-10")]
    public async Task F111_the_skew_deferred_alert_names_only_the_changes_that_are_deferred()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        await w.Clock(w.A, new ClockStep.Elapse(TimeSpan.FromSeconds(10800)));
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g34", "purged 34"))).Value;
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.B, w.Admin, page.Page, "t35.bin", "file"))).Value;
        var revision = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page.Page, page.Revision, "second"))).Value;
        await w.Settle();
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(attachment), "reason 38"));
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(revision), "reason 39"));
        var page2 = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g43", "purged 43"))).Value;
        var attachment2 = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page2.Page, "t44.bin", "file"))).Value;
        await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page2.Page, page2.Revision, "second"));
        await w.Settle();
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(attachment2), "reason 47"));
        await w.Settle();

        var alerts = (await w.Report(w.B)).Alerts.Where(a => a.IsActive && a.Kind == AlertKind.ClockSkewDeferred).ToList();

        foreach (var alert in alerts)
        {
            foreach (var change in alert.Changes)
            {
                var stored = await w.StoredChange(w.B, change);
                Assert.True(stored is not null && stored.Disposition is null, $"the alert names {change.Coordinates}, which is not deferred: {stored?.Envelope.Type} form={stored?.Form} disposition={stored?.Disposition?.Kind} origin={(await w.Replication(w.A)).Site}/{(await w.Replication(w.B)).Site}");
            }
        }
    }

    // ---- 104: G-5, D-4 ----------------------------------------------------------------------------

    // Seed 117: A serves a space; B creates a page, A publishes a generation of its revision and adds a new revision; the old revision is no longer current, so it is not
    // embeddable. A local publication of embeddings for it would write no vector: it is refused as invalid.
    [RuleFact("G-5", "D-4")]
    public async Task F104_a_local_publication_of_embeddings_for_a_source_that_is_not_embeddable_is_refused_as_invalid()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "Embedding");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        await w.Settle();
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g15", "derived 15"))).Value;
        await w.Settle();
        var generation = await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk two"), 2, 2);
        await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page.Page, page.Revision, "edit 30") { ThroughEditor = false });

        (await w.Act(new PublishEmbeddings(w.A, w.Jobs, page.Revision, page.Page, generation.Value.Generation, space) { VectorSeed = 1 })).AssertRefused(RefusalKind.Invalid);
    }

    // ---- 108: T-8, decision 51 (83) -----------------------------------------------------------------

    // Seed 51: B is restored rejoining and completed; B#2's clock runs 90 s ahead; B#2 deregisters A; 91 days pass; B#2 prunes and writes a page; A is seeded from B#2 after
    // the clocks are aligned. A's HLC took its physical time from the exporter, which is ahead of A's wall clock: the alert names the exporter.
    [RuleFact("T-8")]
    public async Task F108_a_site_seeded_from_an_exporter_whose_clock_was_ahead_names_the_exporter_in_the_hlc_ahead_alert()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteB = (await w.Replication(w.B)).Site;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var b2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
        await w.Act(new CompleteRestore(b2));
        await w.Clock(b2, new ClockStep.Elapse(TimeSpan.FromSeconds(30)));
        await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Deregister));
        await w.Clock(b2, new ClockStep.RestartService(TimeSpan.FromSeconds(60)));
        await w.Elapse(TimeSpan.FromSeconds(7862400));
        await w.RunJob(b2, SiteJob.ChangeLogPruning);
        await w.ActAssertCommitted(new CreatePage(b2, w.Admin, project, "Page g79", "text 79"));
        await w.Clock(b2, new ClockStep.SetWallClock((await w.Replication(w.A)).Clocks.WallClock));

        var a2 = (await w.SeedFrom(await w.ExportSeed(b2), w.A)).Instance;

        var alert = Assert.Single((await w.Report(a2)).AssertAlertActive(AlertKind.HlcAheadOfWallClock));
        Assert.Equal(siteB, alert.Origin);
    }

    // ---- 110: G-7 ----------------------------------------------------------------------------------

    // Seed 77: A serves a space; B creates a page and publishes a generation of it under a higher extractor version, and never sets a role: its row says it serves no space.
    // A waits for no vectors from an origin that serves none: the reconciler queues the revision at its first run.
    [RuleFact("G-7")]
    public async Task F110_a_site_embeds_locally_at_once_where_the_origin_does_not_serve_the_space()
    {
        await using var w = await SpecWorld.TwoSites();
        var (space, source) = await ArrangeReconcilerWorld(w, originServes: false);

        var report = await w.RunJob(w.A, SiteJob.EmbeddingReconciler);

        Assert.Contains(new SourceInSpace(source, space), report.QueuedForLocalEmbedding);
    }

    // The twin: B serves the space, so A waits for B's vectors while the grace period runs, and queues the revision once it has run.
    [RuleFact("G-7")]
    public async Task F110_a_site_waits_for_an_origin_that_serves_the_space_until_the_grace_period_has_run()
    {
        await using var w = await SpecWorld.TwoSites();
        var (space, source) = await ArrangeReconcilerWorld(w, originServes: true);

        Assert.Empty((await w.RunJob(w.A, SiteJob.EmbeddingReconciler)).QueuedForLocalEmbedding);
        await w.Elapse(TimeSpan.FromMinutes(61));
        await w.Settle();

        Assert.Contains(new SourceInSpace(source, space), (await w.RunJob(w.A, SiteJob.EmbeddingReconciler)).QueuedForLocalEmbedding);
    }

    private static async Task<(EntityRef Space, EntityRef Source)> ArrangeReconcilerWorld(SpecWorld w, bool originServes)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "Embedding");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g43", "derived 43"))).Value;
        await w.Settle();
        if (originServes)
        {
            await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        }

        await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk three"), 2, 1);
        await w.Settle();
        return (space, page.Revision);
    }

    // ---- T-8 (decision 52) ---------------------------------------------------------------------------

    // A received change that was not ahead of the wall clock when taken names no one: B, 300 s ahead, was accepted and named; later A's clock has passed it and B writes just below it,
    // and A's wall clock is then set back ten minutes. A's HLC is ahead only because its wall clock was set back, and the alert names A itself.
    [RuleFact("T-8")]
    public async Task T8_a_received_change_not_ahead_when_taken_names_no_one_so_a_wall_clock_set_back_names_the_site_itself()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        var siteB = (await w.Replication(w.B)).Site;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        await w.Clock(w.B, new ClockStep.Elapse(TimeSpan.FromSeconds(300)));
        await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page one", "text"));
        await w.Settle();
        await w.Act(new AcceptSkew(w.A, w.Admin, w.B));
        await w.Settle();
        Assert.Equal(siteB, Assert.Single((await w.Report(w.A)).AssertAlertActive(AlertKind.HlcAheadOfWallClock)).Origin);
        await w.Clock(w.A, new ClockStep.Elapse(TimeSpan.FromSeconds(310)));
        await w.Clock(w.B, new ClockStep.Elapse(TimeSpan.FromSeconds(5)));
        await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page two", "text"));
        await w.Settle();

        await w.Clock(w.A, new ClockStep.SetWallClock((await w.Replication(w.A)).Clocks.WallClock - TimeSpan.FromMinutes(10)));

        var alert = Assert.Single((await w.Report(w.A)).AssertAlertActive(AlertKind.HlcAheadOfWallClock));
        Assert.Equal(siteA, alert.Origin);
    }

    /// <summary>Two sites on the model alone, whichever implementation the run selects.</summary>
    private static async Task<SpecWorld> ModelWorld(WorldSpec? spec = null) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(spec ?? WorldSpec.TwoSites, TestContext.Current.CancellationToken));

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the world did not reach the state the test arranged.");
}
