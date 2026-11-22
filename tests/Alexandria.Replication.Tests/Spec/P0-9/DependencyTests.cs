using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_9;

// Rules D-1 (a change waits for what it needs, never against a placeholder), D-2 (a dependency is
// satisfied by a live row, a tombstone or the purge set), D-3 (graphs are never evaluated
// partially) and N-5 (replicated references are not foreign keys). With two sites each receives
// only the other's stream in order, so a dependency is absent at a receiver only while the change
// that creates it is buffered as unknown (D-9), or at a restored instance that replays both
// streams in the order the test names.
// Each test is attached to a case of the package at which it can first pass:
// - C-032 (D-1, D-2): its own test needs a restore (P0-11); the two rule tests of D-1 pass at P0-9.
// - C-024 (D-3, P-4): the graph tests read effective heads and write a delete (P0-12).
// - C-048 (X-6, D-2): a tombstone needs a delete (P0-12) and a purged dependency an expunge (P0-13).
// - C-097 (N-5, X-5) and C-093 (X-7, X-5): the purge clauses of case C-053, split by the package
//   they need (P0-13, and P0-14 with a published generation). C-053 itself now belongs to the
//   group of P0-14, which writes its own test.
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

        var a2 = await RestoreAssertStoppedBeforeReplay(w, backup);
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
        await w.Settle();
        await w.AssertRegistersEqual(a2, w.B);
    }

    // ---- C-032: rule tests of D-1 ----------------------------------------------------------------

    [CaseFact("C-032", "D-1")]
    public async Task C032_a_message_waits_for_its_conversation_and_applies_when_it_arrives()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Conversation, OperationKind.Create));
        var conversation = await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents));
        var message = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation.Value, MessageRole.User, "question"));

        var report = await w.Pull(w.B, w.A);
        report.Got(conversation.Last()).AssertBuffered(BufferReason.UnknownOperation, "the conversation at B");
        report.Got(message.Last()).AssertBuffered(BufferReason.MissingDependencies, "the message at B");
        Assert.Equal(
            new ValueSet<EntityRef>([conversation.Value]),
            (await w.Replication(w.B)).AssertBufferHolds(message.Last(), BufferReason.MissingDependencies).MissingDependencies);
        var waiting = await w.Registers(w.B);
        Assert.False(waiting.Conversations.ContainsKey(conversation.Value.Id), "D-1: no placeholder conversation is made.");
        Assert.False(waiting.Messages.ContainsKey(message.Value.Id), "D-1: a waiting message is not applied.");

        await w.SetBuild(w.B, SiteBuild.Current);
        var after = await w.Pull(w.B, w.A);
        after.FromBufferOf(conversation.Last()).AssertDisposition(ChangeDisposition.Applied, "the conversation after the upgrade");
        after.FromBufferOf(message.Last()).AssertDisposition(ChangeDisposition.Applied, "the message once its conversation applied");
        (await w.Replication(w.B)).AssertBufferEmpty();
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    [CaseFact("C-032", "D-1")]
    public async Task C032_a_change_naming_a_requested_parent_that_has_not_applied_waits_for_it_and_then_holds_the_reference()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, child, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var childBefore = (await w.Registers(w.B)).Pages[child.Id];
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Page, OperationKind.Create));
        var parent = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Parent", "Text"));
        var move = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, child) { RequestedParent = parent.Value.Page })).Last();

        var report = await w.Pull(w.B, w.A);
        report.Got(parent.Changes[0]).AssertBuffered(BufferReason.UnknownOperation, "the parent page at B");
        report.Got(move).AssertBuffered(BufferReason.MissingDependencies, "the child's new requested parent at B");
        Assert.Equal(
            new ValueSet<EntityRef>([parent.Value.Page]),
            (await w.Replication(w.B)).AssertBufferHolds(move, BufferReason.MissingDependencies).MissingDependencies);
        var waiting = await w.Registers(w.B);
        Assert.False(waiting.Pages.ContainsKey(parent.Value.Page.Id), "D-1: no placeholder page is made for a requested parent.");
        Assert.Equal(childBefore, waiting.Pages[child.Id]);

        await w.SetBuild(w.B, SiteBuild.Current);
        var after = await w.Pull(w.B, w.A);
        after.FromBufferOf(parent.Changes[0]).AssertDisposition(ChangeDisposition.Applied, "the parent page after the upgrade");
        after.FromBufferOf(parent.Changes[1]).AssertDisposition(ChangeDisposition.Applied, "the parent's first revision");
        after.FromBufferOf(move).AssertDisposition(ChangeDisposition.Applied, "the child's new requested parent");
        Assert.Equal(new Register<EntityRef?>(parent.Value.Page, move.Hlc), (await w.Registers(w.B)).Pages[child.Id].RequestedParent);
        (await w.Replication(w.B)).AssertBufferEmpty();
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    // ---- C-024: rule tests of D-3 ----------------------------------------------------------------

    [CaseFact("C-024", "D-3", "P-4")]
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

        var a2 = await RestoreAssertStoppedBeforeReplay(w, backup);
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
    public async Task C024_a_delete_whose_observed_head_has_not_arrived_waits_for_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var head = await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, first, "from B"));
        await w.Settle();
        var delete = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, page))).Last();
        await w.Settle();

        var a2 = await RestoreAssertStoppedBeforeReplay(w, backup);
        (await w.PullThrough(a2, w.B, delete)).Got(delete).AssertBuffered(BufferReason.MissingDependencies, "the delete at A#2");
        Assert.Equal(
            new ValueSet<EntityRef>([head.Value]),
            (await w.Replication(a2)).AssertBufferHolds(delete, BufferReason.MissingDependencies).MissingDependencies);
        Assert.Empty((await w.Registers(a2)).Pages[page.Id].Deletes);

        (await w.PullThrough(a2, w.B, head.Last())).FromBufferOf(delete).AssertDisposition(ChangeDisposition.Applied, "the delete once its head arrived");
        Assert.Single((await w.Registers(a2)).Pages[page.Id].Deletes);
        await w.CompleteAssertOpen(a2, w.B);
        await w.AssertFreshOk(a2, w.B);
    }

    // ---- C-048: rule tests of D-2 for a tombstone and a purged dependency ------------------------

    [CaseFact("C-048", "D-2")]
    public async Task C048_a_dependency_that_exists_as_a_tombstone_is_satisfied_and_the_change_applies_at_once()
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

    // ---- C-097 and C-093: the purge clauses of case C-053 ----------------------------------------

    [CaseFact("C-097", "N-5", "X-5")]
    public async Task C097_a_purge_does_not_fail_on_a_page_that_names_the_purged_page_as_its_parent_and_leaves_that_page_unchanged()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var child = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Child", "Text") { RequestedParent = page })).Value.Page;
        await w.Settle();
        var childBefore = (await w.Registers(w.A)).Pages[child.Id];

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "shared by mistake"));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(childBefore, (await w.Registers(site)).Pages[child.Id]);
            Assert.All(await w.Removals(site), r => Assert.Equal(RemovalKind.Purge, r.Cause));
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    [CaseFact("C-093", "X-7", "X-5")]
    public async Task C093_an_expunge_changes_a_message_that_cited_the_page_only_by_redacting_it_and_blanking_its_quoted_text()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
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
        var before = (await w.Registers(w.A)).Messages[message.Id];

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "shared by mistake"));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var after = (await w.Registers(site)).Messages[message.Id];
            Assert.True(after.IsRedacted, $"X-7: the message that drew on the expunged page is redacted at {site}.");
            Assert.All(after.Citations, c => Assert.Equal(string.Empty, c.QuotedText));
            Assert.Equal(before.Citations.Select(c => c with { QuotedText = string.Empty }), after.Citations);
            Assert.Equal(
                (before.Message, before.Conversation, before.Role, before.Hlc, before.Origin, before.PromptSources, before.InReplyTo),
                (after.Message, after.Conversation, after.Role, after.Hlc, after.Origin, after.PromptSources, after.InReplyTo));
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    /// <summary>
    /// Restores A from a backup with the peer reachable, stopping before the replay, asserts that it
    /// stopped there, and returns the new instance, which then receives the two streams in the order
    /// the test pulls them.
    /// </summary>
    private static async Task<SiteRef> RestoreAssertStoppedBeforeReplay(SpecWorld w, BackupRef backup)
    {
        var report = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, report.Step);
        return report.Instance;
    }
}
