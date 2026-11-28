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
}
