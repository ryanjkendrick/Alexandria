using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the product's own tests, run against the model, showed wrong (round eighteen, the rulings on the product's tests; decision 73). One test or a
// small group for each item, written from the rule's sentence. These run on the model alone, whichever implementation the run selects: the product's tests are not run
// against the model in CI, so these hold the behaviour.
public sealed class ProductTestsAgainstTheModelTests
{
    private const string Reason = "removed";

    private static readonly TimeSpan NinetyOneDays = TimeSpan.FromDays(91);

    private static readonly TimeSpan BeforeTheBound = TimeSpan.FromHours(23);

    private static readonly TimeSpan PastTheBound = TimeSpan.FromHours(25);

    // ---- M41: X-7, X-8 (decision 73) -----------------------------------------------------------------------------------------------------

    // "It is named by entity id, never by key, carries a reason and is audited. A reason that is empty or blank is none: the expunge, or the request of X-8, is refused as
    // invalid and keeps nothing" (X-7). An expunge of a page, and a request for every conversation of its owner, each with no reason or a blank one: refused as invalid, with
    // nothing logged, nothing purged, and the page and the conversation still held. The model committed both.
    [RuleTheory("X-7", "X-8")]
    [InlineData("a page", "")]
    [InlineData("a page", " ")]
    [InlineData("a page", "\t\n")]
    [InlineData("conversations", "")]
    [InlineData("conversations", "  ")]
    public async Task M41_an_expunge_or_a_request_with_no_reason_or_a_blank_one_is_refused_as_invalid_and_keeps_nothing(string target, string reason)
    {
        await using var w = await ModelWorld();
        var (_, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var owner = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Owner")))).Value;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, owner, ConversationKind.General))).Value;
        var logged = (await w.Log(w.A)).Changes.Count;

        var outcome = await w.Act(new Expunge(w.A, w.Admin, target == "a page" ? ExpungeTarget.Of(page) : new ExpungeTarget.ConversationsOf(owner), reason));

        outcome.AssertRefused(RefusalKind.Invalid);
        Assert.Empty(outcome.Changes);
        Assert.Equal(logged, (await w.Log(w.A)).Changes.Count);
        var registers = await w.Registers(w.A);
        Assert.Empty(registers.PurgeSet);
        Assert.True(registers.Pages.ContainsKey(page.Id) && registers.Conversations.ContainsKey(conversation.Id));
    }

    // "A request whose period ends before it begins is refused as invalid and keeps nothing" (X-8, decision 73). A conversation with a message written now; a request for its
    // owner's conversations whose period ends a day before it begins is refused, and keeps the conversation; one whose period begins and ends at the same instant is a
    // period, and the request is not refused for it.
    [RuleTheory("X-8")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task M41_a_request_whose_period_ends_before_it_begins_is_refused_as_invalid_and_keeps_nothing(bool reversed)
    {
        await using var w = await ModelWorld();
        var owner = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Owner")))).Value;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, owner, ConversationKind.General))).Value;
        var now = (await w.Replication(w.A)).Clocks.WallClock;
        var logged = (await w.Log(w.A)).Changes.Count;
        var target = new ExpungeTarget.ConversationsOf(owner) { ActiveFrom = now, ActiveTo = reversed ? now - TimeSpan.FromDays(1) : now };

        var outcome = await w.Act(new Expunge(w.A, w.Admin, target, Reason));

        if (reversed)
        {
            outcome.AssertRefused(RefusalKind.Invalid);
            Assert.Equal(logged, (await w.Log(w.A)).Changes.Count);
        }
        else
        {
            outcome.AssertCommitted("a request whose period is one instant");
        }

        Assert.True((await w.Registers(w.A)).Conversations.ContainsKey(conversation.Id), "a conversation with no message falls within no period, and a refused request keeps it");
    }

    // ---- M42: X-8, X-4 (decision 73) ------------------------------------------------------------------------------------------------------

    // "A request for every conversation of a principal purges, one by one, those the site holds (X-4), and looks again after each until it finds none, so that one created at
    // the issuing site while the purges ran is purged with the rest" (X-8). Each repetition: a new principal with three conversations at A, and a fourth created at A while A's
    // request for that principal's conversations runs. Every conversation committed before the request's audit event is purged by it, the one that came between two of its
    // purges included, and none is left flagged; one committed after the audit event is kept. The model fixed what to purge at the request's first step, and flagged one
    // created between its purges.
    [RuleFact("X-8", "X-4")]
    public async Task M42_a_request_looks_again_after_each_purge_and_purges_a_conversation_created_between_them()
    {
        await using var w = await ModelWorld();
        var between = 0;
        var report = await w.Race<WriteOutcome<EntityRef>, WriteOutcome<ExpungeResult>>(
            "a conversation created at A while A's request for its owner's conversations runs",
            async (world, repetition) =>
            {
                var owner = (await world.ActAssertCommitted(new CreatePrincipal(world.A, world.Admin, new PrincipalSpec.LocalUser($"Principal {repetition}")))).Value;
                for (var i = 0; i < 3; i++)
                {
                    await world.ActAssertCommitted(new CreateConversation(world.A, owner, ConversationKind.General));
                }

                return new RacePair<WriteOutcome<EntityRef>, WriteOutcome<ExpungeResult>>(
                    new CreateConversation(world.A, owner, ConversationKind.General),
                    new Expunge(world.A, world.Admin, new ExpungeTarget.ConversationsOf(owner), Reason));
            },
            async (world, run) =>
            {
                var created = run.First.AssertCommitted("the creation");
                var purged = run.Second.AssertCommitted("the request").Purged;
                var createdAt = run.First.Last().Hlc;
                var audit = run.Second.Changes[^1].Hlc;
                if (createdAt > audit)
                {
                    Assert.DoesNotContain(created, purged);
                    Assert.True((await world.Registers(world.A)).Conversations.ContainsKey(created.Id), "one that arrives after the request's audit event was not named, and stays");
                    return;
                }

                Assert.Contains(created, purged);
                Assert.Equal(4, purged.Count);
                if (createdAt > run.Second.Changes[0].Hlc)
                {
                    between++;
                }
            },
            repetitions: 40,
            seed: 7);

        Assert.Equal(40, report.Runs.Count);
        AssertSetup(between > 0, "a conversation created between two of a request's purges");
        Assert.Empty((await w.Report(w.A)).ConversationsFlaggedForFurtherRequest);
    }

    // ---- M43: K-3, the contract on RowRemovalDescription (decision 73) -----------------------------------------------------------------------

    // The model's description names a handler that applies a change type by that type's text: what a conversation's purge removes is declared under "Conversation.Purge",
    // and is its row and its messages, each a purge's removal. Every purge's declared removals are under the purge of a purgeable kind. A conversation with two messages
    // deleted by its owner records exactly those removals, each under the conversation. The model declared every purge's removals under one handler, "Purge".
    [RuleFact("K-3", "X-8")]
    public async Task M43_a_handler_is_named_by_its_change_types_text_and_a_conversations_purge_declares_its_row_and_messages()
    {
        await using var w = await ModelWorld();
        var owner = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Owner")))).Value;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, owner, ConversationKind.General))).Value;
        var first = (await w.ActAssertCommitted(new AddMessage(w.A, owner, conversation, MessageRole.User, "first"))).Value;
        var second = (await w.ActAssertCommitted(new AddMessage(w.A, owner, conversation, MessageRole.Assistant, "second") { InReplyTo = first })).Value;

        await w.ActAssertCommitted(new DeleteConversation(w.A, owner, conversation));

        var removals = (await w.Model()).Removals;
        var declared = removals.Where(r => r.Handler == new ChangeType(EntityKind.Conversation, OperationKind.Purge).ToString()).ToList();
        Assert.Equal(new HashSet<string> { "Conversation", "Message" }, declared.Select(r => r.Table).ToHashSet());
        Assert.All(declared, r => Assert.Equal(RemovalKind.Purge, r.Kind));
        var purgeHandlers = EntityKind.Purgeable.Select(k => new ChangeType(k, OperationKind.Purge).ToString()).ToHashSet();
        Assert.All(removals.Where(r => r.Kind == RemovalKind.Purge), r => Assert.Contains(r.Handler, purgeHandlers));
        var recorded = (await w.Removals(w.A)).Where(r => r.PurgedEntity == conversation).ToList();
        Assert.Equal(new HashSet<EntityRef?> { conversation, first, second }, recorded.Select(r => r.Row).ToHashSet());
        Assert.All(recorded, r => Assert.Contains(r.Table, declared.Select(d => d.Table)));
    }

    // ---- M44: K-4 (decision 48) -------------------------------------------------------------------------------------------------------------

    // "A site so left with no peer restores as a site with no peer does" (K-4, decision 48), and an isolated restore enabled later is a restore. A deregisters B and is backed
    // up; the backup is restored isolated, and replication is then enabled: the enabling asks B nothing, has nothing to replay, and opens; A#2 writes, and B has not heard of
    // its incarnation. The model left the instance opened isolated, as for a peer out of reach.
    [RuleFact("K-4", "I-6")]
    public async Task M44_an_isolated_restore_whose_rows_hold_its_peer_deregistered_opens_when_replication_is_enabled()
    {
        await using var w = await ModelWorld();
        await w.Settle();
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        var backup = await w.TakeBackup(w.A);
        var isolated = await w.Restore(new RestoreBackup(backup));
        AssertSetup(isolated.Step == RestoreStep.OpenIsolated, "A#2 opened isolated");

        var enabled = await w.Act(new EnableReplication(isolated.Instance));

        var opened = enabled.Step == RestoreStep.Open ? enabled : await w.Act(new CompleteRestore(isolated.Instance));
        Assert.Equal(RestoreStep.Open, opened.Step);
        var a2 = await w.Replication(isolated.Instance);
        Assert.Equal(SiteMode.Open, a2.Mode);
        Assert.DoesNotContain((await w.Replication(w.B)).Incarnations, i => i.Site == a2.Site && i.Incarnation == a2.CurrentIncarnation);
        await w.ActAssertCommitted(new CreateProject(isolated.Instance, w.Admin, "after", "After the enabling"));
    }

    // ---- M45: I-7, the restore procedure's step 3 ---------------------------------------------------------------------------------------------

    // Step 3 of the restore procedure: the pruned-history check "also runs ... when a restore whose peer was out of reach first reaches it". A is backed up and writes again;
    // B takes it and is then seeded from A, so it holds A's stream only from its seed point. B#2 stops; A's backup is restored rejoining, stopped before its replay, its mark
    // pending. B#2 starts and the completion reaches it: the check finds that B#2 cannot serve what the replay needs, the restore stops at pruned history, takes no mark and
    // writes nothing, and every later completion says the same. Without the seed (the control) the completion takes the mark and goes on to replay. The model took the mark
    // without the check and reported the replay.
    [RuleTheory("I-7", "I-6")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task M45_a_pending_mark_taken_from_a_peer_that_cannot_serve_the_site_stops_the_restore_at_pruned_history(bool peerReseeded)
    {
        await using var w = await ModelWorld();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "after the backup" });
        await w.Settle();
        var peer = peerReseeded ? (await w.SeedFrom(w.A, w.B)).Instance : w.B;
        await w.StopInstance(peer);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup((await w.Replication(restored.Instance)).HighWaterMark.Count == 0, "A#2's mark pending, its peer out of reach");
        await w.StartInstance(peer);
        var logged = (await w.Log(restored.Instance)).Changes;

        var first = await w.Act(new CompleteRestore(restored.Instance));
        var again = await w.Act(new CompleteRestore(restored.Instance));

        if (!peerReseeded)
        {
            Assert.NotEqual(RestoreStep.PrunedHistory, first.Step);
            Assert.NotEmpty((await w.Replication(restored.Instance)).HighWaterMark);
            return;
        }

        Assert.Equal((RestoreStep.PrunedHistory, RestoreStep.PrunedHistory), (first.Step, again.Step));
        var state = await w.Replication(restored.Instance);
        Assert.Equal((SiteMode.Maintenance, RestoreStep.PrunedHistory), (state.Mode, state.RestoreStep));
        Assert.Empty(state.HighWaterMark);
        var peerSite = (await w.Replication(peer)).Site;
        Assert.Contains((await w.Report(restored.Instance)).AssertAlertActive(AlertKind.PrunedHistory), a => a.Origin == peerSite);
        Assert.Equal(logged, (await w.Log(restored.Instance)).Changes);
    }

    // ---- M46: the contract on CurrentIncarnation (Semantics.cs) -------------------------------------------------------------------------------

    // An instance that has adopted no incarnation writes under none, and shows none as its current incarnation: one whose adoption was refused as uncorroborated, and one a
    // rejoin stopped at the pruned-history check. Once the first adopts, it shows the incarnation it adopted. The model showed the backup's incarnation, the old instance's.
    [RuleTheory("I-9", "T-5", "I-7")]
    [InlineData("refused as uncorroborated")]
    [InlineData("pruned history")]
    public async Task M46_an_instance_that_has_adopted_no_incarnation_shows_none(string why)
    {
        await using var w = await ModelWorld(why == "refused as uncorroborated"
            ? spec => spec with { Sites = new ValueList<SiteSpec>([new SiteSpec("A") { OperatingSystemSynchronised = false }, new SiteSpec("B")]) }
            : null);
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        if (why == "refused as uncorroborated")
        {
            await w.Elapse(TimeSpan.FromHours(2));
            await w.Cut(w.A, w.B);
        }
        else
        {
            await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "after the backup" });
            await w.Settle();
            await w.SeedFrom(w.A, w.B);
        }

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });

        AssertSetup(restored.Incarnation is null, $"A#2 to have adopted no incarnation ({restored.Step})");
        Assert.Equal(default, (await w.Replication(restored.Instance)).CurrentIncarnation);
        if (why == "refused as uncorroborated")
        {
            await w.Clock(restored.Instance, new ClockStep.SetOperatingSystemSynchronised(true));
            var adopted = await w.Act(new CompleteRestore(restored.Instance));
            Assert.NotNull(adopted.Incarnation);
            Assert.Equal(adopted.Incarnation, (await w.Replication(restored.Instance)).CurrentIncarnation);
        }
    }

    // ---- M47: D-10 (decision 73), T-4 ---------------------------------------------------------------------------------------------------------

    // "Beside a purge deferred for skew it is that purge's own report of skew (T-4), which the waiting change joins at the bound, and no other report is made" (D-10). Cut off
    // from B, A writes revisions r1 and r2 (r2 on r1); its clock then runs two hours ahead and it expunges r1. B takes r1's creation as a stub, r2 waiting for r1, and the
    // purge deferred for skew. Before the bound r2 is in no report; past it, r2 is among the changes of A's report of skew beside the purge, and neither lost history nor a
    // report of a purge buffered as unknown is made. The model raised the report of a purge buffered as unknown for one deferred for skew.
    [RuleFact("D-10", "T-4")]
    public async Task M47_a_change_waiting_for_an_entity_named_by_a_purge_deferred_for_skew_joins_that_purges_report_of_skew_at_the_bound()
    {
        await using var w = await ModelWorld();
        await w.Settle();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Cut(w.A, w.B);
        var r1 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "r1"))).Value;
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r1, "r2"))).Last();
        await w.Skew(w.A, TimeSpan.FromHours(2));
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r1), Reason))).Changes[0];
        await w.Heal(w.A, w.B);
        var pull = await w.Pull(w.B, w.A);
        pull.Got(r2).AssertBuffered(BufferReason.MissingDependencies, "r2 at B, waiting for r1");
        pull.Got(purge).AssertBuffered(BufferReason.ClockSkew, "the purge of r1, two hours ahead");

        await w.Elapse(w.B, BeforeTheBound);
        var before = await w.Report(w.B);
        Assert.DoesNotContain(before.AssertAlertActive(AlertKind.ClockSkewDeferred).SelectMany(a => a.Changes), c => c.Id == r2.Id);
        before.AssertNoActiveAlert(AlertKind.WaitingForUnknownPurge);

        await w.Elapse(w.B, PastTheBound - BeforeTheBound);
        var after = await w.Report(w.B);
        var skew = Assert.Single(after.AssertAlertActive(AlertKind.ClockSkewDeferred));
        Assert.Contains(skew.Changes, c => c.Id == r2.Id);
        Assert.Contains(skew.Changes, c => c.Id == purge.Id);
        after.AssertNoActiveAlert(AlertKind.WaitingForUnknownPurge);
        after.AssertNoActiveAlert(AlertKind.LostHistory);
    }

    // ---- M48: D-9, T-6 --------------------------------------------------------------------------------------------------------------------

    // "The stored form of a buffered change is derived from the purge set each time the change is judged again, whichever route releases it" (D-9), and the override judges
    // what it passes under the build the site now runs. A runs a build that cannot read a message; B's clock is ninety seconds ahead, and B's message m, drawing on A's page
    // p, waits at A for skew, as it came. A expunges p; m is left as it came, unread. A's build then reads messages, and before any exchange the override passes m: it is
    // applied redacted, its change stored redacted, and its text is stored nowhere at A. The model judged m under the build it arrived with, and kept it waiting as unknown.
    [RuleFact("D-9", "T-6", "X-7")]
    public async Task M48_a_message_passed_by_the_override_is_judged_under_the_build_the_site_now_runs_and_applied_redacted()
    {
        await using var w = await ModelWorld();
        await w.Settle();
        var text = Marker.Of("m48-override");
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        await w.Settle();
        await w.SetBuild(w.A, Builds.Unknown(EntityKind.Message, OperationKind.Create));
        await w.Skew(w.B, TimeSpan.FromSeconds(90));
        var message = await w.ActAssertCommitted(new AddMessage(w.B, w.Admin, conversation, MessageRole.Assistant, text)
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(revision, page)]),
        });
        (await w.Pull(w.A, w.B)).Got(message.Last()).AssertBuffered(BufferReason.ClockSkew, "m at A, ninety seconds ahead");
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason));
        AssertSetup((await w.StoredChange(w.A, message.Last()))?.Form == StoredForm.Whole, "m left as it came, unread");
        await w.SetBuild(w.A, SiteBuild.Current);

        await w.ActAssertCommitted(new AcceptSkew(w.A, w.Admin, w.B));

        Assert.Equal(ChangeDisposition.Applied, await w.Disposition(w.A, message.Last()));
        var row = (await w.Registers(w.A)).Messages[message.Value.Id];
        Assert.True(row.IsRedacted);
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.A, message.Last()))?.Form);
        Assert.True((await w.FindText(w.A, text)).IsEmpty, "X-7: no copy of the redacted message's content at A");
    }

    // ---- M49: G-5, D-4 step 4 -------------------------------------------------------------------------------------------------------------

    // "Orphaned content (X-2) is embeddable in no space ... a received set for it is discarded at step 4 of D-4" (G-5). Two pages of one project, each with a generation, both
    // sites serving the space. Cut off, B moves the first page into a project that A expunges meanwhile, and B embeds both pages. When A takes B's sets, the first page is an
    // orphan at A: its set is discarded at step 4, and the second page's set is applied. The model's step 4 read the policy of the purged project, which no longer restricts
    // anything, and applied the orphan's set.
    [RuleFact("G-5", "D-4", "X-2")]
    public async Task M49_a_set_received_for_an_orphan_is_discarded_at_step_4()
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var second = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, d.Project, "Second", "second text"))).Value;
        var other = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "other", "Other"))).Value;
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("orphan text"))).Value;
        var g2 = (await PublishAssertCommitted(w, w.A, second.Revision, second.Page, d.Configuration, Chunks("second text"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new Move(w.B, w.Admin, d.Page, other));
        var orphanSet = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g.Generation, d.Space)).Last();
        var standingSet = (await EmbedAssertCommitted(w, w.B, second.Revision, second.Page, g2.Generation, d.Space)).Last();
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(other), Reason));
        await w.Heal(w.A, w.B);

        var pull = await w.Pull(w.A, w.B);

        AssertSetup((await w.Report(w.A)).Orphaned.Contains(d.Page), "the first page orphaned at A");
        pull.Got(orphanSet).AssertDisposition(ChangeDisposition.Discarded(4), "B's set of the orphan");
        pull.Got(standingSet).AssertDisposition(ChangeDisposition.Applied, "B's set of the page whose project stands");
        Assert.Empty(await VectorsOf(w, w.A, d.Space, g.OutputHash));
    }

    // ---- M50: G-6, K-2 --------------------------------------------------------------------------------------------------------------------

    // The chunks of a generation that is neither lexically nor semantically active "are kept while a Citation held at this site references the generation, or until the
    // minimum age (K-2) has passed since it last was either" (G-6). At A, gx and then g (a later extractor) are published of r1, so gx stops being lexically active at once;
    // r2 then supersedes r1. Past the minimum age both are collected. A derives gx again, storing its chunks: gx last was active more than the minimum age ago, so the next
    // collection takes them at once. A generation of r2 that stops being active only now (the control) is not collected. The model started gx's age again when its chunks were
    // stored again.
    [RuleFact("G-6", "K-2")]
    public async Task M50_the_minimum_age_runs_from_when_a_generation_last_was_active_and_not_from_when_its_chunks_were_stored_again()
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A);
        var gx = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("x"))).Value;
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("g"), extractor: 2)).Value;
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "second"))).Value;
        await w.Elapse(NinetyOneDays);
        var collected = (await w.RunJob(w.A, SiteJob.ChunkCollection)).GenerationsCollected;
        AssertSetup(collected.Contains(gx.Generation) && collected.Contains(g.Generation), "gx and g collected past the minimum age");
        var again = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("x"));
        AssertSetup(again.Value.ChunksStored, "gx derived again with its chunks stored");
        var ofR2 = (await PublishAssertCommitted(w, w.A, r2, d.Page, d.Configuration, Chunks("second"))).Value;
        await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, r2, "third"));

        var now = (await w.RunJob(w.A, SiteJob.ChunkCollection)).GenerationsCollected;

        Assert.Equal(new ValueList<EntityRef>([gx.Generation]), now);
        await AssertChunksNotHeld(w, w.A, gx.Generation, "gx last was active more than the minimum age ago");
        await AssertChunksHeld(w, w.A, ofR2.Generation, ofR2.OutputHash);
    }

    // ---- M51: D-5, D-9 ---------------------------------------------------------------------------------------------------------------------

    // "A build older than the one that buffered a set under step 9 of D-4 judges the set again as unknown (D-9), and the set holds the watermark from then" (D-5). Both sites
    // serve the space; g of r1 is published at A and B embeds it, A not yet pulling from B. A supersedes r1, and B takes that revision; past the minimum age both collect g;
    // A expunges the new revision, and B takes the purge, so r1 is current again and nobody holds g's chunks. A then takes B's set, which waits under step 9, not holding
    // A's watermark of B's stream. A's build then cannot read an embedding set: nothing is judged again until the next exchange; in that handshake the set is judged again,
    // shows as unknown in A's buffer, and the watermark falls below it. The model's buffer went on showing the set as waiting for its generation.
    [RuleFact("D-5", "D-9", "D-4")]
    public async Task M51_a_waiting_set_judged_again_as_unknown_by_an_older_build_shows_as_unknown_and_holds_the_watermark_from_then()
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
        AssertSetup(await AppliedAtA(w, set) >= set.Coordinates.Sequence, "the waiting set not holding A's watermark of B's stream");

        await w.SetBuild(w.A, Builds.Unknown(EntityKind.EmbeddingSet, OperationKind.PublishEmbeddings));
        Assert.True(await AppliedAtA(w, set) >= set.Coordinates.Sequence, "nothing is judged again when a build changes");
        await w.Handshake(w.A, w.B);

        (await w.Replication(w.A)).AssertBufferHolds(set, BufferReason.UnknownOperation);
        Assert.Equal(new Sequence(set.Coordinates.Sequence.Value - 1), await AppliedAtA(w, set));
    }

    private static async Task<Sequence> AppliedAtA(SpecWorld w, ChangeRef change) =>
        (await w.Replication(w.A)).CursorOf(change.Coordinates.Stream)!.Applied;

    // ---- M52: G-6 (decision 73) -----------------------------------------------------------------------------------------------------------

    // G-6 (decision 73): at a site never told what it serves, "the chunks they sit on are kept with them: for keeping, every space counts at such a site, and the generation of
    // a current source that would be semantically active in a space, were the site serving it, keeps its chunks as an active one does, past the minimum age and whether or not
    // it is still lexically active". A embeds g1 of its page and seeds B; A then publishes g2 (a later extractor), which B takes and does not embed. 91 days later, at B
    // (told nothing), no generation is semantically active, the reconciler removes nothing and a collection takes nothing: g1's chunks and the two vectors on them are kept.
    // Once B is told it serves the space, g1 is semantically active there. The model collected g1 and its vectors with it.
    [RuleFact("G-6", "K-2")]
    public async Task M52_a_site_never_told_what_it_serves_keeps_the_chunks_under_the_vectors_its_seed_carried()
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("one", "two"))).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g1.Generation, d.Space);
        var b2 = (await w.SeedFrom(w.A, w.B)).Instance;
        var g2 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("one", "three"), extractor: 2)).Value;
        await w.Pull(b2, w.A);
        AssertSetup((await w.Projections(b2)).Sources[d.Revision.Id].LexicallyActiveGeneration == g2.Generation, "g2 lexically active at B#2");
        await w.Elapse(NinetyOneDays);

        Assert.Empty((await w.RunJob(b2, SiteJob.EmbeddingReconciler)).VectorsRemoved);
        Assert.DoesNotContain(g1.Generation, (await w.RunJob(b2, SiteJob.ChunkCollection)).GenerationsCollected);

        Assert.Empty((await w.Derived(b2)).SemanticallyActive);
        await AssertChunksHeld(w, b2, g1.Generation, g1.OutputHash);
        Assert.Equal(2, (await VectorsOf(w, b2, d.Space, g1.OutputHash)).Count);
        await w.ActAssertCommitted(new SetEmbeddingRole(b2, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Active));
        Assert.Equal(g1.Generation, (await w.Derived(b2)).SemanticallyActive[new SourceInSpace(d.Revision, d.Space)]);
    }

    // ---- M53: the contract on FindText (decision 73) -----------------------------------------------------------------------------------------

    // FindText is "every place a marker string is stored: any column of any row, any change payload", and a place is named by the data model's table and column. A chunk's
    // text is stored in the chunk row a site holds: found at A as Chunk.Text with the chunk's row, as well as in the publication's payload, and in a seed export of A, which
    // carries the chunk set. The model looked in no chunk row.
    [RuleFact("X-5", "G-6")]
    public async Task M53_a_chunks_text_is_found_in_the_chunk_row_named_by_its_table_and_column()
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A);
        var marker = Marker.Of("m53-chunk");
        await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "text " + marker));

        var found = (await w.FindText(w.A, marker)).Found;

        var chunk = Assert.Single(found, f => f.Place == "Chunk.Text");
        Assert.Equal(EntityKind.Chunk, chunk.Row?.Kind);
        Assert.Contains(found, f => f.Place == "Change.Payload");
        Assert.Contains((await w.FindTextInSeed(await w.ExportSeed(w.A), marker)).Found, f => f.Place == "Chunk.Text");
    }

    /// <summary>Two sites on the model alone.</summary>
    private static async Task<SpecWorld> ModelWorld(Func<WorldSpec, WorldSpec>? configure = null) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(
            configure is null ? WorldSpec.TwoSites : configure(WorldSpec.TwoSites), TestContext.Current.CancellationToken));
}
