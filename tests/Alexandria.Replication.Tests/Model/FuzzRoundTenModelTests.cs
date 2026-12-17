using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the tenth round of the fuzzer of P0-17 showed wrong, one test for each, through the contract only. The histories are the fuzzer's own (reduced), step for step
// where the contract can express them; the seed is named at each test.
public sealed class FuzzRoundTenModelTests
{
    private static readonly TimeSpan NinetyOneDays = TimeSpan.FromSeconds(7862400);
    private static readonly TimeSpan PastTheBound = TimeSpan.FromHours(25);

    // ---- 134: G-8 -----------------------------------------------------------------------------------

    // Seed 2: A publishes a generation and B a set for it; each site adds a revision; 91 days pass and both collect the generation's chunks; A expunges its new revision, so the old one is current
    // again, and pulls B's set. The set waits at A for the chunks and B, asked, cannot supply them; but A has not derived the generation again, so nothing differs, and the alert that no site can
    // supply chunks with the recorded hash is not raised: that no site holds them is not enough (decision 56).
    [RuleFact("G-8")]
    public async Task F134_no_alert_of_unsupplied_chunks_without_a_derivation_here_that_gave_another_hash()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "embedder");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g24", "shape 24"))).Value;
        var generation = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk ex"))).Value;
        await w.Settle();
        var set = (await EmbedAssertCommitted(w, w.B, page.Revision, page.Page, generation.Generation, space)).Changes[0];
        var atA = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page.Page, page.Revision, "at the origin 30"))).Value;
        await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page.Page, page.Revision, "at the other 31"));
        await w.Elapse(NinetyOneDays);
        await w.RunJob(w.A, SiteJob.ChunkCollection);
        await w.RunJob(w.B, SiteJob.ChunkCollection);
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(atA), "reason 36"));

        await w.Pull(w.A, w.B, new PullSelection.Through(set));

        AssertSetup((await w.Replication(w.A)).Buffer.Any(e => e.Change.Id == set.Id && e.Reason == BufferReason.AwaitingGeneration), "B's set to wait at A for the generation's chunks");
        await AssertChunksNotHeld(w, w.B, generation.Generation, "setup: B collected the chunks too");
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.NoChunksWithRecordedHash);
    }

    // ---- 136: D-10 ----------------------------------------------------------------------------------

    // Seed 66: a page at B; A on a build that cannot read a page's purge; B expunges the page; the sites settle. A holds the page's creation and its revision as stubs and buffers the purge as
    // unknown. No time has passed, so nothing is yet owed about the stubs: the alert of the buffered purge names the purge alone. Once the bound has passed the stubs join it, as they would start
    // their own alert (decision 56).
    [RuleFact("D-10", "D-9")]
    public async Task F136_a_stub_joins_the_alert_of_a_buffered_purge_only_once_the_bound_has_passed()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        await w.Settle();
        var page = await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g20", "shape 20"));
        await w.SetBuild(w.A, Builds.Unknown(EntityKind.Page, OperationKind.Purge));
        var purge = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page.Value.Page), "reason 23"))).Changes[0];

        await w.Settle();

        AssertSetup((await w.Replication(w.A)).Buffer.Any(e => e.Change.Id == purge.Id && e.Reason == BufferReason.UnknownOperation), "the purge to wait at A as unknown");
        var stubs = page.Changes.Select(c => c.Id).ToHashSet();
        var early = Assert.Single((await w.Report(w.A)).AssertAlertActive(AlertKind.BufferedUnknown));
        Assert.Equal(purge.Id, Assert.Single(early.Changes).Id);

        await w.Elapse(PastTheBound);

        var late = Assert.Single((await w.Report(w.A)).AssertAlertActive(AlertKind.BufferedUnknown));
        Assert.Contains(late.Changes, c => c.Id == purge.Id);
        Assert.All(stubs, id => Assert.Contains(late.Changes, c => c.Id == id));
    }

    // ---- 140: D-4, the contract ------------------------------------------------------------------------

    // Seed 126: a page at B; A publishes a generation of its revision (A is not the origin); B pulls it. A local set at B carrying another text's hash would write no vector: step 6 applies only a
    // set of the row's hash, and B holds chunks only under it. It is refused as invalid, whoever published the row.
    [RuleFact("D-4", "G-8")]
    public async Task F140_a_local_set_carrying_another_texts_hash_is_refused_as_invalid_though_the_row_is_not_the_origins()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings))).Value;
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "embedder");
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g28", "shape 28"))).Value;
        await w.Settle();
        var generation = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk three"), 2, 1)).Value;
        await w.Pull(w.B, w.A);
        await AssertChunksHeld(w, w.B, generation.Generation, generation.OutputHash);

        var write = new PublishEmbeddings(w.B, w.Jobs, page.Revision, page.Page, generation.Generation, space) { EmbeddedOutputHash = GenerationOutput.Of(["another text 40"]), VectorSeed = 2 };

        (await w.Act(write)).AssertRefused(RefusalKind.Invalid);
        Assert.DoesNotContain((await w.Derived(w.B)).Embeddings.Values, e => e.Space == space);
    }

    // ---- 143: the contract ------------------------------------------------------------------------------

    // Seed 4: A publishes a generation of its own page, then derives the same generation again with another text. Nothing is published or stored; the outcome carries the hash of the text this
    // call derived, which is the hash any publication of that text gives, so the caller can see that it differs from the row's (decision 56).
    [RuleFact("G-8")]
    public async Task F143_a_derivation_with_another_text_returns_the_hash_of_the_text_it_derived()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g29", "shape 29"))).Value;
        var first = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk ex"))).Value;

        var again = await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk zed"));

        Assert.Empty(again.Changes);
        Assert.False(again.Value.ChunksStored);
        Assert.Equal(first.Generation, again.Value.Generation);
        Assert.NotEqual(first.OutputHash, again.Value.OutputHash);
        var other = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk zed"), 2, 1)).Value;
        AssertSetup(other.Generation != first.Generation, "the second tool chain to give another generation");
        Assert.Equal(other.OutputHash, again.Value.OutputHash);
    }

    // ---- 144: D-10, K-2 ---------------------------------------------------------------------------------

    // Seed 16 (its clock step taken as an elapse at B): B's clock runs 61 seconds ahead; B writes a message drawing on a page and expunges the page; A pulls the message's creation, which waits at A in the skew buffer; 31 days pass and A writes a page. A
    // message waiting in the buffer is not held: it has not been applied, and it is reported as deferred for skew. The bound of the redaction's alert runs from when the message was applied
    // (decision 56), so A raises no alert of a redaction no expunge accounts for.
    [RuleFact("D-10", "K-2", "T-4")]
    public async Task F144_a_message_waiting_in_the_skew_buffer_raises_no_alert_of_a_redaction()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        await w.Settle();
        await w.Clock(w.B, new ClockStep.Elapse(TimeSpan.FromSeconds(61))); // the fuzzer's history moves B's wall clock 61 seconds ahead; here B's clocks run on together, so that B may write.
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g83", "shape 83"))).Value;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.B, w.Admin, ConversationKind.General))).Value;
        var message = await w.ActAssertCommitted(new AddMessage(w.B, w.Admin, conversation, MessageRole.User, "draws 86")
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(page.Revision, page.Page)]),
        });
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page.Page), "reason 87"));
        await w.PullInOrder(w.A, w.B, message.Changes[0]);
        AssertSetup((await w.Replication(w.A)).Buffer.Any(e => e.Change.Id == message.Changes[0].Id && e.Reason == BufferReason.ClockSkew), "the message's creation to wait at A for skew");

        await w.Elapse(TimeSpan.FromSeconds(2678400));

        await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g91", "shape 91"));

        var report = await w.Report(w.A);
        report.AssertNoActiveAlert(AlertKind.RedactionWithoutExpunge);
        report.AssertAlertActive(AlertKind.ClockSkewDeferred);
    }

    // ---- 138: I-5, K-1 ----------------------------------------------------------------------------------

    // The fuzzer's unregistered world (A never registers B; B has A registered): A writes and pulls from B, naming only changes of its own, so nothing of B's arrives. A merges what
    // an exchange says of incarnations only into a Site row it holds: it holds none of B's, so it knows no incarnation of B. Once a pull brings B's row, it knows B's (decision 56).
    [RuleFact("I-5", "K-1")]
    public async Task F138_a_puller_merges_the_answers_incarnations_only_into_a_site_row_it_holds()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var siteB = (await w.Replication(w.B)).Site;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g12", "shape 12"))).Value;
        var publication = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk two"))).Changes[0];

        var pull = await w.Pull(w.A, w.B, new PullSelection.InOrder(new ValueList<ChangeRef>([publication])));

        AssertSetup(pull.Result == ExchangeResult.Completed && pull.Delivered.Count == 0, "the pull to complete and deliver nothing of B's");
        AssertSetup(!(await w.Registers(w.A)).SiteRows.ContainsKey(siteB), "A to hold no row of B's site");
        Assert.DoesNotContain((await w.Replication(w.A)).Incarnations, i => i.Site == siteB);

        await w.Pull(w.A, w.B);

        AssertSetup((await w.Registers(w.A)).SiteRows.ContainsKey(siteB), "the pull to bring B's site row");
        Assert.Contains((await w.Replication(w.A)).Incarnations, i => i.Site == siteB && i.IsCurrent);
    }

    // ---- 139: K-1, I-7 ----------------------------------------------------------------------------------

    // Seed 1 of the unregistered world: A refuses B's pull as not registered; 91 days pass and A prunes its log, which no registered peer holds back; A writes a page, is backed up
    // and restored beside, rejoining. B's cursor of A's stream is below what A still holds. A report counts wherever it arrived: A's restored instance pulls from B, its request says
    // where it serves A's stream from, and the alert of pruned history stands at B from that exchange, though B's own pulls of A are refused (decision 56).
    [RuleFact("K-1", "I-7")]
    public async Task F139_a_responder_learns_pruned_history_from_its_pullers_request()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var siteA = (await w.Replication(w.A)).Site;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        AssertSetup((await w.Pull(w.B, w.A)).Result == ExchangeResult.NotRegistered, "A to refuse B's pull as not registered");
        await w.Elapse(NinetyOneDays);
        AssertSetup((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned.Count > 0, "A to prune its log");
        await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g67", "shape 67"));
        var backup = await w.TakeBackup(w.A);
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.PrunedHistory);

        await w.Pull(a2, w.B);

        var alert = Assert.Single((await w.Report(w.B)).AssertAlertActive(AlertKind.PrunedHistory));
        Assert.Equal(siteA, alert.Origin);
    }

    // ---- 141: D-10 -----------------------------------------------------------------------------------

    // Seed 2: B cannot read a page's purge; A writes a page and is restored beside, rejoining; A's new instance adds a revision on the page's first one, which B pulls alone: it waits
    // for the page and its revision. A expunges the page and B pulls the purge, which waits as unknown; 31 days pass. The alert has lost history's shape (decision 56): it names the
    // origin A, all the missing identifiers the change waits for, and the waiting change with the purge.
    [RuleFact("D-10", "D-9")]
    public async Task F141_the_alert_of_a_change_waiting_on_a_buffered_purge_names_its_origin_and_every_missing_identifier()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Page, OperationKind.Purge));
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g51", "shape 51"))).Value;
        var a2 = await RestoredBesideAsync(w);
        var revision = (await w.ActAssertCommitted(new AddRevision(a2, w.Admin, page.Page, page.Revision, "after the restore 56"))).Changes[0];
        await w.PullInOrder(w.B, a2, revision);
        var purge = (await w.ActAssertCommitted(new Expunge(a2, w.Admin, ExpungeTarget.Of(page.Page), "reason 58"))).Changes[0];
        await w.PullInOrder(w.B, a2, purge);

        await w.Elapse(TimeSpan.FromSeconds(2678400));

        var alert = Assert.Single((await w.Report(w.B)).AssertAlertActive(AlertKind.WaitingForUnknownPurge));
        Assert.Equal(siteA, alert.Origin);
        Assert.Contains(page.Page, alert.Subjects);
        Assert.Contains(page.Revision, alert.Subjects);
        Assert.Contains(alert.Changes, c => c.Id == revision.Id);
        Assert.Contains(alert.Changes, c => c.Id == purge.Id);
    }

    // Not reduced by the fuzzer: two changes of one origin wait on a purge buffered as unknown. They are one alert, for their origin, with both changes, the purge and the missing
    // identifiers of both (decision 56).
    [RuleFact("D-10", "D-9")]
    public async Task F141_two_changes_of_one_origin_waiting_on_a_buffered_purge_are_one_alert()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Page, OperationKind.Purge));
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "first"))).Value;
        var a2 = await RestoredBesideAsync(w);
        var one = (await w.ActAssertCommitted(new AddRevision(a2, w.Admin, page.Page, page.Revision, "one"))).Changes[0];
        var two = (await w.ActAssertCommitted(new AddRevision(a2, w.Admin, page.Page, page.Revision, "two"))).Changes[0];
        await w.PullInOrder(w.B, a2, two);
        var purge = (await w.ActAssertCommitted(new Expunge(a2, w.Admin, ExpungeTarget.Of(page.Page), "reason"))).Changes[0];
        await w.PullInOrder(w.B, a2, purge);
        AssertSetup((await w.Replication(w.B)).Buffer.Count(e => e.Reason == BufferReason.MissingDependencies) == 2, "both revisions to wait at B");

        await w.Elapse(PastTheBound);

        var alert = Assert.Single((await w.Report(w.B)).AssertAlertActive(AlertKind.WaitingForUnknownPurge));
        Assert.Equal(siteA, alert.Origin);
        Assert.Contains(page.Page, alert.Subjects);
        Assert.Contains(page.Revision, alert.Subjects);
        Assert.Contains(alert.Changes, c => c.Id == one.Id);
        Assert.Contains(alert.Changes, c => c.Id == two.Id);
        Assert.Contains(alert.Changes, c => c.Id == purge.Id);
    }

    // Not reduced by the fuzzer: two changes of one origin wait for a missing dependency past the bound. They are one alert of lost history, for their origin, with both changes and
    // the missing identifiers of both (decision 56).
    [RuleFact("D-10")]
    public async Task F141_two_changes_of_one_origin_lost_are_one_alert_of_lost_history()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "first"))).Value;
        var a2 = await RestoredBesideAsync(w);
        var one = (await w.ActAssertCommitted(new AddRevision(a2, w.Admin, page.Page, page.Revision, "one"))).Changes[0];
        var two = (await w.ActAssertCommitted(new AddRevision(a2, w.Admin, page.Page, page.Revision, "two"))).Changes[0];
        await w.PullInOrder(w.B, a2, two);
        AssertSetup((await w.Replication(w.B)).Buffer.Count(e => e.Reason == BufferReason.MissingDependencies) == 2, "both revisions to wait at B");

        await w.Elapse(PastTheBound);

        var alert = Assert.Single((await w.Report(w.B)).AssertAlertActive(AlertKind.LostHistory));
        Assert.Equal(siteA, alert.Origin);
        Assert.Contains(page.Page, alert.Subjects);
        Assert.Contains(page.Revision, alert.Subjects);
        Assert.Contains(alert.Changes, c => c.Id == one.Id);
        Assert.Contains(alert.Changes, c => c.Id == two.Id);
    }

    // ---- 146: K-3, X-6 ----------------------------------------------------------------------------------

    // Found tracing seed 122 of the earlier histories; this history is mine. B expunges a page's second revision; A pulls and holds its stub row; B expunges the page; A pulls the
    // purge. The record of removals names rows the instance held (decision 55): A records the stub row's removal under the page's purge, as B does (decision 56).
    [RuleFact("K-3", "X-6")]
    public async Task F146_a_stub_row_removed_by_a_purge_that_arrives_in_a_pull_is_recorded()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ops", "ops"))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page", "first"))).Value;
        var second = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page.Page, page.Revision, "second"))).Value;
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(second), "reason"));
        await w.Pull(w.A, w.B);
        AssertSetup((await w.Registers(w.A)).Revisions[second.Id].IsStub, "A to hold the stub row of the second revision");
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page.Page), "reason"));
        AssertSetup((await w.Removals(w.B)).Any(r => r.Row == second), "B to record the stub row's removal");

        await w.Pull(w.A, w.B);

        Assert.False((await w.Registers(w.A)).Revisions.ContainsKey(second.Id));
        Assert.Contains(await w.Removals(w.A), r => r.Row == second && r.Cause == RemovalKind.Purge && r.PurgedEntity == page.Page);
    }

    private static async Task<SiteRef> RestoredBesideAsync(SpecWorld w)
    {
        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = true });

        // I-10 (decision 98): the backup holds no row of B, so the restore opens only after one exchange more than its replay, once B's row has arrived.
        await w.Pull(restored.Instance, w.B);
        AssertSetup((await w.Act(new CompleteRestore(restored.Instance))).Step == RestoreStep.Open, "A's restored instance to open");
        return restored.Instance;
    }
}
