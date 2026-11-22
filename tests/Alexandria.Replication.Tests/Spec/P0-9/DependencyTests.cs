using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_9;

// Rules D-1 (a change waits for what it needs, never against a placeholder), D-2 (a dependency is
// satisfied by a live row, a tombstone or the purge set), D-3 (graphs are never evaluated
// partially) and N-5 (replicated references are not foreign keys). With two sites each receives
// only the other's stream in order, so a dependency is absent only at a restored instance that
// replays both streams in the order the test names; most tests below use one.
// Cases: C-032 (D-1, D-2), C-053 (N-5, D-1); rule tests of D-3 attached to C-024 (D-3, P-4), and
// of D-2 for a purged dependency attached to C-048 (X-6, D-2).
public sealed class DependencyTests
{
    // ---- C-032 -----------------------------------------------------------------------------------

    [CaseFact("C-032", "D-1", "D-2")]
    public async Task C032_a_restored_site_receiving_its_own_page_before_the_peers_project_buffers_it_and_applies_it_when_the_project_arrives()
    {
        await using var w = await SpecWorld.TwoSites();
        var backup = await w.TakeBackup(w.A);
        var project = await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ops", "Ops"));
        await w.Settle();
        var page = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project.Value, "Page", "Text"));
        await w.Settle();

        var a2 = await RestoreStoppedBeforeReplay(w, backup);
        var first = await w.PullThrough(a2, w.B, page.Changes[1]);

        first.Got(page.Changes[0]).AssertBuffered(BufferReason.MissingDependencies, "the page at A#2");
        first.Got(page.Changes[1]).AssertBuffered(BufferReason.MissingDependencies, "the page's first revision at A#2");
        var replication = await w.Replication(a2);
        Assert.Equal(new ValueSet<EntityRef>([project.Value]), replication.AssertBufferHolds(page.Changes[0], BufferReason.MissingDependencies).MissingDependencies);
        Assert.Equal(new ValueSet<EntityRef>([page.Value.Page]), replication.AssertBufferHolds(page.Changes[1], BufferReason.MissingDependencies).MissingDependencies);
        var waiting = await w.Registers(a2);
        Assert.False(waiting.Projects.ContainsKey(project.Value.Id), "D-1: no placeholder project is made for a waiting page.");
        Assert.False(waiting.Pages.ContainsKey(page.Value.Page.Id), "D-1: a waiting page is not applied.");
        Assert.False(waiting.Revisions.ContainsKey(page.Value.Revision.Id), "D-1: a waiting revision is not applied.");

        var second = await w.PullThrough(a2, w.B, project.Last());
        second.Got(project.Last()).AssertDisposition(ChangeDisposition.Applied, "the project at A#2");
        second.FromBufferOf(page.Changes[0]).AssertDisposition(ChangeDisposition.Applied, "the page once its project arrived");
        second.FromBufferOf(page.Changes[1]).AssertDisposition(ChangeDisposition.Applied, "the revision once its page applied");

        await w.CompleteAssertOpen(a2, w.B);
        await w.AssertFreshOk(a2, w.B);
    }

    // ---- C-032: rule tests of D-1 and D-2 --------------------------------------------------------

    [CaseFact("C-032", "D-1")]
    public async Task C032_a_message_waits_for_its_conversation_and_applies_when_it_arrives()
    {
        await using var w = await SpecWorld.TwoSites();
        var backup = await w.TakeBackup(w.A);
        var conversation = await w.ActAssertCommitted(new CreateConversation(w.B, w.Admin, ConversationKind.Documents));
        await w.Settle();
        var message = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation.Value, MessageRole.User, "question"));
        await w.Settle();

        var a2 = await RestoreStoppedBeforeReplay(w, backup);
        (await w.PullThrough(a2, w.B, message.Last())).Got(message.Last()).AssertBuffered(BufferReason.MissingDependencies, "the message at A#2");
        Assert.Equal(
            new ValueSet<EntityRef>([conversation.Value]),
            (await w.Replication(a2)).AssertBufferHolds(message.Last(), BufferReason.MissingDependencies).MissingDependencies);
        var waiting = await w.Registers(a2);
        Assert.False(waiting.Conversations.ContainsKey(conversation.Value.Id), "D-1: no placeholder conversation is made.");
        Assert.False(waiting.Messages.ContainsKey(message.Value.Id), "D-1: a waiting message is not applied.");

        (await w.PullThrough(a2, w.B, conversation.Last())).FromBufferOf(message.Last())
            .AssertDisposition(ChangeDisposition.Applied, "the message once its conversation arrived");
        await w.CompleteAssertOpen(a2, w.B);
        await w.AssertFreshOk(a2, w.B);
    }

    [CaseFact("C-032", "D-2")]
    public async Task C032_a_dependency_that_exists_as_a_tombstone_is_satisfied_and_the_change_applies_at_once()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Cut(w.A, w.B);

        await w.ActAssertCommitted(new Delete(w.B, w.Admin, page));
        var child = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Child", "Text") { RequestedParent = page });
        var revision = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "edited meanwhile"));
        await w.Heal(w.A, w.B);
        var report = await w.Pull(w.B, w.A);

        report.Got(child.Changes[0]).AssertDisposition(ChangeDisposition.Applied, "a page whose requested parent is deleted at B");
        report.Got(revision.Last()).AssertDisposition(ChangeDisposition.Applied, "a revision of a page deleted at B");
        (await w.Replication(w.B)).AssertBufferEmpty();
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-053 -----------------------------------------------------------------------------------

    [CaseFact("C-053", "N-5", "D-1")]
    public async Task C053_a_change_stored_before_the_row_it_references_waits_for_it_and_no_constraint_fails()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var parent = await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Parent", "Text"));
        await w.Settle();
        var child = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Child", "Text") { RequestedParent = parent.Value.Page });
        await w.Settle();

        var a2 = await RestoreStoppedBeforeReplay(w, backup);
        (await w.PullThrough(a2, w.B, child.Changes[0])).Got(child.Changes[0])
            .AssertBuffered(BufferReason.MissingDependencies, "the child at A#2, before its requested parent");
        Assert.Equal(
            new ValueSet<EntityRef>([parent.Value.Page]),
            (await w.Replication(a2)).AssertBufferHolds(child.Changes[0], BufferReason.MissingDependencies).MissingDependencies);
        Assert.False((await w.Registers(a2)).Pages.ContainsKey(child.Value.Page.Id), "D-1: a waiting page is not applied against a placeholder.");

        (await w.PullThrough(a2, w.B, parent.Changes[0])).FromBufferOf(child.Changes[0])
            .AssertDisposition(ChangeDisposition.Applied, "the child once its requested parent arrived");
        Assert.Equal(
            new Register<EntityRef?>(parent.Value.Page, child.Changes[0].Hlc),
            (await w.Registers(a2)).Pages[child.Value.Page.Id].RequestedParent);
        await w.CompleteAssertOpen(a2, w.B);
        await w.AssertFreshOk(a2, w.B);
    }

    [CaseFact("C-053", "N-5")]
    public async Task C053_a_purged_row_changes_the_rows_that_refer_to_it_only_as_X5_and_X7_allow()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var child = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Child", "Text") { RequestedParent = page })).Value.Page;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)))).Value;
        await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, SettingKeys.ActiveChunkingConfigurationId, configuration.Id.ToString()));
        var generation = (await w.ActAssertCommitted(new PublishGeneration(
            w.A, w.Jobs, revision, page, 1, 1, configuration, new ValueList<string>(["first chunk"])))).Value.Generation;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        var message = (await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "answer")
        {
            Citations = new ValueList<CitationSpec>([new CitationSpec(revision, page, generation, 0, "quoted")]),
        })).Value;
        await w.Settle();
        var childBefore = (await w.Registers(w.A)).Pages[child.Id];
        var messageBefore = (await w.Registers(w.A)).Messages[message.Id];

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "shared by mistake"));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.Equal(childBefore, registers.Pages[child.Id]);
            var after = registers.Messages[message.Id];
            Assert.True(after.IsRedacted, $"X-7: the message that drew on the expunged page is redacted at {site}.");
            Assert.All(after.Citations, c => Assert.Equal(string.Empty, c.QuotedText));
            Assert.Equal(messageBefore.Citations.Select(c => c with { QuotedText = string.Empty }), after.Citations);
            Assert.Equal(
                (messageBefore.Message, messageBefore.Conversation, messageBefore.Role, messageBefore.Hlc, messageBefore.Origin, messageBefore.PromptSources, messageBefore.InReplyTo),
                (after.Message, after.Conversation, after.Role, after.Hlc, after.Origin, after.PromptSources, after.InReplyTo));
            Assert.All(await w.Removals(site), r => Assert.Equal(RemovalKind.Purge, r.Cause));
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-024: rule tests of D-3 ----------------------------------------------------------------

    [CaseFact("C-024", "D-3")]
    public async Task C024_a_revision_whose_parent_has_not_arrived_waits_and_the_heads_are_never_computed_without_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var parent = await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, first, "from B"));
        await w.Settle();
        var child = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, parent.Value, "from A"));
        await w.Settle();

        var a2 = await RestoreStoppedBeforeReplay(w, backup);
        (await w.PullThrough(a2, w.B, child.Last())).Got(child.Last()).AssertBuffered(BufferReason.MissingDependencies, "the child revision at A#2");
        Assert.Equal(
            new ValueSet<EntityRef>([parent.Value]),
            (await w.Replication(a2)).AssertBufferHolds(child.Last(), BufferReason.MissingDependencies).MissingDependencies);
        Assert.False((await w.Registers(a2)).Revisions.ContainsKey(child.Value.Id), "D-3: a revision whose parent is absent is not in the graph.");
        Assert.Equal(new ValueSet<EntityId>([first.Id]), (await w.Projections(a2)).Content[page.Id].EffectiveHeads);

        var report = await w.PullThrough(a2, w.B, parent.Last());
        report.Got(parent.Last()).AssertDisposition(ChangeDisposition.Applied, "the parent revision at A#2");
        report.FromBufferOf(child.Last()).AssertDisposition(ChangeDisposition.Applied, "the child revision once its parent arrived");
        Assert.Equal(new ValueSet<EntityId>([child.Value.Id]), (await w.Projections(a2)).Content[page.Id].EffectiveHeads);
        await w.CompleteAssertOpen(a2, w.B);
        await w.AssertFreshOk(a2, w.B);
    }

    [CaseFact("C-024", "D-3")]
    public async Task C024_a_delete_whose_observed_head_has_not_arrived_waits_and_liveness_is_never_computed_without_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var head = await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, first, "from B"));
        await w.Settle();
        var delete = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, page))).Last();
        await w.Settle();

        var a2 = await RestoreStoppedBeforeReplay(w, backup);
        (await w.PullThrough(a2, w.B, delete)).Got(delete).AssertBuffered(BufferReason.MissingDependencies, "the delete at A#2");
        Assert.Equal(
            new ValueSet<EntityRef>([head.Value]),
            (await w.Replication(a2)).AssertBufferHolds(delete, BufferReason.MissingDependencies).MissingDependencies);
        Assert.Empty((await w.Registers(a2)).Pages[page.Id].Deletes);
        Assert.False((await w.Projections(a2)).Content[page.Id].IsDeleted, "D-3: a delete whose observed head is absent is not applied.");

        (await w.PullThrough(a2, w.B, head.Last())).FromBufferOf(delete).AssertDisposition(ChangeDisposition.Applied, "the delete once its head arrived");
        Assert.True((await w.Projections(a2)).Content[page.Id].IsDeleted, "The delete covered the head it observed, which has now arrived.");
        await w.CompleteAssertOpen(a2, w.B);
        await w.AssertFreshOk(a2, w.B);
    }

    // ---- C-048: rule test of D-2 for a purged dependency -----------------------------------------

    [CaseFact("C-048", "D-2")]
    public async Task C048_a_dependency_in_the_purge_set_is_satisfied_and_the_change_applies_without_waiting()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Cut(w.A, w.B);

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), "shared by mistake"));
        var child = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Child", "Text") { RequestedParent = page });
        await w.Heal(w.A, w.B);
        var report = await w.Pull(w.B, w.A);

        report.Got(child.Changes[0]).AssertDisposition(ChangeDisposition.Applied, "a page whose requested parent is purged at B");
        (await w.Replication(w.B)).AssertBufferEmpty();
        Assert.Equal(
            new Register<EntityRef?>(page, child.Changes[0].Hlc),
            (await w.Registers(w.B)).Pages[child.Value.Page.Id].RequestedParent);
        await w.AssertFreshOk(w.A, w.B);
    }

    /// <summary>
    /// Restores A from a backup with the peer reachable, stopping before the replay, and returns
    /// the new instance, which then receives the two streams in the order the test pulls them.
    /// </summary>
    private static async Task<SiteRef> RestoreStoppedBeforeReplay(SpecWorld w, BackupRef backup)
    {
        var report = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, report.Step);
        return report.Instance;
    }
}
