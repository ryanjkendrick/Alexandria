using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that decision 74 settled, and one the contract on forgeries settles (items M54 to M56). One test or a small group for each item, written from
// the rule's sentence. These run on the model alone, whichever implementation the run selects.
public sealed class DecisionSeventyFourModelTests
{
    private const string Reason = "removed";

    private static readonly TimeSpan NinetyOneDays = TimeSpan.FromDays(91);

    // ---- M54: X-7 (decision 74) ---------------------------------------------------------------------------------------------------------------

    // "So is an expunge that names no entity: it has nothing to purge, and its audit event would record an expunge that was none" (X-7, decision 74). An expunge of named
    // entities that names none, with a reason: refused as invalid, with nothing logged, no audit event, no HLC stamped, and nothing more for the peer to be sent. The model
    // accepted it and committed an audit event of an expunge that purged nothing.
    [RuleFact("X-7")]
    public async Task M54_an_expunge_that_names_no_entity_is_refused_as_invalid_and_keeps_nothing()
    {
        await using var w = await ModelWorld();
        await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var logged = (await w.Log(w.A)).Changes.Count;
        var audited = (await w.Registers(w.A)).AuditEvents.Count;
        var last = (await w.Replication(w.A)).LastHlc;

        var outcome = await w.Act(new Expunge(w.A, w.Admin, new ExpungeTarget.Entities(ValueList<EntityRef>.Empty), Reason));

        outcome.AssertRefused(RefusalKind.Invalid);
        Assert.Empty(outcome.Changes);
        Assert.Null(outcome.Hlc);
        Assert.Equal(logged, (await w.Log(w.A)).Changes.Count);
        Assert.Equal(audited, (await w.Registers(w.A)).AuditEvents.Count);
        Assert.Equal(last, (await w.Replication(w.A)).LastHlc);
        Assert.Empty((await w.Pull(w.B, w.A)).Delivered);
    }

    // ---- M55: D-9 (decision 74) -----------------------------------------------------------------------------------------------------------------

    // Form 1. A change of build judges nothing by itself: what a waiting change is recorded as waiting for, and what is reported of it, stay as they were until it is next
    // judged (D-9, decision 74; the contract on SetBuild). A writes a message m drawing on its page p; B holds p and not the conversation, and is given m (a forged copy at
    // other coordinates), which waits for the conversation. B's build is then lowered to one that cannot read messages: m still shows as waiting for the conversation, and
    // no alert of an unknown change is raised. The model showed m as unknown from the moment the build was lowered.
    [RuleFact("D-9")]
    public async Task M55_lowering_the_build_leaves_a_waiting_message_shown_as_waiting_for_its_dependency()
    {
        await using var w = await ModelWorld();
        var m = await MessageWaitingAtB(w, Marker.Of("m55-shown"));

        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Message, OperationKind.Create));

        await AssertShownWaitingForConversation(w, m);
    }

    // Form 2. "A purge issued or applied meanwhile neither redacts it nor blanks its quoted text" (D-9, decision 74), and a purge is not a judgement of it. The same start,
    // and p is expunged while B's build is low: by B itself, or at A with the purge given to B outside an exchange. m stays whole at B and still shows as waiting for the
    // conversation. The model stored it redacted at once, judging it under the build it arrived with.
    [RuleTheory("D-9", "X-7")]
    [InlineData("issued at B")]
    [InlineData("received at B")]
    public async Task M55_a_waiting_message_a_build_cannot_now_read_is_left_whole_by_a_purge(string how)
    {
        await using var w = await ModelWorld();
        var text = Marker.Of("m55-whole");
        var m = await MessageWaitingAtB(w, text);
        var waiting = m.Waiting;

        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Message, OperationKind.Create));
        var expunge = await w.ActAssertCommitted(new Expunge(how == "issued at B" ? w.B : w.A, w.Admin, ExpungeTarget.Of(m.Page), Reason));
        if (how == "received at B")
        {
            var purge = expunge.Changes[0];
            AssertSetup((await w.StoredChange(w.A, purge))?.Envelope.Operation == OperationKind.Purge, "the expunge's first change to be its purge");
            var forged = Assert.Single((await w.DeliverForged(w.B, purge, new Forgery.OtherCoordinates())).Delivered);
            AssertSetup(forged.Disposition?.Kind == DispositionKind.Applied, "the purge applied at B");
        }

        AssertSetup((await w.Registers(w.B)).PurgeSet.ContainsKey(m.Page.Id), "p purged at B");
        Assert.Equal(StoredForm.Whole, (await w.StoredChange(w.B, waiting))?.Form);
        Assert.Null(await w.Disposition(w.B, waiting));
        await AssertShownWaitingForConversation(w, m);
        Assert.False((await w.Registers(w.B)).Messages.ContainsKey(m.Message.Id));
    }

    // Form 3. The same start, and B expunges p while its build is low; B's build is then raised, and the conversation's creation reaches B outside an exchange (a forged
    // copy at other coordinates). The arrival of what m waits for judges m, under the build B runs then, which reads it: m is applied, in the redacted form the purge set
    // gives it. Nothing that happened while the build was low holds it back. The model, which had marked m unknown when the build was lowered, kept it waiting.
    [RuleFact("D-9", "X-7")]
    public async Task M55_a_dependency_that_arrives_after_the_build_is_raised_again_applies_the_waiting_message_redacted()
    {
        await using var w = await ModelWorld();
        var text = Marker.Of("m55-raised");
        var m = await MessageWaitingAtB(w, text);
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Message, OperationKind.Create));
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(m.Page), Reason));
        await w.SetBuild(w.B, SiteBuild.Current);
        await AssertShownWaitingForConversation(w, m);

        var delivery = await w.DeliverForged(w.B, m.ConversationCreation, new Forgery.OtherCoordinates());

        AssertSetup((await w.Registers(w.B)).Conversations.ContainsKey(m.Conversation.Id), "the conversation created at B");
        Assert.Equal(ChangeDisposition.Applied, await w.Disposition(w.B, m.Waiting));
        Assert.Contains(delivery.FromBuffer, d => d.Change.Id == m.Waiting.Id && d.Disposition == ChangeDisposition.Applied);
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.B, m.Waiting))?.Form);
        Assert.True((await w.Registers(w.B)).Messages[m.Message.Id].IsRedacted);
        Assert.True((await w.FindText(w.B, text)).IsEmpty, "X-7: no copy of the redacted message's content at B");
    }

    // Form 4. "... and a dependency that arrives meanwhile leaves it waiting, as unknown. It is given its form, and applied, when a build that reads it judges it again"
    // (D-9, decision 74). The same start, and B expunges p; the conversation's creation then reaches B outside an exchange (a forged copy at other coordinates), while B's
    // build still cannot read messages. That arrival judges m, under the low build: from then m waits as unknown, whole, and no row of it is held. B's build is raised:
    // nothing is judged again, so m still waits as unknown. In the next exchange, a handshake, B judges m again under a build that reads it: m is applied, in the redacted
    // form the purge set gives it then. The model applied m when its dependency arrived, under the build it was last judged under.
    [RuleFact("D-9", "X-7")]
    public async Task M55_a_dependency_that_arrives_while_the_build_cannot_read_the_waiting_message_leaves_it_waiting_as_unknown()
    {
        await using var w = await ModelWorld();
        var text = Marker.Of("m55-waits");
        var m = await MessageWaitingAtB(w, text);
        var waiting = m.Waiting;
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Message, OperationKind.Create));
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(m.Page), Reason));

        var arrived = Assert.Single((await w.DeliverForged(w.B, m.ConversationCreation, new Forgery.OtherCoordinates())).Delivered);

        AssertSetup((await w.Registers(w.B)).Conversations.ContainsKey(m.Conversation.Id), $"the conversation created at B (its copy was {arrived.Disposition?.Kind.ToString() ?? arrived.Buffered?.ToString()})");
        Assert.Null(await w.Disposition(w.B, waiting));
        Assert.Equal(StoredForm.Whole, (await w.StoredChange(w.B, waiting))?.Form);
        Assert.False((await w.Registers(w.B)).Messages.ContainsKey(m.Message.Id));
        (await w.Replication(w.B)).AssertBufferHolds(waiting, BufferReason.UnknownOperation);
        Assert.Contains((await w.Report(w.B)).AssertAlertActive(AlertKind.BufferedUnknown).SelectMany(a => a.Changes), c => c.Id == waiting.Id);

        await w.SetBuild(w.B, SiteBuild.Current);
        Assert.Null(await w.Disposition(w.B, waiting));
        Assert.Equal(StoredForm.Whole, (await w.StoredChange(w.B, waiting))?.Form);
        (await w.Replication(w.B)).AssertBufferHolds(waiting, BufferReason.UnknownOperation);

        await w.Handshake(w.B, w.A);

        Assert.Equal(ChangeDisposition.Applied, await w.Disposition(w.B, waiting));
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.B, waiting))?.Form);
        Assert.True((await w.Registers(w.B)).Messages[m.Message.Id].IsRedacted);
        Assert.True((await w.FindText(w.B, text)).IsEmpty, "X-7: no copy of the redacted message's content at B");
    }

    // A purge acts on a waiting change in the purge's own transaction, under the build the site runs then: if that build reads the change, the change is given the form
    // that purge gives (D-9, X-7, decision 74, as ruled for round eighteen). The same start; B's build is lowered and raised again, which judges nothing, and B then expunges
    // p. The build B runs reads m, so the expunge redacts m at once; m is not judged by it, so it still shows as waiting for the conversation. The model held m's form from
    // the moment the build was lowered until m was next judged, and kept it whole.
    [RuleFact("D-9", "X-7")]
    public async Task M55_an_expunge_after_the_build_is_raised_again_redacts_the_waiting_message_at_once()
    {
        await using var w = await ModelWorld();
        var text = Marker.Of("m55-after");
        var m = await MessageWaitingAtB(w, text);
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Message, OperationKind.Create));
        await w.SetBuild(w.B, SiteBuild.Current);

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(m.Page), Reason));

        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.B, m.Waiting))?.Form);
        Assert.True((await w.FindText(w.B, text)).IsEmpty, "X-7: no copy of the redacted message's content at B");
        Assert.Null(await w.Disposition(w.B, m.Waiting));
        await AssertShownWaitingForConversation(w, m);
    }

    // The same rule, for a second purge. B's build is lowered, B expunges p, which passes m by, and the build is raised again. B then expunges a second page q that m also
    // draws on: the build B runs reads m, so that expunge redacts m at once. The model kept m whole.
    [RuleFact("D-9", "X-7")]
    public async Task M55_an_expunge_of_a_second_entity_the_waiting_message_draws_on_after_the_raise_redacts_it()
    {
        await using var w = await ModelWorld();
        var text = Marker.Of("m55-second");
        var m = await MessageWaitingAtB(w, text, withOtherPages: true);
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Message, OperationKind.Create));
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(m.Page), Reason));
        AssertSetup((await w.StoredChange(w.B, m.Waiting))?.Form == StoredForm.Whole, "m left whole by the expunge of p");
        await w.SetBuild(w.B, SiteBuild.Current);

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(m.SecondPage!.Value), Reason));

        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.B, m.Waiting))?.Form);
        Assert.True((await w.FindText(w.B, text)).IsEmpty, "X-7: no copy of the redacted message's content at B");
        Assert.Null(await w.Disposition(w.B, m.Waiting));
        await AssertShownWaitingForConversation(w, m);
    }

    // "A purge that passed while the build could not read the change is not made up for by a change of build, nor by a later purge of some other entity: the change gets
    // the form of the whole purge set only when it is next judged" (decision 74, as ruled for round eighteen). B's build is lowered, B expunges p, which passes m by, and the
    // build is raised again. B then expunges a page that m does not name: m stays whole, and still shows as waiting for the conversation. When the conversation's creation
    // reaches B (a forged copy at other coordinates), that arrival judges m under a build that reads it, and m is applied in the form of the whole purge set: redacted.
    [RuleFact("D-9", "X-7")]
    public async Task M55_a_purge_of_an_entity_the_waiting_message_does_not_name_does_not_make_up_for_one_that_passed_it_by()
    {
        await using var w = await ModelWorld();
        var text = Marker.Of("m55-unrelated");
        var m = await MessageWaitingAtB(w, text, withOtherPages: true);
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Message, OperationKind.Create));
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(m.Page), Reason));
        await w.SetBuild(w.B, SiteBuild.Current);

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(m.UnnamedPage!.Value), Reason));

        AssertSetup((await w.Registers(w.B)).PurgeSet.ContainsKey(m.UnnamedPage!.Value.Id), "the unnamed page purged at B");
        Assert.Equal(StoredForm.Whole, (await w.StoredChange(w.B, m.Waiting))?.Form);
        Assert.Null(await w.Disposition(w.B, m.Waiting));
        await AssertShownWaitingForConversation(w, m);

        await w.DeliverForged(w.B, m.ConversationCreation, new Forgery.OtherCoordinates());

        AssertSetup((await w.Registers(w.B)).Conversations.ContainsKey(m.Conversation.Id), "the conversation created at B");
        Assert.Equal(ChangeDisposition.Applied, await w.Disposition(w.B, m.Waiting));
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.B, m.Waiting))?.Form);
        Assert.True((await w.FindText(w.B, text)).IsEmpty, "X-7: no copy of the redacted message's content at B");
    }

    // D-5: "a build older than the one that buffered a set under step 9 of D-4 judges the set again as unknown (D-9), and the set holds the watermark from then"; and D-9
    // (decision 74): what a site does to a change that waits follows the build it runs now. As in M51 of decision 73, B's set waits at A under step 9 for g, whose chunks
    // nobody holds, and A's build is then lowered to one that cannot read an embedding set. A derives g again, storing its chunks, which judges the set again (D-4): the
    // build A runs now cannot read it, so it waits as unknown and holds the watermark from then, and is not applied. The model judged it by D-4 under the build it was last
    // judged under, and applied it.
    [RuleFact("D-9", "D-5", "D-4")]
    public async Task M55_a_waiting_set_judged_again_by_a_local_derivation_under_an_older_build_waits_as_unknown()
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"))).Value;
        await w.Settle();
        var set = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g.Generation, d.Space)).Last();
        var superseding = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "at A"))).Value;
        await w.Pull(w.B, w.A);
        await w.Elapse(NinetyOneDays);
        foreach (var site in new[] { w.A, w.B })
        {
            await w.RunJob(site, SiteJob.ChunkCollection);
            await AssertChunksNotHeld(w, site, g.Generation, "Setup: g collected at both sites");
        }

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(superseding), Reason));
        await w.Pull(w.B, w.A);
        (await w.Pull(w.A, w.B)).Got(set).AssertBuffered(BufferReason.AwaitingGeneration, "B's set at A, which nobody can give g's chunks");
        await w.SetBuild(w.A, Builds.Unknown(EntityKind.EmbeddingSet, OperationKind.PublishEmbeddings));
        AssertSetup(await AppliedAtA(w, set) >= set.Coordinates.Sequence, "nothing judged again when the build changed");

        var again = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"));

        AssertSetup(again.Value.ChunksStored, "g's chunks stored again at A");
        Assert.Null(await w.Disposition(w.A, set));
        (await w.Replication(w.A)).AssertBufferHolds(set, BufferReason.UnknownOperation);
        Assert.Equal(new Sequence(set.Coordinates.Sequence.Value - 1), await AppliedAtA(w, set));
    }

    // ---- M56: the contract on Forgery ----------------------------------------------------------------------------------------------------------

    // "Every forged change is given coordinates of its own: no two forgeries, and no forgery and real change, share coordinates, unless the forgery's kind is one that reuses
    // coordinates on purpose" (the contract on Forgery). A's page creation writes two changes at sequences k and k+1 of A's stream, and B holds both. B is given a forged
    // copy at other coordinates of the change at k+1, then of the change at k: each has coordinates of its own, neither is a real change's, and neither is turned away for
    // coordinates held under another identifier. The model gave the second the first's coordinates and rejected it.
    [RuleFact("D-7", "I-9")]
    public async Task M56_forged_copies_of_two_changes_of_one_stream_have_coordinates_of_their_own()
    {
        await using var w = await ModelWorld();
        var (first, second) = await TwoChangesOfOneStream(w);

        var later = Assert.Single((await w.DeliverForged(w.B, second, new Forgery.OtherCoordinates())).Delivered);
        var earlier = Assert.Single((await w.DeliverForged(w.B, first, new Forgery.OtherCoordinates())).Delivered);

        AssertOwnCoordinates(later.Change, earlier.Change, first, second);
        Assert.False(later.Disposition is { Rejection: RejectionReason.CoordinatesReused });
        Assert.False(earlier.Disposition is { Rejection: RejectionReason.CoordinatesReused });
    }

    // The same across a backup and its restore: "a restored instance holds the forgeries of the instance its backup was taken from" and gives a new forgery none of their
    // coordinates. B is given a forged copy of the change at k+1 and is backed up; the instance restored from that backup is given a forged copy of the change at k. The
    // two have coordinates of their own. The model, counting forgeries from the original's sequence, gave the second the first's coordinates.
    [RuleFact("D-7", "I-9")]
    public async Task M56_a_restored_instance_gives_a_new_forgery_no_coordinates_of_one_it_holds()
    {
        await using var w = await ModelWorld();
        var (first, second) = await TwoChangesOfOneStream(w);
        var later = Assert.Single((await w.DeliverForged(w.B, second, new Forgery.OtherCoordinates())).Delivered);
        var backup = await w.TakeBackup(w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true });
        AssertSetup(restored.Step == RestoreStep.Adopted && restored.Incarnation is not null, "the restore to adopt and stop before its replay");
        var b2 = restored.Instance;
        AssertSetup((await w.StoredChange(b2, later.Change)) is not null, "the restored instance to hold the first forgery");

        var earlier = Assert.Single((await w.DeliverForged(b2, first, new Forgery.OtherCoordinates())).Delivered);

        AssertOwnCoordinates(later.Change, earlier.Change, first, second);
        Assert.False(earlier.Disposition is { Rejection: RejectionReason.CoordinatesReused });
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A writes a page p and a conversation, which B takes, and then a message m drawing on p as a prompt source and citing it; B is given a copy of m at other coordinates
    /// before it holds the conversation, and the copy waits for it. With <paramref name="withOtherPages"/>, A also writes a second page q, which m draws on as a second
    /// prompt source, and a page that m does not name; B holds both.
    /// </summary>
    private static async Task<WaitingMessage> MessageWaitingAtB(SpecWorld w, string text, bool withOtherPages = false)
    {
        await w.Settle();
        var (project, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var sources = new List<PromptSource> { new(revision, page) };
        EntityRef? second = null, unnamed = null;
        if (withOtherPages)
        {
            var q = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Second", "second text"))).Value;
            sources.Add(new PromptSource(q.Revision, q.Page));
            second = q.Page;
            unnamed = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Unnamed", "unnamed text"))).Value.Page;
        }

        await w.Settle();
        var conversation = await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents));
        var unheldGeneration = new EntityRef(EntityKind.DerivationGeneration, new EntityId(Guid.Parse("0193a5c0-0000-7000-8000-000000000074")));
        var message = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation.Value, MessageRole.Assistant, text)
        {
            PromptSources = new ValueList<PromptSource>([.. sources]),
            Citations = new ValueList<CitationSpec>([new CitationSpec(revision, page, unheldGeneration, 0, "quoted " + text)]),
        });
        var waiting = Assert.Single((await w.DeliverForged(w.B, message.Last(), new Forgery.OtherCoordinates())).Delivered);
        waiting.AssertBuffered(BufferReason.MissingDependencies, "m at B, before the conversation");
        AssertSetup(!(await w.Registers(w.B)).Conversations.ContainsKey(conversation.Value.Id), "the conversation not held at B");
        return new WaitingMessage(page, conversation.Value, conversation.Changes[0], message.Value, waiting.Change) { SecondPage = second, UnnamedPage = unnamed };
    }

    /// <summary>m still shows at B as waiting for its conversation, as it was last judged, and no alert of an unknown change stands for it.</summary>
    private static async Task AssertShownWaitingForConversation(SpecWorld w, WaitingMessage m)
    {
        var entry = (await w.Replication(w.B)).AssertBufferHolds(m.Waiting, BufferReason.MissingDependencies);
        Assert.Equal(m.Conversation, Assert.Single(entry.MissingDependencies));
        Assert.DoesNotContain((await w.Report(w.B)).Alerts, a => a.Kind == AlertKind.BufferedUnknown && a.IsActive);
    }

    private sealed record WaitingMessage(EntityRef Page, EntityRef Conversation, ChangeRef ConversationCreation, EntityRef Message, ChangeRef Waiting)
    {
        public EntityRef? SecondPage { get; init; }

        public EntityRef? UnnamedPage { get; init; }
    }

    /// <summary>Two changes at consecutive sequences of A's stream, both held at B.</summary>
    private static async Task<(ChangeRef First, ChangeRef Second)> TwoChangesOfOneStream(SpecWorld w)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var created = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "text"));
        await w.Settle();
        var (first, second) = (created.Changes[0], created.Changes[1]);
        AssertSetup(first.Coordinates.Stream == second.Coordinates.Stream && second.Coordinates.Sequence.Value == first.Coordinates.Sequence.Value + 1, "two changes at k and k+1 of one stream");
        return (first, second);
    }

    private static void AssertOwnCoordinates(ChangeRef one, ChangeRef other, params ChangeRef[] real)
    {
        Assert.NotEqual(one.Coordinates, other.Coordinates);
        foreach (var change in real)
        {
            Assert.NotEqual(change.Coordinates, one.Coordinates);
            Assert.NotEqual(change.Coordinates, other.Coordinates);
        }
    }

    private static async Task<Sequence> AppliedAtA(SpecWorld w, ChangeRef change) =>
        (await w.Replication(w.A)).CursorOf(change.Coordinates.Stream)!.Applied;

    /// <summary>Two sites on the model alone.</summary>
    private static async Task<SpecWorld> ModelWorld(Func<WorldSpec, WorldSpec>? configure = null) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(
            configure is null ? WorldSpec.TwoSites : configure(WorldSpec.TwoSites), TestContext.Current.CancellationToken));
}
