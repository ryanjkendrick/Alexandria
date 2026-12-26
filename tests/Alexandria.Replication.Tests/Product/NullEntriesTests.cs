using System.Text.Json.Nodes;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// D-9 (decision 140): "A null where a value must be, as an entry of a list too, is a payload that the build cannot
// read." The lists and maps of the changes for which the shared contract has no forgery; the vectors of a set are in
// DerivedFaultTests.
public sealed class NullEntriesTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // The change is the peer's own, with one null added at the end of one of its lists; a change after it in the stream is there
    // to show that the batch went on.
    // Catches: the null met first by the rule that stores the row, or, in a map, by the reader itself, where it fails
    // the batch each time, so that nothing of the peer is applied any more.
    [Theory]
    [InlineData(nameof(MessagePayload.PromptSources))]
    [InlineData(nameof(MessagePayload.Citations))]
    [InlineData(nameof(SitePayload.RetiredIncarnations))]
    [InlineData(nameof(ProjectDeletePayload.ObservedWatermarks))]
    public async Task A_change_with_a_null_entry_in_a_list_or_a_map_waits_as_unknown_and_the_batch_goes_on(string member)
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        if (member != nameof(SitePayload.RetiredIncarnations))
        {
            await a.PullFrom(b);
        }

        var project = (await b.Site.CreateProject(administrator, "project", "Project", Cancel)).AssertCommitted();
        var change = member switch
        {
            nameof(SitePayload.RetiredIncarnations) => await OwnRow(b),
            nameof(ProjectDeletePayload.ObservedWatermarks) => (await b.Site.Delete(administrator, project, Cancel)).Changes.Single(c => c.Entity == project).Id,
            _ => await Message(b, administrator),
        };
        var after = (await b.Site.CreateProject(administrator, "after", "After", Cancel)).AssertCommitted();
        var link = new AlteredChanges(new DirectLink(b.Site, DirectSite.SiteA), change, sent =>
        {
            var payload = JsonNode.Parse(sent.Payload!)!.AsObject();
            payload[member]!.AsArray().Add(null);
            return sent with { Payload = payload.ToJsonString() };
        });

        var pulled = await a.Site.Pull(DirectSite.SiteB, link, Cancel);

        Assert.Equal((1, ExchangeOutcome.Completed), (link.Altered, pulled.Outcome));
        var waiting = Assert.Single(await a.Read(r => r.Buffer(Cancel)));
        Assert.Equal((change, BufferReason.UnknownOperation), (waiting.ChangeId, waiting.Reason));
        Assert.NotNull(await a.Read(r => r.Find<ProjectRow>(after.Id, Cancel)));
    }

    private static async Task<ChangeId> Message(DirectSite site, EntityRef administrator)
    {
        var conversation = (await site.Site.CreateConversation(administrator, ConversationKind.General, "Title", null, Cancel)).AssertCommitted();
        var added = await site.Site.AddMessage(administrator, new MessageRequest(conversation.Id, MessageRole.User, "Text"), Cancel);
        return added.Changes.Single(c => c.Entity == added.AssertCommitted()).Id;
    }

    /// <summary>The change by which the site wrote its own row when it adopted.</summary>
    private static async Task<ChangeId> OwnRow(DirectSite site)
    {
        var stream = (await site.Read(r => r.Counter(Cancel)))!.Stream!.Value;
        for (var sequence = 1L; ; sequence++)
        {
            var row = await site.Read(r => r.ChangeAt(new Coordinates(stream.Site, stream.Incarnation, new Sequence(sequence)), Cancel));
            if (row!.EntityType == EntityKind.Site)
            {
                return row.Id;
            }
        }
    }
}
