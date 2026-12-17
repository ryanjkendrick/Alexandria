using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the eleventh round of the fuzzer of P0-17 showed wrong, one test for each, through the contract only. The histories are the fuzzer's own (reduced), step for
// step where the contract can express them; the seed and the set (n round nine's generator, c this round's) are named at each test.
public sealed class FuzzRoundElevenModelTests
{
    private static readonly TimeSpan NinetyOneDays = TimeSpan.FromSeconds(7862400);

    // ---- n2: G-8 ------------------------------------------------------------------------------------

    // Seed n2: A publishes a generation of its own page; B adds a revision and, 91 days on, collects the generation's chunks; A derives the generation again with other text and the
    // sites settle, B unable to supply the chunks. A still holds the chunks under the recorded hash, so it has nothing to be supplied: no alert (decision 58).
    [RuleFact("G-8")]
    public async Task Fn2_no_alert_of_unsupplied_chunks_at_a_site_that_holds_the_recorded_chunks()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g24", "shape 24"))).Value;
        var generation = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk ex"))).Value;
        await w.Settle();
        await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page.Page, page.Revision, "at the other 31"));
        await w.Elapse(NinetyOneDays);
        await w.RunJob(w.B, SiteJob.ChunkCollection);
        var again = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk zed"))).Value;
        AssertSetup(!again.ChunksStored, "A's derivation of other text to store nothing");

        await w.Settle();

        await AssertChunksHeld(w, w.A, generation.Generation, generation.OutputHash);
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.NoChunksWithRecordedHash);
    }

    // ---- n134: K-4 ----------------------------------------------------------------------------------

    // Seed n134: A, on rules 2 with minimum 2, deregisters B; B's pull is refused as deregistered; A registers B again; the sites settle, and A's answers to B are refusals by rule
    // version. The alert stands for as long as the peer's last answer was the refusal as deregistered; a later answer of any other kind, a refusal included, ends it (decision 58).
    [RuleFact("K-4", "P-9")]
    public async Task Fn134_a_later_refusal_by_rule_version_ends_the_alert_of_a_refusal_as_deregistered()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.SetBuild(w.A, Builds.Rules(2, 2));
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedDeregistered);
        AssertSetup((await w.Report(w.B)).Alerts.Any(a => a.Kind == AlertKind.DeregisteredByPeer && a.IsActive), "the alert to stand after the refusal");
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));

        var settled = await w.Settle();

        AssertSetup(settled.Any(r => r.Puller == w.B && r.Result == ExchangeResult.RefusedRuleVersion), "B's pulls of A to be refused by rule version");
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
    }

    // ---- n111: G-5, G-7 -----------------------------------------------------------------------------

    // Seed n111: A serves a space; B publishes a generation of its page and the sites settle; B expunges the project; A's reconciler runs before the purge arrives; the sites settle.
    // A purged source has no row and is not embeddable: nothing of it is due for local embedding (decision 58).
    [RuleFact("G-5", "G-7", "X-5")]
    public async Task Fn111_nothing_of_a_purged_source_is_due_for_local_embedding()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        await w.Settle();
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings))).Value;
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "embedder");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g28", "shape 28"))).Value;
        await w.Settle();
        await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk three"), 2, 1);
        await w.Settle();
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(project), "reason 51"));
        var reconciled = await w.RunJob(w.A, SiteJob.EmbeddingReconciler);
        AssertSetup(reconciled.QueuedForLocalEmbedding.Contains(new SourceInSpace(page.Revision, space)), "A's reconciler to queue the revision before the purge arrives");

        await w.Settle();

        Assert.Empty((await w.Derived(w.A)).DueForLocalEmbedding);
    }

    // ---- n38: K-1, D-4 ------------------------------------------------------------------------------

    // Seed n38: B publishes a generation and A a set for it; each adds a revision; 91 days on, both collect the generation's chunks and expunge their new revisions, so the old one is
    // current again and A's set waits at B for the chunks; the sites settle and 91 days pass. B reports the row kept for the set, naming the origin of the set's change, A (decision 58).
    [RuleFact("K-1", "D-4")]
    public async Task Fn38_the_report_of_a_row_kept_for_an_embedding_set_names_the_origin_of_the_sets_change()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings))).Value;
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "embedder");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g52", "shape 52"))).Value;
        var generation = (await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks("chunk ex"))).Value;
        await w.Settle();
        var set = (await EmbedAssertCommitted(w, w.A, page.Revision, page.Page, generation.Generation, space, 2)).Changes[0];
        var atB = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page.Page, page.Revision, "at the origin 58"))).Value;
        var atA = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page.Page, page.Revision, "at the other 59"))).Value;
        await w.Elapse(NinetyOneDays);
        await w.RunJob(w.B, SiteJob.ChunkCollection);
        await w.RunJob(w.A, SiteJob.ChunkCollection);
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(atB), "reason 64"));
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(atA), "reason 65"));
        await w.Settle();
        AssertSetup((await w.Replication(w.B)).Buffer.Any(e => e.Change.Id == set.Id && e.Reason == BufferReason.AwaitingGeneration), "A's set to wait at B");

        await w.Elapse(NinetyOneDays);

        var alert = Assert.Single((await w.Report(w.B)).AssertAlertActive(AlertKind.RowKeptForEmbeddingSet));
        Assert.Equal(siteA, alert.Origin);
        Assert.Contains(alert.Changes, c => c.Id == set.Id);
    }

    // ---- n27: T-5, X-3 ------------------------------------------------------------------------------

    // Seed n27: A's wall clock jumps a day ahead while it runs, so its writes are refused (T-5); B creates a page and deletes it; 91 days pass and the sites settle. A purge is a
    // write: A's retention issues none while its clock guard refuses its writes.
    [RuleFact("T-5", "X-3")]
    public async Task Fn27_retention_issues_no_purge_while_the_clock_guard_refuses_writes()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        await w.Settle();
        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromDays(1)));
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g16", "shape 16"))).Value;
        await w.ActAssertCommitted(new Delete(w.B, w.Admin, page.Page));
        await w.Settle();
        await w.Elapse(NinetyOneDays);
        await w.Settle();
        AssertSetup((await w.Report(w.A)).Alerts.Any(a => a.Kind == AlertKind.ClockJumped && a.IsActive), "A's clock guard to refuse its writes");

        var retention = await w.RunJob(w.A, SiteJob.Retention);

        Assert.Empty(retention.PurgesIssued);
    }

    // ---- n126: G-6, the contract --------------------------------------------------------------------

    // Seed n126: B publishes and embeds a generation of its page; A publishes and embeds a higher one of the same revision; the sites settle; B's reconciler runs. The older
    // generation is no longer semantically active in the space, and the job removes its vectors (G-6, decision 53); its report names the vectors it removed, by source and space.
    [RuleFact("G-6")]
    public async Task Fn126_the_reconcilers_report_names_the_vectors_of_a_generation_no_longer_semantically_active()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings))).Value;
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "embedder");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g28", "shape 28"))).Value;
        await w.Settle();
        var older = (await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk two"))).Value;
        await EmbedAssertCommitted(w, w.B, page.Revision, page.Page, older.Generation, space);
        var newer = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk three"), 2, 1)).Value;
        await EmbedAssertCommitted(w, w.A, page.Revision, page.Page, newer.Generation, space, 1);
        await w.Settle();
        AssertSetup((await VectorsOf(w, w.B, space, older.OutputHash)).Count == 2, "B to hold the older generation's vectors");

        var reconciled = await w.RunJob(w.B, SiteJob.EmbeddingReconciler);

        Assert.Contains(new SourceInSpace(page.Revision, space), reconciled.VectorsRemoved);
        Assert.Empty(await VectorsOf(w, w.B, space, older.OutputHash));
    }

    // ---- I-5: what an exchange said before the site's row arrived (142) ------------------------------------

    // The fuzzer's history q11incarnation, made by reading: B writes a project, is backed up and restored beside, rejoining and open; A, which holds no row of B's site, pulls from B's
    // new instance through the project. What the exchange said of B's incarnations while B's row was not held is kept, and merged when the row arrives, not at the next exchange
    // (decision 58): A knows B's new incarnation as current and the first as retired, with its fence.
    [RuleFact("I-5", "K-1")]
    public async Task F142_what_an_exchange_said_of_incarnations_before_the_sites_row_arrived_is_merged_when_the_row_arrives()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteB = (await w.Replication(w.B)).Site;
        var first = (await w.CurrentStream(w.B)).Incarnation;
        var project = await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "p2", "ops"));
        var backup = await w.TakeBackup(w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = true });
        AssertSetup(restored.Step == RestoreStep.Open, "B's restored instance to open");
        var second = (await w.Replication(restored.Instance)).CurrentIncarnation;
        AssertSetup(!(await w.Registers(w.A)).SiteRows.ContainsKey(siteB), "A to hold no row of B's site yet");

        await w.PullInOrder(w.A, restored.Instance, project.Changes[0]);

        var incarnations = (await w.Replication(w.A)).Incarnations;
        Assert.Contains(incarnations, i => i.Site == siteB && i.Incarnation == second && i.IsCurrent);
        Assert.Contains(incarnations, i => i.Site == siteB && i.Incarnation == first && !i.IsCurrent && i.Fence is not null);
    }

    // ==== Ruled after both accounts (decision 58) ===================================================================

    // ---- n52: G-8 -----------------------------------------------------------------------------------

    // Seed n52, reduced to its last steps: A publishes a generation and the sites settle; each site derives it again with other text, both still holding the chunks under the
    // recorded hash; the sites settle. A site that holds the recorded chunks has nothing to be supplied, and asks nobody: no chunk set is obtained either way (decision 58).
    [RuleFact("G-8")]
    public async Task Fn52_a_site_that_holds_the_recorded_chunks_asks_nobody_for_them()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g68", "shape 68"))).Value;
        var generation = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk ex"))).Value;
        await w.Settle();
        await AssertChunksHeld(w, w.B, generation.Generation, generation.OutputHash);
        await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk zed"));
        await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks("chunk double"));

        var settled = await w.Settle();

        Assert.All(settled, report => Assert.Empty(report.ChunkSetsObtained));
    }

    // ---- n70, e132: K-2 ------------------------------------------------------------------------------

    // Seed n70: A runs 30 seconds, runs chunk collection, which finds nothing to do, and is backed up and restored. A job that runs to its end commits and stores the counter,
    // whatever it found (decision 58): the restored instance starts from it.
    [RuleFact("K-2")]
    public async Task Fn70_a_job_that_found_nothing_to_do_stores_the_running_time_counter()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Clock(w.A, new ClockStep.Elapse(TimeSpan.FromSeconds(30)));
        await w.RunJob(w.A, SiteJob.ChunkCollection);
        var stored = (await w.Replication(w.A)).Clocks.RunningTime;
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true });

        Assert.Equal(TimeSpan.Zero, (await w.Replication(restored.Instance)).Clocks.RunningTime - stored);
    }

    // Seed e132 (the unregistered world): a second passes and the sites settle, B's pull refused as not registered; B is backed up and restored beside. An exchange commits
    // each step that records anything, a refusal recorded included, and stores the counter (decision 58).
    [RuleFact("K-2")]
    public async Task Fe132_a_refusal_recorded_in_an_exchange_stores_the_running_time_counter()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        await w.Elapse(TimeSpan.FromSeconds(1));
        await w.Settle();
        var stored = (await w.Replication(w.B)).Clocks.RunningTime;
        var backup = await w.TakeBackup(w.B);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false, OpenDegradedIfUnreachable = true });

        Assert.Equal(TimeSpan.Zero, (await w.Replication(restored.Instance)).Clocks.RunningTime - stored);
    }

    // ---- n33: G-4, D-4 ------------------------------------------------------------------------------

    // Seed n33: A serves a space and B, the source's origin, publishes a generation; A publishes a set for it and the sites settle; B publishes its own set. By G-4 the origin's
    // vectors win, so B's set replaces the vectors it holds from A and is committed: the vectors are already held only where this set would replace nothing (decision 58).
    [RuleFact("G-4", "D-4")]
    public async Task Fn33_the_origins_local_set_over_a_received_one_is_committed()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteB = (await w.Replication(w.B)).Site;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings))).Value;
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "embedder");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g18", "shape 18"))).Value;
        var generation = (await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk three"), 2, 1)).Value;
        await w.Settle();
        await EmbedAssertCommitted(w, w.A, page.Revision, page.Page, generation.Generation, space, 3);
        await w.Settle();
        AssertSetup((await VectorsOf(w, w.B, space, generation.OutputHash)).Count == 2, "B to hold the vectors of the set A published");

        await EmbedAssertCommitted(w, w.B, page.Revision, page.Page, generation.Generation, space);

        Assert.All(await VectorsOf(w, w.B, space, generation.OutputHash), v => Assert.Equal(siteB, v.OriginSiteId));
    }

    // ---- e143: X-4, K-3 ------------------------------------------------------------------------------

    // Seed e143, made smaller: A is backed up; B writes a page with a second revision and the sites settle; A expunges the second revision and then the page, and the sites
    // settle; A is restored, rejoining. Its replay brings both purges in one batch. Each purge of a pulled batch is a transaction of its own (X-4), so the stub row the first
    // made was held until the second removed it, and its removal is recorded (decisions 55 and 58).
    [RuleFact("X-4", "K-3", "X-6")]
    public async Task Fe143_a_stub_row_made_and_removed_by_two_purges_of_one_batch_is_recorded()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g34", "purged 34"))).Value;
        var second = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page.Page, page.Revision, "second"))).Value;
        await w.Settle();
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(second), "reason 39"));
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page.Page), "reason 47"));
        await w.Settle();

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = true });
        await w.Settle();

        Assert.Contains(await w.Removals(restored.Instance), r => r.Row == second && r.Cause == RemovalKind.Purge && r.PurgedEntity == page.Page);
    }

    // ---- n119, n129: I-7, I-8 -----------------------------------------------------------------------

    // Seed n119: A is backed up before the sites settle; A is restored, rejoining, stopped before its replay; 91 days pass and B prunes; the restored instance handshakes with
    // B. The check is made at every handshake: the restore's step moves to pruned history then, not when the restore is next completed (decision 58).
    [RuleFact("I-7")]
    public async Task Fn119_a_restores_step_moves_to_pruned_history_at_the_handshake_that_shows_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var backup = await w.TakeBackup(w.A);
        await w.Settle();
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        await w.Elapse(NinetyOneDays);
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Count > 0, "B to prune");

        await w.Handshake(a2, w.B);

        Assert.Equal(RestoreStep.PrunedHistory, (await w.Replication(a2)).RestoreStep);
    }

    // Seed n129: A is restored, rejoining and stopped; that instance is backed up and restored again beside it, open; the sites settle, 91 days pass and B prunes. The first
    // restored instance's pull shows it both retired and in need of what B pruned. Pruned history is the step shown, since a seed also answers the retirement, which shows as
    // its own alert (decision 58).
    [RuleFact("I-7", "I-8")]
    public async Task Fn129_pruned_history_is_the_step_shown_where_the_instance_is_also_retired()
    {
        await using var w = await SpecWorld.TwoSites();
        var first = await w.TakeBackup(w.A);
        var a2 = (await w.Restore(new RestoreBackup(first) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        var second = await w.TakeBackup(a2);
        var a3 = (await w.Restore(new RestoreBackup(second) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
        (await w.Pull(a3, w.B)).AssertExchange(ExchangeResult.Completed); // I-10 (decision 98): the backup holds no row of B, so one exchange more before it opens.
        AssertSetup((await w.Act(new CompleteRestore(a3))).Step == RestoreStep.Open, "the second restore to open");
        await w.Settle();
        await w.Elapse(NinetyOneDays);
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Count > 0, "B to prune");

        await w.Pull(a2, w.B);
        var completed = await w.Act(new CompleteRestore(a2));

        Assert.Equal(RestoreStep.PrunedHistory, completed.Step);
        (await w.Report(a2)).AssertAlertActive(AlertKind.SelfFenced);
    }

    // ---- n87: T-5 -----------------------------------------------------------------------------------

    // Seed n87, made smaller: B reboots an hour later with no synchronised clock, so its time awaits corroboration; its wall clock is then put back within the bound of its
    // last HLC, and nothing is written. The alert is not latched: it stands while a write now would be refused for it, judged at every observation (decision 58).
    [RuleFact("T-5")]
    public async Task Fn87_the_alert_of_an_uncorroborated_time_ends_when_a_write_now_would_be_accepted()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Clock(w.B, new ClockStep.Reboot(TimeSpan.FromHours(1), false));
        AssertSetup((await w.Report(w.B)).Alerts.Any(a => a.Kind == AlertKind.ClockUncorroborated && a.IsActive), "the time at B to await corroboration");

        await w.Clock(w.B, new ClockStep.SetWallClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)));

        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.ClockUncorroborated);
    }

    // ---- e26: N-3, D-7 ------------------------------------------------------------------------------

    // Seed e26, made exact: B, the lower site, creates the setting of the active chunking configuration; a second later A creates its own. At A, the creation from B arrives:
    // its value loses to the higher HLC, but it moves the recorded origin to the creation that comes first (the lowest site), so it has changed the row and is applied (decision 58).
    [RuleFact("N-3", "D-7")]
    public async Task Fe26_a_settings_creation_that_moves_its_recorded_origin_is_applied()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("B");
        await w.Settle();
        var atB = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.B, w.Admin, Settings))).Value;
        var setAtB = (await w.ActAssertCommitted(new SetGlobalSetting(w.B, w.Admin, SettingKeys.ActiveChunkingConfigurationId, atB.Id.ToString()))).Changes[0];
        await w.Elapse(TimeSpan.FromSeconds(1));
        var atA = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings))).Value;
        await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, SettingKeys.ActiveChunkingConfigurationId, atA.Id.ToString()));

        var pulled = await w.Pull(w.A, w.B);

        pulled.Got(setAtB).AssertDisposition(ChangeDisposition.Applied, "the creation of the setting from B, at A");
        Assert.Equal(atA.Id.ToString(), (await w.Registers(w.A)).Settings[SettingKeys.ActiveChunkingConfigurationId].Value);
    }

    // ---- c42: K-1, K-4 ------------------------------------------------------------------------------

    // Seed c42, made smaller, in the unregistered world: A is backed up, then registers B; A is restored beside from the backup, so its current instance has not registered B.
    // The pull of the current instance by B is refused as not registered; the pull of the old instance completes. Only an answer credited to the current incarnation of the
    // peer clears the alert; the old instance says nothing of whether the current one has registered B (decision 58). K-4 (decision 91): a restore that rejoins registers
    // the peer it was pointed at when that peer answers, so B is out of reach while A is restored and A#2 opens degraded; B's pull of A#2 is refused; A#2 then pulls B,
    // registering it, and B learns from that pull that A#2 is A's current instance, as the seed's replay taught it.
    [RuleFact("K-1", "K-4")]
    public async Task Fc42_an_old_instances_answer_does_not_clear_the_alert_of_a_refusal_as_not_registered()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await w.Cut(w.A, w.B);
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
        await w.Heal(w.A, w.B);
        await w.Heal(a2, w.B);
        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.NotRegistered);
        AssertSetup((await w.Pull(a2, w.B)).Result == ExchangeResult.Completed, "B to answer A#2's pull");
        AssertSetup((await w.Report(w.B)).Alerts.Any(a => a.Kind == AlertKind.PeerNotRegistered && a.IsActive), "the alert to stand at B");

        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);

        (await w.Report(w.B)).AssertAlertActive(AlertKind.PeerNotRegistered);
    }

    // ---- c146: I-6, K-4 -----------------------------------------------------------------------------

    // Seed c146 (the unregistered world): the link between A and B is down; A, which holds no peer row, is backed up and restored, rejoining and stopped. A site that holds
    // no peer row asks the link its restore was given; with the link down that is a peer out of reach, and the mark is pending, showing nothing (decision 58; finding 66).
    [RuleFact("I-6", "K-4")]
    public async Task Fc146_a_restore_that_holds_no_peer_row_with_the_link_down_leaves_its_mark_pending()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        await w.Cut(w.A, w.B);
        var backup = await w.TakeBackup(w.A);

        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;

        Assert.Empty((await w.Replication(a2)).HighWaterMark);
    }

    // ---- c60, n107: the order of streams ---------------------------------------------------------------

    // Not reduced by the fuzzer: the sites settle and A is backed up; each site writes and the sites settle; A is restored, stopped before its replay, and its replay pulls
    // everything from B. A pull of everything takes the streams in ascending order of site identifier, then of incarnation identifier, as bytes (decision 58): with B the lower
    // site, the stream of B comes before the retired stream of A, and with A the lower, after it.
    [RuleTheory("I-7")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task Fc60_a_pull_of_everything_takes_the_streams_in_ascending_order_of_site(string lower)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier(lower);
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "a", "at A"));
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "b", "at B"));
        await w.Settle();
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;

        var delivered = (await w.Pull(a2, w.B)).Delivered.Select(d => d.Change.Coordinates.Origin).ToList();

        var firstA = delivered.IndexOf(siteA);
        var firstB = delivered.IndexOf(siteB);
        AssertSetup(firstA >= 0 && firstB >= 0, "the replay to bring the streams of both sites");
        Assert.Equal(lower == "B", firstB < firstA);
    }
}
