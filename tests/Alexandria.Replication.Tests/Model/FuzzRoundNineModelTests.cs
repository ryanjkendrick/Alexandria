using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the ninth round of the fuzzer of P0-17 showed wrong, one test for each, through the contract only. The histories are the fuzzer's own (reduced), step for step
// where the contract can express them; the seed is named at each test, and a test that is not the fuzzer's says so.
public sealed class FuzzRoundNineModelTests
{
    private static readonly TimeSpan NinetyOneDays = TimeSpan.FromSeconds(7862400);

    // ---- 125: G-3 -----------------------------------------------------------------------------------

    // Seed 40: B and A publish one generation with different text; 91 days pass and A prunes its change rows. The alert that the two publications differ stands while the generation is the
    // lexically active one of its source: it is read from what the site holds, not from the log.
    [RuleFact("G-3")]
    public async Task F125_the_alert_of_differing_publications_stands_after_the_change_rows_are_pruned()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("cl100k", 200, 400, 20)))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g14", "shape 14"))).Value;
        await w.Settle();
        await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk two"), 1, 1);
        await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk one", "other two"), 1, 1);
        await w.Elapse(NinetyOneDays);
        await w.Settle();
        AssertSetup((await w.Report(w.A)).Alerts.Any(a => a.Kind == AlertKind.GenerationOutputDiffers && a.IsActive), "the alert to stand before pruning");

        var pruned = await w.RunJob(w.A, SiteJob.ChangeLogPruning);

        AssertSetup(pruned.ChangesPruned.Count > 0, "A to prune change rows");
        Assert.Equal(page.Revision, Assert.Single(Assert.Single((await w.Report(w.A)).AssertAlertActive(AlertKind.GenerationOutputDiffers)).Subjects));
    }

    // ---- 126: the order of judgement (D-7) ----------------------------------------------------------------

    // Seed 16: A is on a build that cannot read the operation of a revision; B writes a revision. A buffers it as unknown at step 3, before dependencies at step 4: it lists no missing dependency.
    [RuleFact("D-7", "D-9")]
    public async Task F126_a_change_buffered_as_unknown_lists_no_missing_dependency()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        await w.SetBuild(w.A, Builds.Unknown(EntityKind.PageRevision, OperationKind.AddRevision));
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g16", "before 16"))).Value;
        await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page.Page, page.Revision, "stale 18"));

        await w.Pull(w.A, w.B);

        var unknown = (await w.Replication(w.A)).Buffer.Where(e => e.Reason == BufferReason.UnknownOperation).ToList();
        AssertSetup(unknown.Count > 0, "A to buffer a change as unknown");
        Assert.All(unknown, e => Assert.Empty(e.MissingDependencies));
    }

    // ---- 127: SecondWrite ---------------------------------------------------------------------------

    // Seed 5: a message is created at B in a conversation that A then expunges, before B hears of it: B holds its creation as a stub. A forged second write of it is an operation that is not a creation:
    // a Message.Update, the stub included.
    [RuleFact("R-5")]
    public async Task F127_a_second_write_forged_from_a_stub_is_an_update_and_not_a_creation()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g5", "before 5"))).Value;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.B, w.Admin, ConversationKind.Documents))).Value;
        await w.Settle();
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(conversation), "reason 76"));
        var message = await w.ActAssertCommitted(new AddMessage(w.B, w.Admin, conversation, MessageRole.Assistant, "message 80")
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(page.Revision, page.Page)]),
        });
        await w.Settle();

        var forged = Assert.Single((await w.DeliverForged(w.B, message.Changes[0], new Forgery.SecondWrite())).Delivered);

        Assert.Equal(new ChangeType(EntityKind.Message, OperationKind.Update), forged.Type);
    }

    // Seed 44: B is on a build that cannot read a revision's operation; A is backed up, writes a page, and is restored beside its running instance, rejoining; 91 days pass; the sites settle and A prunes. A's
    // own retired stream is replayed by A from its peer, so the hold until the peer's cursor reaches the fence does not apply to it: A prunes the rows the peer's current incarnation reports applied, once
    // aged. The peer's cursor stops one short of the fence (at the revision it buffered as unknown); rows 1 to 8 are aged, and rows 9 and 10 were received only after the 91 days: they are not.
    [RuleFact("K-1")]
    public async Task F128_a_site_prunes_its_own_retired_stream_up_to_what_the_peers_current_incarnation_reports_applied()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        var first = (await w.CurrentStream(w.A)).Incarnation;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.PageRevision, OperationKind.AddRevision));
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g19", "after the backup 19"));
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false })).Instance;
        await w.Pull(a2, w.B);
        await w.Act(new CompleteRestore(a2));
        await w.Elapse(NinetyOneDays);
        await w.Settle();

        var pruned = await w.RunJob(a2, SiteJob.ChangeLogPruning);

        var rows = pruned.ChangesPruned.Where(c => c.Coordinates.Origin == siteA && c.Coordinates.Incarnation == first).Select(c => c.Coordinates.Sequence.Value).OrderBy(n => n).ToList();
        Assert.Equal(Enumerable.Range(1, 8).Select(n => (long)n), rows);
    }

    // ---- 129: G-6, G-5 -------------------------------------------------------------------------------

    // Seed 46: A publishes and embeds a generation of a revision; A adds a revision, so the first is no longer current; 91 days pass. The generation is not lexically active (its source is not current)
    // and not semantically active in the space (its source is not embeddable there, G-5), whether or not the reconciler has removed its vectors: its chunks go with collection.
    [RuleFact("G-6", "G-5")]
    public async Task F129_chunk_collection_collects_the_generation_of_a_source_that_stopped_being_current_though_its_vectors_are_held()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "embedder");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g72", "shape 72"))).Value;
        await w.Settle();
        var generation = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk two"), 1, 1)).Value;
        await EmbedAssertCommitted(w, w.A, page.Revision, page.Page, generation.Generation, space, 2);
        await w.Settle();
        await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page.Page, page.Revision, "edit 101"));
        await w.Elapse(NinetyOneDays);

        var collected = await w.RunJob(w.A, SiteJob.ChunkCollection);

        Assert.Contains(generation.Generation, collected.GenerationsCollected);
    }

    // ---- 130: K-2 -----------------------------------------------------------------------------------

    // Seed 21: B's clock is three hours ahead; A creates a page; B deletes it; A defers the delete for skew. After 91 days it is applied (the clock has caught up): a record that waited in the buffer is
    // stored when it is applied, so at A no time has passed on either clock since it stored the record, and retention purges nothing.
    [RuleFact("K-2", "X-3")]
    public async Task F130_a_delete_that_waited_in_the_buffer_is_aged_from_its_application()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Clock(w.B, new ClockStep.Elapse(TimeSpan.FromSeconds(10800)));
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g7", "purged 7"))).Value;
        await w.Settle();
        var delete = await w.ActAssertCommitted(new Delete(w.B, w.Admin, page.Page));
        await w.Settle();
        AssertSetup(await w.Disposition(w.A, delete.Changes[0]) is null, "A to hold B's delete deferred for skew");
        await w.Elapse(NinetyOneDays);
        await w.Settle();
        AssertSetup(await w.Disposition(w.A, delete.Changes[0]) is not null, "the delete to be applied after the 91 days");

        var retention = await w.RunJob(w.A, SiteJob.Retention);

        Assert.Empty(retention.PurgesIssued);
    }

    // ---- 124: X-6, K-3 ------------------------------------------------------------------------------

    // Seed 36: the page's second revision is expunged at A, B expunges the project, B has pruned and A, restored from an old backup, is refused and seeded from B. The seed carries rows: the stub row of
    // the revision was removed at B before the seed was taken, and never reaches the seeded site, which records no removal for it.
    [RuleFact("X-6", "K-3")]
    public async Task F124_a_row_a_purge_removed_at_the_exporter_before_the_seed_is_no_removal_at_the_seeded_site()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var backup = await w.TakeBackup(w.A);
        await w.Elapse(NinetyOneDays);
        await w.Settle();
        await w.RunJob(w.B, SiteJob.ChangeLogPruning);
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g50", "purged 50"))).Value;
        var second = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page.Page, page.Revision, "second"))).Value;
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(second), "reason 55"));
        await w.Settle();
        var refused = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true });
        AssertSetup(refused.Step == RestoreStep.PrunedHistory, "the restore to be refused by the pruned-history check");
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(project), "reason 62"));
        AssertSetup((await w.Removals(w.B)).Any(r => r.Row is { } row && row.Kind == EntityKind.PageRevision), "B to record the removal of the stub row");

        var seeded = (await w.SeedFrom(await w.ExportSeed(w.B), w.A)).Instance;
        await w.Settle();

        Assert.DoesNotContain(await w.Removals(seeded), r => r.Row is { } row && row.Kind == EntityKind.PageRevision);
    }

    // ---- 131: I-6, I-7 ------------------------------------------------------------------------------

    // Seed 63: A is restored twice from one backup, the second time with its peer out of reach. When the peer answers, the marks are what its answer said, whether or not the same answer retires the
    // instance's incarnation (it ends retired and replaying, in both implementations).
    [RuleFact("I-6", "I-7")]
    public async Task F131_a_mark_pending_because_the_peer_was_out_of_reach_shows_what_the_answer_said_though_the_answer_retires_the_incarnation()
    {
        await using var w = await SpecWorld.TwoSites();
        var backup = await w.TakeBackup(w.A);
        var project = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "web", "web"));
        await w.Settle();
        var page = await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project.Value, "Page g17", "late 17"));
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        await w.Pull(a2, w.B, new PullSelection.InOrder(new ValueList<ChangeRef>([page.Changes[0], project.Changes[0]])), p => p with { StopAfterApplying = 1 });
        await w.Cut(w.B, a2);
        var a3 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = true })).Instance;
        await w.Heal(w.B, a3);

        await w.Pull(a3, w.B);
        var completed = await w.Act(new CompleteRestore(a3));

        Assert.Equal(RestoreStep.Replaying, completed.Step);
        Assert.NotEmpty((await w.Replication(a3)).HighWaterMark);
    }

    // ---- 133: G-6 -----------------------------------------------------------------------------------

    // Seed 107: A holds the chunks and the vectors of a generation of a page of a project B has deleted. A seed carries every chunk and every vector its exporter holds, whatever the state of their sources:
    // B, restored and seeded from A, holds them, and decides by its own predicate what it keeps.
    [RuleFact("G-6")]
    public async Task F133_a_seed_carries_every_chunk_and_vector_its_exporter_holds_whatever_the_state_of_their_sources()
    {
        await using var w = await SpecWorld.TwoSites();
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("cl100k", 200, 400, 20)))).Value;
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "embedder");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "OPS", "OPS"))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g32", "shape 32"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        var generation = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk two"), 1, 1)).Value;
        await EmbedAssertCommitted(w, w.A, page.Revision, page.Page, generation.Generation, space, 3);
        await w.ActAssertCommitted(new Delete(w.B, w.Admin, project));
        await w.Heal(w.A, w.B);
        await w.Settle();
        AssertSetup((await w.Derived(w.A)).Generations[generation.Generation.Id].ChunksPresent, "A to hold the chunks of the generation of a deleted source");

        var seeded = (await w.SeedFrom(await w.ExportSeed(w.A), w.B)).Instance;

        await AssertChunksHeld(w, seeded, generation.Generation, generation.OutputHash);
        Assert.Equal(2, (await VectorsOf(w, seeded, space, generation.OutputHash)).Count);
    }

    // ---- 135: D-10, X-7 -----------------------------------------------------------------------------

    // Not reduced by the fuzzer: this history is mine, built from the contract's text for the alert. A writes a message citing a page as a prompt source and expunges the page; B pulls the message's creation,
    // which A serves redacted, and not the purge; a day passes. The alert of a redaction no expunge accounts for names the origin of the message's creation.
    [RuleFact("D-10", "X-7")]
    public async Task F135_the_alert_of_a_redaction_no_expunge_accounts_for_names_the_origin_of_the_messages_creation()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "cited"))).Value;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        var message = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "message")
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(page.Revision, page.Page)]),
        });
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page.Page), "reason"));
        await w.PullInOrder(w.B, w.A, message.Changes[0]);
        await w.Elapse(TimeSpan.FromDays(2));

        var alert = Assert.Single((await w.Report(w.B)).AssertAlertActive(AlertKind.RedactionWithoutExpunge));

        Assert.Equal(siteA, alert.Origin);
    }
}
