using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Spec.P0_15;

// Rules G-2 (chunking settings are content-addressed; the active one is a register), P-8 (the
// lexically active generation of a source is the published one ranking highest by (ConfigId ==
// active configuration, ExtractorVersion, ChunkerVersion, ConfigId), versions as numbers, the
// configuration as an identifier; the semantically active one is site-local) and G-6 (derived
// rows are a cache kept by a site-local predicate: the lexically active generation of a current
// source with its chunks and full-text entries, the vectors of the semantically active one,
// other chunks while cited or until the minimum age has passed; the generation row until the
// source is purged; what converges is the selection).
// - C-039 (G-2, P-8): configurations activated differently at the two sites during a partition.
//   Rule test of P-8: each component of the ranking in turn, at both sites, and a change of the
//   active configuration.
// - C-040 (G-6): a superseded revision's chunks collected at one site only. Rule tests of G-6:
//   chunks kept before the minimum age, and kept while a citation held at the site names them.
// - C-074 (G-6, P-8): a tool-chain upgrade. Rule test of G-6: the older, semantically active
//   generation keeps its chunks and vectors past the minimum age while the newer is not embedded.
// The minimum age is the default 90 days; "91 days" passes it and "30 days" does not, so no test
// here turns on the boundary or on the clocks of K-2, which are P0-16's.
public sealed class LexicalSelectionTests
{
    private static readonly TimeSpan PastMinimumAge = TimeSpan.FromDays(91);

    // ---- C-039 ---------------------------------------------------------------------------------

    // Cut off, each site creates a configuration of its own settings and makes it active, the
    // later site one second after the earlier, and each publishes r's generation under its own
    // configuration. After the heal both configurations exist at both sites, the register holds the
    // later write, and both select the generation under that configuration, whichever site wrote
    // it and whichever arrived first.
    [CaseTheory("C-039", "G-2", "P-8")]
    [InlineData("B")]
    [InlineData("A")]
    public async Task C039_configurations_activated_differently_in_a_partition_leave_one_active_configuration_and_one_selected_generation_at_both_sites(
        string laterSite)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Cut(w.A, w.B);
        var later = laterSite == "A" ? w.A : w.B;
        var earlier = laterSite == "A" ? w.B : w.A;

        var c1 = (await w.ActAssertCommitted(new CreateChunkingConfiguration(earlier, w.Admin, new ChunkingSettings("words", 200, 400, 20)))).Value;
        var c2 = (await w.ActAssertCommitted(new CreateChunkingConfiguration(later, w.Admin, new ChunkingSettings("words", 300, 500, 30)))).Value;
        await w.ActAssertCommitted(new SetGlobalSetting(earlier, w.Admin, SettingKeys.ActiveChunkingConfigurationId, c1.Id.ToString()));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var active = await w.ActAssertCommitted(new SetGlobalSetting(later, w.Admin, SettingKeys.ActiveChunkingConfigurationId, c2.Id.ToString()));
        var g1 = (await PublishAssertCommitted(w, earlier, revision, page, c1, Chunks("cut under c1"))).Value.Generation;
        var g2 = (await PublishAssertCommitted(w, later, revision, page, c2, Chunks("cut under c2"))).Value.Generation;
        await w.Heal(w.A, w.B);
        await w.Settle();

        Assert.NotEqual(c1, c2);
        Assert.NotEqual(g1, g2);
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.Equal(new Register<string>(c2.Id.ToString(), active.Hlc!.Value), registers.Settings[SettingKeys.ActiveChunkingConfigurationId]);
            Assert.True(registers.ChunkingConfigurations.ContainsKey(c1.Id) && registers.ChunkingConfigurations.ContainsKey(c2.Id), $"G-2: both configurations are kept at {site}.");
            Assert.True(registers.Generations.ContainsKey(g1.Id) && registers.Generations.ContainsKey(g2.Id), $"Both generations are published at {site}.");
            Assert.Equal(g2, (await w.Projections(site)).Sources[revision.Id].LexicallyActiveGeneration);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-039: rule test of P-8 ---------------------------------------------------------------

    // Four revisions, each with two generations, one published at A and one at B (the selection
    // does not depend on where a generation was published). c1 is active; c2 and c3 are not.
    // - r1: (c2, extractor 10, chunker 1) against (c1, 1, 1): the active configuration first.
    // - r2: (c2, 2, 9) against (c2, 10, 1): the extractor before the chunker, and 10 above 2 as
    //   numbers (as text, "10" sorts below "2").
    // - r3: (c2, 1, 10) against (c2, 1, 2): the chunker version as a number.
    // - r4: (c2, 1, 1) against (c3, 1, 1): the higher configuration identifier, compared as
    //   unsigned big-endian bytes (N-1).
    // Then B makes c2 the active configuration: r1 now selects its c2 generation, and r4 its c2
    // generation, at both sites (P-1: the projection follows the register).
    [CaseFact("C-039", "P-8")]
    public async Task C039_the_active_configuration_ranks_first_then_the_extractor_then_the_chunker_version_as_numbers_then_the_configuration_identifier()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var c1 = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var c2 = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 300, 500, 30)))).Value;
        var c3 = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("sentences", 300, 500, 30)))).Value;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var pages = new List<PageCreated>();
        for (var i = 1; i <= 4; i++)
        {
            pages.Add((await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, $"Page {i}", $"Text {i}"))).Value);
        }

        await w.Settle();

        async Task<EntityRef> Generation(SiteRef site, int page, EntityRef configuration, int extractor, int chunker) =>
            (await PublishAssertCommitted(w, site, pages[page].Revision, pages[page].Page, configuration, Chunks($"text of page {page}"), extractor, chunker)).Value.Generation;

        var r1Other = await Generation(w.A, 0, c2, 10, 1);
        var r1Active = await Generation(w.B, 0, c1, 1, 1);
        await Generation(w.A, 1, c2, 2, 9);
        var r2Expected = await Generation(w.B, 1, c2, 10, 1);
        var r3Expected = await Generation(w.A, 2, c2, 1, 10);
        await Generation(w.B, 2, c2, 1, 2);
        var r4UnderC2 = await Generation(w.A, 3, c2, 1, 1);
        var r4UnderC3 = await Generation(w.B, 3, c3, 1, 1);
        await w.Settle();

        var r4Expected = c3.Id.CompareTo(c2.Id) > 0 ? r4UnderC3 : r4UnderC2;
        await AssertSelected(w, pages, r1Active, r2Expected, r3Expected, r4Expected);

        await w.ActAssertCommitted(new SetGlobalSetting(w.B, w.Admin, SettingKeys.ActiveChunkingConfigurationId, c2.Id.ToString()));
        await w.Settle();
        await AssertSelected(w, pages, r1Other, r2Expected, r3Expected, r4UnderC2);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-040 ---------------------------------------------------------------------------------

    // g1 of r1, then r2 with g2, all at A and settled. Past the minimum age A collects and B does
    // not. A no longer holds g1's chunks (nor its full-text entries) and B still does; both keep
    // g1's row, and both select g2, with the same output hash, for the current revision r2.
    [CaseFact("C-040", "G-6")]
    public async Task C040_a_superseded_revisions_chunks_collected_at_one_site_only_leave_both_sites_selecting_the_same_generation_for_the_current_revision()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first text"))).Value;
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "second text"))).Value;
        var g2 = (await PublishAssertCommitted(w, w.A, r2, d.Page, d.Configuration, Chunks("second text"))).Value;
        await w.Settle();
        await w.Elapse(PastMinimumAge);

        var report = await w.RunJob(w.A, SiteJob.ChunkCollection);

        Assert.Contains(g1.Generation, report.GenerationsCollected);
        Assert.DoesNotContain(g2.Generation, report.GenerationsCollected);
        await AssertChunksNotHeld(w, w.A, g1.Generation, "G-6: a generation neither lexically nor semantically active for a current source goes once the minimum age has passed.");
        await AssertChunksHeld(w, w.B, g1.Generation, g1.OutputHash);
        var atA = await w.Derived(w.A);
        Assert.False(atA.Generations.TryGetValue(g1.Generation.Id, out var old) && old.FullTextIndexed, "G-6: the full-text entries of a generation go when it stops being lexically active.");
        Assert.True(atA.Generations[g2.Generation.Id].FullTextIndexed, "G-6: the lexically active generation of a current source keeps its full-text entries.");

        var sourcesAtA = (await w.Projections(w.A)).Sources;
        var sourcesAtB = (await w.Projections(w.B)).Sources;
        Assert.Equal(sourcesAtA, sourcesAtB);
        Assert.Equal(g2.Generation, sourcesAtA[r2.Id].LexicallyActiveGeneration);
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.True(registers.Generations.ContainsKey(g1.Generation.Id), $"G-6: the generation row is kept until its source is purged, at {site}.");
            Assert.Equal(g2.OutputHash, registers.Generations[g2.Generation.Id].OutputHash);
            await AssertChunksHeld(w, site, g2.Generation, g2.OutputHash);
            await AssertChunksOnlyUnderRecordedHash(w, site);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-040: rule tests of G-6 --------------------------------------------------------------

    // g1 stops being active when r2 is written. Thirty days on, collection keeps its chunks; sixty
    // one days later, past the minimum age, it removes them.
    [CaseFact("C-040", "G-6")]
    public async Task C040_a_superseded_generations_chunks_are_kept_until_the_minimum_age_has_passed()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first text"))).Value;
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "second text"))).Value;
        await PublishAssertCommitted(w, w.A, r2, d.Page, d.Configuration, Chunks("second text"));
        await w.Settle();

        await w.Elapse(TimeSpan.FromDays(30));
        var early = await w.RunJob(w.A, SiteJob.ChunkCollection);
        Assert.DoesNotContain(g1.Generation, early.GenerationsCollected);
        await AssertChunksHeld(w, w.A, g1.Generation, g1.OutputHash);

        await w.Elapse(TimeSpan.FromDays(61));
        var late = await w.RunJob(w.A, SiteJob.ChunkCollection);
        Assert.Contains(g1.Generation, late.GenerationsCollected);
        await AssertChunksNotHeld(w, w.A, g1.Generation, "G-6: past the minimum age an inactive, uncited generation's chunks go.");
        await w.AssertFreshOk(w.A, w.B);
    }

    // A message cites chunk 0 of g1, r1's generation; q's first generation is not cited. Both
    // revisions are superseded, and the minimum age passes. Collection at each site removes q's
    // old chunks and keeps g1's, because a citation held there references g1.
    [CaseFact("C-040", "G-6")]
    public async Task C040_the_chunks_of_a_generation_a_citation_held_at_the_site_references_are_kept_past_the_minimum_age()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w);
        var q = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, d.Project, "Other", "Other text"))).Value;
        var cited = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("cited text"))).Value.Generation;
        var uncited = (await PublishAssertCommitted(w, w.A, q.Revision, q.Page, d.Configuration, Chunks("uncited text"))).Value.Generation;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "An answer")
        {
            Citations = new ValueList<CitationSpec>([new CitationSpec(d.Revision, d.Page, cited, 0, "cited text")]),
        });
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "second text"))).Value;
        var q2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, q.Page, q.Revision, "other second text"))).Value;
        await PublishAssertCommitted(w, w.A, r2, d.Page, d.Configuration, Chunks("second text"));
        await PublishAssertCommitted(w, w.A, q2, q.Page, d.Configuration, Chunks("other second text"));
        await w.Settle();
        await w.Elapse(PastMinimumAge);

        foreach (var site in new[] { w.A, w.B })
        {
            var report = await w.RunJob(site, SiteJob.ChunkCollection);
            Assert.Contains(uncited, report.GenerationsCollected);
            Assert.DoesNotContain(cited, report.GenerationsCollected);
            Assert.True((await w.Derived(site)).Generations[cited.Id].ChunksPresent, $"G-6: a cited generation keeps its chunks at {site}.");
            await AssertChunksNotHeld(w, site, uncited, "G-6: the uncited generation of a superseded revision goes past the minimum age.");
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-074 ---------------------------------------------------------------------------------

    // g1 (extractor 1) of r is embedded at A and the set reaches B. g2 (extractor 2) is then
    // published at A: it is lexically active at both sites at once, while g1 stays semantically
    // active, with its vectors, at both, through a pass of the reconciler and of collection. Once
    // A embeds g2 and the set reaches B, g2 is semantically active at both and, after the jobs,
    // g1's vectors are gone.
    [CaseFact("C-074", "G-6", "P-8")]
    public async Task C074_during_a_tool_chain_upgrade_the_older_generation_stays_semantically_active_with_its_vectors_until_the_newer_one_is_embedded()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("old first", "old second"), extractor: 1)).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g1.Generation, d.Space);
        await w.Settle();
        var key = new SourceInSpace(d.Revision, d.Space);

        var g2 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("new first", "new second"), extractor: 2)).Value;
        await w.Settle();
        AssertSetup(g1.OutputHash != g2.OutputHash, "the two generations to have different output hashes");

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(g2.Generation, (await w.Projections(site)).Sources[d.Revision.Id].LexicallyActiveGeneration);
            await RunVectorAndChunkJobs(w, site);
            Assert.Equal(g1.Generation, (await w.Derived(site)).SemanticallyActive[key]);
            Assert.Equal(2, (await VectorsOf(w, site, d.Space, g1.OutputHash)).Count);
        }

        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g2.Generation, d.Space);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            await RunVectorAndChunkJobs(w, site);
            Assert.Equal(g2.Generation, (await w.Derived(site)).SemanticallyActive[key]);
            Assert.Equal(2, (await VectorsOf(w, site, d.Space, g2.OutputHash)).Count);
            Assert.True(
                (await VectorsOf(w, site, d.Space, g1.OutputHash)).Count == 0,
                $"G-6: g1's vectors go once it stops being semantically active at {site}.");
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-074: rule test of G-6 ---------------------------------------------------------------

    // As in C-074, but the minimum age passes before g2 is embedded. g1 has not been lexically
    // active since g2 was published, but it is still semantically active at both sites, so neither
    // collection nor the reconciler removes its chunks or its vectors.
    [CaseFact("C-074", "G-6")]
    public async Task C074_the_semantically_active_older_generation_keeps_its_chunks_and_vectors_past_the_minimum_age_while_the_newer_is_not_embedded()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("old first", "old second"), extractor: 1)).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g1.Generation, d.Space);
        await w.Settle();
        await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("new first", "new second"), extractor: 2);
        await w.Settle();
        await w.Elapse(PastMinimumAge);

        foreach (var site in new[] { w.A, w.B })
        {
            var collected = await w.RunJob(site, SiteJob.ChunkCollection);
            await w.RunJob(site, SiteJob.EmbeddingReconciler);
            Assert.DoesNotContain(g1.Generation, collected.GenerationsCollected);
            await AssertChunksHeld(w, site, g1.Generation, g1.OutputHash);
            Assert.Equal(g1.Generation, (await w.Derived(site)).SemanticallyActive[new SourceInSpace(d.Revision, d.Space)]);
            Assert.Equal(2, (await VectorsOf(w, site, d.Space, g1.OutputHash)).Count);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- Helpers -------------------------------------------------------------------------------

    private static async Task RunVectorAndChunkJobs(SpecWorld w, SiteRef site)
    {
        await w.RunJob(site, SiteJob.EmbeddingReconciler);
        await w.RunJob(site, SiteJob.ChunkCollection);
    }

    private static async Task AssertSelected(SpecWorld w, IReadOnlyList<PageCreated> pages, params EntityRef[] expected)
    {
        foreach (var site in new[] { w.A, w.B })
        {
            var sources = (await w.Projections(site)).Sources;
            for (var i = 0; i < expected.Length; i++)
            {
                Assert.True(
                    sources[pages[i].Revision.Id].LexicallyActiveGeneration == expected[i],
                    $"P-8: at {site} revision {i + 1} selects {sources[pages[i].Revision.Id].LexicallyActiveGeneration}, not {expected[i]}.");
            }
        }
    }
}
