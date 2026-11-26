using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the seventh round of the fuzzer of P0-17 showed wrong or that its rulings fixed, one test for each,
// through the contract only. The histories are the fuzzer's own (reduced), step for step; the seed is named at each test.
public sealed class FuzzRoundSevenModelTests
{
    // ---- 117: X-5, K-3 ----------------------------------------------------------------------------

    // Seed 12: B publishes two generations of a page (extractor 1 and 2) and embeds the lower; A applies that set and embeds the higher itself. When A expunges the project, the purge
    // of the page records the removal of every embedding row it removes, those of the generation that is not the lexically active one included: four.
    [RuleFact("X-5", "K-3")]
    public async Task F117_a_purge_records_the_removal_of_every_embedding_row_including_those_of_a_generation_that_is_not_lexically_active()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("cl100k", 200, 400, 20)))).Value;
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "embedder");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g35", "derived 35"))).Value;
        var n37 = await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk two"), 1, 1);
        var n39 = await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk three"), 2, 1);
        await EmbedAssertCommitted(w, w.B, page.Revision, page.Page, n37.Value.Generation, space, 1);
        await w.Settle();
        await EmbedAssertCommitted(w, w.A, page.Revision, page.Page, n39.Value.Generation, space, 2);
        await w.Settle();

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(project), "reason 58"));

        var embeddings = (await w.Removals(w.A)).Where(r => r.Row?.Kind == EntityKind.Embedding).ToList();
        Assert.Equal(4, embeddings.Count);
    }

    // ---- 120: G-7 ----------------------------------------------------------------------------------

    // Seed 77: B serves the space and publishes a generation of extractor 2; 91 days pass; A creates a project, the sites settle, B creates a page in it and A pulls part of
    // B's stream; then the reconciler runs at A. A waits for an origin's vectors only while the origin has been reached within the timeout and the grace period has not run:
    // the grace period of the revision has long run, and A has not caught up with B's heads, so nothing but the timeout can release it; the revision is queued.
    [RuleFact("G-7")]
    public async Task F120_the_reconciler_queues_the_revision_when_the_grace_period_has_long_run()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("cl100k", 200, 400, 20)))).Value;
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "embedder");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g43", "derived 43"))).Value;
        await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk three"), 2, 1);
        await w.Settle();
        await w.Elapse(TimeSpan.FromSeconds(7862400));
        var web = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "web", "web"));
        await w.Settle();
        var late = await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, web.Value, "Page g61", "late 61"));
        await w.PullInOrder(w.A, w.B, late.Changes[0], web.Changes[0]);

        var report = await w.RunJob(w.A, SiteJob.EmbeddingReconciler);

        Assert.Contains(new SourceInSpace(page.Revision, space), report.QueuedForLocalEmbedding);
    }

    // ---- 118: decision 52 (105) ----------------------------------------------------------------------

    // Seed 68: A is backed up; 91 days pass; B prunes; A is restored and refused by the pruned-history check; a forged copy of the project's creation is delivered to it.
    // The instance has adopted no incarnation and takes part in no exchange: nothing is delivered.
    [RuleFact("I-7")]
    public async Task F118_nothing_is_delivered_to_an_instance_that_has_adopted_no_incarnation_a_forged_delivery_included()
    {
        await using var w = await SpecWorld.TwoSites();
        var creation = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Changes[0];
        var backup = await w.TakeBackup(w.A);
        await w.Elapse(TimeSpan.FromSeconds(7862400));
        await w.Settle();
        await w.RunJob(w.B, SiteJob.ChangeLogPruning);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = true });
        AssertSetup(restored.Step == RestoreStep.PrunedHistory, "the restore to be refused by the pruned-history check");

        var report = await w.DeliverForged(restored.Instance, creation, new Forgery.OtherCoordinates());

        Assert.Empty(report.Delivered);
    }

    // ---- 119: decision 52 (104) -----------------------------------------------------------------------

    // Seed 74: A serves a space and publishes a generation of its own page; a local publication of embeddings of another text than the row holds, which D-4 would discard at
    // step 7 (the origin's publication is final), is refused as invalid, whatever the reason.
    [RuleFact("D-4")]
    public async Task F119_a_local_publication_of_embeddings_of_another_text_that_d4_would_discard_is_refused_as_invalid()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("cl100k", 200, 400, 20)))).Value;
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "embedder");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g31", "derived 31"))).Value;
        var generation = await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk two"), 1, 1);

        var write = new PublishEmbeddings(w.A, w.Jobs, page.Revision, page.Page, generation.Value.Generation, space) { EmbeddedOutputHash = GenerationOutput.Of(["another text 65"]), VectorSeed = 0 };

        (await w.Act(write)).AssertRefused(RefusalKind.Invalid);
    }

    // ---- 113: P-9 --------------------------------------------------------------------------------

    // Seed 47: B is set to rules 2 with minimum 2 and seeded from A; its exchange with A is refused for the rule version. What it records of the refused answer is the rule versions
    // and nothing else of what it reports: no applied watermark, head or incarnation of A's.
    [RuleFact("P-9")]
    public async Task F113_a_refused_exchange_records_the_rule_versions_and_nothing_else_the_peer_reports()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.SetBuild(w.B, Builds.Rules(2, 2));
        var seeded = await w.SeedFrom(await w.ExportSeed(w.A), w.B, stop: true);

        (await w.Pull(seeded.Instance, w.A)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        var peer = Assert.Single((await w.Replication(seeded.Instance)).Peers);
        Assert.Empty(peer.ReportedHeads);
        Assert.Empty(peer.AcknowledgedWatermarks);
    }

    // ---- 115: T-8 ----------------------------------------------------------------------------------

    // Seed 72: A is suspended an hour and writes; the clocks are aligned, which sets A's wall clock back an hour, and A receives B's change, which raises only the logical counter,
    // so A's alert names A. A is backed up and restored: at the load the name is the site written in the highest HLC the loaded rows hold, which is B's change, ahead of the wall clock.
    [RuleFact("T-8")]
    public async Task F115_at_a_load_the_alert_names_the_site_written_in_the_highest_hlc_the_loaded_rows_hold()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteB = (await w.Replication(w.B)).Site;
        await w.Clock(w.A, new ClockStep.Suspend(TimeSpan.FromSeconds(3600)));
        await w.ActAssertCommitted(new CreateEmbeddingSpace(w.A, w.Admin, SpaceSpec));
        await Converge(w);
        var backup = await w.TakeBackup(w.A);

        var restored = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;

        var alert = Assert.Single((await w.Report(restored)).AssertAlertActive(AlertKind.HlcAheadOfWallClock));
        Assert.Equal(siteB, alert.Origin);
    }

    /// <summary>The fuzzer's converge step as far as these histories need it: the wall clocks set to the earliest, the skew deferred accepted, the sites settled, at most three rounds.</summary>
    private static async Task Converge(SpecWorld w)
    {
        var a = (await w.Replication(w.A)).Clocks.WallClock;
        var b = (await w.Replication(w.B)).Clocks.WallClock;
        var earliest = a < b ? a : b;
        foreach (var (site, wall) in new[] { (w.A, a), (w.B, b) })
        {
            if (wall != earliest)
            {
                await w.Clock(site, new ClockStep.SetWallClock(earliest));
            }
        }

        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        for (var round = 0; round < 3; round++)
        {
            var acted = false;
            foreach (var site in new[] { w.A, w.B })
            {
                var alerts = (await w.Report(site)).Alerts.Where(x => x.IsActive && x.Kind == AlertKind.ClockSkewDeferred && x.Origin is not null);
                foreach (var origin in alerts.Select(x => x.Origin!.Value).Distinct().ToList())
                {
                    await w.Act(new AcceptSkew(site, w.Admin, origin == siteA ? w.A : w.B));
                    acted = true;
                }
            }

            await w.Settle();
            if (!acted)
            {
                break;
            }
        }
    }
}
