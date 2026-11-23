using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_14;

// Rule X-8 (a conversation is removed by purge alone: its owner's delete and an administrator's
// expunge are each a Purge, final when issued, waiting for no acknowledgement or age and reading
// no projection, so available while rule versions differ; besides the conversation's row it
// removes every message and citation, the change-log rows of the conversation and its messages
// become stubs, the purge's own excepted, and so does a change buffered for it, with no stub row
// kept; a message that arrives for a purged conversation is the no-op of X-2, whichever arrives
// first; a local write is refused), with X-2 (the no-op, stored as a stub, never buffered, moving
// no clock; every write atomic with a purge), X-1 (one purge row per entity, the lowest-HLC purge's
// fields, Expunged once any purge was an expunge), X-5 (stubs with gap-free sequences, a buffered
// change made a stub) and D-2 (a purged entity satisfies a dependency).
// Cases and the package at which each first passes:
// - C-078 (X-8, X-2): P0-14.
// - C-079 (X-8, X-1, D-2): P0-14 (a restore, P0-11).
// - C-080 (X-8, X-5): P0-15, since its citation needs a published generation. Its clauses without
//   a citation pass at P0-14 in the rule test on C-078 below. Its later phase (2) is the portal's
//   conversation layer.
// - C-082 (X-8, X-2): P0-14. Honest only with real concurrency: on SQLite its races interleave at
//   transaction boundaries; its phase 0 demonstration is the PostgreSQL run of P0-19. That the
//   purge cancels a generation in flight needs a model (phase 2): phase 0 shows that the answer's
//   write, refused or removed, stores nothing.
// - C-092 (X-1, X-8): P0-14. Its worked example (Spec/Support/Examples) is not repeated.
// Rule tests beyond the cases: on C-078, the purge's removals and stubs without a citation, by the
// owner or an administrator, at the origin of a buffered message or at its receiver; a purge
// issued and applied while the two sites run different rule versions; a conversation that cannot
// be deleted or restored as content can. On C-092, the full purge row when the owner or an
// administrator purges at both sites, in both HLC orders, with distinct administrators and reasons.
// Left to P0-16: that retention never purges a conversation (X-3, X-8), on a case of that package.
// Markers sit in a conversation's title, a message's content and a citation's quoted text.
public sealed class ConversationPurgeTests
{
    private const string Reason = "removed by an administrator";

    // ---- C-078 ---------------------------------------------------------------------------------

    // c, owned by u, holds a question at A; settled; then a partition. A deletes c, as u, and B
    // sends a message in it, as u, in both HLC orders one second apart: the purge decides, not the
    // clock. The purge is final at A at once. At A the message arrives after the purge: a recorded
    // no-op, stored as a stub, not buffered, moving no clock. At B the purge arrives after it, is
    // applied and stubs it. The two sites give the two delivery orders.
    [CaseTheory("C-078", "X-8", "X-2")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C078_a_conversation_deleted_at_one_site_while_a_message_is_sent_in_it_at_the_other_is_gone_at_both_and_the_late_message_is_stored_without_its_payload(
        bool messageHasTheHigherHlc)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var title = Marker.Of($"C078-title-{messageHasTheHigherHlc}");
        var question = Marker.Of($"C078-question-{messageHasTheHigherHlc}");
        var lateText = Marker.Of($"C078-late-{messageHasTheHigherHlc}");
        var owner = await CreateOwnerAssertCommitted(w);
        var created = await w.ActAssertCommitted(new CreateConversation(w.A, owner, ConversationKind.Documents) { Title = title });
        var conversation = created.Value;
        var first = await w.ActAssertCommitted(new AddMessage(w.A, owner, conversation, MessageRole.User, question));
        await w.Settle();
        await w.Cut(w.A, w.B);

        WriteOutcome<Done> delete;
        ChangeRef late;
        if (messageHasTheHigherHlc)
        {
            delete = await w.ActAssertCommitted(new DeleteConversation(w.A, owner, conversation));
            await w.Elapse(TimeSpan.FromSeconds(1));
            late = (await w.ActAssertCommitted(new AddMessage(w.B, owner, conversation, MessageRole.User, lateText))).Last();
        }
        else
        {
            late = (await w.ActAssertCommitted(new AddMessage(w.B, owner, conversation, MessageRole.User, lateText))).Last();
            await w.Elapse(TimeSpan.FromSeconds(1));
            delete = await w.ActAssertCommitted(new DeleteConversation(w.A, owner, conversation));
        }

        var purge = delete.Changes[0];
        Assert.True(late.Hlc > purge.Hlc == messageHasTheHigherHlc, "Setup: the HLCs are in the order the test names.");
        var atA = await w.Registers(w.A);
        Assert.True(atA.PurgeSet.ContainsKey(conversation.Id), "X-8: the owner's delete is final at A as soon as it is issued.");
        Assert.False(atA.Conversations.ContainsKey(conversation.Id), "X-8: the conversation's row is gone at A at once.");
        var clockAtA = (await w.Replication(w.A)).LastHlc;
        await w.Heal(w.A, w.B);

        var got = (await w.Pull(w.A, w.B)).Got(late).AssertDisposition(ChangeDisposition.NoOpPurged, "B's message at A, after the purge").AssertMovedClock(false);
        Assert.Null(got.Buffered);
        Assert.True((await w.Replication(w.A)).LastHlc == clockAtA, "T-3, X-2: a no-op of X-2 does not move the receiver's clock.");
        await w.Settle();

        (await w.Disposition(w.B, purge)).AssertDisposition(ChangeDisposition.Applied, "A's purge at B, after B's message");
        var expected = new PurgeRecord(conversation, PurgeReason.OwnerDelete, purge.Hlc, actorId: null, purge.Coordinates);
        var auditEvent = (await AssertStoredEnvelope(w, w.A, delete.Changes[1])).EntityId;
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.Equal(expected, registers.PurgeSet[conversation.Id]);
            AssertNothingOfTheConversation(registers, conversation, site);
            var lateRow = await w.StoredChange(site, late);
            Assert.True(lateRow?.Form == StoredForm.Stub, $"X-8: the late message's change is stored without its payload at {site}.");
            Assert.Null(lateRow!.Envelope.Payload);
            Assert.Equal(StoredForm.Stub, (await w.StoredChange(site, created.Changes[0]))?.Form);
            Assert.Equal(StoredForm.Stub, (await w.StoredChange(site, first.Last()))?.Form);
            var purgeRow = (await w.StoredChange(site, purge))!;
            Assert.Equal(StoredForm.Whole, purgeRow.Form);
            Assert.NotNull(purgeRow.Envelope.Payload);
            Assert.Null(purgeRow.Envelope.ActorId);
            var audit = registers.AuditEvents[auditEvent];
            Assert.Equal((AuditClass.Activity, AuditActions.ConversationDeleted), (audit.Class, audit.Action));
        }

        await w.AssertNoTextAnywhere(title);
        await w.AssertNoTextAnywhere(question);
        await w.AssertNoTextAnywhere(lateText);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-078: rule tests of X-8 --------------------------------------------------------------

    // The scenario of C-080 without its citation, so that it needs no generation: the conversation
    // holds a question written at A and an answer written at B; B, whose build cannot read a new
    // message, holds A's late message in its buffer when the conversation is purged by its owner or
    // an administrator, at A (the buffered message's origin) or at B (its receiver).
    [CaseTheory("C-078", "X-8", "X-2")]
    [InlineData("A", false)]
    [InlineData("B", false)]
    [InlineData("A", true)]
    [InlineData("B", true)]
    public Task C078_a_purged_conversation_leaves_no_row_or_message_its_changes_and_a_buffered_one_are_stubs_with_gap_free_sequences_and_no_seed_carries_it(
        string purgingSite, bool byAdministrator) =>
        AssertAConversationPurgeRemovesEverythingOfIt(withCitation: false, purgingSite, byAdministrator);

    // A runs rule version 2 and B version 1, both compatible. A conversation purge reads no
    // projection, so both stay available: B's owner deletes one conversation and A's administrator
    // expunges another, each final at once at its site, and each applied at the other.
    [CaseFact("C-078", "X-8")]
    public async Task C078_a_conversation_purge_is_issued_and_applied_while_the_two_sites_run_different_rule_versions()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var owner = await CreateOwnerAssertCommitted(w);
        var deleted = (await w.ActAssertCommitted(new CreateConversation(w.A, owner, ConversationKind.Documents))).Value;
        var expunged = (await w.ActAssertCommitted(new CreateConversation(w.A, owner, ConversationKind.General))).Value;
        await w.Settle();
        await w.SetBuild(w.A, Builds.Rules(2, 1));
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Handshake(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        Assert.True((await w.Report(w.B)).ProjectionsMayDiffer, "Setup: the two sites run different rule versions.");

        var delete = await w.ActAssertCommitted(new DeleteConversation(w.B, owner, deleted));
        var expunge = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(expunged), Reason));
        Assert.True((await w.Registers(w.B)).PurgeSet.ContainsKey(deleted.Id), "X-8: the delete is final at B at once.");
        Assert.True((await w.Registers(w.A)).PurgeSet.ContainsKey(expunged.Id), "X-8: the expunge is final at A at once.");

        (await w.Pull(w.A, w.B)).Got(delete.Changes[0]).AssertDisposition(ChangeDisposition.Applied, "B's delete at A");
        (await w.Pull(w.B, w.A)).Got(expunge.Changes[0]).AssertDisposition(ChangeDisposition.Applied, "A's expunge at B");
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            AssertNothingOfTheConversation(registers, deleted, site);
            AssertNothingOfTheConversation(registers, expunged, site);
            Assert.True(registers.PurgeSet.ContainsKey(deleted.Id) && registers.PurgeSet.ContainsKey(expunged.Id), $"X-8: both conversations are purged at {site}.");
        }

        await w.AssertRegistersEqual(w.A, w.B);
        await w.SetBuild(w.B, Builds.Rules(2, 1));
        await w.AssertFreshOk(w.A, w.B);
    }

    // A conversation has no tombstone: it is not deleted, nor restored, as content is. Both writes
    // are refused as invalid and log nothing, and the conversation is still there.
    [CaseFact("C-078", "X-8")]
    public async Task C078_a_conversation_is_never_deleted_or_restored_as_content_is_and_both_writes_are_refused_as_invalid()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var owner = await CreateOwnerAssertCommitted(w);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, owner, ConversationKind.Documents))).Value;
        var logBefore = await w.Log(w.A);

        (await w.Act(new Delete(w.A, w.Admin, conversation))).AssertRefused(RefusalKind.Invalid);
        (await w.Act(new Restore(w.A, w.Admin, conversation))).AssertRefused(RefusalKind.Invalid);

        Assert.Equal(logBefore, await w.Log(w.A));
        Assert.True((await w.Registers(w.A)).Conversations.ContainsKey(conversation.Id), "X-8: the conversation is still there.");
        Assert.False((await w.Registers(w.A)).PurgeSet.ContainsKey(conversation.Id));
    }

    // ---- C-079 ---------------------------------------------------------------------------------

    // A backup of A is taken; A then creates conversation c with a message, settled, and B deletes
    // c, settled, so that B's copies of c's creation and message are stubs. A#2, restored from the
    // backup, receives B's purge before c's creation and message (the case), or after them. Both
    // arrive as stubs, recorded as no-ops wherever they fall, waiting for nothing; no row of c is
    // ever stored at A#2, and the purge is applied.
    [CaseTheory("C-079", "X-8", "X-1", "D-2")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C079_a_restored_site_that_receives_a_conversations_purge_before_or_after_its_creation_and_messages_stores_no_row_of_it(bool purgeFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var title = Marker.Of($"C079-title-{purgeFirst}");
        var question = Marker.Of($"C079-question-{purgeFirst}");
        var owner = await CreateOwnerAssertCommitted(w);
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var created = await w.ActAssertCommitted(new CreateConversation(w.A, owner, ConversationKind.Documents) { Title = title });
        var conversation = created.Value;
        var message = (await w.ActAssertCommitted(new AddMessage(w.A, owner, conversation, MessageRole.User, question))).Last();
        await w.Settle();
        var purge = (await w.ActAssertCommitted(new DeleteConversation(w.B, owner, conversation))).Changes[0];
        await w.Settle();
        Assert.Equal(StoredForm.Stub, (await w.StoredChange(w.B, message))?.Form);

        var restore = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, restore.Step);
        var a2 = restore.Instance;

        if (purgeFirst)
        {
            (await w.PullThrough(a2, w.B, purge)).Got(purge).AssertDisposition(ChangeDisposition.Applied, "B's purge at A#2, before c's creation");
            AssertNothingOfTheConversation(await w.Registers(a2), conversation, a2);
            await AssertStubsRecordedAsNoOps(w, a2, created.Changes[0], message);
        }
        else
        {
            await AssertStubsRecordedAsNoOps(w, a2, created.Changes[0], message);
            Assert.False((await w.Registers(a2)).PurgeSet.ContainsKey(conversation.Id), "Setup: the purge has not reached A#2.");
            AssertNothingOfTheConversation(await w.Registers(a2), conversation, a2);
            (await w.PullThrough(a2, w.B, purge)).Got(purge).AssertDisposition(ChangeDisposition.Applied, "B's purge at A#2, after c's stubs");
        }

        var registers = await w.Registers(a2);
        Assert.True(registers.PurgeSet.ContainsKey(conversation.Id), "X-1: the conversation is purged at A#2.");
        AssertNothingOfTheConversation(registers, conversation, a2);
        (await w.Replication(a2)).AssertBufferEmpty();
        await w.CompleteAssertOpen(a2, w.B);
        await w.AssertNoTextAnywhere(title);
        await w.AssertNoTextAnywhere(question);
        await w.AssertFreshOk(a2, w.B);
    }

    // ---- C-080 ---------------------------------------------------------------------------------

    // The conversation holds a question written at A and, written at B, an answer citing a page's
    // revision; B, whose build cannot read a new message, holds A's late message in its buffer when
    // the owner deletes the conversation, at A or at B. Needs a generation for the citation: first
    // passes at P0-15.
    [CaseTheory("C-080", "X-8", "X-5")]
    [InlineData("A")]
    [InlineData("B")]
    public Task C080_a_purged_conversation_leaves_no_row_message_or_citation_its_changes_and_a_buffered_one_are_stubs_and_no_seed_carries_its_text(string purgingSite) =>
        AssertAConversationPurgeRemovesEverythingOfIt(withCitation: true, purgingSite, byAdministrator: false);

    // ---- C-082 ---------------------------------------------------------------------------------

    // B's owner deletes c, and A applies the purge. A then finishes an answer to the question q in
    // c, and stores a question sent from a view opened before the purge: both writes are refused as
    // purged, naming c, though c's rows are gone (the purge check comes before validation), and
    // keep nothing. Nothing of either is stored at either site.
    [CaseFact("C-082", "X-8", "X-2")]
    public async Task C082_an_answer_finished_and_a_question_sent_after_the_conversations_purge_was_applied_are_refused_and_nothing_is_stored_at_either_site()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var answerText = Marker.Of("C082-answer");
        var questionText = Marker.Of("C082-question");
        var owner = await CreateOwnerAssertCommitted(w);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, owner, ConversationKind.Documents))).Value;
        var question = (await w.ActAssertCommitted(new AddMessage(w.A, owner, conversation, MessageRole.User, "question"))).Value;
        await w.Settle();
        var purge = (await w.ActAssertCommitted(new DeleteConversation(w.B, owner, conversation))).Changes[0];
        (await w.Pull(w.A, w.B)).Got(purge).AssertDisposition(ChangeDisposition.Applied, "B's purge at A");
        var logBefore = await w.Log(w.A);
        var registersBefore = await w.Registers(w.A);

        var answer = (await w.Act(new AddMessage(w.A, owner, conversation, MessageRole.Assistant, answerText) { InReplyTo = question }))
            .AssertRefused(RefusalKind.Purged);
        var late = (await w.Act(new AddMessage(w.A, owner, conversation, MessageRole.User, questionText))).AssertRefused(RefusalKind.Purged);

        Assert.Equal(conversation, answer.Entity);
        Assert.Equal(conversation, late.Entity);
        Assert.Equal(logBefore, await w.Log(w.A));
        Assert.Equal(registersBefore, await w.Registers(w.A));
        await w.Settle();
        await w.AssertNoTextAnywhere(answerText);
        await w.AssertNoTextAnywhere(questionText);
        await w.AssertFreshOk(w.A, w.B);
    }

    // Each repetition: a fresh conversation c with a question at A, settled. An answer written at A
    // races the conversation's purge: B's owner delete applied at A by a pull through it, or the
    // owner's delete at A itself. An answer committed first is removed by the purge and its change
    // stubbed; one that comes after is refused as purged. Either way no row of c and no copy of the
    // answer is left at A, nor, once settled, at B.
    [CaseTheory("C-082", "X-8", "X-2")]
    [InlineData("replicated")]
    [InlineData("local")]
    public async Task C082_an_answer_raced_against_the_purge_of_its_conversation_is_refused_or_removed_and_leaves_nothing_at_either_site(string purge)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var owner = await CreateOwnerAssertCommitted(w);
        await w.Settle();
        var repetitions = new Dictionary<int, (EntityRef Conversation, string Answer)>();
        var committedFirst = 0;
        var refused = 0;

        async Task Verify(SpecWorld world, int repetition, string schedule, WriteOutcome<EntityRef> answer)
        {
            var (conversation, text) = repetitions[repetition];
            if (answer.IsCommitted)
            {
                committedFirst++;
                Assert.Equal(StoredForm.Stub, (await world.StoredChange(world.A, answer.Last()))?.Form);
            }
            else
            {
                refused++;
                Assert.Equal(conversation, answer.AssertRefused(RefusalKind.Purged).Entity);
            }

            var registers = await world.Registers(world.A);
            Assert.True(registers.PurgeSet.ContainsKey(conversation.Id), $"X-8: the conversation is purged at A (schedule {schedule}).");
            AssertNothingOfTheConversation(registers, conversation, world.A);
            await world.AssertNoText(world.A, text);
        }

        async Task<(EntityRef Conversation, EntityRef Question, string Answer)> Prepare(SpecWorld world, int repetition)
        {
            var conversation = (await world.ActAssertCommitted(new CreateConversation(world.A, owner, ConversationKind.Documents))).Value;
            var question = (await world.ActAssertCommitted(new AddMessage(world.A, owner, conversation, MessageRole.User, $"question {repetition}"))).Value;
            await world.Settle();
            var text = Marker.Of($"C082-{purge}-{repetition}");
            repetitions[repetition] = (conversation, text);
            return (conversation, question, text);
        }

        int runs;
        if (purge == "replicated")
        {
            var purges = new Dictionary<int, ChangeRef>();
            var report = await w.Race<WriteOutcome<EntityRef>, DeliveryReport>(
                "an answer written at A against A's application of B's purge of its conversation",
                async (world, repetition) =>
                {
                    var (conversation, question, text) = await Prepare(world, repetition);
                    purges[repetition] = (await world.ActAssertCommitted(new DeleteConversation(world.B, owner, conversation))).Changes[0];
                    return new RacePair<WriteOutcome<EntityRef>, DeliveryReport>(
                        new AddMessage(world.A, owner, conversation, MessageRole.Assistant, text) { InReplyTo = question },
                        new Pull(world.A, world.B, new PullSelection.Through(purges[repetition])));
                },
                async (world, run) =>
                {
                    run.Second.AssertExchange(ExchangeResult.Completed).Got(purges[run.Repetition])
                        .AssertDisposition(ChangeDisposition.Applied, $"B's purge at A (schedule {run.Schedule})");
                    await Verify(world, run.Repetition, run.Schedule, run.First);
                });
            runs = report.Runs.Count;
        }
        else
        {
            var report = await w.Race<WriteOutcome<EntityRef>, WriteOutcome<Done>>(
                "an answer written at A against the owner's delete of its conversation at A",
                async (world, repetition) =>
                {
                    var (conversation, question, text) = await Prepare(world, repetition);
                    return new RacePair<WriteOutcome<EntityRef>, WriteOutcome<Done>>(
                        new AddMessage(world.A, owner, conversation, MessageRole.Assistant, text) { InReplyTo = question },
                        new DeleteConversation(world.A, owner, conversation));
                },
                async (world, run) =>
                {
                    run.Second.AssertCommitted("the owner's delete");
                    await Verify(world, run.Repetition, run.Schedule, run.First);
                });
            runs = report.Runs.Count;
        }

        Assert.Equal(100, runs);

        // On the in-memory engine the scheduler draws the order from the race's fixed seed, so both
        // outcomes are certain to occur; on PostgreSQL the database decides the order, and package
        // P0-19 decides whether this assertion applies there.
        Assert.True(committedFirst > 0 && refused > 0, $"The race exercised one order only ({committedFirst} answers committed before the purge, {refused} refused after it).");
        await w.Settle();
        foreach (var (conversation, text) in repetitions.Values)
        {
            foreach (var site in new[] { w.A, w.B })
            {
                AssertNothingOfTheConversation(await w.Registers(site), conversation, site);
            }

            await w.AssertNoTextAnywhere(text);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-092: rule test of X-1 and X-8 -------------------------------------------------------

    // The conversation is purged at both sites while partitioned: by its owner at both, by an
    // administrator at both (two administrators, two reasons), or by its owner at one and an
    // administrator at the other; the purge issued first has the lower HLC, A's or B's. Both sites
    // end with the same row: the lowest-HLC purge's HLC, reason, actor (none for an owner's delete)
    // and coordinates, and, once any purge was an expunge, the lowest-HLC expunge's reason, actor
    // and HLC. Each site merges the other's purge.
    [CaseTheory("C-092", "X-1", "X-8")]
    [InlineData("owner", "owner", true)]
    [InlineData("owner", "owner", false)]
    [InlineData("expunge", "expunge", true)]
    [InlineData("expunge", "expunge", false)]
    [InlineData("owner", "expunge", true)]
    [InlineData("owner", "expunge", false)]
    public async Task C092_a_conversation_purged_at_both_sites_ends_with_one_row_holding_the_lowest_purge_and_the_lowest_expunge_in_either_hlc_order(
        string atA, string atB, bool aFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var owner = await CreateOwnerAssertCommitted(w);
        var second = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Second administrator")))).Value;
        await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.RoleAssignment(second, SystemRole.SystemAdministrator, IsRevoked: false)));
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, owner, ConversationKind.Documents))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        async Task<(ChangeRef Purge, PurgeReason Reason, EntityId? Actor, string? Typed)> PurgeAt(SiteRef site, string how, EntityRef administrator, string reason)
        {
            if (how == "owner")
            {
                var deleted = await w.ActAssertCommitted(new DeleteConversation(site, owner, conversation));
                return (deleted.Changes[0], PurgeReason.OwnerDelete, null, null);
            }

            var expunged = await w.ActAssertCommitted(new Expunge(site, administrator, ExpungeTarget.Of(conversation), reason));
            return (expunged.Changes[0], PurgeReason.Expunge, administrator.Id, reason);
        }

        (ChangeRef Purge, PurgeReason Reason, EntityId? Actor, string? Typed) fromA;
        (ChangeRef Purge, PurgeReason Reason, EntityId? Actor, string? Typed) fromB;
        if (aFirst)
        {
            fromA = await PurgeAt(w.A, atA, w.Admin, "reason given at A");
            await w.Elapse(TimeSpan.FromSeconds(1));
            fromB = await PurgeAt(w.B, atB, second, "reason given at B");
        }
        else
        {
            fromB = await PurgeAt(w.B, atB, second, "reason given at B");
            await w.Elapse(TimeSpan.FromSeconds(1));
            fromA = await PurgeAt(w.A, atA, w.Admin, "reason given at A");
        }

        Assert.True(fromA.Purge.Hlc < fromB.Purge.Hlc == aFirst, "Setup: the purge issued first has the lower HLC.");
        await w.Heal(w.A, w.B);
        await w.Settle();

        var (lower, higher) = aFirst ? (fromA, fromB) : (fromB, fromA);
        var expunge = new[] { lower, higher }.FirstOrDefault(p => p.Reason == PurgeReason.Expunge);
        var expected = new PurgeRecord(
            conversation,
            lower.Reason,
            lower.Purge.Hlc,
            lower.Actor,
            lower.Purge.Coordinates,
            expunge: expunge.Typed is null ? null : new ExpungeDetails(expunge.Typed, expunge.Actor!.Value, expunge.Purge.Hlc));
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.Equal(expected, registers.PurgeSet[conversation.Id]);
            AssertNothingOfTheConversation(registers, conversation, site);
        }

        (await w.Disposition(w.A, fromB.Purge)).AssertDisposition(ChangeDisposition.Merged, "B's purge at A");
        (await w.Disposition(w.B, fromA.Purge)).AssertDisposition(ChangeDisposition.Merged, "A's purge at B");
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- The scenario of C-080 -----------------------------------------------------------------

    // Everything of the conversation is written so that each site holds changes of its own and of
    // the other: c and question m1 at A, answer m2 at B (citing p's revision r with a generation g,
    // when the scenario has a citation), settled. B's build then cannot read a new message, and
    // A's late message x waits in B's buffer as unknown. The purge is issued at A or at B. Where it
    // reaches B, x becomes a stub and leaves the buffer, and B's applied watermark of A's stream is
    // no longer held back. After a settle, at both sites: no row of c, of its messages or of their
    // citations, and no stub row; every change with c in its scope is a stub, the purge's own whole;
    // sequences gap-free. No text of c is left anywhere, a seed taken at B carries none of it, and a
    // site seeded from it holds none.
    private static async Task AssertAConversationPurgeRemovesEverythingOfIt(bool withCitation, string purgingSite, bool byAdministrator)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var label = $"{(withCitation ? "C080" : "C078")}-{purgingSite}-{byAdministrator}";
        var markers = new[] { "title", "question", "answer", "quote", "late" }.ToDictionary(m => m, m => Marker.Of($"{label}-{m}"));
        var owner = await CreateOwnerAssertCommitted(w);
        var citations = ValueList<CitationSpec>.Empty;
        if (withCitation)
        {
            var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)))).Value;
            await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, SettingKeys.ActiveChunkingConfigurationId, configuration.Id.ToString()));
            var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
            var generation = (await w.ActAssertCommitted(new PublishGeneration(
                w.A, w.Jobs, revision, page, 1, 1, configuration, new ValueList<string>(["first chunk"])))).Value.Generation;
            citations = new ValueList<CitationSpec>([new CitationSpec(revision, page, generation, 0, markers["quote"])]);
        }

        var created = await w.ActAssertCommitted(new CreateConversation(w.A, owner, ConversationKind.Documents) { Title = markers["title"] });
        var conversation = created.Value;
        var question = await w.ActAssertCommitted(new AddMessage(w.A, owner, conversation, MessageRole.User, markers["question"]));
        await w.Settle();
        var answer = await w.ActAssertCommitted(new AddMessage(w.B, owner, conversation, MessageRole.Assistant, markers["answer"])
        {
            InReplyTo = question.Value,
            Citations = citations,
        });
        await w.Settle();
        if (withCitation)
        {
            Assert.Single((await w.Registers(w.A)).Messages[answer.Value.Id].Citations);
        }

        var streamA = await w.CurrentStream(w.A);
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Message, OperationKind.Create));
        var late = (await w.ActAssertCommitted(new AddMessage(w.A, owner, conversation, MessageRole.User, markers["late"]))).Last();
        (await w.Pull(w.B, w.A)).Got(late).AssertBuffered(BufferReason.UnknownOperation, "A's late message at B, whose build cannot read it");
        var originals = new List<ChangeEnvelope>();
        foreach (var change in new[] { created.Changes[0], question.Last(), answer.Last(), late })
        {
            originals.Add(await AssertStoredEnvelope(w, w.A, change));
        }

        var site = purgingSite == "A" ? w.A : w.B;
        var outcome = byAdministrator
            ? (await w.ActAssertCommitted(new Expunge(site, w.Admin, ExpungeTarget.Of(conversation), Reason))).Changes
            : (await w.ActAssertCommitted(new DeleteConversation(site, owner, conversation))).Changes;
        var purge = outcome[0];
        if (purgingSite == "A")
        {
            var report = await w.Pull(w.B, w.A);
            report.Got(purge).AssertDisposition(ChangeDisposition.Applied, "A's purge at B");
            report.FromBufferOf(late).AssertDisposition(ChangeDisposition.NoOpPurged, "the buffered late message, once its conversation is purged");
        }
        else
        {
            (await w.Disposition(w.B, late)).AssertDisposition(ChangeDisposition.NoOpPurged, "the buffered late message, once B purged its conversation");
        }

        var atB = await w.Replication(w.B);
        atB.AssertBufferEmpty();
        Assert.Equal((purgingSite == "A" ? outcome[^1] : late).Coordinates.Sequence, atB.CursorOf(streamA)!.Applied);
        await w.SetBuild(w.B, SiteBuild.Current);
        await w.Settle();

        foreach (var s in new[] { w.A, w.B })
        {
            var registers = await w.Registers(s);
            var row = registers.PurgeSet[conversation.Id];
            Assert.Equal(byAdministrator ? PurgeReason.Expunge : PurgeReason.OwnerDelete, row.Reason);
            Assert.Equal(byAdministrator ? w.Admin.Id : (EntityId?)null, row.ActorId);
            Assert.Equal(byAdministrator, row.Expunged);
            AssertNothingOfTheConversation(registers, conversation, s);

            var log = await w.Log(s);
            foreach (var original in originals)
            {
                AssertStoredAsStubOf(log, original, s);
            }

            var inScope = log.Changes.Where(c => c.Envelope.PurgeScope.Contains(conversation)).ToList();
            Assert.NotEmpty(inScope);
            Assert.All(inScope, c => Assert.Equal(StoredForm.Stub, c.Form));
            var purgeRow = log.Changes.Single(c => c.Ref.Id == purge.Id);
            Assert.Equal(StoredForm.Whole, purgeRow.Form);
            Assert.NotNull(purgeRow.Envelope.Payload);
            Assert.Equal(byAdministrator ? w.Admin.Id : (EntityId?)null, purgeRow.Envelope.ActorId);
            AssertSequencesGapFree(log, s);
        }

        foreach (var marker in markers.Values)
        {
            await w.AssertNoTextAnywhere(marker);
        }

        var seed = await w.ExportSeed(w.B);
        var inSeed = (await w.SeedContents(seed)).Registers;
        Assert.True(inSeed.PurgeSet.ContainsKey(conversation.Id), "X-1: the purge set travels in a seed.");
        AssertNothingOfTheConversation(inSeed, conversation, w.B);
        foreach (var marker in markers.Values)
        {
            await w.AssertNoTextInSeed(seed, marker);
        }

        var reseeded = await w.SeedFrom(seed, w.A);
        Assert.Equal(RestoreStep.Open, reseeded.Step);
        await w.AssertFreshOk(reseeded.Instance, w.B);
        AssertNothingOfTheConversation(await w.Registers(reseeded.Instance), conversation, reseeded.Instance);
        foreach (var marker in markers.Values)
        {
            await w.AssertNoText(reseeded.Instance, marker);
        }
    }

    // ---- Helpers -------------------------------------------------------------------------------

    /// <summary>A local user who owns the conversations of a test, made at A; the caller settles.</summary>
    private static async Task<EntityRef> CreateOwnerAssertCommitted(SpecWorld w) =>
        (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Owner")))).Value;

    /// <summary>X-8: no row of the conversation and no message of it.</summary>
    private static void AssertNothingOfTheConversation(RegisterState registers, EntityRef conversation, SiteRef where)
    {
        Assert.False(registers.Conversations.ContainsKey(conversation.Id), $"X-8: no row of the purged conversation is left at {where}.");
        Assert.DoesNotContain(registers.Messages.Values, m => m.Conversation == conversation);
    }

    /// <summary>
    /// Pulls into the restored instance its old stream from B through the last of the changes, which
    /// arrive as stubs: each is recorded as a stub's no-op, not buffered, moving no clock, and
    /// stored as a stub.
    /// </summary>
    private static async Task AssertStubsRecordedAsNoOps(SpecWorld w, SiteRef restored, params ChangeRef[] changes)
    {
        var report = await w.PullThrough(restored, w.B, changes[^1]);
        foreach (var change in changes)
        {
            var got = report.Got(change).AssertDisposition(ChangeDisposition.NoOpStub, $"the stub of the change at {change.Coordinates}, at {restored}").AssertMovedClock(false);
            Assert.Null(got.Buffered);
            Assert.Equal(StoredForm.Stub, (await w.StoredChange(restored, change))?.Form);
        }

        (await w.Replication(restored)).AssertBufferEmpty();
    }

    private static async Task<ChangeEnvelope> AssertStoredEnvelope(SpecWorld w, SiteRef site, ChangeRef change)
    {
        var stored = await w.StoredChange(site, change);
        Assert.True(stored is not null, $"Setup: {site} stores the change at {change.Coordinates}.");
        return stored!.Envelope;
    }

    /// <summary>
    /// The change's row is still in the log at its coordinates, as a stub: marked, keeping the
    /// identifier, coordinates, HLC, creation time, entity, purge scope and operation, and naming
    /// no payload, actor, dependency or blob (X-2, X-8).
    /// </summary>
    private static void AssertStoredAsStubOf(ChangeLogState log, ChangeEnvelope original, SiteRef where)
    {
        var what = $"the {original.Type} at {original.Coordinates}, at {where}";
        var stored = log.Changes.SingleOrDefault(c => c.Ref.Id == original.Id);
        Assert.True(stored is not null, $"X-8: {what} keeps its row in the log as a stub, so that sequences stay gap-free (T-1), but the row is gone.");
        Assert.True(stored!.Form == StoredForm.Stub, $"X-8: {what} is replaced by a stub, but it is stored {stored.Form}.");
        var e = stored.Envelope;
        Assert.True(e.IsStub, $"X-2: the stub of {what} is marked as one.");
        Assert.Equal(
            (original.Id, original.Coordinates, original.Hlc, original.CreatedAt, original.EntityType, original.EntityId, original.Operation),
            (e.Id, e.Coordinates, e.Hlc, e.CreatedAt, e.EntityType, e.EntityId, e.Operation));
        Assert.Equal(original.PurgeScope, e.PurgeScope);
        Assert.Null(e.Payload);
        Assert.Null(e.ActorId);
        Assert.Empty(e.Dependencies);
        Assert.Empty(e.BlobHashes);
    }

    /// <summary>
    /// T-1 and X-8: per origin incarnation, the sequences of the rows a site's log holds have no gap
    /// and no repeat. A seeded site's log of the exporter's stream starts after the seed's cursor,
    /// so the run is checked from the lowest sequence held.
    /// </summary>
    private static void AssertSequencesGapFree(ChangeLogState log, SiteRef where)
    {
        foreach (var stream in log.Changes.GroupBy(c => c.Envelope.Coordinates.Stream))
        {
            var sequences = stream.Select(c => c.Envelope.Coordinates.Sequence.Value).OrderBy(s => s).ToList();
            Assert.True(
                sequences.Distinct().Count() == sequences.Count && sequences[^1] - sequences[0] + 1 == sequences.Count,
                $"T-1, X-8: the sequences of {stream.Key} at {where} are gap-free, but the log holds {string.Join(", ", sequences)}.");
        }
    }
}
