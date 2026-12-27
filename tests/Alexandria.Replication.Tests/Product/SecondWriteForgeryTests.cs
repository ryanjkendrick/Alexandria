using System.Text.Json.Nodes;
using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// What the product's host delivers for the contract's second write. C-058 asks that the row is unchanged, which a change
// that says what the row says already could not show.
public sealed class SecondWriteForgeryTests
{
    // Catches: the original's own payload sent again; one that no longer has the form of the creation, which waits as
    // unknown and is never judged a second write.
    [Theory]
    [InlineData("revision", "Markdown")]
    [InlineData("message", "Content")]
    [InlineData("audit event", "Action")]
    [InlineData("document version", "FileName")]
    public async Task A_second_write_says_something_else_in_one_text_and_the_same_in_every_other_member(string history, string member)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var creation = history switch
        {
            "revision" => (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "second text"))).Changes[0],
            "message" => (await w.ActAssertCommitted(new AddMessage(
                w.A, w.Admin, (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value, MessageRole.User, "question"))).Changes[0],
            "audit event" => (await w.ActAssertCommitted(new WriteAuditEvent(w.A, w.Admin, AuditClass.Activity, "viewed") { Target = page })).Changes[0],
            _ => await VersionOf((await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Doc", "doc.txt", "v0"))).Value),
        };
        await w.Settle();

        var delivered = Assert.Single((await w.DeliverForged(w.B, creation, new Forgery.SecondWrite())).Delivered);

        Assert.Equal(ChangeDisposition.Rejected(RejectionReason.SecondWrite), delivered.Disposition);
        var original = await PayloadOf(creation);
        var forged = await PayloadOf(delivered.Change);
        Assert.Equal([member], original.Where(m => !JsonNode.DeepEquals(m.Value, forged[m.Key])).Select(m => m.Key));
        Assert.Equal(original.Count, forged.Count);

        async Task<ChangeRef> VersionOf(DocumentCreated document) =>
            (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, document.Document, document.Version, "v1") { FileName = "doc.txt" })).Changes[0];

        Task<JsonObject> PayloadOf(ChangeRef change) => PayloadAt(w, w.B, change);
    }

    // Catches: a forgery that a redacted message has no text for; one that gives it content, which is none of the redacted
    // form's, or that a build could not read.
    [Fact]
    public async Task A_second_write_to_a_redacted_message_says_another_role_and_stays_in_the_redacted_form()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        var creation = (await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "answer")
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(first, page)]),
        })).Changes[0];
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed"));
        await w.Settle();

        var delivered = Assert.Single((await w.DeliverForged(w.B, creation, new Forgery.SecondWrite())).Delivered);

        Assert.Equal(ChangeDisposition.Rejected(RejectionReason.SecondWrite), delivered.Disposition);
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.B, delivered.Change))!.Form);
        var original = await PayloadAt(w, w.B, creation);
        var forged = await PayloadAt(w, w.B, delivered.Change);
        Assert.Equal(["Role"], original.Where(m => !JsonNode.DeepEquals(m.Value, forged[m.Key])).Select(m => m.Key));
        Assert.Equal(original.Count, forged.Count);
    }

    private static async Task<JsonObject> PayloadAt(SpecWorld w, SiteRef site, ChangeRef change) =>
        JsonNode.Parse((await w.StoredChange(site, change))!.Envelope.Payload!)!.AsObject();
}
