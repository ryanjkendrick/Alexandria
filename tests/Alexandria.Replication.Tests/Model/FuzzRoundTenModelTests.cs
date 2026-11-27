using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the tenth round of the fuzzer of P0-17 showed wrong, one test for each, through the contract only. The histories are the fuzzer's own (reduced), step for step
// where the contract can express them; the seed is named at each test.
public sealed class FuzzRoundTenModelTests
{
    private static readonly TimeSpan NinetyOneDays = TimeSpan.FromSeconds(7862400);
    private static readonly TimeSpan PastTheBound = TimeSpan.FromHours(25);

    // ---- 134: G-8 -----------------------------------------------------------------------------------

    // Seed 2: A publishes a generation and B a set for it; each site adds a revision; 91 days pass and both collect the generation's chunks; A expunges its new revision, so the old one is current
    // again, and pulls B's set. The set waits at A for the chunks and B, asked, cannot supply them; but A has not derived the generation again, so nothing differs, and the alert that no site can
    // supply chunks with the recorded hash is not raised: that no site holds them is not enough (decision 56).
    [RuleFact("G-8")]
    public async Task F134_no_alert_of_unsupplied_chunks_without_a_derivation_here_that_gave_another_hash()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "embedder");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g24", "shape 24"))).Value;
        var generation = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk ex"))).Value;
        await w.Settle();
        var set = (await EmbedAssertCommitted(w, w.B, page.Revision, page.Page, generation.Generation, space)).Changes[0];
        var atA = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page.Page, page.Revision, "at the origin 30"))).Value;
        await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page.Page, page.Revision, "at the other 31"));
        await w.Elapse(NinetyOneDays);
        await w.RunJob(w.A, SiteJob.ChunkCollection);
        await w.RunJob(w.B, SiteJob.ChunkCollection);
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(atA), "reason 36"));

        await w.Pull(w.A, w.B, new PullSelection.Through(set));

        AssertSetup((await w.Replication(w.A)).Buffer.Any(e => e.Change.Id == set.Id && e.Reason == BufferReason.AwaitingGeneration), "B's set to wait at A for the generation's chunks");
        await AssertChunksNotHeld(w, w.B, generation.Generation, "setup: B collected the chunks too");
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.NoChunksWithRecordedHash);
    }

    // ---- 136: D-10 ----------------------------------------------------------------------------------

    // Seed 66: a page at B; A on a build that cannot read a page's purge; B expunges the page; the sites settle. A holds the page's creation and its revision as stubs and buffers the purge as
    // unknown. No time has passed, so nothing is yet owed about the stubs: the alert of the buffered purge names the purge alone. Once the bound has passed the stubs join it, as they would start
    // their own alert (decision 56).
    [RuleFact("D-10", "D-9")]
    public async Task F136_a_stub_joins_the_alert_of_a_buffered_purge_only_once_the_bound_has_passed()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        await w.Settle();
        var page = await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g20", "shape 20"));
        await w.SetBuild(w.A, Builds.Unknown(EntityKind.Page, OperationKind.Purge));
        var purge = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page.Value.Page), "reason 23"))).Changes[0];

        await w.Settle();

        AssertSetup((await w.Replication(w.A)).Buffer.Any(e => e.Change.Id == purge.Id && e.Reason == BufferReason.UnknownOperation), "the purge to wait at A as unknown");
        var stubs = page.Changes.Select(c => c.Id).ToHashSet();
        var early = Assert.Single((await w.Report(w.A)).AssertAlertActive(AlertKind.BufferedUnknown));
        Assert.Equal(purge.Id, Assert.Single(early.Changes).Id);

        await w.Elapse(PastTheBound);

        var late = Assert.Single((await w.Report(w.A)).AssertAlertActive(AlertKind.BufferedUnknown));
        Assert.Contains(late.Changes, c => c.Id == purge.Id);
        Assert.All(stubs, id => Assert.Contains(late.Changes, c => c.Id == id));
    }

    // ---- 140: D-4, the contract ------------------------------------------------------------------------

    // Seed 126: a page at B; A publishes a generation of its revision (A is not the origin); B pulls it. A local set at B carrying another text's hash would write no vector: step 6 applies only a
    // set of the row's hash, and B holds chunks only under it. It is refused as invalid, whoever published the row.
    [RuleFact("D-4", "G-8")]
    public async Task F140_a_local_set_carrying_another_texts_hash_is_refused_as_invalid_though_the_row_is_not_the_origins()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings))).Value;
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "embedder");
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g28", "shape 28"))).Value;
        await w.Settle();
        var generation = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk three"), 2, 1)).Value;
        await w.Pull(w.B, w.A);
        await AssertChunksHeld(w, w.B, generation.Generation, generation.OutputHash);

        var write = new PublishEmbeddings(w.B, w.Jobs, page.Revision, page.Page, generation.Generation, space) { EmbeddedOutputHash = GenerationOutput.Of(["another text 40"]), VectorSeed = 2 };

        (await w.Act(write)).AssertRefused(RefusalKind.Invalid);
        Assert.DoesNotContain((await w.Derived(w.B)).Embeddings.Values, e => e.Space == space);
    }

    // ---- 143: the contract ------------------------------------------------------------------------------

    // Seed 4: A publishes a generation of its own page, then derives the same generation again with another text. Nothing is published or stored; the outcome carries the hash of the text this
    // call derived, which is the hash any publication of that text gives, so the caller can see that it differs from the row's (decision 56).
    [RuleFact("G-8")]
    public async Task F143_a_derivation_with_another_text_returns_the_hash_of_the_text_it_derived()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g29", "shape 29"))).Value;
        var first = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk ex"))).Value;

        var again = await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk zed"));

        Assert.Empty(again.Changes);
        Assert.False(again.Value.ChunksStored);
        Assert.Equal(first.Generation, again.Value.Generation);
        Assert.NotEqual(first.OutputHash, again.Value.OutputHash);
        var other = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk zed"), 2, 1)).Value;
        AssertSetup(other.Generation != first.Generation, "the second tool chain to give another generation");
        Assert.Equal(other.OutputHash, again.Value.OutputHash);
    }

    // ---- 144: D-10, K-2 ---------------------------------------------------------------------------------

    // Seed 16 (its clock step taken as an elapse at B): B's clock runs 61 seconds ahead; B writes a message drawing on a page and expunges the page; A pulls the message's creation, which waits at A in the skew buffer; 31 days pass and A writes a page. A
    // message waiting in the buffer is not held: it has not been applied, and it is reported as deferred for skew. The bound of the redaction's alert runs from when the message was applied
    // (decision 56), so A raises no alert of a redaction no expunge accounts for.
    [RuleFact("D-10", "K-2", "T-4")]
    public async Task F144_a_message_waiting_in_the_skew_buffer_raises_no_alert_of_a_redaction()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        await w.Settle();
        await w.Clock(w.B, new ClockStep.Elapse(TimeSpan.FromSeconds(61))); // the fuzzer's history moves B's wall clock 61 seconds ahead; here B's clocks run on together, so that B may write.
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g83", "shape 83"))).Value;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.B, w.Admin, ConversationKind.General))).Value;
        var message = await w.ActAssertCommitted(new AddMessage(w.B, w.Admin, conversation, MessageRole.User, "draws 86")
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(page.Revision, page.Page)]),
        });
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page.Page), "reason 87"));
        await w.PullInOrder(w.A, w.B, message.Changes[0]);
        AssertSetup((await w.Replication(w.A)).Buffer.Any(e => e.Change.Id == message.Changes[0].Id && e.Reason == BufferReason.ClockSkew), "the message's creation to wait at A for skew");

        await w.Elapse(TimeSpan.FromSeconds(2678400));

        await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g91", "shape 91"));

        var report = await w.Report(w.A);
        report.AssertNoActiveAlert(AlertKind.RedactionWithoutExpunge);
        report.AssertAlertActive(AlertKind.ClockSkewDeferred);
    }
}
