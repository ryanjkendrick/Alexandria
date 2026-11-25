using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the second round of the fuzzer of P0-17 showed wrong or to be ruled, one
// test for each finding the contract can observe, through the contract only. Numbers are those of the
// round-two report. Rule tests: none is attached to a case.
public sealed class FuzzRoundTwoModelTests
{
    private static readonly EntityRef NeverArrives = new(EntityKind.Page, new EntityId(Guid.Parse("0190a000-0000-7000-8000-0000000017b1")));

    // ---- The shared defect: K-4, I-6 -------------------------------------------------------------

    // A deregisters B, is backed up and restored with a rejoin. Its loaded rows hold B deregistered:
    // it asks nothing of B and takes no mark from it, and restores as a site with no peer does. It is
    // opened, never left replaying.
    [RuleFact("K-4", "I-6")]
    public async Task S1_a_restore_whose_loaded_rows_hold_its_peer_deregistered_asks_nothing_of_it_and_opens()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        var streamB = await w.CurrentStream(w.B);
        var heldOfB = (await w.Replication(w.A)).CursorOf(streamB)!.Received;
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "later", "Later"));

        var stopped = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(stopped.Step == RestoreStep.Adopted, "the restore to stop before its replay");
        var completed = await w.Act(new CompleteRestore(stopped.Instance));

        Assert.Equal(RestoreStep.Open, completed.Step);
        // I-7: nothing is taken from the peer's answer; the mark for its stream is what the backup held of it, and no higher.
        Assert.Equal(heldOfB, (await w.Replication(stopped.Instance)).HighWaterMark[streamB]);
    }

    [RuleFact("K-4", "I-6")]
    public async Task S1_a_restore_with_a_rejoin_whose_loaded_rows_hold_its_peer_deregistered_opens_at_once()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });

        Assert.Equal(RestoreStep.Open, restored.Step);
        Assert.Null((await w.Replication(restored.Instance)).ReadOnly);
    }

    // ---- 29: I-3 ---------------------------------------------------------------------------------

    [RuleFact("I-3", "I-8")]
    public async Task F29_a_site_that_learns_an_incarnation_of_another_site_is_retired_shows_it_in_its_copy_of_that_sites_row()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var oldA = (await w.CurrentStream(w.A)).Incarnation;

        var seeded = await w.SeedFrom(w.B, w.A);
        AssertSetup(seeded.Step == RestoreStep.Open, "the seeded site to open");

        Assert.True((await w.Registers(w.B)).SiteRows[siteA].RetiredIncarnations.ContainsKey(oldA), "I-3: B's copy of A's row says the old incarnation is retired.");
    }

    // ---- 46: I-7 ---------------------------------------------------------------------------------

    [RuleFact("I-7")]
    public async Task F46_the_high_water_mark_of_a_restored_sites_own_retired_stream_is_what_the_loaded_rows_hold_of_it()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var stream = await w.CurrentStream(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "one", "One"));
        var second = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "two", "Two"))).Last();
        var third = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "three", "Three"))).Last();
        await w.PullThrough(w.B, w.A, second);
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });

        Assert.Equal(third.Coordinates.Sequence, (await w.Replication(restored.Instance)).HighWaterMark[stream]);
    }

    // ---- 1 again: T-5, R-1 -----------------------------------------------------------------------

    [RuleTheory("T-5", "R-1")]
    [InlineData("project")]
    [InlineData("label")]
    [InlineData("model profile")]
    [InlineData("policy")]
    [InlineData("conversation")]
    [InlineData("principal")]
    public async Task F01_a_seed_exported_after_a_write_in_the_builds_millisecond_is_adopted_above_the_newest_hlc_it_holds(string write)
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "late", "Late"))).Value;
        switch (write)
        {
            case "label":
                await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "tag"));
                break;
            case "model profile":
                await w.ActAssertCommitted(new CreateModelProfile(w.A, w.Admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat-model")));
                break;
            case "policy":
                await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = true }));
                break;
            case "conversation":
                await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents));
                break;
            case "principal":
                await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Newcomer")));
                break;
        }

        var newest = (await w.Replication(w.A)).LastHlc!.Value;
        var seed = await w.ExportSeed(w.A);

        var seeded = await w.SeedFrom(seed, w.B);

        var atB = await w.Replication(seeded.Instance);
        var current = atB.Incarnations.Single(i => i.Site == atB.Site && i.IsCurrent);
        Assert.True(current.AdoptionHlc > newest, "T-5, R-1: the adoption is stamped above the newest HLC the seed holds.");
    }

    // ---- 39: K-3 ---------------------------------------------------------------------------------

    // A site that holds a conversation from a seed removes its rows when the owner deletes it, and
    // records the removals.
    [RuleFact("K-3", "X-8")]
    public async Task F39_deleting_a_conversation_removes_its_rows_at_a_site_that_holds_them_from_a_seed_and_records_the_removal()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.User, "hello"));
        await w.Settle();
        var seeded = await w.SeedFrom(w.A, w.B);
        AssertSetup((await w.Registers(seeded.Instance)).Conversations.ContainsKey(conversation.Id), "the seeded site to hold the conversation");

        await w.ActAssertCommitted(new DeleteConversation(w.A, w.Admin, conversation));
        await w.Pull(seeded.Instance, w.A);

        Assert.False((await w.Registers(seeded.Instance)).Conversations.ContainsKey(conversation.Id));
        var removals = await w.Removals(seeded.Instance);
        Assert.Contains(removals, r => r.Table == "Conversation" && r.Cause == RemovalKind.Purge);
        Assert.Contains(removals, r => r.Table == "Message" && r.Cause == RemovalKind.Purge);
    }

    // ---- 40: X-3 ---------------------------------------------------------------------------------

    [RuleFact("X-3", "P-9")]
    public async Task F40_the_rule_version_a_site_holds_for_a_peer_is_the_one_in_the_peers_own_pull_request()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        await w.SetBuild(w.B, Builds.Rules(2, 2));

        await w.Pull(w.B, w.A);

        Assert.Equal((RuleVersion?)new RuleVersion(2), (await w.Replication(w.A)).PeerOf(siteB)!.ReportedRules?.Current);
    }

    // ---- 42: D-7 ---------------------------------------------------------------------------------

    [RuleFact("D-7")]
    public async Task F42_a_forged_copy_at_other_coordinates_of_a_creation_with_a_random_identifier_is_rejected_as_a_fault()
    {
        await using var w = await SpecWorld.TwoSites();
        var space = (await w.ActAssertCommitted(new CreateEmbeddingSpace(w.A, w.Admin, new EmbeddingSpaceSpec(ModelBackend.Builtin, "model-file-hash", "mean-pooling", 4)))).Value;
        var profile = await w.ActAssertCommitted(new CreateModelProfile(
            w.A, w.Admin, new ModelProfileSpec("Embedding", ModelRole.Embedding, ModelBackend.Builtin, "model-file-hash") { EmbeddingSpace = space }));
        await w.Settle();

        var forged = Assert.Single((await w.DeliverForged(w.B, profile.Last(), new Forgery.OtherCoordinates())).Delivered);

        forged.AssertDisposition(ChangeDisposition.Rejected(RejectionReason.Fault), "a second creation of a row with a random identifier");
    }

    // ---- 43: D-7 order ---------------------------------------------------------------------------

    [RuleFact("D-7", "T-4")]
    public async Task F43_a_change_buffered_for_skew_has_not_reached_the_dependency_check_and_lists_no_missing_dependencies()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.Skew(w.A, TimeSpan.FromHours(1));
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ahead", "Ahead"))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "text"))).Changes[0];

        await w.Pull(w.B, w.A);

        var entry = (await w.Replication(w.B)).AssertBufferHolds(page, BufferReason.ClockSkew);
        Assert.Empty(entry.MissingDependencies);
    }

    // ---- The exception at seed 62 ----------------------------------------------------------------

    [RuleFact("D-7", "X-2")]
    public async Task F62_a_forged_lost_history_change_built_from_a_change_every_instance_holds_only_as_a_stub_is_judged_as_any_received_change()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "docs", "Docs"))).Value;
        var document = await w.ActAssertCommitted(new CreateDocument(w.B, w.Admin, project, "Doc", "doc.txt", "text"));
        await w.Settle();
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(document.Value.Document), "removed"));
        await w.Settle();

        var report = await w.DeliverForged(w.A, document.Changes[^1], new Forgery.ExtraDependency(NeverArrives));

        Assert.Single(report.Delivered);
    }

    // ---- 13: T-8 ---------------------------------------------------------------------------------

    // B's own stamping puts its clock ahead; A accepts B's changes and stamps its audit event at the
    // same physical time, one logical tick higher, and B receives it. A change that raises only the
    // logical counter at a physical time B's clock had reached names no one new: the alert at B names B.
    [RuleFact("T-8")]
    public async Task F13_a_received_change_that_raises_only_the_logical_counter_does_not_change_who_the_hlc_ahead_alert_names()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        await w.Elapse(TimeSpan.FromSeconds(1));
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "one", "One"));
        await w.Pull(w.A, w.B);
        await w.Clock(w.B, new ClockStep.JumpWallClock(TimeSpan.FromDays(2)));
        await w.Pull(w.B, w.A);
        await w.Clock(w.B, new ClockStep.Reboot(TimeSpan.FromSeconds(30), true) { WallClockError = TimeSpan.FromSeconds(30) });
        var project = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "two", "Two"))).Value;
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(project), "removed"));
        await w.Pull(w.A, w.B);
        await w.Act(new AcceptSkew(w.A, w.Admin, w.B));
        await w.Pull(w.B, w.A);

        var alerts = (await w.Report(w.B)).Alerts.Where(a => a.Kind == AlertKind.HlcAheadOfWallClock && a.IsActive).ToList();

        Assert.All(alerts, a => Assert.Equal(siteB, a.Origin));
    }

    // ---- 38: the age of a held-back row ------------------------------------------------------------

    [RuleFact("K-2", "K-4")]
    public async Task F38_a_forged_copy_just_stored_is_not_ninety_one_days_old_in_the_figure_of_held_back_rows()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var audit = (await w.ActAssertCommitted(new WriteAuditEvent(w.B, w.Admin, AuditClass.Administrative, "Noted"))).Value;
        await w.Settle();
        var original = (await w.Log(w.B)).Changes.Last(c => c.Envelope.EntityType == EntityKind.AuditEvent && c.Envelope.EntityId == audit.Id).Ref;
        await w.Elapse(TimeSpan.FromDays(91));

        await w.DeliverForged(w.B, original, new Forgery.OtherCoordinates());

        var held = (await w.Report(w.B)).OldestHeldBackByPeer;
        Assert.True(held.TryGetValue(siteA, out var age) && age == TimeSpan.Zero, "K-2: a row just stored is not ninety-one days old.");
    }

    // ---- 34: SkewAccepted subjects ----------------------------------------------------------------

    [RuleFact("T-6")]
    public async Task F34_the_skew_accepted_alert_names_the_origin_in_its_origin_and_its_site_in_its_subjects()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        await w.Skew(w.A, TimeSpan.FromHours(1));
        var ahead = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "ahead" })).Last();
        (await w.Pull(w.B, w.A)).Got(ahead).AssertBuffered(BufferReason.ClockSkew, "setup");
        await w.ActAssertCommitted(new AcceptSkew(w.B, w.Admin, w.A));

        var alert = Assert.Single((await w.Report(w.B)).AssertAlertActive(AlertKind.SkewAccepted));

        Assert.Equal(siteA, alert.Origin);
        Assert.Contains(new EntityRef(EntityKind.Site, new EntityId(siteA.Value)), alert.Subjects);
    }

    // ---- 37: X-7 ---------------------------------------------------------------------------------

    // An expunge naming several entities has no single target: its audit event targets none.
    [RuleFact("X-7")]
    public async Task F37_an_expunge_that_names_several_entities_writes_an_audit_event_with_no_single_target()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var added = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "second"))).Value;

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(added, page), "removed"));

        var audit = Assert.Single((await w.Registers(w.A)).AuditEvents.Values, e => e.Action == AuditActions.Expunge);
        Assert.Null(audit.Target);
    }

    // ---- 33: no actor in an initialisation ----------------------------------------------------------

    [RuleFact("I-1")]
    public async Task F33_the_changes_of_a_sites_initialisation_carry_no_actor()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        var own = (await w.Log(w.A)).Changes.Where(c => c.Envelope.Coordinates.Origin == siteA).OrderBy(c => c.Envelope.Coordinates.Sequence).ToList();
        var first = own[0].Envelope.Hlc;

        var initialisation = own.TakeWhile(c => c.Envelope.Hlc == first).ToList();

        Assert.True(initialisation.Count >= 4, "the initialisation is one transaction of several changes");
        Assert.All(initialisation, c => Assert.Null(c.Envelope.ActorId));
    }

    // ---- 44: P-5, X-2, G-5 ---------------------------------------------------------------------------

    // A page created at the other site while the project is expunged is orphaned at A; it is not
    // deleted: its source is live, and not embeddable.
    [RuleFact("P-5", "X-2")]
    public async Task F44_a_page_orphaned_by_the_purge_of_its_project_is_still_live_and_not_embeddable()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, _, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var created = await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Late", "text"));
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(project), "removed"));
        await w.Pull(w.A, w.B);
        AssertSetup((await w.Projections(w.A)).Content[created.Value.Page.Id].IsOrphaned, "the page to be orphaned at A");

        var source = (await w.Projections(w.A)).Sources[created.Value.Revision.Id];

        Assert.True(source.IsLive);
        Assert.Empty(source.EmbeddableIn);
    }

    // ---- 45: a local write naming an entity the site does not hold ------------------------------------

    [RuleFact("D-1")]
    public async Task F45_a_local_profile_naming_a_space_the_site_does_not_hold_is_refused_and_a_replicated_one_arriving_first_applies()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var unheld = new EntityRef(EntityKind.EmbeddingSpace, new EntityId(Guid.Parse("0190a000-0000-7000-8000-0000000017b2")));
        (await w.Act(new CreateModelProfile(w.A, w.Admin, new ModelProfileSpec("Embedding", ModelRole.Embedding, ModelBackend.Builtin, "id") { EmbeddingSpace = unheld }))).AssertRefused(RefusalKind.Invalid);

        var space = (await w.ActAssertCommitted(new CreateEmbeddingSpace(w.A, w.Admin, new EmbeddingSpaceSpec(ModelBackend.Builtin, "model-file-hash", "mean-pooling", 4)))).Value;
        var profile = await w.ActAssertCommitted(new CreateModelProfile(
            w.A, w.Admin, new ModelProfileSpec("Embedding", ModelRole.Embedding, ModelBackend.Builtin, "model-file-hash") { EmbeddingSpace = space }));
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.EmbeddingSpace, OperationKind.Create));

        (await w.Pull(w.B, w.A)).Got(profile.Last()).AssertDisposition(ChangeDisposition.Applied, "the profile, which lists no space, before its space");
        Assert.True((await w.Registers(w.B)).ModelProfiles.ContainsKey(profile.Value.Id));
    }

    // ---- D-1: a local write naming an entity the site neither holds nor has purged ---------------------

    [RuleFact("D-1")]
    public async Task D1_a_conversation_whose_project_scope_names_a_project_the_site_does_not_hold_is_refused_as_invalid()
    {
        await using var w = await SpecWorld.TwoSites();
        var unheld = new EntityRef(EntityKind.Project, new EntityId(Guid.Parse("0190a000-0000-7000-8000-0000000017c1")));
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "held", "Held"))).Value;

        (await w.Act(new CreateConversation(w.A, w.Admin, ConversationKind.Documents) { ProjectScope = new ValueList<EntityRef>([unheld]) })).AssertRefused(RefusalKind.Invalid);

        await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents) { ProjectScope = new ValueList<EntityRef>([project]) });
    }

    [RuleFact("D-1")]
    public async Task D1_a_message_naming_a_model_profile_the_site_does_not_hold_is_refused_as_invalid()
    {
        await using var w = await SpecWorld.TwoSites();
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.General))).Value;
        var unheld = new EntityRef(EntityKind.ModelProfile, new EntityId(Guid.Parse("0190a000-0000-7000-8000-0000000017c2")));

        (await w.Act(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "answer") { ModelProfile = unheld })).AssertRefused(RefusalKind.Invalid);

        var held = (await w.ActAssertCommitted(new CreateModelProfile(w.A, w.Admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat-model")))).Value;
        await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "answer") { ModelProfile = held });
    }

    // A prompt source, a citation or the page of one that the site never held and has not purged is
    // refused; once the page is purged the same message is stored.
    [RuleFact("D-1", "X-7")]
    public async Task D1_a_message_naming_a_source_or_a_citation_the_site_neither_holds_nor_has_purged_is_refused_and_its_purged_twin_is_stored()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        var unheldPage = new EntityRef(EntityKind.Page, new EntityId(Guid.Parse("0190a000-0000-7000-8000-0000000017c3")));
        var unheldRevision = new EntityRef(EntityKind.PageRevision, new EntityId(Guid.Parse("0190a000-0000-7000-8000-0000000017c4")));
        var unheldGeneration = new EntityRef(EntityKind.DerivationGeneration, new EntityId(Guid.Parse("0190a000-0000-7000-8000-0000000017c5")));

        (await w.Act(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "a")
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(unheldRevision, unheldPage)]),
        })).AssertRefused(RefusalKind.Invalid);
        (await w.Act(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "b")
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(revision, unheldPage)]),
        })).AssertRefused(RefusalKind.Invalid);

        // A citation's generation is derived data and is not checked: the citation stands on its source and its page.
        await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "c")
        {
            Citations = new ValueList<CitationSpec>([new CitationSpec(revision, page, unheldGeneration, 0, "quoted")]),
        });

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed"));

        var twin = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "twin")
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(revision, page)]),
        });
        Assert.True((await w.Registers(w.A)).Messages[twin.Value.Id].IsRedacted, "X-7: a message drawn on an expunged page is stored redacted.");
    }

    [RuleFact("D-1", "G-2")]
    public async Task D1_setting_the_active_chunking_configuration_to_one_the_site_does_not_hold_is_refused_as_invalid()
    {
        await using var w = await SpecWorld.TwoSites();
        var unheld = new EntityId(Guid.Parse("0190a000-0000-7000-8000-0000000017c6"));

        (await w.Act(new SetGlobalSetting(w.A, w.Admin, SettingKeys.ActiveChunkingConfigurationId, unheld.ToString()))).AssertRefused(RefusalKind.Invalid);

        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)))).Value;
        await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, SettingKeys.ActiveChunkingConfigurationId, configuration.Id.ToString()));
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the world did not reach the state the test arranged.");
}
