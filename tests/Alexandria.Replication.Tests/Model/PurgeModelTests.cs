using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Model;

// Rules D-10 (the bound covers a redaction taken from a received change that no expunge accounts
// for, and a purge that waits in the buffer takes the redaction into its own report), K-1 (such a
// row is kept), X-6 (the purge of a revision whose row went with its page, and whose changes have
// since been pruned, is built from what the site recorded when it removed the row) and X-7 (an
// expunge that stops keeps what it committed). Alert RedactionWithoutExpunge (D-10).
//
// Unless a test says otherwise, 91 days are elapsed on every clock (past the 90-day minimum age).
public sealed class PurgeModelTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);
    private static readonly TimeSpan BeforeTheBound = TimeSpan.FromHours(23);
    private static readonly TimeSpan PastTheBound = TimeSpan.FromHours(25);

    // ---- D-10: a redaction no expunge accounts for -------------------------------------------------

    // A expunges the page a message drew on, and serves the message already redacted. B takes the
    // message and not the purge: 23 hours later nothing is reported; 25 hours later B reports the
    // message, with its prompt source and its creation, and the report stands until the purge
    // arrives, which accounts for the redaction.
    [RuleFact("D-10", "X-7")]
    public async Task D10_a_redacted_message_that_no_expunge_accounts_for_is_reported_after_the_bound_until_the_purge_arrives()
    {
        await using var w = await SpecWorld.TwoSites();
        var written = await WriteAndExpungeAssertCommitted(w);
        (await w.PullThrough(w.B, w.A, written.Message)).Got(written.Message).AssertDisposition(ChangeDisposition.Applied, "the redacted message at B");
        AssertSetup((await w.Registers(w.B)).Messages[written.Row.Id].IsRedacted, "the message to be stored redacted at B");
        AssertSetup(!(await w.Registers(w.B)).PurgeSet.ContainsKey(written.Page.Id), "B not to hold the purge");

        await w.Elapse(BeforeTheBound);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.RedactionWithoutExpunge);

        await w.Elapse(PastTheBound - BeforeTheBound);
        var alerts = (await w.Report(w.B)).AssertAlertActive(AlertKind.RedactionWithoutExpunge);
        Assert.Contains(alerts.SelectMany(a => a.Subjects), s => s == written.Source);
        Assert.Contains(alerts.SelectMany(a => a.Changes), c => c.Id == written.Message.Id);
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.RedactionWithoutExpunge);

        await w.Pull(w.B, w.A);
        Assert.True((await w.Registers(w.B)).PurgeSet[written.Page.Id].Expunge is not null, "setup: the expunge reached B");
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.RedactionWithoutExpunge);
    }

    // The same, but B's build does not know the purge: it waits in B's buffer, and the message is
    // reported with it, in the report of buffered unknown changes, and not on its own.
    [RuleFact("D-10", "D-9")]
    public async Task D10_while_a_purge_naming_a_source_waits_in_the_buffer_the_redacted_message_is_reported_with_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var written = await WriteAndExpungeAssertCommitted(w);
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Page, OperationKind.Purge));
        var pull = await w.Pull(w.B, w.A);
        pull.Got(written.Message).AssertDisposition(ChangeDisposition.Applied, "the redacted message at B");
        AssertSetup((await w.Replication(w.B)).Buffer.Any(e => e.Reason == BufferReason.UnknownOperation), "the purge to wait in B's buffer as unknown");

        await w.Elapse(PastTheBound);

        var report = await w.Report(w.B);
        report.AssertNoActiveAlert(AlertKind.RedactionWithoutExpunge);
        Assert.Contains(report.AssertAlertActive(AlertKind.BufferedUnknown).SelectMany(a => a.Changes), c => c.Id == written.Message.Id);
    }

    // ---- K-1: a redaction that no expunge accounts for is kept -------------------------------------

    [RuleFact("K-1", "D-10")]
    public async Task K1_the_creation_of_a_redacted_message_that_no_expunge_accounts_for_is_kept_whatever_its_age_and_pruned_once_it_is_accounted_for()
    {
        await using var w = await SpecWorld.TwoSites();
        var written = await WriteAndExpungeAssertCommitted(w);
        await w.PullThrough(w.B, w.A, written.Message);
        await w.Elapse(PastTheAge);

        Assert.DoesNotContain((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == written.Message.Id);
        Assert.NotNull(await w.StoredChange(w.B, written.Message));

        await w.Pull(w.B, w.A);
        Assert.Contains((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == written.Message.Id);
    }

    // ---- X-6: the purge of a revision whose row is gone --------------------------------------------

    // A adds a second revision to a page and expunges the page. The rows go with it, and 91 days
    // later the changes are pruned at both sites. A then expunges the revision alone, which it can
    // only do from what it recorded when it removed the row; B ends with the same purge row.
    [RuleFact("X-6", "X-7")]
    public async Task X6_a_revision_whose_row_and_changes_are_gone_with_its_page_can_still_be_expunged()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var added = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "second"));
        await w.Settle();
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "page removed"));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        await w.RunJob(w.B, SiteJob.ChangeLogPruning);
        AssertSetup(await w.StoredChange(w.A, added.Last()) is null, "the revision's change to be pruned at A");
        AssertSetup(!(await w.Registers(w.A)).Revisions.ContainsKey(added.Value.Id), "the revision's row to have gone with the page at A");

        var outcome = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(added.Value), "the revision too"));

        Assert.Equal([added.Value], outcome.Value.Purged);
        var held = (await w.Registers(w.A)).PurgeSet[added.Value.Id];
        Assert.NotNull(held.Stub);
        Assert.Equal(page, held.Stub!.Graph.Owner);
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
        Assert.True((await w.Registers(w.B)).PurgeSet.ContainsKey(added.Value.Id), "the purge reached B");
    }

    // A site that never held the revision refuses the expunge as of something it never held.
    [RuleFact("X-6", "X-7")]
    public async Task X6_an_expunge_of_a_revision_the_site_never_held_is_refused_and_writes_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var never = new EntityRef(EntityKind.PageRevision, new EntityId(Guid.Parse("0190a000-0000-7000-8000-0000000017a1")));
        var before = (await w.Log(w.A)).Changes.Count;

        (await w.Act(new Expunge(w.A, w.Admin, ExpungeTarget.Of(never), "never held"))).AssertRefused(RefusalKind.Invalid);

        Assert.Equal(before, (await w.Log(w.A)).Changes.Count);
    }

    // ---- helpers ---------------------------------------------------------------------------------

    private sealed record Written(EntityRef Page, EntityRef Source, EntityRef Row, ChangeRef Message);

    /// <summary>A page with a revision and a message that drew on it, written and settled at A; then the page expunged at A, and not pulled.</summary>
    private static async Task<Written> WriteAndExpungeAssertCommitted(SpecWorld w)
    {
        await w.Settle();
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        await w.Settle();
        var message = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "answer")
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(revision, page)]),
        });
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed at A"));
        return new Written(page, revision, message.Value, message.Last());
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the world did not reach the state the test arranged.");
}
