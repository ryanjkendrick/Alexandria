using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_9;

// Rule R-5 (history is immutable: a second write to a row of user history is rejected). The replay
// of a row's own creation, also R-5, is in SeedCatchUpTests (C-109); the fault and the reused
// coordinates the coverage sketch lists under C-058 are D-7's and are in ApplyTests (C-054).
// Cases: C-058 (R-5).
public sealed class HistoryTests
{
    [CaseTheory("C-058", "R-5")]
    [InlineData("revision")]
    [InlineData("message")]
    [InlineData("audit event")]
    [InlineData("document version")]
    public async Task C058_a_second_write_to_a_row_of_user_history_is_rejected_and_the_row_is_unchanged(string history)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var revision = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "second text"));
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        var message = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.User, "question"));
        var audit = await w.ActAssertCommitted(new WriteAuditEvent(w.A, w.Admin, AuditClass.Activity, "viewed") { Target = page });
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Doc", "doc.txt", "v0"))).Value;
        var version = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, document.Document, document.Version, "v1") { FileName = "doc.txt" });
        await w.Settle();

        var (creation, row) = history switch
        {
            "revision" => (revision.Changes[0], revision.Value),
            "message" => (message.Changes[0], message.Value),
            "audit event" => (audit.Changes[0], audit.Value),
            _ => (version.Changes[0], version.Value),
        };
        var before = await w.Registers(w.B);

        var report = await w.DeliverForged(w.B, creation, new Forgery.SecondWrite());

        var delivered = Assert.Single(report.Delivered);
        delivered.Disposition.AssertDisposition(ChangeDisposition.Rejected(RejectionReason.SecondWrite), $"a second write to the {history}");
        Assert.Contains((await w.Report(w.B)).AssertAlertActive(AlertKind.ChangeRejected), a => a.Changes.Contains(delivered.Change));
        var after = await w.Registers(w.B);
        Assert.Equal(RowOf(before, row), RowOf(after, row));
        Assert.Equal(before, after);
    }

    private static object RowOf(RegisterState registers, EntityRef row) =>
        registers.Revisions.TryGetValue(row.Id, out var revision) ? revision
        : registers.Messages.TryGetValue(row.Id, out var message) ? message
        : registers.AuditEvents[row.Id];
}
