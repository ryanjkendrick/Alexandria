using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that seeds 1097 and 1091 of round eighteen showed and decision 76 settles (items M64 and M65). Each item with a control beside it. These run on
// the model alone, whichever implementation the run selects.
public sealed class DecisionSeventySixModelTests
{
    // ---- M64: K-2, P-9 (decision 76) -----------------------------------------------------------------------------------------------------------

    // "The counter is stored with every transaction the site commits, the site-local ones included" (K-2). A runs 30 seconds and the sites settle; A's build is set to one
    // whose rule version is 2, which carries the re-projection step (P-9); 10 seconds pass and A's build is set back to the current one, whose rule version is not the
    // one the projections were then computed under, so it carries the step again. A is then backed up and restored: the restored instance starts from the counter the
    // second step stored. The model stored nothing at a change of build, and the restored instance started 10 seconds behind.
    [RuleFact("K-2", "P-9")]
    public async Task M64_a_change_of_build_that_carries_the_re_projection_step_stores_the_running_time_counter()
    {
        await using var w = await ModelWorld();
        await w.Clock(w.A, new ClockStep.Elapse(TimeSpan.FromSeconds(30)));
        await w.Settle();
        await w.SetBuild(w.A, Builds.Rules(2, 1));
        await w.Clock(w.A, new ClockStep.Elapse(TimeSpan.FromSeconds(10)));
        await w.SetBuild(w.A, SiteBuild.Current);
        var stored = (await w.Replication(w.A)).Clocks.RunningTime;
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true });

        Assert.Equal(TimeSpan.Zero, (await w.Replication(restored.Instance)).Clocks.RunningTime - stored);
    }

    // The control: "a change of build that leaves the rule version of the stored projections as it is carries no re-projection, commits nothing and stores nothing" (the
    // ruling of M64). A runs 30 seconds and the sites settle; 10 seconds pass and A's build is set to one of the same rule version that cannot read a change type. The
    // restored instance starts from the counter the settling stored: the 10 seconds are not counted. This passed before the change too.
    [RuleFact("K-2", "P-9")]
    public async Task M64_a_change_of_build_that_leaves_the_rule_version_as_it_is_stores_nothing()
    {
        await using var w = await ModelWorld();
        await w.Clock(w.A, new ClockStep.Elapse(TimeSpan.FromSeconds(30)));
        await w.Settle();
        var stored = (await w.Replication(w.A)).Clocks.RunningTime;
        await w.Clock(w.A, new ClockStep.Elapse(TimeSpan.FromSeconds(10)));
        await w.SetBuild(w.A, Builds.Unknown(EntityKind.Message, OperationKind.Create));
        AssertSetup((await w.Replication(w.A)).Clocks.RunningTime - stored == TimeSpan.FromSeconds(10), "A to have run 10 seconds since the settling");
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true });

        Assert.Equal(TimeSpan.Zero, (await w.Replication(restored.Instance)).Clocks.RunningTime - stored);
    }

    // ---- M65: D-1 (decision 76) ------------------------------------------------------------------------------------------------------------------

    // "So is a message that names, as the message it answers, a message of another conversation: an answer is of its question's conversation, and history is built
    // within one (data model)" (D-1, decision 76). A holds a message in one conversation and writes a message in another whose reply names it: the write is refused as
    // invalid, keeps nothing and moves no HLC. Both messages are users' messages: nothing is checked of their roles. The model committed the write.
    [RuleFact("D-1")]
    public async Task M65_a_message_whose_reply_names_a_message_of_another_conversation_is_refused()
    {
        await using var w = await ModelWorld();
        var (first, question) = await QuestionAtA(w);
        var second = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.General))).Value;
        var logged = (await w.Log(w.A)).Changes.Count;
        var hlc = (await w.Replication(w.A)).LastHlc;

        var outcome = await w.Act(new AddMessage(w.A, w.Admin, second, MessageRole.User, Marker.Of("m65-answer")) { InReplyTo = question });

        outcome.AssertRefused(RefusalKind.Invalid);
        Assert.Equal(logged, (await w.Log(w.A)).Changes.Count);
        Assert.Equal(hlc, (await w.Replication(w.A)).LastHlc);
        Assert.DoesNotContain((await w.Registers(w.A)).Messages.Values, m => m.Conversation == second);
        AssertSetup(first != second, "two conversations");
    }

    // The control: a message whose reply names a message of its own conversation is committed, whatever the two messages' roles.
    [RuleFact("D-1")]
    public async Task M65_a_message_whose_reply_names_a_message_of_its_own_conversation_is_committed()
    {
        await using var w = await ModelWorld();
        var (first, question) = await QuestionAtA(w);

        var answer = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, first, MessageRole.User, Marker.Of("m65-answer")) { InReplyTo = question });

        var held = (await w.Registers(w.A)).Messages[answer.Value.Id];
        Assert.Equal(first, held.Conversation);
        Assert.Equal(question, held.InReplyTo);
    }

    // ---- M66: X-5, X-6, the contract on Removals (round eighteen, part seven) ---------------------------------------------------------------------

    // "A record of removals names rows the instance held" (the contract), and X-5: a change in the buffer that has a purged entity in its scope becomes a stub and leaves
    // the buffer, recorded as a no-op for a purged entity; that stub is the change's payload in the log, not a row. B is restored beside its first instance, and B#2
    // creates a project, which A takes. A writes a page with its first revision; B#1 is given them by a pull from A, without the project, and both wait for it. A
    // expunges the page, and B#1 takes the purge: the two waiting changes are released as no-ops for a purged entity. B#1 never held a row of the page or of the
    // revision, stub or whole, and records no removal. The model recorded the revision's row as removed under the page's purge.
    [RuleFact("X-5", "X-6", "K-3")]
    public async Task M66_a_page_and_revision_that_only_waited_in_the_buffer_leave_no_removal_when_the_page_is_purged()
    {
        await using var w = await ModelWorld();
        var backup = await w.TakeBackup(w.B);
        var b2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
        AssertSetup(b2 != w.B, "B#2 beside B#1");
        var project = (await w.ActAssertCommitted(new CreateProject(b2, w.Admin, "ops", "ops"))).Value;
        await w.Pull(w.A, b2);
        var created = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "m66"))).Value;
        var revision = (await w.Log(w.A)).Changes.Single(c => c.Envelope.EntityType == EntityKind.PageRevision && c.Envelope.EntityId == created.Revision.Id).Ref;
        var waiting = await w.PullInOrder(w.B, w.A, revision);
        waiting.Got(revision).AssertBuffered(BufferReason.MissingDependencies, "the page's first revision at B#1, before the project");
        AssertSetup(!(await w.Registers(w.B)).Projects.ContainsKey(project.Id), "B#1 to hold no project");
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(created.Page), "removed"))).Changes[0];

        await w.PullInOrder(w.B, w.A, purge);

        AssertSetup((await w.Disposition(w.B, revision))?.Kind == DispositionKind.NoOpPurged, "the revision released as a no-op for a purged entity");
        Assert.Empty(await w.Removals(w.B));
    }

    // The control: a revision the instance did apply leaves a row, and the purge of its page removes it: A writes a page with its first revision, which B takes, and A
    // expunges the page; B records the page's row and the revision's row as removed under the page's purge.
    [RuleFact("X-5", "X-6", "K-3")]
    public async Task M66_a_page_and_revision_that_were_applied_are_recorded_as_removed_when_the_page_is_purged()
    {
        await using var w = await ModelWorld();
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        AssertSetup((await w.Registers(w.B)).Revisions.ContainsKey(revision.Id), "B to hold the revision");
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed"));

        await w.Settle();

        var removals = await w.Removals(w.B);
        Assert.Contains(removals, r => r.Row == revision && r.PurgedEntity == page && r.Cause == RemovalKind.Purge);
        Assert.Contains(removals, r => r.Row == page && r.PurgedEntity == page && r.Cause == RemovalKind.Purge);
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------------------------------------

    /// <summary>A conversation at A, and a user's message in it.</summary>
    private static async Task<(EntityRef Conversation, EntityRef Message)> QuestionAtA(SpecWorld w)
    {
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.General))).Value;
        var message = (await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.User, Marker.Of("m65-question")))).Value;
        return (conversation, message);
    }

    /// <summary>Two sites on the model alone.</summary>
    private static async Task<SpecWorld> ModelWorld() =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
