using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// What a purge removes of derived data (X-5) and the scope of a generation and an embedding set
// (X-9), for every kind of source and every kind of purge that removes one: the generations of the
// sources it removes go with them, with their chunks and vectors and what each site kept about
// them, at the purging site and at the peer, each removal recorded as the purge's; the generations
// of other sources stay whole. A change of derived data that reaches a site after the purge is the
// no-op of X-2.
public sealed class DerivedPurgeTests
{
    [Theory]
    [InlineData("revision")]
    [InlineData("version")]
    [InlineData("attachment")]
    [InlineData("page")]
    [InlineData("document")]
    public async Task An_expunge_removes_the_generations_chunks_and_vectors_of_the_sources_it_removes_at_both_sites(string target)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, d.Project, "Document", "file.txt", "Content"))).Value;
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, d.Page, "notes.txt", "bytes"))).Value;
        var other = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, d.Project, "Other", "Other text"))).Value;
        await w.Settle();
        var generations = new Dictionary<EntityRef, EntityRef>();
        foreach (var (source, root) in new[] { (d.Revision, d.Page), (document.Version, document.Document), (attachment, d.Page), (other.Revision, other.Page) })
        {
            var g = (await PublishAssertCommitted(w, w.A, source, root, d.Configuration, Chunks($"text of {source.Kind}"))).Value;
            await EmbedAssertCommitted(w, w.A, source, root, g.Generation, d.Space);
            generations[source] = g.Generation;
        }

        await w.Settle();
        var (purged, removedSources) = target switch
        {
            "revision" => (d.Revision, new[] { d.Revision }),
            "version" => (document.Version, new[] { document.Version }),
            "attachment" => (attachment, new[] { attachment }),
            "page" => (d.Page, new[] { d.Revision, attachment }),
            _ => (document.Document, new[] { document.Version }),
        };

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(purged), "removed"));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var rows = (await w.Registers(site)).Generations;
            var derived = await w.Derived(site);
            foreach (var (source, generation) in generations)
            {
                var removed = removedSources.Contains(source);
                Assert.True(rows.ContainsKey(generation.Id) != removed, $"X-5: the generation of {source} at {site} is {(removed ? "removed" : "kept")}.");
                Assert.True(derived.Generations.ContainsKey(generation.Id) != removed, $"X-5: what {site} holds of {source}'s generation is {(removed ? "forgotten" : "kept")}.");
                Assert.True(derived.SemanticallyActive.ContainsKey(new SourceInSpace(source, d.Space)) != removed, $"X-5: {source}'s vectors at {site}.");
            }

            Assert.Equal(generations.Count - removedSources.Length, derived.Embeddings.Values.Select(v => v.Chunk).Distinct().Count());
            foreach (var removal in (await w.Removals(site)).Where(r => r.Table is "DerivationGeneration" or "Chunk" or "Embedding"))
            {
                Assert.Equal(RemovalKind.Purge, removal.Cause);
                Assert.Equal(purged, removal.PurgedEntity);
            }

            await AssertChunksOnlyUnderRecordedHash(w, site);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // A generation and a set of a source whose page or document the peer purged meanwhile reach the
    // peer as no-ops (X-2); a set of a source purged at a site is never buffered there, so nothing
    // waits on what the purge removed.
    [Theory]
    [InlineData("document")]
    [InlineData("attachment")]
    public async Task A_generation_and_a_set_of_a_source_purged_at_the_peer_meanwhile_are_no_ops_there(string purged)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, d.Project, "Document", "file.txt", "Content"))).Value;
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, d.Page, "notes.txt", "bytes"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        var (source, root, target) = purged == "document"
            ? (document.Version, document.Document, document.Document)
            : (attachment, d.Page, attachment);
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(target), "removed at B"));
        var g = await PublishAssertCommitted(w, w.A, source, root, d.Configuration, Chunks("late"));
        var e = (await EmbedAssertCommitted(w, w.A, source, root, g.Value.Generation, d.Space)).Last();
        await w.Heal(w.A, w.B);

        var report = await w.Pull(w.B, w.A);

        report.Got(g.Last()).AssertDisposition(ChangeDisposition.NoOpPurged, "A's generation of a purged source at B");
        report.Got(e).AssertDisposition(ChangeDisposition.NoOpPurged, "A's set of a purged source at B");
        (await w.Replication(w.B)).AssertBufferEmpty();
        await w.AssertFreshOk(w.A, w.B);
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.False((await w.Registers(site)).Generations.ContainsKey(g.Value.Generation.Id), $"X-5: no generation of the purged source at {site}.");
            Assert.False((await w.Derived(site)).Generations.ContainsKey(g.Value.Generation.Id), $"X-5: nothing held of it at {site}.");
        }
    }
}
