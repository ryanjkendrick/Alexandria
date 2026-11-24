using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using StoredKind = Alexandria.Core.Storage.ConversationKind;
using StoredPrincipal = Alexandria.Core.Storage.PrincipalKind;

namespace Alexandria.Replication.Tests.Product;

// The removal of conversations (X-8) where the specification tests cannot reach: what refuses a
// request for every conversation of a principal; that the request looks again under the exclusion
// at every step, so that a conversation created at the issuing site before its audit event is
// purged by it; a request stopped part way, which keeps, audits and reports its purges as an
// expunge does; a request that holds nothing, whose audit event still flags what arrives later; the
// owner's delete of a conversation purged already, or never held; a dismissal that names a
// conversation the request does not concern, and one that clears the flag of its conversation only;
// and a period whose bounds fall exactly on the time a message was written.
public sealed class ConversationTests
{
    private const string Reason = "every conversation of a departing user";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // ---- What refuses a request ----------------------------------------------------------------

    // A principal this site does not hold, a blank reason, and a period that ends before it begins:
    // each refused as invalid at the request's check, purging nothing and logging nothing.
    [Theory]
    [InlineData("unknown principal")]
    [InlineData("blank reason")]
    [InlineData("period reversed")]
    public async Task A_request_naming_no_principal_held_with_no_reason_or_with_a_reversed_period_is_refused_and_keeps_nothing(string invalid)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var owner = await CreateOwnerAssertCommitted(w);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, owner, Simulation.ConversationKind.Documents))).Value;
        var now = (await w.Replication(w.A)).Clocks.WallClock;
        var (principal, reason, target) = invalid switch
        {
            "unknown principal" => (new EntityRef(EntityKind.Principal, new EntityId(Guid.CreateVersion7())), Reason, (ExpungeTarget.ConversationsOf?)null),
            "blank reason" => (owner, " ", null),
            _ => (owner, Reason, new ExpungeTarget.ConversationsOf(owner) { ActiveFrom = now, ActiveTo = now - TimeSpan.FromDays(1) }),
        };
        var logBefore = await w.Log(w.A);

        var outcome = await w.Act(new Expunge(w.A, w.Admin, target ?? new ExpungeTarget.ConversationsOf(principal), reason));

        outcome.AssertRefused(RefusalKind.Invalid);
        Assert.Equal(logBefore, await w.Log(w.A));
        Assert.True((await w.Registers(w.A)).Conversations.ContainsKey(conversation.Id));
    }

    // ---- The request looks again ---------------------------------------------------------------

    // Each repetition: a fresh principal with two conversations at A. A conversation for it is
    // created at A while A's request for its conversations runs. Whenever the creation commits
    // before the request's audit event, the request purges it, whether it came before the request
    // first looked or between two of its purges: a request that decided once what to purge would keep
    // a conversation created between its purges, and flag it. Only one created after the audit event
    // is kept, and then its CreatedHlc is above the request's.
    [Fact]
    public async Task A_request_purges_every_conversation_created_at_its_site_before_its_audit_event_even_between_its_purges()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var between = 0;
        var after = 0;

        var report = await w.Race<WriteOutcome<EntityRef>, WriteOutcome<ExpungeResult>>(
            "a conversation created at A against A's request for every conversation of its owner",
            async (world, repetition) =>
            {
                var owner = (await world.ActAssertCommitted(new CreatePrincipal(world.A, world.Admin, new PrincipalSpec.LocalUser($"Owner {repetition}")))).Value;
                await world.ActAssertCommitted(new CreateConversation(world.A, owner, Simulation.ConversationKind.Documents));
                await world.ActAssertCommitted(new CreateConversation(world.A, owner, Simulation.ConversationKind.General));
                return new RacePair<WriteOutcome<EntityRef>, WriteOutcome<ExpungeResult>>(
                    new CreateConversation(world.A, owner, Simulation.ConversationKind.Documents),
                    new Expunge(world.A, world.Admin, new ExpungeTarget.ConversationsOf(owner), Reason));
            },
            async (world, run) =>
            {
                var created = run.First.AssertCommitted("the creation");
                var request = run.Second.AssertCommitted("the request");
                var createdHlc = run.First.Last().Hlc;
                var audit = run.Second.Changes[^1];
                if (createdHlc > audit.Hlc)
                {
                    after++;
                    Assert.DoesNotContain(created, request.Purged);
                    Assert.True((await world.Registers(world.A)).Conversations.ContainsKey(created.Id));
                    return;
                }

                Assert.Contains(created, request.Purged);
                Assert.True((await world.Registers(world.A)).PurgeSet.ContainsKey(created.Id), $"X-8, X-4: a conversation created before the request's audit event is purged by it (schedule {run.Schedule}).");
                if (createdHlc > run.Second.Changes[0].Hlc)
                {
                    between++;
                }
            },
            repetitions: 60);

        Assert.Equal(60, report.Runs.Count);
        Assert.True(between > 0 && after > 0, $"Setup: the race created conversations between the request's purges ({between}) and after its audit event ({after}).");
        Assert.Empty((await w.Report(w.A)).ConversationsFlaggedForFurtherRequest);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- A request stopped part way ------------------------------------------------------------

    // A request for the conversations of a principal who has two stops after its first purge has
    // committed: the clock jumps an hour ahead as its second purge begins (T-5). The first purge is
    // final; the request's audit event is written, naming it, if the site accepts it (the clock put
    // right as the audit event begins), and not otherwise; the outcome carries the refusal with the
    // purge and the changes committed. Issued again with the clock right, it purges the second and is
    // audited.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_request_stopped_after_a_purge_committed_keeps_and_reports_it_audits_it_when_it_may_and_issued_again_completes(bool auditAllowed)
    {
        await using var a = await DirectSite.Create();
        var admin = (await a.Site.Initialise(Cancel)).Administrator;
        var owner = (await a.Site.CreatePrincipal(admin, new PrincipalRequest(StoredPrincipal.User, "Owner"), Cancel)).AssertCommitted();
        var first = (await a.Site.CreateConversation(owner, StoredKind.Documents, "First", null, Cancel)).AssertCommitted();
        var second = (await a.Site.CreateConversation(owner, StoredKind.General, "Second", null, Cancel)).AssertCommitted();
        a.Clock.Advance(TimeSpan.FromSeconds(1));

        // The request's transactions: its check, the purge of the first, the purge of the second,
        // its audit event.
        a.Transactions.At(3, () => a.Clock.JumpWall(TimeSpan.FromHours(1)));
        if (auditAllowed)
        {
            a.Transactions.At(4, () => a.Clock.JumpWall(-TimeSpan.FromHours(1)));
        }

        var stopped = await a.Site.ExpungeConversationsOf(admin, new ConversationRequest(owner.Id), Reason, Cancel);

        Assert.Equal(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.ClockJumped), stopped.Refusal);
        Assert.Null(stopped.Hlc);
        Assert.Equal(new[] { first }, stopped.Result);
        Assert.Equal((first, OperationKind.Purge), (stopped.Changes[0].Entity, stopped.Changes[0].Operation));
        var requests = await Requests(a);
        if (auditAllowed)
        {
            Assert.Equal(2, stopped.Changes.Count);
            var audit = Assert.Single(requests);
            Assert.Equal(new EntityRef(EntityKind.AuditEvent, audit.Id), stopped.Changes[1].Entity);
            Assert.Equal(new EntityRef(EntityKind.Principal, owner.Id), new EntityRef(audit.TargetType!.Value, audit.TargetId!.Value));
            Assert.Equal(new ValueList<EntityRef>([first]), CoreJson.Deserialize<ConversationRequestDetails>(audit.Details).Purged);
        }
        else
        {
            Assert.Single(stopped.Changes);
            Assert.Empty(requests);
            a.Clock.JumpWall(-TimeSpan.FromHours(1));
        }

        Assert.Null(await a.Read(r => r.Find<ConversationRow>(first.Id, default)));
        Assert.NotNull(await a.Read(r => r.Find<ConversationRow>(second.Id, default)));

        var again = await a.Site.ExpungeConversationsOf(admin, new ConversationRequest(owner.Id), Reason, Cancel);

        Assert.Equal(new[] { second }, again.AssertCommitted());
        Assert.Equal(auditAllowed ? 2 : 1, (await Requests(a)).Count);
        Assert.Equal(EntityKind.AuditEvent, again.Changes[^1].Entity.Kind);
        Assert.Equal(
            new HashSet<EntityRef> { first, second },
            (await a.Read(r => r.All<PurgedEntityRow>(default))).Select(p => p.Entity).ToHashSet());
    }

    // ---- A request that holds nothing ----------------------------------------------------------

    // A's request for a principal of whom A holds no conversation purges nothing and is still an
    // audit event with its HLC: B's conversation of that principal, created before it during a
    // partition, is flagged at both sites once settled.
    [Fact]
    public async Task A_request_that_holds_no_conversation_is_still_audited_and_flags_one_that_arrives_afterwards()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var owner = await CreateOwnerAssertCommitted(w);
        await w.Settle();
        await w.Cut(w.A, w.B);
        var late = (await w.ActAssertCommitted(new CreateConversation(w.B, owner, Simulation.ConversationKind.Documents))).Value;
        await w.Elapse(TimeSpan.FromSeconds(1));

        var outcome = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, new ExpungeTarget.ConversationsOf(owner), Reason));

        Assert.Empty(outcome.Value.Purged);
        var request = Assert.Single(outcome.Changes);
        await w.Heal(w.A, w.B);
        await w.Settle();
        var requestEvent = (await w.Registers(w.A)).AuditEvents.Values.Single(e => e.Hlc == request.Hlc).AuditEvent;
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(
                new ValueSet<FlaggedConversation>([new FlaggedConversation(late, requestEvent)]),
                (await w.Report(site)).ConversationsFlaggedForFurtherRequest);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- The owner's delete --------------------------------------------------------------------

    // The owner deletes a conversation that an administrator expunged at this site already: the
    // delete is a purge like any other, merged into the row (X-1), which keeps the lower purge, the
    // expunge. A delete of a conversation this site never held is refused as invalid.
    [Fact]
    public async Task An_owners_delete_of_a_conversation_purged_already_merges_and_one_of_a_conversation_never_held_is_refused()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var owner = await CreateOwnerAssertCommitted(w);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, owner, Simulation.ConversationKind.Documents))).Value;
        var expunge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(conversation), "reported"))).Changes[0];
        await w.Elapse(TimeSpan.FromSeconds(1));

        var delete = await w.ActAssertCommitted(new DeleteConversation(w.A, owner, conversation));

        var row = (await w.Registers(w.A)).PurgeSet[conversation.Id];
        Assert.Equal((PurgeReason.Expunge, expunge.Hlc, true), (row.Reason, row.PurgedHlc, row.Expunged));
        Assert.Equal(2, delete.Changes.Count);
        var logBefore = await w.Log(w.A);
        var never = new EntityRef(EntityKind.Conversation, new EntityId(Guid.CreateVersion7()));
        (await w.Act(new DeleteConversation(w.A, owner, never))).AssertRefused(RefusalKind.Invalid);
        Assert.Equal(logBefore, await w.Log(w.A));
        await w.AssertFreshOk(w.A, w.B);
        (await w.Disposition(w.B, delete.Changes[0])).AssertDisposition(ChangeDisposition.Merged, "the owner's delete at B, after the expunge");
    }

    // ---- What a conversation's purge removes ---------------------------------------------------

    // A conversation with two messages, written at both sites, is deleted by its owner at A. At both
    // sites the purge removed the conversation's row and both messages, each removal recorded with
    // the purge as its cause, and the model's description declares exactly those kinds of row as
    // what a conversation's purge removes (K-3), so the description the schema checks read is the
    // purge's own.
    [Fact]
    public async Task A_conversations_purge_removes_its_row_and_messages_each_recorded_and_declared_by_the_rule()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var owner = await CreateOwnerAssertCommitted(w);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, owner, Simulation.ConversationKind.Documents))).Value;
        var question = (await w.ActAssertCommitted(new AddMessage(w.A, owner, conversation, Simulation.MessageRole.User, "question"))).Value;
        await w.Settle();
        var answer = (await w.ActAssertCommitted(new AddMessage(w.B, owner, conversation, Simulation.MessageRole.Assistant, "answer") { InReplyTo = question })).Value;
        await w.Settle();

        await w.ActAssertCommitted(new DeleteConversation(w.A, owner, conversation));
        await w.Settle();

        var declared = (await w.Model()).Removals
            .Where(r => r.Handler == new ChangeType(EntityKind.Conversation, OperationKind.Purge).ToString())
            .ToList();
        Assert.All(declared, r => Assert.Equal(RemovalKind.Purge, r.Kind));
        Assert.Equal(new HashSet<string> { "Conversation", "Message" }, declared.Select(r => r.Table).ToHashSet());
        foreach (var site in new[] { w.A, w.B })
        {
            var removed = (await w.Removals(site)).Where(r => r.PurgedEntity == conversation).ToList();
            Assert.All(removed, r => Assert.Equal(RemovalKind.Purge, r.Cause));
            Assert.Equal(new HashSet<EntityRef?> { conversation, question, answer }, removed.Select(r => r.Row).ToHashSet());
            Assert.Equal(new HashSet<string> { "Conversation", "Message" }, removed.Select(r => r.Table).ToHashSet());
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- A dismissal ---------------------------------------------------------------------------

    // During a partition B creates a conversation for u and one for v; A then requests u's
    // conversations. Once settled u's is flagged; v's, created before the request too, is not the
    // request's concern: a dismissal naming it with the request is refused as invalid, and one
    // naming the request's own target is accepted.
    [Fact]
    public async Task A_dismissal_naming_a_conversation_of_another_principal_is_refused()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var u = await CreateOwnerAssertCommitted(w);
        var v = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Other")))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        var ofU = (await w.ActAssertCommitted(new CreateConversation(w.B, u, Simulation.ConversationKind.Documents))).Value;
        var ofV = (await w.ActAssertCommitted(new CreateConversation(w.B, v, Simulation.ConversationKind.Documents))).Value;
        await w.Elapse(TimeSpan.FromSeconds(1));
        var request = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, new ExpungeTarget.ConversationsOf(u), Reason))).Changes[^1];
        await w.Heal(w.A, w.B);
        await w.Settle();
        var requestEvent = (await w.Registers(w.A)).AuditEvents.Values.Single(e => e.Hlc == request.Hlc).AuditEvent;
        Assert.Equal(
            new ValueSet<FlaggedConversation>([new FlaggedConversation(ofU, requestEvent)]),
            (await w.Report(w.A)).ConversationsFlaggedForFurtherRequest);

        (await w.Act(new DismissConversationFlag(w.A, w.Admin, ofV, requestEvent))).AssertRefused(RefusalKind.Invalid);
        await w.ActAssertCommitted(new DismissConversationFlag(w.A, w.Admin, ofU, requestEvent));

        Assert.Empty((await w.Report(w.A)).ConversationsFlaggedForFurtherRequest);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- The bounds of a period ----------------------------------------------------------------

    // X-8: a conversation falls within a period when one of its messages was written in it, the bounds
    // included. During a partition u's conversation c1 at A and c2 at B each get one message, written
    // at the same moment of the two sites' clocks; A then requests u's conversations for a period that
    // starts, or ends, exactly at that moment. c1 is purged at A, and c2, which A did not hold, is
    // flagged at both sites once settled.
    [Theory]
    [InlineData("from")]
    [InlineData("to")]
    public async Task A_conversation_whose_message_was_written_exactly_at_a_bound_of_the_period_falls_within_it(string bound)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var owner = await CreateOwnerAssertCommitted(w);
        await w.Settle();
        await w.Cut(w.A, w.B);
        var c1 = (await w.ActAssertCommitted(new CreateConversation(w.A, owner, Simulation.ConversationKind.Documents))).Value;
        var m1 = (await w.ActAssertCommitted(new AddMessage(w.A, owner, c1, Simulation.MessageRole.User, "a question at A"))).Last();
        var c2 = (await w.ActAssertCommitted(new CreateConversation(w.B, owner, Simulation.ConversationKind.Documents))).Value;
        var m2 = (await w.ActAssertCommitted(new AddMessage(w.B, owner, c2, Simulation.MessageRole.User, "a question at B"))).Last();
        var at = (await w.StoredChange(w.A, m1))!.Envelope.CreatedAt;
        Assert.Equal(at, (await w.StoredChange(w.B, m2))!.Envelope.CreatedAt);
        await w.Elapse(TimeSpan.FromSeconds(1));
        var target = bound == "from"
            ? new ExpungeTarget.ConversationsOf(owner) { ActiveFrom = at }
            : new ExpungeTarget.ConversationsOf(owner) { ActiveTo = at };

        var outcome = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, target, Reason));

        Assert.Equal(new ValueList<EntityRef>([c1]), outcome.Value.Purged);
        var request = (await w.Registers(w.A)).AuditEvents.Values.Single(e => e.Hlc == outcome.Changes[^1].Hlc).AuditEvent;
        await w.Heal(w.A, w.B);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.True((await w.Registers(site)).PurgeSet.ContainsKey(c1.Id), $"X-8: c1 is purged, at {site}.");
            Assert.Equal(
                new ValueSet<FlaggedConversation>([new FlaggedConversation(c2, request)]),
                (await w.Report(site)).ConversationsFlaggedForFurtherRequest);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- A dismissal clears the flag of its conversation only ----------------------------------

    // During a partition B creates two conversations of u, c1 and c2; A then requests u's
    // conversations. Once settled both are flagged by the request at both sites. A dismissal of c1's
    // flag, made at B, clears c1's flag only: c2 stays flagged for the same request at both sites.
    [Fact]
    public async Task A_dismissal_clears_the_flag_of_its_conversation_only()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var owner = await CreateOwnerAssertCommitted(w);
        await w.Settle();
        await w.Cut(w.A, w.B);
        var c1 = (await w.ActAssertCommitted(new CreateConversation(w.B, owner, Simulation.ConversationKind.Documents))).Value;
        var c2 = (await w.ActAssertCommitted(new CreateConversation(w.B, owner, Simulation.ConversationKind.Documents))).Value;
        await w.Elapse(TimeSpan.FromSeconds(1));
        var outcome = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, new ExpungeTarget.ConversationsOf(owner), Reason));
        var request = (await w.Registers(w.A)).AuditEvents.Values.Single(e => e.Hlc == outcome.Changes[^1].Hlc).AuditEvent;
        await w.Heal(w.A, w.B);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(
                new ValueSet<FlaggedConversation>([new FlaggedConversation(c1, request), new FlaggedConversation(c2, request)]),
                (await w.Report(site)).ConversationsFlaggedForFurtherRequest);
        }

        await w.ActAssertCommitted(new DismissConversationFlag(w.B, w.Admin, c1, request));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(
                new ValueSet<FlaggedConversation>([new FlaggedConversation(c2, request)]),
                (await w.Report(site)).ConversationsFlaggedForFurtherRequest);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    private static async Task<EntityRef> CreateOwnerAssertCommitted(SpecWorld w) =>
        (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Owner")))).Value;

    private static async Task<List<AuditEventRow>> Requests(DirectSite a) =>
        [.. (await a.Read(r => r.All<AuditEventRow>(default))).Where(e => e.Action == AuditActions.ConversationsOfExpunged)];
}
