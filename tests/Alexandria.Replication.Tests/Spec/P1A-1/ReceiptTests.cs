using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Product;
using Alexandria.Simulation.Hosting;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// The audit class on a receipt (decision 115; question 20 of P1A-1-decisions.md): the class of the event
// wherever the receipt of an audit event is written, which is by a local write, by a received change and by
// the load of a seed; and nothing on the receipt of a delete record or a redacted message. The columns are
// read as they are stored and compared with the events' own.
public sealed class ReceiptTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [SubjectTheory(Subjects.AuditClassOfReceipt, "K-2", "K-3", "115", ProductOnly = true)]
    [InlineData("local")]
    [InlineData("received")]
    [InlineData("seeded")]
    public async Task The_receipt_of_an_audit_event_has_the_class_of_the_event(string path)
    {
        await using var w = await SliceWorld.Create();
        (await w.Site.WriteAuditEvent(w.Administrator, AuditClass.Activity, "looked", null, Cancel)).AssertCommitted();
        (await w.Site.WriteAuditEvent(w.Administrator, AuditClass.Administrative, "changed", null, Cancel)).AssertCommitted();
        await w.Peer.PullFrom(w.Direct);
        await using var seeded = await w.Peer.NewInstance();
        if (path == "seeded")
        {
            await seeded.Site.LoadSeed((await w.Site.ExportSeed(Cancel)).Seed!, new DirectLink(w.Site, DirectSite.SiteB), Cancel);
        }

        var site = path switch { "local" => w.Direct, "received" => w.Peer, _ => seeded };
        var events = await site.Read(r => r.All<AuditEventRow>(Cancel));
        Assert.Contains(events, e => e.Class == AuditClass.Activity);
        Assert.Contains(events, e => e.Class == AuditClass.Administrative);
        foreach (var auditClass in new[] { AuditClass.Activity, AuditClass.Administrative })
        {
            // How the class is stored is the engine's choice, and is the same on both rows.
            var action = events.First(e => e.Class == auditClass).Action;
            var stored = (await Query(site, $"SELECT DISTINCT \"Class\" FROM \"AuditEvent\" WHERE \"Action\" = '{action}'")).Single();
            foreach (var one in events.Where(e => e.Class == auditClass))
            {
                Assert.Equal([stored], await Query(site, $"SELECT \"AuditClass\" FROM \"Receipt\" WHERE \"Key\" = '{ReceiptKeys.Audit(one.Id)}'"));
            }
        }
    }

    [SubjectFact(Subjects.AuditClassOfReceipt, "K-2", "115", ProductOnly = true)]
    public async Task The_receipt_of_a_delete_record_has_no_class()
    {
        await using var w = await SliceWorld.Create();
        await w.Peer.PullFrom(w.Direct);
        foreach (var site in new[] { w.Direct, w.Peer })
        {
            // The world has deleted one page, and every other receipt is of an audit event.
            var audits = (await site.Read(r => r.All<AuditEventRow>(Cancel))).Select(e => ReceiptKeys.Audit(e.Id)).ToHashSet();
            var others = (await Query(site, "SELECT \"Key\", \"AuditClass\" FROM \"Receipt\"")).Where(r => !audits.Contains(r[..r.LastIndexOf('|')])).ToList();
            Assert.EndsWith("|null", Assert.Single(others), StringComparison.Ordinal);
        }
    }

    // A site keeps such a receipt of a message that reaches it redacted already, here in a seed.
    [SubjectFact(Subjects.AuditClassOfReceipt, "X-7", "D-10", "115", ProductOnly = true)]
    public async Task The_receipt_of_a_redacted_message_has_no_class()
    {
        await using var w = await SliceWorld.Create();
        var conversation = (await w.Site.CreateConversation(w.Administrator, ConversationKind.Documents, "Conversation", null, Cancel)).AssertCommitted();
        var message = (await w.Site.AddMessage(
            w.Administrator,
            new MessageRequest(conversation.Id, MessageRole.User, "A question about the page")
            {
                PromptSources = [new PromptSourceRecord(new EntityRef(EntityKind.PageRevision, w.Revision), w.Page)],
            },
            Cancel)).AssertCommitted();
        (await w.Site.Expunge(w.Administrator, [w.Page], "asked for", Cancel)).AssertCommitted();
        await using var seeded = await w.Peer.NewInstance();
        await seeded.Site.LoadSeed((await w.Site.ExportSeed(Cancel)).Seed!, new DirectLink(w.Site, DirectSite.SiteB), Cancel);
        Assert.True((await seeded.Read(r => r.Find<MessageRow>(message.Id, Cancel)))!.IsRedacted, "Setup: the message was expected to be redacted in the seed.");

        Assert.Equal(["null"], await Query(seeded, $"SELECT \"AuditClass\" FROM \"Receipt\" WHERE \"Key\" = '{message.Id}'"));
    }

    private static Task<IReadOnlyList<string>> Query(DirectSite site, string sql) => RawDatabase.Query(site.ConnectionString, TestDatabases.OnPostgreSql, sql);
}
