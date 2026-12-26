using Alexandria.Core;
using Alexandria.Core.Clocks;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Changes;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using StoredKind = Alexandria.Core.Storage.ConversationKind;
using StoredOutcome = Alexandria.Core.Storage.MessageOutcome;
using StoredRole = Alexandria.Core.Storage.MessageRole;

namespace Alexandria.Replication.Tests.Product;

// The redaction of X-7 where the specification tests cannot reach: a purge row that gains its
// expunged flag by a merge, after a purge that was no expunge (retention issues none before P0-16,
// so that purge is received here from a peer that no simulation writes); a change received in the
// redacted form, whatever else it carries, and a message with no content that claims no redaction;
// a seeded site that replays the creation of a message it holds whole and is sent it redacted; a
// message buffered for its conversation when the expunge of its source is applied; and a message
// waiting as a change its site's build cannot read when its cited source is purged, whose form is
// derived when it is judged again, once the build reads it (D-9).
public sealed class RedactionTests
{
    private static readonly SiteId Peer = new(Guid.Parse("0b000000-0000-0000-0000-0000000000eb"));
    private static readonly IncarnationId PeerIncarnation = new(Guid.Parse("1b000000-0000-0000-0000-0000000000eb"));
    private static readonly SiteId OtherPeer = new(Guid.Parse("0c000000-0000-0000-0000-0000000000ec"));
    private static readonly IncarnationId OtherIncarnation = new(Guid.Parse("1c000000-0000-0000-0000-0000000000ec"));

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // ---- The flag merged late (X-1, X-7) ------------------------------------------------------

    // A holds page p, and message m that drew on p's revision and quotes it; a control message drew
    // on another page. A peer's retention purge of p arrives: m keeps its content, and its citation
    // loses its quoted text (X-5). Then p is expunged, at A or by the peer: the purge row merges, the
    // retention purge's HLC and reason kept, and gains the expunged flag; m is now redacted, in its
    // row and its change, and its content is stored nowhere. A rule that redacted only where the
    // expunge was the first purge of p to arrive would leave m whole.
    [Theory]
    [InlineData("local")]
    [InlineData("received")]
    public async Task A_purge_row_that_gains_the_expunged_flag_by_a_merge_redacts_the_messages_the_earlier_purge_left_whole(string expunge)
    {
        await using var a = await DirectSite.Create();
        var admin = (await a.Site.Initialise(Cancel)).Administrator;
        var content = Marker.Of("merged-content-" + expunge);
        var project = (await a.Site.CreateProject(admin, "ops", "Ops", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(admin, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var (other, otherRevision) = (await a.Site.CreatePage(admin, project.Id, "Other", "Text", null, null, Cancel)).AssertCommitted();
        var message = await AddMessage(a, admin, content, new PromptSourceRecord(revision, page), "quoted");
        var control = await AddMessage(a, admin, "control", new PromptSourceRecord(otherRevision, other), "kept");
        a.Clock.Advance(TimeSpan.FromSeconds(1));

        var retention = FromPeer(a, 1, page, OperationKind.Purge, PurgeScope.Empty, new PurgePayload(PurgeReason.Retention, null), ValueSet<EntityRef>.Empty, admin.Id, page);
        Assert.Equal(ChangeDisposition.Applied, Assert.Single((await a.Site.ReceiveOutOfStream(retention, Cancel)).Received).Disposition);
        var afterRetention = await MessageRow(a, message.Message);
        Assert.False(afterRetention.IsRedacted, "X-7: a retention purge is no expunge, and redacts nothing.");
        Assert.Equal(content, afterRetention.Content);
        Assert.Equal(string.Empty, Assert.Single(afterRetention.Citations).QuotedText);
        Assert.Equal(StoredChangeForm.QuotedTextBlanked, await FormOf(a, message.Change));

        a.Clock.Advance(TimeSpan.FromSeconds(1));
        if (expunge == "local")
        {
            (await a.Site.Expunge(admin, [page], "removed", Cancel)).AssertCommitted();
        }
        else
        {
            var purge = FromPeer(a, 2, page, OperationKind.Purge, PurgeScope.Empty, new PurgePayload(PurgeReason.Expunge, "removed"), ValueSet<EntityRef>.Empty, admin.Id, page);
            Assert.Equal(ChangeDisposition.Merged, Assert.Single((await a.Site.ReceiveOutOfStream(purge, Cancel)).Received).Disposition);
        }

        var row = (await a.Read(r => r.Find<PurgedEntityRow>(page.Id, default)))!.ToRecord();
        Assert.Equal((PurgeReason.Retention, retention.Hlc, true), (row.Reason, row.PurgedHlc, row.Expunged));
        Assert.Equal(afterRetention.AsRedacted(), await MessageRow(a, message.Message));
        Assert.True(Payload(await ChangeRow(a, message.Change)).IsRedacted, "X-7: the message's change is in the redacted form.");
        Assert.Equal(StoredChangeForm.Redacted, await FormOf(a, message.Change));
        Assert.Equal(control.Row, await MessageRow(a, control.Message));
        Assert.Empty(await a.Store.FindText(content, Cancel));
    }

    // ---- A change received in the redacted form (X-7) ------------------------------------------

    // A peer sends a message in the redacted form that still carries content: the site keeps the
    // form and not the content, in the row and in the payload it stores. A message with no content
    // that is not marked redacted is none this build can store: it waits as unknown (D-9).
    [Fact]
    public async Task A_message_received_marked_redacted_is_stored_without_any_content_it_carries_and_one_with_no_content_unmarked_waits_as_unknown()
    {
        await using var a = await DirectSite.Create();
        var admin = (await a.Site.Initialise(Cancel)).Administrator;
        var conversation = (await a.Site.CreateConversation(admin, StoredKind.Documents, "Conversation", null, Cancel)).AssertCommitted();
        var content = Marker.Of("received-redacted");
        var quote = Marker.Of("received-redacted-quote");
        var source = new PromptSourceRecord(new EntityRef(EntityKind.PageRevision, new EntityId(Guid.CreateVersion7())), new EntityRef(EntityKind.Page, new EntityId(Guid.CreateVersion7())));
        var citation = new CitationRecord(0, source.Source, source.Root, new EntityRef(EntityKind.DerivationGeneration, source.Source.Id), 0, quote);
        var scope = new PurgeScope([conversation]);
        a.Clock.Advance(TimeSpan.FromSeconds(1));

        var marked = new EntityRef(EntityKind.Message, new EntityId(Guid.CreateVersion7()));
        var redacted = FromPeer(a, 1, marked, OperationKind.Create, scope, Message(conversation, content, source, citation) with { IsRedacted = true }, new ValueSet<EntityRef>([conversation]), admin.Id);
        Assert.Equal(ChangeDisposition.Applied, Assert.Single((await a.Site.ReceiveOutOfStream(redacted, Cancel)).Received).Disposition);
        var row = await MessageRow(a, marked);
        Assert.True(row.IsRedacted);
        Assert.Null(row.Content);
        Assert.Equal(string.Empty, Assert.Single(row.Citations).QuotedText);
        var stored = Payload(await ChangeRow(a, redacted));
        Assert.Equal((true, (string?)null, string.Empty), (stored.IsRedacted, stored.Content, stored.Citations[0].QuotedText));
        Assert.Empty(await a.Store.FindText(content, Cancel));
        Assert.Empty(await a.Store.FindText(quote, Cancel));

        var empty = new EntityRef(EntityKind.Message, new EntityId(Guid.CreateVersion7()));
        var unmarked = FromPeer(a, 2, empty, OperationKind.Create, scope, Message(conversation, null, source, citation), new ValueSet<EntityRef>([conversation]), admin.Id);
        Assert.Equal(BufferReason.UnknownOperation, Assert.Single((await a.Site.ReceiveOutOfStream(unmarked, Cancel)).Received).Buffered);
        Assert.Null(await a.Read(r => r.Find<MessageRow>(empty.Id, default)));
    }

    // ---- A replay of a message's creation, received redacted (X-7, D-7) -------------------------

    // B holds A's label waiting as unknown and A's message m, which drew on page p, applied; its seed
    // starts A's stream before the label, so the seeded site holds m's row whole and will be sent m's
    // creation again. B then expunges p, and stores m's change redacted. A is rebuilt from the seed
    // and replays its old stream from B through m before B's purge reaches it: m's creation is a
    // replay of the row it holds, and the redacted form B sends is taken, so the row is redacted
    // there and then, while p is still held, and the change is recorded as applied, since it altered
    // the row (D-7). A redaction taken is never undone.
    [Fact]
    public async Task A_seeded_site_that_holds_a_message_whole_and_replays_its_creation_received_redacted_stores_it_redacted_before_the_purge_arrives()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var content = Marker.Of("replayed-redacted");
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, Simulation.ConversationKind.Documents))).Value;
        await w.Settle();
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Label, OperationKind.Create));
        await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "waiting"));
        var message = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, Simulation.MessageRole.Assistant, content)
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(revision, page)]),
        });
        var pulled = await w.Pull(w.B, w.A);
        pulled.Got(message.Last()).AssertDisposition(ChangeDisposition.Applied, "m at B, after the label waiting as unknown");
        var seed = await w.ExportSeed(w.B);
        Assert.Equal(content, (await w.SeedContents(seed)).Registers.Messages[message.Value.Id].Content);
        await w.SetBuild(w.B, SiteBuild.Current);
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), "removed"));
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.B, message.Last()))?.Form);

        var seeded = await w.SeedFrom(seed, w.A, stop: true);
        Assert.Equal(RestoreStep.Adopted, seeded.Step);
        var a2 = seeded.Instance;
        Assert.Equal(content, (await w.Registers(a2)).Messages[message.Value.Id].Content);
        (await w.PullThrough(a2, w.B, message.Last())).Got(message.Last()).AssertDisposition(ChangeDisposition.Applied, "m's creation at A#2, which holds its row whole and redacts it");

        var registers = await w.Registers(a2);
        Assert.True(registers.Pages.ContainsKey(page.Id), "Setup: B's purge has not reached A#2.");
        Assert.True(registers.Messages[message.Value.Id].IsRedacted, "X-7: the redaction the replayed change carries is taken.");
        Assert.Null(registers.Messages[message.Value.Id].Content);
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(a2, message.Last()))?.Form);
        await w.AssertNoText(a2, content);
        await w.CompleteAssertOpen(a2, w.B);
        await w.AssertFreshOk(a2, w.B);
        await w.AssertNoTextAnywhere(content);
    }

    // ---- A message waiting in the buffer (X-7, D-1) ---------------------------------------------

    // B#2, restored from a backup taken before B created conversation c, replays A's stream through
    // m, a message in c that drew on page p: m waits for c. A then expunges p, and B#2 applies the
    // purge while m waits: m's change is rewritten in the redacted form in the buffer, and no content
    // of it is stored. When c arrives, m leaves the buffer and is stored redacted.
    [Fact]
    public async Task A_message_waiting_for_its_conversation_when_its_source_is_expunged_is_kept_and_applied_redacted()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var content = Marker.Of("buffered-redacted");
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.B, w.Admin, Simulation.ConversationKind.Documents))).Value;
        await w.Settle();
        var written = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, Simulation.MessageRole.Assistant, content)
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(revision, page)]),
        });
        var message = written.Last();
        await w.Settle();
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, restored.Step);
        var b2 = restored.Instance;
        (await w.PullThrough(b2, w.A, message)).Got(message).AssertBuffered(BufferReason.MissingDependencies, "m at B#2, waiting for c");

        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed"))).Changes[0];
        (await w.PullThrough(b2, w.A, purge)).Got(purge).AssertDisposition(ChangeDisposition.Applied, "p's purge at B#2");

        Assert.Contains((await w.Replication(b2)).Buffer, b => b.Change.Id == message.Id);
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(b2, message))?.Form);
        await w.AssertNoText(b2, content);

        var released = await w.Pull(b2, w.A);
        released.FromBufferOf(message).AssertDisposition(ChangeDisposition.Applied, "m, once c arrived");
        var row = (await w.Registers(b2)).Messages[written.Value.Id];
        Assert.True(row.IsRedacted);
        Assert.Null(row.Content);
        await w.CompleteAssertOpen(b2, w.A);
        await w.AssertFreshOk(w.A, b2);
        await w.AssertNoTextAnywhere(content);
    }

    // ---- A message waiting as unknown (D-9, X-5, X-7) ------------------------------------------

    // B's build cannot read a message, so A's message m, which cites p's revision r, waits at B as
    // unknown: B cannot read its sources, and stores it as it came. A then expunges p, and B applies
    // the purge while m waits. Once B's build reads messages, m is judged again: its form is derived
    // from the purge set as it stands, so it is applied redacted and its change stored redacted, as A
    // holds them; no content or quoted text of it is stored at either site.
    [Fact]
    public async Task A_message_waiting_as_unknown_when_a_source_it_cites_is_expunged_is_applied_redacted_once_the_build_reads_it()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var content = Marker.Of("unknown-expunged-content");
        var quote = Marker.Of("unknown-expunged-quote");
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, Simulation.ConversationKind.Documents))).Value;
        await w.Settle();
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Message, OperationKind.Create));
        var message = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, Simulation.MessageRole.Assistant, content)
        {
            Citations = new ValueList<CitationSpec>([new CitationSpec(revision, page, new EntityRef(EntityKind.DerivationGeneration, revision.Id), 0, quote)]),
        });
        (await w.Pull(w.B, w.A)).Got(message.Last()).AssertBuffered(BufferReason.UnknownOperation, "m at B, whose build cannot read it");
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed"))).Changes[0];
        (await w.Pull(w.B, w.A)).Got(purge).AssertDisposition(ChangeDisposition.Applied, "p's purge at B, while m waits");
        Assert.Contains((await w.Replication(w.B)).Buffer, b => b.Change.Id == message.Last().Id);

        await w.SetBuild(w.B, SiteBuild.Current);
        (await w.Pull(w.B, w.A)).FromBufferOf(message.Last()).AssertDisposition(ChangeDisposition.Applied, "m at B, judged again by a build that reads it");

        var atA = (await w.Registers(w.A)).Messages[message.Value.Id];
        Assert.True(atA.IsRedacted, "X-7: m drew on the expunged page, and is redacted at A.");
        Assert.Equal(atA, (await w.Registers(w.B)).Messages[message.Value.Id]);
        var stored = new List<StoredChange?>();
        foreach (var site in new[] { w.A, w.B })
        {
            stored.Add(await w.StoredChange(site, message.Last()));
            Assert.Equal(StoredForm.Redacted, stored[^1]?.Form);
        }

        Assert.Equal(stored[0]!.Envelope.Payload, stored[1]!.Envelope.Payload);
        await w.AssertNoTextAnywhere(content);
        await w.AssertNoTextAnywhere(quote);
        await w.AssertFreshOk(w.A, w.B);
    }

    // The same between two sites driven directly, for both purges: p's expunge at A, pulled by B, or
    // a peer's retention purge of p, which no simulation writes before P0-16, received by both. In
    // either case m waits at B as unknown while the purge is applied there, and once B's build reads
    // messages m is applied in the form the purge gives it, the same at both sites: redacted after
    // the expunge, its quoted text blank and its content kept after the retention purge.
    [Theory]
    [InlineData("expunge")]
    [InlineData("retention")]
    public async Task A_message_waiting_as_unknown_when_its_cited_source_is_purged_is_applied_in_the_form_the_purge_gives_it_once_the_build_reads_it(string purge)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        var content = Marker.Of("waiting-" + purge + "-content");
        var quote = Marker.Of("waiting-" + purge + "-quote");
        var project = (await a.Site.CreateProject(admin, "ops", "Ops", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(admin, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var conversation = (await a.Site.CreateConversation(admin, StoredKind.Documents, "Conversation", null, Cancel)).AssertCommitted();
        await b.PullFrom(a);
        await a.PullFrom(b);
        b.Site.SetBuild(BuildProfile.Current with { UnknownChangeTypes = new ValueSet<ChangeType>([new ChangeType(EntityKind.Message, OperationKind.Create)]) });
        var written = await a.Site.AddMessage(
            admin,
            new MessageRequest(conversation.Id, StoredRole.Assistant, content)
            {
                Citations = [new CitationRecord(0, revision, page, new EntityRef(EntityKind.DerivationGeneration, revision.Id), 0, quote)],
            },
            Cancel);
        var message = written.AssertCommitted();
        var change = written.Changes.Single();
        Assert.Equal(BufferReason.UnknownOperation, (await b.PullFrom(a)).Delivered.Single(d => d.Id == change.Id).Buffered);
        a.Clock.Advance(TimeSpan.FromSeconds(1));
        b.Clock.Advance(TimeSpan.FromSeconds(1));

        if (purge == "expunge")
        {
            (await a.Site.Expunge(admin, [page], "removed", Cancel)).AssertCommitted();
            await b.PullFrom(a);
        }
        else
        {
            var retention = FromPeer(a, 1, page, OperationKind.Purge, PurgeScope.Empty, new PurgePayload(PurgeReason.Retention, null), ValueSet<EntityRef>.Empty, admin.Id, page);
            foreach (var site in new[] { a, b })
            {
                Assert.Equal(ChangeDisposition.Applied, Assert.Single((await site.Site.ReceiveOutOfStream(retention, Cancel)).Received).Disposition);
            }
        }

        Assert.NotNull(await b.Read(r => r.Find<PurgedEntityRow>(page.Id, default)));
        Assert.NotNull(await b.Read(r => r.BufferedEntry(change.Id, default)));
        Assert.Equal(StoredChangeForm.Whole, await FormOf(b, change));

        b.Site.SetBuild(BuildProfile.Current);
        Assert.Equal(ChangeDisposition.Applied, (await b.PullFrom(a)).FromBuffer.Single(d => d.Id == change.Id).Disposition);

        var row = await MessageRow(a, message);
        Assert.Equal(row, await MessageRow(b, message));
        Assert.Equal(string.Empty, Assert.Single(row.Citations).QuotedText);
        Assert.Equal(purge == "expunge", row.IsRedacted);
        Assert.Equal(purge == "expunge" ? null : content, row.Content);
        Assert.Equal((await ChangeRow(a, change)).Payload, (await ChangeRow(b, change)).Payload);
        var form = purge == "expunge" ? StoredChangeForm.Redacted : StoredChangeForm.QuotedTextBlanked;
        Assert.Equal(form, await FormOf(a, change));
        Assert.Equal(form, await FormOf(b, change));
        foreach (var site in new[] { a, b })
        {
            Assert.Empty(await site.Store.FindText(quote, Cancel));
            Assert.Equal(purge == "expunge", (await site.Store.FindText(content, Cancel)).Count == 0);
        }
    }

    // A message judged again that waits on keeps the form derived: B#2, restored from a backup taken
    // before B created conversation c, runs a build that cannot read a message, and replays A's
    // stream through m, a message in c that drew on page p: m waits as unknown. A expunges p and B#2
    // applies the purge. Once B#2's build reads messages, a handshake judges m again: it now waits
    // for c, and its change is stored redacted meanwhile, so no content of it is stored at B#2 while
    // it waits. When c arrives m is applied redacted.
    [Fact]
    public async Task A_message_judged_again_that_waits_on_for_its_conversation_keeps_the_form_derived_while_it_waits()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var content = Marker.Of("judged-again-waiting");
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.B, w.Admin, Simulation.ConversationKind.Documents))).Value;
        await w.Settle();
        var written = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, Simulation.MessageRole.Assistant, content)
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(revision, page)]),
        });
        var message = written.Last();
        await w.Settle();
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, restored.Step);
        var b2 = restored.Instance;
        await w.SetBuild(b2, Builds.Unknown(EntityKind.Message, OperationKind.Create));
        (await w.PullThrough(b2, w.A, message)).Got(message).AssertBuffered(BufferReason.UnknownOperation, "m at B#2, whose build cannot read it");
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed"))).Changes[0];
        (await w.PullThrough(b2, w.A, purge)).Got(purge).AssertDisposition(ChangeDisposition.Applied, "p's purge at B#2, while m waits");

        await w.SetBuild(b2, SiteBuild.Current);
        (await w.Handshake(b2, w.A)).AssertExchange(ExchangeResult.Completed);

        var waiting = Assert.Single((await w.Replication(b2)).Buffer, e => e.Change.Id == message.Id);
        Assert.Equal(BufferReason.MissingDependencies, waiting.Reason);
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(b2, message))?.Form);
        await w.AssertNoText(b2, content);

        (await w.Pull(b2, w.A)).FromBufferOf(message).AssertDisposition(ChangeDisposition.Applied, "m, once c arrived");
        Assert.True((await w.Registers(b2)).Messages[written.Value.Id].IsRedacted);
        await w.CompleteAssertOpen(b2, w.A);
        await w.AssertFreshOk(w.A, b2);
        await w.AssertNoTextAnywhere(content);
    }

    // ---- Every route that releases a change derives its form again -----------------------------

    // The override of T-6 releasing a message A could not read when it arrived: A's build cannot read
    // a message and B's clock runs 90 s ahead, so B's message m, which drew on page p, waits at A for
    // skew, as it came. A expunges p, and the purge leaves m alone, unread. A's build then reads
    // messages again, and before any exchange an administrator accepts B's skew at A: the override
    // alone judges m again, derives its form from the purge set and applies it redacted, its change
    // stored redacted; no content of it is stored at A.
    [Fact]
    public async Task A_message_held_for_skew_unread_when_its_source_is_expunged_is_applied_redacted_by_the_override_after_the_upgrade()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var content = Marker.Of("override-unread");
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, Simulation.ConversationKind.Documents))).Value;
        await w.Settle();
        await w.SetBuild(w.A, Builds.Unknown(EntityKind.Message, OperationKind.Create));
        await w.Skew(w.B, TimeSpan.FromSeconds(90));
        var message = await w.ActAssertCommitted(new AddMessage(w.B, w.Admin, conversation, Simulation.MessageRole.Assistant, content)
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(revision, page)]),
        });
        (await w.Pull(w.A, w.B)).Got(message.Last()).AssertBuffered(BufferReason.ClockSkew, "m at A, 90 s ahead");
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed"));
        Assert.Equal(StoredForm.Whole, (await w.StoredChange(w.A, message.Last()))?.Form);
        await w.SetBuild(w.A, SiteBuild.Current);

        var accepted = await w.ActAssertCommitted(new AcceptSkew(w.A, w.Admin, w.B));

        Assert.NotEmpty(accepted.Changes);
        var row = (await w.Registers(w.A)).Messages[message.Value.Id];
        Assert.True(row.IsRedacted, "X-7: m drew on the expunged page, and the override applies it redacted.");
        Assert.Null(row.Content);
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.A, message.Last()))?.Form);
        await w.AssertNoText(w.A, content);
        await w.Elapse(TimeSpan.FromSeconds(120));
        await w.AssertFreshOk(w.A, w.B);
        await w.AssertNoTextAnywhere(content);
    }

    // A release by an arrival (D-1, D-5) of a message whose form was derived when it arrived and is
    // stale by the time it is released: a site holds page p; m, a message in conversation c that drew
    // on p, arrives from one peer stream before c, readable, and waits for c, whole. The site's build
    // then goes back to one that cannot read a message, p is expunged, which leaves m alone, unread,
    // and the build reads messages again. Before any exchange, c's creation is released into the
    // site, as a change of another stream arriving, or as one held for skew that the override of T-6
    // passes, and m leaves the buffer: its form is derived again on that route too, so it is applied
    // redacted and its change stored redacted. No simulation reaches this history, since every
    // exchange opens with a handshake that judges the whole buffer again; the peers here write what
    // no correct site writes in that order.
    [Theory]
    [InlineData("arrival")]
    [InlineData("override")]
    public async Task A_message_released_by_its_conversations_arrival_after_an_unread_wait_is_applied_redacted(string release)
    {
        await using var a = await DirectSite.Create();
        var admin = (await a.Site.Initialise(Cancel)).Administrator;
        var content = Marker.Of("released-by-arrival-" + release);
        var project = (await a.Site.CreateProject(admin, "ops", "Ops", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(admin, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        a.Clock.Advance(TimeSpan.FromSeconds(1));
        var conversation = new EntityRef(EntityKind.Conversation, new EntityId(Guid.CreateVersion7()));
        var ahead = release == "override" ? TimeSpan.FromSeconds(90) : TimeSpan.Zero;
        var creation = FromPeer(
            a, OtherPeer, OtherIncarnation, 1, ahead, conversation, OperationKind.Create, new PurgeScope([conversation]),
            new ConversationPayload(admin.Id, StoredKind.Documents, "Conversation", null), ValueSet<EntityRef>.Empty, admin.Id);
        var message = new EntityRef(EntityKind.Message, new EntityId(Guid.CreateVersion7()));
        var change = FromPeer(
            a, 1, message, OperationKind.Create, new PurgeScope([conversation]),
            new MessagePayload(conversation.Id, StoredRole.Assistant, content, null, null, StoredOutcome.Complete, new ValueList<PromptSourceRecord>([new PromptSourceRecord(revision, page)]), ValueList<CitationRecord>.Empty),
            new ValueSet<EntityRef>([conversation]), admin.Id);
        if (release == "override")
        {
            Assert.Equal(BufferReason.ClockSkew, Assert.Single((await a.Site.ReceiveOutOfStream(creation, Cancel)).Received).Buffered);
        }

        Assert.Equal(BufferReason.MissingDependencies, Assert.Single((await a.Site.ReceiveOutOfStream(change, Cancel)).Received).Buffered);
        a.Site.SetBuild(BuildProfile.Current with { UnknownChangeTypes = new ValueSet<ChangeType>([new ChangeType(EntityKind.Message, OperationKind.Create)]) });
        (await a.Site.Expunge(admin, [page], "removed", Cancel)).AssertCommitted();
        Assert.Contains(content, (await ChangeRow(a, change)).Payload, StringComparison.Ordinal);
        a.Site.SetBuild(BuildProfile.Current);

        var released = release == "override"
            ? (await a.Site.AcceptSkew(admin, OtherPeer, Cancel)).AssertCommitted().FromBuffer
            : (await a.Site.ReceiveOutOfStream(creation, Cancel)).FromBuffer;

        Assert.Equal(ChangeDisposition.Applied, released.Single(r => r.Id == change.Id).Disposition);
        var row = await MessageRow(a, message);
        Assert.True(row.IsRedacted, "X-7: m drew on the expunged page, and is applied redacted.");
        Assert.Null(row.Content);
        Assert.True(Payload(await ChangeRow(a, change)).IsRedacted, "X-7: m's change is stored redacted.");
        Assert.Empty(await a.Store.FindText(content, Cancel));
    }

    // X-5, X-7, D-9 (decision 144): a second write to a message is given the form that an expunge gives, judged by what it
    // names itself. "Only a change that waits and that the site's build cannot read is passed over, until a build that
    // reads it judges it"; one that was judged is given its form "whether or not that build knows the change's type". The
    // second write names page p, which the message does not, so the message stays whole.
    // Catches: a rejected change that keeps the text because the build was changed since; a waiting one that keeps it once
    // it is judged; a message, or its creation, redacted on the word of a faulty change.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_expunge_reaches_a_second_write_that_the_build_does_not_know_at_once_where_it_was_judged_and_when_it_is_judged_where_it_waits(bool judged)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        var text = Marker.Of("second-write-of-an-unknown-type-" + judged);
        var project = (await a.Site.CreateProject(admin, "ops", "Ops", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(admin, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var (other, otherRevision) = (await a.Site.CreatePage(admin, project.Id, "Other", "Text", null, null, Cancel)).AssertCommitted();
        var (message, creation, row) = await AddMessage(a, admin, "answer", new PromptSourceRecord(otherRevision, other), "quoted");
        await b.PullFrom(a);
        var payload = Payload(await ChangeRow(a, creation));
        var second = FromPeer(
            b, 1, message, OperationKind.Update, PurgeScope.Empty,
            payload with { Content = text, PromptSources = new ValueList<PromptSourceRecord>([new PromptSourceRecord(revision, page)]), Citations = ValueList<CitationRecord>.Empty },
            ValueSet<EntityRef>.Empty, admin.Id);
        var unknown = BuildProfile.Current with { UnknownChangeTypes = new ValueSet<ChangeType>([new ChangeType(EntityKind.Message, OperationKind.Update)]) };
        if (!judged)
        {
            b.Site.SetBuild(unknown);
        }

        var received = Assert.Single((await b.Site.ReceiveOutOfStream(second, Cancel)).Received);
        Assert.Equal(judged ? ChangeDisposition.Rejected(RejectionReason.SecondWrite) : null, received.Disposition);
        Assert.Equal(judged ? null : BufferReason.UnknownOperation, received.Buffered);
        b.Site.SetBuild(unknown);

        (await b.Site.Expunge(admin, [page], "removed", Cancel)).AssertCommitted();

        Assert.Equal(judged ? StoredChangeForm.Redacted : StoredChangeForm.Whole, await FormOf(b, second));
        b.Site.SetBuild(BuildProfile.Current);
        await b.PullFrom(a);
        Assert.Equal(StoredChangeForm.Redacted, await FormOf(b, second));
        Assert.Equal(CoreJson.Serialize(ChangeDisposition.Rejected(RejectionReason.SecondWrite)), (await ChangeRow(b, second)).Disposition);
        Assert.Empty(await b.Store.FindText(text, Cancel));
        Assert.Equal(StoredChangeForm.Whole, await FormOf(b, creation));
        Assert.Equal(row, await MessageRow(b, message));
    }

    // X-5: a change with the purged entity in its purge scope is a stub, "so no peer or seed is sent the content again". A
    // message's change names in its scope its conversation, and one of a faulty build names there a page that it draws on too.
    // Catches: the stub replaced by the redacted form of what it was made from, which is no stub; the same of a change that
    // waited, and that has left the buffer.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_change_of_a_message_that_names_the_purged_page_in_its_scope_as_well_as_in_its_sources_stays_a_stub(bool waits)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        var project = (await a.Site.CreateProject(admin, "ops", "Ops", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(admin, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var (message, creation, _) = await AddMessage(a, admin, "answer", new PromptSourceRecord(revision, page), "quoted");
        var payload = Payload(await ChangeRow(a, creation));
        var missing = new EntityRef(EntityKind.Conversation, new EntityId(Guid.CreateVersion7()));
        var faulty = waits
            ? FromPeer(
                a, 1, new EntityRef(EntityKind.Message, new EntityId(Guid.CreateVersion7())), OperationKind.Create, new PurgeScope([page, missing]),
                payload with { ConversationId = missing.Id }, new ValueSet<EntityRef>([missing]), admin.Id)
            : FromPeer(a, 1, message, OperationKind.Update, new PurgeScope([page]), payload, ValueSet<EntityRef>.Empty, admin.Id);
        var received = Assert.Single((await a.Site.ReceiveOutOfStream(faulty, Cancel)).Received);
        Assert.Equal(waits ? BufferReason.MissingDependencies : null, received.Buffered);
        Assert.Equal(StoredChangeForm.Whole, await FormOf(a, faulty));

        (await a.Site.Expunge(admin, [page], "removed", Cancel)).AssertCommitted();

        var row = await ChangeRow(a, faulty);
        Assert.Equal((true, null), (row.IsStub, row.Payload));
        Assert.Equal(StoredChangeForm.Stub, await FormOf(a, faulty));
        Assert.Empty(await a.Read(r => r.Buffer(Cancel)));
    }

    // X-5, X-7: a purge finds the changes of a message by the entities they name, and the reader takes a UUID in every form it
    // is written in, and any character of a JSON string as an escape. No build of the product writes another form than its own.
    // Catches: a change read, judged and kept whose text a later expunge leaves in the log, and serves, because the change
    // spelled the source in another way.
    [Theory]
    [InlineData("capitals", true)]
    [InlineData("capitals", false)]
    [InlineData("no hyphens", true)]
    [InlineData("no hyphens", false)]
    [InlineData("braces", true)]
    [InlineData("hexadecimal", true)]
    [InlineData("hexadecimal", false)]
    [InlineData("escaped", true)]
    [InlineData("escaped", false)]
    public async Task An_expunge_reaches_a_change_of_a_message_however_it_spells_the_page_it_names(string spelling, bool aSecondWrite)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        var text = Marker.Of($"spelled-{spelling.Replace(' ', '-')}-{aSecondWrite}");
        var project = (await a.Site.CreateProject(admin, "ops", "Ops", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(admin, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var (other, otherRevision) = (await a.Site.CreatePage(admin, project.Id, "Other", "Text", null, null, Cancel)).AssertCommitted();
        var (held, creation, _) = await AddMessage(a, admin, "answer", new PromptSourceRecord(otherRevision, other), "quoted");
        var message = aSecondWrite ? held : new EntityRef(EntityKind.Message, new EntityId(Guid.CreateVersion7()));
        var id = page.Id.Value;
        var spelled = spelling switch
        {
            "capitals" => id.ToString("D").ToUpperInvariant(),
            "no hyphens" => id.ToString("N"),
            "braces" => id.ToString("B"),
            "hexadecimal" => id.ToString("X"),
            _ => string.Concat(id.ToString("D").Select(c => $"\\u{(int)c:x4}")),
        };
        var canonical = FromPeer(
            a, 1, message, aSecondWrite ? OperationKind.Update : OperationKind.Create, PurgeScope.Empty,
            Payload(await ChangeRow(a, creation)) with
            {
                Content = text,
                PromptSources = new ValueList<PromptSourceRecord>([new PromptSourceRecord(revision, page)]),
                Citations = ValueList<CitationRecord>.Empty,
            },
            ValueSet<EntityRef>.Empty, admin.Id);
        var change = canonical.WithPayload(canonical.Payload!.Replace(id.ToString("D"), spelled, StringComparison.Ordinal));
        Assert.NotEqual(canonical.Payload, change.Payload);
        var received = Assert.Single((await a.Site.ReceiveOutOfStream(change, Cancel)).Received);
        Assert.Equal(aSecondWrite ? ChangeDisposition.Rejected(RejectionReason.SecondWrite) : ChangeDisposition.Applied, received.Disposition);
        Assert.Equal((StoredChangeForm.Whole, canonical.Payload), (await FormOf(a, change), (await ChangeRow(a, change)).Payload));

        (await a.Site.Expunge(admin, [page], "removed", Cancel)).AssertCommitted();

        Assert.Equal(StoredChangeForm.Redacted, await FormOf(a, change));
        Assert.Empty(await a.Store.FindText(text, Cancel));
    }

    // R-5: "A payload that the build cannot read (D-9) [...] [is] kept as [it] came", and an expunge passes over it until a
    // build that reads it judges it (X-5). The page is named as this build writes it, so that the expunge finds the change.
    // It waits for what its payload lacks, or for its type.
    // Catches: an unreadable payload written in this build's spelling, which may drop what only a later build knows of it; the
    // form of a change that waits unread taken from what this build makes of it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_change_of_a_message_that_the_build_cannot_read_is_kept_as_it_came(bool knowsTheType)
    {
        await using var a = await DirectSite.Create();
        var admin = (await a.Site.Initialise(Cancel)).Administrator;
        var project = (await a.Site.CreateProject(admin, "ops", "Ops", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(admin, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var (_, creation, _) = await AddMessage(a, admin, "answer", new PromptSourceRecord(revision, page), "quoted");
        var canonical = FromPeer(
            a, 1, new EntityRef(EntityKind.Message, new EntityId(Guid.CreateVersion7())), OperationKind.Create, PurgeScope.Empty,
            Payload(await ChangeRow(a, creation)) with { Content = knowsTheType ? null : "unread" }, ValueSet<EntityRef>.Empty, admin.Id);
        if (!knowsTheType)
        {
            a.Site.SetBuild(BuildProfile.Current with { UnknownChangeTypes = new ValueSet<ChangeType>([new ChangeType(EntityKind.Message, OperationKind.Create)]) });
        }

        var change = canonical.WithPayload(canonical.Payload!.Replace("{", "{ ", StringComparison.Ordinal));
        Assert.NotEqual(canonical.Payload, change.Payload);

        Assert.Equal(BufferReason.UnknownOperation, Assert.Single((await a.Site.ReceiveOutOfStream(change, Cancel)).Received).Buffered);

        Assert.Equal(change.Payload, (await ChangeRow(a, change)).Payload);
        (await a.Site.Expunge(admin, [page], "removed", Cancel)).AssertCommitted();
        Assert.Equal(change.Payload, (await ChangeRow(a, change)).Payload);
    }

    // ---- A second creation that comes redacted (X-7, K-1) ----------------------------------------

    // X-7: "a second creation at other coordinates (D-7), that is received in the redacted form is rejected as any other and
    // redacts nothing"; K-1 holds the creation "that a message's row records (N-3), in the redacted form". Both kinds stand here
    // in one stream, no expunge accounting for either, and the one that the row records is the later.
    // Catches: the pruning of a stream held for good by a faulty change under no report, or under one that names a message which
    // is whole; and the hold gone from the creation that the report does name.
    [Fact]
    public async Task A_second_creation_of_a_message_that_comes_redacted_redacts_nothing_and_holds_no_pruning_and_the_recorded_one_does()
    {
        await using var a = await DirectSite.Create();
        var admin = (await a.Site.Initialise(Cancel)).Administrator;
        var project = (await a.Site.CreateProject(admin, "ops", "Ops", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(admin, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var (message, creation, row) = await AddMessage(a, admin, "answer", new PromptSourceRecord(revision, page), "quoted");
        var redacted = Payload(await ChangeRow(a, creation)).AsRedacted();
        var second = FromPeer(a, 1, message, OperationKind.Create, PurgeScope.Empty, redacted, ValueSet<EntityRef>.Empty, admin.Id);
        var other = new EntityRef(EntityKind.Message, new EntityId(Guid.CreateVersion7()));
        var recorded = FromPeer(a, 2, other, OperationKind.Create, PurgeScope.Empty, redacted, ValueSet<EntityRef>.Empty, admin.Id);

        Assert.Equal(ChangeDisposition.Rejected(RejectionReason.Fault), Assert.Single((await a.Site.ReceiveOutOfStream(second, Cancel)).Received).Disposition);
        Assert.Equal(ChangeDisposition.Applied, Assert.Single((await a.Site.ReceiveOutOfStream(recorded, Cancel)).Received).Disposition);

        Assert.Equal(row, await MessageRow(a, message));
        Assert.Equal((StoredChangeForm.Whole, StoredChangeForm.Redacted), (await FormOf(a, creation), await FormOf(a, second)));
        a.Clock.Advance(TimeSpan.FromDays(91));
        var alert = Assert.Single((await a.Site.ObserveReport(Cancel)).Alerts, x => x.Kind == SiteAlertKind.RedactionWithoutExpunge);
        Assert.Equal((recorded.Id, true, false), (Assert.Single(alert.Changes).Id, alert.Subjects.Contains(other), alert.Subjects.Contains(message)));
        Assert.Equal(second.Id, Assert.Single((await a.Site.PruneChangeLog(Cancel)).Pruned, c => c.Coordinates.Stream == second.Coordinates.Stream).Id);

        (await a.Site.Expunge(admin, [page], "removed", Cancel)).AssertCommitted();
        Assert.Equal(recorded.Id, Assert.Single((await a.Site.PruneChangeLog(Cancel)).Pruned, c => c.Coordinates.Stream == second.Coordinates.Stream).Id);
    }

    // ---- The redacted form keeps everything else (X-7) -----------------------------------------

    // An answer in reply to a question in conversation c drew on page p. During a partition A writes
    // both and expunges p, so the answer is redacted at A in its row and in its change; B is sent the
    // answer only afterwards, in the redacted form. B's row keeps the question the answer replies to,
    // and equals A's field for field: the redacted form removes content and quoted text only.
    [Fact]
    public async Task A_redacted_answer_keeps_what_it_replies_to_at_a_site_sent_it_redacted()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, Simulation.ConversationKind.Documents))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        var question = (await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, Simulation.MessageRole.User, "question"))).Value;
        var answer = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, Simulation.MessageRole.Assistant, Marker.Of("redacted-reply"))
        {
            InReplyTo = question,
            PromptSources = new ValueList<PromptSource>([new PromptSource(revision, page)]),
        });
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed"));
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.A, answer.Last()))?.Form);
        await w.Heal(w.A, w.B);

        (await w.Pull(w.B, w.A)).Got(answer.Last()).AssertDisposition(ChangeDisposition.Applied, "the answer at B, sent redacted");

        var atA = (await w.Registers(w.A)).Messages[answer.Value.Id];
        var atB = (await w.Registers(w.B)).Messages[answer.Value.Id];
        Assert.True(atB.IsRedacted);
        Assert.Equal(question, atB.InReplyTo);
        Assert.Equal(atA, atB);
        await w.AssertFreshOk(w.A, w.B);
    }

    private static async Task<(EntityRef Message, ChangeEnvelope Change, MessageRow Row)> AddMessage(
        DirectSite a, EntityRef actor, string content, PromptSourceRecord source, string quote)
    {
        var conversation = (await a.Site.CreateConversation(actor, StoredKind.Documents, "Conversation", null, Cancel)).AssertCommitted();
        var written = await a.Site.AddMessage(
            actor,
            new MessageRequest(conversation.Id, StoredRole.Assistant, content)
            {
                PromptSources = [source],
                Citations = [new CitationRecord(0, source.Source, source.Root, new EntityRef(EntityKind.DerivationGeneration, source.Source.Id), 0, quote)],
            },
            Cancel);
        var message = written.AssertCommitted();
        return (message, written.Changes.Single(), await MessageRow(a, message));
    }

    private static MessagePayload Message(EntityRef conversation, string? content, PromptSourceRecord source, CitationRecord citation) =>
        new(conversation.Id, StoredRole.Assistant, content, null, null, StoredOutcome.Complete, new ValueList<PromptSourceRecord>([source]), new ValueList<CitationRecord>([citation]));

    /// <summary>A change from a peer this site has never exchanged with, at the coordinates given, stamped now by the peer.</summary>
    private static ChangeEnvelope FromPeer(
        DirectSite a, long sequence, EntityRef entity, OperationKind operation, PurgeScope scope, object payload, ValueSet<EntityRef> dependencies, EntityId? actor, EntityRef? purgeRoot = null) =>
        FromPeer(a, Peer, PeerIncarnation, sequence, TimeSpan.Zero, entity, operation, scope, payload, dependencies, actor, purgeRoot);

    /// <summary>A change from a stream of a peer this site has never exchanged with, stamped by its clock <paramref name="ahead"/> of this site's.</summary>
    private static ChangeEnvelope FromPeer(
        DirectSite a,
        SiteId peer,
        IncarnationId incarnation,
        long sequence,
        TimeSpan ahead,
        EntityRef entity,
        OperationKind operation,
        PurgeScope scope,
        object payload,
        ValueSet<EntityRef> dependencies,
        EntityId? actor,
        EntityRef? purgeRoot = null)
    {
        var now = a.Clock.GetUtcNow() + ahead;
        var hlc = new Hlc(HlcClock.PhysicalOf(now), (uint)sequence, peer, incarnation);
        var isPurge = operation == OperationKind.Purge;
        return new ChangeEnvelope(
            new ChangeId(Guid.CreateVersion7()),
            new Coordinates(peer, incarnation, new Sequence(sequence)),
            hlc,
            now,
            entity.Kind,
            entity.Id,
            scope,
            operation,
            CoreJson.Serialize(payload),
            dependencies,
            actor,
            ValueSet<ContentHash>.Empty,
            isStub: false,
            removalVersion: isPurge ? new RemovalVersion(1) : null,
            purgeRoot: isPurge ? purgeRoot : null);
    }

    private static async Task<MessageRow> MessageRow(DirectSite a, EntityRef message) =>
        (await a.Read(r => r.Find<MessageRow>(message.Id, default)))!;

    private static async Task<ChangeRow> ChangeRow(DirectSite a, ChangeEnvelope change) =>
        (await a.Read(r => r.ChangeById(change.Id, default)))!;

    private static MessagePayload Payload(ChangeRow row) => CoreJson.Deserialize<MessagePayload>(row.Payload!);

    private static async Task<StoredChangeForm> FormOf(DirectSite a, ChangeEnvelope change) =>
        (await a.Site.ObserveLog(Cancel)).Single(l => l.Row.Id == change.Id).Form;
}
