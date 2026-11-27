using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// The product's side of the fuzzer's ninth round of P0-17, by the numbers of its report and the
// lead's rulings (decision 55).
public sealed class FuzzerRound9Tests
{
    // 132 (K-4, I-6), the fuzzer's history (seed 4): A deregisters B; B is restored beside its
    // running instance, rejoining, and its incarnation call meets the refusal, so its mark is
    // pending as for a peer out of reach; A is then restored, replacing its instance, from a backup
    // taken before the deregistration, so its rows hold B registered. Once the restored A answers,
    // the load goes on as for any peer that was out of reach: the restored B pulls from it, takes its
    // mark from the answer when its restore is completed, and opens.
    [Fact]
    public async Task Finding_132_a_restore_refused_as_deregistered_takes_its_mark_and_opens_once_its_peer_answers_again()
    {
        await using var w = await SpecWorld.TwoSites();
        var backupB = await w.TakeBackup(w.B);
        var backupA = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        var b2 = await w.Restore(new RestoreBackup(backupB) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false });
        AssertSetup(b2.Step == RestoreStep.Replaying && (await w.Replication(b2.Instance)).HighWaterMark.Count == 0, "the restored B to replay with its mark pending");
        var a2 = await w.Restore(new RestoreBackup(backupA) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true, OpenDegradedIfUnreachable = true });
        AssertSetup((await w.Act(new CompleteRestore(a2.Instance))).Step == RestoreStep.OpenDegraded, "the restored A to open degraded, the restored B being in maintenance");
        (await w.Pull(b2.Instance, a2.Instance)).AssertExchange(ExchangeResult.Completed);

        var completed = await w.Act(new CompleteRestore(b2.Instance));

        Assert.Equal(RestoreStep.Open, completed.Step);
        var replication = await w.Replication(b2.Instance);
        Assert.Equal(SiteMode.Open, replication.Mode);
        Assert.NotEmpty(replication.HighWaterMark);
    }

    // 122 and 135 (D-10; decisions 54 and 55): one alert for each origin. A expunges two revisions of
    // a page; B pulls their creations, which A serves as stubs, and not the purge; a month passes.
    // One alert of a stub that no purge accounts for stands, naming A, and holds both stubs.
    [Fact]
    public async Task Ruling_the_alert_of_stubs_no_purge_accounts_for_is_one_for_each_origin_holding_every_stub()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "text"))).Value;
        var first = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page.Page, page.Revision, "stubbed one"));
        var second = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page.Page, first.Value, "stubbed two"));
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(first.Value, second.Value), "reason"));
        await w.PullInOrder(w.B, w.A, first.Changes[0], second.Changes[0]);

        await w.Elapse(TimeSpan.FromDays(31));

        var alert = Assert.Single((await w.Report(w.B)).AssertAlertActive(AlertKind.StubWithoutPurge));
        Assert.Equal(siteA, alert.Origin);
        Assert.Equal(new[] { first.Changes[0].Id, second.Changes[0].Id }.Order(), alert.Changes.Select(c => c.Id).Order());
        Assert.Contains(first.Value, alert.Subjects);
        Assert.Contains(second.Value, alert.Subjects);
    }

    // 135 (D-10, X-7; decision 55): one alert for each origin. A writes two messages that cite a page
    // as a prompt source and expunges the page; B pulls the messages' creations, which A serves
    // redacted, and not the purge; two days pass. One alert of a redaction that no expunge accounts
    // for stands, naming A, and holds both messages.
    [Fact]
    public async Task Ruling_the_alert_of_redactions_no_expunge_accounts_for_is_one_for_each_origin_holding_every_message()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "cited"))).Value;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        var sources = new ValueList<PromptSource>([new PromptSource(page.Revision, page.Page)]);
        var one = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "one") { PromptSources = sources });
        var two = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "two") { PromptSources = sources });
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page.Page), "reason"));
        await w.PullInOrder(w.B, w.A, one.Changes[0], two.Changes[0]);

        await w.Elapse(TimeSpan.FromDays(2));

        var alert = Assert.Single((await w.Report(w.B)).AssertAlertActive(AlertKind.RedactionWithoutExpunge));
        Assert.Equal(siteA, alert.Origin);
        Assert.Contains(one.Value, alert.Subjects);
        Assert.Contains(two.Value, alert.Subjects);
        Assert.Equal(2, alert.Changes.Count);
    }

    // 129 (G-5, G-6; decision 55): a generation is semantically active in a space only while its
    // source is embeddable there, whether or not the reconciler has yet removed its vectors. A
    // embeds its page's generation; the revision is then superseded, or the page deleted: the
    // vectors are still held, and nothing is selected. A deleted page restored is selected again.
    [Theory]
    [InlineData("superseded")]
    [InlineData("deleted")]
    public async Task Ruling_a_source_that_is_not_embeddable_selects_no_generation_though_its_vectors_are_held(string why)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("one", "two"))).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g.Generation, d.Space);
        var key = new SourceInSpace(d.Revision, d.Space);
        AssertSetup((await w.Derived(w.A)).SemanticallyActive.ContainsKey(key), "the generation to be selected while its source is embeddable");

        if (why == "superseded")
        {
            await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "edit"));
        }
        else
        {
            await w.ActAssertCommitted(new Delete(w.A, w.Admin, d.Page));
        }

        Assert.Equal(2, (await VectorsOf(w, w.A, d.Space, g.OutputHash)).Count);
        Assert.False((await w.Derived(w.A)).SemanticallyActive.ContainsKey(key), $"G-5: a {why} source selects nothing.");
        if (why == "deleted")
        {
            await w.ActAssertCommitted(new Restore(w.A, w.Admin, d.Page));
            Assert.Equal(g.Generation, (await w.Derived(w.A)).SemanticallyActive[key]);
        }
    }

    // 129 (G-6; decision 55), for what a site keeps: a generation is kept as semantically active only
    // while its source is embeddable. A embeds g1 of its page and publishes g2, which is lexically
    // active and not embedded; the page is deleted and 91 days pass. Chunk collection, before any run
    // of the reconciler, collects g1 with its vectors, as neither lexically nor semantically active
    // since the delete.
    [Fact]
    public async Task Ruling_chunk_collection_does_not_keep_a_generation_as_semantically_active_once_its_source_is_not_embeddable()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("one", "two"), extractor: 1)).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g1.Generation, d.Space);
        await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("one", "three"), extractor: 2);
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, d.Page));
        await w.Elapse(TimeSpan.FromDays(91));

        var collected = await w.RunJob(w.A, SiteJob.ChunkCollection);

        Assert.Contains(g1.Generation, collected.GenerationsCollected);
        Assert.Empty(await VectorsOf(w, w.A, d.Space, g1.OutputHash));
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
