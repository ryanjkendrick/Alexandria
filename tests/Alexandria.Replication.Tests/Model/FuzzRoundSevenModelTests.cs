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

    // ---- 117, the reconciler's removals: K-3, decision 53 --------------------------------------------

    // g1 and g2 of one source are published and embedded at a site that serves the space; the reconciler removes the vectors of g1, which is no longer semantically active,
    // and records the removal of each as a removal of derived rows.
    [RuleFact("K-3", "G-6")]
    public async Task F117_the_reconciler_records_the_removal_of_the_vectors_of_a_generation_that_is_no_longer_semantically_active()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("old first", "old second"), extractor: 1)).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g1.Generation, d.Space);
        var g2 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("new first", "new second"), extractor: 2)).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g2.Generation, d.Space);
        var oldVectors = (await VectorsOf(w, w.A, d.Space, g1.OutputHash)).Select(v => v.Chunk).ToList();
        AssertSetup(oldVectors.Count == 2, "A to hold g1's two vectors until a job runs");

        await w.RunJob(w.A, SiteJob.EmbeddingReconciler);

        Assert.Empty(await VectorsOf(w, w.A, d.Space, g1.OutputHash));
        var removals = (await w.Removals(w.A)).Where(r => r.Cause == RemovalKind.DerivedRows && r.Row is { } row && row.Kind == EntityKind.Embedding).Select(r => r.Row!.Value.Id).ToList();
        Assert.Equal(oldVectors.OrderBy(i => i), removals.OrderBy(i => i));
    }

    // ---- 113, the other direction: P-9 --------------------------------------------------------------

    // Seed 47: B is on rules 2 with minimum 2 and seeded from A, whose rules are 1. A pulls from B and B refuses the request for the rule version. B keeps A's rule versions, so that
    // the alert stands and names A, and nothing else of the request: no acknowledgement and no heads.
    [RuleFact("P-9")]
    public async Task F113_a_responder_that_refuses_a_request_for_the_rule_version_keeps_only_the_callers_rule_versions()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        await w.Settle();
        await w.SetBuild(w.B, Builds.Rules(2, 2));
        var seeded = (await w.SeedFrom(await w.ExportSeed(w.A), w.B)).Instance;

        (await w.Pull(w.A, seeded)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        var peer = Assert.Single((await w.Replication(seeded)).Peers);
        Assert.Empty(peer.AcknowledgedWatermarks);
        Assert.Empty(peer.ReportedHeads);
        Assert.Equal(RuleVersion.One, peer.ReportedRules!.Value.Current);
        Assert.Equal(siteA, Assert.Single((await w.Report(seeded)).AssertAlertActive(AlertKind.PeerBelowMinimumRuleVersion)).Origin);
    }

    // The same, where the responder already holds an acknowledgement from an earlier accepted request: the refused request, which would carry a later one, replaces nothing.
    [RuleFact("P-9")]
    public async Task F113_a_refused_request_replaces_no_acknowledgement_the_responder_holds()
    {
        await using var w = await SpecWorld.TwoSites();
        var streamB = await w.CurrentStream(w.B);
        var project = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ops", "ops"))).Value;
        await w.Pull(w.A, w.B);
        await w.Pull(w.A, w.B);
        var held = (await w.Replication(w.B)).Peers.Single().AcknowledgedWatermarks[streamB];
        var page = await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page", "text"));
        await w.Pull(w.A, w.B);
        AssertSetup(held < page.Changes[^1].Coordinates.Sequence, "the held acknowledgement to be below what A has applied now");
        await w.SetBuild(w.B, Builds.Rules(2, 2));

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        Assert.Equal(held, (await w.Replication(w.B)).Peers.Single().AcknowledgedWatermarks[streamB]);
    }

    // ---- 114, keeping: G-6, decision 44 ---------------------------------------------------------------

    // A seeded site not yet told what it serves keeps the chunks and vectors its seed carried through the reconciler and chunk collection past the minimum age, and reports no generation
    // semantically active; once told that it serves the space, the generation is semantically active there.
    [RuleFact("G-6")]
    public async Task F114_a_seeded_site_not_told_what_it_serves_keeps_what_its_seed_carried_and_selects_nothing_until_told()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("chunk one", "chunk two"))).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g.Generation, d.Space);
        var key = new SourceInSpace(d.Revision, d.Space);
        var seeded = (await w.SeedFrom(await w.ExportSeed(w.A), w.B)).Instance;
        AssertSetup((await VectorsOf(w, seeded, d.Space, g.OutputHash)).Count == 2, "the seeded site to hold the seed's two vectors");

        await w.Elapse(TimeSpan.FromSeconds(7862400));
        await w.RunJob(seeded, SiteJob.EmbeddingReconciler);
        await w.RunJob(seeded, SiteJob.ChunkCollection);

        await AssertChunksHeld(w, seeded, g.Generation, g.OutputHash);
        Assert.Equal(2, (await VectorsOf(w, seeded, d.Space, g.OutputHash)).Count);
        Assert.Empty((await w.Derived(seeded)).SemanticallyActive);

        await w.ActAssertCommitted(new SetEmbeddingRole(seeded, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Active));

        Assert.Equal(g.Generation, (await w.Derived(seeded)).SemanticallyActive[key]);
    }
}
