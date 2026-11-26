using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the fourth round of the fuzzer of P0-17 showed wrong or to be ruled, one test
// for each finding the contract can observe, through the contract only. Numbers are those of the
// round-four report. Rule tests: none is attached to a case.
public sealed class FuzzRoundFourModelTests
{
    // ---- 64: G-3 ---------------------------------------------------------------------------------

    // Two publications of one generation differ; the alert stands while that generation is the lexically
    // active one of its source, and a newer generation, which is the remedy (G-8), ends it.
    [RuleFact("G-3", "G-8")]
    public async Task F64_the_generation_alert_stands_while_the_contested_generation_is_lexically_active_and_a_newer_one_ends_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        await w.Settle();
        await PublishAssertCommitted(w, w.A, revision, page, configuration, Chunks("chunk one", "chunk two"));
        await PublishAssertCommitted(w, w.B, revision, page, configuration, Chunks("chunk one", "other two"));
        await w.Settle();
        (await w.Report(w.A)).AssertAlertActive(AlertKind.GenerationOutputDiffers);

        await PublishAssertCommitted(w, w.A, revision, page, configuration, Chunks("chunk one", "chunk two"), extractor: 2);
        await w.Settle();

        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.GenerationOutputDiffers);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.GenerationOutputDiffers);
    }

    // ---- 65: I-6, I-7 ------------------------------------------------------------------------------

    // An isolated restore merges its peer first whenever the peer can be reached: the old stream's fence
    // is the highest sequence known, the peer's head included. It captures no mark and replays nothing.
    [RuleFact("I-6", "I-7")]
    public async Task F65_an_isolated_restore_merges_its_peer_when_the_peer_can_be_reached_and_still_captures_no_mark()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var old = await w.CurrentStream(w.B);
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "one", "One"));
        var last = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "two", "Two"))).Last();
        await w.Settle();

        var restored = await w.Restore(new RestoreBackup(backup));

        var atB2 = await w.Replication(restored.Instance);
        Assert.Equal(last.Coordinates.Sequence, atB2.IncarnationOf(old.Incarnation)!.Fence);
        Assert.Empty(atB2.HighWaterMark);
    }

    // ---- 66: I-6 ---------------------------------------------------------------------------------

    [RuleFact("I-6", "I-7")]
    public async Task F66_while_a_restores_mark_is_pending_because_its_peer_was_out_of_reach_the_high_water_mark_shows_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.Cut(w.A, w.B);
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });

        AssertSetup(restored.Step == RestoreStep.Adopted, "the restore to stop before its replay");
        Assert.Empty((await w.Replication(restored.Instance)).HighWaterMark);
    }

    // ---- 68: G-6 ---------------------------------------------------------------------------------

    [RuleFact("G-6")]
    public async Task F68_publishing_embeddings_into_a_space_the_site_does_not_serve_is_refused_as_invalid()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var g = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"));
        await w.Settle();
        await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("first", "second"));

        (await w.Act(new PublishEmbeddings(w.B, w.Jobs, d.Revision, d.Page, g.Value.Generation, d.Space))).AssertRefused(RefusalKind.Invalid);

        await w.ActAssertCommitted(new PublishEmbeddings(w.A, w.Jobs, d.Revision, d.Page, g.Value.Generation, d.Space));
    }

    // ---- 69: I-7 ---------------------------------------------------------------------------------

    // `replication enable` refused for pruned history changes nothing: the instance stays opened isolated,
    // and the alert says why.
    [RuleFact("I-7", "I-6")]
    public async Task F69_a_refused_replication_enable_leaves_the_instance_opened_isolated_with_the_alert()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"));
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Settle();
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        var restored = await w.Restore(new RestoreBackup(backup));
        AssertSetup(restored.Step == RestoreStep.OpenIsolated, "the isolated restore to open");

        var enabled = await w.Act(new EnableReplication(restored.Instance));

        Assert.Equal(RestoreStep.PrunedHistory, enabled.Step);
        Assert.Equal(SiteMode.OpenIsolated, (await w.Replication(restored.Instance)).Mode);
        (await w.Report(restored.Instance)).AssertAlertActive(AlertKind.PrunedHistory);
    }

    // ---- 71: K-4 ---------------------------------------------------------------------------------

    [RuleFact("K-4", "P-9")]
    public async Task F71_a_deregistered_site_is_not_a_peer_for_the_projections_may_differ_figure_either()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.SetBuild(w.A, Builds.Rules(2, 2));
        Assert.True((await w.Report(w.A)).ProjectionsMayDiffer, "setup: B reports rules 1");

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));

        Assert.False((await w.Report(w.A)).ProjectionsMayDiffer);
    }

    // ---- 73: I-6 ---------------------------------------------------------------------------------

    // A restore with a rejoin whose peer cannot be reached does not open without the operator's
    // acknowledgement given when the restore started, whatever its backup recorded of the peer.
    [RuleFact("I-6")]
    public async Task F73_a_rejoining_restore_whose_peer_cannot_be_reached_does_not_open_without_the_operators_acknowledgement()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        var completed = await w.Act(new CompleteRestore(restored.Instance));

        Assert.Equal(RestoreStep.Replaying, completed.Step);
    }

    // ---- 75: X-4 ---------------------------------------------------------------------------------

    // An expunge of a project purges the pages it holds, then the documents, each kind in ascending
    // order of identifier, then the project.
    [RuleFact("X-4", "X-7")]
    public async Task F75_an_expunge_of_a_project_purges_its_pages_then_its_documents_each_in_ascending_order_of_identifier_then_the_project()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "P"))).Value;
        await w.Settle();
        var pages = new List<EntityRef>();
        var documents = new List<EntityRef>();
        for (var i = 0; i < 3; i++)
        {
            pages.Add((await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, $"B{i}", "text"))).Value.Page);
            pages.Add((await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, $"A{i}", "text"))).Value.Page);
            documents.Add((await w.ActAssertCommitted(new CreateDocument(w.B, w.Admin, project, $"D{i}", "d.txt", "text"))).Value.Document);
            documents.Add((await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, $"E{i}", "e.txt", "text"))).Value.Document);
        }

        await w.Settle();
        var purged = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(project), "removed"))).Value.Purged;

        Assert.Equal([.. pages.OrderBy(p => p.Id), .. documents.OrderBy(d => d.Id), project], purged);
    }

    // ---- 76: K-1 ---------------------------------------------------------------------------------

    // A forged row stored beyond what the peer holds of the stream is not acknowledged, and is kept.
    [RuleFact("K-1")]
    public async Task F76_a_forged_row_beyond_what_the_peer_holds_of_the_stream_is_not_acknowledged_and_is_not_pruned()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "P"))).Last();
        await w.Settle();
        var forged = Assert.Single((await w.DeliverForged(w.A, project, new Forgery.OtherCoordinates())).Delivered).Change;
        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, "the restore to open");
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Settle();

        var pruned = (await w.RunJob(restored.Instance, SiteJob.ChangeLogPruning)).ChangesPruned;

        Assert.DoesNotContain(pruned, c => c.Id == forged.Id);
        Assert.NotNull(await w.StoredChange(restored.Instance, forged));
    }

    // ---- 77: I-6 ---------------------------------------------------------------------------------

    // A rejoining restore made from the backup of an instance that was opened isolated replays and
    // opens; it is not opened isolated because its backup was.
    [RuleFact("I-6")]
    public async Task F77_a_rejoining_restore_from_the_backup_of_an_isolated_instance_replays_and_opens()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var first = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)));
        AssertSetup(first.Step == RestoreStep.OpenIsolated, "the isolated restore to open");
        var backup = await w.TakeBackup(first.Instance);

        var second = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        var completed = await w.CompleteAssertOpen(second.Instance, w.A);

        Assert.Equal(RestoreStep.Open, completed.Step);
        Assert.Equal(SiteMode.Open, (await w.Replication(second.Instance)).Mode);
    }

    // ---- 78: the build, and the incarnation call ------------------------------------------------------

    // A build is set for a site; an instance restored for the site runs the build last set for it.
    [RuleFact("P-9", "D-9")]
    public async Task F78_an_instance_restored_for_a_site_runs_the_build_last_set_for_it()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.SetBuild(w.A, Builds.Rules(2, 1));

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });

        Assert.Equal(new RuleVersion(2), (await w.Replication(restored.Instance)).Rules.Current);
    }

    // A site learns another site's incarnations only once it holds that site's row, at an adoption too.
    [RuleFact("I-9", "I-6")]
    public async Task F78_the_incarnation_call_of_a_restore_teaches_nothing_about_a_site_whose_row_the_loaded_rows_do_not_hold()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteB = (await w.Replication(w.B)).Site;
        var incarnationB = (await w.CurrentStream(w.B)).Incarnation;
        AssertSetup(!(await w.Registers(w.A)).SiteRows.ContainsKey(siteB), "A to hold no row of B's site");
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });

        Assert.Null((await w.Replication(restored.Instance)).IncarnationOf(incarnationB));
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the world did not reach the state the test arranged.");
}
