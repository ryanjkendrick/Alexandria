using System.Collections;
using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_14;

// Rule X-7 (an expunge sets Expunged on the purge row; whenever that flag is set, whichever purge of
// the entity arrived first, every message with a prompt source that is the entity, or belongs to
// it, is redacted, whether it was there when the flag was set or arrives afterwards: its content
// and the quoted text of its citations removed, everything else kept, in its row and in the
// payload of its change, so that a site sent the change stores the redacted message; a redaction
// is a state each site derives, not a change of its own), with N-5 and X-5 (the only referring
// rows a purge changes are a citation's quoted text and a redacted message), X-1 (the purge row
// merged), X-4 (a project's expunge is an expunge of each page and document it holds) and X-2 (a
// message written or applied after the purge of its source's page is stored as X-5 and X-7
// require; every write is atomic with a purge).
// Cases and the package at which each first passes:
// - C-053 (N-5, D-1, X-5, X-7): P0-14. A message stored before the revision it drew on exists,
//   then the page (or the revision) expunged.
// - C-065 (X-7): P0-14. Its seed-export pin (phase 1B) is left to that phase.
// - C-093 (X-7, X-5): P0-15, since a citation needs a published generation. The earlier test on
//   C-093 (Spec/P0-9/DependencyTests.cs) is a clause of C-053 and is not repeated.
// - C-100 (X-4, X-7): P0-14.
// - C-091 (X-1, X-7): P0-16, which brings retention. Its blobs condemned are phase 1A.
// - C-105 (X-2, X-5, X-7): P0-16 (retention) and P0-15 (citations). Honest only with real
//   concurrency: on SQLite its races interleave at transaction boundaries; its phase 0
//   demonstration is the PostgreSQL run of P0-19. The assistant's own pipeline is phase 2.
// Rule tests of X-7 beyond the cases, attached to C-065 and passing at P0-14 (prompt sources only,
// so no generation is needed): exactly the messages whose source is the entity or belongs to it
// are redacted, for a page, a revision, an attachment and a document; a message that arrives after
// the expunge, at the peer in both HLC orders, at a restored site in both delivery orders, and in a
// seed, is stored redacted, and the payload a site is sent is already redacted; a message written
// locally after the expunge is stored redacted, not refused; and C-105's two expunge races without
// citations.
// Each message that must stay unredacted is in a conversation of its own: a message's prompt
// sources may include those of the earlier messages of its conversation (data model, Message).
// Markers sit in a message's content and a citation's quoted text, which are fields of rows and
// payloads, never in blob bytes.
public sealed class RedactionTests
{
    private const string Reason = "removed by an administrator";

    // ---- C-053 ---------------------------------------------------------------------------------

    // B runs a build that does not know a revision's creation. A adds revision r1 to page p and a
    // message m that drew on r1, in conversation c. At B, r1 waits as unknown, and m, whose only
    // dependency is its conversation (D-1), is applied with no row of r1 there and no placeholder
    // for it (N-5). Page q names p as its requested parent. A then expunges p (or r1 alone). At B
    // r1 becomes a stub and leaves the buffer (X-5); at both sites nothing failed for q's or m's
    // reference, and every row held before is unchanged but for the purged rows (gone, or for r1
    // alone its stub row, X-6) and m, now redacted (X-7).
    [CaseTheory("C-053", "N-5", "D-1", "X-5", "X-7")]
    [InlineData("page")]
    [InlineData("revision")]
    public async Task C053_a_message_stored_before_the_revision_it_drew_on_exists_is_applied_and_an_expunge_changes_the_rows_that_refer_to_it_only_by_the_redaction(string purged)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var marker = Marker.Of("C053-" + purged);
        var (project, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var child = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Child", "Text") { RequestedParent = page })).Value.Page;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        await w.Settle();
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.PageRevision, OperationKind.AddRevision));
        var r1 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r0, "Second text"));
        var message = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, marker)
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(r1.Value, page)]),
        });

        var stored = await w.Pull(w.B, w.A);
        stored.Got(r1.Last()).AssertBuffered(BufferReason.UnknownOperation, "r1 at B, whose build cannot read it");
        stored.Got(message.Last()).AssertDisposition(ChangeDisposition.Applied, "the message that drew on r1, at B, before r1's row exists");
        var waiting = await w.Registers(w.B);
        Assert.False(waiting.Revisions.ContainsKey(r1.Value.Id), "N-5, D-1: no row of r1, and no placeholder for it, exists at B.");
        Assert.Equal(
            new ValueList<PromptSource>([new PromptSource(r1.Value, page)]),
            waiting.Messages[message.Value.Id].PromptSources);
        var before = await w.Registers(w.A);
        var target = purged == "page" ? page : r1.Value;

        var expunge = await w.Act(new Expunge(w.A, w.Admin, ExpungeTarget.Of(target), Reason));
        expunge.AssertCommitted("the expunge of an entity that other rows refer to (N-5)");
        var applied = (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        applied.Got(expunge.Changes[0]).AssertDisposition(ChangeDisposition.Applied, $"the purge of {purged} at B");
        applied.FromBufferOf(r1.Last()).AssertDisposition(ChangeDisposition.NoOpPurged, "r1, leaving the buffer once it or its page is purged");
        (await w.Replication(w.B)).AssertBufferEmpty();
        await w.SetBuild(w.B, SiteBuild.Current);
        await w.Settle();

        var removed = purged == "page" ? new HashSet<EntityId> { page.Id, r0.Id, r1.Value.Id } : [];
        var expected = new Dictionary<EntityId, object> { [message.Value.Id] = Redacted(before.Messages[message.Value.Id]) };
        if (purged == "revision")
        {
            expected[r1.Value.Id] = before.Revisions[r1.Value.Id] with { IsStub = true, Content = null, Author = null, FileName = null };
        }

        foreach (var site in new[] { w.A, w.B })
        {
            var after = await w.Registers(site);
            Assert.True(after.PurgeSet.ContainsKey(target.Id), $"The {purged} is purged at {site}.");
            AssertOnlyTheseRowsChanged(before, after, removed, expected, site);
            Assert.Equal(before.Pages[child.Id], after.Pages[child.Id]);
            Assert.All(await w.Removals(site), removal => Assert.Equal(RemovalKind.Purge, removal.Cause));
            Assert.Equal(StoredForm.Redacted, (await w.StoredChange(site, message.Last()))?.Form);
            Assert.Equal(StoredForm.Stub, (await w.StoredChange(site, r1.Last()))?.Form);
        }

        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-065 ---------------------------------------------------------------------------------

    // m, at A, drew on page p's revision r; the control message, in a conversation of its own, drew
    // on another page. The expunge is issued at A or at B, so that one site redacts by its own
    // purge and the other by a purge it receives. At both: m keeps its row, redacted (no content,
    // everything else kept); its change keeps its identity, envelope and place in the log, and its
    // payload is the redacted form; the control message is untouched. A redaction writes no change:
    // each site's log gains exactly the expunge's changes.
    [CaseTheory("C-065", "X-7")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task C065_an_expunge_redacts_the_messages_that_drew_on_the_source_at_both_sites_in_their_rows_and_changes_and_writes_no_change_of_its_own(string expungingSite)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var marker = Marker.Of("C065-" + expungingSite);
        var (project, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var other = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Other", "Other text"))).Value;
        var message = await WriteMessageAssertCommitted(w, w.A, marker, new PromptSource(revision, page));
        var control = await WriteMessageAssertCommitted(w, w.A, "drew on another page", new PromptSource(other.Revision, other.Page));
        await w.Settle();
        var before = await w.Registers(w.A);
        var original = await AssertStoredEnvelope(w, w.A, message.Change);
        var logsBefore = new Dictionary<SiteRef, HashSet<ChangeId>>
        {
            [w.A] = ChangeIds(await w.Log(w.A)),
            [w.B] = ChangeIds(await w.Log(w.B)),
        };

        var expunge = await w.ActAssertCommitted(new Expunge(expungingSite == "A" ? w.A : w.B, w.Admin, ExpungeTarget.Of(page), Reason));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.True(registers.PurgeSet[page.Id].Expunged, $"Setup: the page is expunged at {site}.");
            Assert.Equal(Redacted(before.Messages[message.Message.Id]), registers.Messages[message.Message.Id]);
            Assert.Equal(before.Messages[control.Message.Id], registers.Messages[control.Message.Id]);
            AssertRedactedFormOf(await w.StoredChange(site, message.Change), original, site);
            Assert.Equal(StoredForm.Whole, (await w.StoredChange(site, control.Change))?.Form);
            Assert.True(
                logsBefore[site].Union(expunge.Changes.Select(c => c.Id)).ToHashSet().SetEquals(ChangeIds(await w.Log(site))),
                $"X-7: a redaction is a state each site derives, not a change of its own, so {site}'s log gains only the expunge's changes.");
        }

        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-065: rule tests of X-7 ----------------------------------------------------------------

    // Page p has revisions r0 and r1 and an attachment; document d has version v0; page o has its
    // revision. Five messages, each in a conversation of its own and written at A or B, drew on one
    // source each. Whatever is expunged, exactly the messages whose prompt source is that entity
    // or belongs to it are redacted, at both sites; the others keep their rows and changes whole.
    // An engine that redacted by page for a revision's expunge, or missed an attachment, fails.
    [CaseTheory("C-065", "X-7")]
    [InlineData("page")]
    [InlineData("revision")]
    [InlineData("attachment")]
    [InlineData("document")]
    public async Task C065_an_expunge_redacts_exactly_the_messages_whose_prompt_source_is_the_expunged_entity_or_belongs_to_it(string expunged)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (project, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var r1 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r0, "Second text"))).Value;
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "attached bytes"))).Value;
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Document", "file.pdf", "document bytes"))).Value;
        var other = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Other", "Other text"))).Value;
        await w.Settle();
        var sources = new (string Name, PromptSource Source, SiteRef Site)[]
        {
            ("r0", new PromptSource(r0, page), w.A),
            ("r1", new PromptSource(r1, page), w.B),
            ("attachment", new PromptSource(attachment, page), w.A),
            ("v0", new PromptSource(document.Version, document.Document), w.B),
            ("other", new PromptSource(other.Revision, other.Page), w.A),
        };
        var messages = new Dictionary<string, WrittenMessage>();
        foreach (var (name, source, site) in sources)
        {
            messages[name] = await WriteMessageAssertCommitted(w, site, Marker.Of($"C065-{expunged}-{name}"), source);
        }

        await w.Settle();
        var before = await w.Registers(w.A);
        var (target, redacted) = expunged switch
        {
            "page" => (page, new[] { "r0", "r1", "attachment" }),
            "revision" => (r1, new[] { "r1" }),
            "attachment" => (attachment, new[] { "attachment" }),
            _ => (document.Document, new[] { "v0" }),
        };

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(target), Reason));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            foreach (var (name, written) in messages)
            {
                var was = before.Messages[written.Message.Id];
                var form = (await w.StoredChange(site, written.Change))?.Form;
                if (redacted.Contains(name))
                {
                    Assert.Equal(Redacted(was), registers.Messages[written.Message.Id]);
                    Assert.True(form == StoredForm.Redacted, $"X-7: the change of the message that drew on {name} is redacted at {site}, but it is stored {form}.");
                }
                else
                {
                    Assert.Equal(was, registers.Messages[written.Message.Id]);
                    Assert.True(form == StoredForm.Whole, $"X-7: the message that drew on {name} drew on nothing of the expunged {expunged}, and its change is stored {form} at {site}.");
                }
            }
        }

        foreach (var name in redacted)
        {
            await w.AssertNoTextAnywhere(Marker.Of($"C065-{expunged}-{name}"));
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // During a partition A expunges page p and B writes message m, which drew on p's revision r.
    // Both HLC orders, one second apart: the flag decides, not the clock. At A m arrives after the
    // expunge and is stored redacted, in its row and its change; at B the expunge arrives after m
    // and redacts it. The two sites give the two delivery orders.
    [CaseTheory("C-065", "X-7")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C065_a_message_drawing_on_a_page_expunged_meanwhile_is_stored_redacted_where_it_arrives_after_the_expunge_and_redacted_where_it_arrived_before(
        bool messageHasTheHigherHlc)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var marker = Marker.Of($"C065-late-{messageHasTheHigherHlc}");
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        ChangeRef purge;
        WriteOutcome<EntityRef> message;
        var write = new AddMessage(w.B, w.Admin, conversation, MessageRole.Assistant, marker)
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(revision, page)]),
        };
        if (messageHasTheHigherHlc)
        {
            purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason))).Changes[0];
            await w.Elapse(TimeSpan.FromSeconds(1));
            message = await w.ActAssertCommitted(write);
        }
        else
        {
            message = await w.ActAssertCommitted(write);
            await w.Elapse(TimeSpan.FromSeconds(1));
            purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason))).Changes[0];
        }

        Assert.True(message.Last().Hlc > purge.Hlc == messageHasTheHigherHlc, "Setup: the HLCs are in the order the test names.");
        var written = (await w.Registers(w.B)).Messages[message.Value.Id];
        Assert.False(written.IsRedacted, "Setup: B wrote the message before the expunge reached it.");
        await w.Heal(w.A, w.B);

        (await w.Pull(w.A, w.B)).Got(message.Last()).AssertDisposition(ChangeDisposition.Applied, "B's message at A, after A's expunge");
        Assert.Equal(Redacted(written), (await w.Registers(w.A)).Messages[message.Value.Id]);
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.A, message.Last()))?.Form);
        await w.AssertNoText(w.A, marker);

        (await w.Pull(w.B, w.A)).Got(purge).AssertDisposition(ChangeDisposition.Applied, "A's expunge at B, after B's message");
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(Redacted(written), (await w.Registers(site)).Messages[message.Value.Id]);
            Assert.Equal(StoredForm.Redacted, (await w.StoredChange(site, message.Last()))?.Form);
        }

        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(w.A, w.B);
    }

    // m, at A, drew on page p and was settled; B then expunges p and both sites redact m, B's copy
    // of m's change included. A#2, restored from a backup taken before m, replays: m's change, as B
    // serves it, before the expunge or after it; or a site is seeded from B. Whichever arrives
    // first, A#2 stores m redacted, and never holds its content: before the expunge reaches it, the
    // payload it was sent is already the redacted form.
    [CaseTheory("C-065", "X-7")]
    [InlineData("message first")]
    [InlineData("purge first")]
    [InlineData("seed")]
    public async Task C065_a_restored_or_seeded_site_stores_a_message_redacted_whichever_of_it_and_the_expunge_arrives_first_and_is_never_sent_its_content(string arrival)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var marker = Marker.Of("C065-" + arrival.Replace(' ', '-'));
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var message = await WriteMessageAssertCommitted(w, w.A, marker, new PromptSource(revision, page));
        await w.Settle();
        var written = (await w.Registers(w.A)).Messages[message.Message.Id];
        var purge = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), Reason))).Changes[0];
        await w.Settle();
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.B, message.Change))?.Form);

        if (arrival == "seed")
        {
            var seed = await w.ExportSeed(w.B);
            await w.AssertNoTextInSeed(seed, marker);
            Assert.Equal(Redacted(written), (await w.SeedContents(seed)).Registers.Messages[message.Message.Id]);
            var seeded = await w.SeedFrom(seed, w.A);
            Assert.Equal(RestoreStep.Open, seeded.Step);
            Assert.Equal(Redacted(written), (await w.Registers(seeded.Instance)).Messages[message.Message.Id]);
            await w.AssertNoText(seeded.Instance, marker);
            await w.AssertFreshOk(seeded.Instance, w.B);
            return;
        }

        var a2 = await RestoreAssertStoppedBeforeReplay(w, backup);
        if (arrival == "message first")
        {
            (await w.PullThrough(a2, w.B, message.Change)).Got(message.Change).AssertDisposition(ChangeDisposition.Applied, "m at A#2, before the expunge");
            var early = await w.Registers(a2);
            Assert.True(early.Pages.ContainsKey(page.Id), "Setup: the expunge has not reached A#2, which holds p from its backup.");
            Assert.Equal(Redacted(written), early.Messages[message.Message.Id]);
            Assert.Equal(StoredForm.Redacted, (await w.StoredChange(a2, message.Change))?.Form);
            await w.AssertNoText(a2, marker);
            (await w.PullThrough(a2, w.B, purge)).Got(purge).AssertDisposition(ChangeDisposition.Applied, "B's expunge at A#2");
        }
        else
        {
            (await w.PullThrough(a2, w.B, purge)).Got(purge).AssertDisposition(ChangeDisposition.Applied, "B's expunge at A#2");
            (await w.PullThrough(a2, w.B, message.Change)).Got(message.Change).AssertDisposition(ChangeDisposition.Applied, "m at A#2, after the expunge");
        }

        Assert.Equal(Redacted(written), (await w.Registers(a2)).Messages[message.Message.Id]);
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(a2, message.Change))?.Form);
        await w.AssertNoText(a2, marker);
        await w.CompleteAssertOpen(a2, w.B);
        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(a2, w.B);
    }

    // A expunges p, then writes a message that drew on p's revision. The write is not refused: the
    // page is a purge reference of the message, not in its scope, and the message is stored
    // redacted, in its row and its change, at A and at B, which is sent the redacted form (X-2,
    // X-7). Its content is never stored.
    [CaseFact("C-065", "X-7")]
    public async Task C065_a_message_written_after_the_expunge_of_a_page_it_drew_on_is_stored_redacted_in_its_row_and_its_change()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var marker = Marker.Of("C065-local");
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        await w.Settle();
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason));

        var message = await w.Act(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, marker)
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(revision, page)]),
        });
        message.AssertCommitted("a message drawing on an expunged page: the page is a purge reference, stored redacted, not refused (X-2)");
        var atA = (await w.Registers(w.A)).Messages[message.Value.Id];
        Assert.True(atA.IsRedacted, "X-7: the message is stored redacted.");
        Assert.Null(atA.Content);
        Assert.Equal(conversation, atA.Conversation);
        Assert.Equal(MessageRole.Assistant, atA.Role);
        Assert.Equal(new ValueList<PromptSource>([new PromptSource(revision, page)]), atA.PromptSources);
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.A, message.Last()))?.Form);
        await w.AssertNoText(w.A, marker);

        (await w.Pull(w.B, w.A)).Got(message.Last()).AssertDisposition(ChangeDisposition.Applied, "A's redacted message at B");
        Assert.Equal(atA, (await w.Registers(w.B)).Messages[message.Value.Id]);
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.B, message.Last()))?.Form);
        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(w.A, w.B);
    }

    // C-105's two expunge races, with prompt sources in place of citations so that they need no
    // generation: an answer written at A against A's application of B's expunge of the page it drew
    // on, and B's message applied at A against A's own expunge of that page. No unredacted message
    // and no content survives at either site, whichever commits first.
    [CaseTheory("C-065", "X-7")]
    [InlineData("answer")]
    [InlineData("replicated")]
    public Task C065_a_message_raced_against_the_expunge_of_a_page_it_drew_on_is_redacted_at_both_sites_whichever_commits_first(string kind) =>
        kind == "answer"
            ? AssertAnAnswerRacedAgainstThePurgeOfItsSourceIsNeverLeftWhole(cite: false, retention: false)
            : AssertAReplicatedMessageRacedAgainstThePurgeOfItsSourceIsNeverLeftWhole(cite: false, retention: false);

    // ---- C-093 ---------------------------------------------------------------------------------

    // A backup of A is taken; during a partition A expunges page p and B writes message m, which
    // cites p's revision r (so r is a prompt source of m too). At A, m arrives after the expunge,
    // and at B the expunge after m; A#2, restored from the backup, replays A's expunge and then m.
    // Everywhere m is stored redacted, its citation with no quoted text, and its change in the
    // redacted form. Needs a generation for the citation: first passes at P0-15.
    [CaseFact("C-093", "X-7", "X-5")]
    public async Task C093_a_message_citing_an_expunged_source_that_arrives_after_the_expunge_at_the_peer_and_at_a_restored_site_is_stored_redacted_with_no_quoted_text()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var content = Marker.Of("C093-content");
        var quote = Marker.Of("C093-quote");
        var configuration = await CreateActiveConfigurationAssertCommitted(w);
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var generation = (await w.ActAssertCommitted(new PublishGeneration(
            w.A, w.Jobs, revision, page, 1, 1, configuration, new ValueList<string>(["first chunk"])))).Value.Generation;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);

        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason))).Changes[0];
        var message = await w.ActAssertCommitted(new AddMessage(w.B, w.Admin, conversation, MessageRole.Assistant, content)
        {
            Citations = new ValueList<CitationSpec>([new CitationSpec(revision, page, generation, 0, quote)]),
        });
        var written = (await w.Registers(w.B)).Messages[message.Value.Id];
        Assert.Contains(new PromptSource(revision, page), written.PromptSources);
        await w.Heal(w.A, w.B);

        (await w.Pull(w.A, w.B)).Got(message.Last()).AssertDisposition(ChangeDisposition.Applied, "B's message at A, after the expunge");
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var stored = (await w.Registers(site)).Messages[message.Value.Id];
            Assert.Equal(Redacted(written), stored);
            Assert.All(stored.Citations, c => Assert.Equal(string.Empty, c.QuotedText));
            Assert.Equal(StoredForm.Redacted, (await w.StoredChange(site, message.Last()))?.Form);
        }

        await w.AssertNoTextAnywhere(content);
        await w.AssertNoTextAnywhere(quote);

        var a2 = await RestoreAssertStoppedBeforeReplay(w, backup);
        var replay = await w.PullInOrder(a2, w.B, purge, message.Last());
        replay.Got(purge).AssertDisposition(ChangeDisposition.Applied, "A's expunge at A#2, from B's copy of A's old stream");
        replay.Got(message.Last()).AssertDisposition(ChangeDisposition.Applied, "B's message at A#2, after the expunge");
        Assert.Equal(Redacted(written), (await w.Registers(a2)).Messages[message.Value.Id]);
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(a2, message.Last()))?.Form);
        await w.CompleteAssertOpen(a2, w.B);
        await w.AssertNoTextAnywhere(content);
        await w.AssertNoTextAnywhere(quote);
        await w.AssertFreshOk(a2, w.B);
    }

    // ---- C-100 ---------------------------------------------------------------------------------

    // Project P holds pages p1 and p2 and document d; project P2 holds page q. One message drew on
    // each of p1, p2, d and q, each in a conversation of its own. During a partition B moves p2 into
    // P2 and A expunges P: its result lists the purges of p1, p2 and d, in the order of their
    // changes, then P's, last. The purge of each is an expunge at both sites, p2's though B moved
    // it out (at A B's move is a no-op), and the messages that drew on p1, p2 and d are redacted at
    // both; the message that drew on q, and q itself, are untouched, and nothing is orphaned.
    [CaseFact("C-100", "X-4", "X-7")]
    public async Task C100_a_project_expunged_purges_each_of_its_pages_as_an_expunge_redacts_the_messages_that_drew_on_them_at_both_sites_and_purges_a_page_moved_out_meanwhile()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (project, p1, r1) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var p2 = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Second", "Second text"))).Value;
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Document", "file.pdf", "document bytes"))).Value;
        var (destination, q, rq) = await w.CreateProjectWithPageAssertCommitted(w.A, key: "dest");
        await w.Settle();
        var sources = new (string Name, PromptSource Source, SiteRef Site)[]
        {
            ("p1", new PromptSource(r1, p1), w.A),
            ("p2", new PromptSource(p2.Revision, p2.Page), w.B),
            ("d", new PromptSource(document.Version, document.Document), w.A),
            ("q", new PromptSource(rq, q), w.B),
        };
        var messages = new Dictionary<string, WrittenMessage>();
        foreach (var (name, source, site) in sources)
        {
            messages[name] = await WriteMessageAssertCommitted(w, site, Marker.Of("C100-" + name), source);
        }

        await w.Settle();
        var before = await w.Registers(w.A);
        await w.Cut(w.A, w.B);

        var move = (await w.ActAssertCommitted(new Move(w.B, w.Admin, p2.Page, destination))).Last();
        var expunge = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(project), Reason));
        var named = expunge.Value.Purged;
        Assert.Equal(project, named[^1]);
        Assert.Equal(new ValueSet<EntityRef>([p1, p2.Page, document.Document, project]), new ValueSet<EntityRef>(named));
        Assert.Equal(named.Count, named.Distinct().Count());
        var purges = new List<EntityRef>();
        foreach (var change in expunge.Changes)
        {
            var envelope = await AssertStoredEnvelope(w, w.A, change);
            if (envelope.Operation == OperationKind.Purge)
            {
                purges.Add(envelope.Entity);
            }
        }

        Assert.Equal(named, new ValueList<EntityRef>(purges));
        await w.Heal(w.A, w.B);
        await w.Settle();

        (await w.Disposition(w.A, move)).AssertDisposition(ChangeDisposition.NoOpPurged, "B's move of p2 out of P, at A");
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            foreach (var entity in named)
            {
                var row = registers.PurgeSet[entity.Id];
                Assert.Equal(PurgeReason.Expunge, row.Reason);
                Assert.True(row.Expunged, $"X-4, X-7: the purge of {entity.Kind} is an expunge, as the project's is, at {site}.");
                Assert.Equal(Reason, row.Expunge!.Reason);
                Assert.Equal(w.Admin.Id, row.Expunge.ActorId);
            }

            Assert.False(registers.Pages.ContainsKey(p2.Page.Id), $"X-4: the page moved out of P was named and is purged at {site}.");
            Assert.True(registers.Pages.ContainsKey(q.Id), $"X-4: a page of another project stays at {site}.");
            Assert.True(registers.Projects.ContainsKey(destination.Id), $"X-4: the other project stays at {site}.");
            foreach (var (name, written) in messages)
            {
                var was = before.Messages[written.Message.Id];
                var form = (await w.StoredChange(site, written.Change))?.Form;
                if (name == "q")
                {
                    Assert.Equal(was, registers.Messages[written.Message.Id]);
                    Assert.Equal(StoredForm.Whole, form);
                }
                else
                {
                    Assert.Equal(Redacted(was), registers.Messages[written.Message.Id]);
                    Assert.True(form == StoredForm.Redacted, $"X-7: the change of the message that drew on {name} is redacted at {site}, but it is stored {form}.");
                }
            }

            Assert.Empty((await w.Report(site)).Orphaned);
        }

        foreach (var name in new[] { "p1", "p2", "d" })
        {
            await w.AssertNoTextAnywhere(Marker.Of("C100-" + name));
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-091 ---------------------------------------------------------------------------------

    // m, at A, drew on page p; A deletes p; 91 days pass on every clock and the sites settle, so A's
    // retention may purge p. A's retention and B's expunge of p are issued without an exchange
    // between them, one second apart, in both HLC orders. Before the expunge reaches A, A's
    // retention purge leaves m whole: retention is no expunge and m cites nothing. After the
    // settle both sites hold one purge row: the lower purge's HLC, reason, actor and coordinates,
    // Expunged with B's expunge, and m is redacted at both, the expunge's effects following its
    // flag whichever purge came first. Needs retention: first passes at P0-16. The blobs condemned
    // are phase 1A.
    [CaseTheory("C-091", "X-1", "X-7")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C091_retention_at_one_site_and_an_expunge_at_the_other_end_with_one_purge_row_at_both_and_the_same_messages_redacted(bool retentionHasTheLowerHlc)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var marker = Marker.Of($"C091-{retentionHasTheLowerHlc}");
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var message = await WriteMessageAssertCommitted(w, w.A, marker, new PromptSource(revision, page));
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        var written = (await w.Registers(w.A)).Messages[message.Message.Id];
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Settle();

        ChangeRef retention;
        ChangeRef expunge;
        if (retentionHasTheLowerHlc)
        {
            Assert.Contains(page, (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
            retention = await PurgeChangeOf(w, w.A, page);
            Assert.Equal(written, (await w.Registers(w.A)).Messages[message.Message.Id]);
            Assert.Equal(StoredForm.Whole, (await w.StoredChange(w.A, message.Change))?.Form);
            await w.Elapse(TimeSpan.FromSeconds(1));
            expunge = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), Reason))).Changes[0];
        }
        else
        {
            expunge = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), Reason))).Changes[0];
            await w.Elapse(TimeSpan.FromSeconds(1));
            Assert.Contains(page, (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
            retention = await PurgeChangeOf(w, w.A, page);
        }

        Assert.True(retention.Hlc < expunge.Hlc == retentionHasTheLowerHlc, "Setup: the HLCs are in the order the test names.");
        await w.Settle();

        (await w.Disposition(w.A, expunge)).AssertDisposition(ChangeDisposition.Merged, "B's expunge at A");
        (await w.Disposition(w.B, retention)).AssertDisposition(ChangeDisposition.Merged, "A's retention purge at B");
        var lower = retentionHasTheLowerHlc ? retention : expunge;
        var expected = new PurgeRecord(
            page,
            retentionHasTheLowerHlc ? PurgeReason.Retention : PurgeReason.Expunge,
            lower.Hlc,
            retentionHasTheLowerHlc ? w.Jobs.Id : w.Admin.Id,
            lower.Coordinates,
            expunge: new ExpungeDetails(Reason, w.Admin.Id, expunge.Hlc));
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(expected, (await w.Registers(site)).PurgeSet[page.Id]);
            Assert.Equal(Redacted(written), (await w.Registers(site)).Messages[message.Message.Id]);
            Assert.Equal(StoredForm.Redacted, (await w.StoredChange(site, message.Change))?.Form);
        }

        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-105 ---------------------------------------------------------------------------------

    // The four races of the case, each repeated: an answer stored locally at A, or B's message
    // applied at A, against an expunge or a retention purge of the page it cites. After an expunge
    // no message keeps its content or quoted text; after a retention purge none keeps its quoted
    // text; in rows and change payloads, at both sites. Needs citations (P0-15) and retention:
    // first passes at P0-16.
    [CaseTheory("C-105", "X-2", "X-5", "X-7")]
    [InlineData("answer", "expunge")]
    [InlineData("answer", "retention")]
    [InlineData("replicated", "expunge")]
    [InlineData("replicated", "retention")]
    public Task C105_a_message_raced_against_an_expunge_or_a_retention_purge_of_a_page_it_cites_leaves_no_unredacted_message_or_quoted_text_at_either_site(
        string kind, string purge) =>
        kind == "answer"
            ? AssertAnAnswerRacedAgainstThePurgeOfItsSourceIsNeverLeftWhole(cite: true, retention: purge == "retention")
            : AssertAReplicatedMessageRacedAgainstThePurgeOfItsSourceIsNeverLeftWhole(cite: true, retention: purge == "retention");

    // ---- The races of C-105 --------------------------------------------------------------------

    // B's clock is 30 s ahead of A's (accepted at once, within the 60 s bound), so B's writes carry
    // HLCs 30 s ahead of A's wall clock, and A's HLC moves past them only when A applies one. Each
    // repetition starts with 31 s on every clock (91 days, for retention), so A's own HLC is back
    // at its wall clock. So an answer A writes before applying B's purge has the lower HLC, and one
    // written after it the higher (T-2, T-3); likewise a purge A issues before applying B's message,
    // and after it. That is how a repetition says which committed first.
    //
    // Each repetition: a fresh page p (with a generation of its revision r, when the message cites)
    // and conversation c at A, settled; for retention p is deleted at B, settled, aged 91 days and
    // settled again. Then B purges p (an expunge, or its retention job), and A's answer drawing on r
    // races A's pull of that purge.
    private static async Task AssertAnAnswerRacedAgainstThePurgeOfItsSourceIsNeverLeftWhole(bool cite, bool retention)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, configuration) = await PrepareRaceWorldAssertCommitted(w, cite);
        var repetitions = new Dictionary<int, (RaceSource Source, ChangeRef Purge)>();
        var answers = new Dictionary<int, (EntityRef Message, ChangeRef Change)>();
        var answerFirst = 0;
        var purgeFirst = 0;

        var report = await w.Race<WriteOutcome<EntityRef>, DeliveryReport>(
            "an answer written at A against A's application of B's purge of the page it draws on",
            async (world, repetition) =>
            {
                var source = await PrepareRaceSourceAssertCommitted(world, project, configuration, repetition, retention ? world.B : null);
                ChangeRef purge;
                if (retention)
                {
                    Assert.Contains(source.Page, (await world.RunJob(world.B, SiteJob.Retention)).PurgesIssued);
                    purge = await PurgeChangeOf(world, world.B, source.Page);
                }
                else
                {
                    purge = (await world.ActAssertCommitted(new Expunge(world.B, world.Admin, ExpungeTarget.Of(source.Page), "raced"))).Changes[0];
                }

                repetitions[repetition] = (source, purge);
                return new RacePair<WriteOutcome<EntityRef>, DeliveryReport>(
                    source.Message(world.A, world.Admin),
                    new Pull(world.A, world.B, new PullSelection.Through(purge)));
            },
            async (world, run) =>
            {
                var (source, purge) = repetitions[run.Repetition];
                run.Second.AssertExchange(ExchangeResult.Completed).Got(purge).AssertDisposition(ChangeDisposition.Applied, $"B's purge at A (schedule {run.Schedule})");
                var message = run.First.AssertCommitted("the answer: its source's page is a purge reference, so it is stored, not refused (X-2)");
                if (run.First.Last().Hlc < purge.Hlc)
                {
                    answerFirst++;
                }
                else
                {
                    purgeFirst++;
                }

                answers[run.Repetition] = (message, run.First.Last());
                await AssertStoredAsThePurgeRequiresAt(world, world.A, message, run.First.Last(), source, retention, cite);
            });

        Assert.Equal(100, report.Runs.Count);

        // On the in-memory engine the scheduler draws the order from the race's fixed seed, so both
        // outcomes are certain to occur; on PostgreSQL the database decides the order, and package
        // P0-19 decides whether this assertion applies there.
        Assert.True(answerFirst > 0 && purgeFirst > 0, $"The race exercised one order only ({answerFirst} answers written before the purge was applied, {purgeFirst} after).");
        await w.Settle();
        foreach (var (repetition, (message, change)) in answers)
        {
            var source = repetitions[repetition].Source;
            foreach (var site in new[] { w.A, w.B })
            {
                await AssertStoredAsThePurgeRequiresAt(w, site, message, change, source, retention, cite);
            }

            await AssertNoMarkerOfThePurgeAnywhere(w, source, retention, cite);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // As above, but p is deleted at A for retention, B writes the message drawing on r after the
    // repetition's setup, and A's pull of it races A's own purge of p: an expunge, or A's retention
    // job. A retention job that runs while the pull is under way may find B not current and purge
    // nothing (X-3); such a page is purged by a later run, and the end state is asserted after a
    // last run and a settle.
    private static async Task AssertAReplicatedMessageRacedAgainstThePurgeOfItsSourceIsNeverLeftWhole(bool cite, bool retention)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, configuration) = await PrepareRaceWorldAssertCommitted(w, cite);
        var written = new Dictionary<int, (RaceSource Source, EntityRef Message, ChangeRef Change)>();
        var counts = new int[3];

        if (retention)
        {
            await RaceAReplicatedMessage<JobReport>(
                w, project, configuration, retention, written, counts,
                (world, page) => new RunJob(world.A, SiteJob.Retention),
                async (world, job, page) => job.PurgesIssued.Contains(page) ? await PurgeChangeOf(world, world.A, page) : null);
        }
        else
        {
            await RaceAReplicatedMessage<WriteOutcome<ExpungeResult>>(
                w, project, configuration, retention, written, counts,
                (world, page) => new Expunge(world.A, world.Admin, ExpungeTarget.Of(page), "raced"),
                (world, outcome, page) =>
                {
                    Assert.Contains(page, outcome.AssertCommitted("the expunge").Purged);
                    return Task.FromResult<ChangeRef?>(outcome.Changes[0]);
                });
        }

        var (purgeFirst, messageFirst, notPurged) = (counts[0], counts[1], counts[2]);

        // On the in-memory engine the scheduler draws the order from the race's fixed seed, so both
        // outcomes are certain to occur; on PostgreSQL the database decides the order, and package
        // P0-19 decides whether this assertion applies there.
        Assert.True(
            purgeFirst > 0 && messageFirst > 0,
            $"The race exercised one order only ({purgeFirst} purges committed before B's message was applied, {messageFirst} after, {notPurged} retention runs that purged nothing).");
        await w.Settle();
        if (retention)
        {
            await w.RunJob(w.A, SiteJob.Retention);
            await w.Settle();
        }

        foreach (var (source, message, change) in written.Values)
        {
            foreach (var site in new[] { w.A, w.B })
            {
                Assert.True((await w.Registers(site)).PurgeSet.ContainsKey(source.Page.Id), $"Setup: the page is purged at {site}.");
                await AssertStoredAsThePurgeRequiresAt(w, site, message, change, source, retention, cite);
            }

            await AssertNoMarkerOfThePurgeAnywhere(w, source, retention, cite);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    private static async Task RaceAReplicatedMessage<TPurge>(
        SpecWorld w,
        EntityRef project,
        EntityRef? configuration,
        bool retention,
        Dictionary<int, (RaceSource Source, EntityRef Message, ChangeRef Change)> written,
        int[] counts,
        Func<SpecWorld, EntityRef, SimulationAction<TPurge>> purge,
        Func<SpecWorld, TPurge, EntityRef, Task<ChangeRef?>> purgeChange)
    {
        var report = await w.Race<DeliveryReport, TPurge>(
            "A applying B's message against A's purge of the page it draws on",
            async (world, repetition) =>
            {
                var source = await PrepareRaceSourceAssertCommitted(world, project, configuration, repetition, retention ? world.A : null);
                var message = await world.ActAssertCommitted(source.Message(world.B, world.Admin));
                written[repetition] = (source, message.Value, message.Last());
                return new RacePair<DeliveryReport, TPurge>(
                    new Pull(world.A, world.B, new PullSelection.Through(message.Last())),
                    purge(world, source.Page));
            },
            async (world, run) =>
            {
                var (source, message, change) = written[run.Repetition];
                run.First.AssertExchange(ExchangeResult.Completed).Got(change).AssertDisposition(ChangeDisposition.Applied, $"B's message at A (schedule {run.Schedule})");
                if (await purgeChange(world, run.Second, source.Page) is not { } purged)
                {
                    counts[2]++;
                    return;
                }

                counts[purged.Hlc < change.Hlc ? 0 : 1]++;
                await AssertStoredAsThePurgeRequiresAt(world, world.A, message, change, source, retention, configuration is not null);
            });

        Assert.Equal(100, report.Runs.Count);
    }

    /// <summary>A project at A, and, for citations, the active chunking configuration; settled, then B's clock set 30 s ahead.</summary>
    private static async Task<(EntityRef Project, EntityRef? Configuration)> PrepareRaceWorldAssertCommitted(SpecWorld w, bool cite)
    {
        await w.Settle();
        EntityRef? configuration = cite ? await CreateActiveConfigurationAssertCommitted(w) : null;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        await w.Skew(w.B, TimeSpan.FromSeconds(30));
        return (project, configuration);
    }

    /// <summary>
    /// A repetition's page, revision, generation (for citations) and conversation, made at A and
    /// settled. For a retention purge, the page is then deleted at <paramref name="retainingSite"/>,
    /// the site whose retention job will purge it, so that its peer's acknowledgement of the delete
    /// is plain (X-3); settled, aged 91 days on every clock and settled again, so the peer is current.
    /// </summary>
    private static async Task<RaceSource> PrepareRaceSourceAssertCommitted(
        SpecWorld world, EntityRef project, EntityRef? configuration, int repetition, SiteRef? retainingSite)
    {
        await world.Elapse(TimeSpan.FromSeconds(31));
        var created = (await world.ActAssertCommitted(new CreatePage(world.A, world.Admin, project, $"Page {repetition}", "Text"))).Value;
        EntityRef? generation = configuration is { } chunking
            ? (await world.ActAssertCommitted(new PublishGeneration(
                world.A, world.Jobs, created.Revision, created.Page, 1, 1, chunking, new ValueList<string>(["first chunk"])))).Value.Generation
            : null;
        var conversation = (await world.ActAssertCommitted(new CreateConversation(world.A, world.Admin, ConversationKind.Documents))).Value;
        await world.Settle();
        if (retainingSite is { } site)
        {
            await world.ActAssertCommitted(new Delete(site, world.Admin, created.Page));
            await world.Settle();
            await world.Elapse(TimeSpan.FromDays(91));
            await world.Settle();
        }

        var label = $"C105-{(retainingSite is null ? "expunge" : "retention")}-{repetition}";
        return new RaceSource(created.Page, created.Revision, conversation, generation, Marker.Of(label + "-content"), Marker.Of(label + "-quote"));
    }

    /// <summary>
    /// The message is stored as the purge of its source's page requires, in its row and its change:
    /// after an expunge redacted (no content, no quoted text); after a retention purge with its
    /// quoted text blank and its content kept. Its prompt source is kept either way.
    /// </summary>
    private static async Task AssertStoredAsThePurgeRequiresAt(
        SpecWorld w, SiteRef site, EntityRef message, ChangeRef change, RaceSource source, bool retention, bool cite)
    {
        var row = (await w.Registers(site)).Messages[message.Id];
        var form = (await w.StoredChange(site, change))?.Form;
        Assert.Contains(new PromptSource(source.Revision, source.Page), row.PromptSources);
        Assert.All(row.Citations, c => Assert.Equal(string.Empty, c.QuotedText));
        Assert.Equal(cite ? 1 : 0, row.Citations.Count);
        if (retention)
        {
            Assert.False(row.IsRedacted, $"X-5: a retention purge is no expunge and redacts nothing, at {site}.");
            Assert.Equal(source.Content, row.Content);
            Assert.True(form == StoredForm.QuotedTextBlanked, $"X-5: the message's change has its quoted text blank at {site}, but it is stored {form}.");
        }
        else
        {
            Assert.True(row.IsRedacted, $"X-7: the message that drew on the expunged page is redacted at {site}.");
            Assert.Null(row.Content);
            Assert.True(form == StoredForm.Redacted, $"X-7: the message's change is in the redacted form at {site}, but it is stored {form}.");
            await w.AssertNoText(site, source.Content);
        }

        if (cite)
        {
            await w.AssertNoText(site, source.Quote);
        }
    }

    private static async Task AssertNoMarkerOfThePurgeAnywhere(SpecWorld w, RaceSource source, bool retention, bool cite)
    {
        if (!retention)
        {
            await w.AssertNoTextAnywhere(source.Content);
        }

        if (cite)
        {
            await w.AssertNoTextAnywhere(source.Quote);
        }
    }

    // ---- Helpers -------------------------------------------------------------------------------

    /// <summary>A page and revision to draw on, a conversation, and the marker strings of a race's message.</summary>
    private sealed record RaceSource(EntityRef Page, EntityRef Revision, EntityRef Conversation, EntityRef? Generation, string Content, string Quote)
    {
        /// <summary>An assistant message citing the revision, or, without a generation, drawing on it.</summary>
        public AddMessage Message(SiteRef site, EntityRef actor) => Generation is { } generation
            ? new AddMessage(site, actor, Conversation, MessageRole.Assistant, Content)
            {
                Citations = new ValueList<CitationSpec>([new CitationSpec(Revision, Page, generation, 0, Quote)]),
            }
            : new AddMessage(site, actor, Conversation, MessageRole.Assistant, Content)
            {
                PromptSources = new ValueList<PromptSource>([new PromptSource(Revision, Page)]),
            };
    }

    /// <summary>A message and the change that wrote it.</summary>
    private sealed record WrittenMessage(EntityRef Message, ChangeRef Change);

    /// <summary>Writes, at a site, a conversation of its own holding one assistant message drawing on one source.</summary>
    private static async Task<WrittenMessage> WriteMessageAssertCommitted(SpecWorld w, SiteRef site, string content, PromptSource source)
    {
        var conversation = (await w.ActAssertCommitted(new CreateConversation(site, w.Admin, ConversationKind.Documents))).Value;
        var message = await w.ActAssertCommitted(new AddMessage(site, w.Admin, conversation, MessageRole.Assistant, content)
        {
            PromptSources = new ValueList<PromptSource>([source]),
        });
        return new WrittenMessage(message.Value, message.Last());
    }

    private static async Task<EntityRef> CreateActiveConfigurationAssertCommitted(SpecWorld w)
    {
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)))).Value;
        await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, SettingKeys.ActiveChunkingConfigurationId, configuration.Id.ToString()));
        return configuration;
    }

    /// <summary>The purge of an entity that an instance itself issued, read from its log.</summary>
    private static async Task<ChangeRef> PurgeChangeOf(SpecWorld w, SiteRef site, EntityRef entity)
    {
        var origin = (await w.Replication(site)).Site;
        return (await w.Log(site)).Changes.Single(c =>
            c.Envelope.Operation == OperationKind.Purge && c.Envelope.EntityId == entity.Id && c.Envelope.Coordinates.Origin == origin).Ref;
    }

    private static MessageView Redacted(MessageView message) =>
        message with
        {
            IsRedacted = true,
            Content = null,
            Citations = new ValueList<CitationView>(message.Citations.Select(c => c with { QuotedText = string.Empty })),
        };

    private static HashSet<ChangeId> ChangeIds(ChangeLogState log) => [.. log.Changes.Select(c => c.Ref.Id)];

    private static async Task<ChangeEnvelope> AssertStoredEnvelope(SpecWorld w, SiteRef site, ChangeRef change)
    {
        var stored = await w.StoredChange(site, change);
        Assert.True(stored is not null, $"Setup: {site} stores the change at {change.Coordinates}.");
        return stored!.Envelope;
    }

    /// <summary>
    /// X-7: the message's change keeps its row in the log, its identity and its envelope, and only
    /// its payload is replaced, by the redacted form; it is not a stub.
    /// </summary>
    private static void AssertRedactedFormOf(StoredChange? stored, ChangeEnvelope original, SiteRef where)
    {
        Assert.True(stored is not null, $"X-7: the message's change keeps its row in the log at {where}.");
        Assert.True(stored!.Form == StoredForm.Redacted, $"X-7: the message's change is in the redacted form at {where}, but it is stored {stored.Form}.");
        var e = stored.Envelope;
        Assert.False(e.IsStub, $"X-7: a redacted change is not a stub, at {where}.");
        Assert.Equal(
            (original.Id, original.Coordinates, original.Hlc, original.CreatedAt, original.EntityType, original.EntityId, original.Operation, original.ActorId),
            (e.Id, e.Coordinates, e.Hlc, e.CreatedAt, e.EntityType, e.EntityId, e.Operation, e.ActorId));
        Assert.Equal(original.PurgeScope, e.PurgeScope);
        Assert.Equal(original.Dependencies, e.Dependencies);
        Assert.Equal(original.BlobHashes, e.BlobHashes);
        Assert.NotNull(e.Payload);
    }

    /// <summary>
    /// N-5, X-5, X-7: every row of <paramref name="before"/> is in <paramref name="after"/> unchanged,
    /// except the purged rows, which are absent, and the rows given in <paramref name="expected"/>
    /// (a redacted message, a revision's stub row), which equal their expected value. Rows added
    /// since (the purge row, the expunge's audit event) are not judged.
    /// </summary>
    private static void AssertOnlyTheseRowsChanged(
        RegisterState before,
        RegisterState after,
        IReadOnlySet<EntityId> removed,
        IReadOnlyDictionary<EntityId, object> expected,
        SiteRef where)
    {
        foreach (var property in typeof(RegisterState).GetProperties())
        {
            var was = Entries(property.GetValue(before)!);
            var now = Entries(property.GetValue(after)!);
            foreach (var (key, value) in was)
            {
                var place = $"{property.Name}[{key}] at {where}";
                if (key is EntityId id && removed.Contains(id))
                {
                    Assert.False(now.ContainsKey(key), $"X-5: {place} is a row of the purged entity and is removed.");
                    continue;
                }

                Assert.True(now.TryGetValue(key, out var current), $"N-5: {place} is not the purged entity's own row and is kept, but it is gone.");
                var expectation = key is EntityId changedId && expected.TryGetValue(changedId, out var replacement) ? replacement : value;
                var differences = SnapshotDiff.Differences(expectation, current);
                Assert.True(
                    differences.Count == 0,
                    $"N-5: the only changes a purge makes to a row it does not remove are a citation's quoted text, a redaction and a revision's stub, but {place} differs at: " +
                    string.Join("; ", differences));
            }
        }
    }

    private static Dictionary<object, object?> Entries(object map)
    {
        var entries = new Dictionary<object, object?>();
        foreach (var entry in (IEnumerable)map)
        {
            var type = entry!.GetType();
            entries[type.GetProperty("Key")!.GetValue(entry)!] = type.GetProperty("Value")!.GetValue(entry);
        }

        return entries;
    }

    private static async Task<SiteRef> RestoreAssertStoppedBeforeReplay(SpecWorld w, BackupRef backup)
    {
        var report = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, report.Step);
        return report.Instance;
    }
}
