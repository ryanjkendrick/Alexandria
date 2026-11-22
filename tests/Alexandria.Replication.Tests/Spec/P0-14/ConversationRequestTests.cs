using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_14;

// Rule X-8, a request for every conversation of a principal: it purges, one by one, those the
// site holds (X-4), each an expunge (X-7); one that arrives afterwards was not named and stays. The
// request is an administrative audit event with an HLC, written after its purges. A conversation
// of that principal that is not purged, whose CreatedHlc is below the request's HLC and that falls
// within the request's limits, is flagged at every site until a further request purges it or a
// dismissal clears the flag; a dismissal names the conversation and the request and clears the
// flag for that request only (a dismissal of a flag that is not raised is refused as invalid). A
// conversation created shortly before the request at a site whose clock runs ahead can carry a
// CreatedHlc above the request's and be neither purged nor flagged.
// Case: C-081 (X-8, X-4, X-7), first passing at P0-14.
// Rule tests beyond the case, on C-081: a dismissal clears the flag of one request of two, made at
// the other site; the request's limits (kind, a period of activity) bound what it purges and what
// it flags; a conversation stamped ahead of the request by a fast clock is neither purged nor
// flagged, and a repeated request purges it; a conversation created at the issuing site while the
// request runs is purged, or flagged exactly when its CreatedHlc is below the request's. That race
// interleaves at transaction boundaries and is honest on both providers.
public sealed class ConversationRequestTests
{
    private const string Reason = "every conversation of a departing user";

    // ---- C-081 ---------------------------------------------------------------------------------

    // u owns c1 and c2 at A, and the administrator owns a control conversation; settled; then a
    // partition. B creates c3 for u; every clock moves one second; A's request for u's
    // conversations purges c1 and c2, each an expunge in a transaction of its own, then writes its
    // audit event, after them. Every clock moves one second and B creates c4 for u. After the
    // settle c3 and c4 are kept: neither was named. c3, created before the request (its CreatedHlc
    // is below the request's HLC), is flagged at both sites; c4, created after, is not. A dismissal
    // that names c4 is refused, c4 being flagged for nothing; the dismissal of (c3, request) clears
    // the flag at A and, once settled, at B.
    [CaseFact("C-081", "X-8", "X-4", "X-7")]
    public async Task C081_a_request_for_every_conversation_of_a_principal_purges_those_held_and_one_that_arrives_afterwards_stays_and_is_flagged_at_both_sites()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var owner = await CreateOwnerAssertCommitted(w);
        var c1 = (await w.ActAssertCommitted(new CreateConversation(w.A, owner, ConversationKind.Documents))).Value;
        var c2 = (await w.ActAssertCommitted(new CreateConversation(w.A, owner, ConversationKind.General))).Value;
        var control = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        var c3 = await w.ActAssertCommitted(new CreateConversation(w.B, owner, ConversationKind.Documents));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var outcome = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, new ExpungeTarget.ConversationsOf(owner), Reason));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var c4 = await w.ActAssertCommitted(new CreateConversation(w.B, owner, ConversationKind.Documents));

        Assert.Equal(new ValueSet<EntityRef>([c1, c2]), new ValueSet<EntityRef>(outcome.Value.Purged));
        var (purges, requestChange) = await AssertPurgesThenRequest(w, w.A, outcome);
        Assert.Equal(outcome.Value.Purged, new ValueList<EntityRef>(purges.Select(p => p.Entity)));
        var request = requestChange.Entity;
        var requestHlc = requestChange.Ref.Hlc;
        Assert.True(c3.Hlc < requestHlc && c4.Hlc > requestHlc, "Setup: c3 was created before the request and c4 after it.");
        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            foreach (var purged in new[] { c1, c2 })
            {
                var row = registers.PurgeSet[purged.Id];
                Assert.Equal(PurgeReason.Expunge, row.Reason);
                Assert.True(row.Expunged, $"X-7: the request's purge of {purged} is an expunge, at {site}.");
                Assert.Equal(Reason, row.Expunge!.Reason);
                Assert.Equal(w.Admin.Id, row.Expunge.ActorId);
                Assert.False(registers.Conversations.ContainsKey(purged.Id));
            }

            foreach (var kept in new[] { c3.Value, c4.Value, control })
            {
                Assert.True(registers.Conversations.ContainsKey(kept.Id), $"X-8, X-4: {kept} was not named by the request and stays at {site}.");
            }

            var audit = registers.AuditEvents[request.Id];
            Assert.Equal((AuditClass.Administrative, AuditActions.ConversationsOfExpunged, requestHlc), (audit.Class, audit.Action, audit.Hlc));
            Assert.True(registers.Conversations[c3.Value.Id].CreatedHlc < audit.Hlc, $"Setup: c3's CreatedHlc is below the request's HLC at {site}.");
            AssertFlags(await w.Report(site), site, (c3.Value, request));
        }

        var logBefore = await w.Log(w.A);
        (await w.Act(new DismissConversationFlag(w.A, w.Admin, c4.Value, request))).AssertRefused(RefusalKind.Invalid);
        Assert.Equal(logBefore, await w.Log(w.A));
        AssertFlags(await w.Report(w.A), w.A, (c3.Value, request));

        await w.ActAssertCommitted(new DismissConversationFlag(w.A, w.Admin, c3.Value, request));
        AssertFlags(await w.Report(w.A), w.A);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            AssertFlags(await w.Report(site), site);
            Assert.Contains((await w.Registers(site)).AuditEvents.Values, e => e.Action == AuditActions.ConversationFlagDismissed);
            Assert.True((await w.Registers(site)).Conversations.ContainsKey(c3.Value.Id), $"X-8: a dismissal purges nothing; c3 stays at {site}.");
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-081: rule tests of X-8 ----------------------------------------------------------------

    // c3 is created at B for u during a partition; A then issues two requests for u, each purging a
    // conversation A holds. After the settle c3 is flagged for both, at both sites. A dismissal made
    // at B for the first request clears that flag only, at both sites; a second dismissal for the
    // same request is refused, the flag no longer being raised. A further request, issued once c3
    // has arrived at A, purges it, and no flag is left.
    [CaseFact("C-081", "X-8")]
    public async Task C081_a_dismissal_made_at_either_site_clears_the_flag_for_its_request_only_and_a_further_request_purges_the_conversation()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var owner = await CreateOwnerAssertCommitted(w);
        var c1 = (await w.ActAssertCommitted(new CreateConversation(w.A, owner, ConversationKind.Documents))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        var c3 = (await w.ActAssertCommitted(new CreateConversation(w.B, owner, ConversationKind.Documents))).Value;
        await w.Elapse(TimeSpan.FromSeconds(1));
        var first = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, new ExpungeTarget.ConversationsOf(owner), Reason));
        Assert.Equal(new ValueList<EntityRef>([c1]), first.Value.Purged);
        var c2 = (await w.ActAssertCommitted(new CreateConversation(w.A, owner, ConversationKind.Documents))).Value;
        await w.Elapse(TimeSpan.FromSeconds(1));
        var second = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, new ExpungeTarget.ConversationsOf(owner), Reason));
        Assert.Equal(new ValueList<EntityRef>([c2]), second.Value.Purged);
        var request1 = (await AssertPurgesThenRequest(w, w.A, first)).Request.Entity;
        var request2 = (await AssertPurgesThenRequest(w, w.A, second)).Request.Entity;
        await w.Heal(w.A, w.B);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            AssertFlags(await w.Report(site), site, (c3, request1), (c3, request2));
        }

        await w.ActAssertCommitted(new DismissConversationFlag(w.B, w.Admin, c3, request1));
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            AssertFlags(await w.Report(site), site, (c3, request2));
        }

        (await w.Act(new DismissConversationFlag(w.A, w.Admin, c3, request1))).AssertRefused(RefusalKind.Invalid);

        var further = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, new ExpungeTarget.ConversationsOf(owner), Reason));
        Assert.Equal(new ValueList<EntityRef>([c3]), further.Value.Purged);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.True((await w.Registers(site)).PurgeSet.ContainsKey(c3.Id), $"X-8: the further request purged c3, at {site}.");
            AssertFlags(await w.Report(site), site);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // A request with limits purges only the conversations it holds within them, and flags only
    // those within them. By kind: u's general conversations, not its documents ones. By a period of
    // activity: u has a conversation active (created, with a message) ten days before the request
    // and one active a moment before it; the period starts, or ends, five days after the first. In
    // each variant a conversation of u created at B during the partition, before the request, is
    // flagged only if it falls within the limits; the ones held outside them are kept and are not
    // flagged.
    [CaseTheory("C-081", "X-8")]
    [InlineData("kind")]
    [InlineData("from")]
    [InlineData("to")]
    public async Task C081_a_request_with_limits_purges_and_flags_only_the_conversations_within_them(string limit)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var owner = await CreateOwnerAssertCommitted(w);
        ExpungeTarget.ConversationsOf target;
        EntityRef inside;
        EntityRef[] kept;
        EntityRef? flaggedLate;
        if (limit == "kind")
        {
            var documents = await CreateConversationAssertCommitted(w, w.A, owner, ConversationKind.Documents, null);
            inside = await CreateConversationAssertCommitted(w, w.A, owner, ConversationKind.General, null);
            await w.Settle();
            await w.Cut(w.A, w.B);
            var lateGeneral = await CreateConversationAssertCommitted(w, w.B, owner, ConversationKind.General, null);
            var lateDocuments = await CreateConversationAssertCommitted(w, w.B, owner, ConversationKind.Documents, null);
            kept = [documents, lateGeneral, lateDocuments];
            flaggedLate = lateGeneral;
            target = new ExpungeTarget.ConversationsOf(owner) { Kind = ConversationKind.General };
        }
        else
        {
            var old = await CreateConversationAssertCommitted(w, w.A, owner, ConversationKind.Documents, "an old question");
            var bound = (await w.Replication(w.A)).Clocks.WallClock + TimeSpan.FromDays(5);
            await w.Elapse(TimeSpan.FromDays(10));
            var recent = await CreateConversationAssertCommitted(w, w.A, owner, ConversationKind.Documents, "a recent question");
            await w.Settle();
            await w.Cut(w.A, w.B);
            var late = await CreateConversationAssertCommitted(w, w.B, owner, ConversationKind.Documents, "a late question");
            if (limit == "from")
            {
                inside = recent;
                kept = [old, late];
                flaggedLate = late;
                target = new ExpungeTarget.ConversationsOf(owner) { ActiveFrom = bound };
            }
            else
            {
                inside = old;
                kept = [recent, late];
                flaggedLate = null;
                target = new ExpungeTarget.ConversationsOf(owner) { ActiveTo = bound };
            }
        }

        await w.Elapse(TimeSpan.FromSeconds(1));
        var outcome = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, target, Reason));
        Assert.Equal(new ValueList<EntityRef>([inside]), outcome.Value.Purged);
        var request = (await AssertPurgesThenRequest(w, w.A, outcome)).Request.Entity;
        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.True(registers.PurgeSet.ContainsKey(inside.Id), $"X-8: the conversation within the limits is purged at {site}.");
            foreach (var conversation in kept)
            {
                Assert.True(registers.Conversations.ContainsKey(conversation.Id), $"X-8: {conversation} is not purged and is kept at {site}.");
            }

            if (flaggedLate is { } late)
            {
                AssertFlags(await w.Report(site), site, (late, request));
            }
            else
            {
                AssertFlags(await w.Report(site), site);
            }
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // B's clock runs 30 s ahead, within the skew bound. During a partition B creates c for u, and a
    // second later A issues a request for u's conversations: c was created first, but its
    // CreatedHlc, from B's clock, is above the request's HLC. Once settled, c is neither purged
    // nor flagged at either site: the flag compares HLCs, not arrival or wall-clock order. The
    // request repeated purges it.
    [CaseFact("C-081", "X-8")]
    public async Task C081_a_conversation_created_shortly_before_the_request_at_a_site_whose_clock_runs_ahead_is_neither_purged_nor_flagged_until_the_request_is_repeated()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var owner = await CreateOwnerAssertCommitted(w);
        var held = (await w.ActAssertCommitted(new CreateConversation(w.A, owner, ConversationKind.Documents))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.Skew(w.B, TimeSpan.FromSeconds(30));

        var ahead = await w.ActAssertCommitted(new CreateConversation(w.B, owner, ConversationKind.Documents));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var outcome = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, new ExpungeTarget.ConversationsOf(owner), Reason));
        Assert.Equal(new ValueList<EntityRef>([held]), outcome.Value.Purged);
        var requestHlc = (await AssertPurgesThenRequest(w, w.A, outcome)).Request.Ref.Hlc;
        Assert.True(ahead.Hlc > requestHlc, "Setup: the conversation created first carries the higher HLC.");
        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.True((await w.Registers(site)).Conversations.ContainsKey(ahead.Value.Id), $"X-8: the conversation was not named and stays at {site}.");
            AssertFlags(await w.Report(site), site);
        }

        var repeated = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, new ExpungeTarget.ConversationsOf(owner), Reason));
        Assert.Equal(new ValueList<EntityRef>([ahead.Value]), repeated.Value.Purged);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.True((await w.Registers(site)).PurgeSet.ContainsKey(ahead.Value.Id), $"X-8: the repeated request purged the conversation, at {site}.");
            AssertFlags(await w.Report(site), site);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // Each repetition: a fresh principal u owning two conversations at A. A conversation for u is
    // created at A while A's request for u's conversations runs. Created before the request found
    // what A holds, it is among its purges; otherwise it is kept, and it is flagged by the request
    // exactly when its CreatedHlc is below the request's HLC (created while the purges ran, before
    // the request's audit event), and not when it was created after. Both sites end with the same
    // flags.
    [CaseFact("C-081", "X-8", "X-4")]
    public async Task C081_a_conversation_created_at_the_issuing_site_while_the_request_runs_is_purged_or_flagged_unless_created_after_the_request()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var held = new Dictionary<int, ValueSet<EntityRef>>();
        var purged = 0;
        var kept = 0;

        var report = await w.Race<WriteOutcome<EntityRef>, WriteOutcome<ExpungeResult>>(
            "a conversation created at A against A's request for every conversation of its owner",
            async (world, repetition) =>
            {
                var owner = (await world.ActAssertCommitted(new CreatePrincipal(world.A, world.Admin, new PrincipalSpec.LocalUser($"Owner {repetition}")))).Value;
                var first = (await world.ActAssertCommitted(new CreateConversation(world.A, owner, ConversationKind.Documents))).Value;
                var second = (await world.ActAssertCommitted(new CreateConversation(world.A, owner, ConversationKind.General))).Value;
                held[repetition] = new ValueSet<EntityRef>([first, second]);
                return new RacePair<WriteOutcome<EntityRef>, WriteOutcome<ExpungeResult>>(
                    new CreateConversation(world.A, owner, ConversationKind.Documents),
                    new Expunge(world.A, world.Admin, new ExpungeTarget.ConversationsOf(owner), Reason));
            },
            async (world, run) =>
            {
                var created = run.First.AssertCommitted("the creation of a conversation");
                var named = run.Second.AssertCommitted("the request").Purged;
                Assert.All(held[run.Repetition], conversation => Assert.Contains(conversation, named));
                var (_, request) = await AssertPurgesThenRequest(world, world.A, run.Second);
                var registers = await world.Registers(world.A);
                var flagged = (await world.Report(world.A)).ConversationsFlaggedForFurtherRequest.Contains(new FlaggedConversation(created, request.Entity));
                if (named.Contains(created))
                {
                    purged++;
                    Assert.True(registers.PurgeSet.ContainsKey(created.Id), $"X-8: the conversation the request named is purged (schedule {run.Schedule}).");
                    Assert.False(flagged, $"X-8: a purged conversation is not flagged (schedule {run.Schedule}).");
                }
                else
                {
                    kept++;
                    Assert.True(registers.Conversations.ContainsKey(created.Id), $"X-8: a conversation the request did not name stays (schedule {run.Schedule}).");
                    Assert.True(
                        flagged == (run.First.Last().Hlc < request.Ref.Hlc),
                        $"X-8: a conversation kept is flagged exactly when its CreatedHlc is below the request's HLC, but it is {(flagged ? string.Empty : "not ")}flagged (schedule {run.Schedule}).");
                }
            });

        Assert.Equal(100, report.Runs.Count);

        // On the in-memory engine the scheduler draws the order from the race's fixed seed, so both
        // outcomes are certain to occur; on PostgreSQL the database decides the order, and package
        // P0-19 decides whether this assertion applies there.
        Assert.True(purged > 0 && kept > 0, $"The race exercised one order only ({purged} conversations created before the request found them, {kept} after).");
        await w.Settle();
        Assert.Equal(
            (await w.Report(w.A)).ConversationsFlaggedForFurtherRequest,
            (await w.Report(w.B)).ConversationsFlaggedForFurtherRequest);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- Helpers -------------------------------------------------------------------------------

    private static async Task<EntityRef> CreateOwnerAssertCommitted(SpecWorld w) =>
        (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Owner")))).Value;

    /// <summary>A conversation of the owner at a site, with one question in it when <paramref name="question"/> is given.</summary>
    private static async Task<EntityRef> CreateConversationAssertCommitted(SpecWorld w, SiteRef site, EntityRef owner, ConversationKind kind, string? question)
    {
        var conversation = (await w.ActAssertCommitted(new CreateConversation(site, owner, kind))).Value;
        if (question is not null)
        {
            await w.ActAssertCommitted(new AddMessage(site, owner, conversation, MessageRole.User, question));
        }

        return conversation;
    }

    /// <summary>
    /// X-8, X-4: a request's changes, read from the issuing site's log, are one purge per
    /// conversation it names, in the order of its result, each in a transaction of its own, then
    /// the request's administrative audit event, after them. Returns the purges and the request.
    /// </summary>
    private static async Task<(IReadOnlyList<ChangeEnvelope> Purges, (EntityRef Entity, ChangeRef Ref) Request)> AssertPurgesThenRequest(
        SpecWorld w, SiteRef site, WriteOutcome<ExpungeResult> outcome)
    {
        var envelopes = new List<ChangeEnvelope>();
        foreach (var change in outcome.Changes)
        {
            var stored = await w.StoredChange(site, change);
            Assert.True(stored is not null, $"Setup: {site} stores the request's change at {change.Coordinates}.");
            envelopes.Add(stored!.Envelope);
        }

        var purges = envelopes.SkipLast(1).ToList();
        Assert.All(purges, p => Assert.Equal(OperationKind.Purge, p.Operation));
        Assert.Equal(outcome.Value.Purged, new ValueList<EntityRef>(purges.Select(p => p.Entity)));
        for (var i = 1; i < purges.Count; i++)
        {
            Assert.True(purges[i - 1].Hlc < purges[i].Hlc, "X-8, X-4: each purge of the request is applied in a transaction of its own, after the one before.");
        }

        var request = envelopes[^1];
        Assert.Equal(EntityKind.AuditEvent, request.EntityType);
        Assert.All(purges, p => Assert.True(p.Hlc < request.Hlc, "X-8: the request's audit event is written after its purges."));
        var audit = (await w.Registers(site)).AuditEvents[request.EntityId];
        Assert.Equal((AuditClass.Administrative, AuditActions.ConversationsOfExpunged), (audit.Class, audit.Action));
        return (purges, (request.Entity, outcome.Changes[^1]));
    }

    private static void AssertFlags(SiteReport report, SiteRef where, params (EntityRef Conversation, EntityRef Request)[] expected)
    {
        var flags = new ValueSet<FlaggedConversation>(expected.Select(f => new FlaggedConversation(f.Conversation, f.Request)));
        Assert.True(
            flags.Equals(report.ConversationsFlaggedForFurtherRequest),
            $"X-8: the conversations flagged at {where} are {report.ConversationsFlaggedForFurtherRequest}, but {flags} are expected.");
    }
}
