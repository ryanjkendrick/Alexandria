using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the eighth round of the fuzzer of P0-17 showed wrong, one test for each, through the contract only.
// The histories are the fuzzer's own (reduced), step for step; the seed is named at each test.
public sealed class FuzzRoundEightModelTests
{
    // ---- 122: D-10, decision 54 -----------------------------------------------------------------------

    // Seed 32: A adds a second revision to a page and expunges it; B pulls the revision's creation, which A serves as a stub, and not the purge; a month passes. The alert of
    // a stub that no purge accounts for names the origin of the stub's change.
    [RuleFact("D-10", "X-2")]
    public async Task F122_the_alert_of_a_stub_that_no_purge_accounts_for_names_the_origin_of_the_stubs_change()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g48", "shape 48"))).Value;
        var revision = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page.Page, page.Revision, "stubbed 49"));
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(revision.Value), "reason 51"));
        await w.PullInOrder(w.B, w.A, revision.Changes[0]);

        await w.Elapse(TimeSpan.FromSeconds(2678400));

        var alert = Assert.Single((await w.Report(w.B)).AssertAlertActive(AlertKind.StubWithoutPurge));
        Assert.Equal(siteA, alert.Origin);
    }

    // ---- 123: K-3, decision 54 ------------------------------------------------------------------------

    // Seed 24: B publishes two generations of a page, which A stores whatever their rank; 91 days pass; chunk collection at A removes the chunks of the older generation, and records
    // the removal of each as a removal of derived rows.
    [RuleFact("K-3", "G-6")]
    public async Task F123_chunk_collection_records_the_removal_of_each_chunk_it_removes()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("cl100k", 200, 400, 20)))).Value;
        await w.Settle();
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g53", "shape 53"))).Value;
        await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk two"), 1, 1);
        await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk three"), 2, 1);
        await w.Settle();
        await w.Elapse(TimeSpan.FromSeconds(7862400));

        var collected = await w.RunJob(w.A, SiteJob.ChunkCollection);

        AssertSetup(collected.GenerationsCollected.Count == 1, "the older generation to be collected");
        var removals = (await w.Removals(w.A)).Where(r => r.Cause == RemovalKind.DerivedRows && r.Row is { } row && row.Kind == EntityKind.Chunk).ToList();
        Assert.Equal(2, removals.Count);
    }

    // The other places the model removes a derived row record the removal too, as removals of derived rows: here, a source that stops being embeddable (G-5) loses its vectors to the reconciler.
    [RuleFact("K-3", "G-5")]
    public async Task F123_the_reconciler_records_the_removal_of_the_vectors_of_a_source_that_stops_being_embeddable()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"))).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g.Generation, d.Space);
        await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "edit"));

        var report = await w.RunJob(w.A, SiteJob.EmbeddingReconciler);

        AssertSetup(report.VectorsRemoved.Count == 1, "the reconciler to remove the vectors of the old revision");
        Assert.Equal(2, (await w.Removals(w.A)).Count(r => r.Cause == RemovalKind.DerivedRows && r.Row is { } row && row.Kind == EntityKind.Embedding));
    }

    // ---- Replaced is not removed, and the space no longer served: K-3, decision 54 ----------------------------

    // The probe: A creates the page and both sites serve the space; B publishes a generation ("one", "two", "three") and embeds it; the sites settle; A, the origin, publishes the same
    // generation with another text ("one", "four"); the sites settle. At each site the chunk at the ordinal the winner lacks is removed and recorded, the two the winner has are
    // rewritten and record nothing, and each of the three vectors of the losing text is discarded and recorded, all as derived rows. A site that received the publication and the
    // origin that made it record the same.
    [RuleFact("K-3", "G-3")]
    public async Task F123_a_replaced_text_records_the_chunks_it_removes_and_the_vectors_it_discards_and_nothing_for_a_chunk_rewritten()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("B");
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var old = (await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("one", "two", "three"))).Value;
        await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, old.Generation, d.Space);
        await w.Settle();
        AssertSetup((await VectorsOf(w, w.A, d.Space, old.OutputHash)).Count == 3, "A to hold B's three vectors");

        var replaced = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("one", "four"))).Value;
        await w.Settle();

        AssertSetup(replaced.Generation == old.Generation && replaced.OutputHash != old.OutputHash, "A's text to replace the one generation's text");
        foreach (var site in new[] { w.A, w.B })
        {
            var removals = (await w.Removals(site)).Where(r => r.Cause == RemovalKind.DerivedRows).ToList();
            Assert.Equal(1, removals.Count(r => r.Row is { } row && row.Kind == EntityKind.Chunk));
            Assert.Equal(3, removals.Count(r => r.Row is { } row && row.Kind == EntityKind.Embedding));
        }
    }

    // The same probe, then: A embeds the new text, retires the space and runs the reconciler. A keeps no vectors in a space it no longer serves, and records the removal of each as derived rows.
    [RuleFact("K-3", "G-6")]
    public async Task F123_the_reconciler_records_the_removal_of_each_vector_held_in_a_space_that_is_no_longer_served()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("B");
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var old = (await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("one", "two", "three"))).Value;
        await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, old.Generation, d.Space);
        await w.Settle();
        var replaced = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("one", "four"))).Value;
        await w.Settle();
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, replaced.Generation, d.Space);
        var before = (await w.Removals(w.A)).Count(r => r.Cause == RemovalKind.DerivedRows && r.Row is { } row && row.Kind == EntityKind.Embedding);
        var held = (await w.Derived(w.A)).Embeddings.Count(e => e.Key.Space == d.Space);
        AssertSetup(held == 2, "A to hold the two vectors of its new text");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Retired));

        await w.RunJob(w.A, SiteJob.EmbeddingReconciler);

        Assert.DoesNotContain((await w.Derived(w.A)).Embeddings, e => e.Key.Space == d.Space);
        var after = (await w.Removals(w.A)).Count(r => r.Cause == RemovalKind.DerivedRows && r.Row is { } row && row.Kind == EntityKind.Embedding);
        Assert.Equal(held, after - before);
    }
}
