using System.Text.Json.Nodes;
using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.P1A_1;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// When a set that waits for its generation is judged (decisions 139 and 141; D-4, D-5, X-4): at its own turn in a judging of the buffer, after the last round of the part in which
// the turn came, and when a generation of its source is published, embedded or collected; at no other moment. These run on the model alone, whichever implementation the run
// selects.
public sealed class WaitingSetModelTests
{
    private const string Reason = "asked to";

    private static readonly ChangeType s_pagePurge = new(EntityKind.Page, OperationKind.Purge);

    private static readonly ChangeType s_set = new(EntityKind.EmbeddingSet, OperationKind.PublishEmbeddings);

    private static readonly ChangeType s_publication = new(EntityKind.DerivationGeneration, OperationKind.PublishGeneration);

    // D-5: "Each change has one turn in that order." The purge of a page waits as unknown, and after it in the order a set on the page's revision for its generation. B retires the
    // set's space, which would discard the set at step 3 of D-4, and its build is raised. The next handshake gives the purge its turn first, and the set is then of a purged entity.
    [RuleFact("D-5", "D-4", "X-4", "X-2")]
    public async Task D5_a_set_after_the_purge_of_its_page_is_a_no_op_whatever_has_become_of_its_space()
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A, "other");
        await w.Settle();
        await w.SetBuild(w.B, Unknown(s_pagePurge));
        var set = await SetThatWaits(w, d, revision, page);
        var purge = await Purged(w, page);
        await w.Pull(w.B, w.A);
        AssertSetup(purge.Coordinates.Sequence < set.Coordinates.Sequence, "the purge to come before the set in the order");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Retired));
        await w.SetBuild(w.B, SiteBuild.Current);
        await AssertWaits(w, set);
        (await w.Replication(w.B)).AssertBufferHolds(purge, BufferReason.UnknownOperation);

        await w.Handshake(w.B, w.A);

        (await w.Disposition(w.B, purge)).AssertDisposition(ChangeDisposition.Applied, "the purge, at its turn");
        (await w.Disposition(w.B, set)).AssertDisposition(ChangeDisposition.NoOpPurged, "the set, whose page is purged when its turn comes");
        (await w.Replication(w.B)).AssertBufferEmpty();
    }

    // A set waits for its generation, whose publication B cannot read. A batch brings a later revision of its source, which discards the set at step 4 of D-4: at its turn, which is
    // in the next judging of the buffer, and not in the transaction that brought the revision.
    [RuleFact("D-5", "D-4")]
    public async Task D5_a_set_whose_source_a_batch_supersedes_waits_for_its_turn_in_the_next_exchange()
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        await w.SetBuild(w.B, Unknown(s_publication));
        var published = await Forging.PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Forging.ChunksOf("text"));
        var set = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, published.Value.Generation, d.Space)).Changes[0];
        await w.Pull(w.B, w.A);
        await AssertWaits(w, set);
        var later = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "later"));

        await w.Pull(w.B, w.A);

        (await w.Disposition(w.B, later.Changes[0])).AssertDisposition(ChangeDisposition.Applied, "the later revision");
        await AssertWaits(w, set);

        (await w.Handshake(w.B, w.A)).FromBufferOf(set).AssertDisposition(ChangeDisposition.Discarded(4), "the set, at its turn");
    }

    // X-4: a released purge is committed "alone, with what waited only for the entity it puts in the purge set". In the order stand the purge of a page, a set of a second page for its
    // generation, and the purge of a third. B retires the set's space and learns of purges. The set has its turn between the two, in a part of its own, and is judged at its end.
    [RuleTheory("X-4", "D-5", "D-4")]
    [InlineData("the first purge")]
    [InlineData("the set")]
    [InlineData("the second purge")]
    public async Task X4_a_set_whose_turn_comes_between_two_purges_is_judged_in_the_transaction_of_neither(string stopsAt)
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var (project, first, _) = await w.CreateProjectWithPageAssertCommitted(w.A, "other");
        var third = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Third", "text"))).Value.Page;
        await w.Settle();
        await w.SetBuild(w.B, Unknown(s_pagePurge, s_publication));
        var purge = await Purged(w, first);
        var published = await Forging.PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Forging.ChunksOf("text"));
        var set = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, published.Value.Generation, d.Space)).Changes[0];
        var last = await Purged(w, third);
        await w.Pull(w.B, w.A);
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Retired));
        await w.SetBuild(w.B, Unknown(s_publication));
        await AssertWaits(w, set);
        ChangeRef[] inOrder = [purge, set, last];
        var settled = stopsAt == "the first purge" ? 1 : stopsAt == "the set" ? 2 : 3;

        var stopped = await w.Act(new Interrupted<DeliveryReport>(
            new Pull(w.B, w.A, new PullSelection.HandshakeOnly()), w.B, new Moment.Settled(inOrder[settled - 1]), new Interruption.Stop()));

        Assert.NotEqual(MomentReached.Never, stopped.Moment);
        await w.StartInstance(w.B);
        ChangeDisposition[] expected = [ChangeDisposition.Applied, ChangeDisposition.Discarded(3), ChangeDisposition.Applied];
        for (var i = 0; i < inOrder.Length; i++)
        {
            Assert.Equal(i < settled ? expected[i] : null, await w.Disposition(w.B, inOrder[i]));
        }

        await w.Handshake(w.B, w.A);
        for (var i = 0; i < inOrder.Length; i++)
        {
            Assert.Equal(expected[i], await w.Disposition(w.B, inOrder[i]));
        }
    }

    // X-4, D-9: the same where B's new build no longer reads the set. It waits for its generation until its turn, which is in a part of its own, and as unknown from then on.
    [RuleTheory("X-4", "D-5", "D-9")]
    [InlineData(1, BufferReason.AwaitingGeneration)]
    [InlineData(2, BufferReason.UnknownOperation)]
    public async Task X4_a_set_that_the_build_no_longer_reads_waits_for_its_generation_until_its_turn_and_as_unknown_from_then_on(int purges, BufferReason reason)
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var (project, first, _) = await w.CreateProjectWithPageAssertCommitted(w.A, "other");
        var third = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Third", "text"))).Value.Page;
        await w.Settle();
        await w.SetBuild(w.B, Unknown(s_pagePurge, s_publication));
        ChangeRef[] inOrder = [await Purged(w, first), default!];
        var published = await Forging.PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Forging.ChunksOf("text"));
        var set = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, published.Value.Generation, d.Space)).Changes[0];
        inOrder[1] = await Purged(w, third);
        await w.Pull(w.B, w.A);
        await w.SetBuild(w.B, Unknown(s_publication, s_set));

        await w.Act(new Interrupted<DeliveryReport>(
            new Pull(w.B, w.A, new PullSelection.HandshakeOnly()), w.B, new Moment.Settled(inOrder[purges - 1]), new Interruption.Stop()));

        await w.StartInstance(w.B);
        Assert.Equal(purges == 1, await w.Disposition(w.B, inOrder[1]) is null);
        (await w.Replication(w.B)).AssertBufferHolds(set, reason);
    }

    // D-4: "every set buffered for a source is judged again whenever a generation of that source is published, embedded or collected at the site". Of that source, and not of another. A
    // set waits at B, which retires its space: a judging would now discard it at step 3, and the retirement is none. Each of the three, of the set's own source, judges it.
    [RuleTheory("D-4", "D-5")]
    [InlineData("published", true)]
    [InlineData("published", false)]
    [InlineData("embedded", true)]
    [InlineData("embedded", false)]
    [InlineData("collected", true)]
    [InlineData("collected", false)]
    public async Task D4_a_waiting_set_is_judged_when_a_generation_of_its_source_is_published_embedded_or_collected(string what, bool ofItsSource)
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, OtherSpaceSpec, "Other");
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A, "other");
        var (_, another, revisionOfAnother) = await w.CreateProjectWithPageAssertCommitted(w.A, "another");
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Warming));
        var set = await SetThatWaits(w, d, revision, page);
        await w.Cut(w.A, w.B);
        var (source, root) = ofItsSource ? (revision, page) : (revisionOfAnother, another);
        await Published(1);
        var second = await Published(2);
        await w.RunJob(w.B, SiteJob.ChunkCollection);
        await w.Elapse(TimeSpan.FromDays(91));
        await AssertWaits(w, set);
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Retired));
        await AssertWaits(w, set);

        switch (what)
        {
            case "published":
                await Published(3);
                break;
            case "embedded":
                await EmbedAssertCommitted(w, w.B, source, root, second, space);
                break;
            default:
                Assert.Single((await w.RunJob(w.B, SiteJob.ChunkCollection)).GenerationsCollected);
                break;
        }

        if (ofItsSource)
        {
            (await w.Disposition(w.B, set)).AssertDisposition(ChangeDisposition.Discarded(3), $"the set, as a generation of its source is {what}");
            return;
        }

        await AssertWaits(w, set);
        await w.Heal(w.A, w.B);
        await w.Handshake(w.B, w.A);
        (await w.Disposition(w.B, set)).AssertDisposition(ChangeDisposition.Discarded(3), "the set, at its turn");

        async Task<EntityRef> Published(int extractor) =>
            (await Forging.PublishAssertCommitted(w, w.B, source, root, d.Configuration, Forging.ChunksOf("text"), extractor: extractor)).Value.Generation;
    }

    // The same of what another site sends. The publication that a set waits for comes in a batch: the set is judged at the end of that transaction (D-5), and not only at its turn in the
    // next exchange.
    [RuleFact("D-4", "D-5")]
    public async Task D4_a_waiting_set_is_judged_in_the_batch_that_brings_the_publication_it_waits_for()
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A, "other");
        await w.Settle();
        var set = await SetThatWaits(w, d, revision, page);
        var published = (await w.Log(w.A)).Changes.Single(c => c.Envelope.Operation == OperationKind.PublishGeneration).Ref;

        var pulled = await w.PullThrough(w.B, w.A, published);

        pulled.Got(published).AssertDisposition(ChangeDisposition.Applied, "the publication");
        pulled.FromBufferOf(set).AssertDisposition(ChangeDisposition.Applied, "the set that waited for it");
    }

    // And a received set that is applied as it arrives embeds a generation: the set of a lower one, whose publication has not come, ends at step 5 of D-4 in the same transaction.
    [RuleFact("D-4", "D-5", "P-8")]
    public async Task D4_a_waiting_set_is_judged_when_the_set_of_a_higher_generation_arrives()
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A, "other");
        await w.Settle();
        var set = await SetThatWaits(w, d, revision, page);
        var higher = await Forging.PublishAssertCommitted(w, w.A, revision, page, d.Configuration, Forging.ChunksOf("text"), extractor: 10);
        var embedded = await EmbedAssertCommitted(w, w.A, revision, page, higher.Value.Generation, d.Space);
        await w.DeliverForged(w.B, higher.Changes[0], new Forgery.OtherCoordinates());
        await AssertWaits(w, set);

        var report = await w.DeliverForged(w.B, embedded.Changes[0], new Forgery.OtherCoordinates());

        Assert.Single(report.Delivered).AssertDisposition(ChangeDisposition.Applied, "the set of the higher generation");
        report.FromBufferOf(set).AssertDisposition(ChangeDisposition.Discarded(5), "the set of the lower one");
    }

    // D-4, G-8: a set that waits for "the chunks of the lexically active generation not yet held here" waits "until that changes": it is judged in the pull that fetches them. B is
    // seeded from a seed whose chunks of the generation are at fault, so it holds the row without them.
    [RuleFact("D-4", "G-8")]
    public async Task D4_a_waiting_set_is_judged_when_the_chunks_it_waits_for_are_fetched()
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var chunks = Forging.ChunksOf("text");
        var generation = (await Forging.PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, chunks)).Value.Generation;
        var original = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, generation, d.Space)).Changes[0];
        var load = await w.SeedFrom(await w.Act(new ForgeSeed(await w.ExportSeed(w.A), generation, chunks.With(ChunkFault.RefusedText))), w.B);
        AssertSetup(load.ChunkSetsAtFault.Contains(generation), "B#2 to hold the generation's row without its chunks");
        await w.ActAssertCommitted(new SetEmbeddingRole(load.Instance, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Active));
        var set = Assert.Single((await w.DeliverForged(load.Instance, original, new Forgery.OtherCoordinates())).Delivered).AssertBuffered(BufferReason.AwaitingGeneration, "the set").Change;

        var pulled = await w.Pull(load.Instance, w.A);

        Assert.Contains(generation, pulled.ChunkSetsObtained);
        pulled.FromBufferOf(set).AssertDisposition(ChangeDisposition.Applied, "the set, whose chunks are here");
    }

    // D-4: "... or that the site derived once more a generation whose chunks it holds judges it only when its turn comes". B retires the set's space, which would discard the set, and
    // derives again a generation of the set's source that it published itself. At a build that no longer reads the set, it is not judged as unknown by it either.
    [RuleTheory("D-4", "D-5", "G-8", "D-9")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task D4_a_derivation_of_a_generation_whose_chunks_are_held_judges_no_set(bool reads)
    {
        await using var w = await ModelWorld();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var set = await SetThatWaits(w, d, d.Revision, d.Page);
        await Forging.PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Forging.ChunksOf("text"));
        await AssertWaits(w, set);
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Retired));
        await w.SetBuild(w.B, reads ? SiteBuild.Current : Unknown(s_set));

        var again = await Forging.PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Forging.ChunksOf("text"));

        Assert.Equal((0, false), (again.Changes.Count, again.Value.ChunksStored)); // G-8: "chunks it already holds stay as they are", and nothing is stored.
        await AssertWaits(w, set);
    }

    // R-5, and the contract on SecondWrite: it writes "other content to the row the original created". What it gives keeps the form of the creation, and differs in one text that the
    // row shows, so that a site that rejected the change and wrote it all the same would be seen to.
    [RuleTheory("R-5", "D-7")]
    [InlineData("revision", "Content")]
    [InlineData("message", "Content")]
    [InlineData("redacted message", "Role")]
    [InlineData("audit event", "Action")]
    [InlineData("document version", "FileName")]
    public async Task R5_a_forged_second_write_says_something_else_in_the_form_of_the_creation(string history, string member)
    {
        await using var w = await ModelWorld();
        var (project, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Doc", "doc.txt", "v0"))).Value;
        var creation = (history switch
        {
            "revision" => (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "second"))).Changes,
            "audit event" => (await w.ActAssertCommitted(new WriteAuditEvent(w.A, w.Admin, AuditClass.Activity, "viewed") { Target = page })).Changes,
            "document version" => (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, document.Document, document.Version, "v1") { FileName = "doc.txt" })).Changes,
            _ => (await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.User, "question")
            {
                PromptSources = new ValueList<PromptSource>([new PromptSource(first, page)]),
            })).Changes,
        })[0];
        if (history == "redacted message")
        {
            await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason));
        }

        await w.Settle();
        var original = Body((await w.StoredChange(w.A, creation))!);
        AssertSetup(original.ContainsKey("Redacted") == (history == "redacted message"), "the creation in the form asked for");

        var forged = Assert.Single((await w.DeliverForged(w.B, creation, new Forgery.SecondWrite())).Delivered);

        forged.Disposition.AssertDisposition(ChangeDisposition.Rejected(RejectionReason.SecondWrite), "a second write");
        var second = Body((await w.StoredChange(w.B, forged.Change))!);
        Assert.Equal(original.Select(m => m.Key), second.Select(m => m.Key));
        Assert.Equal([member], original.Where(m => !JsonNode.DeepEquals(m.Value, second[m.Key])).Select(m => m.Key));

        static JsonObject Body(StoredChange change) => (JsonObject)JsonNode.Parse(change.Envelope.Payload!)!;
    }

    // The contract: "defined for a creation of a row of user history ... tests and generators forge it from nothing else". One that cannot say something else is thrown, and no
    // delivery of what the row says already passes for it.
    [RuleFact("R-5")]
    public async Task R5_a_second_write_that_would_say_nothing_else_is_a_fault_of_the_test()
    {
        await using var w = await ModelWorld();
        var label = await Forging.LabelAssertCommitted(w, w.A, "tag");

        await Assert.ThrowsAnyAsync<ArgumentException>(() => w.DeliverForged(w.B, label, new Forgery.SecondWrite()));
    }

    /// <summary>A copy at B of the set of a generation that A published and B has not received, under coordinates above all that A's stream reaches.</summary>
    private static async Task<ChangeRef> SetThatWaits(SpecWorld w, DerivedWorld d, EntityRef revision, EntityRef page)
    {
        var published = await Forging.PublishAssertCommitted(w, w.A, revision, page, d.Configuration, Forging.ChunksOf("text"), extractor: 9);
        var set = (await EmbedAssertCommitted(w, w.A, revision, page, published.Value.Generation, d.Space)).Changes[0];
        var copy = Assert.Single((await w.DeliverForged(w.B, set, new Forgery.OtherCoordinates())).Delivered).Change;
        await AssertWaits(w, copy);
        return copy;
    }

    /// <summary>The purge of a page that A expunges.</summary>
    private static async Task<ChangeRef> Purged(SpecWorld w, EntityRef page)
    {
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason));
        return (await w.Log(w.A)).Changes.Single(c => c.Envelope.Operation == OperationKind.Purge && c.Envelope.EntityId == page.Id).Ref;
    }

    private static async Task AssertWaits(SpecWorld w, ChangeRef set) => (await w.Replication(w.B)).AssertBufferHolds(set, BufferReason.AwaitingGeneration);

    private static SiteBuild Unknown(params ChangeType[] types) => SiteBuild.Current with { UnknownChangeTypes = new ValueSet<ChangeType>(types) };

    private static async Task<SpecWorld> ModelWorld() =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
