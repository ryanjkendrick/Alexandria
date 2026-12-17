using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_16;

// Rule D-10 (a change buffered for a missing dependency longer than the bound, measured in running
// time, is reported as lost history with the missing identifiers; one buffered as unknown or for
// skew is reported as that and never as lost history; one waiting for an entity named by a purge
// buffered as unknown is reported with that purge; a stub that no purge accounts for is reported,
// after the bound, with the entities of its purge scope, and with the purge instead while that
// purge waits in the buffer), with X-2 (the purge check comes first, so a change with a purged
// entity in its scope is a no-op at once and never waits), D-1, D-9 and X-8 (retention never purges
// a conversation).
// Cases: C-057 (D-10), C-083 (X-2, D-1, D-10), C-096 (D-9, D-10, X-8), C-101 (D-9, D-10),
// C-116 (X-2, D-10).
// Rule tests of D-10 beyond the cases: on C-057, the bound is measured in running time, and a
// change deferred for skew or buffered as unknown, or an embedding set waiting for its generation
// (step 9 of D-4), past the bound is never lost history; on C-116,
// the bound in running time for a stub, the report cleared once the purge arrives, and a stub whose
// purge waits for skew reported with that purge. On C-096, naming X-8, the test asked of the group:
// retention never purges a conversation.
//
// The bound is 24 hours. Reports are read 23 hours (not yet) and 25 hours (reported) after the
// change was stored, never at the bound itself.
public sealed class LostHistoryTests
{
    private static readonly TimeSpan BeforeTheBound = TimeSpan.FromHours(23);
    private static readonly TimeSpan PastTheBound = TimeSpan.FromHours(25);
    private static readonly EntityRef NeverArrives = new(EntityKind.Page, new EntityId(Guid.Parse("0190a000-0000-7000-8000-0000000016d1")));

    // ---- C-057 -----------------------------------------------------------------------------------

    // B holds A's update x. A creates page q, which B does not pull. B is given x again under a new
    // identifier, depending on q as well: it waits for q. 23 hours later nothing is reported; 25
    // hours later it is lost history, naming q, and nothing else reports it. When q does arrive the
    // change leaves the buffer and the report clears.
    [CaseFact("C-057", "D-10")]
    public async Task C057_a_change_whose_dependency_does_not_arrive_is_reported_as_lost_history_after_the_bound_and_not_before()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var x = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "x" });
        await w.Settle();
        var q = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Later", "Text"))).Value.Page;

        var forged = Assert.Single((await w.DeliverForged(w.B, x.Last(), new Forgery.ExtraDependency(q))).Delivered);
        forged.AssertBuffered(BufferReason.MissingDependencies, "x again, also depending on q, which B has not received");
        Assert.Contains(q, (await w.Replication(w.B)).AssertBufferHolds(forged.Change, BufferReason.MissingDependencies).MissingDependencies);

        await w.Elapse(BeforeTheBound);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.LostHistory);

        await w.Elapse(PastTheBound - BeforeTheBound);
        var report = await w.Report(w.B);
        var lost = report.AssertAlertActive(AlertKind.LostHistory);
        Assert.Equal(new HashSet<EntityRef> { q }, lost.SelectMany(a => a.Subjects).ToHashSet());
        Assert.Contains(lost.SelectMany(a => a.Changes), c => c.Id == forged.Change.Id);
        report.AssertNoActiveAlert(AlertKind.BufferedUnknown);
        report.AssertNoActiveAlert(AlertKind.WaitingForUnknownPurge);
        report.AssertNoActiveAlert(AlertKind.ClockSkewDeferred);

        await w.Pull(w.B, w.A);
        await w.Handshake(w.B, w.A);
        (await w.Replication(w.B)).AssertBufferEmpty();
        Assert.Equal(new Register<string>("x", x.Last().Hlc), (await w.Registers(w.B)).Pages[page.Id].Title);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.LostHistory);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-057: rule tests of D-10 ---------------------------------------------------------------

    // The creation of a page below p reaches B again under a new identifier, depending on a page that
    // never arrives as well, after p was expunged. p is in the purge set, which settles a dependency
    // (D-2): the change waits for the other page alone, and the report of lost history names that page
    // and no other, as the buffer does.
    [CaseFact("C-057", "D-10", "D-2")]
    public async Task C057_a_purged_entity_is_not_among_the_missing_ones_a_report_of_lost_history_names()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var below = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Below", "Text") { RequestedParent = page });
        await w.Settle();
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "reason"));
        await w.Settle();

        var forged = Assert.Single((await w.DeliverForged(w.B, below.Changes[0], new Forgery.ExtraDependency(NeverArrives))).Delivered);
        forged.AssertBuffered(BufferReason.MissingDependencies, "the creation again, also depending on a page that never arrives");
        Assert.Equal([NeverArrives], (await w.Replication(w.B)).AssertBufferHolds(forged.Change, BufferReason.MissingDependencies).MissingDependencies);

        await w.Elapse(PastTheBound);

        var lost = Assert.Single((await w.Report(w.B)).AssertAlertActive(AlertKind.LostHistory));
        Assert.Equal([NeverArrives], lost.Subjects);
    }

    // The same forgery, depending on a page that never arrives. B's wall clock then jumps two days:
    // its running time has not moved, so nothing is lost history yet. 25 hours of running time later
    // it is.
    [CaseFact("C-057", "D-10")]
    public async Task C057_the_bound_of_lost_history_is_measured_in_running_time_so_a_wall_clock_jump_reports_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var x = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "x" })).Last();
        await w.Settle();

        // Two days of running first: the bound runs from when the change was buffered, not from the
        // site's first start, which an engine comparing its total running time with 24 hours would.
        await w.Elapse(TimeSpan.FromDays(2));
        await w.Settle();
        var forged = Assert.Single((await w.DeliverForged(w.B, x, new Forgery.ExtraDependency(NeverArrives))).Delivered);
        forged.AssertBuffered(BufferReason.MissingDependencies, "x again, also depending on a page that never arrives");

        await w.Clock(w.B, new ClockStep.JumpWallClock(TimeSpan.FromDays(2)));
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.LostHistory);

        await w.Elapse(w.B, PastTheBound);
        var lost = (await w.Report(w.B)).AssertAlertActive(AlertKind.LostHistory);
        Assert.Contains(NeverArrives, lost.SelectMany(a => a.Subjects));
    }

    // A change deferred for skew (A's clock three days ahead) or buffered as unknown (B does not know
    // the operation) waits past the bound: it is reported as that, with its own remedy, and never as
    // lost history.
    [CaseTheory("C-057", "D-10")]
    [InlineData("skew")]
    [InlineData("unknown")]
    public async Task C057_a_change_deferred_for_skew_or_buffered_as_unknown_past_the_bound_is_never_reported_as_lost_history(string reason)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        if (reason == "skew")
        {
            await w.Skew(w.A, TimeSpan.FromDays(3));
        }
        else
        {
            await w.SetBuild(w.B, Builds.Unknown(EntityKind.Page, OperationKind.Update));
        }

        var x = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "x" })).Last();
        (await w.Pull(w.B, w.A)).Got(x).AssertBuffered(reason == "skew" ? BufferReason.ClockSkew : BufferReason.UnknownOperation, "setup: A's update at B");

        await w.Elapse(PastTheBound);
        var report = await w.Report(w.B);
        report.AssertAlertActive(reason == "skew" ? AlertKind.ClockSkewDeferred : AlertKind.BufferedUnknown);
        report.AssertNoActiveAlert(AlertKind.LostHistory);
    }

    // An embedding set held at step 9 of D-4 (AwaitingGeneration) past the bound: B has the lower
    // identifier and is not the origin of r. A is backed up while both sites serve the space. Cut
    // off, B publishes text "Y" for r and A, a second later, "X"; healed and settled, A's text has
    // won at B, which embeds it (eB). A is restored and replays B's stream alone, through eB: gB
    // creates the row with "Y", published by B, and eB, of "X", meets that row of another hash that
    // the origin did not publish, so it waits for the origin's generation. 25 hours of running time
    // later it still waits, and is reported neither as lost history nor as waiting for a purge. A's
    // old stream then brings the origin's text, and the set leaves the buffer under D-4's own
    // re-judging. (The recipe of group P0-15's step 9 test on C-035.)
    [CaseFact("C-057", "D-10")]
    public async Task C057_an_embedding_set_waiting_for_its_generation_past_the_bound_is_never_reported_as_lost_history()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("B");
        await w.Settle();
        var spec = new EmbeddingSpaceSpec(ModelBackend.Builtin, "model-file-hash", "mean-pooling", 4);
        var space = (await w.ActAssertCommitted(new CreateEmbeddingSpace(w.A, w.Admin, spec))).Value;
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(
            w.A, w.Admin, new ModelProfileSpec("Embedding", ModelRole.Embedding, spec.Backend, spec.ModelIdentity) { EmbeddingSpace = space }))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)))).Value;
        await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, SettingKeys.ActiveChunkingConfigurationId, configuration.Id.ToString()));
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            await w.ActAssertCommitted(new SetEmbeddingRole(site, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        }

        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new PublishGeneration(w.B, w.Jobs, revision, page, 1, 1, configuration, new ValueList<string>(["Y"])));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var gA = await w.ActAssertCommitted(new PublishGeneration(w.A, w.Jobs, revision, page, 1, 1, configuration, new ValueList<string>(["X"])));
        await w.Heal(w.A, w.B);
        await w.Settle();
        AssertSetup((await w.Registers(w.B)).Generations[gA.Value.Generation.Id].OutputHash == gA.Value.OutputHash, "the origin's text to have won at B");
        var eB = (await w.ActAssertCommitted(new PublishEmbeddings(w.B, w.Jobs, revision, page, gA.Value.Generation, space))).Last();
        await w.Settle();

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, "the restore to stop before its replay");
        var a2 = restored.Instance;
        (await w.PullInOrder(a2, w.B, eB)).Got(eB).AssertBuffered(BufferReason.AwaitingGeneration, "B's set at the restored instance, meeting B's row of another text (step 9)");

        await w.Elapse(PastTheBound);
        (await w.Replication(a2)).AssertBufferHolds(eB, BufferReason.AwaitingGeneration);
        var report = await w.Report(a2);
        report.AssertNoActiveAlert(AlertKind.LostHistory);
        report.AssertNoActiveAlert(AlertKind.WaitingForUnknownPurge);

        await w.CompleteAssertOpen(a2, w.B);
        (await w.Replication(a2)).AssertBufferEmpty();
        await w.AssertFreshOk(a2, w.B);
    }

    // ---- C-083 -----------------------------------------------------------------------------------

    // During a partition B deletes conversation c (a purge, X-8) while A adds a question q to it and
    // an answer a to q. At B both arrive after the purge: each is a no-op at once, though neither c's
    // row nor q's exists there, since the purge check comes before the dependency check. Neither is
    // buffered or moves the clock, and nothing is reported as lost history after the bound.
    [CaseFact("C-083", "X-2", "D-1", "D-10")]
    public async Task C083_an_answer_whose_question_was_itself_a_no_op_is_a_no_op_at_once_and_never_lost_history()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new DeleteConversation(w.B, w.Admin, conversation));
        var question = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.User, "q"));
        var answer = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "a") { InReplyTo = question.Value });
        await w.Heal(w.A, w.B);

        var pull = await w.Pull(w.B, w.A);
        foreach (var (change, name) in new[] { (question.Last(), "the question"), (answer.Last(), "the answer") })
        {
            var got = pull.Got(change).AssertDisposition(ChangeDisposition.NoOpPurged, name).AssertMovedClock(false, name);
            Assert.Null(got.Buffered);
        }

        (await w.Replication(w.B)).AssertBufferEmpty();
        Assert.False((await w.Registers(w.B)).Messages.ContainsKey(question.Value.Id));

        await w.Elapse(PastTheBound);
        var report = await w.Report(w.B);
        report.AssertNoActiveAlert(AlertKind.LostHistory);
        report.AssertNoActiveAlert(AlertKind.WaitingForUnknownPurge);
        await w.AssertFreshOk(w.A, w.B);
    }

    // The question is still to come. A writes q to conversation c and is backed up; B never takes
    // q. A is restored from the backup with B in reach: the restored instance holds q under A's old,
    // now retired, incarnation. Cut off again, B deletes c and the restored instance answers q under
    // its new incarnation. B pulls the answer's stream alone: the answer arrives before q, a no-op at
    // once, not buffered for q. q follows, a no-op too; nothing is lost history.
    [CaseFact("C-083", "X-2", "D-1", "D-10")]
    public async Task C083_an_answer_that_arrives_before_its_question_after_the_conversations_purge_is_a_no_op_at_once_and_never_lost_history()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        await w.Settle();
        var question = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.User, "q"));
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, "the restore to replay from B and open");
        var a2 = restored.Instance;
        await w.Cut(a2, w.B);
        await w.ActAssertCommitted(new DeleteConversation(w.B, w.Admin, conversation));
        var answer = await w.ActAssertCommitted(new AddMessage(a2, w.Admin, conversation, MessageRole.Assistant, "a") { InReplyTo = question.Value });
        AssertSetup(answer.Last().Coordinates.Incarnation != question.Last().Coordinates.Incarnation, "the answer and the question to be in two streams");
        await w.Heal(a2, w.B);

        var pull = await w.PullInOrder(w.B, a2, answer.Last());
        var got = pull.Got(answer.Last()).AssertDisposition(ChangeDisposition.NoOpPurged, "the answer, ahead of its question").AssertMovedClock(false, "the answer");
        Assert.Null(got.Buffered);
        Assert.False((await w.Registers(w.B)).Messages.ContainsKey(question.Value.Id), "Setup: the question is still to come at B.");
        (await w.Replication(w.B)).AssertBufferEmpty();

        await w.Elapse(PastTheBound);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.LostHistory);

        (await w.Pull(w.B, a2)).Got(question.Last()).AssertDisposition(ChangeDisposition.NoOpPurged, "the question, after its answer");
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.LostHistory);
        await w.AssertFreshOk(a2, w.B);
    }

    // ---- C-096 -----------------------------------------------------------------------------------

    // A implements removal version 2 for conversations and B version 1. A deletes conversation c: B
    // buffers the purge as unknown. B, still holding c, accepts a message m to it. 25 hours later
    // the purge is reported as buffered unknown and never as lost history. After B's upgrade the
    // next exchange applies the purge whole: c and m are gone at B, m's change is a stub, A receives
    // that stub as a no-op, and m's text is nowhere.
    [CaseFact("C-096", "D-9", "D-10", "X-8")]
    public async Task C096_a_purge_of_a_removal_version_the_receiver_does_not_implement_waits_as_unknown_and_removes_what_was_accepted_meanwhile_once_applied()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.SetBuild(w.A, Builds.Removal(EntityKind.Conversation, 2));
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        await w.Settle();
        var marker = Marker.Of("C096");

        var purge = (await w.ActAssertCommitted(new DeleteConversation(w.A, w.Admin, conversation))).Changes[0];
        (await w.Pull(w.B, w.A)).Got(purge).AssertBuffered(BufferReason.UnknownOperation, "A's purge of removal version 2 at B");
        var message = await w.ActAssertCommitted(new AddMessage(w.B, w.Admin, conversation, MessageRole.User, marker));
        Assert.True((await w.Registers(w.B)).Conversations.ContainsKey(conversation.Id), "D-9: what B holds of c stays until the purge is applied.");

        await w.Elapse(PastTheBound);
        var report = await w.Report(w.B);
        Assert.Contains(report.AssertAlertActive(AlertKind.BufferedUnknown).SelectMany(a => a.Changes), c => c.Id == purge.Id);
        report.AssertNoActiveAlert(AlertKind.LostHistory);

        await w.SetBuild(w.B, Builds.Removal(EntityKind.Conversation, 2));
        (await w.Pull(w.B, w.A)).FromBufferOf(purge).AssertDisposition(ChangeDisposition.Applied, "the purge at B after its upgrade");
        var atB = await w.Registers(w.B);
        Assert.True(atB.PurgeSet.ContainsKey(conversation.Id));
        Assert.False(atB.Conversations.ContainsKey(conversation.Id));
        Assert.False(atB.Messages.ContainsKey(message.Value.Id), "D-9: a write B accepted meanwhile is removed with the purge.");
        Assert.Equal(StoredForm.Stub, (await w.StoredChange(w.B, message.Last()))?.Form);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.BufferedUnknown);

        // B's purge stubbed its copy of m's change, so A is served a stub: a no-op as a stub, though
        // A knows the purge (X-2).
        await w.Settle();
        (await w.Disposition(w.A, message.Last())).AssertDisposition(ChangeDisposition.NoOpStub, "B's message at A, served as a stub after B applied the purge");
        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-096: rule test of X-8 -----------------------------------------------------------------

    // A conversation with a message, and a deleted page, both 91 days old, the peer current: A's
    // retention purges the page and not the conversation, and B's purges nothing. A conversation has
    // no tombstone and retention never purges one.
    [CaseFact("C-096", "X-8")]
    public async Task C096_retention_never_purges_a_conversation()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.General))).Value;
        var message = (await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.User, "kept"))).Value;
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Settle();

        Assert.Equal(new[] { page }, (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
        await w.Settle();
        Assert.Empty((await w.RunJob(w.B, SiteJob.Retention)).PurgesIssued);
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.False(registers.PurgeSet.ContainsKey(conversation.Id), $"X-8: retention never purges a conversation ({site}).");
            Assert.True(registers.Conversations.ContainsKey(conversation.Id));
            Assert.True(registers.Messages.ContainsKey(message.Id));
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-101 -----------------------------------------------------------------------------------

    // A implements removal version 2 for revisions and B version 1. During a partition A adds r1,
    // expunges it (which stubs r1's change at A) and adds r2 on r1. At B: r1 arrives as a stub, a
    // no-op; the purge x waits as unknown; r2 waits for r1, which neither exists nor is purged at B.
    // After the bound r2 is reported as waiting for that purge, with it, and not as lost history,
    // and r1's stub is reported with x and not as a stub no purge accounts for. After B's upgrade x
    // applies, creating r1's stub row, and r2 then applies.
    [CaseFact("C-101", "D-9", "D-10")]
    public async Task C101_a_change_waiting_for_an_entity_whose_purge_is_buffered_as_unknown_is_reported_with_that_purge_and_applies_after_the_upgrade()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.SetBuild(w.A, Builds.Removal(EntityKind.PageRevision, 2));
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Cut(w.A, w.B);
        var r1 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "r1"));
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r1.Value), "removed"))).Changes[0];
        var r2 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r1.Value, "r2"));
        await w.Heal(w.A, w.B);

        var pull = await w.Pull(w.B, w.A);
        pull.Got(r1.Changes[0]).AssertDisposition(ChangeDisposition.NoOpStub, "r1, stubbed by A's purge");
        pull.Got(purge).AssertBuffered(BufferReason.UnknownOperation, "the purge of removal version 2");
        pull.Got(r2.Changes[0]).AssertBuffered(BufferReason.MissingDependencies, "r2, whose parent r1 is absent at B");
        Assert.Contains(r1.Value, (await w.Replication(w.B)).AssertBufferHolds(r2.Changes[0], BufferReason.MissingDependencies).MissingDependencies);

        await w.Elapse(BeforeTheBound);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.WaitingForUnknownPurge);

        await w.Elapse(PastTheBound - BeforeTheBound);
        var report = await w.Report(w.B);
        var waiting = report.AssertAlertActive(AlertKind.WaitingForUnknownPurge).SelectMany(a => a.Changes).ToList();
        Assert.Contains(waiting, c => c.Id == r2.Changes[0].Id);
        Assert.Contains(waiting, c => c.Id == purge.Id);
        var unknown = report.AssertAlertActive(AlertKind.BufferedUnknown).SelectMany(a => a.Changes).ToList();
        Assert.Contains(unknown, c => c.Id == purge.Id);
        Assert.Contains(unknown, c => c.Id == r1.Changes[0].Id);
        report.AssertNoActiveAlert(AlertKind.LostHistory);
        report.AssertNoActiveAlert(AlertKind.StubWithoutPurge);

        await w.SetBuild(w.B, Builds.Removal(EntityKind.PageRevision, 2));
        (await w.Pull(w.B, w.A)).FromBufferOf(purge).AssertDisposition(ChangeDisposition.Applied, "the purge at B after its upgrade");
        await w.Handshake(w.B, w.A);
        (await w.Disposition(w.B, r2.Changes[0])).AssertDisposition(ChangeDisposition.Applied, "r2, once r1 is purged at B");
        (await w.Replication(w.B)).AssertBufferEmpty();
        Assert.True((await w.Registers(w.B)).Revisions[r1.Value.Id].IsStub, "X-6: the purge created r1's stub row at B.");
        var after = await w.Report(w.B);
        after.AssertNoActiveAlert(AlertKind.WaitingForUnknownPurge);
        after.AssertNoActiveAlert(AlertKind.BufferedUnknown);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-116 -----------------------------------------------------------------------------------

    // A creates p (its creation and first revision, which B has not pulled) and expunges it, which
    // stubs those two changes at A. B takes the two stubs and not the purge, and A stops for good.
    // 23 hours later nothing is reported; 25 hours later B reports the two stubs that no purge
    // accounts for, with the entities of their purge scopes: {p} for the creation, {r0, p} for the
    // revision. B holds no content of p.
    [CaseFact("C-116", "X-2", "D-10")]
    public async Task C116_stubs_served_by_an_instance_that_stopped_before_serving_their_purge_are_reported_after_the_bound()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var marker = Marker.Of("C116");
        var created = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", marker));
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(created.Value.Page), "removed"));
        var streamA = await w.CurrentStream(w.A);

        var batch = await w.PullBatch(w.B, w.A, streamA, 2);
        batch.Got(created.Changes[0]).AssertDisposition(ChangeDisposition.NoOpStub, "p's creation, stubbed at A");
        batch.Got(created.Changes[1]).AssertDisposition(ChangeDisposition.NoOpStub, "p's first revision, stubbed at A");
        Assert.False((await w.Registers(w.B)).PurgeSet.ContainsKey(created.Value.Page.Id), "Setup: B has not received the purge.");

        await w.StopInstance(w.A);
        await w.Elapse(w.B, BeforeTheBound);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.StubWithoutPurge);

        await w.Elapse(w.B, PastTheBound - BeforeTheBound);
        var report = await w.Report(w.B);
        AssertStubsReported(report, created.Changes, created.Value.Page, created.Value.Revision);
        report.AssertNoActiveAlert(AlertKind.LostHistory);
        await w.AssertNoText(w.B, marker);
    }

    // ---- C-116: rule tests of D-10 ---------------------------------------------------------------

    // The same stubs; A is stopped and B's wall clock jumps two days: its running time has not moved,
    // so no stub is reported. After 25 hours of running time they are. A then comes back and serves
    // the purge: once p is in B's purge set the report clears.
    [CaseFact("C-116", "X-2", "D-10")]
    public async Task C116_the_bound_for_a_stub_is_measured_in_running_time_and_its_report_clears_once_the_purge_arrives()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();

        // Two days of running first: the bound runs from when the stubs were stored, not from the
        // site's first start.
        await w.Elapse(TimeSpan.FromDays(2));
        await w.Settle();
        var created = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"));
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(created.Value.Page), "removed"))).Changes[0];
        var streamA = await w.CurrentStream(w.A);
        await w.PullBatch(w.B, w.A, streamA, 2);
        await w.StopInstance(w.A);

        await w.Clock(w.B, new ClockStep.JumpWallClock(TimeSpan.FromDays(2)));
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.StubWithoutPurge);

        await w.Elapse(w.B, PastTheBound);
        AssertStubsReported(await w.Report(w.B), created.Changes, created.Value.Page, created.Value.Revision);

        await w.StartInstance(w.A);
        (await w.Pull(w.B, w.A)).Got(purge).AssertDisposition(ChangeDisposition.Applied, "A's purge at B, at last");
        Assert.True((await w.Registers(w.B)).PurgeSet.ContainsKey(created.Value.Page.Id));
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.StubWithoutPurge);
    }

    // A's clock is two hours ahead. A creates p and expunges it; B takes the two stubs, no-ops never
    // judged for skew, and defers the purge for skew. 25 hours later, with no exchange in between, the
    // purge still waits: the stubs are reported with it, in its skew alert, and not as stubs no purge
    // accounts for. The next exchange judges the buffer again and applies the purge; both reports
    // clear.
    [CaseFact("C-116", "X-2", "D-10")]
    public async Task C116_a_stub_whose_purge_is_deferred_for_skew_is_reported_with_that_purge_and_not_as_unaccounted_for()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        await w.Skew(w.A, TimeSpan.FromHours(2));
        var created = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"));
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(created.Value.Page), "removed"))).Changes[0];

        var pull = await w.Pull(w.B, w.A);
        pull.Got(created.Changes[0]).AssertDisposition(ChangeDisposition.NoOpStub, "p's creation, a stub").AssertMovedClock(false, "a stub");
        pull.Got(created.Changes[1]).AssertDisposition(ChangeDisposition.NoOpStub, "p's first revision, a stub").AssertMovedClock(false, "a stub");
        pull.Got(purge).AssertBuffered(BufferReason.ClockSkew, "the purge, two hours ahead");

        await w.Elapse(PastTheBound);
        var report = await w.Report(w.B);
        report.AssertNoActiveAlert(AlertKind.StubWithoutPurge);
        var deferred = report.AssertAlertActive(AlertKind.ClockSkewDeferred).SelectMany(a => a.Changes).ToList();
        Assert.Contains(deferred, c => c.Id == created.Changes[0].Id);
        Assert.Contains(deferred, c => c.Id == created.Changes[1].Id);

        (await w.Pull(w.B, w.A)).FromBufferOf(purge).AssertDisposition(ChangeDisposition.Applied, "the purge, judged again once B's clock has passed it");
        var after = await w.Report(w.B);
        after.AssertNoActiveAlert(AlertKind.ClockSkewDeferred);
        after.AssertNoActiveAlert(AlertKind.StubWithoutPurge);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- helpers ---------------------------------------------------------------------------------

    private static void AssertStubsReported(SiteReport report, ValueList<ChangeRef> stubs, params EntityRef[] scope)
    {
        var alerts = report.AssertAlertActive(AlertKind.StubWithoutPurge);
        Assert.Equal(stubs.Select(c => c.Id).ToHashSet(), alerts.SelectMany(a => a.Changes).Select(c => c.Id).ToHashSet());
        Assert.Equal(scope.ToHashSet(), alerts.SelectMany(a => a.Subjects).ToHashSet());
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the world did not reach the state the test arranged.");
}
