using System.Text.Json.Nodes;
using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P1A_1;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// X-5, X-7 (C-190): the form a purge gives a change of a message is that change's own, by the sources it names itself. These tests run on the model alone, and hand an instance
// changes that no action writes: one that cites a source which is not among its prompt sources, and one redacted while the instance still holds the message whole.
public sealed class MessageFormsModelTests
{
    private const string Reason = "asked to";

    // X-7: "one redacted change must not redact the others". B holds a purge of another page, so that it has a purge set to follow, and is given a second write in the redacted form
    // that A's expunge gave the creation. B's own copy of the creation, and the message, are whole until the expunge comes.
    [RuleFact("X-7", "X-5", "R-5")]
    public async Task X7_a_change_that_came_redacted_redacts_no_other_change_of_its_message()
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var m = await Written(w);
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(m.Unrelated), Reason));
        await w.Settle();
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(m.Prompt), Reason));
        var redacted = (await w.StoredChange(w.A, m.Creation))!;
        AssertSetup(redacted.Form == StoredForm.Redacted, "A to hold the creation redacted");

        var second = Assert.Single((await hosts.HostOf(w.B).ReceiveForged(redacted.Envelope, new Forgery.SecondWrite())).Delivered);

        second.AssertDisposition(ChangeDisposition.Rejected(RejectionReason.SecondWrite), "the redacted second write");
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.B, second.Change))?.Form);
        Assert.Equal(StoredForm.Whole, (await w.StoredChange(w.B, m.Creation))?.Form);
        Assert.Equal(m.Content, (await w.Registers(w.B)).Messages[m.Message.Id].Content);

        await w.Pull(w.B, w.A);

        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.B, m.Creation))?.Form);
        await w.AssertNoText(w.B, m.Content);
    }

    // X-7: an expunge redacts by the prompt sources; X-5: a purge of what is cited takes the quoted text. Every local write names what it cites among its prompt sources, so the change
    // that does not is made here from one that does, and B, which has not received the message, is given it before or after the expunge of the cited page.
    [RuleTheory("X-7", "X-5")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task X7_an_expunge_of_a_page_that_is_cited_and_no_prompt_source_takes_the_quoted_text_alone(bool expungedFirst)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var m = await Written(w, reached: false);
        var original = (await w.StoredChange(w.A, m.Creation))!.Envelope;
        var body = (JsonObject)JsonNode.Parse(original.Payload!)!;
        AssertSetup(body["PromptSources"]!.AsArray().Count == 2 && body["PromptRoots"]!.AsArray().Count == 2, "the page read and the page cited, in this order");
        body["PromptSources"]!.AsArray().RemoveAt(1);
        body["PromptRoots"]!.AsArray().RemoveAt(1);
        var changed = new ChangeEnvelope(
            original.Id, original.Coordinates, original.Hlc, original.CreatedAt, original.EntityType, original.EntityId, original.PurgeScope, original.Operation, body.ToJsonString(),
            original.Dependencies, original.ActorId, original.BlobHashes, original.IsStub, original.RevisionGraph);
        if (expungedFirst)
        {
            await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(m.Cited), Reason));
        }

        var given = Assert.Single((await hosts.HostOf(w.B).ReceiveForged(changed, new Forgery.OtherCoordinates())).Delivered);
        given.AssertDisposition(ChangeDisposition.Applied, "the message");
        if (!expungedFirst)
        {
            Assert.Equal(StoredForm.Whole, (await w.StoredChange(w.B, given.Change))?.Form);
            await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(m.Cited), Reason));
        }

        Assert.Equal(StoredForm.QuotedTextBlanked, (await w.StoredChange(w.B, given.Change))?.Form);
        var row = (await w.Registers(w.B)).Messages[m.Message.Id];
        Assert.Equal((false, m.Content, string.Empty), (row.IsRedacted, row.Content, Assert.Single(row.Citations).QuotedText));
        await w.AssertNoText(w.B, m.Quote);

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(m.Prompt), Reason));

        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.B, given.Change))?.Form);
        Assert.True((await w.Registers(w.B)).Messages[m.Message.Id].IsRedacted);
        await w.AssertNoText(w.B, m.Content);
    }

    // X-5: "every change of a message in the site's log". A message cites two pages, and a retention purge takes one after the other: the second takes its quoted text too from a change
    // that is blank in part already, whether it is the creation or a second write that a test put in the log.
    [RuleFact("X-5")]
    public async Task X5_a_second_purge_takes_its_quoted_text_from_a_change_that_has_lost_another()
    {
        await using var w = await World(new JudgingInPartsModelTests.WatchedHosts());
        var m = await Written(w, citesBoth: true);
        var second = await SecondWriteInLog(w, m);
        await RetentionPurge(m.Prompt);
        foreach (var change in new[] { m.Creation, second })
        {
            Assert.Equal(StoredForm.QuotedTextBlanked, (await w.StoredChange(w.A, change))?.Form);
            Assert.Contains((await w.FindText(w.A, m.Quote)).Found, o => o.Change?.Id == change.Id);
        }

        await RetentionPurge(m.Cited);

        foreach (var change in new[] { m.Creation, second })
        {
            Assert.Equal(StoredForm.QuotedTextBlanked, (await w.StoredChange(w.A, change))?.Form);
            Assert.Contains((await w.FindText(w.A, m.Content)).Found, o => o.Change?.Id == change.Id);
        }

        await w.AssertNoText(w.A, m.Quote);
        await w.AssertNoText(w.A, m.OtherQuote);

        async Task RetentionPurge(EntityRef page)
        {
            await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
            await w.Settle();
            await w.Elapse(TimeSpan.FromDays(91));
            await w.Settle();
            AssertSetup((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued.Contains(page), "retention to purge the page");
        }
    }

    // X-5, X-7, and the contract on ForgeInLog: the row of the log is a change of a message, whatever was written there before it, and it is shown and served in the form it has. One
    // made whole is redacted by the expunge that comes after it; one made of a creation that is redacted already is redacted from the start.
    [RuleTheory("X-7", "X-5")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task X7_a_change_of_a_message_put_in_the_log_has_the_form_its_own_sources_give_it(bool putBeforeTheExpunge)
    {
        await using var w = await World(new JudgingInPartsModelTests.WatchedHosts());
        var m = await Written(w);
        var before = putBeforeTheExpunge ? await SecondWriteInLog(w, m) : (ChangeRef?)null;
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(m.Prompt), Reason));
        if (before is null)
        {
            await w.Settle(); // no instance holds the creation whole any more.
        }

        var second = before ?? await SecondWriteInLog(w, m);

        var stored = (await w.StoredChange(w.A, second))!;

        Assert.Equal((StoredForm.Redacted, m.Message.Id), (stored.Form, stored.Envelope.EntityId));
        await w.AssertNoText(w.A, m.Content);
        await w.AssertNoText(w.A, m.Quote);
        (await w.Pull(w.B, w.A)).Got(second).AssertDisposition(ChangeDisposition.Rejected(RejectionReason.SecondWrite), "the second write");
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.B, second))?.Form);
    }

    // X-7: "A second write, or a second creation at other coordinates (D-7), that is received in the redacted form is rejected as any other and redacts nothing." D-10, K-1: what is owed
    // the report is the creation that the message's row records, and that alone, whether it came whole or redacted. B lacks the expunge that A's creation is redacted for.
    [RuleTheory("X-7", "D-7", "D-10", "K-1")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task X7_a_second_creation_that_comes_redacted_is_rejected_redacts_nothing_and_is_owed_no_report(bool cameRedacted)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var m = await Written(w, reached: !cameRedacted);
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(m.Prompt), Reason));
        var redacted = (await w.StoredChange(w.A, m.Creation))!;
        if (cameRedacted)
        {
            (await w.PullThrough(w.B, w.A, m.Creation)).Got(m.Creation).AssertDisposition(ChangeDisposition.Applied, "the creation, redacted at A");
        }

        await w.Cut(w.A, w.B);
        var before = (await w.Registers(w.B)).Messages[m.Message.Id];
        AssertSetup(before.IsRedacted == cameRedacted, "B to hold the message as its creation came");

        var second = Assert.Single((await hosts.HostOf(w.B).ReceiveForged(redacted.Envelope, new Forgery.OtherCoordinates())).Delivered);

        second.AssertDisposition(ChangeDisposition.Rejected(RejectionReason.Fault), "the redacted second creation");
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.B, second.Change))?.Form);
        Assert.Equal(cameRedacted ? StoredForm.Redacted : StoredForm.Whole, (await w.StoredChange(w.B, m.Creation))?.Form);
        Assert.Equal(before, (await w.Registers(w.B)).Messages[m.Message.Id]);

        await w.Elapse(TimeSpan.FromDays(8));

        Assert.Equal(cameRedacted ? 1 : 0, (await w.Report(w.B)).Alerts.Count(a => a.Kind == AlertKind.RedactionWithoutExpunge && a.IsActive));
    }

    // X-5: "A quoted text that arrives blank already, from a site that holds the purge, is stored as it came. Nothing marks it, so it counts as blanked by a purge only once the site
    // holds that purge itself." B is given a message whose quoted text is blank, and holds an expunge of another page, which says nothing of it. The same holds of a change that a
    // test put in the log.
    [RuleTheory("X-5")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task X5_a_quoted_text_that_came_blank_counts_as_blanked_once_the_site_holds_the_purge_of_what_is_cited(bool purgedFirst)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var m = await Written(w, reached: false);
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(m.Unrelated), Reason));
        var blank = WithBody((await w.StoredChange(w.A, m.Creation))!.Envelope, body =>
        {
            body["PromptSources"]!.AsArray().RemoveAt(1);
            body["PromptRoots"]!.AsArray().RemoveAt(1);
            body["Citations"]![0]!["QuotedText"] = string.Empty;
        });
        if (purgedFirst)
        {
            await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(m.Cited), Reason));
        }

        var given = Assert.Single((await hosts.HostOf(w.B).ReceiveForged(blank, new Forgery.OtherCoordinates())).Delivered);

        given.AssertDisposition(ChangeDisposition.Applied, "the message");
        if (!purgedFirst)
        {
            Assert.Equal(StoredForm.Whole, (await w.StoredChange(w.B, given.Change))?.Form);
            var inTheLog = (await w.ActAssertCommitted(new CreateLabel(w.B, w.Admin, "in its place"))).Last();
            await w.Act(new ForgeInLog(w.B, inTheLog, given.Change, new Forgery.SecondWrite()));
            Assert.Equal(StoredForm.Whole, (await w.StoredChange(w.B, inTheLog))?.Form);
            await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(m.Cited), Reason));
            Assert.Equal(StoredForm.QuotedTextBlanked, (await w.StoredChange(w.B, inTheLog))?.Form);
        }

        var stored = (await w.StoredChange(w.B, given.Change))!;
        Assert.Equal((StoredForm.QuotedTextBlanked, blank.Payload), (stored.Form, stored.Envelope.Payload));
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------------------------------

    private static async Task<SpecWorld> World(JudgingInPartsModelTests.WatchedHosts hosts) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));

    /// <summary>A message of A's that draws on one page and cites another, or cites both; and a page it does not name.</summary>
    private static async Task<Answer> Written(SpecWorld w, bool reached = true, bool citesBoth = false)
    {
        var (content, quote, otherQuote) = (Marker.Of("content"), Marker.Of("quote"), Marker.Of("other-quote"));
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var (project, prompt, read) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var cited = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Cited", "Text"))).Value;
        var unrelated = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Unrelated", "Text"))).Value.Page;
        var ofCited = (await Forging.PublishAssertCommitted(w, w.A, cited.Revision, cited.Page, configuration, Forging.ChunksOf("cited"))).Value.Generation;
        var ofPrompt = (await Forging.PublishAssertCommitted(w, w.A, read, prompt, configuration, Forging.ChunksOf("read"))).Value.Generation;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        await w.Settle();
        var citation = new CitationSpec(cited.Revision, cited.Page, ofCited, 0, quote);
        var message = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, content)
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(read, prompt)]),
            Citations = new ValueList<CitationSpec>(citesBoth ? [citation, new CitationSpec(read, prompt, ofPrompt, 0, otherQuote)] : [citation]),
        });
        if (reached)
        {
            await w.Settle();
        }

        return new Answer(prompt, cited.Page, unrelated, message.Value, message.Last(), content, quote, otherQuote);
    }

    private static ChangeEnvelope WithBody(ChangeEnvelope original, Action<JsonObject> alter)
    {
        var body = (JsonObject)JsonNode.Parse(original.Payload!)!;
        alter(body);
        return new ChangeEnvelope(
            original.Id, original.Coordinates, original.Hlc, original.CreatedAt, original.EntityType, original.EntityId, original.PurgeScope, original.Operation, body.ToJsonString(),
            original.Dependencies, original.ActorId, original.BlobHashes, original.IsStub, original.RevisionGraph);
    }

    /// <summary>A second write to the message in the place of the newest change of A's own stream.</summary>
    private static async Task<ChangeRef> SecondWriteInLog(SpecWorld w, Answer m)
    {
        var change = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "in its place"))).Last();
        await w.Act(new ForgeInLog(w.A, change, m.Creation, new Forgery.SecondWrite()));
        return change;
    }

    private sealed record Answer(EntityRef Prompt, EntityRef Cited, EntityRef Unrelated, EntityRef Message, ChangeRef Creation, string Content, string Quote, string OtherQuote);
}
